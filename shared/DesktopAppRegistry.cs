using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Voltrix.AppRegistry;

public sealed record RegistryEntry(string Path, long Length, long Modified, Dictionary<string, string> Values);
public sealed record RegistrySnapshot(int Version, string Revision, string Environment, List<RegistryEntry> Entries);

public static class DesktopAppRegistry
{
    public static string CachePath => Path.Combine(System.Environment.GetEnvironmentVariable("XDG_CACHE_HOME") ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".cache"), "voltrix", "applications.json");
    static string Context => string.Join("|", Roots()) + "|" + System.Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP");
    public static string CustomApplicationsPath => Path.Combine(System.Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local/share"), "voltrix", "applications");
    static IEnumerable<string> Roots()
    {
        yield return CustomApplicationsPath;
        yield return Path.Combine(System.Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local/share"), "applications");
        foreach (var root in (System.Environment.GetEnvironmentVariable("XDG_DATA_DIRS") ?? "/usr/local/share:/usr/share").Split(':', StringSplitOptions.RemoveEmptyEntries)) yield return Path.Combine(root, "applications");
        yield return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), ".local/share/flatpak/exports/share/applications");
        yield return "/var/lib/flatpak/exports/share/applications";
        yield return "/var/lib/snapd/desktop/applications";
    }
    public static RegistrySnapshot? Read()
    {
        try
        {
            var cacheTime = File.GetLastWriteTimeUtc(CachePath);
            // Automatically invalidate the desktop registry cache when any applications root directory
            // (for example ~/.local/share/applications after a vlt override) was modified more recently.
            foreach (var root in Roots().Distinct())
            {
                if (Directory.Exists(root) && Directory.GetLastWriteTimeUtc(root) > cacheTime)
                    return null;
            }
            var result = JsonSerializer.Deserialize<RegistrySnapshot>(File.ReadAllText(CachePath));
            return result is { Version: 1 } && result.Environment == Context ? result : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    public static IReadOnlyList<RegistryEntry> Load() => (Read() ?? Rebuild(false).Snapshot).Entries;
    public static (RegistrySnapshot Snapshot, bool Changed) Rebuild(bool clean)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
        using var gate = new FileStream(CachePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var previous = clean ? null : Read();
        var old = previous?.Entries.ToDictionary(x => x.Path) ?? new();
        var entries = new List<RegistryEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in Roots().Distinct())
        {
            if (!Directory.Exists(root)) continue;
            foreach (var path in Directory.EnumerateFiles(root, "*.desktop", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
            {
                var id = Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '-');
                if (!ids.Add(id)) continue;
                var info = new FileInfo(path);
                if (old.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.Modified == info.LastWriteTimeUtc.Ticks) { entries.Add(cached); continue; }
                var values = new Dictionary<string, string>(StringComparer.Ordinal);
                var inEntry = false;
                foreach (var raw in File.ReadLines(path))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('[')) { inEntry = line == "[Desktop Entry]"; continue; }
                    var equals = line.IndexOf('=');
                    if (inEntry && !line.StartsWith('#') && equals > 0) values[line[..equals]] = line[(equals + 1)..];
                }
                // Keep hidden records too: they mask lower-priority desktop IDs.
                entries.Add(new(path, info.Length, info.LastWriteTimeUtc.Ticks, values));
            }
        }
        var changed = clean || previous == null || !entries.SequenceEqual(previous.Entries);
        if (!changed) return (previous!, false);
        var snapshot = new RegistrySnapshot(1, Guid.NewGuid().ToString("N"), Context, entries);
        var temp = CachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(snapshot)); File.Move(temp, CachePath, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return (snapshot, true);
    }
    public static bool Visible(RegistryEntry entry)
    {
        var v = entry.Values;
        if (!v.ContainsKey("Name") || !v.ContainsKey("Exec") || string.IsNullOrWhiteSpace(v["Name"]) || string.IsNullOrWhiteSpace(v["Exec"]) || v.GetValueOrDefault("Hidden") == "true" || v.GetValueOrDefault("NoDisplay") == "true" || v.GetValueOrDefault("Type", "Application") != "Application") return false;
        var desktops = (System.Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "Voltrix").Split(':');
        if (v.TryGetValue("OnlyShowIn", out var only) && !only.Split(';').Intersect(desktops).Any()) return false;
        if (v.TryGetValue("NotShowIn", out var excluded) && excluded.Split(';').Intersect(desktops).Any()) return false;
        if (v.TryGetValue("TryExec", out var executable) && !((System.IO.Path.IsPathRooted(executable) && File.Exists(executable)) || (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Any(dir => File.Exists(System.IO.Path.Combine(dir, executable))))) return false;
        return true;
    }
}
