using System.Diagnostics;

namespace VoltDsk;

/// <summary>
/// Publishes the compositor's display variables to the systemd user manager and the D-Bus activation environment.
/// Services that start on demand (xdg-desktop-portal and its backends, which show the file chooser) otherwise start
/// without WAYLAND_DISPLAY, fail with "cannot open display" and hit systemd's start limit, so apps such as Opera GX
/// can no longer open a file dialog for the rest of the session.
/// </summary>
internal static class SessionEnvironment
{
    private static readonly string[] Names =
        ["WAYLAND_DISPLAY", "DISPLAY", "XDG_CURRENT_DESKTOP", "XDG_SESSION_TYPE", "XDG_SESSION_DESKTOP", "XCURSOR_THEME", "XCURSOR_SIZE"];

    public static void PublishInBackground() => _ = Task.Run(Publish);

    private static void Publish()
    {
        var present = Names.Where(name => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name))).ToArray();
        if (present.Length == 0) return;
        Run("systemctl", ["--user", "import-environment", .. present]);
        Run("dbus-update-activation-environment", ["--systemd", .. present]);
        // Portal services that already gave up before the display existed can start again now.
        Run("systemctl", ["--user", "reset-failed", "xdg-desktop-portal.service", "xdg-desktop-portal-gtk.service", "xdg-desktop-portal-voltrix.service"]);
        // The portal may have been started (by an early D-Bus request) before the variables existed. It then runs
        // without XDG_CURRENT_DESKTOP, ignores voltrix-portals.conf and never uses the Voltrix file chooser.
        foreach (var unit in new[] { "xdg-desktop-portal.service", "xdg-desktop-portal-voltrix.service", "xdg-desktop-portal-gtk.service" })
            if (RunningWithoutDesktop(unit)) Run("systemctl", ["--user", "restart", unit]);
    }

    private static bool RunningWithoutDesktop(string unit)
    {
        try
        {
            var start = new ProcessStartInfo("systemctl") { UseShellExecute = false, RedirectStandardOutput = true };
            foreach (var argument in new[] { "--user", "show", "--property=MainPID", "--value", unit }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return false;
            var text = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(3000);
            if (!int.TryParse(text, out var pid) || pid <= 0) return false;            // not running: nothing to fix
            var environment = File.ReadAllText($"/proc/{pid}/environ").Split('\0');
            return !environment.Any(entry => entry.StartsWith("XDG_CURRENT_DESKTOP=", StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static void Run(string command, string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            process?.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { }
    }
}
