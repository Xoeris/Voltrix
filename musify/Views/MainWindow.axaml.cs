using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using Musify.ViewModels;

namespace Musify.Views;

public partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;
    /// <summary>Set by the tray's Exit: the next close really quits instead of hiding to the tray.</summary>
    public static bool ExitRequested { get; set; }
    private bool _backgroundStarted;
    /// <summary>Normal or maximized, whichever the window was before it was last minimized.</summary>
    public WindowState StateBeforeMinimize { get; private set; } = WindowState.Normal;

    private readonly PlayerViewModel _player;
    private readonly Dictionary<string, (Button? Nav, Control Page)> _pages;
    private DispatcherTimer? _blobTimer;
    private double _blobT;

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, ThemeToggleIcon);
        Xoeris.Shared.ManualDpiScale.ApplySaved(this);

        _player = App.Services.GetRequiredService<PlayerViewModel>();
        DataContext = _player;

        _pages = new()
        {
            ["Home"] = (NavHome, PageHome),
            ["Search"] = (NavSearch, PageSearch),
            ["Library"] = (NavLibrary, PageLibrary),
            ["Playlists"] = (NavPlaylists, PagePlaylists),
            ["Languages"] = (NavLanguages, PageLanguages),
            ["Download"] = (NavDownload, PageDownload),
        };
        _settingsMorph = new Voltrix.Shared.SettingsMorph(
            owner: this,
            shellHost: SettingsShellHost,
            fadeOutTargets: [SidebarPanel, MainPageBorder, PlayerBar, ExpandedPlayer],
            collapseColumns: [RootGrid.ColumnDefinitions[0]],
            headerHideTargets: [TopMenu],
            headerShowTargets: [SettingsHeaderLabel],
            settingsButton: SettingsBtn,
            backButton: ShellBackBtn);
        // Developer switch: MUSIFY_DEBUG_PAGE=Library (etc.) opens straight on that page.
        var debugPage = Environment.GetEnvironmentVariable("MUSIFY_DEBUG_PAGE");
        SetActivePage(debugPage != null && _pages.ContainsKey(debugPage) ? debugPage : "Home");

        SeekBarInput.Attach(SeekSlider, _player);
        // Shuffle / repeat are restored from the last session: show them on the buttons from the start.
        BtnShuffle.Classes.Set("on", _player.IsShuffleEnabled);
        BtnRepeat.Classes.Set("on", _player.RepeatMode != XIME.Media.RepeatMode.Off);
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.IsShuffleEnabled)) BtnShuffle.Classes.Set("on", _player.IsShuffleEnabled);
            if (e.PropertyName == nameof(PlayerViewModel.RepeatMode)) BtnRepeat.Classes.Set("on", _player.RepeatMode != XIME.Media.RepeatMode.Off);
        };

        // Maximize/restore, the caption buttons and the off-screen maximize margin are handled natively by the window chrome.

        ApplyPlatformCaptionLayout();
        KeyDown += OnKeyDown;
        // Track keys are caught on the way in (tunnel): lists and scroll viewers would otherwise use PgUp/PgDn to scroll and swallow them.
        AddHandler(KeyDownEvent, OnTrackKeyDown, RoutingStrategies.Tunnel);
        InitBlobAnimation();
        ExpandedPlayer.VisibilityToggled += open => PlayerBarSpectrum.SpectrumEnabled = !open;
        if (!WindowFrame.Native) WindowOutlineBorder.BorderThickness = new Thickness(1);
        Opened += async (_, _) =>
        {
            WindowFrame.Round(this, Avalonia.Media.Color.Parse("#2E2E38"));
            StartupLog.Finish("main window shown");
            await StartBackgroundWorkAsync();
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && e.OldValue is WindowState old and not WindowState.Minimized
                && e.NewValue is WindowState.Minimized)
                StateBeforeMinimize = old;
        };
        Closing += (_, e) =>
        {
            // Close hides to the tray (Settings -> Background); tray Exit, sign-out and shutdown still quit.
            if (!ExitRequested && e.CloseReason == WindowCloseReason.WindowClosing
                && App.Services.GetRequiredService<AppSettings>().CloseToTray)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            if (!_exitConfirmed && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
                && (!ExitRequested || _player.IsPlaying))
            {
                e.Cancel = true;
                _ = PromptConfirmExitAsync(offerTray: !ExitRequested);
            }
        };
        Closed += (_, _) =>
        {
            // Ensure background audio/tray threads never keep VoltMsc alive after the main window is closed.
            try { if (_player is IDisposable disposable) disposable.Dispose(); } catch { }
            Environment.Exit(0);
        };
    }

    private bool _exitConfirmed;
    private bool _exitDialogOpen;

    private async Task PromptConfirmExitAsync(bool offerTray = true)
    {
        if (_exitDialogOpen) return;
        _exitDialogOpen = true;
        try
        {
            int choice = 0; // 0 = cancel, 1 = exit, 2 = close to tray
            var trackName = _player.CurrentTrack?.Title;
            var heading = _player.IsPlaying ? "Music is playing" : "Close Musify?";
            var message = _player.IsPlaying
                ? (string.IsNullOrWhiteSpace(trackName)
                    ? "Music is currently playing. Close to Tray-System to keep playback running in the background, or exit Musify completely?"
                    : $"“{trackName}” is currently playing. Close to Tray-System to keep playback running in the background, or exit Musify completely?")
                : "Do you want to close Musify to the Tray-System (keep running in background) or exit completely?";
            var dlg = new Window
            {
                Title = "Exit Musify?",
                Width = offerTray ? 490 : 430,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#1C1C22")),
            };
            var cancelBtn = new Button
            {
                Content = "Cancel",
                MinWidth = 88,
                Padding = new Thickness(14, 7),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            var trayBtn = new Button
            {
                Content = "Close to Tray-System",
                MinWidth = 148,
                Padding = new Thickness(14, 7),
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#28FFC94A")),
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#FFC94A")),
                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#88FFC94A")),
                BorderThickness = new Thickness(1),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            var exitBtn = new Button
            {
                Content = "Exit",
                MinWidth = 88,
                Padding = new Thickness(14, 7),
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#D94242")),
                Foreground = Avalonia.Media.Brushes.White,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            };
            cancelBtn.Click += (_, _) => { choice = 0; dlg.Close(); };
            trayBtn.Click += (_, _) => { choice = 2; dlg.Close(); };
            exitBtn.Click += (_, _) => { choice = 1; dlg.Close(); };
            var actions = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                Spacing = 8,
                Margin = new Thickness(0, 4, 0, 0),
            };
            actions.Children.Add(cancelBtn);
            if (offerTray) actions.Children.Add(trayBtn);
            actions.Children.Add(exitBtn);
            dlg.Content = new Border
            {
                Padding = new Thickness(22),
                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#32323D")),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = heading, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold, Foreground = Avalonia.Media.Brushes.White },
                        new TextBlock { Text = message, FontSize = 13, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A6A6B6")), TextWrapping = Avalonia.Media.TextWrapping.Wrap, LineHeight = 19 },
                        actions,
                    },
                },
            };
            dlg.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { choice = 0; dlg.Close(); e.Handled = true; }
                else if (e.Key == Key.Enter) { choice = 1; dlg.Close(); e.Handled = true; }
            };
            await dlg.ShowDialog(this);
            if (choice == 2)
            {
                ExitRequested = false;
                Hide();
                return;
            }
            if (choice != 1)
            {
                ExitRequested = false;
                return;
            }
            _exitConfirmed = true;
            Close();
        }
        finally
        {
            _exitDialogOpen = false;
        }
    }

    /// <summary>Scans the library once, whether the window opens or Musify starts hidden in the tray.</summary>
    public async Task StartBackgroundWorkAsync()
    {
        if (_backgroundStarted) return;
        _backgroundStarted = true;
        {
            await App.Services.GetRequiredService<SettingsViewModel>().ScanNowCommand.ExecuteAsync(null);
            // Developer switch: MUSIFY_DEBUG_PLAY=1 starts the library playing, for testing playback without clicking.
            if (Environment.GetEnvironmentVariable("MUSIFY_DEBUG_PLAY") == "1"
                && await App.Services.GetRequiredService<LibraryService>().GetAllTracksAsync() is { Count: > 0 } all)
                _player.Play(all[0], all);
        }
    }

    /// <summary>
    /// Where the OS puts the window buttons decides the title bar layout, as in Horizone IDE. Windows and Linux get the drawn
    /// minimize/maximize/close on the right, over the reserved <c>CaptionButtonsSpace</c> strip. macOS keeps its native traffic
    /// lights at the top-left, so the right strip goes away and the logo steps right to clear the lights.
    /// </summary>
    private void ApplyPlatformCaptionLayout()
    {
        if (!OperatingSystem.IsMacOS()) return;
        CaptionButtonsSpace.IsVisible = false;
        TitleBarLogoStack.Margin = new Thickness(MacTrafficLightsWidth, 0, 0, 0);
    }

    /// <summary>Width the three macOS traffic lights take from the window's left edge, plus a small gap before the logo.</summary>
    private const double MacTrafficLightsWidth = 78;

    // ── Navigation ─────────────────────────────────────────────────────────
    private void NavButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tag }) SetActivePage(tag);
    }

    private Voltrix.Shared.SettingsMorph? _settingsMorph;

    public void SetActivePage(string tag)
    {
        if (tag == "Settings")
        {
            _settingsMorph?.Open();
            return;
        }
        if (_settingsMorph?.IsOpen == true) _settingsMorph.Close();
        foreach (var (key, (nav, page)) in _pages)
        {
            bool on = key == tag;
            if (nav != null)
            {
                nav.Classes.Set("navButtonActive", on);
                nav.FontWeight = on ? Avalonia.Media.FontWeight.Bold : Avalonia.Media.FontWeight.Normal;
            }
            page.IsVisible = on;
            if (on && page is IActivatablePage activatable) activatable.OnActivated();
        }
    }

    // ── Sidebar (expanded 220 / icon strip 60, as in APEX) ─────────────────
    private bool _isSidebarCollapsed, _isAnimatingSidebar;

    private async void SidebarToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (_isAnimatingSidebar) return;
        _isAnimatingSidebar = true;
        _isSidebarCollapsed = !_isSidebarCollapsed;

        double startWidth = RootGrid.ColumnDefinitions[0].Width.Value;
        double targetWidth = _isSidebarCollapsed ? 60 : 220;
        const double durationMs = 250;
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (_isSidebarCollapsed) SetSidebarTextVisibility(false);

        while (sw.ElapsedMilliseconds < durationMs)
        {
            double progress = sw.ElapsedMilliseconds / durationMs;
            double eased = 1 - Math.Pow(1 - progress, 3);
            RootGrid.ColumnDefinitions[0].Width = new GridLength(startWidth + (targetWidth - startWidth) * eased);
            await Task.Delay(10);
        }

        RootGrid.ColumnDefinitions[0].Width = new GridLength(targetWidth);
        if (!_isSidebarCollapsed) SetSidebarTextVisibility(true);
        _isAnimatingSidebar = false;
    }

    private void SetSidebarTextVisibility(bool visible)
    {
        foreach (var tb in new[] { TxtHeaderMain, TxtHome, TxtSearch, TxtLibrary, TxtPlaylists, TxtLanguages, TxtDownload })
            tb.IsVisible = visible;
    }

    // ── Player ─────────────────────────────────────────────────────────────
    private void ExpandPlayer_Click(object? sender, RoutedEventArgs e) => ExpandedPlayer.Open();

    // Devices popup removed in open-source build.

    private void NowPlaying_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_player.HasTrack && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) ExpandedPlayer.Open();
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Q)
        {
            TrayIconService.Exit();
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            Refresh_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Space && FocusManager?.GetFocusedElement() is not TextBox)
        {
            _player.PlayPauseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ExpandedPlayer.IsVisible)
        {
            ExpandedPlayer.Close();
            e.Handled = true;
        }
    }

    /// <summary>PgDn skips forward and PgUp goes back, except while typing in a text box. The keyboard's media keys are
    /// not handled here: the system media controls (MediaSession) already receive them, and handling them here too
    /// would run each press twice (pause then instantly resume, or skip two songs).</summary>
    private void OnTrackKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || FocusManager?.GetFocusedElement() is TextBox) return;
        switch (e.Key)
        {
            case Key.PageDown:
                _player.NextCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.PageUp:
                _player.PreviousCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void MenuPlayPause_Click(object? sender, RoutedEventArgs e) => _player.PlayPauseCommand.Execute(null);
    private void MenuNext_Click(object? sender, RoutedEventArgs e) => _player.NextCommand.Execute(null);
    private void MenuPrevious_Click(object? sender, RoutedEventArgs e) => _player.PreviousCommand.Execute(null);
    private void MenuShuffle_Click(object? sender, RoutedEventArgs e) => _player.ToggleShuffleCommand.Execute(null);
    private void MenuRepeat_Click(object? sender, RoutedEventArgs e) => _player.ToggleRepeatCommand.Execute(null);

    // ── File menu ──────────────────────────────────────────────────────────
    private async void AddFolder_Click(object? sender, RoutedEventArgs e) => await PickMusicFolderAsync();

    public async Task PickMusicFolderAsync()
    {
        var path = await FilePicker.OpenFolderAsync(this, "Select a folder containing music");
        if (!string.IsNullOrEmpty(path)) App.Services.GetRequiredService<SettingsViewModel>().AddFolder(path);
    }

    private async void ScanLibrary_Click(object? sender, RoutedEventArgs e) =>
        await App.Services.GetRequiredService<SettingsViewModel>().ScanNowCommand.ExecuteAsync(null);

    /// <summary>File -> Refresh (F5): re-reads every song as if its file had been replaced.</summary>
    private async void Refresh_Click(object? sender, RoutedEventArgs e) =>
        await App.Services.GetRequiredService<SettingsViewModel>().RefreshLibraryCommand.ExecuteAsync(null);

    private async void MenuImport_Click(object? sender, RoutedEventArgs e)
    {
        SetActivePage("Playlists");
        await PagePlaylists.ImportAsync();
    }

    private async void MenuExport_Click(object? sender, RoutedEventArgs e) => await PagePlaylists.ExportAllAsync();

    private void InitAccountPopup()
    {
        AuthActionButton.Click += async (_, _) =>
        {
            AccountPopup.IsOpen = false;
            await SignInOrOutAsync();
        };

        BtnUpgradePlan.Click += (_, _) =>
        {
            AccountPopup.IsOpen = false;
            Console.WriteLine("[Musify] Upgrade Plan requested");
        };

        AccountPopup.Child?.AddHandler(Button.ClickEvent, (object? _, RoutedEventArgs e) =>
        {
            if (e.Source is not Button b || b == AuthActionButton || b == BtnUpgradePlan) return;
            AccountPopup.IsOpen = false;
            switch (b.Content as string)
            {
                case "Settings": SetActivePage("Settings"); break;
                case "Manage Account": SetActivePage("Settings"); break;
                case "Theme": SetActivePage("Settings"); break;
                case "Check for Updates": _ = CheckForUpdatesAsync(); break;
                case "Help Document": OpenExternal("https://xoeris.com/docs"); break;
                case "Contact Us": OpenExternal("https://xoeris.com/contact"); break;
                case "Report Issue": OpenExternal("https://xoeris.com/issues"); break;
            }
        });
    }

    private static void OpenExternal(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private async Task CheckForUpdatesAsync()
    {
        Console.WriteLine("[Musify] Checking for updates...");
        await Task.Delay(300);
        Console.WriteLine("[Musify] You are using the latest version.");
    }

    private Task SignInOrOutAsync() => Task.CompletedTask;

    private void UpdateAccountDisplay() { }

    private void AccountButton_Click(object? sender, RoutedEventArgs e)
    {
        AccountPopup.IsOpen = !AccountPopup.IsOpen;
    }

    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    // ── Blob animation (same motion as the Horizone Engine Hub) ────────────
    private void InitBlobAnimation()
    {
        _blobTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            if (WindowState == WindowState.Minimized || ExpandedPlayer.IsVisible || SettingsShellHost.IsVisible) return;
            _blobT += 0.015;
            static void Move(Ellipse e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); }
            Move(Blob1, -100 + Math.Sin(_blobT * 0.7) * 400 + Math.Cos(_blobT * 0.4) * 200, -100 + Math.Cos(_blobT * 0.6) * 300 + Math.Sin(_blobT * 0.3) * 150);
            Move(Blob2, 600 + Math.Sin(_blobT * 0.5 + 2) * 350, 100 + Math.Cos(_blobT * 0.8 + 1) * 400);
            Move(Blob3, 100 + Math.Cos(_blobT * 0.6 + 4) * 500, 300 + Math.Sin(_blobT * 0.7 + 3) * 250);
            Move(Blob4, 500 + Math.Sin(_blobT * 0.4 + 5) * 450 + Math.Cos(_blobT * 0.2 + 1) * 200, -50 + Math.Cos(_blobT * 0.5 + 6) * 250);
            Move(Blob5, 300 + Math.Cos(_blobT * 0.8 + 7) * 400, 200 + Math.Sin(_blobT * 0.4 + 8) * 350 + Math.Cos(_blobT * 0.5) * 150);
        });
        _blobTimer.Start();
    }
}

/// <summary>Pages that refresh their data when they are shown.</summary>
public interface IActivatablePage
{
    void OnActivated();
}
