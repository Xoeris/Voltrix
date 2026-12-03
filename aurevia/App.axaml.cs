using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Aurevia.Services;
using Aurevia.Views;

namespace Aurevia;

public partial class App : Application
{
    public override void Initialize()
    {
        Avalonia.Controls.Primitives.Popup.ShouldUseOverlayLayerProperty.OverrideDefaultValue<Avalonia.Controls.Primitives.Popup>(true);
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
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
