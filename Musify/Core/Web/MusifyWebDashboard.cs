using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Musify.Core.Downloader;
using Musify.Core.Metadata;
using Musify.Core.Sync;

namespace Musify.Core.Web;

/// <summary>
/// Self-hosted Web Management Dashboard for Musify with owner token authentication.
/// Exposes download queue/history, metadata search, and multi-platform playlist sync controls.
/// </summary>
public sealed class MusifyWebDashboard : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly AudioDownloadEngine _downloader;
    private readonly MetadataStudioService _metadata;
    private readonly PlaylistSyncEngine _sync;
    private readonly string _ownerToken;
    private readonly int _port;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public string OwnerToken => _ownerToken;
    public int Port => _port;

    public MusifyWebDashboard(AudioDownloadEngine downloader, MetadataStudioService metadata, PlaylistSyncEngine sync, int port = 8475)
    {
        _downloader = downloader;
        _metadata = metadata;
        _sync = sync;
        _port = port;
        _ownerToken = LoadOrCreateOwnerToken();
    }

    public void Start(string bindHost = "127.0.0.1")
    {
        if (_listener != null) return;
        _cts = new CancellationTokenSource();
        _listener = new HttpListener();
        _listener.Prefixes.Add($"http://{bindHost}:{_port}/");
        _listener.Start();
        _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener is { IsListening: true })
        {
            try
            {
                var ctx = await _listener.GetContextAsync().WaitAsync(ct);
                _ = Task.Run(() => HandleAsync(ctx, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) { break; }
            catch { }
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        try
        {
            var path = req.Url?.AbsolutePath ?? "/";
            if (path == "/" || path == "/index.html")
            {
                await WriteResponseAsync(res, 200, "text/html; charset=utf-8", DashboardHtml);
                return;
            }

            if (!IsAuthorized(req))
            {
                await WriteJsonAsync(res, 401, new { error = "Owner authentication required (X-Musify-Token header)." });
                return;
            }

            if (path == "/api/status" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, new
                {
                    status = "ok",
                    downloads = _downloader.GetAll().Count,
                    templates = _downloader.GetTemplates().Count,
                    syncConfigs = _sync.GetConfigs().Count,
                    syncHistory = _sync.GetHistory().Count,
                    platforms = _sync.SupportedPlatforms.Select(p => p.ToString()).ToArray(),
                });
                return;
            }

            if (path == "/api/downloads" && req.HttpMethod == "GET")
            {
                var q = req.QueryString["q"];
                await WriteJsonAsync(res, 200, _downloader.Search(q));
                return;
            }

            if (path == "/api/downloads" && req.HttpMethod == "POST")
            {
                using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
                var body = await reader.ReadToEndAsync(ct);
                var dlReq = JsonSerializer.Deserialize<DownloadRequest>(body) ?? new DownloadRequest();
                if (string.IsNullOrWhiteSpace(dlReq.Url))
                {
                    await WriteJsonAsync(res, 400, new { error = "url is required" });
                    return;
                }
                var item = _downloader.Enqueue(dlReq);
                await WriteJsonAsync(res, 202, item);
                return;
            }

            if (path == "/api/downloads/retry-failed" && req.HttpMethod == "POST")
            {
                await WriteJsonAsync(res, 200, new { retried = _downloader.RetryAllFailedOrCanceled() });
                return;
            }

            if (path == "/api/sync/configs" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, _sync.GetConfigs());
                return;
            }

            if (path == "/api/sync/history" && req.HttpMethod == "GET")
            {
                await WriteJsonAsync(res, 200, _sync.GetHistory());
                return;
            }

            if (path == "/api/sync/pause" && req.HttpMethod == "POST") { _sync.Pause(); await WriteJsonAsync(res, 200, new { paused = true }); return; }
            if (path == "/api/sync/resume" && req.HttpMethod == "POST") { _sync.Resume(); await WriteJsonAsync(res, 200, new { paused = false }); return; }
            if (path == "/api/sync/stop" && req.HttpMethod == "POST") { _sync.Stop(); await WriteJsonAsync(res, 200, new { stopped = true }); return; }

            if (path == "/api/metadata/search" && req.HttpMethod == "GET")
            {
                var q = req.QueryString["q"] ?? "";
                var deezer = await _metadata.SearchDeezerAsync(q, ct);
                var mb = await _metadata.SearchMusicBrainzAsync(q, ct);
                await WriteJsonAsync(res, 200, new { deezer, musicbrainz = mb });
                return;
            }

            await WriteJsonAsync(res, 404, new { error = "Not found" });
        }
        catch (Exception ex)
        {
            try { await WriteJsonAsync(res, 500, new { error = ex.Message }); } catch { }
        }
        finally
        {
            try { res.OutputStream.Close(); } catch { }
        }
    }

    private bool IsAuthorized(HttpListenerRequest req)
    {
        var token = req.Headers["X-Musify-Token"]
            ?? (req.Headers["Authorization"] is { } auth && auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..].Trim() : null)
            ?? req.QueryString["token"];
        return !string.IsNullOrEmpty(token) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(_ownerToken));
    }

    private static string LoadOrCreateOwnerToken()
    {
        var env = Environment.GetEnvironmentVariable("MUSIFY_OWNER_TOKEN");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Musify");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "owner-token.txt");
        if (File.Exists(file))
        {
            var existing = File.ReadAllText(file).Trim();
            if (existing.Length >= 16) return existing;
        }
        var created = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        File.WriteAllText(file, created);
        return created;
    }

    private static Task WriteJsonAsync(HttpListenerResponse res, int status, object payload) =>
        WriteResponseAsync(res, status, "application/json; charset=utf-8", JsonSerializer.Serialize(payload, JsonOpts));

    private static async Task WriteResponseAsync(HttpListenerResponse res, int status, string contentType, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        res.StatusCode = status;
        res.ContentType = contentType;
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
    }

    private const string DashboardHtml = """
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><title>Musify Management Dashboard</title>
<style>
body{margin:0;font-family:system-ui,sans-serif;background:#111116;color:#f0f0f5;padding:24px}
h1{color:#2F7BFF;margin:0 0 8px} .card{background:#1b1b22;border:1px solid #2e2e38;border-radius:12px;padding:16px;margin:14px 0}
input,button{background:#24242d;color:#f0f0f5;border:1px solid #3a3a48;border-radius:8px;padding:8px 12px}
button{background:#2F7BFF;color:#111;font-weight:600;cursor:pointer;border:none}
pre{background:#141419;padding:12px;border-radius:8px;overflow:auto;max-height:260px}
</style></head><body>
<h1>Musify Management Dashboard</h1>
<div class="card">
  <label>Owner Token: <input id="tok" type="password" placeholder="Paste X-Musify-Token" style="width:320px"></label>
  <button onclick="refresh()">Connect</button>
</div>
<div class="card">
  <h3>Audio Downloader (yt-dlp + aria2c)</h3>
  <input id="url" placeholder="Paste YouTube / SoundCloud / Bandcamp / playlist URL" style="width:420px">
  <button onclick="enqueue()">Download</button>
  <button onclick="retryFailed()">Retry Failed</button>
</div>
<div class="card"><h3>Live Status</h3><pre id="out">Enter owner token and click Connect.</pre></div>
<script>
const hdr=()=>({'X-Musify-Token':document.getElementById('tok').value,'Content-Type':'application/json'});
async function refresh(){const r=await fetch('/api/status',{headers:hdr()});document.getElementById('out').textContent=await r.text();}
async function enqueue(){const r=await fetch('/api/downloads',{method:'POST',headers:hdr(),body:JSON.stringify({Url:document.getElementById('url').value})});document.getElementById('out').textContent=await r.text();}
async function retryFailed(){const r=await fetch('/api/downloads/retry-failed',{method:'POST',headers:hdr()});document.getElementById('out').textContent=await r.text();}
</script></body></html>
""";

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _cts?.Dispose();
        _listener = null;
    }
}
