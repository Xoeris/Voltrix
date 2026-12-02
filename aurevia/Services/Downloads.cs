using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace Aurevia.Services;

public sealed class DownloadItem
{
    public string Url = "";
    public string FileName = "";
    public string Path = "";
    public long Received, Total = -1;
    public double BytesPerSecond;
    public int ThreadCount = 1;
    public bool IsMultiThreaded => ThreadCount > 1;
    public string State = "Starting";   // Starting | Downloading | Done | Failed | Cancelled
    public string? Error;
    public readonly CancellationTokenSource Cts = new();
    public bool Active => State is "Starting" or "Downloading";
}

/// <summary>
/// Aurevia's parallel multi-threaded downloader + CEF download tracker.
/// Supports multiple concurrent downloads and HTTP Range multi-threaded chunking per file.
/// </summary>
public static class Downloads
{
    public const int MaxParallelDownloads = 4;
    public const long MinMultiThreadSize = 1 * 1024 * 1024;   // 1 MiB threshold for multi-thread splitting
    public const int MaxThreadsPerDownload = 8;

    public static readonly List<DownloadItem> Items = new();
    public static event Action? Changed;
    public static event Action<DownloadItem>? Started;
    public static event Action<DownloadItem>? Finished;
    public static event Action<DownloadItem>? Failed;

    private static readonly object ItemsLock = new();
    private static readonly Dictionary<uint, DownloadItem> CefDownloads = new();
    private static readonly SemaphoreSlim ParallelGate = new(MaxParallelDownloads, MaxParallelDownloads);

    public static bool HasActiveDownloads
    {
        get
        {
            lock (ItemsLock) return Items.Any(i => i.Active);
        }
    }

    public static int ActiveDownloadCount
    {
        get
        {
            lock (ItemsLock) return Items.Count(i => i.Active);
        }
    }

    public static List<DownloadItem> SnapshotItems()
    {
        lock (ItemsLock) return Items.ToList();
    }

    public static void RemoveItem(DownloadItem item)
    {
        lock (ItemsLock) Items.Remove(item);
    }

    public static DownloadItem TrackCefDownload(uint id, string url, string fullPath, long totalBytes)
    {
        var item = new DownloadItem
        {
            Url = url,
            Path = fullPath,
            FileName = System.IO.Path.GetFileName(fullPath),
            Total = totalBytes > 0 ? totalBytes : -1,
            ThreadCount = 1,
            State = "Downloading",
        };
        lock (ItemsLock)
        {
            CefDownloads[id] = item;
            Items.Insert(0, item);
        }
        Started?.Invoke(item);
        Changed?.Invoke();
        return item;
    }

    public static bool IsCefDownloadCancelled(uint id)
    {
        lock (ItemsLock)
            return CefDownloads.TryGetValue(id, out var item) && item.Cts.IsCancellationRequested;
    }

    public static void UpdateCefDownload(uint id, string? fullPath, long received, long total, long speed, bool complete, bool canceled, bool interrupted, string? error)
    {
        DownloadItem? item;
        bool finished = false;
        bool failed = false;
        lock (ItemsLock)
        {
            if (!CefDownloads.TryGetValue(id, out item)) return;
            if (!string.IsNullOrWhiteSpace(fullPath))
            {
                item.Path = fullPath;
                item.FileName = System.IO.Path.GetFileName(fullPath);
            }
            item.Received = Math.Max(0, received);
            item.Total = total > 0 ? total : item.Total;
            item.BytesPerSecond = Math.Max(0, speed);
            if (complete)
            {
                item.State = "Done";
                CefDownloads.Remove(id);
                finished = true;
            }
            else if (canceled || item.Cts.IsCancellationRequested)
            {
                item.State = "Cancelled";
                CefDownloads.Remove(id);
            }
            else if (interrupted)
            {
                item.State = "Failed";
                item.Error = string.IsNullOrWhiteSpace(error) ? "Interrupted" : error;
                CefDownloads.Remove(id);
                failed = true;
            }
            else
            {
                item.State = "Downloading";
            }
        }
        if (finished) { Record(item); Finished?.Invoke(item); }
        else if (failed) { Failed?.Invoke(item); }
        Changed?.Invoke();
    }

    public static string Folder
    {
        get
        {
            string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    private static readonly string[] FileExtensions =
    {
        ".zip", ".rar", ".7z", ".tar", ".gz", ".tgz", ".xz", ".bz2", ".zst", ".exe", ".msi", ".msix", ".dmg", ".pkg", ".deb", ".rpm",
        ".appimage", ".apk", ".aab", ".iso", ".img", ".jar", ".torrent", ".flatpakref", ".nupkg", ".whl", ".bin", ".run", ".ova",
    };

    /// <summary>True for links that are certainly files (by extension), so the navigation can be turned into a download.</summary>
    public static bool LooksLikeFile(Uri u) =>
        (u.Scheme == "http" || u.Scheme == "https") && FileExtensions.Any(e => u.AbsolutePath.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private const string Ua = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Safari/537.36";

    private static int ChooseThreadCount(long totalBytes)
    {
        if (totalBytes < MinMultiThreadSize) return 1;
        if (totalBytes < 4 * 1024 * 1024) return 4;
        if (totalBytes < 16 * 1024 * 1024) return 6;
        return MaxThreadsPerDownload;
    }

    private static HttpClient CreateClient(IEnumerable<Cookie>? cookies, int maxConnections = MaxThreadsPerDownload + 2)
    {
        var jar = new CookieContainer();
        foreach (var c in cookies ?? Enumerable.Empty<Cookie>()) { try { jar.Add(c); } catch { } }
        var handler = new HttpClientHandler
        {
            CookieContainer = jar,
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true,
            MaxConnectionsPerServer = maxConnections,
        };
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>
    /// Fast HTTP Range probe (bytes=0-0) to verify the server supports 206 Partial Content and exposes total length.
    /// </summary>
    public static async Task<(bool Supported, long TotalBytes, string? HeaderName)> ProbeRangeSupportAsync(
        string url, IEnumerable<Cookie>? cookies, string? referer = null, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (false, -1, null);
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(2500));
            using var http = CreateClient(cookies, 2);
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd(Ua);
            req.Headers.Range = new RangeHeaderValue(0, 0);
            if (referer != null && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
                req.Headers.Referrer = refUri;

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            if (resp.StatusCode != HttpStatusCode.PartialContent)
                return (false, -1, null);

            long total = resp.Content.Headers.ContentRange?.Length ?? -1;
            if (total < MinMultiThreadSize)
                return (false, total, null);

            var cd = resp.Content.Headers.ContentDisposition;
            string? headerName = Sanitize(cd?.FileNameStar ?? cd?.FileName?.Trim('"'));
            return (true, total, headerName);
        }
        catch
        {
            return (false, -1, null);
        }
    }

    /// <summary>Starts a parallel multi-threaded download for a known range-capable HTTP(S) URL.</summary>
    public static DownloadItem StartMultiThreaded(string url, string fullPath, long totalBytes, IEnumerable<Cookie>? cookies, string? referer = null)
    {
        int threads = ChooseThreadCount(totalBytes);
        var item = new DownloadItem
        {
            Url = url,
            Path = fullPath,
            FileName = System.IO.Path.GetFileName(fullPath),
            Total = totalBytes,
            ThreadCount = threads,
            State = "Starting",
        };
        lock (ItemsLock) Items.Insert(0, item);
        Started?.Invoke(item);
        Changed?.Invoke();
        _ = RunMultiThreadedAsync(item, cookies, referer);
        return item;
    }

    /// <summary>Starts a download. Automatically uses multi-threaded Range downloading when the server supports it.</summary>
    public static DownloadItem Start(string url, IEnumerable<Cookie>? cookies, string? suggestedName = null, string? referer = null)
    {
        var item = new DownloadItem { Url = url, FileName = Sanitize(suggestedName) ?? NameFromUrl(url) };
        lock (ItemsLock) Items.Insert(0, item);
        Started?.Invoke(item);
        Changed?.Invoke();
        _ = RunAutoAsync(item, cookies, referer);
        return item;
    }

    /// <summary>Saves bytes the page already has (blob: / data: links, read by the page script).</summary>
    public static DownloadItem SaveBytes(string name, byte[] bytes)
    {
        var item = new DownloadItem { Url = "(from page)", FileName = Sanitize(name) ?? "download" };
        item.Path = Unique(System.IO.Path.Combine(Folder, item.FileName));
        item.FileName = System.IO.Path.GetFileName(item.Path);
        File.WriteAllBytes(item.Path, bytes);
        item.Received = item.Total = bytes.Length;
        item.State = "Done";
        lock (ItemsLock) Items.Insert(0, item);
        Record(item);
        Changed?.Invoke();
        return item;
    }

    private static async Task RunAutoAsync(DownloadItem item, IEnumerable<Cookie>? cookies, string? referer)
    {
        var (supported, total, headerName) = await ProbeRangeSupportAsync(item.Url, cookies, referer, item.Cts.Token);
        if (supported && total >= MinMultiThreadSize)
        {
            if (headerName != null) item.FileName = headerName;
            item.Total = total;
            item.ThreadCount = ChooseThreadCount(total);
            item.Path = Unique(System.IO.Path.Combine(Folder, item.FileName));
            item.FileName = System.IO.Path.GetFileName(item.Path);
            await RunMultiThreadedAsync(item, cookies, referer);
            return;
        }
        await RunSingleStreamAsync(item, cookies, referer);
    }

    private static async Task RunMultiThreadedAsync(DownloadItem item, IEnumerable<Cookie>? cookies, string? referer)
    {
        string? part = null;
        bool acquired = false;
        try
        {
            await ParallelGate.WaitAsync(item.Cts.Token);
            acquired = true;

            if (string.IsNullOrWhiteSpace(item.Path))
            {
                item.Path = Unique(System.IO.Path.Combine(Folder, item.FileName));
                item.FileName = System.IO.Path.GetFileName(item.Path);
            }
            part = item.Path + ".part";
            long total = item.Total;
            int threads = Math.Max(2, item.ThreadCount);
            item.State = "Downloading";
            Changed?.Invoke();

            // Pre-allocate target .part file so all range workers can write concurrently at their exact offsets.
            using (var initFs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
                initFs.SetLength(total);

            using var http = CreateClient(cookies, threads + 2);
            using SafeFileHandle handle = File.OpenHandle(part, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, FileOptions.Asynchronous);

            long received = 0;
            var sw = Stopwatch.StartNew();
            long windowStart = 0;
            var lastTick = TimeSpan.Zero;
            var speedLock = new object();

            void ReportProgress(int delta)
            {
                long cur = Interlocked.Add(ref received, delta);
                item.Received = cur;
                var now = sw.Elapsed;
                bool notify = false;
                lock (speedLock)
                {
                    var dt = (now - lastTick).TotalSeconds;
                    if (dt >= 0.2)
                    {
                        item.BytesPerSecond = (cur - windowStart) / dt;
                        windowStart = cur;
                        lastTick = now;
                        notify = true;
                    }
                }
                if (notify) Changed?.Invoke();
            }

            long chunkSize = (total + threads - 1) / threads;
            var tasks = new List<Task>(threads);
            for (int t = 0; t < threads; t++)
            {
                long start = t * chunkSize;
                if (start >= total) break;
                long end = Math.Min(total - 1, start + chunkSize - 1);
                tasks.Add(DownloadRangeAsync(http, handle, item.Url, referer, start, end, ReportProgress, item.Cts.Token));
            }

            await Task.WhenAll(tasks);

            item.Received = total;
            File.Move(part, item.Path, overwrite: false);
            item.State = "Done";
            Record(item);
            Finished?.Invoke(item);
        }
        catch (OperationCanceledException) { item.State = "Cancelled"; }
        catch (Exception ex) { item.State = "Failed"; item.Error = ex.Message; Failed?.Invoke(item); }
        finally
        {
            if (acquired) ParallelGate.Release();
            if (item.State != "Done" && part != null) try { File.Delete(part); } catch { }
            Changed?.Invoke();
        }
    }

    private static async Task DownloadRangeAsync(
        HttpClient http, SafeFileHandle handle, string url, string? referer,
        long start, long end, Action<int> onBytes, CancellationToken ct)
    {
        long offset = start;
        const int maxAttempts = 3;
        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.UserAgent.ParseAdd(Ua);
                req.Headers.Range = new RangeHeaderValue(offset, end);
                if (referer != null && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
                    req.Headers.Referrer = refUri;

                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode != HttpStatusCode.PartialContent && !(offset == 0 && resp.IsSuccessStatusCode))
                    throw new HttpRequestException($"Range request failed ({(int)resp.StatusCode})");

                await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                var buf = new byte[65536];
                while (offset <= end)
                {
                    int toRead = (int)Math.Min(buf.Length, end - offset + 1);
                    int n = await stream.ReadAsync(buf.AsMemory(0, toRead), ct);
                    if (n <= 0) break;
                    await RandomAccess.WriteAsync(handle, buf.AsMemory(0, n), offset, ct);
                    offset += n;
                    onBytes(n);
                }
                if (offset > end) return;
                throw new IOException("Segment ended prematurely");
            }
            catch (OperationCanceledException) { throw; }
            catch when (attempt < maxAttempts)
            {
                await Task.Delay(350 * attempt, ct);
            }
        }
    }

    private static async Task RunSingleStreamAsync(DownloadItem item, IEnumerable<Cookie>? cookies, string? referer)
    {
        string? part = null;
        bool acquired = false;
        try
        {
            await ParallelGate.WaitAsync(item.Cts.Token);
            acquired = true;

            using var http = CreateClient(cookies, 2);
            using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
            req.Headers.UserAgent.ParseAdd(Ua);
            if (referer != null && Uri.TryCreate(referer, UriKind.Absolute, out var r)) req.Headers.Referrer = r;
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, item.Cts.Token);
            resp.EnsureSuccessStatusCode();
            var cd = resp.Content.Headers.ContentDisposition;
            string? headerName = Sanitize(cd?.FileNameStar ?? cd?.FileName?.Trim('"'));
            if (headerName != null) item.FileName = headerName;
            item.Total = resp.Content.Headers.ContentLength ?? -1;
            item.Path = Unique(System.IO.Path.Combine(Folder, item.FileName));
            item.FileName = System.IO.Path.GetFileName(item.Path);
            part = item.Path + ".part";
            item.ThreadCount = 1;
            item.State = "Downloading";
            Changed?.Invoke();

            await using (var src = await resp.Content.ReadAsStreamAsync(item.Cts.Token))
            await using (var dst = File.Create(part))
            {
                var buf = new byte[81920];
                var sw = Stopwatch.StartNew();
                long windowStart = 0; var lastTick = sw.Elapsed;
                int n;
                while ((n = await src.ReadAsync(buf, item.Cts.Token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), item.Cts.Token);
                    item.Received += n;
                    var dt = (sw.Elapsed - lastTick).TotalSeconds;
                    if (dt >= 0.25)
                    {
                        item.BytesPerSecond = (item.Received - windowStart) / dt;
                        windowStart = item.Received; lastTick = sw.Elapsed;
                        Changed?.Invoke();
                    }
                }
            }
            File.Move(part, item.Path, overwrite: false);
            item.State = "Done";
            Record(item);
            Finished?.Invoke(item);
        }
        catch (OperationCanceledException) { item.State = "Cancelled"; }
        catch (Exception ex) { item.State = "Failed"; item.Error = ex.Message; Failed?.Invoke(item); }
        finally
        {
            if (acquired) ParallelGate.Release();
            if (item.State != "Done" && part != null) try { File.Delete(part); } catch { }   // no half files left behind
            Changed?.Invoke();
        }
    }

    private static void Record(DownloadItem item)
    {
        Store.Data.Downloads.Insert(0, new DownloadRecord { Url = item.Url, Path = item.Path, Size = item.Received, When = DateTime.Now });
        if (Store.Data.Downloads.Count > 300) Store.Data.Downloads.RemoveRange(300, Store.Data.Downloads.Count - 300);
        Store.Save();
    }

    /// <summary>Records an already-written file (e.g. a data: URI image saved via Save Image As) and triggers the finished popup.</summary>
    public static DownloadItem RecordCompleted(string url, string targetPath, long bytes)
    {
        var item = new DownloadItem
        {
            Url = url,
            Path = targetPath,
            FileName = System.IO.Path.GetFileName(targetPath),
            Received = bytes,
            Total = bytes,
            ThreadCount = 1,
            State = "Done",
        };
        lock (ItemsLock) Items.Insert(0, item);
        Record(item);
        Finished?.Invoke(item);
        Changed?.Invoke();
        return item;
    }

    /// <summary>Downloads <paramref name="url"/> directly to a user-chosen <paramref name="targetPath"/> (Save As).</summary>
    public static DownloadItem StartSaveAs(string url, string targetPath, IEnumerable<Cookie>? cookies = null, string? referer = null)
    {
        var item = new DownloadItem
        {
            Url = url,
            Path = targetPath,
            FileName = System.IO.Path.GetFileName(targetPath),
            ThreadCount = 1,
            State = "Starting",
        };
        lock (ItemsLock) Items.Insert(0, item);
        Started?.Invoke(item);
        Changed?.Invoke();
        _ = RunSaveAsAsync(item, cookies, referer);
        return item;
    }

    private static async Task RunSaveAsAsync(DownloadItem item, IEnumerable<Cookie>? cookies, string? referer)
    {
        string? part = null;
        bool acquired = false;
        try
        {
            await ParallelGate.WaitAsync(item.Cts.Token);
            acquired = true;

            var dir = System.IO.Path.GetDirectoryName(item.Path);
            if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
            part = item.Path + ".part";

            using var http = CreateClient(cookies, 2);
            using var req = new HttpRequestMessage(HttpMethod.Get, item.Url);
            req.Headers.UserAgent.ParseAdd(Ua);
            if (referer != null && Uri.TryCreate(referer, UriKind.Absolute, out var refUri))
                req.Headers.Referrer = refUri;

            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, item.Cts.Token);
            resp.EnsureSuccessStatusCode();
            item.Total = resp.Content.Headers.ContentLength ?? -1;
            item.State = "Downloading";
            Changed?.Invoke();

            await using (var src = await resp.Content.ReadAsStreamAsync(item.Cts.Token))
            await using (var dst = File.Create(part))
            {
                var buf = new byte[81920];
                var sw = Stopwatch.StartNew();
                long windowStart = 0; var lastTick = sw.Elapsed;
                int n;
                while ((n = await src.ReadAsync(buf, item.Cts.Token)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), item.Cts.Token);
                    item.Received += n;
                    var dt = (sw.Elapsed - lastTick).TotalSeconds;
                    if (dt >= 0.25)
                    {
                        item.BytesPerSecond = (item.Received - windowStart) / dt;
                        windowStart = item.Received; lastTick = sw.Elapsed;
                        Changed?.Invoke();
                    }
                }
            }
            File.Move(part, item.Path, overwrite: true);
            item.State = "Done";
            Record(item);
            Finished?.Invoke(item);
        }
        catch (OperationCanceledException) { item.State = "Cancelled"; }
        catch (Exception ex) { item.State = "Failed"; item.Error = ex.Message; Failed?.Invoke(item); }
        finally
        {
            if (acquired) ParallelGate.Release();
            if (item.State != "Done" && part != null) try { File.Delete(part); } catch { }
            Changed?.Invoke();
        }
    }

    public static string NameFromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            string last = Uri.UnescapeDataString(u.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() ?? "");
            if (Sanitize(last) is { } s) return s;
            return u.Host + ".html";
        }
        return "download";
    }

    /// <summary>A safe file name, or null when nothing usable is left (path separators and reserved characters removed).</summary>
    public static string? Sanitize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = System.IO.Path.GetFileName(name.Replace('\\', '/'));
        name = string.Concat(name.Where(c => !System.IO.Path.GetInvalidFileNameChars().Contains(c) && c != ':' && c >= 32)).Trim().Trim('.');
        return name.Length == 0 ? null : name.Length > 180 ? name[..180] : name;
    }

    public static string Unique(string path)
    {
        if (!File.Exists(path) && !File.Exists(path + ".part")) return path;
        string dir = System.IO.Path.GetDirectoryName(path)!, stem = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            string p = System.IO.Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(p) && !File.Exists(p + ".part")) return p;
        }
    }

    /// <summary>Opens a file or folder with the system's default app.</summary>
    public static void OpenWithSystem(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { path }, UseShellExecute = false });
        }
        catch { }
    }

    public static string Size(double bytes) => bytes < 1024 ? $"{bytes:0} B" : bytes < 1048576 ? $"{bytes / 1024:0.#} KB" : bytes < 1073741824 ? $"{bytes / 1048576:0.#} MB" : $"{bytes / 1073741824:0.##} GB";
}
