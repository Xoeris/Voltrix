using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using VoltAfx.Views;
using Voltrix.Shared;

namespace VoltAfx;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        AccentTheme.Initialize(this, Color.Parse("#FFC94A"));
        SyncThemeMode();
        AccentTheme.ThemeModeChanged += SyncThemeMode;
    }

    private void SyncThemeMode()
    {
        var light = AccentTheme.IsLight;
        if (Resources["TextPrimaryBrush"] is SolidColorBrush tp)
            tp.Color = Color.Parse(light ? "#181920" : "#F0F0F5");
        if (Resources["TextSecondaryBrush"] is SolidColorBrush ts)
            ts.Color = Color.Parse(light ? "#525666" : "#888899");
        if (Resources["TextMutedBrush"] is SolidColorBrush tm)
            tm.Color = Color.Parse(light ? "#7A7F92" : "#555568");
        if (Resources["BorderBrush"] is SolidColorBrush br)
            br.Color = Color.Parse(light ? "#D4D7E2" : "#2E2E38");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
