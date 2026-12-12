using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;
using Medialux.ViewModels;

namespace Medialux.Views;

public partial class MainWindow : Window
{
    public static MainWindow Instance { get; private set; } = null!;
    public static bool ExitRequested { get; set; }
    private bool _backgroundStarted;
    public WindowState StateBeforeMinimize { get; private set; } = WindowState.Normal;

    private readonly MediaGalleryService _gallery;
    private readonly AppSettings _settings;
    private readonly Dictionary<string, (Button? Nav, Control Page)> _pages;
    private DispatcherTimer? _blobTimer;
    private double _blobT;
    private Voltrix.Shared.SettingsMorph? _settingsMorph;

    public MainWindow()
    {
        Instance = this;
        InitializeComponent();
        Voltrix.Shared.TitlebarMenu.Attach(TopBar);
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, ThemeToggleIcon);
        Xoeris.Shared.ManualDpiScale.ApplySaved(this);

        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
        _settings = App.Services.GetRequiredService<AppSettings>();

        _pages = new()
        {
            ["Photos"] = (NavPhotos, PagePhotos),
            ["Collections"] = (NavCollections, PageCollections),
            ["Videos"] = (NavVideos, PageVideos),
            ["Download"] = (NavDownload, PageDownload),
            ["Search"] = (NavSearch, PageSearch),
            ["Languages"] = (NavLanguages, PageLanguages),
        };
        _settingsMorph = new Voltrix.Shared.SettingsMorph(
            owner: this,
            shellHost: SettingsShellHost,
            fadeOutTargets: [SidebarPanel, MainPageBorder, StatusBar, MediaViewer],
            collapseColumns: [RootGrid.ColumnDefinitions[0]],
            headerHideTargets: [TopMenu],
            headerShowTargets: [SettingsHeaderLabel],
            settingsButton: SettingsBtn,
            backButton: ShellBackBtn);

        var debugPage = Environment.GetEnvironmentVariable("MEDIALUX_DEBUG_PAGE");
        SetActivePage(debugPage != null && _pages.ContainsKey(debugPage) ? debugPage : "Photos");

        ApplyPlatformCaptionLayout();
        KeyDown += OnKeyDown;
        // Ctrl + wheel in the galleries resizes the tiles; the viewer handles its own zoom.
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (MediaViewer.IsOpen || !e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) return;
            if (e.Delta.Y > 0) MenuTileLarger_Click(null, new RoutedEventArgs());
            else MenuTileSmaller_Click(null, new RoutedEventArgs());
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        InitBlobAnimation();
        ApplyVisualSettings();

        _gallery.LibraryChanged += () => Dispatcher.UIThread.Post(UpdateStatusBar);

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
            if (!ExitRequested && e.CloseReason == WindowCloseReason.WindowClosing && _settings.CloseToTray)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            if (!_exitConfirmed && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
                && !ExitRequested)
            {
                e.Cancel = true;
                _ = PromptConfirmExitAsync(offerTray: !ExitRequested);
            }
        };
        Closed += (_, _) => Environment.Exit(0);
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
            var dlg = new Window
            {
                Title = "Exit Medialux?",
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
                Background = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#280A84C6")),
                Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#0A84C6")),
                BorderBrush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#880A84C6")),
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
                        new TextBlock { Text = "Close Medialux?", FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold, Foreground = Avalonia.Media.Brushes.White },
                        new TextBlock { Text = "Do you want to close Medialux to the Tray-System (keep running in background) or exit completely?", FontSize = 13, Foreground = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#A6A6B6")), TextWrapping = Avalonia.Media.TextWrapping.Wrap, LineHeight = 19 },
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

    public async Task StartBackgroundWorkAsync()
    {
        if (_backgroundStarted) return;
        _backgroundStarted = true;
        await App.Services.GetRequiredService<SettingsViewModel>().ScanNowCommand.ExecuteAsync(null);
        UpdateStatusBar();
    }

    public void OpenMediaViewer(IReadOnlyList<MediaItemModel> list, MediaItemModel item)
        => MediaViewer.Open(list, item);

    public void ApplyVisualSettings()
    {
        BlobCanvas.IsVisible = !_settings.DisableGlassBlur;
        TileSizeLabel.Text = $"{Math.Clamp(_settings.TileSize, 120, 280)}px";
        PagePhotos.RefreshTileSize();
        PageCollections.Rebuild();
    }

    private void UpdateStatusBar()
    {
        StatusSummaryText.Text = $"Medialux · {_gallery.PhotoCount:N0} photos · {_gallery.VideoCount:N0} videos · {_gallery.TotalCount:N0} total";
    }

    private void ApplyPlatformCaptionLayout()
    {
        if (!OperatingSystem.IsMacOS()) return;
        CaptionButtonsSpace.IsVisible = false;
        TitleBarLogoStack.Margin = new Thickness(MacTrafficLightsWidth, 0, 0, 0);
    }

    private const double MacTrafficLightsWidth = 78;

    private void NavButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string tag }) SetActivePage(tag);
    }

    public void SetActivePage(string tag)
    {
        if (MediaViewer.IsOpen) MediaViewer.Close();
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

    // ── Sidebar ────────────────────────────────────────────────────────────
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
        foreach (var tb in new[] { TxtHeaderMain, TxtPhotos, TxtCollections, TxtVideos, TxtDownload, TxtSearch, TxtLanguages })
            tb.IsVisible = visible;
    }

    // ── Keyboard Shortcuts ─────────────────────────────────────────────────
    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (MediaViewer.HandleKeyDown(e))
        {
            e.Handled = true;
            return;
        }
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
    }

    // ── File & Media Menu ──────────────────────────────────────────────────
    private async void AddFolder_Click(object? sender, RoutedEventArgs e) => await PickMediaFolderAsync();

    public async Task PickMediaFolderAsync()
    {
        var path = await FilePicker.OpenFolderAsync(this, "Select a folder containing photos or videos");
        if (!string.IsNullOrEmpty(path)) App.Services.GetRequiredService<SettingsViewModel>().AddMediaFolder(path);
    }

    public Task PickMusicFolderAsync() => PickMediaFolderAsync();

    private async void ScanLibrary_Click(object? sender, RoutedEventArgs e) =>
        await App.Services.GetRequiredService<SettingsViewModel>().ScanNowCommand.ExecuteAsync(null);

    private async void Refresh_Click(object? sender, RoutedEventArgs e) =>
        await App.Services.GetRequiredService<SettingsViewModel>().RefreshLibraryCommand.ExecuteAsync(null);

    private void MenuSlideshow_Click(object? sender, RoutedEventArgs e)
    {
        var items = _gallery.GetAllItems();
        if (items.Count > 0) MediaViewer.Open(items, items[0]);
    }

    private void MenuTileLarger_Click(object? sender, RoutedEventArgs e)
    {
        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        vm.TileSize = Math.Min(280, vm.TileSize + 20);
    }

    private void MenuTileSmaller_Click(object? sender, RoutedEventArgs e)
    {
        var vm = App.Services.GetRequiredService<SettingsViewModel>();
        vm.TileSize = Math.Max(120, vm.TileSize - 20);
    }

    // ── Account Popup ──────────────────────────────────────────────────────
    private void CloseButton_Click(object? sender, RoutedEventArgs e) => Close();

    // ── Blob animation ─────────────────────────────────────────────────────
    private void InitBlobAnimation()
    {
        _blobTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            if (_settings.DisableGlassBlur || WindowState == WindowState.Minimized || MediaViewer.IsVisible || SettingsShellHost.IsVisible) return;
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

public interface IActivatablePage
{
    void OnActivated();
}
