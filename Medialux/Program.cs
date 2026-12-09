using Avalonia;

namespace Medialux;

sealed class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        Core.StartupLog.Mark("Main (Medialux, runtime loaded)");
        // A photo or video opens in its own viewer window: no single-instance lock, tray or library.
        App.ViewerFile = App.ViewerFileFor(args);
        if (App.ViewerFile != null)
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return;
        }
        var files = App.MediaFileArgs(args);
        // Already running: it shows its window, or opens the files (which shows it too).
        if (!Core.SingleInstance.TryStart(signalShow: files.Length == 0))
        {
            // The window was already asked to show itself, so a failed hand-over only loses the file, never crashes.
            try { if (files.Length > 0) Core.SingleInstance.SendCommandAsync(["open", .. files]).GetAwaiter().GetResult(); }
            catch (Exception e) { Console.Error.WriteLine("Medialux: could not pass the file to the running window: " + e.Message); }
            return;
        }
        Core.SingleInstance.Listen(
            () => Avalonia.Threading.Dispatcher.UIThread.Post(Core.TrayIconService.ShowMain),
            App.ProcessCliCommandAsync);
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
