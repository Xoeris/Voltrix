using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using XIME.Media;

namespace Musify.Core;

public enum DownloadAudioFormat
{
    Mp3,
    M4a,
    Flac,
    Opus,
    Ogg,
    Wav,
    /// <summary>Keeps the downloaded stream exactly as the source sent it (no re-encode), in a matching container.</summary>
    Original,
}

public enum DownloadAudioQuality
{
    Best,
    Kbps320,
    Kbps256,
    Kbps192,
    Kbps128,
}

public sealed class MusicDownloadOptions
{
    public DownloadAudioFormat Format { get; set; } = DownloadAudioFormat.Original;
    public DownloadAudioQuality Quality { get; set; } = DownloadAudioQuality.Kbps320;
    public bool EmbedAlbumArt { get; set; } = true;
    public bool CropAlbumArtSquare { get; set; } = true;
    public bool SaveCoverFile { get; set; } = false;
    public bool EmbedMetadata { get; set; } = true;
    public bool FetchLyrics { get; set; } = true;
    public bool SaveLrcSidecar { get; set; } = true;
    public bool EmbedLyricsInMetadata { get; set; } = true;
    public bool AutoAddToLibrary { get; set; } = true;
    public string OutputDirectory { get; set; } = "";
}

public sealed class FetchedLyrics
{
    public string? SyncedLyrics { get; set; }
    public string? PlainLyrics { get; set; }
    public bool IsInstrumental { get; set; }
    public string Provider { get; set; } = "";

    public bool HasAny => IsInstrumental
        || !string.IsNullOrWhiteSpace(SyncedLyrics)
        || !string.IsNullOrWhiteSpace(PlainLyrics);
}

public sealed class DownloadProgressReport
{
    public double Percent { get; init; }
    public string Stage { get; init; } = "";
}

public sealed class MusicDownloadOutcome
{
    public bool Success { get; init; }
    public string? OutputPath { get; init; }
    public string? LrcPath { get; init; }
    public bool LyricsEmbedded { get; init; }
    public bool ArtworkEmbedded { get; init; }
    public string Summary { get; init; } = "";
    public string? Error { get; init; }
}

/// <summary>
/// Unified music search, download, lyrics (LRCLIB + Netease), artwork cropping, and metadata tagging engine.
/// Combines proven strategies from Metadator (Deezer/iTunes metadata), Seal (yt-dlp + square artwork + audio presets),
/// SongSync (multi-provider lyrics), and lrcget (LRCLIB exact/v2/v1 search + .lrc sidecar + embedded metadata lyrics).
/// </summary>
public sealed class MusicDownloadService
{
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly Regex YtDlpPercentRegex = new(@"\[download\]\s+(\d+(?:\.\d+)?)%", RegexOptions.Compiled);
    private static readonly Regex StripTimestampRegex = new(@"\[\d{1,2}:\d{2}(?:[.:]\d{1,3})?\]\s*", RegexOptions.Compiled);

    private static readonly string[] PipedInstances =
    [
        "https://pipedapi.kavin.rocks",
        "https://pipedapi.adminforge.de",
        "https://api.piped.private.coffee",
    ];

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            AllowAutoRedirect = true,
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Musify/1.0");
        return client;
    }

    public static string ManagedToolsDir
    {
        get
        {
            var baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(baseDir))
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var dir = Path.Combine(baseDir, "Musify", "tools");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string DefaultDownloadFolder(AppSettings settings)
    {
        var first = settings.MusicFolders.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f));
        if (!string.IsNullOrWhiteSpace(first)) return first;
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (string.IsNullOrWhiteSpace(music))
            music = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        var dir = Path.Combine(music, "Musify Downloads");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string? FindExecutable(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        string managed = Path.Combine(ManagedToolsDir, exe);
        if (File.Exists(managed)) return managed;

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

    /// <summary>Downloads the official standalone yt-dlp binary into Musify's managed tools directory.</summary>
    public async Task<string> EnsureYtDlpAsync(IProgress<DownloadProgressReport>? progress = null, CancellationToken ct = default)
    {
        if (FindExecutable("yt-dlp") is { } existing) return existing;

        string asset = OperatingSystem.IsWindows() ? "yt-dlp.exe"
            : OperatingSystem.IsMacOS() ? "yt-dlp_macos"
            : "yt-dlp_linux";
        string url = $"https://github.com/yt-dlp/yt-dlp/releases/latest/download/{asset}";
        string dest = Path.Combine(ManagedToolsDir, OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp");
        string tmp = dest + ".part";

        progress?.Report(new DownloadProgressReport { Percent = 5, Stage = "Downloading yt-dlp..." });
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
                    progress?.Report(new DownloadProgressReport { Percent = Math.Min(99, readTotal * 100.0 / total), Stage = $"Downloading yt-dlp ({readTotal * 100 / total}%)..." });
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
        progress?.Report(new DownloadProgressReport { Percent = 100, Stage = "yt-dlp installed" });
        return dest;
    }

    // ── Multi-source Search (Metadator-inspired Deezer + iTunes + Direct URL) ──

    public async Task<List<OnlineTrackResult>> SearchAsync(string query, CancellationToken ct = default)
    {
        query = (query ?? "").Trim();
        if (string.IsNullOrWhiteSpace(query)) return new();

        if (SpotifyYouTubeMatcher.IsSpotifyUrl(query))
        {
            return await SpotifyYouTubeMatcher.ResolveSpotifyUrlAsync(query, ct);
        }

        if (Uri.TryCreate(query, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            var plMatch = Regex.Match(query, @"[?&]list=([A-Za-z0-9_-]{10,})");
            if (plMatch.Success && (query.Contains("youtube.com/playlist", StringComparison.OrdinalIgnoreCase)
                || query.Contains("music.youtube.com/playlist", StringComparison.OrdinalIgnoreCase)))
            {
                var plTracks = await ResolveYouTubePlaylistInnerTubeAsync(plMatch.Groups[1].Value, ct);
                if (plTracks.Count > 0) return plTracks;
            }
            var direct = await ResolveDirectUrlAsync(query, ct);
            return direct != null ? [direct] : new();
        }

        var deezerTask = SearchDeezerAsync(query, ct);
        var itunesTask = SearchItunesAsync(query, ct);
        await Task.WhenAll(deezerTask, itunesTask);

        var merged = new List<OnlineTrackResult>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<OnlineTrackResult> items)
        {
            foreach (var item in items)
            {
                string key = $"{NormalizeKey(item.Title)}|{NormalizeKey(item.Artist)}";
                if (seen.Add(key)) merged.Add(item);
            }
        }

        AddRange(await deezerTask);
        AddRange(await itunesTask);
        return SpotifyYouTubeMatcher.FilterCleanSearchResults(merged, query);
    }

    private async Task<List<OnlineTrackResult>> ResolveYouTubePlaylistInnerTubeAsync(string listId, CancellationToken ct)
    {
        var results = new List<OnlineTrackResult>();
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
                CollectYouTubePlaylistItems(doc.RootElement, results, seen, ref nextCont);
                continuation = nextCont;
                if (string.IsNullOrWhiteSpace(continuation)) break;
            }
        }
        catch { }
        return results;
    }

    private static void CollectYouTubePlaylistItems(JsonElement node, List<OnlineTrackResult> outList, HashSet<string> seen, ref string? nextCont)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in node.EnumerateArray())
                CollectYouTubePlaylistItems(el, outList, seen, ref nextCont);
            return;
        }
        if (node.ValueKind != JsonValueKind.Object) return;

        if (node.TryGetProperty("lockupViewModel", out var lvm) && lvm.ValueKind == JsonValueKind.Object)
        {
            string vid = lvm.TryGetProperty("contentId", out var cid) ? (cid.GetString() ?? "") : "";
            if (vid.Length == 11 && seen.Add(vid))
            {
                string title = "";
                string artist = "";
                if (lvm.TryGetProperty("metadata", out var m) && m.TryGetProperty("lockupMetadataViewModel", out var lm))
                {
                    if (lm.TryGetProperty("title", out var t) && t.TryGetProperty("content", out var tc))
                        title = tc.GetString() ?? "";
                    if (lm.TryGetProperty("image", out var im) && im.TryGetProperty("decoratedAvatarViewModel", out var dav)
                        && dav.TryGetProperty("a11yLabel", out var a11y))
                    {
                        var s = a11y.GetString() ?? "";
                        if (s.StartsWith("Go to channel ", StringComparison.Ordinal))
                            artist = s["Go to channel ".Length..].Trim();
                    }
                }
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new OnlineTrackResult
                    {
                        Id = vid,
                        Provider = "YouTube",
                        Title = title,
                        Artist = string.IsNullOrWhiteSpace(artist) ? "YouTube Music" : artist,
                        ArtworkUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg",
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
                string title = "";
                if (pvr.TryGetProperty("title", out var tEl))
                {
                    if (tEl.TryGetProperty("runs", out var runs) && runs.GetArrayLength() > 0 && runs[0].TryGetProperty("text", out var txt))
                        title = txt.GetString() ?? "";
                    else if (tEl.TryGetProperty("simpleText", out var st))
                        title = st.GetString() ?? "";
                }
                string artist = "YouTube Music";
                if (pvr.TryGetProperty("shortBylineText", out var sb) && sb.TryGetProperty("runs", out var ar) && ar.GetArrayLength() > 0 && ar[0].TryGetProperty("text", out var at))
                    artist = at.GetString() ?? "YouTube Music";
                if (!string.IsNullOrWhiteSpace(title))
                {
                    outList.Add(new OnlineTrackResult
                    {
                        Id = vid,
                        Provider = "YouTube",
                        Title = title,
                        Artist = artist,
                        ArtworkUrl = $"https://i.ytimg.com/vi/{vid}/hqdefault.jpg",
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
            CollectYouTubePlaylistItems(prop.Value, outList, seen, ref nextCont);
    }

    private async Task<OnlineTrackResult?> ResolveDirectUrlAsync(string url, CancellationToken ct)
    {
        // Fast oEmbed metadata lookup for YouTube / YouTube Music / SoundCloud links
        try
        {
            string oembed = $"https://noembed.com/embed?url={Uri.EscapeDataString(url)}";
            using var resp = await Http.GetAsync(oembed, ct);
            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var root = doc.RootElement;
                string rawTitle = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                string author = root.TryGetProperty("author_name", out var a) ? a.GetString() ?? "" : "";
                string thumb = root.TryGetProperty("thumbnail_url", out var th) ? th.GetString() ?? "" : "";
                if (!string.IsNullOrWhiteSpace(rawTitle))
                {
                    var (artist, title) = SplitArtistTitle(rawTitle, author);
                    return new OnlineTrackResult
                    {
                        Id = url,
                        Provider = "Direct URL",
                        Title = title,
                        Artist = artist,
                        AlbumArtist = artist,
                        ArtworkUrl = thumb,
                        SourceUrl = url,
                    };
                }
            }
        }
        catch { }

        return new OnlineTrackResult
        {
            Id = url,
            Provider = "Direct URL",
            Title = url,
            Artist = "Unknown Artist",
            SourceUrl = url,
        };
    }

    private async Task<List<OnlineTrackResult>> SearchDeezerAsync(string query, CancellationToken ct)
    {
        var list = new List<OnlineTrackResult>();
        try
        {
            string url = $"https://api.deezer.com/search?q={Uri.EscapeDataString(query)}&limit=18";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return list;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in data.EnumerateArray())
            {
                string title = item.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;

                string artist = item.TryGetProperty("artist", out var ar) && ar.TryGetProperty("name", out var arn) ? arn.GetString() ?? "" : "";
                string album = "", art = "";
                if (item.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object)
                {
                    if (al.TryGetProperty("title", out var alt)) album = alt.GetString() ?? "";
                    if (al.TryGetProperty("cover_xl", out var cx) && !string.IsNullOrWhiteSpace(cx.GetString())) art = cx.GetString()!;
                    else if (al.TryGetProperty("cover_big", out var cb) && !string.IsNullOrWhiteSpace(cb.GetString())) art = cb.GetString()!;
                    else if (al.TryGetProperty("cover_medium", out var cm) && !string.IsNullOrWhiteSpace(cm.GetString())) art = cm.GetString()!;
                }
                int dur = item.TryGetProperty("duration", out var d) && d.TryGetInt32(out var dv) ? dv : 0;
                int trackPos = item.TryGetProperty("track_position", out var tp) && tp.TryGetInt32(out var tpv) ? tpv : 0;
                string id = item.TryGetProperty("id", out var idEl) ? idEl.ToString() : Guid.NewGuid().ToString("N");

                list.Add(new OnlineTrackResult
                {
                    Id = "dz:" + id,
                    Provider = "Deezer",
                    Title = title.Trim(),
                    Artist = artist.Trim(),
                    Album = album.Trim(),
                    AlbumArtist = artist.Trim(),
                    TrackNumber = trackPos,
                    DurationSeconds = dur,
                    ArtworkUrl = art,
                });
            }
        }
        catch { }
        return list;
    }

    private async Task<List<OnlineTrackResult>> SearchItunesAsync(string query, CancellationToken ct)
    {
        var list = new List<OnlineTrackResult>();
        try
        {
            string url = $"https://itunes.apple.com/search?media=music&entity=song&limit=15&term={Uri.EscapeDataString(query)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return list;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) return list;

            foreach (var item in results.EnumerateArray())
            {
                string title = item.TryGetProperty("trackName", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(title)) continue;
                string artist = item.TryGetProperty("artistName", out var a) ? a.GetString() ?? "" : "";
                string album = item.TryGetProperty("collectionName", out var c) ? c.GetString() ?? "" : "";
                string genre = item.TryGetProperty("primaryGenreName", out var g) ? g.GetString() ?? "" : "";
                string rel = item.TryGetProperty("releaseDate", out var r) ? r.GetString() ?? "" : "";
                string year = rel.Length >= 4 ? rel[..4] : "";
                int durMs = item.TryGetProperty("trackTimeMillis", out var dm) && dm.TryGetInt32(out var dmv) ? dmv : 0;
                int trackNo = item.TryGetProperty("trackNumber", out var tn) && tn.TryGetInt32(out var tnv) ? tnv : 0;
                string art = item.TryGetProperty("artworkUrl100", out var aw) ? (aw.GetString() ?? "").Replace("100x100bb", "1000x1000bb") : "";
                string id = item.TryGetProperty("trackId", out var tid) ? tid.ToString() : Guid.NewGuid().ToString("N");

                list.Add(new OnlineTrackResult
                {
                    Id = "it:" + id,
                    Provider = "iTunes",
                    Title = title.Trim(),
                    Artist = artist.Trim(),
                    Album = album.Trim(),
                    AlbumArtist = artist.Trim(),
                    Genre = genre.Trim(),
                    Year = year,
                    TrackNumber = trackNo,
                    DurationSeconds = durMs / 1000,
                    ArtworkUrl = art,
                });
            }
        }
        catch { }
        return list;
    }

    // ── Lyrics Fetching (Word-by-Word Enhanced LRC first via SmartLyricsRetriever, then LRCLIB/Netease fallback) ──

    public async Task<FetchedLyrics> FetchLyricsAsync(OnlineTrackResult track, CancellationToken ct = default)
    {
        // 0. Word-by-Word Enhanced LRC priority (LyricsPlus Apple/Musixmatch -> Paxsenix TTML -> Kugou/Netease -> LRCLIB)
        if (!string.IsNullOrWhiteSpace(track.Title))
        {
            var smart = await SmartLyricsRetriever.FetchLyricsAsync(
                track.Title, track.Artist, track.Album, track.DurationSeconds, ct);
            if (!string.IsNullOrWhiteSpace(smart))
            {
                return new FetchedLyrics
                {
                    SyncedLyrics = smart.Trim(),
                    PlainLyrics = SmartLyricsRetriever.StripTimestamps(smart),
                    Provider = SmartLyricsRetriever.IsWordByWordLrc(smart) ? "WordByWord" : "SmartLyrics",
                };
            }
        }

        // 1. LRCLIB /api/get exact match (lrcget strategy)
        if (!string.IsNullOrWhiteSpace(track.Title) && !string.IsNullOrWhiteSpace(track.Artist))
        {
            var exact = await FetchLrclibExactAsync(track, ct);
            if (exact.HasAny) return exact;
        }

        // 2. LRCLIB /api/search fuzzy match (lrcget + SongSync strategy)
        var searched = await FetchLrclibSearchAsync(track, ct);
        if (searched.HasAny) return searched;

        // 3. Netease Cloud Music fallback (SongSync strategy)
        var netease = await FetchNeteaseLyricsAsync(track, ct);
        if (netease.HasAny) return netease;

        return new FetchedLyrics();
    }

    private async Task<FetchedLyrics> FetchLrclibExactAsync(OnlineTrackResult track, CancellationToken ct)
    {
        try
        {
            var sb = new StringBuilder("https://lrclib.net/api/get?track_name=");
            sb.Append(Uri.EscapeDataString(track.Title));
            sb.Append("&artist_name=").Append(Uri.EscapeDataString(track.Artist));
            if (!string.IsNullOrWhiteSpace(track.Album))
                sb.Append("&album_name=").Append(Uri.EscapeDataString(track.Album));
            if (track.DurationSeconds is >= 1 and <= 3600)
                sb.Append("&duration=").Append(track.DurationSeconds);

            using var resp = await Http.GetAsync(sb.ToString(), ct);
            if (!resp.IsSuccessStatusCode) return new FetchedLyrics();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            return ParseLrclibEntry(doc.RootElement);
        }
        catch { return new FetchedLyrics(); }
    }

    private async Task<FetchedLyrics> FetchLrclibSearchAsync(OnlineTrackResult track, CancellationToken ct)
    {
        try
        {
            string q = $"{track.Title} {track.Artist}".Trim();
            string url = $"https://lrclib.net/api/search?q={Uri.EscapeDataString(q)}";
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return new FetchedLyrics();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return new FetchedLyrics();

            FetchedLyrics? best = null;
            int bestScore = int.MinValue;
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var parsed = ParseLrclibEntry(entry);
                if (!parsed.HasAny) continue;
                int score = 0;
                if (!string.IsNullOrWhiteSpace(parsed.SyncedLyrics)) score += 100;
                if (track.DurationSeconds > 0 && entry.TryGetProperty("duration", out var d) && d.TryGetDouble(out var dv))
                {
                    double diff = Math.Abs(dv - track.DurationSeconds);
                    if (diff <= 3) score += 40;
                    else if (diff <= 8) score += 20;
                    else score -= (int)Math.Min(50, diff);
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    best = parsed;
                }
            }
            return best ?? new FetchedLyrics();
        }
        catch { return new FetchedLyrics(); }
    }

    private static FetchedLyrics ParseLrclibEntry(JsonElement el)
    {
        string? synced = el.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() : null;
        string? plain = el.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        bool inst = el.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True;
        if (string.IsNullOrWhiteSpace(plain) && !string.IsNullOrWhiteSpace(synced))
            plain = StripTimestamps(synced);
        return new FetchedLyrics
        {
            SyncedLyrics = string.IsNullOrWhiteSpace(synced) ? null : synced.Trim(),
            PlainLyrics = string.IsNullOrWhiteSpace(plain) ? null : plain.Trim(),
            IsInstrumental = inst,
            Provider = "LRCLIB",
        };
    }


    /// <summary>yt-dlp's YouTube search returns nothing for queries with the literal profanity ("fuck, i'm lonely"), while the censored title form ("f*ck") finds it.</summary>
    private static string MaskProfanity(string q) =>
        System.Text.RegularExpressions.Regex.Replace(q, @"\b([fF])[uU]([cC][kK]\w*)", "$1*$2");

    private async Task<FetchedLyrics> FetchNeteaseLyricsAsync(OnlineTrackResult track, CancellationToken ct)
    {
        try
        {
            string q = $"{track.Title} {track.Artist}".Trim();
            string searchUrl = $"https://music.163.com/api/search/get?s={Uri.EscapeDataString(q)}&type=1&limit=3";
            using var sResp = await Http.GetAsync(searchUrl, ct);
            if (!sResp.IsSuccessStatusCode) return new FetchedLyrics();
            using var sDoc = JsonDocument.Parse(await sResp.Content.ReadAsStringAsync(ct));
            if (!sDoc.RootElement.TryGetProperty("result", out var res) ||
                !res.TryGetProperty("songs", out var songs) ||
                songs.ValueKind != JsonValueKind.Array ||
                songs.GetArrayLength() == 0)
                return new FetchedLyrics();

            long id = songs[0].GetProperty("id").GetInt64();
            string lrcUrl = $"https://music.163.com/api/song/lyric?id={id}&lv=1&kv=1&tv=-1";
            using var lResp = await Http.GetAsync(lrcUrl, ct);
            if (!lResp.IsSuccessStatusCode) return new FetchedLyrics();
            using var lDoc = JsonDocument.Parse(await lResp.Content.ReadAsStringAsync(ct));
            string? lrc = lDoc.RootElement.TryGetProperty("lrc", out var lrcObj) && lrcObj.TryGetProperty("lyric", out var ly)
                ? ly.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(lrc)) return new FetchedLyrics();
            return new FetchedLyrics
            {
                SyncedLyrics = lrc.Trim(),
                PlainLyrics = StripTimestamps(lrc),
                Provider = "Netease",
            };
        }
        catch { return new FetchedLyrics(); }
    }

    // ── Download + Transcode + Artwork + Metadata + Lyrics Pipeline ──

    public async Task<MusicDownloadOutcome> DownloadTrackAsync(
        OnlineTrackResult track,
        MusicDownloadOptions options,
        IProgress<DownloadProgressReport>? progress = null,
        CancellationToken ct = default)
    {
        string outDir = options.OutputDirectory;
        if (string.IsNullOrWhiteSpace(outDir))
            outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music", "Musify Downloads");
        Directory.CreateDirectory(outDir);

        string tempDir = Path.Combine(Path.GetTempPath(), "musify-dl-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(tempDir);

        try
        {
            string ext = ExtensionFor(options.Format);
            string safeBase = SanitizeFileName(string.IsNullOrWhiteSpace(track.Artist)
                ? track.Title
                : $"{track.Artist} - {track.Title}");
            string finalPath = UniquePath(Path.Combine(outDir, safeBase + "." + ext));

            // Run lyrics + artwork downloads in parallel with audio download!
            Task<FetchedLyrics> lyricsTask = options.FetchLyrics
                ? FetchLyricsAsync(track, ct)
                : Task.FromResult(new FetchedLyrics());

            Task<string?> artworkTask = (options.EmbedAlbumArt || options.SaveCoverFile) && !string.IsNullOrWhiteSpace(track.ArtworkUrl)
                ? DownloadArtworkAsync(track.ArtworkUrl, tempDir, ct)
                : Task.FromResult<string?>(null);

            progress?.Report(new DownloadProgressReport { Percent = 4, Stage = "Resolving audio stream..." });
            string rawAudioPath = await DownloadRawAudioAsync(track, tempDir, progress, ct);

            progress?.Report(new DownloadProgressReport { Percent = 78, Stage = "Waiting for lyrics & album art..." });
            var lyrics = await lyricsTask;
            var rawArtPath = await artworkTask;

            bool artEmbedded = false;
            bool lyricsEmbedded = false;
            string? ffmpeg = FindExecutable("ffmpeg");

            // Original: the extension follows the codec the source actually sent (Opus, AAC, ...).
            if (ffmpeg != null && options.Format == DownloadAudioFormat.Original)
            {
                ext = await OriginalExtensionAsync(ffmpeg, rawAudioPath, ct);
                finalPath = UniquePath(Path.Combine(outDir, safeBase + "." + ext));
            }

            if (ffmpeg != null)
            {
                progress?.Report(new DownloadProgressReport { Percent = 84, Stage = $"Encoding {ext.ToUpperInvariant()} & embedding metadata..." });
                (artEmbedded, lyricsEmbedded) = await EncodeAndTagWithFfmpegAsync(
                    ffmpeg, rawAudioPath, rawArtPath, finalPath, track, lyrics, options, ct);
            }
            else
            {
                // Fallback if ffmpeg is unavailable: keep downloaded audio as-is.
                string fallbackExt = Path.GetExtension(rawAudioPath).TrimStart('.');
                if (!string.IsNullOrWhiteSpace(fallbackExt))
                    finalPath = UniquePath(Path.Combine(outDir, safeBase + "." + fallbackExt));
                File.Move(rawAudioPath, finalPath, overwrite: true);
            }

            if (options.SaveCoverFile && rawArtPath != null && File.Exists(rawArtPath))
            {
                try
                {
                    string coverDest = Path.Combine(outDir, Path.GetFileNameWithoutExtension(finalPath) + ".jpg");
                    File.Copy(rawArtPath, coverDest, overwrite: true);
                }
                catch { }
            }

            string? lrcPath = null;
            if (options.FetchLyrics && options.SaveLrcSidecar && lyrics.HasAny)
            {
                progress?.Report(new DownloadProgressReport { Percent = 95, Stage = "Writing .lrc sidecar..." });
                string stem = Path.Combine(Path.GetDirectoryName(finalPath)!, Path.GetFileNameWithoutExtension(finalPath));
                if (lyrics.IsInstrumental)
                {
                    lrcPath = stem + ".lrc";
                    await File.WriteAllTextAsync(lrcPath, "[au: instrumental]\n", Encoding.UTF8, ct);
                }
                else if (!string.IsNullOrWhiteSpace(lyrics.SyncedLyrics))
                {
                    lrcPath = stem + ".lrc";
                    try { if (File.Exists(stem + ".txt")) File.Delete(stem + ".txt"); } catch { }
                    await File.WriteAllTextAsync(lrcPath, lyrics.SyncedLyrics, Encoding.UTF8, ct);
                }
                else if (!string.IsNullOrWhiteSpace(lyrics.PlainLyrics))
                {
                    lrcPath = stem + ".txt";
                    await File.WriteAllTextAsync(lrcPath, lyrics.PlainLyrics, Encoding.UTF8, ct);
                }
            }

            progress?.Report(new DownloadProgressReport { Percent = 100, Stage = "Completed" });
            var notes = new List<string> { ext.ToUpperInvariant() };
            if (artEmbedded) notes.Add("Cover");
            if (lyricsEmbedded) notes.Add("Embedded Lyrics");
            if (lrcPath != null) notes.Add(Path.GetExtension(lrcPath));

            return new MusicDownloadOutcome
            {
                Success = true,
                OutputPath = finalPath,
                LrcPath = lrcPath,
                ArtworkEmbedded = artEmbedded,
                LyricsEmbedded = lyricsEmbedded,
                Summary = string.Join(" · ", notes),
            };
        }
        catch (OperationCanceledException)
        {
            return new MusicDownloadOutcome { Success = false, Error = "Cancelled" };
        }
        catch (Exception ex)
        {
            return new MusicDownloadOutcome { Success = false, Error = ex.Message };
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private async Task<string> DownloadRawAudioAsync(
        OnlineTrackResult track,
        string tempDir,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        string? ytdlp = FindExecutable("yt-dlp");
        if (ytdlp != null)
            return await DownloadWithYtDlpAsync(ytdlp, track, tempDir, progress, ct);

        // Fallback when yt-dlp is not installed yet: try Piped API direct audio stream, or auto-install yt-dlp!
        string? pipedPath = await TryDownloadViaPipedAsync(track, tempDir, progress, ct);
        if (pipedPath != null) return pipedPath;

        // Auto-install standalone yt-dlp into Musify's managed tools folder so the user never hits a dead end.
        ytdlp = await EnsureYtDlpAsync(progress, ct);
        return await DownloadWithYtDlpAsync(ytdlp, track, tempDir, progress, ct);
    }

    private async Task<string> DownloadWithYtDlpAsync(
        string ytdlpPath,
        OnlineTrackResult track,
        string tempDir,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        string cleanArtist = (track.Artist ?? "").Replace(" - Topic", "", StringComparison.OrdinalIgnoreCase).Trim();
        string query = !string.IsNullOrWhiteSpace(cleanArtist)
            && !cleanArtist.Equals("YouTube Music", StringComparison.OrdinalIgnoreCase)
            && !cleanArtist.Equals("Direct Link", StringComparison.OrdinalIgnoreCase)
            ? $"{cleanArtist} - {track.Title}".Trim()
            : (track.Title ?? "").Trim();

        // Force-resolve Spotify links OR find clean Spotify-version YouTube Music studio audio
        // (rejecting Edit, Cover, Remix, Extended, Karaoke, Mashup, and Video Intro/Outro)
        string resolvedSource = track.SourceUrl ?? "";
        if (SpotifyYouTubeMatcher.IsSpotifyUrl(resolvedSource))
        {
            progress?.Report(new DownloadProgressReport { Percent = 6, Stage = "Matching Spotify track on YouTube Music..." });
            if (string.IsNullOrWhiteSpace(track.Title) || track.Title.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var spList = await SpotifyYouTubeMatcher.ResolveSpotifyUrlAsync(resolvedSource, ct);
                if (spList.Count > 0)
                {
                    var sp = spList[0];
                    track.Title = sp.Title;
                    track.Artist = sp.Artist;
                    track.Album = sp.Album;
                    track.DurationSeconds = sp.DurationSeconds;
                    if (!string.IsNullOrWhiteSpace(sp.ArtworkUrl)) track.ArtworkUrl = sp.ArtworkUrl;
                    resolvedSource = sp.SourceUrl;
                }
            }
            else
            {
                resolvedSource = await SpotifyYouTubeMatcher.FindBestCleanYouTubeUrlAsync(track, ct) ?? "";
            }
            if (SpotifyYouTubeMatcher.IsSpotifyUrl(resolvedSource)) resolvedSource = "";
        }
        else if (string.IsNullOrWhiteSpace(resolvedSource)
            || (!resolvedSource.Contains("music.youtube.com", StringComparison.OrdinalIgnoreCase)
                && (SpotifyYouTubeMatcher.IsVideoVersionTitle(track.Title, "") || SpotifyYouTubeMatcher.IsBannedVersionTitle(track.Title, ""))))
        {
            progress?.Report(new DownloadProgressReport { Percent = 6, Stage = "Finding clean Spotify-version audio on YouTube Music..." });
            var ytClean = await SpotifyYouTubeMatcher.FindBestCleanYouTubeUrlAsync(track, ct);
            if (!string.IsNullOrWhiteSpace(ytClean)) resolvedSource = ytClean;
        }

        var strategies = new List<(string Target, string? ExtractorArgs, string Stage)>();
        if (!string.IsNullOrWhiteSpace(resolvedSource))
        {
            strategies.Add((resolvedSource, "youtube:player_client=default,tv_embedded,android_vr", "Downloading clean studio audio..."));
            strategies.Add((resolvedSource, "youtube:player_client=android_vr,ios,web_safari", "Retrying with alternate client..."));
            strategies.Add((resolvedSource, "youtube:player_client=mweb,android,web", "Retrying with alternate client..."));
            // Age-restricted uploads ("Sign in to confirm your age") can't be fetched without an account: look for another upload of the song.
            if (!string.IsNullOrWhiteSpace(query) && !query.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                strategies.Add(($"ytsearch5:{MaskProfanity(query)} official audio", "youtube:player_client=default,tv_embedded,android_vr", "Source needs sign-in, trying another upload..."));
        }
        if (!string.IsNullOrWhiteSpace(query) && !query.StartsWith("http", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(resolvedSource))
        {
            strategies.Add(($"ytsearch1:{MaskProfanity(query)} Topic", "youtube:player_client=default,tv_embedded,android_vr", "Searching official Topic audio..."));
            strategies.Add(($"ytsearch1:{MaskProfanity(query)} official audio", "youtube:player_client=default,tv_embedded,android_vr", "Searching official studio audio..."));
            strategies.Add(($"scsearch3:{query}", null, "Trying SoundCloud mirror..."));
        }

        string? jsRuntime = FindExecutable("deno") != null ? "deno"
            : FindExecutable("node") != null ? "node"
            : FindExecutable("bun") != null ? "bun"
            : null;

        string? lastErr = null;
        string outTemplate = Path.Combine(tempDir, "raw.%(ext)s");

        var ds = Musify.Core.Downloader.DownloadSettings.Load();
        foreach (var (target, extractorArgs, stage) in strategies)
        {
            progress?.Report(new DownloadProgressReport { Percent = 10, Stage = stage });
            var psi = new ProcessStartInfo(ytdlpPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("bestaudio/best");
            if (target.StartsWith("scsearch", StringComparison.OrdinalIgnoreCase) || target.StartsWith("ytsearch5", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add("--ignore-errors");
                psi.ArgumentList.Add("--max-downloads");
                psi.ArgumentList.Add("1");
            }
            else
            {
                psi.ArgumentList.Add("--no-playlist");
            }
            psi.ArgumentList.Add("--newline");
            if (!ds.DetailedOutput) psi.ArgumentList.Add("--no-warnings");
            if (!string.IsNullOrWhiteSpace(jsRuntime))
            {
                psi.ArgumentList.Add("--js-runtimes");
                psi.ArgumentList.Add(jsRuntime);
            }
            if (!string.IsNullOrWhiteSpace(extractorArgs))
            {
                psi.ArgumentList.Add("--extractor-args");
                psi.ArgumentList.Add(extractorArgs);
            }
            var extraFlags = new List<string>();
            ds.AppendYtDlpFlags(extraFlags);
            if ((target.Contains("youtube.com", StringComparison.OrdinalIgnoreCase)
                 || target.Contains("youtu.be", StringComparison.OrdinalIgnoreCase)
                 || target.StartsWith("ytsearch", StringComparison.OrdinalIgnoreCase))
                && !extraFlags.Contains("--sponsorblock-remove"))
            {
                extraFlags.Add("--sponsorblock-remove");
                extraFlags.Add("music_offtopic,intro,outro");
            }
            foreach (var f in extraFlags) psi.ArgumentList.Add(f);
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(outTemplate);
            psi.ArgumentList.Add(target);

            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
            var err = new StringBuilder();
            string? lastOutLine = null;
            using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

            var errTask = Task.Run(async () =>
            {
                while (await proc.StandardError.ReadLineAsync(ct) is { } line)
                    err.AppendLine(line);
            }, ct);

            while (await proc.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line)) lastOutLine = line.Trim();
                var m = YtDlpPercentRegex.Match(line);
                if (m.Success && double.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out double pct))
                {
                    double scaled = 10.0 + pct * 0.66;
                    progress?.Report(new DownloadProgressReport { Percent = scaled, Stage = $"Downloading audio ({pct:0}%)..." });
                }
            }

            await proc.WaitForExitAsync(ct);
            try { await errTask; } catch { }

            // Note: yt-dlp returns exit code 101 when --max-downloads 1 succeeds ("Maximum number of downloads reached").
            if (proc.ExitCode is 0 or 101)
            {
                var file = Directory.EnumerateFiles(tempDir, "raw.*")
                    .FirstOrDefault(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                        && new FileInfo(f).Length > 1024);
                if (file != null) return file;
            }
            else
            {
                // Even if yt-dlp exited non-zero after an earlier item failed with --ignore-errors,
                // accept a completed non-empty audio file if one was written.
                var file = Directory.EnumerateFiles(tempDir, "raw.*")
                    .FirstOrDefault(f => !f.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        && !f.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                        && new FileInfo(f).Length > 1024);
                if (file != null) return file;
            }
            var errText = err.ToString().Trim();
            if (!string.IsNullOrWhiteSpace(errText))
                lastErr = errText.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))?.Trim() ?? errText;
            else if (!string.IsNullOrWhiteSpace(lastOutLine))
                lastErr = lastOutLine;
            else
                lastErr = $"Exit code {proc.ExitCode}";
        }

        throw new InvalidOperationException($"yt-dlp failed: {lastErr ?? "No audio stream found"}");
    }

    private async Task<string?> TryDownloadViaPipedAsync(
        OnlineTrackResult track,
        string tempDir,
        IProgress<DownloadProgressReport>? progress,
        CancellationToken ct)
    {
        string query = $"{track.Artist} {track.Title}".Trim();
        foreach (var instance in PipedInstances)
        {
            try
            {
                string? videoId = ExtractYouTubeId(track.SourceUrl);
                if (string.IsNullOrEmpty(videoId))
                {
                    videoId = await SpotifyYouTubeMatcher.FindBestCleanYouTubeIdAsync(track, ct);
                }
                if (string.IsNullOrEmpty(videoId))
                {
                    using var sResp = await Http.GetAsync($"{instance}/search?q={Uri.EscapeDataString(query)}&filter=music_songs", ct);
                    if (!sResp.IsSuccessStatusCode) continue;
                    using var sDoc = JsonDocument.Parse(await sResp.Content.ReadAsStringAsync(ct));
                    if (!sDoc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0) continue;
                    string? itemUrl = items[0].TryGetProperty("url", out var u) ? u.GetString() : null;
                    videoId = ExtractYouTubeId(itemUrl);
                }
                if (string.IsNullOrEmpty(videoId)) continue;

                using var stResp = await Http.GetAsync($"{instance}/streams/{videoId}", ct);
                if (!stResp.IsSuccessStatusCode) continue;
                using var stDoc = JsonDocument.Parse(await stResp.Content.ReadAsStringAsync(ct));
                if (!stDoc.RootElement.TryGetProperty("audioStreams", out var streams) || streams.GetArrayLength() == 0) continue;

                string? bestUrl = null;
                int bestBitrate = -1;
                string bestExt = "m4a";
                foreach (var st in streams.EnumerateArray())
                {
                    string? u = st.TryGetProperty("url", out var ue) ? ue.GetString() : null;
                    if (string.IsNullOrWhiteSpace(u)) continue;
                    int br = st.TryGetProperty("bitrate", out var be) && be.TryGetInt32(out var bv) ? bv : 0;
                    string mime = st.TryGetProperty("mimeType", out var me) ? me.GetString() ?? "" : "";
                    if (br > bestBitrate)
                    {
                        bestBitrate = br;
                        bestUrl = u;
                        bestExt = mime.Contains("webm", StringComparison.OrdinalIgnoreCase) ? "webm" : "m4a";
                    }
                }
                if (bestUrl == null) continue;

                string outFile = Path.Combine(tempDir, "raw." + bestExt);
                using var dlResp = await Http.GetAsync(bestUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!dlResp.IsSuccessStatusCode) continue;
                long total = dlResp.Content.Headers.ContentLength ?? -1;
                await using var src = await dlResp.Content.ReadAsStreamAsync(ct);
                await using var dst = File.Create(outFile);
                var buf = new byte[65536];
                long read = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    read += n;
                    if (total > 0)
                    {
                        double pct = read * 100.0 / total;
                        progress?.Report(new DownloadProgressReport { Percent = 10 + pct * 0.66, Stage = $"Downloading audio ({pct:0}%)..." });
                    }
                }
                return outFile;
            }
            catch { }
        }
        return null;
    }

    private async Task<string?> DownloadArtworkAsync(string url, string tempDir, CancellationToken ct)
    {
        try
        {
            using var resp = await Http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length < 256) return null;
            string artPath = Path.Combine(tempDir, "cover_raw.jpg");
            await File.WriteAllBytesAsync(artPath, bytes, ct);
            return artPath;
        }
        catch { return null; }
    }

    private async Task<(bool ArtEmbedded, bool LyricsEmbedded)> EncodeAndTagWithFfmpegAsync(
        string ffmpeg,
        string rawAudioPath,
        string? rawArtPath,
        string finalPath,
        OnlineTrackResult track,
        FetchedLyrics lyrics,
        MusicDownloadOptions options,
        CancellationToken ct)
    {
        string finalExt = Path.GetExtension(finalPath).TrimStart('.').ToLowerInvariant();
        bool supportsAttachedPic = options.Format is DownloadAudioFormat.Mp3 or DownloadAudioFormat.M4a or DownloadAudioFormat.Flac
            || (options.Format == DownloadAudioFormat.Original && finalExt is "m4a" or "mp3" or "flac");
        bool embedArt = options.EmbedAlbumArt && supportsAttachedPic && rawArtPath != null && File.Exists(rawArtPath);
        string? artForEmbed = rawArtPath;

        // Crop artwork to 1:1 square if requested (Seal's square cover logic)
        if (embedArt && options.CropAlbumArtSquare)
        {
            string cropped = Path.Combine(Path.GetDirectoryName(rawArtPath!)!, "cover_sq.jpg");
            var cropPsi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            cropPsi.ArgumentList.Add("-y");
            cropPsi.ArgumentList.Add("-i");
            cropPsi.ArgumentList.Add(rawArtPath!);
            cropPsi.ArgumentList.Add("-vf");
            cropPsi.ArgumentList.Add("crop=min(iw\\,ih):min(iw\\,ih)");
            cropPsi.ArgumentList.Add("-q:v");
            cropPsi.ArgumentList.Add("2");
            cropPsi.ArgumentList.Add(cropped);
            using var cp = Process.Start(cropPsi);
            if (cp != null)
            {
                await cp.WaitForExitAsync(ct);
                if (cp.ExitCode == 0 && File.Exists(cropped)) artForEmbed = cropped;
            }
        }

        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(rawAudioPath);
        if (embedArt && artForEmbed != null)
        {
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(artForEmbed);
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("0:a:0");
            psi.ArgumentList.Add("-map");
            psi.ArgumentList.Add("1:v:0");
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("mjpeg");
            psi.ArgumentList.Add("-disposition:v:0");
            psi.ArgumentList.Add("attached_pic");
        }
        else
        {
            psi.ArgumentList.Add("-vn");
        }

        // Audio codec & quality
        string bitrate = BitrateFor(options.Quality);
        switch (options.Format)
        {
            case DownloadAudioFormat.Mp3:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("libmp3lame");
                psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add(bitrate);
                psi.ArgumentList.Add("-id3v2_version"); psi.ArgumentList.Add("3");
                break;
            case DownloadAudioFormat.M4a:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("aac");
                psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add(bitrate);
                psi.ArgumentList.Add("-movflags"); psi.ArgumentList.Add("+faststart");
                break;
            case DownloadAudioFormat.Flac:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("flac");
                psi.ArgumentList.Add("-compression_level"); psi.ArgumentList.Add("8");
                break;
            case DownloadAudioFormat.Opus:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("libopus");
                psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add(options.Quality == DownloadAudioQuality.Best ? "192k" : bitrate);
                break;
            case DownloadAudioFormat.Ogg:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("libvorbis");
                psi.ArgumentList.Add("-b:a"); psi.ArgumentList.Add(bitrate);
                break;
            case DownloadAudioFormat.Wav:
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("pcm_s16le");
                break;
            case DownloadAudioFormat.Original:
                // Bit-exact copy of the source audio: no second lossy generation.
                psi.ArgumentList.Add("-c:a"); psi.ArgumentList.Add("copy");
                if (finalExt == "m4a") { psi.ArgumentList.Add("-movflags"); psi.ArgumentList.Add("+faststart"); }
                if (finalExt == "mp3") { psi.ArgumentList.Add("-id3v2_version"); psi.ArgumentList.Add("3"); }
                break;
        }

        void AddMeta(string key, string? val)
        {
            if (string.IsNullOrWhiteSpace(val)) return;
            psi.ArgumentList.Add("-metadata");
            psi.ArgumentList.Add($"{key}={val}");
        }

        if (options.EmbedMetadata)
        {
            AddMeta("title", track.Title);
            AddMeta("artist", track.Artist);
            AddMeta("album", track.Album);
            AddMeta("album_artist", string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.Artist : track.AlbumArtist);
            AddMeta("date", track.Year);
            AddMeta("genre", track.Genre);
            if (track.TrackNumber > 0) AddMeta("track", track.TrackNumber.ToString(CultureInfo.InvariantCulture));
        }

        bool lyricsEmbedded = false;
        if (options.FetchLyrics && options.EmbedLyricsInMetadata && lyrics.HasAny)
        {
            string? embedText = lyrics.IsInstrumental
                ? "[au: instrumental]"
                : (!string.IsNullOrWhiteSpace(lyrics.SyncedLyrics) ? lyrics.SyncedLyrics : lyrics.PlainLyrics);
            if (!string.IsNullOrWhiteSpace(embedText))
            {
                // Standard lyrics tag recognized by ffmpeg across MP3 (USLT), M4A (©lyr), FLAC/OGG/OPUS (LYRICS)
                AddMeta("lyrics", embedText);
                if ((options.Format is DownloadAudioFormat.Flac or DownloadAudioFormat.Ogg or DownloadAudioFormat.Opus
                     || finalExt is "flac" or "ogg" or "opus")
                    &&!string.IsNullOrWhiteSpace(lyrics.SyncedLyrics))
                {
                    AddMeta("SYNCEDLYRICS", lyrics.SyncedLyrics);
                }
                lyricsEmbedded = true;
            }
        }

        psi.ArgumentList.Add(finalPath);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start ffmpeg.");
        string err = await proc.StandardError.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"ffmpeg failed: {err.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l))}");

        return (embedArt, lyricsEmbedded);
    }

    // ── Helpers ──

    private static string ExtensionFor(DownloadAudioFormat fmt) => fmt switch
    {
        DownloadAudioFormat.Mp3 => "mp3",
        DownloadAudioFormat.M4a => "m4a",
        DownloadAudioFormat.Flac => "flac",
        DownloadAudioFormat.Opus => "opus",
        DownloadAudioFormat.Ogg => "ogg",
        DownloadAudioFormat.Wav => "wav",
        _ => "mp3",
    };

    /// <summary>The container that holds `rawAudioPath`'s codec without re-encoding, read from ffmpeg's probe.</summary>
    private static async Task<string> OriginalExtensionAsync(string ffmpeg, string rawAudioPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true, CreateNoWindow = true };
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(rawAudioPath);
        string err = "";
        try
        {
            using var p = Process.Start(psi);
            if (p != null) { err = await p.StandardError.ReadToEndAsync(ct); await p.WaitForExitAsync(ct); }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        var codec = Regex.Match(err, @"Audio:\s*([a-z0-9_]+)").Groups[1].Value;
        return codec switch
        {
            "opus" => "opus",
            "vorbis" => "ogg",
            "aac" or "alac" => "m4a",
            "mp3" => "mp3",
            "flac" => "flac",
            _ => "mka", // Matroska holds any codec as-is
        };
    }

    private static string BitrateFor(DownloadAudioQuality q) => q switch
    {
        DownloadAudioQuality.Best => "320k",
        DownloadAudioQuality.Kbps320 => "320k",
        DownloadAudioQuality.Kbps256 => "256k",
        DownloadAudioQuality.Kbps192 => "192k",
        DownloadAudioQuality.Kbps128 => "128k",
        _ => "320k",
    };

    private static string NormalizeKey(string s) =>
        Regex.Replace(s.ToLowerInvariant(), @"[^a-z0-9]+", "");

    private static string StripTimestamps(string lrc) =>
        string.Join('\n', lrc.Split('\n').Select(line => StripTimestampRegex.Replace(line, "").Trim()).Where(l => l.Length > 0));

    private static (string Artist, string Title) SplitArtistTitle(string rawTitle, string fallbackAuthor)
    {
        int dash = rawTitle.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 1 && dash < rawTitle.Length - 3)
            return (rawTitle[..dash].Trim(), rawTitle[(dash + 3)..].Trim());
        return (fallbackAuthor.Replace(" - Topic", "").Trim(), rawTitle.Trim());
    }

    private static string? ExtractYouTubeId(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var m = Regex.Match(url, @"(?:v=|youtu\.be/|/watch\?v=|shorts/)([A-Za-z0-9_-]{11})");
        return m.Success ? m.Groups[1].Value : null;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = string.Concat(name.Select(c => invalid.Contains(c) || c == ':' ? '_' : c)).Trim().Trim('.');
        if (cleaned.Length == 0) cleaned = "track";
        return cleaned.Length > 140 ? cleaned[..140] : cleaned;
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
