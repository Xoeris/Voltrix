using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Voltrix.Settings;

/// <summary>
/// Smart-Auto GitHub Releases updater for Voltrix Settings.
/// Auto-discovers GitHub repositories from installed foreign pacman packages (including ArtCraft / Storyteller apps
/// like EffectCraft, VectorCraft, WordCraft, PhotoCraft, SoundCraft, PDFCraft) plus user-configured repos in
/// ~/.config/voltrix/github-updates.json, selects the best matching release asset for this Linux CPU architecture
/// (.pkg.tar.zst -> .pkg.tar.xz -> .AppImage -> .flatpak), and installs updates with streaming progress.
/// </summary>
internal static class GitHubReleaseUpdater
{
    public sealed record TrackedRepo(string PackageName, string Repo, string InstalledVersion, string? AssetPattern = null);

    public sealed record PendingGitHubUpdate(
        string PackageName,
        string Repo,
        string CurrentVersion,
        string NewVersion,
        string AssetName,
        string DownloadUrl,
        string AssetKind); // "pacman" | "appimage" | "flatpak"

    public sealed class CustomRepoEntry
    {
        public string Repo { get; set; } = "";
        public string? PackageName { get; set; }
        public string? AssetPattern { get; set; }
    }

    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly HttpClient WebHttp = CreateWebHttpClient(TimeSpan.FromSeconds(15));
    private static readonly HttpClient DownloadHttp = CreateWebHttpClient(Timeout.InfiniteTimeSpan);
    private static readonly Regex GhUrlRx = new(@"github\.com/([A-Za-z0-9_.-]+)/([A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ArtCraftUrlRx = new(@"getartcraft\.com/apps/([A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DownloadHrefRx = new(@"href=""(/[^""]+/releases/download/[^""]+)""", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<string, string> KnownPackageRepos = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ai.storyteller.effectcraft"] = "storytold/effectcraft",
        ["ai.storyteller.vectorcraft"] = "storytold/vectorcraft",
        ["ai.storyteller.wordcraft"] = "storytold/wordcraft",
        ["ai.storyteller.photocraft"] = "storytold/photocraft",
        ["ai.storyteller.soundcraft"] = "storytold/soundcraft",
        ["ai.storyteller.pdfcraft"] = "storytold/pdfcraft",
        ["ai.storyteller.craft-launcher"] = "storytold/craft-launcher",
    };

    public static string ConfigPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "github-updates.json");

    private static HttpClient CreateHttpClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(18) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Voltrix-Settings", "1.0"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        var token = ResolveGitHubToken();
        if (!string.IsNullOrWhiteSpace(token))
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static HttpClient CreateWebHttpClient(TimeSpan timeout)
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = timeout,
        };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Voltrix-Settings", "1.0"));
        return c;
    }

    private static string? ResolveGitHubToken()
    {
        var env = Environment.GetEnvironmentVariable("VOLTRIX_GITHUB_TOKEN") ?? Environment.GetEnvironmentVariable("GITHUB_TOKEN");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        try
        {
            var tokenFile = Path.Combine(Path.GetDirectoryName(ConfigPath)!, "github-token");
            if (File.Exists(tokenFile))
            {
                var t = File.ReadAllText(tokenFile).Trim();
                if (!string.IsNullOrWhiteSpace(t)) return t;
            }
        }
        catch { }
        return null;
    }

    public static List<CustomRepoEntry> LoadCustomRepos()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return [];
            return JsonSerializer.Deserialize<List<CustomRepoEntry>>(File.ReadAllText(ConfigPath)) ?? [];
        }
        catch { return []; }
    }

    public static void AddCustomRepo(string repoSpec, string? packageName = null)
    {
        var clean = NormalizeRepoSpec(repoSpec);
        if (clean is null) return;
        var list = LoadCustomRepos();
        if (!list.Any(r => r.Repo.Equals(clean, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(new CustomRepoEntry { Repo = clean, PackageName = string.IsNullOrWhiteSpace(packageName) ? null : packageName.Trim() });
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public static string? NormalizeRepoSpec(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        var m = GhUrlRx.Match(s);
        if (m.Success) s = $"{m.Groups[1].Value}/{m.Groups[2].Value}";
        s = s.Trim('/');
        if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s[..^4];
        var parts = s.Split('/');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 ? $"{parts[0]}/{parts[1]}" : null;
    }

    public static async Task<List<TrackedRepo>> DiscoverTrackedReposAsync()
    {
        var discovered = new Dictionary<string, TrackedRepo>(StringComparer.OrdinalIgnoreCase);
        var installedVersions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // 1. Inspect foreign packages (`pacman -Qmi`)
        var qmi = await Shell.RunAsync(TimeSpan.FromSeconds(15), "pacman", "-Qmi");
        if (qmi.ExitCode == 0 && !string.IsNullOrWhiteSpace(qmi.Output))
        {
            string? pkgName = null, pkgVer = null, pkgUrl = null;
            void Commit()
            {
                if (string.IsNullOrWhiteSpace(pkgName) || string.IsNullOrWhiteSpace(pkgVer)) return;
                installedVersions[pkgName] = pkgVer;
                if (pkgName.EndsWith("-debug", StringComparison.OrdinalIgnoreCase) ||
                    pkgName.EndsWith("-git", StringComparison.OrdinalIgnoreCase))
                    return;

                string? repo = null;
                if (KnownPackageRepos.TryGetValue(pkgName, out var known))
                    repo = known;
                else if (pkgName.StartsWith("ai.storyteller.", StringComparison.OrdinalIgnoreCase))
                    repo = "storytold/" + pkgName["ai.storyteller.".Length..];
                else if (!string.IsNullOrWhiteSpace(pkgUrl))
                {
                    var art = ArtCraftUrlRx.Match(pkgUrl);
                    if (art.Success)
                        repo = "storytold/" + art.Groups[1].Value;
                    else
                    {
                        var gh = GhUrlRx.Match(pkgUrl);
                        if (gh.Success)
                        {
                            var r = gh.Groups[2].Value;
                            if (r.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) r = r[..^4];
                            repo = $"{gh.Groups[1].Value}/{r}";
                        }
                    }
                }

                if (repo is not null && !discovered.ContainsKey(repo))
                    discovered[repo] = new TrackedRepo(pkgName, repo, pkgVer);
            }

            foreach (var rawLine in qmi.Output.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) { Commit(); pkgName = pkgVer = pkgUrl = null; continue; }
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line[..colon].Trim();
                var val = line[(colon + 1)..].Trim();
                if (key.Equals("Name", StringComparison.OrdinalIgnoreCase)) pkgName = val;
                else if (key.Equals("Version", StringComparison.OrdinalIgnoreCase)) pkgVer = val;
                else if (key.Equals("URL", StringComparison.OrdinalIgnoreCase)) pkgUrl = val;
            }
            Commit();
        }

        // 2. Merge custom user repos from ~/.config/voltrix/github-updates.json
        foreach (var entry in LoadCustomRepos())
        {
            var repo = NormalizeRepoSpec(entry.Repo);
            if (repo is null) continue;
            var pkg = !string.IsNullOrWhiteSpace(entry.PackageName) ? entry.PackageName : repo.Split('/')[1];
            var ver = installedVersions.TryGetValue(pkg, out var v) ? v : "0.0.0";
            discovered[repo] = new TrackedRepo(pkg, repo, ver, entry.AssetPattern);
        }

        return discovered.Values.ToList();
    }

    public static async Task<(List<PendingGitHubUpdate> Updates, int CheckedCount, string? Error)> CheckUpdatesAsync()
    {
        var tracked = await DiscoverTrackedReposAsync();
        if (tracked.Count == 0)
            return ([], 0, null);

        var updates = new List<PendingGitHubUpdate>();
        var gate = new SemaphoreSlim(4, 4);
        string? rateLimitError = null;
        int checkedCount = 0;

        var tasks = tracked.Select(async item =>
        {
            await gate.WaitAsync();
            try
            {
                // 1. Zero-rate-limit web redirect check: https://github.com/{repo}/releases/latest -> .../releases/tag/{tag}
                var webUpdate = await CheckViaWebReleaseAsync(item);
                if (webUpdate.Checked)
                {
                    Interlocked.Increment(ref checkedCount);
                    if (webUpdate.Update is not null)
                        lock (updates) updates.Add(webUpdate.Update);
                    return;
                }

                // 2. Only fall back to GitHub REST API when an explicit token is configured (avoids 60/hr IP rate limit)
                if (string.IsNullOrWhiteSpace(ResolveGitHubToken()))
                    return;
                using var resp = await Http.GetAsync($"https://api.github.com/repos/{item.Repo}/releases/latest");
                if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429)
                {
                    rateLimitError = "GitHub API rate limit reached (set VOLTRIX_GITHUB_TOKEN to increase).";
                    return;
                }
                if (!resp.IsSuccessStatusCode) return;
                Interlocked.Increment(ref checkedCount);

                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(tag)) return;

                var latestVer = NormalizeVersion(tag);
                var currentVer = NormalizeVersion(item.InstalledVersion);
                if (!await IsNewerVersionAsync(currentVer, latestVer)) return;

                if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
                    return;

                var pairs = new List<(string Name, string Url)>();
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                        pairs.Add((name, url));
                }

                var best = SelectBestAsset(pairs, item.AssetPattern);
                if (best is null) return;

                lock (updates)
                {
                    updates.Add(new PendingGitHubUpdate(
                        item.PackageName,
                        item.Repo,
                        item.InstalledVersion,
                        tag.TrimStart('v', 'V'),
                        best.Value.Name,
                        best.Value.Url,
                        best.Value.Kind));
                }
            }
            catch { /* skip unreachable repo */ }
            finally { gate.Release(); }
        });

        await Task.WhenAll(tasks);
        return (updates.OrderBy(u => u.PackageName, StringComparer.OrdinalIgnoreCase).ToList(), checkedCount, rateLimitError);
    }

    private static async Task<(bool Checked, PendingGitHubUpdate? Update)> CheckViaWebReleaseAsync(TrackedRepo item)
    {
        try
        {
            using var headReq = new HttpRequestMessage(HttpMethod.Head, $"https://github.com/{item.Repo}/releases/latest");
            using var headResp = await WebHttp.SendAsync(headReq, HttpCompletionOption.ResponseHeadersRead);
            var finalUri = headResp.RequestMessage?.RequestUri?.AbsolutePath ?? "";
            const string marker = "/releases/tag/";
            var idx = finalUri.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                // Repo exists but has no GitHub Releases (redirected to /releases) — mark checked, no update.
                return (headResp.IsSuccessStatusCode, null);
            }

            var tag = Uri.UnescapeDataString(finalUri[(idx + marker.Length)..].Trim('/'));
            if (string.IsNullOrWhiteSpace(tag)) return (false, null);

            var latestVer = NormalizeVersion(tag);
            var currentVer = NormalizeVersion(item.InstalledVersion);
            if (!await IsNewerVersionAsync(currentVer, latestVer))
                return (true, null); // Up-to-date! Zero API calls used.

            // Newer tag found -> fetch expanded_assets HTML fragment (also zero API rate limit)
            using var assetsResp = await WebHttp.GetAsync($"https://github.com/{item.Repo}/releases/expanded_assets/{Uri.EscapeDataString(tag)}");
            if (!assetsResp.IsSuccessStatusCode) return (false, null);
            var html = await assetsResp.Content.ReadAsStringAsync();

            var pairs = new List<(string Name, string Url)>();
            foreach (Match m in DownloadHrefRx.Matches(html))
            {
                var relPath = m.Groups[1].Value;
                var fileName = Uri.UnescapeDataString(Path.GetFileName(relPath));
                if (!string.IsNullOrWhiteSpace(fileName))
                    pairs.Add((fileName, "https://github.com" + relPath));
            }

            var best = SelectBestAsset(pairs, item.AssetPattern);
            if (best is null) return (true, null);

            return (true, new PendingGitHubUpdate(
                item.PackageName,
                item.Repo,
                item.InstalledVersion,
                tag.TrimStart('v', 'V'),
                best.Value.Name,
                best.Value.Url,
                best.Value.Kind));
        }
        catch
        {
            return (false, null);
        }
    }

    private static string NormalizeVersion(string raw)
    {
        var s = raw.Trim();
        // Strip leading epoch (e.g., 1:2.1.7-1 -> 2.1.7-1)
        var colon = s.IndexOf(':');
        if (colon > 0 && s[..colon].All(char.IsDigit)) s = s[(colon + 1)..];
        // Strip leading tag prefixes like "v", "release-", "effectcraft-"
        var m = Regex.Match(s, @"\d+(?:\.\d+)+(?:[a-zA-Z0-9._+-]*)?");
        if (m.Success) s = m.Value;
        // Strip Arch pkgrel suffix (-1, -2) for upstream comparison
        var dash = s.LastIndexOf('-');
        if (dash > 0 && s[(dash + 1)..].All(char.IsDigit)) s = s[..dash];
        return s;
    }

    private static async Task<bool> IsNewerVersionAsync(string current, string latest)
    {
        if (string.Equals(current, latest, StringComparison.OrdinalIgnoreCase)) return false;
        if (Shell.Exists("vercmp"))
        {
            var res = await Shell.RunAsync(TimeSpan.FromSeconds(5), "vercmp", current, latest);
            if (res.ExitCode == 0 && int.TryParse(res.Output.Trim(), out var cmp))
                return cmp < 0;
        }
        return Version.TryParse(current, out var v1) && Version.TryParse(latest, out var v2) && v2 > v1;
    }

    private static (string Name, string Url, string Kind)? SelectBestAsset(IEnumerable<(string Name, string Url)> assets, string? customPattern)
    {
        bool isArm64 = RuntimeInformation.OSArchitecture == Architecture.Arm64;
        (string Name, string Url, string Kind, int Score)? best = null;

        foreach (var (name, url) in assets)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;
            var lower = name.ToLowerInvariant();

            // Skip signatures, checksums, metadata, and non-Linux OS builds
            if (lower.EndsWith(".sig") || lower.EndsWith(".asc") || lower.EndsWith(".zsync") ||
                lower.EndsWith(".sha256") || lower.EndsWith(".txt") || lower.EndsWith(".json") ||
                lower.Contains("windows") || lower.Contains("win64") || lower.Contains("win32") ||
                lower.Contains("macos") || lower.Contains("darwin") || lower.Contains("osx") ||
                lower.Contains("freebsd") || lower.Contains("riscv64") || lower.EndsWith(".msi") ||
                lower.EndsWith(".exe") || lower.EndsWith(".dmg") || lower.EndsWith(".deb") ||
                lower.EndsWith(".rpm"))
                continue;

            // Architecture check
            bool mentionsX64 = lower.Contains("x86_64") || lower.Contains("amd64") || lower.Contains("x64");
            bool mentionsArm = lower.Contains("aarch64") || lower.Contains("arm64") || lower.Contains("armv7");
            if (isArm64 && mentionsX64 && !mentionsArm) continue;
            if (!isArm64 && mentionsArm && !mentionsX64) continue;

            if (!string.IsNullOrWhiteSpace(customPattern) && !Regex.IsMatch(name, customPattern, RegexOptions.IgnoreCase))
                continue;

            string? kind = null;
            int score = 0;
            if (lower.EndsWith(".pkg.tar.zst")) { kind = "pacman"; score = 100; }
            else if (lower.EndsWith(".pkg.tar.xz")) { kind = "pacman"; score = 95; }
            else if (lower.EndsWith(".appimage")) { kind = "appimage"; score = 80; }
            else if (lower.EndsWith(".flatpak") && Shell.Exists("flatpak")) { kind = "flatpak"; score = 70; }
            else continue;

            if ((isArm64 && mentionsArm) || (!isArm64 && mentionsX64)) score += 15;
            if (lower.Contains("linux")) score += 5;

            if (best is null || score > best.Value.Score)
                best = (name, url, kind, score);
        }

        return best is null ? null : (best.Value.Name, best.Value.Url, best.Value.Kind);
    }

    public static async Task<string?> DownloadAssetAsync(
        PendingGitHubUpdate update,
        Action<string> onLine,
        Func<bool>? isPaused = null,
        CancellationToken ct = default)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "voltrix", "updates", "github");
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, update.AssetName);

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long existing = File.Exists(dest) ? new FileInfo(dest).Length : 0;
                using var req = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
                if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);

                onLine(existing > 0
                    ? $"Resuming {update.AssetName} from {FormatBytes(existing)}..."
                    : $"Downloading {update.AssetName} from github.com/{update.Repo}...");

                using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    onLine($"Downloaded {update.AssetName} ({FormatBytes(existing)}).");
                    return dest;
                }
                resp.EnsureSuccessStatusCode();

                bool resuming = existing > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
                long startOffset = resuming ? existing : 0;
                var contentLen = resp.Content.Headers.ContentLength ?? -1;
                long total = contentLen > 0 ? startOffset + contentLen : -1;

                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(dest, resuming ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 65536, useAsync: true);
                var buf = new byte[65536];
                long readTotal = startOffset;
                long windowBytes = 0;
                double smoothedBps = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var lastTick = sw.Elapsed;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    while (isPaused?.Invoke() == true)
                    {
                        ct.ThrowIfCancellationRequested();
                        await Task.Delay(120, ct);
                        lastTick = sw.Elapsed;
                        windowBytes = 0;
                    }
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    readTotal += n;
                    windowBytes += n;
                    var dt = (sw.Elapsed - lastTick).TotalSeconds;
                    if (dt >= 0.25)
                    {
                        var bps = windowBytes / dt;
                        smoothedBps = smoothedBps <= 0 ? bps : (smoothedBps * 0.65 + bps * 0.35);
                        windowBytes = 0;
                        lastTick = sw.Elapsed;
                        var speedStr = FormatSpeed(smoothedBps);
                        if (total > 0)
                        {
                            var pct = (int)(readTotal * 100 / total);
                            var etaStr = FormatEta(total - readTotal, smoothedBps);
                            onLine($"Downloading {update.AssetName}: {pct}% · {speedStr} ({FormatBytes(readTotal)} / {FormatBytes(total)}) · ETA {etaStr}");
                        }
                        else
                        {
                            onLine($"Downloading {update.AssetName}: {speedStr} ({FormatBytes(readTotal)})");
                        }
                    }
                }
                onLine($"Downloaded {update.AssetName} ({FormatBytes(readTotal)}).");
                return dest;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (attempt < 5)
            {
                onLine($"Connection interrupted ({ex.Message}); retrying ({attempt}/5)…");
                await Task.Delay(1500 * attempt, ct);
            }
        }
        return null;
    }

    private static string FormatEta(long remainingBytes, double bytesPerSec)
    {
        if (bytesPerSec <= 1 || remainingBytes <= 0) return "--";
        var sec = (long)Math.Ceiling(remainingBytes / bytesPerSec);
        if (sec >= 3600) return $"{sec / 3600}h {(sec % 3600) / 60}m";
        if (sec >= 60) return $"{sec / 60}m {sec % 60:D2}s";
        return $"{sec}s";
    }

    private static string FormatSpeed(double bytesPerSec) => FormatBytes((long)Math.Max(0, bytesPerSec)) + "/s";

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }
}
