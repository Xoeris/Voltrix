using System.Text.Json;
using Avalonia;
using VoltArx.Services;

namespace VoltArx;

internal static class Program
{
    private sealed record ExtractManifest(string Archive, string BaseFolder, string Destination, List<string> Entries);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--extract-manifest")
            return RunHeadlessExtract(args[1]);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    private static int RunHeadlessExtract(string manifestPath)
    {
        try
        {
            var json = File.ReadAllText(manifestPath);
            var manifest = JsonSerializer.Deserialize<ExtractManifest>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (manifest is null || string.IsNullOrWhiteSpace(manifest.Archive) || string.IsNullOrWhiteSpace(manifest.Destination) || manifest.Entries is null || manifest.Entries.Count == 0)
            {
                Console.Error.WriteLine("Invalid extract manifest.");
                return 2;
            }
            if (!File.Exists(manifest.Archive))
            {
                Console.Error.WriteLine($"Archive not found: {manifest.Archive}");
                return 3;
            }

            var all = ArchiveReader.ReadEntries(manifest.Archive);
            var selected = new List<ArchiveEntryModel>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var raw in manifest.Entries)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var normalized = raw.Replace('\\', '/');
                if (normalized.EndsWith('/'))
                {
                    foreach (var entry in all)
                    {
                        if (entry.FullName.StartsWith(normalized, StringComparison.OrdinalIgnoreCase) && seen.Add(entry.FullName))
                            selected.Add(entry);
                    }
                }
                else
                {
                    var folderPrefix = normalized + "/";
                    foreach (var entry in all)
                    {
                        if ((entry.FullName.Equals(normalized, StringComparison.OrdinalIgnoreCase) ||
                             entry.FullName.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase)) &&
                            seen.Add(entry.FullName))
                            selected.Add(entry);
                    }
                }
            }

            var written = ArchiveReader.Extract(manifest.Archive, selected, manifest.Destination, OverwriteMode.Overwrite, manifest.BaseFolder ?? "");
            Console.WriteLine(written);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();
        return builder.LogToTrace();
    }
}
