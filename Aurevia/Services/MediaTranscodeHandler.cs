using System.Collections.Specialized;
using System.Diagnostics;
using System.Net.Http;
using Xilium.CefGlue;

namespace Aurevia.Services;

/// <summary>
/// Transparently transcodes proprietary audio formats (AAC / M4A / MP3) that standard non-proprietary CEF builds
/// cannot demux (PipelineStatus::DEMUXER_ERROR_COULD_NOT_OPEN) into Ogg/Opus via system ffmpeg, with full
/// Content-Length, Accept-Ranges, and HTTP 206 Partial Content support so HTML5 &lt;audio&gt; seeking works cleanly.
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
        Timeout = TimeSpan.FromMinutes(3),
    };

    // Cache recently transcoded tracks in memory so Range requests (0-, mid-track seeks) are instant.
    private static readonly object CacheLock = new();
    private static readonly Dictionary<string, (byte[] Data, string Mime)> Cache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CacheOrder = new();
    private const int MaxCachedTracks = 8;

    private readonly string _url;
    private readonly NameValueCollection _reqHeaders;
    private byte[]? _data;
    private string _mimeType = "audio/ogg";
    private long _rangeStart;
    private long _rangeEnd;
    private long _cursor;
    private bool _isPartial;
    private CancellationTokenSource? _cts;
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
                byte[]? cachedData = null;
                string cachedMime = "audio/ogg";
                lock (CacheLock)
                {
                    if (Cache.TryGetValue(_url, out var entry))
                    {
                        cachedData = entry.Data;
                        cachedMime = entry.Mime;
                    }
                }

                if (cachedData != null)
                {
                    SetupRange(cachedData, cachedMime);
                    callback.Continue();
                    return;
                }

                var req = new HttpRequestMessage(HttpMethod.Get, _url);
                foreach (var key in new[] { "User-Agent", "Referer", "Origin", "Cookie", "Authorization" })
                {
                    var val = _reqHeaders[key];
                    if (!string.IsNullOrEmpty(val)) req.Headers.TryAddWithoutValidation(key, val);
                }

                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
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

                byte[] resultBytes;
                string resultMime;

                if (!needsTranscode)
                {
                    resultMime = string.IsNullOrEmpty(ctHeader) ? "application/octet-stream" : ctHeader;
                    resultBytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                }
                else
                {
                    resultMime = "audio/ogg";
                    var psi = new ProcessStartInfo("ffmpeg", "-hide_banner -loglevel error -i pipe:0 -vn -c:a libopus -b:a 160k -f ogg pipe:1")
                    {
                        RedirectStandardInput = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    using var proc = Process.Start(psi);
                    if (proc == null)
                    {
                        _failed = true;
                        callback.Continue();
                        return;
                    }

                    using var outMs = new MemoryStream();
                    var readTask = proc.StandardOutput.BaseStream.CopyToAsync(outMs, 65536, ct);
                    try
                    {
                        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        await using var dst = proc.StandardInput.BaseStream;
                        await src.CopyToAsync(dst, 65536, ct).ConfigureAwait(false);
                    }
                    catch { }

                    await readTask.ConfigureAwait(false);
                    await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                    resultBytes = outMs.ToArray();
                    if (resultBytes.Length == 0)
                    {
                        _failed = true;
                        callback.Continue();
                        return;
                    }
                }

                lock (CacheLock)
                {
                    if (!Cache.ContainsKey(_url))
                    {
                        if (CacheOrder.Count >= MaxCachedTracks)
                        {
                            var oldest = CacheOrder.Dequeue();
                            Cache.Remove(oldest);
                        }
                        CacheOrder.Enqueue(_url);
                    }
                    Cache[_url] = (resultBytes, resultMime);
                }

                SetupRange(resultBytes, resultMime);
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

    private void SetupRange(byte[] data, string mime)
    {
        _data = data;
        _mimeType = mime;
        _rangeStart = 0;
        _rangeEnd = data.Length - 1;
        _isPartial = false;

        var rangeHeader = _reqHeaders["Range"];
        if (!string.IsNullOrEmpty(rangeHeader) && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var spec = rangeHeader[6..].Split(',')[0].Trim();
            var parts = spec.Split('-');
            if (parts.Length == 2 && long.TryParse(parts[0], out var start) && start >= 0 && start < data.Length)
            {
                _rangeStart = start;
                _rangeEnd = long.TryParse(parts[1], out var end) && end >= start && end < data.Length
                    ? end
                    : data.Length - 1;
                _isPartial = true;
            }
        }
        _cursor = _rangeStart;
    }

    protected override void GetResponseHeaders(CefResponse response, out long responseLength, out string redirectUrl)
    {
        redirectUrl = string.Empty;
        if (_failed || _data == null || _data.Length == 0)
        {
            response.Status = 502;
            response.StatusText = "Bad Gateway";
            responseLength = 0;
            return;
        }

        response.Status = _isPartial ? 206 : 200;
        response.StatusText = _isPartial ? "Partial Content" : "OK";
        response.MimeType = _mimeType;
        var headers = new NameValueCollection
        {
            ["Access-Control-Allow-Origin"] = "*",
            ["Accept-Ranges"] = "bytes",
        };
        if (_isPartial)
            headers["Content-Range"] = $"bytes {_rangeStart}-{_rangeEnd}/{_data.Length}";
        response.SetHeaderMap(headers);
        responseLength = (_rangeEnd - _rangeStart) + 1;
    }

    protected override bool Skip(long bytesToSkip, out long bytesSkipped, CefResourceSkipCallback callback)
    {
        if (_data == null)
        {
            bytesSkipped = -2;
            return false;
        }
        long remaining = (_rangeEnd + 1) - _cursor;
        long actual = Math.Clamp(bytesToSkip, 0, remaining);
        _cursor += actual;
        bytesSkipped = actual;
        return true;
    }

    protected override bool Read(Stream response, int bytesToRead, out int bytesRead, CefResourceReadCallback callback)
    {
        if (_failed || _data == null || _cursor > _rangeEnd)
        {
            bytesRead = 0;
            return false;
        }

        int available = (int)Math.Min(bytesToRead, (_rangeEnd + 1) - _cursor);
        if (available <= 0)
        {
            bytesRead = 0;
            return false;
        }

        response.Write(_data, (int)_cursor, available);
        _cursor += available;
        bytesRead = available;
        return true;
    }

    protected override void Cancel()
    {
        try { _cts?.Cancel(); } catch { }
    }
}
