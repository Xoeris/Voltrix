using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Aurevia.Services;
using Aurevia.Views;

namespace Aurevia;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Guard against CefGlue's AvaloniaPopup crashing the browser if its internal Window is
        // closed externally and later re-shown ("Cannot re-show a closed window").
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            if (e.Exception is InvalidOperationException ioe
                && ioe.Message.Contains("Cannot re-show a closed window", StringComparison.Ordinal))
            {
                e.Handled = true;
            }
        };
        Store.Load();
        Store.WipeWebDataIfRequested();
        Extensions.Load();
        if (Store.Data.NetLimiter) NetLimiter.StartAndConfigureEngine();   // before any web view: the engine reads its proxy at start
        AccentTheme.ApplyAccent(Store.Data.Accent);
        _ = AdBlock.UpdateAsync(Store.Dir);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnLastWindowClose;
            // URLs on the command line (Aurevia as the system default browser) open as tabs
            var args = desktop.Args ?? Array.Empty<string>();
            var incognito = args.Any(a => a.Equals("--incognito", StringComparison.OrdinalIgnoreCase)
                                       || a.Equals("--private", StringComparison.OrdinalIgnoreCase));
            var urls = args.Where(a => !a.StartsWith("--")).ToList();
            desktop.MainWindow = new BrowserWindow(incognito: incognito, urls);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
