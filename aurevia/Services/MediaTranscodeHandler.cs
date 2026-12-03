using System.Collections.Specialized;
using System.Diagnostics;
using System.Net.Http;
using Xilium.CefGlue;

namespace Aurevia.Services;

/// <summary>
/// Transparently transcodes proprietary audio formats (AAC / M4A) that standard non-proprietary CEF builds
/// cannot demux (PipelineStatus::DEMUXER_ERROR_COULD_NOT_OPEN) into streaming Ogg/Opus via system ffmpeg.
/// </summary>
internal sealed class MediaTranscodeRequestHandler : CefResourceRequestHandler
{
    public static readonly MediaTranscodeRequestHandler Instance = new();

    private static readonly Lazy<bool> HasFfmpeg = new(() =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("ffmpeg", "-version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            return p != null && p.WaitForExit(1500) && p.ExitCode == 0;
        }
        catch { return false; }
    });

    public static bool ShouldTranscode(CefRequest request, bool isDownload)
    {
        if (isDownload || !HasFfmpeg.Value) return false;
        if (!string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme is not ("http" or "https")) return false;

        var path = uri.AbsolutePath;
        bool alreadyNative =
            path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".opus", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".webm", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase);
        if (alreadyNative) return false;

        if (request.ResourceType == CefResourceType.Media)
            return true;

        bool isProprietaryAudio =
            path.EndsWith(".aac", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

        if (!isProprietaryAudio) return false;
        return request.ResourceType is not (CefResourceType.MainFrame or CefResourceType.SubFrame);
    }

    protected override CefCookieAccessFilter GetCookieAccessFilter(CefBrowser browser, CefFrame frame, CefRequest request) => null!;

    protected override CefResourceHandler GetResourceHandler(CefBrowser browser, CefFrame frame, CefRequest request)
        => new FfmpegOggResourceHandler(request);
}

internal sealed class FfmpegOggResourceHandler : CefResourceHandler
{
    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(10),
    };

    private readonly string _url;
    private readonly NameValueCollection _reqHeaders;
    private Process? _ffmpeg;
    private Stream? _oggStream;
    private CancellationTokenSource? _cts;
    private string _mimeType = "audio/ogg";
    private volatile bool _failed;

    public FfmpegOggResourceHandler(CefRequest request)
    {
        _url = request.Url;
        _reqHeaders = request.GetHeaderMap() ?? new NameValueCollection();
    }

    protected override bool Open(CefRequest request, out bool handleRequest, CefCallback callback)
    {
        handleRequest = false;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                var req = new HttpRequestMessage(HttpMethod.Get, _url);
                foreach (var key in new[] { "User-Agent", "Referer", "Origin", "Cookie", "Authorization" })
                {
                    var val = _reqHeaders[key];
                    if (!string.IsNullOrEmpty(val)) req.Headers.TryAddWithoutValidation(key, val);
                }

                var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode)
                {
                    _failed = true;
                    callback.Continue();
                    return;
                }

                var ctHeader = resp.Content.Headers.ContentType?.MediaType ?? "";
                bool needsTranscode =
                    ctHeader.Contains("aac", StringComparison.OrdinalIgnoreCase)
                    || ctHeader.Contains("mp4", StringComparison.OrdinalIgnoreCase)
                    || ctHeader.Contains("m4a", StringComparison.OrdinalIgnoreCase)
                    || ctHeader.Contains("mpeg", StringComparison.OrdinalIgnoreCase)
                    || ctHeader.Contains("mp3", StringComparison.OrdinalIgnoreCase)
                    || ctHeader.Contains("octet-stream", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrEmpty(ctHeader);

                if (!needsTranscode)
                {
                    _mimeType = string.IsNullOrEmpty(ctHeader) ? "application/octet-stream" : ctHeader;
                    _oggStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    callback.Continue();
                    return;
                }

                var psi = new ProcessStartInfo("ffmpeg", "-hide_banner -loglevel error -i pipe:0 -vn -c:a libopus -b:a 192k -f ogg pipe:1")
                {
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                var proc = Process.Start(psi);
                if (proc == null)
                {
                    _failed = true;
                    callback.Continue();
                    return;
                }

                _ffmpeg = proc;
                _oggStream = proc.StandardOutput.BaseStream;

                // Pump HTTP response body into ffmpeg stdin in background
                _ = Task.Run(async () =>
                {
                    try
                    {
                        using (resp)
                        await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                        await using (var dst = proc.StandardInput.BaseStream)
                        {
                            await src.CopyToAsync(dst, 32768, ct).ConfigureAwait(false);
                        }
                    }
                    catch { }
                }, ct);

                callback.Continue();
            }
            catch
            {
                _failed = true;
                callback.Continue();
            }
        }, ct);

        return true;
    }

    protected override void GetResponseHeaders(CefResponse response, out long responseLength, out string redirectUrl)
    {
        redirectUrl = string.Empty;
        if (_failed || _oggStream == null)
        {
            response.Status = 502;
            response.StatusText = "Bad Gateway";
            responseLength = 0;
            return;
        }
        response.Status = 200;
        response.StatusText = "OK";
        response.MimeType = _mimeType;
        var headers = new NameValueCollection
        {
            ["Access-Control-Allow-Origin"] = "*",
            ["Cache-Control"] = "no-cache",
        };
        response.SetHeaderMap(headers);
        responseLength = -1; // streaming
    }

    protected override bool Skip(long bytesToSkip, out long bytesSkipped, CefResourceSkipCallback callback)
    {
        bytesSkipped = -2; // ERR_FAILED (streaming)
        return false;
    }

    protected override bool Read(Stream response, int bytesToRead, out int bytesRead, CefResourceReadCallback callback)
    {
        bytesRead = 0;
        if (_failed || _oggStream == null) return false;

        var stream = _oggStream;
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                var buf = new byte[Math.Min(bytesToRead, 32768)];
                int n = await stream.ReadAsync(buf, 0, buf.Length, ct).ConfigureAwait(false);
                if (n > 0)
                {
                    response.Write(buf, 0, n);
                    callback.Continue(n);
                }
                else
                {
                    callback.Continue(0);
                }
            }
            catch
            {
                callback.Continue(0);
            }
        }, ct);

        return true;
    }

    protected override void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
        try { if (_ffmpeg is { HasExited: false }) _ffmpeg.Kill(entireProcessTree: true); } catch { }
        try { _ffmpeg?.Dispose(); } catch { }
        _ffmpeg = null;
        _oggStream = null;
    }
}
