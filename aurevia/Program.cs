using Avalonia;

namespace Aurevia;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.StartsWith("--type=", StringComparison.Ordinal)))
        {
            Xilium.CefGlue.BrowserProcess.CefSubProcess.Run(args, true);
            return 0;
        }
        if (args.Contains("--selftest")) return SelfTest.Run();
        // Two processes cannot share one CEF profile (CEF's ProcessSingleton would spawn a bare Chromium window).
        // Route links as tabs and new-task / --new-window / --incognito launches as new Aurevia windows in the running instance.
        var incognito = args.Any(a => a.Equals("--incognito", StringComparison.OrdinalIgnoreCase)
                                   || a.Equals("--private", StringComparison.OrdinalIgnoreCase));
        var newWindow = args.Any(a => a.Equals("--new-window", StringComparison.OrdinalIgnoreCase));
        var urls = args.Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToArray();
        if (urls.Length > 0 && !newWindow && !incognito && Views.BrowserWindow.OpenInRunningInstance(urls)) return 0;
        if (Views.BrowserWindow.OpenNewWindowInRunningInstance(incognito, urls)) return 0;
        Services.CefBootstrap.Initialize();
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new X11PlatformOptions { OverlayPopups = true })
        .With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "Mont" })
        .LogToTrace();
}
