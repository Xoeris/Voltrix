using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform;
using Musify.ViewModels;
using Musify.Views;

namespace Musify.Core;

/// <summary>The notification-area (tray) icon: click to show Musify, right-click for playback controls and Exit.</summary>
public sealed class TrayIconService
{
    private readonly PlayerViewModel _player;
    private readonly NativeMenuItem _playPause = new("Play");

    public TrayIconService(PlayerViewModel player)
    {
        _player = player;
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.IsPlaying)) _playPause.Header = _player.IsPlaying ? "Pause" : "Play";
        };
    }

    public void Install(Application app)
    {
        _playPause.Click += (_, _) => _player.PlayPauseCommand.Execute(null);
        var next = new NativeMenuItem("Next");
        next.Click += (_, _) => _player.NextCommand.Execute(null);
        var previous = new NativeMenuItem("Previous");
        previous.Click += (_, _) => _player.PreviousCommand.Execute(null);
        var show = new NativeMenuItem("Show Musify");
        show.Click += (_, _) => ShowMain();
        var exit = new NativeMenuItem("Exit");
        exit.Click += (_, _) => Exit();

        var menu = new NativeMenu();
        foreach (var item in new NativeMenuItemBase[] { show, new NativeMenuItemSeparator(), _playPause, next, previous, new NativeMenuItemSeparator(), exit })
            menu.Items.Add(item);

        var icon = new TrayIcon
        {
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Musify/Assets/logo.ico"))),
            ToolTipText = "Musify",
            Menu = menu,
        };
        icon.Clicked += (_, _) => ShowMain();
        TrayIcon.SetIcons(app, new TrayIcons { icon });
    }

    public static void ShowMain()
    {
        if (MainWindow.Instance is not { } w) return;
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (desktop.MainWindow is null)
                desktop.MainWindow = w;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
        }
        // Hiding keeps the window's size, position and maximized state; only undo a taskbar minimize.
        if (w.WindowState == WindowState.Minimized) w.WindowState = w.StateBeforeMinimize;
        w.Show();
        w.Activate();
        // Windows can still leave a restored window behind others: bring it to the top once.
        w.Topmost = true;
        w.Topmost = false;
        w.Focus();
    }

    /// <summary>Really quits (the window's close button may only hide it to the tray).</summary>
    public static void Exit()
    {
        MainWindow.ExitRequested = true;
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
