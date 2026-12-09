using XIME.Media;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Musify.Core.Downloader;

public enum AudioFormat { Mp3, M4a, Opus, Flac, Wav }

public enum DownloadStatus { Queued, Running, Completed, Failed, Canceled, Paused }

public sealed class DownloadTemplate
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string CommandArgs { get; set; } = "";
    public AudioFormat Format { get; set; } = AudioFormat.Mp3;
    public string Bitrate { get; set; } = "320K";
    public bool UseAria2c { get; set; } = true;
}

public sealed class DownloadRequest
{
    public string Url { get; set; } = "";
    public AudioFormat Format { get; set; } = AudioFormat.Mp3;
    public string Bitrate { get; set; } = "320K";
    public string Quality { get; set; } = "bestaudio";
    public string OutputDirectory { get; set; } = "";
    public bool EmbedMetadata { get; set; } = true;
    public bool EmbedArtwork { get; set; } = true;
    public bool DownloadPlaylist { get; set; } = true;
    public bool UseAria2c { get; set; } = true;
    public bool PreserveOriginalFlac { get; set; } = true;
    public bool JellyfinLayout { get; set; } = false;
    public bool GenerateM3u8 { get; set; } = false;
    public string? PlaylistName { get; set; }
    public string? CustomYtDlpArgs { get; set; }
    public string? TemplateId { get; set; }
    public int MaxRetries { get; set; } = 3;
    public string PreferredLanguage { get; set; } = "all";
}

public sealed class DownloadItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public DownloadRequest Request { get; set; } = new();
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public double Progress { get; set; }
    public string? Title { get; set; }
    public string? OutputPath { get; set; }
    public string? Error { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? CompletedAt { get; set; }
}

/// <summary>
/// Full-featured local audio download engine powered by yt-dlp + aria2c:
/// supports 1,000+ websites, MP3/M4A/OPUS/FLAC/WAV, metadata &amp; artwork embedding,
/// playlist &amp; batch URL imports, parallel downloads, automatic retries, resume,
/// persistent queue recovery, history search/filter, custom yt-dlp templates,
/// FLAC-to-FLAC preservation, M3U8 generation, and Jellyfin library organization.
/// </summary>
public sealed class AudioDownloadEngine : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private readonly string _stateDir;
    private readonly string _queuePath;
    private readonly string _historyPath;
    private readonly string _templatesPath;
    private readonly SemaphoreSlim _slots;
    private readonly ConcurrentDictionary<string, DownloadItem> _items = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeCts = new();
    private readonly List<DownloadTemplate> _templates = new();
    private readonly object _persistLock = new();

    public event Action<DownloadItem>? ItemUpdated;

    public AudioDownloadEngine(int maxConcurrent = 3, string? stateDir = null)
    {
        _slots = new SemaphoreSlim(Math.Clamp(maxConcurrent, 1, 16));
        _stateDir = stateDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Musify", "downloader");
        Directory.CreateDirectory(_stateDir);
        _queuePath = Path.Combine(_stateDir, "queue.json");
        _historyPath = Path.Combine(_stateDir, "history.json");
        _templatesPath = Path.Combine(_stateDir, "templates.json");
        LoadState();
    }

    public IReadOnlyList<DownloadItem> GetAll() =>
        _items.Values.OrderByDescending(i => i.CreatedAt).ToList();

    public IReadOnlyList<DownloadItem> Search(string? query = null, DownloadStatus? status = null, AudioFormat? format = null)
    {
        IEnumerable<DownloadItem> q = _items.Values;
        if (status.HasValue) q = q.Where(i => i.Status == status.Value);
        if (format.HasValue) q = q.Where(i => i.Request.Format == format.Value);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            q = q.Where(i =>
                (i.Title?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                i.Request.Url.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (i.OutputPath?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
        }
        return q.OrderByDescending(i => i.CreatedAt).ToList();
    }

    public IReadOnlyList<DownloadTemplate> GetTemplates()
    {
        lock (_persistLock) return _templates.ToList();
    }

    public DownloadTemplate SaveTemplate(DownloadTemplate template)
    {
        lock (_persistLock)
        {
            _templates.RemoveAll(t => t.Id == template.Id);
            _templates.Add(template);
            SaveTemplatesUnlocked();
        }
        return template;
    }

    public bool DeleteTemplate(string id)
    {
        lock (_persistLock)
        {
            var removed = _templates.RemoveAll(t => t.Id == id) > 0;
            if (removed) SaveTemplatesUnlocked();
            return removed;
        }
    }

    public DownloadItem Enqueue(DownloadRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.OutputDirectory))
            request.OutputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Musify Downloads");
        var item = new DownloadItem { Request = request, Status = DownloadStatus.Queued };
        _items[item.Id] = item;
        PersistQueueAndHistory();
        ItemUpdated?.Invoke(item);
        _ = RunItemAsync(item);
        return item;
    }

    public IReadOnlyList<DownloadItem> EnqueueBatch(IEnumerable<string> urls, Func<string, DownloadRequest> factory)
    {
        var added = new List<DownloadItem>();
        foreach (var raw in urls)
        {
            var url = raw?.Trim();
            if (string.IsNullOrWhiteSpace(url) || url.StartsWith('#')) continue;
            added.Add(Enqueue(factory(url)));
        }
        return added;
    }

    public async Task<IReadOnlyList<DownloadItem>> ImportBatchFileAsync(string filePath, Func<string, DownloadRequest> factory)
    {
        var lines = await File.ReadAllLinesAsync(filePath);
        return EnqueueBatch(lines, factory);
    }

    public int RetryAllFailedOrCanceled()
    {
        int count = 0;
        foreach (var item in _items.Values.Where(i => i.Status is DownloadStatus.Failed or DownloadStatus.Canceled).ToList())
        {
            item.Status = DownloadStatus.Queued;
            item.Error = null;
            item.Progress = 0;
            count++;
            ItemUpdated?.Invoke(item);
            _ = RunItemAsync(item);
        }
        if (count > 0) PersistQueueAndHistory();
        return count;
    }

    public bool Cancel(string id)
    {
        if (_activeCts.TryRemove(id, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }
        if (_items.TryGetValue(id, out var item) && item.Status is DownloadStatus.Queued or DownloadStatus.Running)
        {
            item.Status = DownloadStatus.Canceled;
            PersistQueueAndHistory();
            ItemUpdated?.Invoke(item);
            return true;
        }
        return false;
    }

    public void RecoverInterruptedQueue()
    {
        foreach (var item in _items.Values.Where(i => i.Status is DownloadStatus.Queued or DownloadStatus.Running).ToList())
        {
            item.Status = DownloadStatus.Queued;
            _ = RunItemAsync(item);
        }
    }

    private async Task RunItemAsync(DownloadItem item)
    {
        var cts = new CancellationTokenSource();
        _activeCts[item.Id] = cts;
        await _slots.WaitAsync(cts.Token).ConfigureAwait(false);
        try
        {
            item.Status = DownloadStatus.Running;
            ItemUpdated?.Invoke(item);

            var req = item.Request;
            Directory.CreateDirectory(req.OutputDirectory);

            // Force-resolve Spotify links to verified clean YouTube Music studio audio before yt-dlp
            if (SpotifyYouTubeMatcher.IsSpotifyUrl(req.Url))
            {
                var resolved = await SpotifyYouTubeMatcher.ResolveSpotifyUrlAsync(req.Url, cts.Token).ConfigureAwait(false);
                if (resolved.Count > 0 && !string.IsNullOrWhiteSpace(resolved[0].SourceUrl) && !SpotifyYouTubeMatcher.IsSpotifyUrl(resolved[0].SourceUrl))
                {
                    item.Title = string.IsNullOrWhiteSpace(resolved[0].Artist)
                        ? resolved[0].Title
                        : $"{resolved[0].Artist} - {resolved[0].Title}";
                    req.Url = resolved[0].SourceUrl;
                    ItemUpdated?.Invoke(item);
                }
            }
            var maxAttempts = Math.Max(1, req.MaxRetries);
            Exception? lastError = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                cts.Token.ThrowIfCancellationRequested();
                item.Attempts = attempt;
                try
                {
                    // android_vr/ios/web_safari now 403 or ask for a PO token on many tracks (e.g. "Lauv - fuck, i'm lonely"),
                    // so try yt-dlp's own clients first and fall back through the others before counting an attempt as failed.
                    (bool Ok, string? OutputPath, string Error) res = default;
                    foreach (var clients in PlayerClientSets)
                    {
                        var args = BuildYtDlpArguments(req, clients);
                        res = await RunYtDlpAsync(args, p =>
                        {
                            item.Progress = p;
                            ItemUpdated?.Invoke(item);
                        }, cts.Token).ConfigureAwait(false);
                        if (res.Ok) break;
                        cts.Token.ThrowIfCancellationRequested();
                    }
                    var (ok, outPath, err) = res;

                    if (ok)
                    {
                        item.Status = DownloadStatus.Completed;
                        item.Progress = 100;
                        item.OutputPath = outPath ?? req.OutputDirectory;
                        item.CompletedAt = DateTimeOffset.UtcNow;
                        item.Error = null;
                        if (req.GenerateM3u8)
                            WriteM3u8Playlist(req.OutputDirectory, req.PlaylistName ?? "Musify_Downloads");
                        PersistQueueAndHistory();
                        ItemUpdated?.Invoke(item);
                        return;
                    }
                    lastError = new InvalidOperationException(string.IsNullOrWhiteSpace(err) ? "yt-dlp failed" : err);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }

                if (attempt < maxAttempts)
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(15, attempt * 2)), cts.Token).ConfigureAwait(false);
            }

            item.Status = DownloadStatus.Failed;
            item.Error = lastError?.Message ?? "Download failed";
            PersistQueueAndHistory();
            ItemUpdated?.Invoke(item);
        }
        catch (OperationCanceledException)
        {
            item.Status = DownloadStatus.Canceled;
            PersistQueueAndHistory();
            ItemUpdated?.Invoke(item);
        }
        finally
        {
            _activeCts.TryRemove(item.Id, out _);
            cts.Dispose();
            _slots.Release();
        }
    }

    /// <summary>YouTube player clients to try in order; the empty string is yt-dlp's default set.</summary>
    private static readonly string[] PlayerClientSets =
    {
        "default,tv_embedded,android_vr",
        "",
        "android_vr,mweb,android",
        "android_vr,ios,web_safari",
    };

    public List<string> BuildYtDlpArguments(DownloadRequest req, string? clients = null)
    {
        var args = new List<string>
        {
            "--ignore-errors",
            "--continue",
            "--no-overwrites",
            "--newline",
            "--no-warnings",
            "--sponsorblock-remove", "music_offtopic,intro,outro",
            "--retries", Math.Max(1, req.MaxRetries).ToString(),
            "--fragment-retries", Math.Max(1, req.MaxRetries).ToString(),
        };

        if (!string.IsNullOrWhiteSpace(clients))
        {
            args.Add("--extractor-args");
            args.Add("youtube:player_client=" + clients);
        }

        if (!req.DownloadPlaylist) args.Add("--no-playlist");

        var fmt = req.Format.ToString().ToLowerInvariant();
        args.Add("-f");
        args.Add(req.Format == AudioFormat.Flac && req.PreserveOriginalFlac
            ? "bestaudio[ext=flac]/bestaudio/best"
            : (string.IsNullOrWhiteSpace(req.Quality) ? "bestaudio/best" : req.Quality));

        args.Add("--extract-audio");
        args.Add("--audio-format");
        args.Add(fmt);

        if (!string.IsNullOrWhiteSpace(req.Bitrate) && req.Format is not (AudioFormat.Flac or AudioFormat.Wav))
        {
            args.Add("--audio-quality");
            args.Add(req.Bitrate);
        }
        else
        {
            args.Add("--audio-quality");
            args.Add("0");
        }

        if (req.EmbedMetadata) args.Add("--embed-metadata");
        if (req.EmbedArtwork)
        {
            args.Add("--embed-thumbnail");
            args.Add("--convert-thumbnails");
            args.Add("jpg");
        }
        if (!string.IsNullOrWhiteSpace(req.PreferredLanguage) && req.PreferredLanguage != "none")
        {
            args.Add("--sub-langs");
            args.Add(req.PreferredLanguage);
        }

        if (req.UseAria2c && HasExecutable("aria2c"))
        {
            args.Add("--downloader");
            args.Add("aria2c");
            args.Add("--downloader-args");
            args.Add("aria2c:-x 16 -s 16 -k 1M --continue=true");
        }

        var outputTemplate = req.JellyfinLayout
            ? Path.Combine(req.OutputDirectory, "%(artist,uploader|Unknown Artist)s", "%(album|Singles)s", "%(track_number,playlist_index|01)02d - %(title)s.%(ext)s")
            : Path.Combine(req.OutputDirectory, "%(artist,uploader|Unknown Artist)s - %(title)s.%(ext)s");
        args.Add("-o");
        args.Add(outputTemplate);

        string? custom = req.CustomYtDlpArgs;
        if (string.IsNullOrWhiteSpace(custom) && !string.IsNullOrWhiteSpace(req.TemplateId))
        {
            lock (_persistLock)
                custom = _templates.FirstOrDefault(t => t.Id == req.TemplateId)?.CommandArgs;
        }
        if (!string.IsNullOrWhiteSpace(custom))
        {
            foreach (var tok in SplitCommandLine(custom))
                args.Add(tok);
        }

        var ds = DownloadSettings.Load();
        ds.AppendYtDlpFlags(args);

        args.Add(req.Url);
        return args;
    }

    private static async Task<(bool Ok, string? OutputPath, string Error)> RunYtDlpAsync(
        IReadOnlyList<string> args, Action<double> onProgress, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("yt-dlp")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start yt-dlp.");
        using var reg = ct.Register(() => { try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { } });

        string? lastDest = null;
        var errLines = new List<string>();
        var pctRx = new Regex(@"(\d{1,3}(?:\.\d+)?)%", RegexOptions.Compiled);

        var outTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync(ct)) != null)
            {
                var m = pctRx.Match(line);
                if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var pct))
                    onProgress(Math.Clamp(pct, 0, 100));
                if (line.Contains("Destination:", StringComparison.OrdinalIgnoreCase))
                    lastDest = line.Split("Destination:", 2)[1].Trim();
            }
        }, ct);

        var errTask = Task.Run(async () =>
        {
            string? line;
            while ((line = await proc.StandardError.ReadLineAsync(ct)) != null)
                if (!string.IsNullOrWhiteSpace(line)) errLines.Add(line);
        }, ct);

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        return (proc.ExitCode is 0 or 101, lastDest, string.Join("\n", errLines.TakeLast(6)));
    }

    public static string WriteM3u8Playlist(string directory, string name)
    {
        var audioExts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp3", ".m4a", ".opus", ".flac", ".wav", ".ogg" };
        var files = Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(f => audioExts.Contains(Path.GetExtension(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var safeName = Regex.Replace(name, @"[^a-zA-Z0-9._\- ]", "_").Trim();
        if (string.IsNullOrEmpty(safeName)) safeName = "playlist";
        var m3uPath = Path.Combine(directory, safeName + ".m3u8");
        var lines = new List<string> { "#EXTM3U" };
        foreach (var f in files)
            lines.Add(Path.GetRelativePath(directory, f).Replace('\\', '/'));
        File.WriteAllLines(m3uPath, lines);
        return m3uPath;
    }

    private static bool HasExecutable(string name)
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var full = Path.Combine(dir, name);
            if (File.Exists(full)) return true;
        }
        return false;
    }

    private static IEnumerable<string> SplitCommandLine(string input)
    {
        var matches = Regex.Matches(input, @"[\""].+?[\""]|[^ ]+");
        foreach (Match m in matches)
            yield return m.Value.Trim('"');
    }

    private void LoadState()
    {
        lock (_persistLock)
        {
            TryLoadItems(_historyPath);
            TryLoadItems(_queuePath);
            if (File.Exists(_templatesPath))
            {
                try
                {
                    var loaded = JsonSerializer.Deserialize<List<DownloadTemplate>>(File.ReadAllText(_templatesPath));
                    if (loaded != null) _templates.AddRange(loaded);
                }
                catch { }
            }
        }
    }

    private void TryLoadItems(string path)
    {
        if (!File.Exists(path)) return;
        try
        {
            var list = JsonSerializer.Deserialize<List<DownloadItem>>(File.ReadAllText(path));
            if (list == null) return;
            foreach (var it in list) _items[it.Id] = it;
        }
        catch { }
    }

    private void PersistQueueAndHistory()
    {
        lock (_persistLock)
        {
            try
            {
                var all = _items.Values.ToList();
                var active = all.Where(i => i.Status is DownloadStatus.Queued or DownloadStatus.Running or DownloadStatus.Paused).ToList();
                File.WriteAllText(_queuePath, JsonSerializer.Serialize(active, JsonOpts));
                File.WriteAllText(_historyPath, JsonSerializer.Serialize(all, JsonOpts));
            }
            catch { }
        }
    }

    private void SaveTemplatesUnlocked()
    {
        try { File.WriteAllText(_templatesPath, JsonSerializer.Serialize(_templates, JsonOpts)); } catch { }
    }

    public void Dispose()
    {
        foreach (var cts in _activeCts.Values) { try { cts.Cancel(); cts.Dispose(); } catch { } }
        _activeCts.Clear();
        _slots.Dispose();
    }
}
