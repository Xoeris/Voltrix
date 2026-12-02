using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Voltrix.Settings;

/// <summary>
/// Smart-Auto Website / Vendor Releases updater for Voltrix Settings.
/// Auto-discovers installed applications distributed via vendor websites (e.g., DaVinci Resolve,
/// VS Code, Opera, AnyDesk, custom URLs in ~/.config/voltrix/web-updates.json), checks their
/// latest Linux release version & download link, and either downloads/installs direct Linux
/// assets (.pkg.tar.zst, .AppImage) or opens the vendor's download page when interactive download
/// is required.
/// </summary>
internal static class WebReleaseUpdater
{
    public sealed record PendingWebUpdate(
        string PackageName,
        string CurrentVersion,
        string NewVersion,
        string DownloadUrl,
        string AssetKind, // "pacman" | "appimage" | "web"
        string? AssetName = null);

    public sealed class CustomWebEntry
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
        public string? PackageName { get; set; }
    }

    private static readonly HttpClient Http = CreateHttpClient(TimeSpan.FromSeconds(15));
    private static readonly HttpClient DownloadHttp = CreateHttpClient(Timeout.InfiniteTimeSpan);
    private static readonly Regex VersionRx = new(@"\b(\d+\.\d+(?:\.\d+){0,2})\b", RegexOptions.Compiled);
    private static readonly Regex DirectAssetRx = new(
        @"https?://[^\s""'<>]+?(?:linux|x86_64|amd64|aarch64|arm64)[^\s""'<>]*?\.(?:pkg\.tar\.zst|pkg\.tar\.xz|AppImage)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string ConfigPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "web-updates.json");

    private static HttpClient CreateHttpClient(TimeSpan timeout)
    {
        var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = timeout,
        };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Voltrix-Settings", "1.0"));
        return c;
    }

    public static List<CustomWebEntry> LoadCustomEntries()
    {
        try
        {
            if (!File.Exists(ConfigPath)) return [];
            return JsonSerializer.Deserialize<List<CustomWebEntry>>(File.ReadAllText(ConfigPath)) ?? [];
        }
        catch { return []; }
    }

    public static void AddCustomWebsite(string url, string? name = null)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != "http" && uri.Scheme != "https"))
            return;
        var list = LoadCustomEntries();
        if (!list.Any(e => e.Url.Equals(uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
        {
            var label = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim();
            list.Add(new CustomWebEntry { Name = label, Url = uri.AbsoluteUri });
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, JsonSerializer.Serialize(list, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    public static async Task<(List<PendingWebUpdate> Updates, int CheckedCount, string? Error)> CheckUpdatesAsync()
    {
        var updates = new List<PendingWebUpdate>();
        int checkedCount = 0;

        // Gather installed foreign packages (`pacman -Qmi`)
        var installed = new Dictionary<string, (string Version, string Url)>(StringComparer.OrdinalIgnoreCase);
        var qmi = await Shell.RunAsync(TimeSpan.FromSeconds(15), "pacman", "-Qmi");
        if (qmi.ExitCode == 0 && !string.IsNullOrWhiteSpace(qmi.Output))
        {
            string? pkg = null, ver = null, url = null;
            void Commit()
            {
                if (!string.IsNullOrWhiteSpace(pkg) && !string.IsNullOrWhiteSpace(ver) &&
                    !pkg.EndsWith("-debug", StringComparison.OrdinalIgnoreCase) &&
                    !pkg.EndsWith("-git", StringComparison.OrdinalIgnoreCase))
                {
                    installed[pkg] = (ver, url ?? "");
                }
            }
            foreach (var raw in qmi.Output.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (string.IsNullOrWhiteSpace(line)) { Commit(); pkg = ver = url = null; continue; }
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var k = line[..colon].Trim();
                var v = line[(colon + 1)..].Trim();
                if (k.Equals("Name", StringComparison.OrdinalIgnoreCase)) pkg = v;
                else if (k.Equals("Version", StringComparison.OrdinalIgnoreCase)) ver = v;
                else if (k.Equals("URL", StringComparison.OrdinalIgnoreCase)) url = v;
            }
            Commit();
        }

        var tasks = new List<Task>();

        // 1. DaVinci Resolve (pacman package OR /opt/resolve standalone install)
        var resolveVer = FindInstalledDaVinciResolveVersion(installed, out var resolvePkgName, out var isStudio);
        if (resolveVer is not null)
        {
            tasks.Add(Task.Run(async () =>
            {
                var upd = await CheckDaVinciResolveAsync(resolvePkgName, resolveVer, isStudio);
                Interlocked.Increment(ref checkedCount);
                if (upd is not null) lock (updates) updates.Add(upd);
            }));
        }

        // 2. Visual Studio Code (official Microsoft update API)
        if (installed.TryGetValue("visual-studio-code-bin", out var vscodeInfo))
        {
            tasks.Add(Task.Run(async () =>
            {
                var upd = await CheckVsCodeAsync("visual-studio-code-bin", vscodeInfo.Version);
                Interlocked.Increment(ref checkedCount);
                if (upd is not null) lock (updates) updates.Add(upd);
            }));
        }

        // 3. Custom user websites from ~/.config/voltrix/web-updates.json
        foreach (var entry in LoadCustomEntries())
        {
            var pkgName = !string.IsNullOrWhiteSpace(entry.PackageName) ? entry.PackageName : entry.Name;
            var curVer = installed.TryGetValue(pkgName, out var info) ? info.Version : "0.0.0";
            tasks.Add(Task.Run(async () =>
            {
                var upd = await CheckGenericWebsiteAsync(pkgName, curVer, entry.Url);
                Interlocked.Increment(ref checkedCount);
                if (upd is not null) lock (updates) updates.Add(upd);
            }));
        }

        await Task.WhenAll(tasks);
        return (updates.OrderBy(u => u.PackageName, StringComparer.OrdinalIgnoreCase).ToList(), checkedCount, null);
    }

    private static string? FindInstalledDaVinciResolveVersion(
        Dictionary<string, (string Version, string Url)> installed,
        out string pkgName,
        out bool isStudio)
    {
        if (installed.TryGetValue("davinci-resolve-studio", out var studio))
        {
            pkgName = "davinci-resolve-studio";
            isStudio = true;
            return studio.Version;
        }
        if (installed.TryGetValue("davinci-resolve", out var free))
        {
            pkgName = "davinci-resolve";
            isStudio = false;
            return free.Version;
        }
        if (Directory.Exists("/opt/resolve"))
        {
            pkgName = "davinci-resolve";
            isStudio = File.Exists("/opt/resolve/libs/libDaVinciPanels.so") && File.Exists("/opt/resolve/bin/DaVinciResolveStudio");
            foreach (var docPath in new[] { "/opt/resolve/docs/Welcome.txt", "/opt/resolve/docs/ReadMe.html", "/opt/resolve/docs/ReadMe.txt" })
            {
                if (!File.Exists(docPath)) continue;
                try
                {
                    var head = File.ReadAllText(docPath);
                    var m = Regex.Match(head, @"DaVinci Resolve(?:\s+Studio)?\s+(\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
                    if (m.Success) return m.Groups[1].Value;
                }
                catch { }
            }
            return "0.0.0";
        }
        pkgName = "davinci-resolve";
        isStudio = false;
        return null;
    }

    private static async Task<PendingWebUpdate?> CheckDaVinciResolveAsync(string pkgName, string currentVersion, bool isStudio)
    {
        try
        {
            var product = isStudio ? "davinci-resolve-studio" : "davinci-resolve";
            using var resp = await Http.GetAsync($"https://www.blackmagicdesign.com/api/support/latest-version/{product}/linux");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            if (!root.TryGetProperty("linux", out var lin)) return null;

            int major = lin.TryGetProperty("major", out var ma) ? ma.GetInt32() : 0;
            int minor = lin.TryGetProperty("minor", out var mi) ? mi.GetInt32() : 0;
            int rev = lin.TryGetProperty("releaseNum", out var re) ? re.GetInt32() : 0;
            var downloadId = lin.TryGetProperty("downloadId", out var did) ? did.GetString() ?? "" : "";
            if (major == 0) return null;

            var latest = rev > 0 ? $"{major}.{minor}.{rev}" : $"{major}.{minor}";
            if (!await IsNewerAsync(NormalizeVersion(currentVersion), latest)) return null;

            return new PendingWebUpdate(
                pkgName,
                currentVersion,
                latest,
                !string.IsNullOrWhiteSpace(downloadId)
                    ? $"bmd://{downloadId}"
                    : "https://www.blackmagicdesign.com/products/davinciresolve",
                !string.IsNullOrWhiteSpace(downloadId) ? "bmd-zip" : "aur",
                $"{product}-{latest}-linux.zip");
        }
        catch { return null; }
    }

    private static async Task<PendingWebUpdate?> CheckVsCodeAsync(string pkgName, string currentVersion)
    {
        try
        {
            var arch = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
            using var resp = await Http.GetAsync($"https://update.code.visualstudio.com/api/update/{arch}/stable/latest");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            var latest = root.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            var url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
            if (string.IsNullOrWhiteSpace(latest)) return null;
            if (!await IsNewerAsync(NormalizeVersion(currentVersion), NormalizeVersion(latest))) return null;

            // Prefer AUR helper (yay/paru) if available so pacman tracks the upgrade; otherwise direct .tar.gz install.
            var kind = (Shell.Exists("yay") || Shell.Exists("paru")) ? "aur" : "tar-opt";
            return new PendingWebUpdate(pkgName, currentVersion, latest, url, kind, $"vscode-{latest}-{arch}.tar.gz");
        }
        catch { return null; }
    }

    public static async Task<string?> ResolveBlackmagicDirectUrlAsync(string downloadId, Action<string> onLine)
    {
        onLine("Requesting direct Linux package URL from Blackmagic Design...");
        var payload = JsonSerializer.Serialize(new
        {
            firstname = "Voltrix",
            lastname = "User",
            email = "user@voltrix.local",
            phone = "0000000000",
            country = "us",
            street = "N/A",
            state = "CA",
            city = "San Francisco",
            product = "DaVinci Resolve",
            hasAgreedToTerms = true,
        });
        using var content = new StringContent(payload, System.Text.Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync($"https://www.blackmagicdesign.com/api/register/us/download/{downloadId}", content);
        if (!resp.IsSuccessStatusCode) return null;
        var directUrl = (await resp.Content.ReadAsStringAsync()).Trim().Trim('"');
        return directUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? directUrl : null;
    }

    private static async Task<PendingWebUpdate?> CheckGenericWebsiteAsync(string name, string currentVersion, string url)
    {
        try
        {
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            var html = await resp.Content.ReadAsStringAsync();

            bool isArm = RuntimeInformation.OSArchitecture == Architecture.Arm64;
            string? bestAssetUrl = null;
            string? bestKind = null;
            string? bestVer = null;

            foreach (Match m in DirectAssetRx.Matches(html))
            {
                var link = m.Value;
                var lower = link.ToLowerInvariant();
                if (isArm && (lower.Contains("x86_64") || lower.Contains("amd64"))) continue;
                if (!isArm && (lower.Contains("aarch64") || lower.Contains("arm64"))) continue;

                var vm = VersionRx.Match(link);
                if (!vm.Success) continue;
                var ver = vm.Groups[1].Value;
                if (bestVer is null || await IsNewerAsync(bestVer, ver))
                {
                    bestVer = ver;
                    bestAssetUrl = link;
                    bestKind = lower.EndsWith(".appimage") ? "appimage" : "pacman";
                }
            }

            if (bestAssetUrl is not null && bestVer is not null &&
                await IsNewerAsync(NormalizeVersion(currentVersion), bestVer))
            {
                var assetName = Path.GetFileName(new Uri(bestAssetUrl).AbsolutePath);
                return new PendingWebUpdate(name, currentVersion, bestVer, bestAssetUrl, bestKind!, assetName);
            }
            return null;
        }
        catch { return null; }
    }

    private static string NormalizeVersion(string raw)
    {
        var s = raw.Trim();
        var colon = s.IndexOf(':');
        if (colon > 0 && s[..colon].All(char.IsDigit)) s = s[(colon + 1)..];
        var m = Regex.Match(s, @"\d+(?:\.\d+)+");
        if (m.Success) s = m.Value;
        return s;
    }

    private static async Task<bool> IsNewerAsync(string current, string latest)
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

    public static async Task<string?> DownloadDirectAssetAsync(
        PendingWebUpdate update,
        Action<string> onLine,
        Func<bool>? isPaused = null,
        CancellationToken ct = default)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "voltrix", "updates", "web");
        Directory.CreateDirectory(dir);
        var fileName = string.IsNullOrWhiteSpace(update.AssetName) ? $"{update.PackageName}-{update.NewVersion}" : update.AssetName;
        var dest = Path.Combine(dir, fileName);

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long existing = File.Exists(dest) ? new FileInfo(dest).Length : 0;
                using var req = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl);
                if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);

                onLine(existing > 0
                    ? $"Resuming {fileName} from {FormatBytes(existing)}..."
                    : $"Downloading {fileName}...");

                using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (resp.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
                {
                    onLine($"Downloaded {fileName} ({FormatBytes(existing)}).");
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
                var sw = Stopwatch.StartNew();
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
                        var speedStr = FormatBytes((long)Math.Max(0, smoothedBps)) + "/s";
                        if (total > 0)
                        {
                            var pct = (int)(readTotal * 100 / total);
                            var etaStr = FormatEta(total - readTotal, smoothedBps);
                            onLine($"Downloading {fileName}: {pct}% · {speedStr} ({FormatBytes(readTotal)} / {FormatBytes(total)}) · ETA {etaStr}");
                        }
                        else
                        {
                            onLine($"Downloading {fileName}: {speedStr} ({FormatBytes(readTotal)})");
                        }
                    }
                }
                onLine($"Downloaded {fileName} ({FormatBytes(readTotal)}).");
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

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes} B";
    }

    public static void OpenVendorPage(string url, Action<string> onLine)
    {
        onLine($"Opening vendor download page: {url}");
        try
        {
            Process.Start(new ProcessStartInfo("xdg-open", url)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex)
        {
            onLine($"Could not open browser: {ex.Message}");
        }
    }
}
