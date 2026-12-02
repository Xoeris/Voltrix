using System.Diagnostics;
using System.Text.RegularExpressions;

namespace VoltDsk;

internal static class StartupApps
{
    private static readonly HashSet<string> Executables = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<int> Hidden = [];
    private static bool _started;

    public static void Start()
    {
        if (_started || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR"))) return;
        _started = true;
        try
        {
            using var marker = new FileStream(Path.Combine(Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR")!, "startup-launched"), FileMode.CreateNew);
        }
        catch (IOException) { return; }
        var roots = (Environment.GetEnvironmentVariable("XDG_CONFIG_DIRS") ?? "/etc/xdg").Split(':').Reverse()
            .Append(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"));
        var entries = new Dictionary<string, string>();
        foreach (var root in roots)
        {
            var dir = Path.Combine(root, "autostart");
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.desktop")) entries[Path.GetFileName(file)] = file;
        }
        foreach (var file in entries.Values)
        {
            try
            {
                var values = new Dictionary<string, string>();
                var inEntry = false;
                foreach (var raw in File.ReadLines(file))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('[')) { inEntry = line == "[Desktop Entry]"; continue; }
                    var equals = line.IndexOf('=');
                    if (inEntry && equals > 0) values[line[..equals]] = line[(equals + 1)..];
                }
                if (values.GetValueOrDefault("Hidden") == "true" || values.GetValueOrDefault("X-GNOME-Autostart-enabled") == "false") continue;
                var desktops = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "Voltrix").Split(':');
                if (values.TryGetValue("OnlyShowIn", out var only) && !only.Split(';').Intersect(desktops).Any()) continue;
                if (values.TryGetValue("NotShowIn", out var excluded) && excluded.Split(';').Intersect(desktops).Any()) continue;
                if (!values.TryGetValue("Exec", out var exec)) continue;
                if (AutorunSystem.Includes(file, exec)) continue;
                var executable = Regex.Match(exec, "^\\s*(?:\"([^\"]+)\"|([^\\s]+))");
                if (executable.Success) Executables.Add(Path.GetFileName(executable.Groups[1].Success ? executable.Groups[1].Value : executable.Groups[2].Value));
                Process.Start(new ProcessStartInfo("gio") { UseShellExecute = false, ArgumentList = { "launch", file } });
            }
            catch (Exception error) { Debug.WriteLine("[Voltrix] Startup app: " + error.Message); }
        }
    }

    private static async Task<int?> OwnerAsync(string bus, Func<string[], Task<string>> call)
    {
        var output = await call(["call", "--session", "--dest", "org.freedesktop.DBus", "--object-path", "/org/freedesktop/DBus", "--method", "org.freedesktop.DBus.GetConnectionUnixProcessID", bus]);
        var match = Regex.Match(output, @"uint32\s+(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out var pid) ? pid : null;
    }

    public static async Task TrayRegisteredAsync(string bus, Func<string[], Task<string>> call)
    {
        try
        {
            if (await OwnerAsync(bus, call) is not { } pid || Hidden.Contains(pid)) return;
            var cmdline = File.ReadAllText($"/proc/{pid}/cmdline");
            var args = cmdline.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            var executable = args.Length > 0 ? Path.GetFileName(args[0]) : "";
            if (!Executables.Contains(executable)) return;
            // Apps started with -autostart / --start-in-tray already hide their own window to tray.
            if (args.Any(a => a is "-autostart" or "--autostart" or "--start-in-tray" or "--hidden")) return;
            Request(pid, "hide");
            Hidden.Add(pid);
        }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray-System startup: " + error.Message); }
    }

    public static async Task RestoreAsync(string bus, Func<string[], Task<string>> call)
    {
        try { if (await OwnerAsync(bus, call) is { } pid) Request(pid, "restore"); }
        catch (Exception error) { Debug.WriteLine("[Voltrix] Tray-System restore: " + error.Message); }
    }

    public static void HideToTray(int pid) => Request(pid, "hide");

    private static void Request(int pid, string action)
    {
        var dir = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (dir is null) return;
        File.WriteAllText(Path.Combine(dir, $"tray-{action}-{pid}"), pid.ToString());
    }
}
