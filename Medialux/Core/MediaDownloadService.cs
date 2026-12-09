using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Medialux.Core.Downloader;

namespace Medialux.Core;

public enum OnlineMediaKind { Video, Image }

public sealed class OnlineMediaResult
{
    public string Id { get; set; } = "";
    public string Provider { get; set; } = "Video";
    public OnlineMediaKind Kind { get; set; } = OnlineMediaKind.Video;
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public int DurationSeconds { get; set; }
    public string ThumbnailUrl { get; set; } = "";
    public string SourceUrl { get; set; } = "";

    public string DurationText => Kind == OnlineMediaKind.Image
        ? "IMG"
        : DurationSeconds > 0
            ? (DurationSeconds >= 3600
                ? $"{DurationSeconds / 3600}:{(DurationSeconds % 3600) / 60:D2}:{DurationSeconds % 60:D2}"
                : $"{DurationSeconds / 60}:{DurationSeconds % 60:D2}")
            : "--:--";

    public string Subtitle => string.IsNullOrWhiteSpace(Author)
        ? $"{Provider} · {Kind}"
        : $"{Author}  ·  {Provider}";
}

public sealed class MediaDownloadOptions
{
    public string VideoFormat { get; set; } = "mp4";         // mp4, mkv, webm, original
    public string VideoQuality { get; set; } = "best";       // best, 2160, 1440, 1080, 720, 480
    public string VideoCodec { get; set; } = "auto";         // auto, avc1, hevc, vp9, av01
    public string ImageFormat { get; set; } = "original";    // original, jpg, png, webp
    public bool EmbedThumbnail { get; set; } = true;
    public bool SaveThumbnail { get; set; } = false;
    public bool EmbedMetadata { get; set; } = true;
    public bool EmbedSubtitles { get; set; } = false;
    public bool SaveSubtitles { get; set; } = false;
    public string SubtitleLangs { get; set; } = "en.*";
    public bool UseAria2c { get; set; } = false;
    public bool DownloadPlaylist { get; set; } = true;
    public bool AutoAddToGallery { get; set; } = true;
    public string VideoOutputDirectory { get; set; } = "";
    public string ImageOutputDirectory { get; set; } = "";
}

public sealed class MediaDownloadProgress
{
    public double Percent { get; init; }
    public string Stage { get; init; } = "";
}

public sealed class MediaDownloadOutcome
{
    public bool Success { get; init; }
    public string? OutputPath { get; init; }
    public string Summary { get; init; } = "";
    public string? Error { get; init; }
}

/// <summary>
/// Unified Image &amp; Video search and download service for Medialux (audio-only mode excluded).
/// </summary>
public sealed class MediaDownloadService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex YtDlpPercentRegex = new(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    private static readonly Regex ImageExtRegex = new(@"\.(jpg|jpeg|png|webp|gif|bmp|avif)(\?.*)?$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex OgImageRegex = new(@"<meta[^>]+(?:property|name)=[""'](?:og:image|twitter:image)[""'][^>]+content=[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlTitleRegex = new(@"<title[^>]*>([^<]+)</title>", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) Medialux/1.0");
        return client;
    }

    public static string ManagedToolsDir
    {
        get
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var dir = Path.Combine(baseDir, "Medialux", "tools");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string? FindExecutable(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        string managed = Path.Combine(ManagedToolsDir, exe);
        if (File.Exists(managed)) return managed;

        // Also check Musify's managed tools dir if already installed on this machine
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localApp))
        {
            string shared = Path.Combine(localApp, "Musify", "tools", exe);
            if (File.Exists(shared)) return shared;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), exe);
            if (File.Exists(candidate)) return candidate;
        }
        if (!OperatingSystem.IsWindows())
        {
            foreach (var fallback in new[] { "/usr/bin/" + exe, "/usr/local/bin/" + exe, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", exe) })
                if (File.Exists(fallback)) return fallback;
        }
        return null;
    }

    public bool HasYtDlp => FindExecutable("yt-dlp") != null;
    public bool HasFfmpeg => FindExecutable("ffmpeg") != null;

    public async Task<string> EnsureYtDlpAsync(IProgress<MediaDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        if (FindExecutable("yt-dlp") is { } existing) return existing;

        string asset = OperatingSystem.IsWindows() ? "yt-dlp.exe"
            : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
            : "yt-dlp_linux";
        string url = $"https://github.com/yt-dlp/yt-dlp/releases/latest/download/{asset}";
        string dest = Path.Combine(ManagedToolsDir, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        string tmp = dest + ".part";

        progress?.Report(new MediaDownloadProgress { Percent = 5, Stage = "Downloading yt-dlp..." });
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? -1;
        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
        await using (var dst = File.Create(tmp))
        {
            var buf = new byte[65536];
            long readTotal = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (total > 0)
                    progress?.Report(new MediaDownloadProgress { Percent = Math.Min(99, readTotal * 100.0 / total), Stage = $"Downloading yt-dlp ({readTotal * 100 / total}%)..." });
            }
        }
        File.Move(tmp, dest, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(dest,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }
            catch { }
        }
        progress?.Report(new MediaDownloadProgress { Percent = 100, Stage = "yt-dlp installed" });
        return dest;
    }

    // ── Search & URL Resolution (Video & Image ONLY) ──

    public async Task<List<OnlineMediaResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(query)) return new();

        if (Uri.TryCreate(query, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var plMatch = Regex.Match(query, @"[?&]list=([A-Za-z0-9_-]{10,})");
            if (plMatch.Success && (query.Contains("youtube.com/playlist", StringComparison.OrdinalIgnoreCase)
                || query.Contains("music.youtube.com/playlist", StringComparison.OrdinalIgnoreCase)))
            {
                var plItems = await ResolveYouTubePlaylistAsync(plMatch.Groups[1].Value, ct);
                if (plItems.Count > 0) return plItems;
            }

            if (await IsDirectImageUrlAsync(query, ct))
            {
                return [new OnlineMediaResult
                {
                    Id = query,
                    Provider = "Image",
                    Kind = OnlineMediaKind.Image,
                    Title = FileNameFromUrl(query),
                    Author = uri.Host.Replace("www.", ""),
                    ThumbnailUrl = query,
                    SourceUrl = query,
                }];
            }

            var resolved = await ResolveUrlAsync(query, ct);
            return resolved != null ? [resolved] : new();
        }

        return await SearchYouTubeVideosAsync(query, ct);
    }

    private async Task<bool> IsDirectImageUrlAsync(string url, CancellationToken ct)
    {
        if (ImageExtRegex.IsMatch(url)) return true;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await Http.SendAsync(req, ct);
            var ctHeader = resp.Content.Headers.ContentType?.MediaType ?? "";
            return ctHeader.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private async Task<OnlineMediaResult?> ResolveUrlAsync(string url, CancellationToken ct)
    {
        string lower = url.ToLowerInvariant();
        bool likelyVideo = lower.Contains("youtube.com") || lower.Contains("youtu.be")
            || lower.Contains("tiktok.com") || lower.Contains("vimeo.com")
            || lower.Contains("instagram.com/reel") || lower.Contains("twitter.com")
            || lower.Contains("x.com") || lower.Contains("reddit.com")
            || lower.Contains("twitch.tv") || lower.Contains("dailymotion.com")
            || lower.Contains("bilibili.com") || lower.Contains("facebook.com");

        try
        {
            string oembed = $"https://noembed.com/embed?url={Uri.EscapeDataString(url)}";
            using var resp = await Http.GetAsync(oembed, ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                string title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(title))
                {
                    return new OnlineMediaResult
                    {
                        Id = url,
                        Provider = root.TryGetProperty("provider_name", out var p) ? (p.GetString() ?? "Video") : "Video",
                        Kind = OnlineMediaKind.Video,
                        Title = title,
                        Author = root.TryGetProperty("author_name", out var a) ? (a.GetString() ?? "") : "",
                        ThumbnailUrl = root.TryGetProperty("thumbnail_url", out var th) ? (th.GetString() ?? "") : "",
                        SourceUrl = url,
                    };
                }
            }
        }
        catch { }

        if (!likelyVideo)
        {
            try
            {
                string html = await Http.GetStringAsync(url, ct);
                var im = OgImageRegex.Match(html);
                if (im.Success)
                {
                    string imgUrl = im.Groups[1].Value;
                    var tm = HtmlTitleRegex.Match(html);
                    string title = tm.Success ? WebUtility.HtmlDecode(tm.Groups[1].Value.Trim()) : FileNameFromUrl(imgUrl);
                    return new OnlineMediaResult
                    {
                        Id = imgUrl,
                        Provider = "Image",
                        Kind = OnlineMediaKind.Image,
                        Title = string.IsNullOrWhiteSpace(title) ? FileNameFromUrl(imgUrl) : title,
                        Author = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "Web",
                        ThumbnailUrl = imgUrl,
                        SourceUrl = imgUrl,
                    };
                }
            }
            catch { }
        }

        return new OnlineMediaResult
        {
            Id = url,
            Provider = "Video",
            Kind = OnlineMediaKind.Video,
            Title = url,
            Author = Uri.TryCreate(url, UriKind.Absolute, out var u2) ? u2.Host.Replace("www.", "") : "Web",
            SourceUrl = url,
        };
    }

    private async Task<List<OnlineMediaResult>> ResolveYouTubePlaylistAsync(string listId, CancellationToken ct)
    {
        var results = new List<OnlineMediaResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? continuation = null;
        try
        {
            for (int page = 0; page < 5; page++)
            {
                string payload = continuation == null
                    ? $"{{\"browseId\":\"VL{listId}\",\"context\":{{\"client\":{{\"clientName\":\"WEB\",\"clientVersion\":\"2.20241101.00.00\",\"hl\":\"en\",\"gl\":\"US\"}}}}}}"
                    : $"{{\"continuation\":{JsonSerializer.Serialize(continuation)},\"context\":{{\"client\":{{\"clientName\":\"WEB\",\"clientVersion\":\"2.20241101.00.00\",\"hl\":\"en\",\"gl\":\"US\"}}}}}}";
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/browse?prettyPrint=false")
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                using var resp = await Http.SendAsync(req, ct);
                if (!resp.IsSuccessStatusCode) break;
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                string? nextCont = null;
                CollectYouTubeItems(doc.RootElement, results, seen, ref nextCont);
                continuation = nextCont;
                if (string.IsNullOrWhiteSpace(continuation)) break;
            }
        }
        catch { }
        return results;
    }

    private async Task<List<OnlineMediaResult>> SearchYouTubeVideosAsync(string query, CancellationToken ct)
    {
        var results = new List<OnlineMediaResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string payload = $"{{\"query\":{JsonSerializer.Serialize(query)},\"context\":{{\"client\":{{\"clientName\":\"WEB\",\"clientVersion\":\"2.20241101.00.00\",\"hl\":\"en\",\"gl\":\"US\"}}}}}}";
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://www.youtube.com/youtubei/v1/search?prettyPrint=false")
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return results;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            string? dummy = null;
            CollectYouTubeItems(doc.RootElement, results, seen, ref dummy);
        }
        catch { }
        return results;
    }

    private static void CollectYouTubeItems(JsonElement node, List<OnlineMediaResult> outList, HashSet<string> seen, ref string? nextCont)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in node.EnumerateArray()) CollectYouTubeItems(el, outList, seen, ref nextCont);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;

        if (node.TryGetProperty("videoRenderer", out var vr) && vr.ValueKind == JsonValueKind.Object)
        {
            string vid = vr.TryGetProperty("videoId", out var vidEl) ? (vidEl.GetString() ?? "") : "";
            if (vid.Length == 11 && seen.Add(vid))
            {
                string title = ExtractRuns(vr, "title");
                string author = ExtractRuns(vr, "ownerText");
                if (string.IsNullOrWhiteSpace(author)) author = ExtractRuns(vr, "longBylineText");
                int dur = ParseDuration(ExtractRuns(vr, "lengthText"));
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new OnlineMediaResult
                    {
                        Id = vid,
                        Provider = "YouTube",
                        Kind = OnlineMediaKind.Video,
                        Title = title,
                        Author = string.IsNullOrWhiteSpace(author) ? "YouTube" : author,
                        DurationSeconds = dur,
                        ThumbnailUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg",
                        SourceUrl = $"https://www.youtube.com/watch?v={vid}",
                    });
                }
            }
            return;
        }

        if (node.TryGetProperty("lockupViewModel", out var lvm) && lvm.ValueKind == JsonValueKind.Object)
        {
            string vid = lvm.TryGetProperty("contentId", out var cid) ? (cid.GetString() ?? "") : "";
            if (vid.Length == 11 && seen.Add(vid))
            {
                string title = "", author = "";
                if (lvm.TryGetProperty("metadata", out var m) && m.TryGetProperty("lockupMetadataViewModel", out var lm))
                {
                    if (lm.TryGetProperty("title", out var t) && t.TryGetProperty("content", out var tc))
                        title = tc.GetString() ?? "";
                    if (lm.TryGetProperty("image", out var im) && im.TryGetProperty("decoratedAvatarViewModel", out var dav)
                        && dav.TryGetProperty("a11yLabel", out var a11y))
                    {
                        var s = a11y.GetString() ?? "";
                        if (s.StartsWith("Go to channel ", StringComparison.Ordinal))
                            author = s["Go to channel ".Length..].Trim();
                    }
                }
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new OnlineMediaResult
                    {
                        Id = vid,
                        Provider = "YouTube",
                        Kind = OnlineMediaKind.Video,
                        Title = title,
                        Author = string.IsNullOrWhiteSpace(author) ? "YouTube" : author,
                        ThumbnailUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg",
                        SourceUrl = $"https://www.youtube.com/watch?v={vid}",
                    });
                }
            }
            return;
        }

        if (node.TryGetProperty("playlistVideoRenderer", out var pvr) && pvr.ValueKind == JsonValueKind.Object)
        {
            string vid = pvr.TryGetProperty("videoId", out var vidEl) ? (vidEl.GetString() ?? "") : "";
            if (!string.IsNullOrWhiteSpace(vid) && seen.Add(vid))
            {
                string title = ExtractRuns(pvr, "title");
                string author = ExtractRuns(pvr, "shortBylineText");
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new OnlineMediaResult
                    {
                        Id = vid,
                        Provider = "YouTube",
                        Kind = OnlineMediaKind.Video,
                        Title = title,
                        Author = string.IsNullOrWhiteSpace(author) ? "YouTube" : author,
                        ThumbnailUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg",
                        SourceUrl = $"https://www.youtube.com/watch?v={vid}",
                    });
                }
            }
            return;
        }

        if (nextCont == null && node.TryGetProperty("continuationCommand", out var cc) && cc.TryGetProperty("token", out var tok))
        {
            var tk = tok.GetString();
            if (!string.IsNullOrWhiteSpace(tk)) nextCont = tk;
        }

        foreach (var prop in node.EnumerateObject())
            CollectYouTubeItems(prop.Value, outList, seen, ref nextCont);
    }

    // ── Download Pipeline (Image & Video ONLY) ──

    public async Task<MediaDownloadOutcome> DownloadMediaAsync(
        OnlineMediaResult item,
        MediaDownloadOptions options,
        IProgress<MediaDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            if (item.Kind == OnlineMediaKind.Image)
                return await DownloadImageAsync(item, options, progress, ct);
            return await DownloadVideoAsync(item, options, progress, ct);
        }
        catch (OperationCanceledException)
        {
            return new MediaDownloadOutcome { Success = false, Error = "Canceled" };
        }
        catch (Exception ex)
        {
            return new MediaDownloadOutcome { Success = false, Error = ex.Message };
        }
    }

    private async Task<MediaDownloadOutcome> DownloadImageAsync(
        OnlineMediaResult item,
        MediaDownloadOptions options,
        IProgress<MediaDownloadProgress>? progress,
        CancellationToken ct)
    {
        var ds = MediaDownloadSettings.Load();
        string outDir = !string.IsNullOrWhiteSpace(options.ImageOutputDirectory) ? options.ImageOutputDirectory : ds.ImageFolder;
        if (ds.SaveToSubdirectory && !string.IsNullOrWhiteSpace(item.Author))
            outDir = Path.Combine(outDir, SanitizeFileName(item.Author));
        Directory.CreateDirectory(outDir);

        progress?.Report(new MediaDownloadProgress { Percent = 10, Stage = "Downloading image..." });
        using var resp = await Http.GetAsync(item.SourceUrl, ct);
        resp.EnsureSuccessStatusCode();
        var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
        if (bytes.Length < 64) throw new InvalidOperationException("Downloaded image is empty.");

        string detectedExt = ExtFromUrl(item.SourceUrl, "jpg");
        var ctType = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (ctType.Contains("png", StringComparison.OrdinalIgnoreCase)) detectedExt = "png";
        else if (ctType.Contains("webp", StringComparison.OrdinalIgnoreCase)) detectedExt = "webp";
        else if (ctType.Contains("gif", StringComparison.OrdinalIgnoreCase)) detectedExt = "gif";
        else if (ctType.Contains("jpeg", StringComparison.OrdinalIgnoreCase)) detectedExt = "jpg";

        string targetFmt = (options.ImageFormat ?? "original").ToLowerInvariant();
        string finalExt = targetFmt == "original" ? detectedExt : targetFmt;
        string baseName = SanitizeFileName(string.IsNullOrWhiteSpace(item.Title) ? FileNameFromUrl(item.SourceUrl) : item.Title);
        string finalPath = UniquePath(Path.Combine(outDir, baseName + "." + finalExt));

        progress?.Report(new MediaDownloadProgress { Percent = 75, Stage = $"Saving {finalExt.ToUpperInvariant()}..." });
        string? ffmpeg = FindExecutable("ffmpeg");
        if (targetFmt != "original" && targetFmt != detectedExt && detectedExt != "gif" && ffmpeg != null)
        {
            string tmp = Path.Combine(Path.GetTempPath(), $"medialux_img_{Guid.NewGuid():N}.{detectedExt}");
            try
            {
                await File.WriteAllBytesAsync(tmp, bytes, ct);
                var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
                psi.ArgumentList.Add("-y");
                psi.ArgumentList.Add("-i");
                psi.ArgumentList.Add(tmp);
                psi.ArgumentList.Add(finalPath);
                using var p = Process.Start(psi);
                if (p != null) await p.WaitForExitAsync(ct);
                if (!File.Exists(finalPath)) await File.WriteAllBytesAsync(finalPath, bytes, ct);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }
        else
        {
            await File.WriteAllBytesAsync(finalPath, bytes, ct);
        }

        progress?.Report(new MediaDownloadProgress { Percent = 100, Stage = "Completed" });
        return new MediaDownloadOutcome { Success = true, OutputPath = finalPath, Summary = $"IMAGE · {finalExt.ToUpperInvariant()}" };
    }

    private async Task<MediaDownloadOutcome> DownloadVideoAsync(
        OnlineMediaResult item,
        MediaDownloadOptions options,
        IProgress<MediaDownloadProgress>? progress,
        CancellationToken ct)
    {
        string ytdlp = FindExecutable("yt-dlp") ?? await EnsureYtDlpAsync(progress, ct);
        var ds = MediaDownloadSettings.Load();
        string outDir = !string.IsNullOrWhiteSpace(options.VideoOutputDirectory) ? options.VideoOutputDirectory : ds.VideoFolder;
        if (ds.SaveToSubdirectory && !string.IsNullOrWhiteSpace(item.Author))
            outDir = Path.Combine(outDir, SanitizeFileName(item.Author));
        Directory.CreateDirectory(outDir);

        string safeBase = SanitizeFileName(string.IsNullOrWhiteSpace(item.Title) ? "video" : item.Title);
        string container = !string.IsNullOrWhiteSpace(options.VideoFormat) && !options.VideoFormat.Equals("original", StringComparison.OrdinalIgnoreCase)
            ? options.VideoFormat.ToLowerInvariant()
            : "mp4";
        string placeholder = UniquePath(Path.Combine(outDir, safeBase + "." + container));
        string stem = Path.Combine(outDir, Path.GetFileNameWithoutExtension(placeholder));
        string outTemplate = stem + ".%(ext)s";
        string formatSpec = BuildVideoFormatSpec(options.VideoQuality, options.VideoFormat, options.VideoCodec);

        string? jsRuntime = FindExecutable("deno") != null ? "deno"
            : FindExecutable("node") != null ? "node"
            : FindExecutable("bun") != null ? "bun"
            : null;

        var strategies = new (string Client, string Stage)[]
        {
            ("youtube:player_client=default,tv_embedded,android_vr", "Downloading video..."),
            ("youtube:player_client=android_vr,ios,web_safari", "Retrying with alternate client..."),
            ("youtube:player_client=mweb,android,web", "Retrying with alternate client..."),
        };

        string? lastErr = null;
        foreach (var (client, stage) in strategies)
        {
            progress?.Report(new MediaDownloadProgress { Percent = 8, Stage = stage });
            var psi = new ProcessStartInfo(ytdlp)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add(formatSpec);
            if (!options.DownloadPlaylist) psi.ArgumentList.Add("--no-playlist");
            psi.ArgumentList.Add("--continue");
            psi.ArgumentList.Add("--newline");
            if (!ds.DetailedOutput) psi.ArgumentList.Add("--no-warnings");
            if (!string.IsNullOrWhiteSpace(jsRuntime))
            {
                psi.ArgumentList.Add("--js-runtimes");
                psi.ArgumentList.Add(jsRuntime);
            }
            psi.ArgumentList.Add("--extractor-args");
            psi.ArgumentList.Add(client);
            if (!options.VideoFormat.Equals("original", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("--merge-output-format");
                psi.ArgumentList.Add(container);
            }
            if (options.EmbedMetadata) psi.ArgumentList.Add("--embed-metadata");
            if (options.EmbedThumbnail) psi.ArgumentList.Add("--embed-thumbnail");
            if (options.SaveThumbnail) psi.ArgumentList.Add("--write-thumbnail");
            if (options.EmbedSubtitles)
            {
                psi.ArgumentList.Add("--embed-subs");
                psi.ArgumentList.Add("--sub-langs");
                psi.ArgumentList.Add(string.IsNullOrWhiteSpace(options.SubtitleLangs) ? "en.*" : options.SubtitleLangs);
            }
            if (options.SaveSubtitles)
            {
                psi.ArgumentList.Add("--write-subs");
                psi.ArgumentList.Add("--sub-langs");
                psi.ArgumentList.Add(string.IsNullOrWhiteSpace(options.SubtitleLangs) ? "en.*" : options.SubtitleLangs);
            }

            var extraFlags = new List<string>();
            ds.AppendYtDlpFlags(extraFlags);
            foreach (var f in extraFlags) psi.ArgumentList.Add(f);
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(outTemplate);
            psi.ArgumentList.Add(item.SourceUrl);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
            var err = new StringBuilder();
            string? lastOut = null;
            using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

            var errTask = Task.Run(async () =>
            {
                while (await proc.StandardError.ReadLineAsync(ct) is { } line) err.AppendLine(line);
            }, ct);

            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line)) lastOut = line.Trim();
                var m = YtDlpPercentRegex.Match(line);
                if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out double pct))
                    progress?.Report(new MediaDownloadProgress { Percent = 10 + pct * 0.85, Stage = $"Downloading video ({pct:0}%)..." });
            }

            await proc.WaitForExitAsync(ct);
            try { await errTask; } catch { }

            string? saved = File.Exists(placeholder) && new FileInfo(placeholder).Length > 1024
                ? placeholder
                : FindByStem(outDir, Path.GetFileNameWithoutExtension(placeholder));
            if (saved != null)
            {
                progress?.Report(new MediaDownloadProgress { Percent = 100, Stage = "Completed" });
                string ext = Path.GetExtension(saved).TrimStart('.').ToUpperInvariant();
                return new MediaDownloadOutcome { Success = true, OutputPath = saved, Summary = $"VIDEO · {ext}" };
            }

            var errStr = err.ToString().Trim();
            lastErr = !string.IsNullOrWhiteSpace(errStr)
                ? (errStr.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? errStr)
                : (!string.IsNullOrWhiteSpace(lastOut) ? lastOut : $"Exit code {proc.ExitCode}");
        }

        throw new InvalidOperationException($"yt-dlp failed: {lastErr ?? "No video stream found"}");
    }

    private static string BuildVideoFormatSpec(string quality, string format, string codec)
    {
        string height = quality is "2160" or "1440" or "1080" or "720" or "480" ? $"[height<={quality}]" : "";
        string vcodec = codec?.ToLowerInvariant() switch
        {
            "avc1" => "[vcodec^=avc1]",
            "hevc" => "[vcodec^=hev1]",
            "vp9" => "[vcodec^=vp9]",
            "av01" => "[vcodec^=av01]",
            _ => "",
        };
        if (format.Equals("mp4", StringComparison.OrdinalIgnoreCase))
            return $"bestvideo{height}{vcodec}[ext=mp4]+bestaudio[ext=m4a]/bestvideo{height}+bestaudio/best{height}/best";
        if (format.Equals("webm", StringComparison.OrdinalIgnoreCase))
            return $"bestvideo{height}{vcodec}[ext=webm]+bestaudio[ext=webm]/bestvideo{height}+bestaudio/best{height}/best";
        return $"bestvideo{height}{vcodec}+bestaudio/best{height}/best";
    }

    private static string? FindByStem(string dir, string stem)
    {
        foreach (var f in Directory.EnumerateFiles(dir, stem + ".*"))
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is ".part" or ".ytdl" or ".jpg" or ".webp" or ".png" or ".vtt" or ".srt") continue;
            if (new FileInfo(f).Length > 1024) return f;
        }
        return null;
    }

    private static string ExtractRuns(JsonElement parent, string prop)
    {
        if (!parent.TryGetProperty(prop, out var el)) return "";
        if (el.TryGetProperty("simpleText", out var st)) return st.GetString() ?? "";
        if (el.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var r in runs.EnumerateArray())
                if (r.TryGetProperty("text", out var t)) sb.Append(t.GetString());
            return sb.ToString().Trim();
        }
        return "";
    }

    private static int ParseDuration(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        int sec = 0;
        foreach (var part in text.Trim().Split(':'))
        {
            if (!int.TryParse(part.Trim(), out int v)) return 0;
            sec = sec * 60 + v;
        }
        return sec;
    }

    private static string FileNameFromUrl(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u))
        {
            var name = Path.GetFileNameWithoutExtension(u.AbsolutePath);
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        return "image_" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    private static string ExtFromUrl(string url, string fallback)
    {
        var m = ImageExtRegex.Match(url);
        if (m.Success)
        {
            var e = m.Groups[1].Value.ToLowerInvariant();
            return e == "jpeg" ? "jpg" : e;
        }
        return fallback;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c)).Trim().Trim('.');
        if (cleaned.Length == 0) cleaned = "media";
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = Path.GetDirectoryName(path)!;
        string stem = Path.GetFileNameWithoutExtension(path);
        string ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            string candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
