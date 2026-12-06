using Avalonia;

namespace VoltWlc;

internal static class Program
{
    public static bool PreviewMode { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        PreviewMode = args.Any(a =>
            string.Equals(a, "--preview", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase))
            || Environment.GetEnvironmentVariable("VOLTRIX_WELCOMER_PREVIEW") == "1";
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();

        return builder
            .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" })
            .LogToTrace();
    }
}
