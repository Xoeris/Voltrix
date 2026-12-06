using System.Diagnostics;

namespace VoltDsk;

/// <summary>Session autorun inclusions owned by Voltrix, independent of XDG autostart.</summary>
internal static class AutorunSystem
{
    private static bool _started;
    private static string? EasyEffectsExecutable => (Environment.GetEnvironmentVariable("PATH") ?? "/usr/local/bin:/usr/bin")
        .Split(':').Select(directory => Path.Combine(directory, "easyeffects")).FirstOrDefault(File.Exists);

    public static bool Includes(string desktopFile, string command) => EasyEffectsExecutable is not null &&
        (Path.GetFileName(desktopFile).Contains("easyeffects", StringComparison.OrdinalIgnoreCase) ||
         command.Contains("easyeffects", StringComparison.OrdinalIgnoreCase));

    public static void Start()
    {
        if (_started || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR"))) return;
        _started = true;
        _ = Task.Run(StartEasyEffectsAsync);
    }

    private static async Task StartEasyEffectsAsync()
    {
        var executable = EasyEffectsExecutable;
        if (executable is null) return;
        try
        {
            // Re-check on every new Desktop process; do not persist a launched
            // marker across stop/start or restart cycles.
            using var existing = Process.Start(new ProcessStartInfo("pgrep")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-u", Environment.UserName, "-x", "easyeffects" }
            });
            if (existing is not null)
            {
                await existing.WaitForExitAsync();
                if (existing.ExitCode == 0) { Log("EasyEffects already running; launch skipped."); return; }
            }
            using var help = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "--help" }
            });
            if (help is null) return;
            var output = help.StandardOutput.ReadToEndAsync();
            var errors = help.StandardError.ReadToEndAsync();
            try { await help.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { help.Kill(true); Log("EasyEffects detection timed out."); return; }
            var options = await output;
            await errors;
            var argument = options.Contains("--service-mode", StringComparison.Ordinal) ? "--service-mode" : "--gapplication-service";
            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false, ArgumentList = { argument }
            });
            Log(process is null ? "EasyEffects failed to launch." : $"EasyEffects started in background mode (PID {process.Id}).");
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log("EasyEffects: " + error.Message);
        }
    }

    private static void Log(string message)
    {
        try
        {
            var root = Environment.GetEnvironmentVariable("XDG_STATE_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/state");
            var directory = Path.Combine(root, "voltrix");
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory, "autorun-system.log"), $"{DateTimeOffset.Now:O} {message}\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
