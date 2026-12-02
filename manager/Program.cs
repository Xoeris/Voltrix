using Avalonia;

namespace VoltMgr;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            Console.Error.WriteLine($"Session Selector unhandled exception: {eventArgs.ExceptionObject}");
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();
        return builder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" }).LogToTrace();
    }
}
