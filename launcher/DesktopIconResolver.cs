using System.Diagnostics;
using Avalonia.Media.Imaging;

namespace VoltDsk;

internal static class DesktopIconResolver
{
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, Bitmap?> AppCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, DateTime> AppMisses = new(StringComparer.OrdinalIgnoreCase);

    // Apps whose icon Voltrix draws itself, in the same style as the Filewave, XCU and Settings icons
    // (Assets/app-icons/<name>.png). Keys are desktop ids, window class names or app names. Only VoltMsc: the regular Musify
    // keeps the icon of its own desktop entry.
    private static readonly Dictionary<string, string> BundledIcons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["voltrix-filewave"] = "filewave",
        ["filewave"] = "filewave",
        ["voltrix-musify"] = "musify",
        ["voltmsc"] = "musify",
        ["voltrix-aurevia"] = "aurevia",
        ["aurevia"] = "aurevia",
        ["voltrix-medialux"] = "medialux",
        ["medialux"] = "medialux",
        ["voltrix-arx"] = "arx",
        ["voltarx"] = "arx",
        ["xoarx"] = "arx",
        ["voltafx"] = "ariasphere",
        ["voltrix-ariasphere"] = "ariasphere",
        ["ariasphere"] = "ariasphere",
        ["ariasphere audio fx"] = "ariasphere",
        ["voltrix-hide-lite"] = "hide-lite",
        ["hide-lite"] = "hide-lite",
        ["voltrix-hide"] = "hide",
        ["hide"] = "hide",
        ["voltrix.terminal"] = "xcu",
        ["voltrix-terminal"] = "xcu",
        ["xcu"] = "xcu",
        ["terminal"] = "xcu",
        ["voltrix.settings"] = "settings",
        ["voltrix-settings"] = "settings",
        ["voltide"] = "voltide",
    };
    private static readonly Dictionary<string, Bitmap?> BundledCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True while Musify on this machine is VoltMsc (no separately installed Musify has its own desktop entry). Then the name
    /// "Musify", which is what VoltMsc's tray item and windows call themselves, also gets the VoltMsc icon.
    /// </summary>
    public static bool MusifyIsVoltMsc { get; set; }

    /// <summary>The bundled icon for <paramref name="key"/> (an app id, desktop file name, window class or app name), or null.</summary>
    public static Bitmap? Bundled(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (key.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) key = key[..^".desktop".Length];
        if (!BundledIcons.TryGetValue(key, out var name))
        {
            if (!(MusifyIsVoltMsc && key.Equals("musify", StringComparison.OrdinalIgnoreCase))) return null;
            name = "musify";
        }
        if (BundledCache.TryGetValue(name, out var cached)) return cached;
        Bitmap? bitmap = null;
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://VoltDsk/Assets/app-icons/{name}.png"));
            bitmap = new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or FileNotFoundException or ArgumentException) { }
        BundledCache[name] = bitmap;
        return bitmap;
    }

    public static Bitmap? LoadForAppId(string? appId)
    {
        if (string.IsNullOrWhiteSpace(appId)) return null;
        if (Bundled(appId) is { } bundled) return bundled;
        if (AppCache.TryGetValue(appId, out var cached)) return cached;
        // A window without an application id is identified by its title, which can change several times a second
        // (terminal spinners). Remember failures for a while instead of searching every desktop file again each time.
        if (AppMisses.TryGetValue(appId, out var retryAt) && DateTime.UtcNow < retryAt) return null;

        var iconName = FindDesktopIcon(appId) ?? appId;
        var icon = Load(iconName);
        if (icon is null && appId.StartsWith("steam_app_", StringComparison.OrdinalIgnoreCase))
        {
            var steamId = appId["steam_app_".Length..].Trim();
            if (!string.IsNullOrEmpty(steamId))
                icon = Load($"steam_icon_{steamId}") ?? LoadSteamCacheIcon(steamId);
        }
        if (icon is not null) AppCache[appId] = icon;
        else
        {
            if (AppMisses.Count > 512) AppMisses.Clear();
            AppMisses[appId] = DateTime.UtcNow.AddSeconds(30);
        }
        return icon;
    }

    private static Bitmap? LoadSteamCacheIcon(string steamId)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] hicolorSizes = { "256x256", "192x192", "128x128", "96x96", "64x64", "48x48", "32x32" };
        foreach (var size in hicolorSizes)
        {
            var hi = Path.Combine(home, ".local/share/icons/hicolor", size, "apps", $"steam_icon_{steamId}.png");
            if (File.Exists(hi))
            {
                try { return new Bitmap(hi); } catch { }
            }
        }
        string[] roots =
        {
            Path.Combine(home, ".local/share/Steam/appcache/librarycache"),
            Path.Combine(home, ".steam/steam/appcache/librarycache"),
        };
        foreach (var root in roots)
        {
            var flat = Path.Combine(root, $"{steamId}_icon.jpg");
            if (File.Exists(flat))
            {
                try { return new Bitmap(flat); } catch { }
            }
            var dir = Path.Combine(root, steamId);
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*.jpg").Concat(Directory.EnumerateFiles(dir, "*.png")))
                {
                    var name = Path.GetFileName(f);
                    if (name.Contains("icon", StringComparison.OrdinalIgnoreCase) || name.Length >= 40)
                    {
                        try { return new Bitmap(f); } catch { }
                    }
                }
            }
            catch { }
        }
        return null;
    }

    // One index of the installed desktop entries (file id, Name and StartupWMClass -> Icon), rebuilt at most once a minute
    // and only when a lookup misses. Directory links are not followed and each file is read once per rebuild.
    private static Dictionary<string, string>? _desktopIcons;
    private static DateTime _desktopIconsBuilt;

    private static string? FindDesktopIcon(string appId)
    {
        var shortId = appId.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(appId)
            : appId.Split('.').Last();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var index = _desktopIcons ?? BuildDesktopIconIndex();
            if (index.TryGetValue(appId, out var icon) || index.TryGetValue(shortId, out icon)) return icon;
            if (attempt == 0 && DateTime.UtcNow - _desktopIconsBuilt > TimeSpan.FromSeconds(60)) BuildDesktopIconIndex();
            else break;
        }
        return null;
    }

    private static Dictionary<string, string> BuildDesktopIconIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var root in new[] { Path.Combine(home, ".local/share/applications"), "/usr/share/applications" })
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<string> files;
            try
            {
                files = new System.IO.Enumeration.FileSystemEnumerable<string>(root,
                    (ref System.IO.Enumeration.FileSystemEntry entry) => entry.ToFullPath(),
                    new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System })
                {
                    ShouldIncludePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) =>
                        !entry.IsDirectory && entry.FileName.EndsWith(".desktop", StringComparison.Ordinal),
                    // Never recurse through directory links (a link back to a parent would loop).
                    ShouldRecursePredicate = (ref System.IO.Enumeration.FileSystemEntry entry) =>
                        entry.IsDirectory && (entry.Attributes & FileAttributes.ReparsePoint) == 0
                }.ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var file in files)
            {
                bool inEntry = false;
                string? name = null, icon = null, wmClass = null;
                try
                {
                    foreach (var raw in File.ReadLines(file))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith('[')) { if (inEntry) break; inEntry = line == "[Desktop Entry]"; continue; }
                        if (!inEntry) continue;
                        if (line.StartsWith("Name=", StringComparison.Ordinal)) name = line[5..].Trim();
                        else if (line.StartsWith("Icon=", StringComparison.Ordinal)) icon = line[5..].Trim();
                        else if (line.StartsWith("StartupWMClass=", StringComparison.Ordinal)) wmClass = line[15..].Trim();
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                if (string.IsNullOrEmpty(icon)) continue;
                // The user's own entries come first and win over system ones with the same key.
                foreach (var key in new[] { Path.GetFileNameWithoutExtension(file), name, wmClass })
                    if (!string.IsNullOrEmpty(key)) index.TryAdd(key, icon);
            }
        }
        _desktopIcons = index;
        _desktopIconsBuilt = DateTime.UtcNow;
        return index;
    }

    public static Bitmap? Load(string? iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName)) return null;
        if (Cache.TryGetValue(iconName, out var cached)) return cached;

        var path = Find(iconName);
        Bitmap? bitmap = null;
        try
        {
            if (path is not null && Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
            {
                using var process = Process.Start(new ProcessStartInfo("rsvg-convert")
                {
                    ArgumentList = { "--width", "64", "--height", "64", path },
                    RedirectStandardOutput = true,
                    UseShellExecute = false
                });
                if (process is not null)
                {
                    using var stream = new MemoryStream();
                    process.StandardOutput.BaseStream.CopyTo(stream);
                    process.WaitForExit();
                    if (process.ExitCode == 0 && stream.Length > 0)
                    {
                        stream.Position = 0;
                        bitmap = new Bitmap(stream);
                    }
                }
            }
            else if (path is not null)
                bitmap = new Bitmap(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or System.ComponentModel.Win32Exception) { }

        // A missing icon can become available later (startup ordering, a
        // mounted home directory, or theme cache updates). Do not turn one
        // failed lookup into a permanent miss for this app session.
        if (bitmap is not null) Cache[iconName] = bitmap;
        return bitmap;
    }

    private static readonly string[] IconExtensions = [".png", ".svg", ".xpm", ".jpg", ".jpeg", ".webp", ".ico"];

    private static string? Find(string iconName)
    {
        if (Path.IsPathRooted(iconName)) return File.Exists(iconName) ? iconName : null;
        // Reverse-DNS icon names (org.telegram.desktop) contain dots; only a known image
        // extension means the name already is a file name.
        var hasExtension = IconExtensions.Contains(Path.GetExtension(iconName), StringComparer.OrdinalIgnoreCase);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new[]
        {
            Path.Combine(home, ".local/share/icons/hicolor"),
            Path.Combine(home, ".local/share/flatpak/exports/share/icons/hicolor"),
            "/var/lib/flatpak/exports/share/icons/hicolor",
            "/usr/share/icons/hicolor",
            "/usr/share/icons/breeze",
            "/usr/share/icons/Adwaita",
            Path.Combine(home, ".local/share/icons"),
            Path.Combine(home, ".icons"),
            "/usr/share/pixmaps"
        };
        var folders = new[] { "64x64/apps", "128x128/apps", "48x48/apps", "256x256/apps", "32x32/apps",
            "512x512/apps", "24x24/apps", "22x22/apps", "16x16/apps", "scalable/apps", "apps", "" };
        var extensions = hasExtension ? new[] { "" } : new[] { ".png", ".svg", ".jpg", ".webp", ".xpm" };
        foreach (var root in roots)
            foreach (var folder in folders)
                foreach (var extension in extensions)
                {
                    var candidate = Path.Combine(root, folder, iconName + extension);
                    if (File.Exists(candidate)) return candidate;
                }
        return FindInThemes(hasExtension ? Path.GetFileNameWithoutExtension(iconName) : iconName);
    }

    // Fallback: probe the installed icon themes for the name. Deliberately not a global index: icon themes are full of
    // directory symlinks (Papirus-Dark/16x16 -> ../Papirus/16x16 ...), so recursing through all of /usr/share/icons visits
    // each icon many times (145k files became over a million) and needed gigabytes of memory on the UI thread.
    // Only the directory layout (two levels deep, links not followed) is listed, once per theme, and the name is probed in it.
    private static readonly Dictionary<string, string?> ThemeLookupCache = new(StringComparer.OrdinalIgnoreCase);
    private static List<(string Directory, int Size)>? _themeDirectories;

    private static string? FindInThemes(string name)
    {
        if (ThemeLookupCache.TryGetValue(name, out var cached)) return cached;
        _themeDirectories ??= ListThemeDirectories();
        string? best = null;
        var bestScore = int.MaxValue;
        foreach (var (directory, size) in _themeDirectories)
            foreach (var extension in new[] { ".svg", ".png" })
            {
                var candidate = Path.Combine(directory, name + extension);
                if (!File.Exists(candidate)) continue;
                var score = (size == 0 ? 1000 : Math.Abs(size - 64)) + (extension == ".png" ? 0 : 1);
                if (score < bestScore) { bestScore = score; best = candidate; }
            }
        if (ThemeLookupCache.Count > 4096) ThemeLookupCache.Clear();
        ThemeLookupCache[name] = best;
        return best;
    }

    private static List<(string Directory, int Size)> ListThemeDirectories()
    {
        var result = new List<(string Directory, int Size)>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool Wanted(string leaf) => leaf is "apps" or "places" or "preferences" or "devices" or "categories" || leaf.StartsWith("preferences", StringComparison.Ordinal);
        foreach (var themesRoot in new[] { "/usr/share/icons", Path.Combine(home, ".local/share/icons"), Path.Combine(home, ".icons") })
        {
            if (!Directory.Exists(themesRoot)) continue;
            IEnumerable<string> themes;
            try { themes = Directory.GetDirectories(themesRoot); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var theme in themes)
            {
                // Variants such as Papirus-Dark are links to the base theme's folders; the base theme is enough.
                if (new DirectoryInfo(theme).LinkTarget is not null) continue;
                try
                {
                    foreach (var first in Directory.GetDirectories(theme))
                    {
                        var firstLeaf = Path.GetFileName(first);
                        var categoryFirst = Wanted(firstLeaf);                       // breeze: apps/48/name.svg
                        if (categoryFirst) result.Add((first, 0));
                        foreach (var second in Directory.GetDirectories(first))
                        {
                            var secondLeaf = Path.GetFileName(second);
                            if (categoryFirst) result.Add((second, SizeOf(secondLeaf)));
                            else if (Wanted(secondLeaf)) result.Add((second, SizeOf(firstLeaf)));   // Papirus/hicolor: 64x64/apps/name.svg
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return result;
    }

    private static int SizeOf(string leaf)
    {
        var digits = new string(leaf.TakeWhile(char.IsDigit).ToArray());
        return !leaf.Contains('@') && int.TryParse(digits, out var size) && size >= 8 && size <= 1024 ? size : 0;
    }
}
