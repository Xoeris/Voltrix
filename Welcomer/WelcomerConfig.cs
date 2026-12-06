using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Voltrix.Shared;

namespace VoltWlc;

/// <summary>
/// Persists first-run Voltrix OOBE preferences to ~/.config/voltrix/ and signals the compositor
/// when setup completes so VoltDsk can take over seamlessly.
/// </summary>
internal static class WelcomerConfig
{
    public static string ConfigDir => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix");

    public static string CompletedMarkerPath => Path.Combine(ConfigDir, "welcomer-completed.json");

    public static bool IsCompleted => File.Exists(CompletedMarkerPath);

    public static void SaveTheme(string theme) // "rounded" | "sharped"
    {
        WriteJsonAtomic(Path.Combine(ConfigDir, "theme.json"), new JsonObject
        {
            ["theme"] = theme
        });
    }

    public static void SaveBlurStyle(string style) // "crystal" | "glass"
    {
        WriteJsonAtomic(Path.Combine(ConfigDir, "blur-style.json"), new JsonObject
        {
            ["style"] = style
        });
    }

    public static void SaveBlurQuality(string level) // "realtime" | "high" | "balanced" | "wallpaper" | "off"
    {
        WriteJsonAtomic(Path.Combine(ConfigDir, "blur.json"), new JsonObject
        {
            ["level"] = level
        });
    }

    public static void SaveAccent(string hex)
    {
        if (!AccentTheme.TryParse(hex, out var parsed)) return;
        WriteJsonAtomic(AccentTheme.ConfigPath, new JsonObject
        {
            ["Accent"] = AccentTheme.ToHex(parsed)
        });
        AccentTheme.ForceReload();
    }

    public static void SaveCursorSize(int size)
    {
        var path = Path.Combine(ConfigDir, "cursor-state.json");
        JsonObject doc;
        try
        {
            doc = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject()
                : new JsonObject();
        }
        catch
        {
            doc = new JsonObject();
        }

        doc["size"] = Math.Clamp(size, 16, 64);
        if (doc["theme_name"] is null)
            doc["theme_name"] = Environment.GetEnvironmentVariable("XCURSOR_THEME") ?? "default";

        WriteJsonAtomic(path, doc);
    }

    public static void SaveClockFormat(bool use24Hour)
    {
        var path = Path.Combine(ConfigDir, "desktop-preferences.json");
        JsonObject doc;
        try
        {
            doc = File.Exists(path)
                ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject()
                : new JsonObject();
        }
        catch
        {
            doc = new JsonObject();
        }

        doc["clock24Hour"] = use24Hour;
        WriteJsonAtomic(path, doc);
    }

    public static void SaveManualDpi(double scale)
    {
        try
        {
            var path = Path.Combine(ConfigDir, "dpi.json");
            WriteJsonAtomic(path, new JsonObject
            {
                ["scale"] = Math.Clamp(scale, 1.0, 2.5)
            });
        }
        catch { }
    }

    public static async Task ApplyWallpaperAsync(string wallpaperPath)
    {
        if (string.IsNullOrWhiteSpace(wallpaperPath) || !File.Exists(wallpaperPath)) return;

        // Try `vlt set wallpaper image <path>` when installed; otherwise write wallpaper.json directly.
        if (await TryRunVltAsync("set", "wallpaper", "image", wallpaperPath))
            return;

        WriteJsonAtomic(Path.Combine(ConfigDir, "wallpaper.json"), new JsonObject
        {
            ["mode"] = "image",
            ["value"] = wallpaperPath
        });
    }

    public static void MarkCompleted(string theme, string blurStyle, string blurQuality, string accentHex, double scale, int cursorSize, bool use24Hour)
    {
        if (Program.PreviewMode) return;

        WriteJsonAtomic(CompletedMarkerPath, new JsonObject
        {
            ["completed"] = true,
            ["completedAtUtc"] = DateTime.UtcNow.ToString("O"),
            ["version"] = "0.1.0",
            ["theme"] = theme,
            ["blurStyle"] = blurStyle,
            ["blurQuality"] = blurQuality,
            ["accent"] = accentHex,
            ["scale"] = scale,
            ["cursorSize"] = cursorSize,
            ["clock24Hour"] = use24Hour
        });
    }

    public static async Task<bool> NotifyCompositorCompleteAsync(CancellationToken ct = default)
    {
        if (Program.PreviewMode) return true;

        var sockPath = Environment.GetEnvironmentVariable("VOLTRIX_COMPOSITOR_CONTROL_SOCK");
        if (string.IsNullOrWhiteSpace(sockPath) || !File.Exists(sockPath))
            return false;

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(sockPath), ct);
            var payload = Encoding.UTF8.GetBytes("complete-welcomer");
            await socket.SendAsync(payload, SocketFlags.None, ct);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<string> DiscoverWallpapers()
    {
        var results = new List<string>();
        var candidates = new[]
        {
            "/usr/share/voltrix/wallpapers",
            Path.Combine(AppContext.BaseDirectory, "wallpapers"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../assets")),
            Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "assets"))
        };

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dir in candidates)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(dir, "wallpaper*.png").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var name = Path.GetFileName(file);
                    if (seen.Add(name))
                        results.Add(file);
                }
            }
            catch { }
        }

        return results;
    }

    public static async Task<(bool Ok, string Output)> RunCommandAsync(string fileName, string[] args, int timeoutMs = 8000)
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo(fileName)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            foreach (var a in args) proc.StartInfo.ArgumentList.Add(a);
            if (!proc.Start()) return (false, "Could not start process");

            using var cts = new CancellationTokenSource(timeoutMs);
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(cts.Token);
            var stderrTask = proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return (proc.ExitCode == 0, string.IsNullOrWhiteSpace(stdout) ? stderr.Trim() : stdout.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static void SaveAccountProfile(string displayName, string username)
    {
        WriteJsonAtomic(Path.Combine(ConfigDir, "profile.json"), new JsonObject
        {
            ["displayName"] = displayName,
            ["username"] = username,
            ["updatedAtUtc"] = DateTime.UtcNow.ToString("O")
        });
    }

    public static async Task<(bool Ok, string Message)> ApplyAccountPasswordsAsync(
        string username,
        string? userPassword,
        string? rootPassword,
        bool samePasswordForRoot)
    {
        var effectiveRoot = samePasswordForRoot ? userPassword : rootPassword;
        var hasUser = !string.IsNullOrEmpty(userPassword);
        var hasRoot = !string.IsNullOrEmpty(effectiveRoot);
        if (!hasUser && !hasRoot)
            return (true, "Keeping existing account passwords.");

        if (Program.PreviewMode)
            return (true, "Preview mode: account password choices validated (system accounts untouched).");

        var lines = new List<string>();
        if (hasUser) lines.Add($"{username}:{userPassword}");
        if (hasRoot) lines.Add($"root:{effectiveRoot}");
        var payload = string.Join('\n', lines) + "\n";

        var helper = File.Exists("/usr/bin/pkexec") ? "pkexec" : "sudo";
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo(helper)
                {
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                }
            };
            proc.StartInfo.ArgumentList.Add("chpasswd");
            if (!proc.Start()) return (false, "Could not launch chpasswd.");
            await proc.StandardInput.WriteAsync(payload);
            proc.StandardInput.Close();
            using var cts = new CancellationTokenSource(15000);
            var stderr = await proc.StandardError.ReadToEndAsync(cts.Token);
            await proc.WaitForExitAsync(cts.Token);
            return proc.ExitCode == 0
                ? (true, "User and root passwords updated.")
                : (false, string.IsNullOrWhiteSpace(stderr) ? "Authorization cancelled or failed." : stderr.Trim());
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public static string? FindVoltrixSourceRoot()
    {
        var candidates = new[]
        {
            Directory.GetCurrentDirectory(),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../..")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Projects/Programmings/applications/open-source/Voltrix")
        };
        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "Update.sh")) && File.Exists(Path.Combine(dir, "Build.sh")))
                return dir;
        }
        return null;
    }

    public static async Task<(string State, string Title, string Detail, bool CanInstall)> CheckUpdatesAsync()
    {
        var repo = FindVoltrixSourceRoot();
        if (repo is null)
        {
            return ("up_to_date", "Voltrix is ready", "Installed system build detected. You can check for updates later from Voltrix Settings.", false);
        }

        // Check git branch & commit first
        var (okRev, revOut) = await RunCommandAsync("git", ["-C", repo, "rev-parse", "--short", "HEAD"], 4000);
        var (okBranch, branchOut) = await RunCommandAsync("git", ["-C", repo, "rev-parse", "--abbrev-ref", "HEAD"], 4000);
        var currentLabel = okRev ? $"{(okBranch ? branchOut : "main")} @ {revOut}" : "local build";

        // Try fetching remote refs (short timeout so offline setups don't hang)
        var (okFetch, fetchOut) = await RunCommandAsync("git", ["-C", repo, "fetch", "--quiet", "--dry-run"], 7000);
        if (!okFetch)
        {
            return ("offline", "Unable to reach update server", $"Current build: {currentLabel}. Connect to Wi-Fi or continue offline ({fetchOut}).", false);
        }

        var (okCount, countOut) = await RunCommandAsync("git", ["-C", repo, "rev-list", "--count", "HEAD..@{u}"], 4000);
        if (okCount && int.TryParse(countOut.Trim(), out var behind) && behind > 0)
        {
            return ("available", $"{behind} Voltrix update(s) available", $"Current build: {currentLabel}. Run Update.sh now or update later in Settings.", true);
        }

        return ("up_to_date", "Voltrix is up to date", $"Running latest build ({currentLabel}).", false);
    }

    public static async Task<(bool Ok, string Message)> RunUpdateAsync()
    {
        if (Program.PreviewMode)
        {
            await Task.Delay(900);
            return (true, "Preview mode: update check simulated cleanly.");
        }

        var repo = FindVoltrixSourceRoot();
        if (repo is null) return (false, "Voltrix source directory not found.");
        var updateScript = Path.Combine(repo, "Update.sh");
        if (!File.Exists(updateScript)) return (false, "Update.sh not found.");

        var (okPull, pullOut) = await RunCommandAsync("git", ["-C", repo, "pull", "--ff-only"], 20000);
        if (!okPull) return (false, $"git pull failed: {pullOut}");
        return (true, "Repository updated. Run ./Update.sh after setup completes to rebuild updated components.");
    }

    private static async Task<bool> TryRunVltAsync(params string[] args)
    {
        var vltPath = File.Exists("/usr/local/bin/vlt") ? "/usr/local/bin/vlt" : "vlt";
        var (ok, _) = await RunCommandAsync(vltPath, args, 5000);
        return ok;
    }

    /// <summary>Built-in apps the user can keep or hide: key, display name, one-line blurb, .desktop id.</summary>
    public static readonly (string Key, string Name, string Blurb, string Desktop)[] BuiltInApps =
    [
        ("filewave", "Filewave", "File manager and file chooser", "voltrix-filewave"),
        ("musify", "Musify", "Music player with synced lyrics", "voltrix-musify"),
        ("medialux", "Medialux", "Photo and video player", "voltrix-medialux"),
        ("aurevia", "Aurevia", "Chromium-based web browser", "voltrix-aurevia"),
        ("hide", "HIDE", "Code and text editor", "voltrix-hide"),
        ("arx", "XoArx", "Archive manager", "voltrix-arx"),
        ("ariasphere", "Ariasphere", "System-wide audio effects", "voltrix-ariasphere")
    ];

    /// <summary>Records the choice and hides unchosen apps from launchers with a user-level NoDisplay override (reversible; nothing is uninstalled).</summary>
    public static void SaveBuiltInApps(IReadOnlyDictionary<string, bool> choices)
    {
        var obj = new JsonObject();
        foreach (var (key, _, _, desktop) in BuiltInApps)
        {
            var keep = !choices.TryGetValue(key, out var v) || v;
            obj[key] = keep;
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "applications");
                var path = Path.Combine(dir, desktop + ".desktop");
                if (keep)
                {
                    if (File.Exists(path) && File.ReadAllText(path).Contains("X-Voltrix-Welcomer-Hidden")) File.Delete(path);
                }
                else
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(path, $"[Desktop Entry]\nType=Application\nName={desktop}\nNoDisplay=true\nHidden=true\nX-Voltrix-Welcomer-Hidden=true\n");
                }
            }
            catch { }
        }
        WriteJsonAtomic(Path.Combine(ConfigDir, "builtin-apps.json"), obj);
    }

    private static void WriteJsonAtomic(string path, JsonObject obj)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(tmp, path, overwrite: true);
        }
        catch { }
    }
}
