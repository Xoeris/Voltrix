using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Threading;
using System.Collections.Generic;

namespace VoltMgr;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Voltrix.Shared.AccentTheme.Initialize(this, Avalonia.Media.Color.Parse("#FFE600"));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var primary = new MainWindow(0);
            desktop.MainWindow = primary;
            var displays = new Dictionary<int, MainWindow> { [0] = primary };
            primary.Closed += (_, _) => desktop.Shutdown();
            void SyncDisplays()
            {
                var count = primary.Screens.All
                    .OrderBy(screen => screen.DisplayName?.StartsWith("eDP", StringComparison.OrdinalIgnoreCase) == true ? 0 : 1)
                    .ThenBy(screen => screen.DisplayName ?? "", StringComparer.OrdinalIgnoreCase)
                    .Count();
                for (var index = 1; index < count; index++)
                {
                    if (displays.ContainsKey(index)) continue;
                    var window = new MainWindow(index);
                    displays[index] = window;
                    window.Show();
                }
                foreach (var index in new List<int>(displays.Keys))
                    if (index > 0 && index >= count)
                    { displays[index].Close(); displays.Remove(index); }
            }
            primary.Opened += (_, _) => SyncDisplays();
            primary.Screens.Changed += (_, _) => Dispatcher.UIThread.Post(SyncDisplays);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
