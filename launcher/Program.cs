using Avalonia;
using System.Diagnostics;

namespace VoltDsk;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ImportDesktopActivationEnvironment();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static void ImportDesktopActivationEnvironment()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("dbus-update-activation-environment")
            {
                UseShellExecute = false,
                ArgumentList = { "--systemd", "DISPLAY", "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "XDG_CURRENT_DESKTOP", "XDG_SESSION_DESKTOP", "DESKTOP_SESSION", "XDG_SESSION_TYPE", "DBUS_SESSION_BUS_ADDRESS", "XCURSOR_THEME", "XCURSOR_SIZE" }
            });
            process?.WaitForExit(2000);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Desktop portal activation is optional; keep shell startup working if unavailable.
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();

        return builder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" }).LogToTrace();
    }
}
