using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Voltrix.Shared;

namespace VoltDsk;

public partial class MainWindow
{
    // Multi-Instances per Mode-System: an Electron/Chromium app (Claude Desktop, VS Code, Discord, ...) holds a single-instance
    // lock inside its user-data dir, so launching it again only wakes the first process, which lives in another Mode. When the
    // app already runs in a different Mode and has no window in this one, the new process gets its own user-data dir per Mode
    // (~/.local/share/voltrix/profiles/<app>/<mode>), so it is a real second instance that opens its window here. The first
    // instance keeps the app's normal profile; the per-Mode profile is stable, so its sign-in and settings persist.
    private void ApplyPerModeInstance(System.Diagnostics.ProcessStartInfo start, DesktopApp app, string executable)
    {
        try
        {
            if (start.ArgumentList.Any(a => a.StartsWith("--user-data-dir", StringComparison.Ordinal))) return;
            var windows = _dockWindows.ToList();
            if (windows.Any(w => MatchesApp(app, w.AppId))) return;   // already has a window in this Mode: a new task joins it
            if (!ReadAllWindows().Any(w => MatchesApp(app, w.AppId))) return;   // not running anywhere else: normal launch
            if (!IsElectronProgram(start.FileName ?? executable)) return;
            var mode = ModeSystemManager.GetCurrentModeId(DisplayIndex);
            var key = new string(Path.GetFileNameWithoutExtension(app.Id).ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
            var safeMode = new string(mode.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
            if (key.Length == 0 || safeMode.Length == 0) return;
            var dataRoot = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var profile = Path.Combine(dataRoot, "voltrix", "profiles", key, safeMode);
            var fresh = !File.Exists(Path.Combine(profile, ".voltrix-seeded"));
            Directory.CreateDirectory(profile);
            if (fresh) SeedProfileSignIn(app, key, profile);
            start.ArgumentList.Insert(0, $"--user-data-dir={profile}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>
    /// A new per-Mode profile starts from the app's normal profile: only the sign-in and settings files are copied (cookies, local
    /// storage, IndexedDB, config), never caches or session data, so the second instance is already signed in. Electron encrypts
    /// these with the same keyring key for every profile of the app, so the copy stays readable. Done once per profile.
    /// </summary>
    private static void SeedProfileSignIn(DesktopApp app, string key, string profile)
    {
        try
        {
            var configRoot = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            var source = new[] { app.Name, key, Path.GetFileNameWithoutExtension(app.Id) }
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .SelectMany(n => Directory.EnumerateDirectories(configRoot).Where(d => Path.GetFileName(d).Equals(n, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "Cookies")) || File.Exists(Path.Combine(d, "Network", "Cookies")) || File.Exists(Path.Combine(d, "config.json")));
            if (source is not null)
            {
                foreach (var name in new[] { "Cookies", "Cookies-journal", "config.json", "Preferences", "Local State", "Network/Cookies", "Network/Cookies-journal",
                             "Network/Network Persistent State", "Network/TransportSecurity" })
                    CopyIfExists(Path.Combine(source, name), Path.Combine(profile, name));
                foreach (var name in new[] { "Local Storage", "IndexedDB", "Session Storage", "WebStorage" })
                    CopyDirectory(Path.Combine(source, name), Path.Combine(profile, name));
            }
            File.WriteAllText(Path.Combine(profile, ".voltrix-seeded"), "");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static void CopyIfExists(string from, string to)
    {
        if (!File.Exists(from)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, true);
    }

    private static void CopyDirectory(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from))
            try { File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true); } catch (IOException) { }
        foreach (var directory in Directory.EnumerateDirectories(from))
            CopyDirectory(directory, Path.Combine(to, Path.GetFileName(directory)));
    }

    /// <summary>True for an Electron/Chromium program, following up to three levels of `exec /path` wrapper scripts.</summary>
    private static bool IsElectronProgram(string path)
    {
        for (var hop = 0; hop < 4 && File.Exists(path); hop++)
        {
            var real = new FileInfo(path).ResolveLinkTarget(true)?.FullName ?? path;
            var directory = Path.GetDirectoryName(real) ?? "";
            if (File.Exists(Path.Combine(directory, "icudtl.dat")) && File.Exists(Path.Combine(directory, "resources.pak"))
                || File.Exists(Path.Combine(directory, "resources", "app.asar"))) return true;
            string head;
            using (var stream = File.OpenRead(real))
            {
                var buffer = new byte[65536];
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read < 2 || buffer[0] != '#' || buffer[1] != '!') return false;
                head = System.Text.Encoding.UTF8.GetString(buffer, 0, read);
            }
            var match = Regex.Matches(head, @"(?m)^\s*exec\s+(?:-a\s+\S+\s+)?""?(/[^\s""]+)").Cast<Match>().LastOrDefault();
            if (match is null) return false;
            path = match.Groups[1].Value;
        }
        return false;
    }
}
