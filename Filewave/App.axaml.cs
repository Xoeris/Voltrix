using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Voltrix.Filewave;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#D97757"), ownColor: true);
        SyncThemeMode();
        Voltrix.Shared.AccentTheme.ThemeModeChanged += SyncThemeMode;
    }

    private void SyncThemeMode()
    {
        var light = Voltrix.Shared.AccentTheme.IsLight;
        void SetBrush(string key, string lightHex, string darkHex)
        {
            if (Resources.TryGetResource(key, ActualThemeVariant, out var res) && res is Avalonia.Media.SolidColorBrush b)
                b.Color = Avalonia.Media.Color.Parse(light ? lightHex : darkHex);
        }
        SetBrush("WindowBrush", "#F4F5F8", "#0F0F14");
        SetBrush("PanelBrush", "#FFFFFF", "#13131A");
        SetBrush("SurfaceBrush", "#EAECEF", "#1B1B24");
        SetBrush("BorderBrush", "#D4D7E2", "#272731");
        SetBrush("TextBrush", "#181920", "#E6E6EE");
        SetBrush("MutedBrush", "#5A5E70", "#8B8B99");
        SetBrush("HoverBrush", "#E2E5EE", "#22222C");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Voltrix.Shared.X11Display.EnsureForChildren();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // A failing drive or handler should show a message, not close Filewave.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                (desktop.MainWindow as MainWindow)?.ReportUnexpectedError(e.Exception.Message);
                e.Handled = true;
            };
            var (picker, start) = PickerOptions.Parse(desktop.Args ?? []);
            desktop.MainWindow = new MainWindow(start, picker);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
