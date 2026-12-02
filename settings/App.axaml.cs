using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Voltrix.Settings;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#FFC94A"));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Voltrix.Shared.X11Display.EnsureForChildren();
        // Last line of defence: a failing handler should show a message, not close Settings.
        Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Ui.ErrorHandler?.Invoke(e.Exception.Message);
            e.Handled = true;
        };
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var args = desktop.Args ?? [];
            var index = Array.IndexOf(args, "--page");
            desktop.MainWindow = new SettingsWindow(index >= 0 && index + 1 < args.Length ? args[index + 1] : "General");
        }
        base.OnFrameworkInitializationCompleted();
    }
}
