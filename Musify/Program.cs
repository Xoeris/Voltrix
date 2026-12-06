using Avalonia;
using Musify;
using Musify.Core;

namespace VoltMsc;

/// <summary>
/// The entry point of VoltMsc. It is Musify's Program.Main (Musify/desktop/Program.cs, which is not copied) with one difference:
/// on a Wayland session the app uses Avalonia's Wayland backend, like the other Voltrix apps. Everything else in this project is a
/// copy of Musify's desktop sources, kept current by sync-musify.py. If Musify's Program.cs changes, the sync warns so this file
/// can be compared with it.
/// </summary>
internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        StartupLog.Mark("Main (VoltMsc, runtime loaded)");
        // Files given by "Open with" (or the command line): the first plays, the rest are queued. Musify itself plays only
        // tracks that are in its library, so a file outside the watched folders is reported as not found.
        var files = args.Where(File.Exists).Select(Path.GetFullPath).ToArray();
        if (!SingleInstance.TryStart())
        {
            // Musify (or VoltMsc) is already running: it shows its window, and gets the files.
            SendFiles(files, (arguments) => SingleInstance.SendCommandAsync(arguments, 5000).GetAwaiter().GetResult());
            return;
        }
        SingleInstance.Listen(
            () => Avalonia.Threading.Dispatcher.UIThread.Post(TrayIconService.ShowMain),
            App.ProcessCliCommandAsync);
        // This is the first instance: the same commands run once the app and the library are ready.
        if (files.Length > 0) _ = Task.Run(() => SendFiles(files, (arguments) => App.ProcessCliCommandAsync(arguments).GetAwaiter().GetResult()));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static void SendFiles(string[] files, Func<string[], object?> send)
    {
        for (var i = 0; i < files.Length; i++)
            send(i == 0 ? ["play", files[i]] : ["queue", "add", files[i]]);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>().UsePlatformDetect();
        if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            builder = builder.UseWayland();
        return builder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" }).LogToTrace();
    }
}
