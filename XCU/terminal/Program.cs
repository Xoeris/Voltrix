using Avalonia;
using Avalonia.Media;

namespace Voltrix.Terminal;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();
        return builder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" }).LogToTrace();
    }
}
