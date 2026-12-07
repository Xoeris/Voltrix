using XIME.Animation;
using System.Collections.ObjectModel;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Globalization;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

using Voltrix.Shared;
namespace VoltDsk;

public partial class MainWindow : Window
{
    private const double QuickPanelDefaultWidth = 345;
    private const double QuickPanelDefaultHeight = 500;
    private const double QuickPanelMinimumWidth = QuickPanelDefaultWidth * 0.7;
    private const double QuickPanelMinimumHeight = QuickPanelDefaultHeight * 0.7;
    private const double QuickPanelMaximumWidth = QuickPanelDefaultWidth * 1.2;
    private const double QuickPanelMaximumHeight = QuickPanelDefaultHeight * 1.2;
    private static event Action<IReadOnlyList<TrayIconItem>>? SharedTrayItemsChanged;
    private static TrayWatcher? SharedTrayWatcher;
    private DateTime _applicationRegistryStamp;
    private DateTime _deviceScanStamp;
    private bool _deviceScanRefreshRunning;
    private readonly List<DesktopApp> _allApps = [];
    private readonly List<string> _pinnedAppIds = [];
    private readonly List<string> _dockOrderAppIds = [];
    // Running apps that are not pinned, oldest first (session only): a newly opened app always joins at the right end.
    private readonly List<string> _dockOpenOrder = [];
    private string? _dockReorderAppId;
    private Button? _dockReorderButton;
    private Point _dockReorderStart;
    private bool _dockReorderDragging;
    private bool _suppressNextDockClick;
    private List<DockWindow> _dockWindows = [];
    private ulong? _lastActiveDockFrameId;
    private string? _dockCycleAppId;
    private ulong? _dockCycleFrameId;
    private long _dockCycleLastClick;
    private readonly List<ulong> _recentWindowOrder = [];
    private readonly List<Button> _recentAppCards = [];
    private readonly List<Border> _recentPreviewSlots = [];
    private bool _recentPreviewFramesActive;
    private bool _recentAppsVisible;
    private bool _recentAppsAltTabMode;
    private int _recentAppsTransitionGeneration;
    private int _trayMenuTransitionGeneration;
    private int _dockMenuTransitionGeneration;
    private bool _trayMenuOpen;
    private bool _dockMenuOpen;
    private int _recentAppsSelectedIndex;
    private string _dockStateSignature = "";
    private List<DesktopApp> _drawerApps = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _fanMotionActive;
    private TimeSpan _lastFanFrameAt;
    private readonly DispatcherTimer _dockStateTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _overlayRegionTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private bool _backdropRefreshActive;
    private bool _backdropFrameScheduled;
    private long _backdropActiveUntilMs;
    private GlassPanel[]? _glassPanelsCache;
    private Bitmap? _blurredWallpaperBitmap;
    private string _blurLevel = "";
    private string _blurStyle = "";
    private string _publishedBlurRegions = "";
    private bool _backdropSuspended;
    private DispatcherTimer? _blurLevelTimer;
    private FileSystemWatcher? _backdropWatcher;
    private int _backdropRefreshQueued;
    private int _backdropFramesConsumed;
    private long _backdropMetricsStarted = Stopwatch.GetTimestamp();
    private double _backdropSourceAgeMaxMs;
    private string _overlayRegionSignature = "";
    private DateTime _backdropLastWriteUtc;
    private long _backdropLength = -1;
    private Bitmap? _backdropBitmap;
    private readonly DispatcherTimer _launcherToggleTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private readonly DispatcherTimer _hardwarePopupHideTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _hardwarePopupCloseTimer = new() { Interval = TimeSpan.FromSeconds(Cinematic.CloseSeconds + 0.04) };
    private readonly DispatcherTimer _hardwarePopupVolumeSyncTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _brightnessPopupHideTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _brightnessPopupCloseTimer = new() { Interval = TimeSpan.FromSeconds(Cinematic.CloseSeconds + 0.04) };
    private readonly DispatcherTimer _screenshotFlashPeakTimer = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly DispatcherTimer _screenshotFlashCloseTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _sidebarBlobTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private double _sidebarBlobPhase;
    private string _workspace = "01";
    private bool _drawerTargetVisible;
    private bool _dockTargetVisible;
    private bool _dockPointerHovered;
    private bool _windowDragActive;
    private string? _dockMenuAppId;
    private List<DockWindow> _recentTasksForPreview = [];
    private bool _adjustingSidebar;
    private bool _fullscreenAppActive;
    private bool _fullscreenSidebarRevealed;
    private Point _lastPointerPosition;
    private bool _hasPointerPosition;
    private TranslateTransform _sidebarTranslate = null!;
    private bool _dynamicIslandExpanded;
    private string _profileBio = "No bio set";
    private string _profileUsername = Environment.UserName;
    private bool _notificationDragActive;
    private Point _notificationDragStart;
    private bool _notificationDragOpened;
    private bool _notificationDragFromEdge;
    private readonly List<DesktopNotification> _notificationHistory = [];
    private NotificationServer? _notificationServer;
    private TrayWatcher? _trayWatcher;
    private readonly List<FanReadout> _fanReadouts = [];
    private readonly List<TempReadout> _tempReadouts = [];
    private readonly Dictionary<string, TextBlock> _performanceValues = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBlock> _performanceHardwareNames = new(StringComparer.Ordinal);
    private readonly List<Action<bool, bool>> _shiftActionButtonUpdates = [];
    private readonly HashSet<Key> _heldShiftKeys = [];
    private readonly HashSet<Key> _heldCtrlKeys = [];
    private bool _shiftModifierDown;
    private bool _ctrlModifierDown;
    private string? _nvidiaGpuUtilization;
    private bool _nvidiaGpuPollPending;
    private DateTime _lastNvidiaGpuPollUtc = DateTime.MinValue;
    private int _performancePanelGeneration;
    private (long Idle, long Total)? _previousPerformanceCpu;
    private Dictionary<string, long>? _previousNetworkCounters;
    private Dictionary<string, long>? _previousDiskCounters;
    private IReadOnlyList<TrayIconItem> _trayItems = [];
    private IReadOnlyList<TrayMenuEntry> _trayMenuEntries = [];
    private readonly List<int> _trayMenuParentStack = [];
    private string? _trayMenuAppId;
    private bool _trayMenuPointerHasEntered;
    private readonly DispatcherTimer _trayMenuLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private DesktopNotification? _activeIslandNotification;
    private readonly DispatcherTimer _notificationToastTimer = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _notificationPanelHideTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private bool _notificationPanelTargetVisible;
    private readonly DispatcherTimer _drawerHideTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };
    private readonly DispatcherTimer _dockHideTimer = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly DispatcherTimer _dockLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _dockMenuLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _dynamicIslandHideTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _mediaRefreshTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _batteryIconRefreshTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _wifiIconRefreshTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _trayRefreshTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _bluetoothCountRefreshTimer = new() { Interval = TimeSpan.FromSeconds(10) };
    private string? _activeMediaService;
    private string _mediaTitle = "Nothing playing";
    private string _mediaArtist = "Start playback";
    private string? _loadedArtUrl;
    private Bitmap? _islandProfileBitmap;
    private Voltrix.Shared.ProfileArtworkPlayer? _islandProfilePlayer;
    private Process? _audioDeviceWatcher;
    private Process? _powerSupplyWatcher;
    private string? _lastBatteryIcon;
    private bool _mediaRefreshRunning;
    private TranslateTransform _drawerTranslate = null!;
    private TranslateTransform _dockTranslate = null!;
    private string? _quickPanelKind;
    private string _quickPanelRowsSignature = "";
    private readonly HashSet<string> _nearbyBluetoothAddresses = new(StringComparer.OrdinalIgnoreCase);
    private bool _bluetoothScanRunning;
    private bool _bluetoothPairingRunning;
    private int _quickPanelRefreshGeneration;
    private int _powerOverlayTransitionGeneration;
    private bool _quickPanelCommandRunning;
    private bool _hardwarePopupRefreshRunning;
    private enum HardwareLevelTarget { Volume, Brightness, SystemVolume }

    private IInputElement? _hardwareLevelDragTarget;
    private IPointer? _hardwareLevelDragPointer;
    private readonly Dictionary<HardwareLevelTarget, int> _pendingHardwareLevels = new();
    private bool _hardwareLevelUpdateRunning;
    private DateTime _hardwareVolumeSyncCooldownUntil = DateTime.MinValue;
    private bool _hardwareMoreExpanded;
    private int _hardwareSystemVolume = 50;
    private int _hardwareSystemVolumeBeforeMute = 50;
    private bool _hardwareMuteToggleRunning;
    private int _hardwarePopupGeneration;
    private bool _hardwarePopupEdgeRevealed;
    private bool _hardwarePopupWheelRunning;
    private bool _brightnessPopupRefreshRunning;
    private int _brightnessPopupGeneration;
    private bool _brightnessPopupEdgeRevealed;
    private bool _brightnessPopupWheelRunning;
    private readonly DispatcherTimer _quickPanelHideTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Window? _wallpaperWindow;
    private Image? _wallpaperImage;
    private Image? _blurredWallpaperImage;
    private bool _wallpaperBlurVisible;
    private IBrush _wallpaperBackground = Brushes.White;
    private Bitmap? _wallpaperBitmap;
    private bool _screenshotSelectionActive;
    private bool _screenshotSelectionDragging;
    private Point _screenshotSelectionStart;
    private string? _screenshotSelectionDestination;

    public MainWindow(int displayIndex = 0)
    {
        InitializeComponent();
        WireCinematicOverlays();
        // Button marks left-button press/release as handled, so handlers attached to the button itself
        // never run for a left drag. Tunnel handlers on the list see the events first and also when handled.
        DockAppsList.AddHandler(InputElement.PointerPressedEvent, DockApp_PointerPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        DockAppsList.AddHandler(InputElement.PointerMovedEvent, DockApp_PointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        DockAppsList.AddHandler(InputElement.PointerReleasedEvent, DockApp_PointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        FavDock.AddHandler(InputElement.PointerPressedEvent, FavDock_DragPressed, RoutingStrategies.Tunnel, handledEventsToo: true);
        FavDock.AddHandler(InputElement.PointerMovedEvent, FavDock_DragMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        FavDock.AddHandler(InputElement.PointerReleasedEvent, FavDock_DragReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                if (_windowMenuOpen) SetWindowMenuVisible(false);
                if (_dockMenuOpen) SetDockMenuVisible(false);
                ForceDismissSystemOverlays();
                HideModeConfigPanel();
                e.Handled = true;
                return;
            }
            if (_drawerTargetVisible && !_recentAppsVisible && e.Key is Key.Up or Key.Down)
            {
                // The search box keeps focus while typing; the TextBox would otherwise swallow Up/Down for the caret.
                MoveDrawerSelection(e.Key == Key.Down ? 1 : -1);
                e.Handled = true;
                return;
            }
            if (_recentAppsVisible && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
                Desktop_KeyDown(this, e);
        }, RoutingStrategies.Tunnel);
        foreach (var overlay in new Control[] { DockPanel, DrawerPanel, SystemQuickPanel, PerformanceQuickPanel,
            NotificationPanel, HardwarePopup, BrightnessPopup, TrayOverflowPanel, RecentAppsPanel })
            overlay.PointerExited += OverlayDismiss_PointerExited;
        DisplayIndex = displayIndex;
        if (!_openMainWindows.Contains(this)) _openMainWindows.Add(this);
        if (displayIndex == 0) StartScreenshotClipboard();
        StartUiRequestWatcher();
        Title = $"Voltrix Overlay [{displayIndex}]";
        SharedTrayItemsChanged += ApplyTrayItems;
        _trayMenuLeaveTimer.Tick += (_, _) =>
        {
            _trayMenuLeaveTimer.Stop();
            if (!_trayMenuOpen || TrayContextMenuPanel.IsPointerOver) return;
            if (IsPointerInTrayContextMenuArea(_lastPointerPosition))
                _trayMenuLeaveTimer.Start();
            else
                HideTrayContextMenu();
        };
        _dockMenuLeaveTimer.Tick += (_, _) =>
        {
            _dockMenuLeaveTimer.Stop();
            if (!_dockMenuOpen || DockUnpinMenu.IsPointerOver) return;
            var origin = DockUnpinMenu.TranslatePoint(new Point(0, 0), DesktopRoot);
            var inMenuArea = origin is not null && new Rect(origin.Value, DockUnpinMenu.Bounds.Size).Inflate(10).Contains(_lastPointerPosition);
            if (inMenuArea || IsPointerInDockKeepAliveArea(_lastPointerPosition))
                _dockMenuLeaveTimer.Start();
            else
            {
                SetDockMenuVisible(false);
                if (!_drawerTargetVisible && !IsPointerInDockKeepAliveArea(_lastPointerPosition))
                    SetDockVisible(false);
            }
        };
        LoadIslandProfileArtwork();
        _notificationServer = new NotificationServer(OnNotificationReceived);
        _notificationToastTimer.Tick += (_, _) => ClearIslandNotificationToast();
        _notificationPanelHideTimer.Tick += (_, _) =>
        {
            _notificationPanelHideTimer.Stop();
            if (_notificationPanelTargetVisible) return;
            NotificationPanel.IsVisible = false;
            _overlayRegionSignature = "";
            PublishOverlayRegions();
        };
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        WindowState = WindowState.Normal;
        _drawerTranslate = (TranslateTransform)DrawerPanel.RenderTransform!;
        InitializeAdvancedDrawer();
        BluetoothAudioSwitcher.Start();
        _dockTranslate = (TranslateTransform)DockPanel.RenderTransform!;
        _sidebarTranslate = (TranslateTransform)SidebarShell.RenderTransform!;
        InitSidebarBlobAnimation();
        ScalingChanged += (_, _) => Dispatcher.UIThread.Post(ApplyResponsiveLayout, DispatcherPriority.Render);
        SystemQuickPanel.SizeChanged += (_, _) => UpdateQuickActionButtonWidths();
        _drawerHideTimer.Tick += (_, _) =>
        {
            _drawerHideTimer.Stop();
            if (!_drawerTargetVisible)
            {
                AppsDrawer.IsVisible = false;
            }
        };
        _dockHideTimer.Tick += (_, _) =>
        {
            _dockHideTimer.Stop();
            if (!_dockTargetVisible)
                DockSurface.IsVisible = false;
        };
        _dynamicIslandHideTimer.Tick += (_, _) =>
        {
            _dynamicIslandHideTimer.Stop();
            if (!IslandSwipeBusy && Environment.TickCount64 >= _islandPlaybackVisibleUntil && !DynamicIslandShell.IsPointerOver && !IslandEdgeTrigger.IsPointerOver)
            {
                SetDynamicIslandExpanded(false);
                MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
                PublishOverlayRegions();
            }
        };
        _dockLeaveTimer.Tick += (_, _) =>
        {
            _dockLeaveTimer.Stop();
            if (_dockMenuOpen || _elevatorPickerOpen) return;
            // At the physical bottom edge Avalonia can report PointerExited
            // one event before the final edge motion is delivered. Recheck
            // the last pointer position before dismissing the Dock so an edge
            // hover or drag cannot hide it out from under the pointer.
            if (_dockTargetVisible && !_drawerTargetVisible && IsPointerInDockKeepAliveArea(_lastPointerPosition))
            {
                SetDockVisible(true);
                return;
            }
            SetDockVisible(false);
        };
        _mediaRefreshTimer.Tick += async (_, _) => await RefreshMediaStatusAsync();
        _batteryIconRefreshTimer.Tick += (_, _) => UpdateBatteryIcon();
        _wifiIconRefreshTimer.Tick += async (_, _) => await UpdateWifiIconAsync();
        _bluetoothCountRefreshTimer.Tick += async (_, _) => await UpdateBluetoothConnectedCountAsync();
        _quickPanelHideTimer.Tick += (_, _) =>
        {
            _quickPanelHideTimer.Stop();
            if (_wifiReturnToWireless || WiFiLoginPanel.IsVisible || IsInOverlayHoverArea(SystemQuickPanel, _lastPointerPosition) || IsInOverlayHoverArea(PerformanceQuickPanel, _lastPointerPosition)) return;
            CloseQuickPanel();
        };
        _hardwarePopupHideTimer.Tick += (_, _) =>
        {
            _hardwarePopupHideTimer.Stop();
            if (IsInOverlayHoverArea(HardwarePopup, _lastPointerPosition)) return;
            HideHardwarePopupAnimated();
        };
        _hardwarePopupCloseTimer.Tick += (_, _) =>
        {
            _hardwarePopupCloseTimer.Stop();
            HardwarePopup.IsVisible = false;
            _hardwarePopupVolumeSyncTimer.Stop();
            SetHardwareMoreExpanded(false);
        };
        _hardwarePopupVolumeSyncTimer.Tick += async (_, _) => await SyncHardwarePopupVolumeAsync();
        _brightnessPopupHideTimer.Tick += (_, _) =>
        {
            _brightnessPopupHideTimer.Stop();
            if (IsInOverlayHoverArea(BrightnessPopup, _lastPointerPosition)) return;
            HideBrightnessPopupAnimated();
        };
        _brightnessPopupCloseTimer.Tick += (_, _) =>
        {
            _brightnessPopupCloseTimer.Stop();
            BrightnessPopup.IsVisible = false;
        };
        _screenshotFlashPeakTimer.Tick += (_, _) =>
        {
            _screenshotFlashPeakTimer.Stop();
            ScreenshotFlash.Opacity = 0;
            _screenshotFlashCloseTimer.Start();
        };
        _screenshotFlashCloseTimer.Tick += (_, _) =>
        {
            _screenshotFlashCloseTimer.Stop();
            ScreenshotFlash.IsVisible = false;
        };
        _dockStateTimer.Tick += (_, _) => RefreshDockState();
        _overlayRegionTimer.Tick += (_, _) => { RefreshOverlayPointer(); RefreshFullscreenSidebarState(); RefreshWorkspaces(); PublishOverlayRegions(); if (GlassPanel.RealtimeMode) PublishBlurRegions(); };
        _overlayRegionTimer.Start();
        LoadWallpaper();
        StartWallpaperWatcher();
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("VOLTRIX_SESSION") == "1")
        {
            // The compositor configures this normal, undecorated overlay to
            // the output size. Fullscreen enables Avalonia's edge caption popover.
            _launcherToggleTimer.Tick += (_, _) => ConsumeLauncherToggle();
            _launcherToggleTimer.Tick += (_, _) => ConsumeAdvancedDrawerToggle();
            _launcherToggleTimer.Tick += (_, _) => ConsumeWindowMenuRequest();
            _launcherToggleTimer.Tick += async (_, _) => await ConsumeHardwareControlAsync();
            _launcherToggleTimer.Start();
        }
        LoadApps();
        InitializeModeSystem();
        InitializeZenithOverclock();
        StartLiveSync();
        UpdateIslandClock();
        _mediaRefreshTimer.Start();
        UpdateBatteryIcon();
        _batteryIconRefreshTimer.Start();
        StartPowerSupplyWatcher();
        UpdateMonitorIconTint();
        _ = UpdateAudioIconTintAsync();
        _ = UpdateWifiIconAsync();
        _wifiIconRefreshTimer.Start();
        _ = UpdateBluetoothConnectedCountAsync();
        _bluetoothCountRefreshTimer.Start();
        _ = RefreshMediaStatusAsync();
        _timer.Tick += (_, _) =>
        {
            var registryStamp = File.GetLastWriteTimeUtc(Voltrix.AppRegistry.DesktopAppRegistry.CachePath);
            if (registryStamp != _applicationRegistryStamp) { _applicationRegistryStamp = registryStamp; LoadApps(); }
            if (!_deviceScanRefreshRunning && SystemQuickPanel.IsVisible && _quickPanelKind is "wifi" or "bluetooth")
                _ = RefreshCompletedDeviceScanAsync();
            UpdateIslandClock();
            UpdateMonitorIconTint();
            _ = UpdateAudioIconTintAsync();
            if (DisplayIndex == 0) SyncZenithStateFromSystem();
            WindowFrameAssetRenderer.RefreshWindowTitles(WindowFrameAssetHost, WindowFrameBrandControl);
            RefreshDockState();
            if (_quickPanelKind == "hardware" && SystemQuickPanel.IsVisible)
            {
                RefreshFanReadouts();
                RefreshPerformanceMetrics();
            }
        };
        _timer.Start();
        _dockStateTimer.Start();
        Closed += (_, _) =>
        {
            _openMainWindows.Remove(this);
            DisposeModeSystem();
            DisposeZenithOverclock();
            SharedTrayItemsChanged -= ApplyTrayItems;
            StopAudioOutputWatcher();
            _timer.Stop();
            _hardwarePopupVolumeSyncTimer.Stop();
            StopFanMotion();
            _dockStateTimer.Stop();
            _drawerHideTimer.Stop();
            _dockHideTimer.Stop();
            _dockLeaveTimer.Stop();
            _overlayRegionTimer.Stop();
            _workspaceLightningTimer.Stop();
            _backdropRefreshActive = false;
            _backdropWatcher?.Dispose();
            _mediaRefreshTimer.Stop();
            _batteryIconRefreshTimer.Stop();
            try { if (_powerSupplyWatcher is { HasExited: false }) _powerSupplyWatcher.Kill(entireProcessTree: true); } catch { }
            _powerSupplyWatcher?.Dispose();
            _wifiIconRefreshTimer.Stop();
            _bluetoothCountRefreshTimer.Stop();
            _quickPanelHideTimer.Stop();
            _launcherToggleTimer.Stop();
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupCloseTimer.Stop();
            _brightnessPopupHideTimer.Stop();
            _brightnessPopupCloseTimer.Stop();
            _screenshotFlashPeakTimer.Stop();
            _screenshotFlashCloseTimer.Stop();
            _sidebarBlobTimer.Stop();
            _wallpaperWindow?.Close();
            _backdropBitmap?.Dispose();
            _islandProfilePlayer?.Dispose();
            _islandProfileBitmap?.Dispose();
            _notificationToastTimer.Stop();
            _notificationPanelHideTimer.Stop();
            _notificationServer?.Dispose();
            _trayRefreshTimer.Stop();
            _trayWatcher?.Dispose();
            if (ReferenceEquals(SharedTrayWatcher, _trayWatcher)) SharedTrayWatcher = null;
        };
    }

    public int DisplayIndex { get; }

    private static Avalonia.Media.Imaging.Bitmap? LoadAppIcon(string name)
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://VoltDsk/Assets/app-icons/{name}.png"));
            return new Avalonia.Media.Imaging.Bitmap(stream);
        }
        catch (Exception) { return null; }
    }

    private static DesktopApp CreateSettingsApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_SETTINGS_APP"),
            Path.Combine(AppContext.BaseDirectory, "settings", "Voltrix.Settings"),
            Path.Combine(AppContext.BaseDirectory, "Voltrix.Settings"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Settings/bin/Release/net10.0/Voltrix.Settings"))
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "voltrix-settings";
        var iconCandidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Assets", "logo.ico"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Settings/Assets/logo.ico"))
        };
        var iconPath = iconCandidates.FirstOrDefault(File.Exists);
        var app = new DesktopApp("voltrix-settings.desktop", "", "Settings", QuoteShellArgument(executable),
            ["Settings", "System"], "System", "Configure Voltrix", "⚙",
            LoadAppIcon("settings") ?? (iconPath is null ? null : DesktopIconResolver.Load(iconPath)));
        app.SetRuntimeAliases(["Voltrix.Settings", "voltrix-settings", "Settings"]);
        app.SearchKeywords = ["cfg", "config", "set", "settings", "options"];
        return app;
    }

    private static DesktopApp CreateTerminalApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_TERMINAL_APP"),
            Path.Combine(AppContext.BaseDirectory, "terminal", "Voltrix.Terminal"),
            Path.Combine(AppContext.BaseDirectory, "Voltrix.Terminal"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../XCU/terminal/bin/Release/net8.0/Voltrix.Terminal"))
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "voltrix-terminal";
        var app = new DesktopApp("voltrix-terminal.desktop", "", "XCU", QuoteShellArgument(executable),
            ["System", "Utility", "TerminalEmulator"], "System", "XCU command-line terminal", "▸", LoadAppIcon("xcu"));
        app.SetRuntimeAliases(["Voltrix.Terminal", "voltrix-terminal", "XCU", "Terminal"]);
        app.SearchKeywords = ["xcu", "cmd", "terminal"];
        return app;
    }

    private static DesktopApp CreateFilewaveApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_FILEWAVE_APP"),
            Path.Combine(AppContext.BaseDirectory, "filewave", "Filewave"),
            Path.Combine(AppContext.BaseDirectory, "Filewave"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Filewave/bin/Release/net8.0/Filewave"))
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "voltrix-filewave";
        var app = new DesktopApp("voltrix-filewave.desktop", "", "Filewave", QuoteShellArgument(executable),
            ["System", "Utility"], "System", "Browse files and folders", "▤", LoadAppIcon("filewave"));
        app.SetRuntimeAliases(["Filewave", "voltrix-filewave", "Explorer", "voltrix-explorer"]);
        app.SearchKeywords = ["flw", "file", "wave"];
        return app;
    }

    /// <summary>Musify on Voltrix: VoltMsc, built in like Filewave. It has no desktop file, so it is not offered for uninstalling.</summary>
    private static DesktopApp CreateMusifyApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_MSC_APP"),
            Path.Combine(AppContext.BaseDirectory, "msc", "VoltMsc"),
            Path.Combine(AppContext.BaseDirectory, "VoltMsc"),
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "voltmsc";
        var app = new DesktopApp("voltrix-musify.desktop", "", "Musify", QuoteShellArgument(executable),
            ["AudioVideo", "Audio", "Player"], "AudioVideo", "Music player and library", "♪", LoadAppIcon("musify"));
        app.SetRuntimeAliases(["VoltMsc", "voltmsc", "Musify", "voltrix-musify"]);
        app.SearchKeywords = ["msc", "music", "player", "songs"];
        return app;
    }

    /// <summary>Aurevia: the web browser, built in like Musify. Its desktop entry starts with voltrix-, so it is not offered for uninstalling.</summary>
    private static DesktopApp CreateAureviaApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_AUREVIA_APP"),
            Path.Combine(AppContext.BaseDirectory, "aurevia", "Aurevia"),
            Path.Combine(AppContext.BaseDirectory, "Aurevia"),
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "/usr/lib/voltrix/aurevia/Aurevia";
        var app = new DesktopApp("voltrix-aurevia.desktop", "", "Aurevia", QuoteShellArgument(executable),
            ["Network", "WebBrowser"], "Network", "Web browser", "◎", LoadAppIcon("aurevia"));
        app.SetRuntimeAliases(["Aurevia", "aurevia", "voltrix-aurevia"]);
        app.SearchKeywords = ["aur", "browser", "web", "internet"];
        return app;
    }

    /// <summary>Medialux: the photo and video gallery, built in like Musify and Aurevia.</summary>
    private static DesktopApp CreateMedialuxApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_MEDIALUX_APP"),
            Path.Combine(AppContext.BaseDirectory, "medialux", "Medialux"),
            Path.Combine(AppContext.BaseDirectory, "Medialux"),
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "/usr/lib/voltrix/medialux/Medialux";
        var app = new DesktopApp("voltrix-medialux.desktop", "", "Medialux", QuoteShellArgument(executable),
            ["Graphics", "Photography", "AudioVideo", "Viewer"], "Graphics", "Photos and videos gallery", "▣", LoadAppIcon("medialux"));
        app.SetRuntimeAliases(["Medialux", "medialux", "voltrix-medialux"]);
        app.SearchKeywords = ["medialux", "photos", "gallery", "images", "videos", "collections"];
        return app;
    }

    /// <summary>XoArx: the archive manager (VoltArx), built in like Filewave and Musify. It has no desktop file, so it is not offered for uninstalling.</summary>
    private static DesktopApp CreateArxApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_ARX_APP"),
            Path.Combine(AppContext.BaseDirectory, "arx", "VoltArx"),
            Path.Combine(AppContext.BaseDirectory, "VoltArx"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../XoArx/bin/Release/net8.0/VoltArx"))
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "voltarx";
        var app = new DesktopApp("voltrix-arx.desktop", "", "XoArx", QuoteShellArgument(executable),
            ["Utility", "Archiving", "Compression"], "Utility", "Open, create and extract archives", "▥", LoadAppIcon("arx"));
        app.SetRuntimeAliases(["VoltArx", "voltarx", "XoArx", "xoarx", "Arx", "voltrix-arx"]);
        app.SearchKeywords = ["arx", "zip", "archive", "rar", "7z", "tar", "extract", "compress"];
        return app;
    }

    /// <summary>HIDE: the code editor / IDE (priv-apps/HIDE), built in like Musify; replaces the old VoltDoc "IDE".</summary>
    private static DesktopApp CreateHideApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_HIDE_APP"),
            Path.Combine(AppContext.BaseDirectory, "hide", "HIDE"),
            Path.Combine(AppContext.BaseDirectory, "HIDE"),
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "/usr/lib/voltrix/hide/HIDE";
        var app = new DesktopApp("voltrix-hide.desktop", "", "HIDE", QuoteShellArgument(executable),
            ["Development", "IDE"], "Development", "Code editor and IDE", "⌘", LoadAppIcon("hide"));
        app.SetRuntimeAliases(["HIDE", "hide", "voltrix-hide"]);
        app.SearchKeywords = ["hide", "ide", "code", "editor", "horizone"];
        return app;
    }

    /// <summary>HIDE-Lite: lightweight standalone code editor separated from full HIDE (own WMClass, icon, and tab-link channel).</summary>
    private static DesktopApp CreateHideLiteApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_HIDE_APP"),
            Path.Combine(AppContext.BaseDirectory, "hide", "HIDE"),
            Path.Combine(AppContext.BaseDirectory, "HIDE"),
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "/usr/lib/voltrix/hide/HIDE";
        var app = new DesktopApp("voltrix-hide-lite.desktop", "", "HIDE-Lite", QuoteShellArgument(executable) + " --lite",
            ["Development", "TextEditor"], "Development", "Lightweight code editor (HIDE-Lite)", "⚡", LoadAppIcon("hide-lite"));
        app.SetRuntimeAliases(["HIDE-Lite", "hide-lite", "voltrix-hide-lite"]);
        app.SearchKeywords = ["hide-lite", "lite", "code", "editor", "text"];
        return app;
    }

    private static DesktopApp CreateAriasphereApp()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("VOLTRIX_AFX_APP"),
            Path.Combine(AppContext.BaseDirectory, "afx", "VoltAfx"),
            Path.Combine(AppContext.BaseDirectory, "VoltAfx"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Ariasphere/bin/Release/net8.0/VoltAfx"))
        };
        var executable = candidates.FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && File.Exists(path)) ?? "/usr/lib/voltrix/afx/VoltAfx";
        var app = new DesktopApp("voltrix-ariasphere.desktop", "", "Ariasphere", QuoteShellArgument(executable),
            ["AudioVideo", "Audio"], "AudioVideo", "Real-time audio enhancement and graphic equalizer", "♪", LoadAppIcon("ariasphere"));
        app.SetRuntimeAliases(["VoltAfx", "voltafx", "voltrix-ariasphere", "Ariasphere", "Ariasphere Audio FX"]);
        app.SearchKeywords = ["afx", "ariasphere", "fxsound", "eq", "equalizer", "audio", "bass", "clarity"];
        return app;
    }

    private async void SystemPanelButton_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (sender is not Button { Tag: string kind }) return;
        await OpenQuickPanelAsync(kind);
    }

    private async Task OpenQuickPanelAsync(string kind)
    {
        _quickPanelHideTimer.Stop();
        _ = HidePowerOverlayAsync();
        if (_quickPanelKind == kind && SystemQuickPanel.IsVisible)
            return;

        _quickPanelRefreshGeneration++;
        _quickPanelKind = kind;
        _wifiReturnToWireless = false;
        WiFiLoginPanel.IsVisible = false;
        WiFiPassword.Text = "";
        _shiftActionButtonUpdates.Clear();
        if (kind == "hardware") StartFanMotion();
        else StopFanMotion();
        var hardwarePanelWidth = Math.Min(QuickPanelDefaultWidth,
            Math.Max(180, (DesktopRoot.Bounds.Width - 60 - 48 - 16) / 2));
        SystemQuickPanel.Width = kind == "hardware" ? hardwarePanelWidth : QuickPanelDefaultWidth;
        NetworkButton.Classes.Set("selected", kind == "wifi");
        BluetoothButton.Classes.Set("selected", kind == "bluetooth");
        BatteryButton.Classes.Set("selected", kind == "battery");
        MonitorsButton.Classes.Set("selected", kind == "monitors");
        AudioButton.Classes.Set("selected", kind == "audio");
        HardwareButton.Classes.Set("selected", kind == "hardware");
        SettingsButton.Classes.Set("selected", kind == "settings");
        PowerButton.Classes.Set("selected", kind == "power");
        QuickPanelTitle.Text = kind switch { "wifi" => "Wireless", "bluetooth" => "Bluetooth", "monitors" => "Project", "audio" => "Audio", "hardware" => "Fans & cooling", "settings" => "Quick Settings", "power" => "Power", _ => "Battery" };
        QuickPanelToggle.IsVisible = kind is "wifi" or "bluetooth";
        QuickPanelFooter.IsVisible = kind is not ("audio" or "power");
        QuickPanelToggle.IsChecked = null;
        var (footerIcon, footerText) = kind switch
        {
            "wifi" => ("Assets/icons/xoeris_search.svg", "Rescan networks"),
            "bluetooth" => ("Assets/icons/xoeris_search.svg", "Rescan devices"),
            "monitors" => ("Assets/icons/xoeris_refresh.svg", "Refresh displays"),
            "hardware" => ("Assets/icons/xoeris_refresh.svg", "Refresh hardware"),
            "settings" => ("Assets/icons/xoeris_settings.svg", "Open Voltrix Settings"),
            "audio" or "power" => ("", ""),
            _ => ("Assets/icons/xoeris_settings.svg", "Power settings")
        };
        if (string.IsNullOrEmpty(footerText))
        {
            QuickPanelFooter.Content = "";
        }
        else
        {
            var footerRow = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            };
            footerRow.Children.Add(new SvgIcon
            {
                Source = footerIcon,
                Width = 14,
                Height = 14,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            footerRow.Children.Add(new TextBlock
            {
                Text = footerText,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            QuickPanelFooter.Content = footerRow;
        }
        QuickPanelState.Text = "Loading…";
        QuickPanelSummary.Text = "";
        QuickPanelItems.Children.Clear();
        _quickPanelRowsSignature = "";
        SetQuickPanelHeight();
        QuickPanelScrollViewer.Offset = new Vector(0, 0);
        // Keep the flyout aligned to the rail with the shared panel gutter.
        SystemQuickPanel.Margin = new Thickness(76, 16, 0, 0);
        SystemQuickPanel.VerticalAlignment = kind is "hardware" or "audio" or "settings" or "power"
            ? Avalonia.Layout.VerticalAlignment.Bottom
            : Avalonia.Layout.VerticalAlignment.Top;
        // Bottom-anchored flyouts keep the flipped gold edge; the upper ones start bright at the top.
        SystemQuickPanel.GoldGradientBorderVerticalMirror = SystemQuickPanel.VerticalAlignment == Avalonia.Layout.VerticalAlignment.Bottom;
        SystemQuickPanel.InvalidateVisual();
        SystemQuickPanel.Margin = kind == "hardware"
            ? new Thickness(76 + hardwarePanelWidth + 16, 0, 0, 16)
            : kind is "audio" or "settings" or "power"
                ? new Thickness(76, 0, 0, 16)
            : new Thickness(76, 16, 0, 0);
        var quickAnchor = GetQuickPanelAnchor(kind);
        if (kind == "hardware")
        {
            PerformanceQuickPanel.Width = hardwarePanelWidth;
            PerformanceQuickPanel.Height = SystemQuickPanel.Height;
            PerformanceQuickPanel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            PerformanceQuickPanel.Margin = new Thickness(76, 0, 0, 16);
            MorphAnimator.MorphOpen(HardwareButton, PerformanceQuickPanel, DesktopRoot);
            _ = Task.Run(async () =>
            {
                await Task.Delay(50);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_quickPanelKind == "hardware")
                        MorphAnimator.MorphOpen(HardwareButton, SystemQuickPanel, DesktopRoot);
                });
            });
        }
        else
        {
            MorphAnimator.MorphOpen(quickAnchor, SystemQuickPanel, DesktopRoot);
            MorphAnimator.Cancel(PerformanceQuickPanel);
            PerformanceQuickPanel.IsVisible = false;
        }
        await RefreshQuickPanelAsync();
        // Discovery runs only when requested through the Rescan action.

    }

    private Control GetQuickPanelAnchor(string? kind) => kind switch
    {
        "wifi" => NetworkButton,
        "bluetooth" => BluetoothButton,
        "battery" => BatteryButton,
        "monitors" => MonitorsButton,
        "audio" => AudioButton,
        "hardware" => HardwareButton,
        "settings" => SettingsButton,
        "power" => PowerButton,
        _ => NetworkButton
    };

    private async void CloseQuickPanel()
    {
        if (CaptureUiFrozen) return;
        _quickPanelHideTimer.Stop();
        _quickPanelRefreshGeneration++;
        var closingAnchor = GetQuickPanelAnchor(_quickPanelKind);
        var closingHardwarePanels = SystemQuickPanel.IsVisible && PerformanceQuickPanel.IsVisible;
        _quickPanelKind = null;
        _wifiReturnToWireless = false;
        WiFiLoginPanel.IsVisible = false;
        WiFiPassword.Text = "";
        StopFanMotion();
        NetworkButton.Classes.Set("selected", false);
        BluetoothButton.Classes.Set("selected", false);
        BatteryButton.Classes.Set("selected", false);
        MonitorsButton.Classes.Set("selected", false);
        AudioButton.Classes.Set("selected", false);
        HardwareButton.Classes.Set("selected", false);
        _performanceValues.Clear();
        if (closingHardwarePanels)
        {
            MorphAnimator.MorphClose(PerformanceQuickPanel, closingAnchor, DesktopRoot);
            await Task.Delay(50);
            if (_quickPanelKind is not null)
                return;
            if (SystemQuickPanel.IsVisible)
                MorphAnimator.MorphClose(SystemQuickPanel, closingAnchor, DesktopRoot);
        }
        else
        {
            if (PerformanceQuickPanel.IsVisible)
                MorphAnimator.MorphClose(PerformanceQuickPanel, closingAnchor, DesktopRoot);
            if (SystemQuickPanel.IsVisible)
                MorphAnimator.MorphClose(SystemQuickPanel, closingAnchor, DesktopRoot);
        }
    }

    private void QuickPanel_PointerEntered(object? sender, PointerEventArgs e)
    {
        _quickPanelHideTimer.Stop();
        if (ReferenceEquals(sender, SystemQuickPanel)) _wifiReturnToWireless = false;
    }
    private void QuickPanel_PointerExited(object? sender, PointerEventArgs e) => _quickPanelHideTimer.Start();

    private async Task RefreshQuickPanelAsync()
    {
        if (_quickPanelKind == "bluetooth" && _bluetoothPairingRunning) return;
        if (_quickPanelKind is not { } kind) return;
        var generation = ++_quickPanelRefreshGeneration;
        bool IsCurrent() => generation == _quickPanelRefreshGeneration && _quickPanelKind == kind;

        if (kind == "power")
        {
            QuickPanelState.Text = "System Power";
            QuickPanelSummary.Text = "Choose an action";
            QuickPanelItems.Children.Clear();
            var shutdownBtn = new Button
            {
                Content = "Shutdown",
                Classes = { "quick-panel-item" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(14, 12),
                Margin = new Thickness(0, 4),
            };
            shutdownBtn.Click += (_, _) => _ = RunCommandAsync("systemctl", "poweroff");
            var restartBtn = new Button
            {
                Content = "Restart",
                Classes = { "quick-panel-item" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(14, 12),
                Margin = new Thickness(0, 4),
            };
            restartBtn.Click += (_, _) => _ = RunCommandAsync("systemctl", "reboot");
            QuickPanelItems.Children.Add(shutdownBtn);
            QuickPanelItems.Children.Add(restartBtn);
            return;
        }
        if (kind == "settings")
        {
            RenderQuickSettingsPanel();
            return;
        }
        if (kind == "wifi")
        {
            var radio = (await RunCommandAsync("nmcli", "radio", "wifi")).Trim();
            if (!IsCurrent()) return;
            var active = radio.Equals("enabled", StringComparison.OrdinalIgnoreCase);
            QuickPanelToggle.IsChecked = active;
            QuickPanelState.Text = active ? "Enabled" : "Disabled";
            var output = active ? await RunCommandAsync("nmcli", "-t", "-f", "IN-USE,SSID,SECURITY,SIGNAL", "dev", "wifi", "list", "--rescan", "no") : "";
            if (!IsCurrent()) return;
            UpdateWifiIconFromNetworks(active, output, signalFieldIndex: 3);
            var networks = output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => Regex.Split(line, @"(?<!\\):").Select(part => part.Replace(@"\:", ":")).ToArray())
                .Where(fields => fields.Length >= 4 && !string.IsNullOrWhiteSpace(fields[1]))
                .GroupBy(fields => fields[1], StringComparer.Ordinal)
                .Select(group => group.OrderByDescending(fields => fields[0] == "*")
                    .ThenByDescending(fields => int.TryParse(fields[3], out var level) ? level : 0).First())
                .OrderByDescending(fields => fields[0] == "*")
                .ThenByDescending(fields => int.TryParse(fields[3], out var level) ? level : 0)
                .Take(24).ToArray();
            QuickPanelSummary.Text = $"{networks.Length} networks available";
            var wifiAutoconnect = await GetWiFiAutoconnectMapAsync();
            if (!IsCurrent()) return;
            var signature = "wifi:" + string.Join("|", networks.Select(fields => string.Join("\t", fields)))
                            + ":" + string.Join(",", wifiAutoconnect.Select(kv => $"{kv.Key}={kv.Value}"));
            if (signature == _quickPanelRowsSignature) return;
            _quickPanelRowsSignature = signature;
            _shiftActionButtonUpdates.Clear();
            QuickPanelItems.Children.Clear();
            foreach (var fields in networks)
            {
                var selected = fields.ElementAtOrDefault(0) == "*";
                var ssid = fields.ElementAtOrDefault(1);
                if (string.IsNullOrWhiteSpace(ssid)) continue;
                var secured = !string.IsNullOrWhiteSpace(fields.ElementAtOrDefault(2));
                var signal = int.TryParse(fields.ElementAtOrDefault(3), out var signalPercent) ? signalPercent : 0;
                var hasSaved = wifiAutoconnect.TryGetValue(ssid, out var autoOn);
                var displayLabel = hasSaved ? $"{ssid}  · {(autoOn ? "Auto" : "Manual")}" : ssid;
                Func<Task>? ctrlShiftWifi = hasSaved ? async () =>
                {
                    var next = !autoOn;
                    foreach (var uuid in await FindWiFiProfilesAsync(ssid))
                        await RunCommandAsync("nmcli", "connection", "modify", "uuid", uuid, "connection.autoconnect", next ? "yes" : "no");
                    if (!IsCurrent()) return;
                    QuickPanelState.Text = $"{ssid}: Auto-connect {(next ? "enabled" : "disabled")}";
                    await RefreshQuickPanelAsync();
                } : null;
                AddQuickActionItem(displayLabel, selected ? "Disconnect" : "Connect", async () =>
                {
                    if (selected)
                    {
                        var devices = await RunCommandAsync("nmcli", "-t", "-f", "DEVICE,TYPE,STATE", "device", "status");
                        if (!IsCurrent()) return;
                        var wifiDevice = devices.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                            .Select(line => line.Split(':'))
                            .FirstOrDefault(parts => parts.ElementAtOrDefault(1) == "wifi" && parts.ElementAtOrDefault(2)?.StartsWith("connected", StringComparison.OrdinalIgnoreCase) == true)
                            ?.ElementAtOrDefault(0);
                        if (!string.IsNullOrWhiteSpace(wifiDevice))
                            await RunCommandAsync("nmcli", "device", "disconnect", wifiDevice);
                        if (!IsCurrent()) return;
                        await RefreshQuickPanelAsync();
                        return;
                    }

                    // A network used before reconnects with its saved password; only ask when there is none (or it is wrong).
                    if (await TryConnectSavedWiFiAsync(ssid))
                    {
                        if (IsCurrent()) await RefreshQuickPanelAsync();
                        return;
                    }
                    ShowWiFiLogin(ssid, fields[2]);
                }, async () =>
                {
                    foreach (var uuid in await FindWiFiProfilesAsync(ssid))
                        await RunCommandAsync("nmcli", "connection", "delete", "uuid", uuid);
                    if (IsCurrent()) await RefreshQuickPanelAsync();
                }, "Shift-click: forget · Ctrl+Shift-click: toggle auto-connect", WifiSignalIconSource(signal),
                    secured ? "Assets/quick-settings/xoeris_wifi_secure.svg" : null,
                    shiftActionLabel: "Unpair + Disconnect",
                    ctrlShiftAction: ctrlShiftWifi,
                    ctrlShiftActionLabel: hasSaved ? (autoOn ? "Disable Auto-Connect" : "Enable Auto-Connect") : null);
            }
            SetQuickPanelHeight();
        }
        else if (kind == "bluetooth")
        {
            var power = (await RunCommandAsync("bluetoothctl", "show"));
            if (!IsCurrent()) return;
            var enabled = power.Contains("Powered: yes", StringComparison.OrdinalIgnoreCase);
            QuickPanelToggle.IsChecked = enabled;
            if (enabled)
            {
                QuickPanelState.Text = "Enabled";
            }
            else
            {
                var radioBlock = await RunCommandAsync("rfkill", "list", "bluetooth");
                if (!IsCurrent()) return;
                QuickPanelState.Text = radioBlock.Contains("Hard blocked: yes", StringComparison.OrdinalIgnoreCase)
                    ? "Blocked by hardware switch"
                    : radioBlock.Contains("Soft blocked: yes", StringComparison.OrdinalIgnoreCase)
                        ? "Blocked"
                        : "Disabled";
            }
            var pairedOutput = await RunCommandAsync("bluetoothctl", "devices", "Paired");
            if (!IsCurrent()) return;
            var deviceNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in pairedOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', 3);
                if (parts.Length >= 3) deviceNames[parts[1]] = parts[2];
            }
            var discoveredOutput = await RunCommandAsync("bluetoothctl", "devices");
            if (!IsCurrent()) return;
            foreach (var line in discoveredOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = line.Split(' ', 3);
                if (parts.Length >= 3 && (deviceNames.ContainsKey(parts[1]) || _nearbyBluetoothAddresses.Contains(parts[1])))
                    deviceNames[parts[1]] = parts[2];
            }
            var connected = await RunCommandAsync("bluetoothctl", "devices", "Connected");
            if (!IsCurrent()) return;
            await UpdateBluetoothIndicatorAsync(connected);
            if (!IsCurrent()) return;
            var pairedAddresses = pairedOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', 3))
                .Where(parts => parts.Length >= 3)
                .Select(parts => parts[1])
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var availableCount = deviceNames.Keys.Count(address => !pairedAddresses.Contains(address));
            var connectedCount = connected.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
            QuickPanelSummary.Text = $"{pairedAddresses.Count} paired, {availableCount} available ({connectedCount} connected)";
            var btTrusted = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var addr in pairedAddresses)
            {
                var info = await RunCommandAsync("bluetoothctl", "info", addr);
                btTrusted[addr] = info.Contains("Trusted: yes", StringComparison.OrdinalIgnoreCase);
            }
            if (!IsCurrent()) return;
            var signature = "bluetooth:" + enabled + ":" + string.Join("|", deviceNames.Select(item =>
                $"{item.Key}:{item.Value}:{pairedAddresses.Contains(item.Key)}:{connected.Contains(item.Key, StringComparison.OrdinalIgnoreCase)}:{btTrusted.GetValueOrDefault(item.Key)}"));
            if (signature == _quickPanelRowsSignature) return;
            _quickPanelRowsSignature = signature;
            _shiftActionButtonUpdates.Clear();
            QuickPanelItems.Children.Clear();
            foreach (var (address, name) in deviceNames)
            {
                var isPaired = pairedAddresses.Contains(address);
                var isConnected = connected.Contains(address, StringComparison.OrdinalIgnoreCase);
                var isAuto = btTrusted.GetValueOrDefault(address);
                Func<Task>? shiftAction = isPaired ? async () =>
                {
                    await RunCommandAsync("bluetoothctl", "remove", address);
                    if (IsCurrent()) await RefreshQuickPanelAsync();
                } : null;
                Func<Task>? ctrlShiftBt = isPaired ? async () =>
                {
                    var next = !isAuto;
                    await RunCommandAsync("bluetoothctl", next ? "trust" : "untrust", address);
                    if (!IsCurrent()) return;
                    QuickPanelState.Text = $"{name}: Auto-connect {(next ? "enabled" : "disabled")}";
                    await RefreshQuickPanelAsync();
                } : null;
                AddQuickActionItem($"{name}{(isPaired ? $"  · {(isAuto ? "Auto" : "Manual")}" : "   · Available")}",
                    isConnected ? "Disconnect" : isPaired ? "Connect" : "Pair", async () =>
                {
                    if (!isPaired)
                    {
                        QuickPanelState.Text = $"Pairing with {name}…";
                        await RunCommandAsync("bluetoothctl", "pairable", "on");
                        var pairing = await PairBluetoothDeviceAsync(address);
                        if (!IsCurrent()) return;
                        if (!pairing.Success)
                        {
                            QuickPanelState.Text = "Pairing failed";
                            var detail = pairing.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                                .Select(line => line.Trim())
                                .LastOrDefault(line => line.Contains("fail", StringComparison.OrdinalIgnoreCase)
                                    || line.Contains("error", StringComparison.OrdinalIgnoreCase));
                            QuickPanelSummary.Text = string.IsNullOrWhiteSpace(detail)
                                ? "Put the device in pairing mode, then rescan and retry."
                                : detail;
                            return;
                        }
                        await RunCommandAsync("bluetoothctl", "trust", address);
                        await RunCommandAsync("vlt.hardware", "bluetooth-connect", address);
                    }
                    else
                    {
                        if (isConnected) await RunCommandAsync("bluetoothctl", "disconnect", address);
                        else await RunCommandAsync("vlt.hardware", "bluetooth-connect", address);
                    }
                    if (!IsCurrent()) return;
                    await RefreshQuickPanelAsync();
                }, shiftAction, isPaired ? "Shift-click: forget · Ctrl+Shift-click: toggle auto-connect" : null,
                    "avares://VoltDsk/Assets/quick-settings/xoeris_bluetooth.svg",
                    shiftActionLabel: isPaired ? "Unpair + Disconnect" : null,
                    ctrlShiftAction: ctrlShiftBt,
                    ctrlShiftActionLabel: isPaired ? (isAuto ? "Disable Auto-Connect" : "Enable Auto-Connect") : null);
            }
            SetQuickPanelHeight();
        }
        else if (kind == "monitors")
        {
            var output = await RunCommandAsync("vlt.hardware", "display-outputs");
            if (!IsCurrent()) return;
            var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var current = lines.FirstOrDefault() ?? "extend";
            var displays = lines.Skip(1).Select(line => line.Split('\t')).Where(fields => fields.Length >= 2).ToArray();
            QuickPanelState.Text = displays.Length > 1 ? $"{displays.Length} displays detected" : "One display detected";
            QuickPanelSummary.Text = displays.Length == 0 ? "Output information unavailable" :
                string.Join("  ·  ", displays.Select((fields, index) => $"{index + 1}: {fields[0]} ({fields[1]}×)"));
            QuickPanelItems.Children.Clear();
            if (displays.Length > 1)
            {
                foreach (var (mode, title) in new[] { ("first", "First screen only"), ("duplicate", "Duplicate"), ("extend", "Extend"), ("second", "Second screen only") })
                {
                    AddQuickActionItem(title, current == mode ? "Selected" : "Select", async () =>
                    {
                        var result = await RunCommandAsync("vlt.hardware", "display-project", mode);
                        if (!IsCurrent()) return;
                        if (string.IsNullOrWhiteSpace(result)) QuickPanelState.Text = "Could not change display mode";
                        else await RefreshQuickPanelAsync();
                    });
                }
            }
            SetQuickPanelHeight();
        }
        else if (kind == "audio")
        {
            await RefreshAudioPanelAsync(IsCurrent);
        }
        else if (kind == "hardware")
        {
            RefreshFanPanel(IsCurrent);
            BuildPerformancePanel();
            RefreshPerformanceMetrics();
        }
        else
        {
            QuickPanelItems.Children.Clear();
            var batteryPath = Directory.Exists("/sys/class/power_supply")
                ? Directory.GetDirectories("/sys/class/power_supply").FirstOrDefault(path => File.Exists(Path.Combine(path, "capacity")))
                : null;
            var capacity = batteryPath is not null ? SafeRead(Path.Combine(batteryPath, "capacity")) : null;
            var status = batteryPath is not null ? SafeRead(Path.Combine(batteryPath, "status")) : null;
            UpdateBatteryIcon(batteryPath, capacity, status);
            var rawProfile = SafeRead("/sys/firmware/acpi/platform_profile")?.Trim();
            var ppdProfile = (await RunCommandAsync("powerprofilesctl", "get")).Trim();
            var profile = rawProfile == "max-power" || _zenithActive || File.Exists("/run/voltrix-zenith-active") ? "extreme"
                : rawProfile == "custom" ? "custom" : ppdProfile;
            if (!IsCurrent()) return;
            QuickPanelToggle.IsVisible = false;
            QuickPanelState.Text = capacity is null ? "No battery detected" : $"Remaining: {capacity}%";
            QuickPanelSummary.Text = status == "Full" ? "Fully charged!" : status ?? "Power status unavailable";
            AddQuickActionItem("Power Saver", profile == "power-saver" ? "Selected" : "Select", async () => { await SetPowerProfileAsync("power-saver", rawProfile); if (IsCurrent()) await RefreshQuickPanelAsync(); }, iconSource: "Assets/quick-settings/xoeris_power_saver.svg");
            AddQuickActionItem("Balanced", profile == "balanced" ? "Selected" : "Select", async () => { await SetPowerProfileAsync("balanced", rawProfile); if (IsCurrent()) await RefreshQuickPanelAsync(); }, iconSource: "Assets/quick-settings/xoeris_power_balance.svg");
            AddQuickActionItem("Performance", profile == "performance" ? "Selected" : "Select", async () => { await SetPowerProfileAsync("performance", rawProfile); if (IsCurrent()) await RefreshQuickPanelAsync(); }, iconSource: "Assets/quick-settings/xoeris_power_performance.svg");
            // Extreme is Voltrix's zenith mode: firmware max-power when offered, otherwise performance + max CPU governor/turbo.
            AddQuickActionItem("Extreme", profile == "extreme" ? "Selected" : "Select", async () => { await SetPowerProfileAsync("extreme", rawProfile); if (IsCurrent()) await RefreshQuickPanelAsync(); }, iconSource: "Assets/quick-settings/xoeris_power_extreme.svg");
            if (HasCustomPowerProfile())
                AddQuickActionItem("Custom", profile == "custom" ? "Selected" : "Select", async () => { await SetPowerProfileAsync("custom", rawProfile); if (IsCurrent()) await RefreshQuickPanelAsync(); }, iconSource: "Assets/quick-settings/xoeris_power.svg");
            SetQuickPanelHeight();
        }
    }

    private void RefreshFanPanel(Func<bool> isCurrent)
    {
        if (!isCurrent()) return;
        QuickPanelToggle.IsVisible = false;
        QuickPanelItems.Children.Clear();
        _fanReadouts.Clear();
        _tempReadouts.Clear();

        var fans = new List<FanDevice>();
        try
        {
            var hwmons = Directory.EnumerateDirectories("/sys/class/hwmon").ToList();
            // legion_laptop (legion_hwmon) and the kernel's lenovo_wmi_other both report the same
            // two Legion fans; show them once, from legion_hwmon.
            var hasLegionHwmon = hwmons.Any(h => SafeRead(Path.Combine(h, "name"))?.Trim() == "legion_hwmon");
            foreach (var hwmon in hwmons)
            {
                var controller = SafeRead(Path.Combine(hwmon, "name"))?.Trim() ?? Path.GetFileName(hwmon);
                if (hasLegionHwmon && controller == "lenovo_wmi_other") continue;
                foreach (var inputPath in Directory.EnumerateFiles(hwmon, "fan*_input"))
                {
                    var match = Regex.Match(Path.GetFileName(inputPath), @"^fan(\d+)_input$");
                    if (!match.Success) continue;
                    var number = match.Groups[1].Value;
                    var label = SafeRead(Path.Combine(hwmon, $"fan{number}_label"));
                    if (string.IsNullOrWhiteSpace(label) && (controller.Contains("lenovo", StringComparison.OrdinalIgnoreCase) || controller.Contains("legion", StringComparison.OrdinalIgnoreCase)))
                        label = number == "1" ? "CPU Fan" : number == "2" ? "GPU Fan" : $"Fan {number}";
                    var pwmPath = Path.Combine(hwmon, $"pwm{number}");
                    var enablePath = Path.Combine(hwmon, $"pwm{number}_enable");
                    var writable = File.Exists(pwmPath) && File.Exists(enablePath) && CanOpenForWrite(pwmPath) && CanOpenForWrite(enablePath);
                    var rpm = int.TryParse(SafeRead(inputPath), NumberStyles.Integer, CultureInfo.InvariantCulture, out var speed) ? Math.Max(0, speed) : 0;
                    fans.Add(new FanDevice(label ?? $"Fan {number}", controller, inputPath,
                        File.Exists(pwmPath) ? pwmPath : null, File.Exists(enablePath) ? enablePath : null, writable, rpm));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        var temps = ReadTemperatureSensors();
        QuickPanelState.Text = fans.Count == 0
            ? "No fan speed sensors detected"
            : $"{fans.Count} fan sensor{(fans.Count == 1 ? "" : "s")} detected";
        QuickPanelSummary.Text = fans.Count == 0
            ? GetFanUnavailableSummary()
            : fans.Count(fan => fan.CanControl) > 0
                ? "Live fan speed · controls available for compatible hardware"
                : "Live fan speed · read-only hardware interface";

        if (fans.Count == 0)
            AddFanInfoCard("Fan telemetry is unavailable", GetFanUnavailableDetails(), animate: false);

        foreach (var fan in fans)
            AddFanCard(fan);
        foreach (var temp in temps)
            AddTemperatureCard(temp);
        // Proprietary NVIDIA exposes no hwmon temperature: read it through nvidia-smi instead.
        if (!temps.Any(t => t.Name.StartsWith("GPU", StringComparison.Ordinal)) && NvidiaSmiPresent())
        {
            AddTemperatureCard(new TempDevice("GPU · NVIDIA", "nvidia-smi", "", double.NaN));
            RequestNvidiaTemperature();
        }

        SetQuickPanelHeight();
    }

    private static bool HasExtremePowerProfile()
    {
        var choices = SafeRead("/sys/firmware/acpi/platform_profile_choices");
        return choices is not null && choices.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("max-power");
    }

    private static bool HasCustomPowerProfile()
    {
        var choices = SafeRead("/sys/firmware/acpi/platform_profile_choices");
        return choices is not null && choices.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Contains("custom");
    }

    private async Task<string> SetPowerProfileAsync(string profile, string? currentRawProfile)
    {
        string result;
        if (profile == "custom")
        {
            if (currentRawProfile == "max-power" || _zenithActive || File.Exists("/run/voltrix-zenith-active"))
                await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "off", "balanced");
            result = await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "profile", "custom");
        }
        else if (profile == "extreme")
        {
            result = await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "on");
        }
        else if (currentRawProfile == "max-power" || _zenithActive || File.Exists("/run/voltrix-zenith-active"))
        {
            result = await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "off", profile);
            await RunCommandAsync("powerprofilesctl", "set", profile);
        }
        else
        {
            // power-profiles-daemon never sees firmware "custom" and still reports the old profile, so
            // "powerprofilesctl set balanced" from Custom is a no-op; set the firmware profile directly first.
            if (currentRawProfile == "custom")
                await RunCommandAsync("sudo", "-n", "/usr/local/bin/vlt.power", "profile", profile);
            result = await RunCommandAsync("powerprofilesctl", "set", profile);
        }
        SyncZenithStateFromSystem();
        return result;
    }

    private static string GetFanUnavailableSummary()
    {
        if (!OperatingSystem.IsLinux())
            return "The operating system did not provide a readable fan RPM sensor.";

        if (HasYogafanLoaded())
            return "The yogafan driver is loaded, but it did not register an RPM sensor for this laptop.";

        return "Linux has not exposed a readable fan RPM sensor for this device.";
    }

    private static string GetFanUnavailableDetails()
    {
        if (!OperatingSystem.IsLinux())
            return "No readable fan RPM interface was found. Fan controls stay hidden until the operating system exposes a compatible sensor.";

        if (HasYogafanLoaded())
            return "The yogafan driver is loaded, but no fan*_input reading is available in /sys/class/hwmon. Voltrix cannot display RPM or safely control the fans without a kernel-provided interface.";

        return "No standard Linux hwmon fan RPM sensor was found. Voltrix cannot display RPM or safely control the fans until a compatible kernel interface is exposed.";
    }

    private static bool HasYogafanLoaded()
    {
        try
        {
            return File.ReadLines("/proc/modules").Any(line =>
                line.StartsWith("yogafan ", StringComparison.Ordinal));
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private void BuildPerformancePanel()
    {
        PerformanceMetrics.Children.Clear();
        _performanceValues.Clear();
        _performanceHardwareNames.Clear();
        var generation = ++_performancePanelGeneration;
        foreach (var (key, title) in new[]
        {
            ("cpu", "CPU"), ("gpu", "GPU"), ("ram", "Memory"),
            ("network", "Network"), ("disk", "Disk"), ("storage", "Storage")
        })
        {
            var value = new MarqueeTextBlock
            {
                Text = "—",
                FontSize = 13.3875,
                FontWeight = Avalonia.Media.FontWeight.SemiBold,
                Foreground = Voltrix.Shared.AccentTheme.Solid(),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            };
            var hardwareName = new MarqueeTextBlock
            {
                Text = "Detecting hardware…",
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.Parse("#A9A9B7")),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom,
                TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis
            };
            var card = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#331A1A20")),
                BorderBrush = new SolidColorBrush(Color.Parse("#334C4854")),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(4),
                Child = new Grid
                {
                    RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                    Children =
                    {
                        new MarqueeTextBlock { Text = title, FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#A9A9B7")) },
                        value,
                        hardwareName
                    }
                }
            };
            Grid.SetRow(value, 1);
            Grid.SetRow(hardwareName, 2);
            PerformanceMetrics.Children.Add(card);
            _performanceValues[key] = value;
            _performanceHardwareNames[key] = hardwareName;
        }
        _ = Task.Run(() => new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["cpu"] = GetPerformanceHardwareName("cpu"),
            ["gpu"] = GetPerformanceHardwareName("gpu"),
            ["ram"] = GetPerformanceHardwareName("ram"),
            ["network"] = GetPerformanceHardwareName("network"),
            ["disk"] = GetPerformanceHardwareName("disk")
        }).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _performancePanelGeneration) return;
                foreach (var (key, name) in task.Result)
                    if (_performanceHardwareNames.TryGetValue(key, out var label)) label.Text = name;
            });
        }, TaskScheduler.Default);
    }

    private void RefreshPerformanceMetrics()
    {
        if (_performanceValues.Count == 0) return;

        var cpu = ReadCpuCounters();
        var cpuText = "—";
        if (cpu is { } currentCpu)
        {
            if (_previousPerformanceCpu is { } previousCpu)
            {
                var total = currentCpu.Total - previousCpu.Total;
                var idle = currentCpu.Idle - previousCpu.Idle;
                if (total > 0) cpuText = $"{Math.Clamp(100d * (total - idle) / total, 0, 100):0}%";
            }
            _previousPerformanceCpu = currentCpu;
        }
        SetPerformanceValue("cpu", cpuText);

        var gpu = Directory.Exists("/sys/class/drm")
            ? Directory.EnumerateDirectories("/sys/class/drm", "card*")
                .Select(path => SafeRead(Path.Combine(path, "device/gpu_busy_percent")))
                .FirstOrDefault(text => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            : null;
        if (gpu is null)
        {
            RequestNvidiaGpuTelemetry();
            gpu = _nvidiaGpuUtilization;
        }
        SetPerformanceValue("gpu", gpu is not null ? $"{gpu}%" : "Unavailable");

        var memTotal = ReadProcValue("MemTotal:");
        var memAvailable = ReadProcValue("MemAvailable:");
        SetPerformanceValue("ram", memTotal > 0 && memAvailable >= 0
            ? $"{100d * (memTotal - memAvailable) / memTotal:0}%"
            : "Unavailable");

        var network = ReadNetworkCounters();
        var networkRate = RateBetween(_previousNetworkCounters, network);
        _previousNetworkCounters = network;
        SetPerformanceValue("network", networkRate is { } net
            ? $"↓ {FormatRate(net.Receive)}\n↑ {FormatRate(net.Transmit)}"
            : "Measuring…");

        RefreshStorageUsage();

        var disk = ReadDiskCounters();
        var diskRate = RateBetween(_previousDiskCounters, disk);
        _previousDiskCounters = disk;
        SetPerformanceValue("disk", diskRate is { } io
            ? $"↓ {FormatRate(io.Receive)}\n↑ {FormatRate(io.Transmit)}"
            : "Measuring…");
    }

    /// <summary>
    /// The Storage card: how full the disk Voltrix runs from is (the root filesystem, like `df /`): the percentage as the value
    /// and "used of total" underneath.
    /// </summary>
    private void RefreshStorageUsage()
    {
        try
        {
            var root = new DriveInfo("/");
            var total = root.TotalSize;
            var used = total - root.TotalFreeSpace;
            var usable = used + root.AvailableFreeSpace;   // df's Use%: the space reserved for root is not counted as free
            SetPerformanceValue("storage", usable > 0 ? $"{100d * used / usable:0}%" : "Unavailable");
            if (_performanceHardwareNames.TryGetValue("storage", out var label))
                label.Text = $"{FormatStorage(used)} of {FormatStorage(total)} used";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetPerformanceValue("storage", "Unavailable");
        }
    }

    private static string FormatStorage(long bytes)
    {
        var gigabytes = bytes / 1024d / 1024 / 1024;
        return gigabytes >= 1000 ? $"{gigabytes / 1024:0.0} TB" : gigabytes >= 100 ? $"{gigabytes:0} GB" : $"{gigabytes:0.#} GB";
    }

    private void SetPerformanceValue(string key, string text)
    {
        if (_performanceValues.TryGetValue(key, out var value)) value.Text = text;
    }

    private static string GetPerformanceHardwareName(string key) => key switch
    {
        "cpu" => RunPerformanceCommand("lscpu", "-J") is { } cpuJson
            ? TryReadCpuModel(cpuJson) ?? "Processor"
            : "Processor",
        "gpu" => ReadNvidiaQuery("name") ?? ReadDrmGpuName() ?? "Graphics processor",
        "ram" => ReadProcValue("MemTotal:") is var memoryKb && memoryKb > 0
            ? $"Memory · {memoryKb / 1024d / 1024:0.#} GB"
            : "Memory",
        "network" => ReadNetworkHardwareName(),
        "disk" => ReadDiskHardwareName(),
        _ => ""
    };

    private void RequestNvidiaGpuTelemetry()
    {
        var now = DateTime.UtcNow;
        if (_nvidiaGpuPollPending || now - _lastNvidiaGpuPollUtc < TimeSpan.FromSeconds(1)) return;
        _nvidiaGpuPollPending = true;
        _lastNvidiaGpuPollUtc = now;
        _ = Task.Run(() => ReadNvidiaQuery("utilization.gpu")).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _nvidiaGpuPollPending = false;
                if (task.IsCompletedSuccessfully && task.Result is { } utilization)
                {
                    _nvidiaGpuUtilization = utilization;
                    if (_quickPanelKind == "hardware" && _performanceValues.Count > 0)
                        SetPerformanceValue("gpu", $"{utilization}%");
                }
            });
        }, TaskScheduler.Default);
    }

    private static string? ReadNvidiaQuery(string field)
    {
        var result = RunPerformanceCommand("nvidia-smi", $"--query-gpu={field}", "--format=csv,noheader,nounits");
        return result?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
    }

    private static string? ReadDrmGpuName()
    {
        var pciLines = RunPerformanceCommand("lspci", "-nn")?.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Where(line => line.Contains("VGA compatible controller", StringComparison.OrdinalIgnoreCase)
                || line.Contains("3D controller", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Display controller", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (pciLines is { Count: > 0 })
        {
            // Prefer discrete NVIDIA/AMD GPUs over integrated Intel graphics on hybrid laptops.
            var preferred = pciLines.FirstOrDefault(l => l.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) || l.Contains("[10de:", StringComparison.OrdinalIgnoreCase))
                ?? pciLines.FirstOrDefault(l => l.Contains("AMD", StringComparison.OrdinalIgnoreCase) || l.Contains("[1002:", StringComparison.OrdinalIgnoreCase))
                ?? pciLines[0];
            var separator = preferred.IndexOf(": ", StringComparison.Ordinal);
            if (separator >= 0 && separator + 2 < preferred.Length)
                return preferred[(separator + 2)..].Trim();
        }
        var cards = Directory.Exists("/sys/class/drm")
            ? Directory.EnumerateDirectories("/sys/class/drm", "card*")
                .Where(path => !Path.GetFileName(path).Contains('-', StringComparison.Ordinal))
                .Select(card => (Vendor: SafeRead(Path.Combine(card, "device/vendor")), Device: SafeRead(Path.Combine(card, "device/device"))))
                .Where(c => c.Vendor is not null)
                .OrderByDescending(c => c.Vendor == "0x10de" ? 2 : c.Vendor == "0x1002" ? 1 : 0)
                .ToList()
            : [];
        if (cards.Count > 0)
        {
            var (vendor, device) = cards[0];
            var vendorName = vendor switch { "0x8086" => "Intel", "0x1002" => "AMD", "0x10de" => "NVIDIA", _ => vendor! };
            return device is null ? vendorName : $"{vendorName} GPU ({device})";
        }
        return null;
    }

    private static string ReadNetworkHardwareName()
    {
        try
        {
            var active = Directory.EnumerateDirectories("/sys/class/net")
                .Where(path => Path.GetFileName(path) != "lo")
                .FirstOrDefault(path => SafeRead(Path.Combine(path, "operstate")) == "up");
            if (active is null) return "Network interfaces";
            var name = Path.GetFileName(active);
            var device = Path.GetFullPath(Path.Combine(active, "device"));
            var vendor = SafeRead(Path.Combine(device, "vendor"));
            var model = SafeRead(Path.Combine(device, "device"));
            var chipset = vendor switch { "0x8086" => "Intel", "0x10ec" => "Realtek", "0x14e4" => "Broadcom", "0x168c" => "Qualcomm", _ => null };
            return chipset is null ? name : model is null ? $"{chipset} · {name}" : $"{chipset} {model} · {name}";
        }
        catch (IOException) { return "Network interfaces"; }
    }

    private static string ReadDiskHardwareName()
    {
        try
        {
            foreach (var path in Directory.EnumerateDirectories("/sys/block"))
            {
                var name = Path.GetFileName(path);
                if (name.StartsWith("loop", StringComparison.Ordinal) || name.StartsWith("ram", StringComparison.Ordinal)) continue;
                var model = SafeRead(Path.Combine(path, "device/model"));
                if (!string.IsNullOrWhiteSpace(model)) return model;
                var vendor = SafeRead(Path.Combine(path, "device/vendor"));
                if (!string.IsNullOrWhiteSpace(vendor)) return $"{vendor} · {name}";
            }
        }
        catch (IOException) { }
        return "Storage devices";
    }

    private static string? TryReadCpuModel(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("lscpu").EnumerateArray()
                .FirstOrDefault(item => item.GetProperty("field").GetString()?.Trim().TrimEnd(':') == "Model name")
                .GetProperty("data").GetString()?.Trim();
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    private static string? RunPerformanceCommand(string command, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return null;
            // Hardware probes can take a couple of seconds on hybrid-GPU systems.
            // All callers run these probes on a worker task, so allow them to finish
            // without ever delaying panel open or the UI dispatcher.
            if (!process.WaitForExit(3000)) { process.Kill(true); return null; }
            return process.ExitCode == 0 ? process.StandardOutput.ReadToEnd().Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    private static (long Idle, long Total)? ReadCpuCounters()
    {
        var fields = SafeRead("/proc/stat")?.Split('\n').FirstOrDefault()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields is null || fields.Length < 5 || !fields[0].Equals("cpu", StringComparison.Ordinal)) return null;
        var counters = fields.Skip(1).Select(x => long.TryParse(x, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray();
        return (counters[3] + (counters.Length > 4 ? counters[4] : 0), counters.Sum());
    }

    private static long ReadProcValue(string field)
    {
        var line = SafeRead("/proc/meminfo")?.Split('\n').FirstOrDefault(x => x.StartsWith(field, StringComparison.Ordinal));
        return long.TryParse(line?.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : -1;
    }

    private static Dictionary<string, long> ReadNetworkCounters()
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in SafeRead("/proc/net/dev")?.Split('\n').Skip(2) ?? [])
        {
            var parts = line.Split(':', 2);
            if (parts.Length != 2 || parts[0].Trim() == "lo") continue;
            var fields = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 9) continue;
            if (long.TryParse(fields[0], out var received)) result["rx"] = result.GetValueOrDefault("rx") + received;
            if (long.TryParse(fields[8], out var sent)) result["tx"] = result.GetValueOrDefault("tx") + sent;
        }
        return result;
    }

    private static Dictionary<string, long> ReadDiskCounters()
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var devicePath in Directory.Exists("/sys/block") ? Directory.GetDirectories("/sys/block") : [])
        {
            var deviceName = Path.GetFileName(devicePath);
            if (deviceName.StartsWith("loop", StringComparison.Ordinal) || deviceName.StartsWith("ram", StringComparison.Ordinal)) continue;
            var fields = SafeRead(Path.Combine(devicePath, "stat"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields is null || fields.Length < 7) continue;
            if (long.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var readSectors)) result["rx"] = result.GetValueOrDefault("rx") + readSectors * 512;
            if (long.TryParse(fields[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out var writtenSectors)) result["tx"] = result.GetValueOrDefault("tx") + writtenSectors * 512;
        }
        return result;
    }

    private static (double Receive, double Transmit)? RateBetween(Dictionary<string, long>? previous, Dictionary<string, long> current)
    {
        if (previous is null) return null;
        return (Math.Max(0, current.GetValueOrDefault("rx") - previous.GetValueOrDefault("rx")),
            Math.Max(0, current.GetValueOrDefault("tx") - previous.GetValueOrDefault("tx")));
    }

    private static string FormatRate(double bytesPerSecond)
    {
        var value = bytesPerSecond;
        var units = new[] { "B/s", "KB/s", "MB/s", "GB/s" };
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.#} {units[unit]}";
    }

    private void AddFanCard(FanDevice fan)
    {
        var rotor = new FanRotor { Width = 70, Height = 70, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var speed = new MarqueeTextBlock
        {
            Text = $"{fan.Rpm:N0} RPM",
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Voltrix.Shared.AccentTheme.Solid(),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var details = new StackPanel { Spacing = 3, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        details.Children.Add(new MarqueeTextBlock
        {
            Text = fan.Name,
            FontSize = 14,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        details.Children.Add(speed);
        details.Children.Add(new MarqueeTextBlock
        {
            Text = fan.Controller,
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.Parse("#AAA7B1")),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("76,*"), ColumnSpacing = 10 };
        header.Children.Add(rotor);
        Grid.SetColumn(details, 1);
        header.Children.Add(details);
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(header);

        if (fan.CanControl && fan.PwmPath is not null && fan.EnablePath is not null)
        {
            var currentPwm = int.TryParse(SafeRead(fan.PwmPath), out var pwm) ? Math.Clamp((int)Math.Round(pwm / 255d * 100), 25, 100) : 50;
            var controlHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            controlHeader.Children.Add(new MarqueeTextBlock { Text = "Manual fan speed", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#C8C4CE")), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            var automatic = new Button
            {
                Content = "Automatic",
                Classes = { "quick-panel-item" },
                Padding = new Thickness(8, 3),
                FontSize = 11,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
            };
            automatic.Click += async (_, _) =>
            {
                try
                {
                    File.WriteAllText(fan.EnablePath, "2");
                    QuickPanelState.Text = $"{fan.Name}: firmware automatic control enabled";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    QuickPanelState.Text = $"Fan control unavailable: {error.Message}";
                }
            };
            Grid.SetColumn(automatic, 1);
            controlHeader.Children.Add(automatic);
            content.Children.Add(controlHeader);
            var valueText = new MarqueeTextBlock { Text = $"{currentPwm}%", FontSize = 11, Foreground = Voltrix.Shared.AccentTheme.Solid(), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
            var slider = new VoltrixProgressBar
            {
                Maximum = 100,
                Value = currentPwm,
                Height = 28,
                IsSeekable = true,
                Step = 1,
                ProgressStyle = VoltrixProgressStyle.Segments,
                ShowIndicator = false,
                ProgressColor = Voltrix.Shared.AccentTheme.Accent,
                TrackColor = Color.Parse("#442A2B31")
            };
            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
            var updating = true;
            var pending = currentPwm;
            debounce.Tick += (_, _) =>
            {
                debounce.Stop();
                try
                {
                    File.WriteAllText(fan.EnablePath, "1");
                    File.WriteAllText(fan.PwmPath, Math.Clamp((int)Math.Round(pending / 100d * 255), 1, 255).ToString(CultureInfo.InvariantCulture));
                    QuickPanelState.Text = $"{fan.Name}: manual control enabled";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    QuickPanelState.Text = $"Fan control unavailable: {error.Message}";
                }
            };
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property != VoltrixProgressBar.ValueProperty) return;
                pending = Math.Clamp((int)Math.Round(slider.Value), 25, 100);
                valueText.Text = $"{pending}%";
                if (updating) return;
                debounce.Stop();
                debounce.Start();
            };
            content.Children.Add(valueText);
            content.Children.Add(slider);
            updating = false;
        }

        AddAnimatedQuickPanelRow(new Border
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 5),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = content
        });
        _fanReadouts.Add(new FanReadout(fan.InputPath, speed, rotor, fan.Rpm));
    }

    private void AddFanInfoCard(string title, string description, bool animate)
    {
        var content = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 12,
            Margin = new Thickness(5, 8)
        };
        var rotor = new FanRotor { Width = 54, Height = 54, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        Grid.SetColumn(rotor, 0);
        content.Children.Add(rotor);
        var text = new StackPanel { Spacing = 4, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        text.Children.Add(new MarqueeTextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Voltrix.Shared.AccentTheme.Solid(), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        text.Children.Add(new MarqueeTextBlock { Text = description, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#C8C4CE")), TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        Grid.SetColumn(text, 1);
        content.Children.Add(text);
        AddAnimatedQuickPanelRow(new Border
        {
            Padding = new Thickness(8, 6),
            Background = new SolidColorBrush(Color.Parse("#301A1A20")),
            Opacity = animate ? 0 : 1,
            RenderTransform = new TranslateTransform(0, animate ? 10 : 0),
            Transitions = QuickPanelRowTransitions(),
            Child = content
        });
    }

    private void StartFanMotion()
    {
        if (_fanMotionActive) return;
        _fanMotionActive = true;
        _lastFanFrameAt = TimeSpan.Zero;
        RequestAnimationFrame(OnFanMotionFrame);
    }

    private void StopFanMotion() => _fanMotionActive = false;

    private void OnFanMotionFrame(TimeSpan now)
    {
        if (!_fanMotionActive) return;
        if (_lastFanFrameAt != TimeSpan.Zero)
        {
            var dt = Math.Clamp((now - _lastFanFrameAt).TotalSeconds, 0.0, 0.1);
            foreach (var fan in _fanReadouts)
            {
                if (fan.Rpm <= 0) continue;
                // Superlinear curve so idle/medium (2100 RPM -> ~129 deg/s) and high (4200 RPM -> ~441 deg/s) are unmistakably distinct
                // while staying below the 4-blade 60Hz stroboscopic aliasing limit.
                var normalized = Math.Clamp(fan.Rpm / 5000.0, 0.0, 1.2);
                var degPerSec = 25.0 + normalized * normalized * 590.0;
                fan.Rotor.Angle += degPerSec * dt;
            }
        }
        _lastFanFrameAt = now;
        RequestAnimationFrame(OnFanMotionFrame);
    }

    private void RefreshFanReadouts()
    {
        foreach (var temp in _tempReadouts)
            if (temp.InputPath.Length == 0) RequestNvidiaTemperature();
            else if (ReadCelsius(temp.InputPath) is { } celsius)
                temp.Value.Text = FormatCelsius(celsius);
        foreach (var fan in _fanReadouts)
        {
            var value = SafeRead(fan.InputPath);
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rpm))
            {
                fan.Rpm = Math.Max(0, rpm);
                fan.Speed.Text = $"{fan.Rpm:N0} RPM";
            }
        }
    }

    private bool _nvidiaTempPollPending;
    private DateTime _lastNvidiaTempPollUtc;

    private static bool NvidiaSmiPresent() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, "nvidia-smi")));

    private void RequestNvidiaTemperature()
    {
        var now = DateTime.UtcNow;
        if (_nvidiaTempPollPending || now - _lastNvidiaTempPollUtc < TimeSpan.FromSeconds(1)) return;
        _nvidiaTempPollPending = true;
        _lastNvidiaTempPollUtc = now;
        _ = Task.Run(() => ReadNvidiaQuery("temperature.gpu")).ContinueWith(task =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                _nvidiaTempPollPending = false;
                if (task.IsCompletedSuccessfully && double.TryParse(task.Result, NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius))
                    foreach (var temp in _tempReadouts.Where(t => t.InputPath.Length == 0))
                        temp.Value.Text = FormatCelsius(celsius);
            });
        }, TaskScheduler.Default);
    }

    private static double? ReadCelsius(string path) =>
        double.TryParse(SafeRead(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli) && milli is > -100000 and < 300000
            ? milli / 1000d
            : null;

    private static string FormatCelsius(double celsius) => $"{celsius:0.#} °C";

    /// <summary>Every hwmon temp*_input (millidegrees Celsius): CPU, GPU, NVMe, Wi-Fi, battery, board sensors.</summary>
    private static List<TempDevice> ReadTemperatureSensors()
    {
        var result = new List<TempDevice>();
        try
        {
            foreach (var hwmon in Directory.EnumerateDirectories("/sys/class/hwmon").OrderBy(h => h, StringComparer.Ordinal))
            {
                var controller = SafeRead(Path.Combine(hwmon, "name"))?.Trim() ?? Path.GetFileName(hwmon);
                var kind = TemperatureKind(controller);
                foreach (var inputPath in Directory.EnumerateFiles(hwmon, "temp*_input").OrderBy(f => f, StringComparer.Ordinal))
                {
                    var match = Regex.Match(Path.GetFileName(inputPath), @"^temp(\d+)_input$");
                    if (!match.Success || ReadCelsius(inputPath) is not { } celsius) continue;
                    var label = SafeRead(Path.Combine(hwmon, $"temp{match.Groups[1].Value}_label"))?.Trim();
                    var name = string.IsNullOrWhiteSpace(label) ? kind : $"{kind} · {label}";
                    result.Add(new TempDevice(name, controller, inputPath, celsius));
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private static string TemperatureKind(string controller) => controller.ToLowerInvariant() switch
    {
        "k10temp" or "coretemp" or "zenpower" or "cpu_thermal" => "CPU",
        "amdgpu" or "nouveau" or "radeon" or "nvidia" or "i915" or "xe" => "GPU",
        var n when n.StartsWith("nvme", StringComparison.Ordinal) => "NVMe SSD",
        var n when n.StartsWith("iwlwifi", StringComparison.Ordinal) || n.StartsWith("mt7", StringComparison.Ordinal) || n.StartsWith("ath", StringComparison.Ordinal) => "Wi-Fi",
        var n when n.StartsWith("bat", StringComparison.Ordinal) => "Battery",
        "acpitz" => "System",
        _ => controller
    };

    private void AddTemperatureCard(TempDevice temp)
    {
        var value = new MarqueeTextBlock
        {
            Text = double.IsNaN(temp.Celsius) ? "—" : FormatCelsius(temp.Celsius),
            FontSize = 18,
            FontWeight = FontWeight.SemiBold,
            Foreground = Voltrix.Shared.AccentTheme.Solid(),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var details = new StackPanel { Spacing = 3 };
        details.Children.Add(new MarqueeTextBlock { Text = temp.Name, FontSize = 14, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")), TextTrimming = TextTrimming.CharacterEllipsis });
        details.Children.Add(value);
        details.Children.Add(new MarqueeTextBlock { Text = temp.Controller, FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#AAA7B1")), TextTrimming = TextTrimming.CharacterEllipsis });
        AddAnimatedQuickPanelRow(new Border
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Padding = new Thickness(7, 5),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = details
        });
        _tempReadouts.Add(new TempReadout(temp.InputPath, value));
    }

    private static bool CanOpenForWrite(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private async Task RefreshAudioPanelAsync(Func<bool> isCurrent)
    {
        try
        {
            var sinkJson = await RunCommandAsync("pactl", "-f", "json", "list", "sinks");
            if (!isCurrent()) return;
            var sourceJson = await RunCommandAsync("pactl", "-f", "json", "list", "sources");
            if (!isCurrent()) return;
            List<AudioDevice> sinks;
            List<AudioDevice> sources;
            List<AudioApplication> apps;
            string defaultSink;
            string defaultSource;
            var usesWpctl = false;

            if (TryParseAudioDevices(sinkJson, includeMonitors: false, out sinks)
                && TryParseAudioDevices(sourceJson, includeMonitors: false, out sources)
                && (sinks.Count > 0 || sources.Count > 0))
            {
                var inputJson = await RunCommandAsync("pactl", "-f", "json", "list", "sink-inputs");
                if (!isCurrent()) return;
                apps = TryParseAudioApplications(inputJson, out var parsedApps) ? parsedApps : [];
                defaultSink = (await RunCommandAsync("pactl", "get-default-sink")).Trim();
                if (!isCurrent()) return;
                defaultSource = (await RunCommandAsync("pactl", "get-default-source")).Trim();
                if (!isCurrent()) return;
            }
            else
            {
                // wpctl talks to PipeWire directly and still works when the
                // PulseAudio compatibility service (pipewire-pulse) is absent.
                var status = await RunCommandAsync("wpctl", "status");
                if (!isCurrent()) return;
                var parsed = ParseWpctlAudioStatus(status);
                sinks = parsed.Sinks;
                sources = parsed.Sources;
                defaultSink = parsed.DefaultSink;
                defaultSource = parsed.DefaultSource;
                apps = [];
                usesWpctl = true;
                if (sinks.Count == 0 && sources.Count == 0)
                {
                    QuickPanelState.Text = "No PipeWire audio devices found";
                    QuickPanelSummary.Text = string.IsNullOrWhiteSpace(status)
                        ? "PipeWire is unavailable; start pipewire and wireplumber for this user."
                        : "PipeWire is connected, but no active input or output nodes were reported.";
                    QuickPanelItems.Children.Clear();
                    AddAudioSectionLabel("Audio Output");
                    AddQuickItem("No output devices found", "", () => Task.CompletedTask);
                    AddAudioSectionLabel("Audio Input");
                    AddQuickItem("No input devices found", "", () => Task.CompletedTask);
                    SetQuickPanelHeight();
                    return;
                }
            }
            var ariasphere = await Voltrix.Shared.AriasphereControl.ReadStateAsync();
            if (!isCurrent()) return;

            var fxRouted = ariasphere is not null
                && string.Equals(defaultSink, "ariasphere_sink", StringComparison.OrdinalIgnoreCase);
            var activeHwSink = ariasphere is not null
                ? sinks.FirstOrDefault(device => IsAriasphereTargetSink(device, ariasphere.OutputNode, sinks))
                : null;

            var activeSinkSummary = sinks.FirstOrDefault(device => device.Name == defaultSink);
            string DescribeActive(AudioDevice? device, bool isInput = false)
            {
                if (device is null) return "";
                var visible = VisibleAudioPorts(device);
                if (visible.Count > 0)
                {
                    var active = visible.FirstOrDefault(p => string.Equals(p.Name, device.ActivePort, StringComparison.Ordinal));
                    if (active is not null) return FormatAudioPortLabel(device, active, isInput);
                }
                return isInput ? device.Description : FormatAudioSinkLabel(device);
            }

            static bool IsAriasphereAudioNode(string? name) =>
                !string.IsNullOrWhiteSpace(name) &&
                (string.Equals(name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
                 || name.StartsWith("ariasphere_", StringComparison.OrdinalIgnoreCase));

            QuickPanelToggle.IsVisible = false;
            var outputCount = sinks.Sum(s =>
            {
                if (IsAriasphereAudioNode(s.Name)) return 0;
                var visible = VisibleAudioPorts(s);
                if (s.Ports is { Count: > 0 } && visible.Count == 0 && !string.Equals(s.Name, defaultSink, StringComparison.Ordinal)) return 0;
                return visible.Count > 0 ? visible.Count : 1;
            });
            var inputCount = sources.Sum(s =>
            {
                if (IsAriasphereAudioNode(s.Name)) return 0;
                var visible = VisibleAudioPorts(s);
                if (s.Ports is { Count: > 0 } && visible.Count == 0 && !string.Equals(s.Name, defaultSource, StringComparison.Ordinal)) return 0;
                return visible.Count > 0 ? visible.Count : 1;
            });
            QuickPanelState.Text = outputCount == 0 ? "No audio outputs found" : $"{outputCount} output{(outputCount == 1 ? "" : "s")} · {inputCount} input{(inputCount == 1 ? "" : "s")}";
            QuickPanelSummary.Text = fxRouted
                ? $"Ariasphere -> {(activeHwSink is not null ? DescribeActive(activeHwSink) : (string.IsNullOrWhiteSpace(ariasphere!.OutputNode) ? "Default Output" : ariasphere.OutputNode))}"
                : (activeSinkSummary is not null ? DescribeActive(activeSinkSummary)
                    : (string.IsNullOrWhiteSpace(defaultSink) ? "PipeWire audio devices" : defaultSink));
            QuickPanelItems.Children.Clear();

            AddAudioSectionLabel("Audio Output");
            if (outputCount == 0) AddQuickItem("No output devices found", "", () => Task.CompletedTask);
            foreach (var sink in sinks)
            {
                if (IsAriasphereAudioNode(sink.Name)) continue;
                var visibleSinkPorts = VisibleAudioPorts(sink);
                if (sink.Ports is { Count: > 0 } && visibleSinkPorts.Count == 0
                    && !string.Equals(sink.Name, defaultSink, StringComparison.Ordinal))
                    continue;
                if (visibleSinkPorts.Count > 0 && sink.Ports is { Count: > 1 })
                {
                    var isNodeDefault = string.Equals(sink.Name, defaultSink, StringComparison.Ordinal);
                    var isNodeAfx = fxRouted && IsAriasphereTargetSink(sink, ariasphere!.OutputNode, sinks);
                    foreach (var port in visibleSinkPorts)
                    {
                        var currentSink = sink;
                        var currentPort = port;
                        var isPortActive = string.Equals(currentSink.ActivePort, currentPort.Name, StringComparison.Ordinal);
                        var isDefault = isNodeDefault && isPortActive;
                        var isAfxOutput = isNodeAfx && isPortActive;
                        var actionLabel = isDefault ? "Default" : isAfxOutput ? "FX Output" : (fxRouted ? "Use FX Out" : "Select");
                        AddQuickActionItem(FormatAudioPortLabel(currentSink, currentPort, isInput: false), actionLabel, async () =>
                        {
                            if (fxRouted)
                            {
                                await QueryAriasphereControlAsync($"OUTPUT {currentSink.Name}");
                                await RunCommandAsync("vlt.hardware", "audio-output-port", currentSink.Name, currentPort.Name);
                            }
                            else
                                await RunCommandAsync("vlt.hardware", "audio-output", $"{currentSink.Name}::{currentPort.Name}");
                            if (isCurrent()) await RefreshQuickPanelAsync();
                        });
                    }
                    continue;
                }
                var isDefaultSingle = string.Equals(sink.Name, defaultSink, StringComparison.Ordinal);
                var isAfxOutputSingle = fxRouted && IsAriasphereTargetSink(sink, ariasphere!.OutputNode, sinks);
                var actionLabelSingle = isDefaultSingle ? "Default" : isAfxOutputSingle ? "FX Output" : (fxRouted ? "Use FX Out" : "Select");
                AddQuickActionItem(FormatAudioSinkLabel(sink), actionLabelSingle, async () =>
                {
                    if (fxRouted)
                    {
                        await QueryAriasphereControlAsync($"OUTPUT {sink.Name}");
                        await RunCommandAsync("vlt.hardware", "audio-apply-device-volume", sink.Name);
                    }
                    else
                        await RunCommandAsync("vlt.hardware", "audio-output", sink.Name);
                    if (isCurrent()) await RefreshQuickPanelAsync();
                });
            }

            // A Bluetooth headset can be connected in BlueZ while PipeWire never created its sink (for example it
            // reconnected before WirePlumber's Bluetooth monitor started). List it so it can be brought up.
            foreach (var (address, name) in await FindBluetoothAudioWithoutSinkAsync(sinks))
            {
                if (!isCurrent()) return;
                AddQuickActionItem($"{name} (no audio output yet)", "Reconnect", async () =>
                {
                    await ReconnectBluetoothAudioAsync(address);
                    if (isCurrent()) await RefreshQuickPanelAsync();
                });
            }

            AddAudioSectionLabel("Audio Input");
            if (inputCount == 0) AddQuickItem("No input devices found", "", () => Task.CompletedTask);
            foreach (var source in sources)
            {
                if (IsAriasphereAudioNode(source.Name)) continue;
                var visibleSourcePorts = VisibleAudioPorts(source);
                if (source.Ports is { Count: > 0 } && visibleSourcePorts.Count == 0
                    && !string.Equals(source.Name, defaultSource, StringComparison.Ordinal))
                    continue;
                if (visibleSourcePorts.Count > 0 && source.Ports is { Count: > 1 })
                {
                    var isNodeDefault = string.Equals(source.Name, defaultSource, StringComparison.Ordinal);
                    foreach (var port in visibleSourcePorts)
                    {
                        var currentSource = source;
                        var currentPort = port;
                        var isSelected = isNodeDefault && string.Equals(currentSource.ActivePort, currentPort.Name, StringComparison.Ordinal);
                        AddQuickActionItem(FormatAudioPortLabel(currentSource, currentPort, isInput: true), isSelected ? "Default" : "Select", async () =>
                        {
                            await RunCommandAsync("vlt.hardware", "audio-input", $"{currentSource.Name}::{currentPort.Name}");
                            if (isCurrent()) await RefreshQuickPanelAsync();
                        });
                    }
                    var activePort = visibleSourcePorts.FirstOrDefault(p => string.Equals(p.Name, source.ActivePort, StringComparison.Ordinal));
                    var sliderTitle = activePort is not null ? FormatAudioPortLabel(source, activePort, isInput: true) : source.Description;
                    AddAudioVolumeSlider(sliderTitle, source.Volume, percent => SetAudioNodeVolumeAsync(
                        source.Name, percent, isSource: true, usesWpctl: usesWpctl, basePercent: source.BasePercent));
                    continue;
                }
                AddQuickActionItem(source.Description, source.Name == defaultSource ? "Default" : "Select", async () =>
                {
                    await RunCommandAsync("vlt.hardware", "audio-input", source.Name);
                    if (isCurrent()) await RefreshQuickPanelAsync();
                });
                AddAudioVolumeSlider(source.Description, source.Volume, percent => SetAudioNodeVolumeAsync(
                    source.Name, percent, isSource: true, usesWpctl: usesWpctl, basePercent: source.BasePercent));
            }

            AddAudioSectionLabel("Per-App Volume Mixer");
            if (apps.Count == 0) AddQuickItem(usesWpctl
                ? "Per-app controls require the PulseAudio compatibility service"
                : "No active audio streams", "", () => Task.CompletedTask);
            foreach (var app in apps)
            {
                var currentApp = app;
                AddQuickProgressSlider(currentApp.Name, Math.Max(1, currentApp.Volume), maximum: 150, level => $"{level}%", async percent =>
                {
                    var safePercent = Math.Max(1, percent);
                    await RunCommandAsync("pactl", "set-sink-input-mute", currentApp.Id, "0");
                    await RunCommandAsync("pactl", "set-sink-input-volume", currentApp.Id, $"{safePercent}%");
                }, minimum: 1);
            }

            AddAudioSectionLabel("Per-Monitor Global Volume Adjustments");
            if (outputCount == 0) AddQuickItem("No monitor outputs available", "", () => Task.CompletedTask);
            var activeHwName = activeHwSink?.Name ?? "";
            var sinkSliders = new List<(string Name, Action<int> SetVisual)>();
            foreach (var sink in sinks)
            {
                if (IsAriasphereAudioNode(sink.Name)) continue;
                var currentSink = sink;
                var sliderLabel = string.Equals(currentSink.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
                    ? FormatAudioSinkLabel(currentSink)
                    : DescribeActive(currentSink);
                // While Ariasphere is routing, the speaker behind it is held at 0 dB and Media is the level you hear,
                // so that speaker's row and the Ariasphere row both show and set Media.
                var isActiveHw = fxRouted && !string.IsNullOrWhiteSpace(activeHwName)
                    && string.Equals(currentSink.Name, activeHwName, StringComparison.OrdinalIgnoreCase);
                var media = sinks.FirstOrDefault(d => string.Equals(d.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase));
                var followsMedia = fxRouted && !string.IsNullOrWhiteSpace(activeHwName) && media is not null
                    && (isActiveHw || ReferenceEquals(currentSink, media));
                var setVisual = AddAudioVolumeSlider(sliderLabel, followsMedia ? media!.Volume : currentSink.Volume, async percent =>
                {
                    if (followsMedia)
                    {
                        foreach (var other in sinkSliders)
                            if (string.Equals(other.Name, activeHwName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(other.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase))
                                other.SetVisual(percent);
                    }
                    await SetAudioNodeVolumeAsync(followsMedia ? "ariasphere_sink" : currentSink.Name, percent, isSource: false, usesWpctl: usesWpctl);
                });
                sinkSliders.Add((currentSink.Name, setVisual));
            }

            AddAriasphereQuickPanelSection(ariasphere, sinks, defaultSink, isCurrent);
            SetQuickPanelHeight();
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            if (!isCurrent()) return;
            QuickPanelState.Text = "Audio service unavailable";
            QuickPanelSummary.Text = error.Message;
        }
    }

    private void AddAudioSectionLabel(string title)
    {
        var label = new MarqueeTextBlock
        {
            Text = title,
            FontSize = 14.2,
            FontWeight = FontWeight.SemiBold,
            Foreground = Voltrix.Shared.AccentTheme.Solid(),
            Margin = new Thickness(2, 4, 2, 1)
        };
        AddAnimatedQuickPanelRow(new Border
        {
            Padding = new Thickness(5, 0),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = label
        });
    }

    private Action<int> AddAudioVolumeSlider(string title, int value, Func<int, Task> apply) =>
        AddQuickProgressSlider(title, value, maximum: 200, level => $"{level}%", apply);

    /// <summary>
    /// Adds a debounced quick-panel progress slider row for audio devices or Ariasphere DSP effects, returning a visual-only setter.
    /// </summary>
    private Action<int> AddQuickProgressSlider(string title, int value, double maximum, Func<int, string> formatValue, Func<int, Task> apply, int minimum = 0)
    {
        var maxInt = Math.Max(1, (int)Math.Round(maximum));
        var minInt = Math.Clamp(minimum, 0, maxInt);
        var clamped = Math.Clamp(value, minInt, maxInt);
        var panel = new StackPanel { Spacing = 4, Margin = new Thickness(5, 2) };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new MarqueeTextBlock
        {
            Text = title,
            FontSize = 14.2,
            Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });
        var valueText = new MarqueeTextBlock
        {
            Text = formatValue(clamped),
            FontSize = 12.5,
            Foreground = Voltrix.Shared.AccentTheme.Solid(),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        Grid.SetColumn(valueText, 1);
        header.Children.Add(valueText);
        var slider = new VoltrixProgressBar
        {
            Maximum = maximum,
            Value = clamped,
            Height = 24,
            IsSeekable = true,
            Step = 1,
            ProgressStyle = VoltrixProgressStyle.Segments,
            ShowIndicator = false,
            ProgressColor = Voltrix.Shared.AccentTheme.Accent,
            TrackColor = Color.Parse("#442A2B31"),
            IndicatorColor = Voltrix.Shared.AccentTheme.Accent
        };
        var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        var updating = true;
        var pendingValue = clamped;
        debounce.Tick += async (_, _) =>
        {
            debounce.Stop();
            await apply(pendingValue);
        };
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != VoltrixProgressBar.ValueProperty) return;
            var current = Math.Clamp((int)Math.Round(slider.Value), minInt, maxInt);
            if (slider.Value < minInt) slider.Value = minInt;
            valueText.Text = formatValue(current);
            if (updating) return;
            pendingValue = current;
            debounce.Stop();
            debounce.Start();
        };
        panel.Children.Add(header);
        panel.Children.Add(slider);
        AddAnimatedQuickPanelRow(new Border
        {
            Padding = new Thickness(5, 2),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = panel
        });
        updating = false;
        return newValue =>
        {
            var next = Math.Clamp(newValue, 0, maxInt);
            updating = true;
            slider.Value = next;
            valueText.Text = formatValue(next);
            updating = false;
        };
    }

    private static string FormatAudioSinkLabel(AudioDevice sink) =>
        string.Equals(sink.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
            ? "Ariasphere (Virtual DSP)"
            : sink.Description;

    private static bool IsAriasphereTargetSink(AudioDevice sink, string outputNode, IReadOnlyList<AudioDevice> allSinks)
    {
        if (string.IsNullOrWhiteSpace(outputNode)) return false;
        if (string.Equals(sink.Name, outputNode, StringComparison.Ordinal)) return true;
        return !allSinks.Any(other => string.Equals(other.Name, outputNode, StringComparison.Ordinal))
            && outputNode.StartsWith(sink.Name + ".", StringComparison.Ordinal);
    }

    private static Task<string?> QueryAriasphereControlAsync(string command) =>
        Voltrix.Shared.AriasphereControl.QueryAsync(command);

    private static string NextAriaspherePreset(IReadOnlyList<string> presets, string current)
    {
        if (presets.Count == 0) return current;
        for (var i = 0; i < presets.Count; i++)
        {
            if (string.Equals(presets[i], current, StringComparison.OrdinalIgnoreCase))
                return presets[(i + 1) % presets.Count];
        }
        return presets[0];
    }

    /// <summary>
    /// Switches PipeWire default sink between the Ariasphere virtual DSP sink and a hardware sink,
    /// moving active non-Ariasphere application streams immediately.
    /// </summary>
    private async Task RouteSystemAudioThroughAriasphereAsync(bool enable, string? fallbackSink)
    {
        var target = enable ? "ariasphere_sink" : fallbackSink;
        if (string.IsNullOrWhiteSpace(target)) return;

        await RunCommandAsync("pactl", "set-default-sink", target);
        var inputJson = await RunCommandAsync("pactl", "-f", "json", "list", "sink-inputs");
        if (!TryParseAudioApplications(inputJson, out var activeStreams)) return;
        foreach (var stream in activeStreams)
            await RunCommandAsync("pactl", "move-sink-input", stream.Id, target);
    }

    private void OpenAriasphereApp()
    {
        var app = _allApps.FirstOrDefault(a => a.Id.Equals("voltrix-ariasphere.desktop", StringComparison.OrdinalIgnoreCase))
            ?? CreateAriasphereApp();
        Launch(app);
        CloseQuickPanel();
    }

    private void AddAriasphereQuickPanelSection(
        Voltrix.Shared.AriasphereState? afx,
        IReadOnlyList<AudioDevice> sinks,
        string defaultSink,
        Func<bool> isCurrent)
    {
        AddAudioSectionLabel("Ariasphere Settings");
        if (afx is null)
        {
            AddQuickActionItem("Ariasphere DSP Engine", "Start", async () =>
            {
                await RunCommandAsync("systemctl", "--user", "start", "voltrix-ariasphere.service");
                await Task.Delay(250);
                if (isCurrent()) await RefreshQuickPanelAsync();
            });
            AddQuickActionItem("Open Ariasphere", "Open", () =>
            {
                OpenAriasphereApp();
                return Task.CompletedTask;
            });
            return;
        }

        var fxRouted = string.Equals(defaultSink, "ariasphere_sink", StringComparison.OrdinalIgnoreCase);
        var matchedHwSink = sinks.FirstOrDefault(device =>
            !string.Equals(device.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
            && IsAriasphereTargetSink(device, afx.OutputNode, sinks));
        var fallbackSink = matchedHwSink?.Name
            ?? sinks.FirstOrDefault(device => !string.Equals(device.Name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase))?.Name
            ?? afx.OutputNode;

        AddQuickActionItem("DSP Processing", afx.Power ? "On" : "Bypass", async () =>
        {
            await QueryAriasphereControlAsync(afx.Power ? "POWER 0" : "POWER 1");
            if (isCurrent()) await RefreshQuickPanelAsync();
        });

        AddQuickActionItem("System FX Routing", fxRouted ? "Active" : "Route", async () =>
        {
            await RouteSystemAudioThroughAriasphereAsync(!fxRouted, fallbackSink);
            if (isCurrent()) await RefreshQuickPanelAsync();
        });

        AddQuickActionItem("Peak Guard", afx.PeakGuard ? "On" : "Off", async () =>
        {
            await QueryAriasphereControlAsync(afx.PeakGuard ? "PEAKGUARD 0" : "PEAKGUARD 1");
            if (isCurrent()) await RefreshQuickPanelAsync();
        });

        var presetLabel = $"Preset · {afx.Preset}{(afx.Modified ? "*" : "")}";
        var nextPreset = NextAriaspherePreset(afx.Presets, afx.Preset);
        Func<Task>? resetAction = afx.Custom ? null : async () =>
        {
            await QueryAriasphereControlAsync("RESET");
            if (isCurrent()) await RefreshQuickPanelAsync();
        };
        AddQuickActionItem(
            presetLabel,
            "Next",
            async () =>
            {
                if (!string.IsNullOrWhiteSpace(nextPreset))
                    await QueryAriasphereControlAsync($"PRESET {nextPreset}");
                if (isCurrent()) await RefreshQuickPanelAsync();
            },
            shiftAction: resetAction,
            shiftActionTip: afx.Custom ? null : "Shift-click to reset factory preset",
            shiftActionLabel: afx.Custom ? null : "Reset");

        AddQuickActionItem("Save as Current Preset", afx.Modified ? "Save*" : "Save", async () =>
        {
            await QueryAriasphereControlAsync("SAVECURRENT");
            if (isCurrent()) await RefreshQuickPanelAsync();
        });

        var effects = new (string Label, string Key, double Value)[]
        {
            ("Clarity", "clarity", afx.Clarity),
            ("Ambience", "ambience", afx.Ambience),
            ("Surround Sound", "surround", afx.Surround),
            ("Dynamic Boost", "dynamic", afx.DynamicBoost),
            ("Bass Boost", "bass", afx.Bass),
        };
        foreach (var (label, key, value) in effects)
        {
            AddQuickProgressSlider(label, (int)Math.Round(value), maximum: 10, level => $"{level}/10",
                level => QueryAriasphereControlAsync($"EFFECT {key} {level}"));
        }

        AddQuickActionItem("Open Ariasphere", "Open", () =>
        {
            OpenAriasphereApp();
            return Task.CompletedTask;
        });
    }

    private async Task SetAudioNodeVolumeAsync(string node, int percent, bool isSource, bool usesWpctl, double basePercent = 100)
    {
        var level = Math.Clamp(percent, 0, 200);
        if (usesWpctl)
        {
            await RunCommandAsync("wpctl", "set-volume", node, $"{level}%");
            if (level > 0)
                await RunCommandAsync("wpctl", "set-mute", node, "0");
            return;
        }

        var volumeCommand = isSource ? "set-source-volume" : "set-sink-volume";
        var muteCommand = isSource ? "set-source-mute" : "set-sink-mute";
        var pa = Voltrix.Shared.VoltrixVolume.ToPaPercent(level, basePercent).ToString("0.##", CultureInfo.InvariantCulture);
        await RunCommandAsync("pactl", volumeCommand, node, $"{pa}%");
        if (level > 0)
            await RunCommandAsync("pactl", muteCommand, node, "0");
    }

    private static bool IsAudioPortConnected(AudioPort port, string activePort)
    {
        // Built-in laptop hardware (Speakers & Internal Microphone) is physically always present even when
        // ALSA flips its availability to "not available" upon 3.5mm jack insertion.
        if (port.Name is "analog-output-speaker" or "analog-input-internal-mic")
            return true;
        if (string.Equals(port.Name, activePort, StringComparison.Ordinal))
            return true;
        return !string.Equals(port.Availability, "not available", StringComparison.OrdinalIgnoreCase);
    }

    private static List<AudioPort> VisibleAudioPorts(AudioDevice device) =>
        device.Ports is { Count: > 0 } ports
            ? ports.Where(p => IsAudioPortConnected(p, device.ActivePort)).ToList()
            : [];

    private static string FormatAudioPortLabel(AudioDevice device, AudioPort port, bool isInput)
    {
        var shortBase = device.Description.Replace(" Analog Stereo", "", StringComparison.OrdinalIgnoreCase).Trim();
        var cleanPort = port.Name switch
        {
            "analog-output-speaker" => "Speakers",
            "analog-output-headphones" => "Headphones (3.5mm)",
            "analog-input-internal-mic" => "Internal Microphone",
            "analog-input-mic" or "analog-input-headset-mic" or "analog-input-headphone-mic" => "Microphone (3.5mm)",
            _ => string.IsNullOrWhiteSpace(port.Description) ? port.Name : port.Description
        };
        return string.IsNullOrWhiteSpace(shortBase) ? cleanPort : $"{shortBase} · {cleanPort}";
    }

    private static bool TryParseAudioDevices(string json, bool includeMonitors, out List<AudioDevice> devices)
    {
        devices = [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("name", out var nameNode)) continue;
                var name = nameNode.GetString() ?? "";
                if (name.Length == 0 || (!includeMonitors && name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase))) continue;
                var description = item.TryGetProperty("description", out var desc) ? desc.GetString() : null;
                var volume = item.TryGetProperty("volume", out var volumeNode) ? ParseAudioVolume(volumeNode) : 100;
                var activePort = item.TryGetProperty("active_port", out var activePortNode) && activePortNode.ValueKind == JsonValueKind.String
                    ? activePortNode.GetString() ?? ""
                    : "";
                List<AudioPort>? ports = null;
                if (item.TryGetProperty("ports", out var portsNode) && portsNode.ValueKind == JsonValueKind.Array)
                {
                    var parsedPorts = new List<AudioPort>();
                    foreach (var portItem in portsNode.EnumerateArray())
                    {
                        var portName = portItem.TryGetProperty("name", out var pn) ? pn.GetString() ?? "" : "";
                        if (portName.Length == 0) continue;
                        var portDesc = portItem.TryGetProperty("description", out var pd) ? pd.GetString() ?? portName : portName;
                        var portAvail = portItem.TryGetProperty("availability", out var pa) ? pa.GetString() ?? "" : "";
                        parsedPorts.Add(new AudioPort(portName, portDesc, portAvail));
                    }
                    if (parsedPorts.Count > 0) ports = parsedPorts;
                }
                // Sources count from their hardware 0 dB point; sinks from 100%.
                var basePercent = 100.0;
                if (name.Contains("input", StringComparison.Ordinal) && item.TryGetProperty("base_volume", out var baseNode) &&
                    baseNode.TryGetProperty("value", out var baseValue))
                    basePercent = baseValue.GetDouble() * 100 / 65536;
                var rawPercent = (double)volume;
                if (item.TryGetProperty("volume", out var channels))
                    foreach (var channel in channels.EnumerateObject())
                        if (channel.Value.TryGetProperty("value", out var raw)) { rawPercent = raw.GetDouble() * 100 / 65536; break; }
                devices.Add(new AudioDevice(name, string.IsNullOrWhiteSpace(description) ? name : description!,
                    Voltrix.Shared.VoltrixVolume.FromPaPercent(rawPercent, basePercent), activePort, ports, basePercent));
            }
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { return false; }
    }

    private static bool TryParseAudioApplications(string json, out List<AudioApplication> applications)
    {
        applications = [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("index", out var indexNode)) continue;
                var id = indexNode.ToString();
                var hasProperties = item.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object;
                var name = hasProperties && properties.TryGetProperty("application.name", out var appName) ? appName.GetString() : null;
                var nodeName = hasProperties && properties.TryGetProperty("node.name", out var nodeProp) ? nodeProp.GetString() : null;
                var mediaName = hasProperties && properties.TryGetProperty("media.name", out var mediaProp) ? mediaProp.GetString() : null;
                // Exclude Ariasphere's internal DSP playback loopback stream from per-app mixer controls.
                if (string.Equals(nodeName, "ariasphere_processed_output", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "ariasphere_processed_output", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(mediaName, "Ariasphere Processed Output", StringComparison.OrdinalIgnoreCase))
                    continue;
                if ((hasProperties && properties.TryGetProperty("application.id", out var appId)
                        && string.Equals(appId.GetString(), "com.xoeris.musify", StringComparison.OrdinalIgnoreCase))
                    || (hasProperties && properties.TryGetProperty("application.process.binary", out var mscBin)
                        && string.Equals(mscBin.GetString(), "VoltMsc", StringComparison.OrdinalIgnoreCase))
                    || (name is not null && name.Contains("VoltMsc", StringComparison.OrdinalIgnoreCase)))
                    name = "Musify";
                if (string.IsNullOrWhiteSpace(name) && hasProperties && properties.TryGetProperty("application.process.binary", out var binary))
                    name = binary.GetString();
                var volume = item.TryGetProperty("volume", out var volumeNode) ? ParseAudioVolume(volumeNode) : 100;
                var sink = item.TryGetProperty("sink", out var sinkNode) ? sinkNode.ToString() : "";
                applications.Add(new AudioApplication(id, string.IsNullOrWhiteSpace(name) ? $"Audio stream {id}" : name!, volume, sink));
            }
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException) { return false; }
    }

    private static (List<AudioDevice> Sinks, List<AudioDevice> Sources, string DefaultSink, string DefaultSource)
        ParseWpctlAudioStatus(string status)
    {
        var sinks = new List<AudioDevice>();
        var sources = new List<AudioDevice>();
        var defaultSink = "";
        var defaultSource = "";
        var section = "";
        foreach (var rawLine in status.Split('\n'))
        {
            if (rawLine.Contains("Sinks:", StringComparison.Ordinal)) { section = "sinks"; continue; }
            if (rawLine.Contains("Sources:", StringComparison.Ordinal)) { section = "sources"; continue; }
            if (rawLine.Contains("Devices:", StringComparison.Ordinal) || rawLine.Contains("Filters:", StringComparison.Ordinal)
                || rawLine.Contains("Streams:", StringComparison.Ordinal) || rawLine.StartsWith("Video", StringComparison.Ordinal)
                || rawLine.StartsWith("Settings", StringComparison.Ordinal)) { section = ""; continue; }
            if (section.Length == 0) continue;

            var line = rawLine.Replace('│', ' ').Replace('├', ' ').Replace('└', ' ').Replace('─', ' ').Trim();
            var match = Regex.Match(line, @"^(?<default>\*)?\s*(?<id>\d+)\.\s*(?<name>.+?)(?:\s+\[vol:\s*(?<volume>[\d.]+)\])?\s*$");
            if (!match.Success) continue;
            var id = match.Groups["id"].Value;
            var name = match.Groups["name"].Value.Trim();
            if (id.Length == 0 || name.Length == 0) continue;
            var volume = 100;
            if (double.TryParse(match.Groups["volume"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var linear))
                volume = Math.Clamp((int)Math.Round(linear * 100), 0, 150);
            var device = new AudioDevice(id, name, volume);
            if (section == "sinks")
            {
                sinks.Add(device);
                if (match.Groups["default"].Success) defaultSink = id;
            }
            else if (!name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase))
            {
                sources.Add(device);
                if (match.Groups["default"].Success) defaultSource = id;
            }
        }
        return (sinks, sources, defaultSink, defaultSource);
    }

    private static int ParseAudioVolume(JsonElement volume)
    {
        foreach (var channel in volume.EnumerateObject())
        {
            if (!channel.Value.TryGetProperty("value_percent", out var percent)) continue;
            var raw = percent.ValueKind == JsonValueKind.String ? percent.GetString() : percent.ToString();
            if (int.TryParse(raw?.TrimEnd('%'), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) return Math.Clamp(value, 0, 150);
        }
        return 100;
    }

    private async Task UpdateBluetoothConnectedCountAsync()
    {
        var connected = await RunCommandAsync("bluetoothctl", "devices", "Connected");
        await UpdateBluetoothIndicatorAsync(connected);
    }

    private async Task UpdateBluetoothIndicatorAsync(string connectedOutput)
    {
        var addresses = Regex.Matches(connectedOutput, @"\b(?:[0-9A-F]{2}:){5}[0-9A-F]{2}\b", RegexOptions.IgnoreCase)
            .Select(match => match.Value)
            .ToList();
        int? batteryPercent = null;
        foreach (var address in addresses)
        {
            var info = await RunCommandAsync("bluetoothctl", "info", address);
            var match = Regex.Match(info, @"Battery Percentage:\s*(?:0x[0-9a-f]+\s*)?\((\d{1,3})\)", RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedPercent))
            {
                batteryPercent = Math.Clamp(parsedPercent, 0, 100);
                break;
            }
        }

        var count = addresses.Count;
        _bluetoothIconActive = count > 0;
        SetSidebarIconTint(BluetoothIcon, _bluetoothIconActive, BluetoothButton);
        BluetoothConnectedCount.Text = Math.Min(Math.Max(count, 0), 99).ToString(CultureInfo.InvariantCulture);
        BluetoothConnectedBadge.IsVisible = count > 0;
        BluetoothBatteryBadge.IsVisible = batteryPercent is not null;
        BluetoothStatusBadges.IsVisible = count > 0 || batteryPercent is not null;
        BluetoothConnectedBadge.VerticalAlignment = batteryPercent is null
            ? Avalonia.Layout.VerticalAlignment.Center
            : Avalonia.Layout.VerticalAlignment.Top;
        BluetoothBatteryBadge.VerticalAlignment = count > 0
            ? Avalonia.Layout.VerticalAlignment.Bottom
            : Avalonia.Layout.VerticalAlignment.Center;
        BluetoothIconRow.Margin = BluetoothStatusBadges.IsVisible
            ? new Thickness(-6, 0, 0, 0)
            : new Thickness(0);
        if (batteryPercent is int batteryLevel)
        {
            var iconLevel = Math.Clamp((int)Math.Round(batteryLevel / 10d, MidpointRounding.AwayFromZero), 0, 10);
            BluetoothBatteryIcon.Source = $"avares://VoltDsk/Assets/quick-settings/xoeris_battery_{iconLevel}_bar.svg";
        }
        ToolTip.SetTip(BluetoothButton, batteryPercent is int level
            ? $"Bluetooth · {level}% battery · {count} connected"
            : $"Bluetooth · {count} connected");
    }

    private void SetQuickPanelHeight()
    {
        // Avalonia uses DPI-aware logical pixels (DIPs), so Wayland's active
        // display scale is applied when rendering these dimensions. Avoid
        // multiplying by RenderScaling here, which would scale the panel twice.
        var availableHeight = Math.Max(1, DesktopRoot.Bounds.Height - 32);
        var maximumHeight = Math.Min(QuickPanelMaximumHeight, availableHeight);
        var minimumHeight = Math.Min(QuickPanelMinimumHeight, maximumHeight);
        SystemQuickPanel.MaxHeight = maximumHeight;
        SystemQuickPanel.Height = Math.Clamp(QuickPanelDefaultHeight, minimumHeight, maximumHeight);
        PerformanceQuickPanel.MaxHeight = maximumHeight;
        PerformanceQuickPanel.Height = SystemQuickPanel.Height;
    }

    private void AddQuickItem(string title, string detail, Func<Task> action)
    {
        var button = new Button
        {
            Classes = { "quick-panel-item" },
            MinHeight = 48,
            Padding = new Thickness(5, 0),
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10.67 };
        row.Children.Add(new MarqueeTextBlock { Text = title, FontSize = 14.2, Foreground = Voltrix.Shared.AccentTheme.Solid(), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var state = new MarqueeTextBlock { Text = detail, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#AAA7B1")), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, TextAlignment = Avalonia.Media.TextAlignment.Right };
        Grid.SetColumn(state, 1);
        row.Children.Add(state);
        button.Content = row;
        button.Click += async (_, _) => await action();
        AddAnimatedQuickPanelRow(new Border
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Padding = new Thickness(5, 0),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = button
        });
    }

    private static string WifiSignalIconSource(int signal) =>
        $"avares://VoltDsk/Assets/quick-settings/xoeris_wifi_{(signal switch { >= 76 => 4, >= 51 => 3, >= 26 => 2, > 0 => 1, _ => 0 })}_bar.svg";

    private async Task<Dictionary<string, bool>> GetWiFiAutoconnectMapAsync()
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var output = await RunCommandAsync("nmcli", "-t", "-f", "NAME,TYPE,AUTOCONNECT", "connection", "show");
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split(':');
            if (parts.Length >= 3 && parts[1].Contains("wireless", StringComparison.OrdinalIgnoreCase))
            {
                map[parts[0]] = parts[2].Equals("yes", StringComparison.OrdinalIgnoreCase);
            }
        }
        return map;
    }

    private void AddQuickActionItem(string label, string actionLabel, Func<Task> action, Func<Task>? shiftAction = null, string? shiftActionTip = null, string? iconSource = null, string? trailingIconSource = null, string? shiftActionLabel = null, Func<Task>? ctrlShiftAction = null, string? ctrlShiftActionLabel = null)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"),
            ColumnSpacing = 10.67,
            MinHeight = 48,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        if (!string.IsNullOrWhiteSpace(iconSource))
        {
            row.Children.Add(new SvgIcon
            {
                Source = iconSource,
                Width = 21,
                Height = 21,
                Foreground = Voltrix.Shared.AccentTheme.Solid(),
                StrokeThicknessOverride = 1.8,
                StretchMode = SvgStretchMode.RawViewBox,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
        }
        var itemLabel = new MarqueeTextBlock
        {
            Text = label,
            Foreground = Voltrix.Shared.AccentTheme.Solid(),
            FontSize = 14.2,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(itemLabel, 1);
        row.Children.Add(itemLabel);

        if (!string.IsNullOrWhiteSpace(trailingIconSource))
        {
            row.Children.Add(new SvgIcon
            {
                Source = trailingIconSource,
                Width = 16,
                Height = 16,
                Foreground = Voltrix.Shared.AccentTheme.Solid(),
                StrokeThicknessOverride = 1.8,
                StretchMode = SvgStretchMode.RawViewBox,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            Grid.SetColumn(row.Children[^1], 2);
        }

        // Long labels (Unpair + Disconnect) scroll as a marquee while the button is hovered; short ones just fit.
        var actionText = new MarqueeTextBlock { Text = actionLabel, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var actionButton = new Button
        {
            Content = actionText,
            Classes = { "quick-panel-connect" },
            MaxWidth = 128,
            MinWidth = 76,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
        };
        actionButton.Classes.Set("selected", actionLabel is "Selected" or "Default" or "Active");
        if (shiftActionTip is not null)
            ToolTip.SetTip(actionButton, shiftActionTip);
        actionButton.Click += async (_, _) =>
        {
            await action();
        };
        if (shiftAction is not null || ctrlShiftAction is not null)
        {
            actionButton.AddHandler(InputElement.PointerPressedEvent, async (_, e) =>
            {
                if (ctrlShiftAction is not null &&
                    (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) == (KeyModifiers.Control | KeyModifiers.Shift))
                {
                    e.Handled = true;
                    await ctrlShiftAction();
                    return;
                }
                if (shiftAction is not null && (e.KeyModifiers & KeyModifiers.Shift) != 0)
                {
                    e.Handled = true;
                    await shiftAction();
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);

            if ((shiftAction is not null && shiftActionLabel is not null) ||
                (ctrlShiftAction is not null && ctrlShiftActionLabel is not null))
            {
                var pointerOver = false;
                void UpdateLabel(bool shiftDown, bool ctrlDown)
                {
                    if (pointerOver && shiftDown && ctrlDown && ctrlShiftAction is not null && ctrlShiftActionLabel is not null)
                        actionText.Text = ctrlShiftActionLabel;
                    else if (pointerOver && shiftDown && shiftAction is not null && shiftActionLabel is not null)
                        actionText.Text = shiftActionLabel;
                    else
                        actionText.Text = actionLabel;
                }
                actionButton.PointerEntered += (_, e) =>
                {
                    pointerOver = true;
                    UpdateLabel(
                        _shiftModifierDown || (e.KeyModifiers & KeyModifiers.Shift) != 0,
                        _ctrlModifierDown || (e.KeyModifiers & KeyModifiers.Control) != 0);
                };
                actionButton.PointerExited += (_, _) =>
                {
                    pointerOver = false;
                    UpdateLabel(false, false);
                };
                _shiftActionButtonUpdates.Add((shiftDown, ctrlDown) => UpdateLabel(pointerOver && shiftDown, pointerOver && ctrlDown));
            }
        }
        Grid.SetColumn(actionButton, 3);
        row.Children.Add(actionButton);

        var item = new Border
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Padding = new Thickness(5, 0),
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 10),
            Transitions = QuickPanelRowTransitions(),
            Child = row
        };
        ((TranslateTransform)item.RenderTransform!).Transitions = QuickPanelRowTransitions();
        AddAnimatedQuickPanelRow(item);
    }

    private static Transitions QuickPanelRowTransitions() => new()
    {
        new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() }
    };

    private void AddAnimatedQuickPanelRow(Border item)
    {
        ((TranslateTransform)item.RenderTransform!).Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() }
        };
        var rowIndex = QuickPanelItems.Children.Count;
        QuickPanelItems.Children.Add(item);
        if (_liveRefresh)       // a live update swaps rows in place, without the entrance animation
        {
            item.Opacity = 1;
            ((TranslateTransform)item.RenderTransform!).Y = 0;
            return;
        }
        _ = AnimateQuickPanelRowAsync(item, rowIndex);
    }

    private async Task AnimateQuickPanelRowAsync(Border item, int index)
    {
        await Task.Delay(Math.Min(index, 12) * 35 + 16);
        if (!QuickPanelItems.Children.Contains(item)) return;
        item.Opacity = 1;
        ((TranslateTransform)item.RenderTransform!).Y = 0;
    }

    private async void QuickPanelToggle_Click(object? sender, RoutedEventArgs e)
    {
        if (_quickPanelCommandRunning || _quickPanelKind is not ("wifi" or "bluetooth")) return;
        var kind = _quickPanelKind;
        _quickPanelCommandRunning = true;
        try
        {
            var enabled = QuickPanelToggle.IsChecked == true;
            if (kind == "wifi") await RunCommandAsync("nmcli", "radio", "wifi", enabled ? "on" : "off");
            else if (enabled)
            {
                // BlueZ cannot power an adapter while its rfkill soft block is
                // set. Clear that block first, then retry through the adapter
                // startup window instead of leaving the switch stuck off.
                await RunCommandAsync("rfkill", "unblock", "bluetooth");
                for (var attempt = 0; attempt < 4; attempt++)
                {
                    await Task.Delay(attempt == 0 ? 200 : 350);
                    await RunCommandAsync("bluetoothctl", "power", "on");
                    await Task.Delay(200);
                    var power = await RunCommandAsync("bluetoothctl", "show");
                    if (power.Contains("Powered: yes", StringComparison.OrdinalIgnoreCase)) break;
                }
            }
            else
            {
                await RunCommandAsync("bluetoothctl", "power", "off");
            }
            if (_quickPanelKind != kind) return;
            await Task.Delay(250);
            if (_quickPanelKind == kind)
            {
                await RefreshQuickPanelAsync();
                if (kind == "bluetooth" && enabled) await RescanBluetoothAsync();
            }
        }
        finally { _quickPanelCommandRunning = false; }
    }

    private async void QuickPanelFooter_Click(object? sender, RoutedEventArgs e)
    {
        var kind = _quickPanelKind;
        if (kind == "settings")
        {
            CloseQuickPanel();
            SettingsButton_Click(sender, e);
            return;
        }
        if (kind == "wifi")
        {
            QuickPanelState.Text = "Scanning…";
            await RunCommandAsync("vlt.scanner", "scan", "wifi");
            if (_quickPanelKind == kind)
            {
                await Task.Delay(800);
                await RefreshQuickPanelAsync();
            }
        }
        else if (kind == "bluetooth") await RescanBluetoothAsync();
        else if (kind == "monitors")
        {
            await RefreshQuickPanelAsync();
        }
        else if (kind == "hardware")
        {
            await RefreshQuickPanelAsync();
        }
        else await RunCommandAsync("gnome-control-center", "power");
    }

    private async Task RefreshCompletedDeviceScanAsync()
    {
        _deviceScanRefreshRunning = true;
        try
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (runtime is null) return;
            var kind = _quickPanelKind;
            var stamp = File.GetLastWriteTimeUtc(Path.Combine(runtime, $"voltrix-{kind}-scan-completed"));
            if (stamp == _deviceScanStamp || _bluetoothPairingRunning) return;
            _deviceScanStamp = stamp;
            if (kind == "bluetooth")
            {
                var devices = await RunCommandAsync("bluetoothctl", "devices");
                foreach (Match match in Regex.Matches(devices, @"Device ([0-9A-Fa-f:]{17})"))
                    _nearbyBluetoothAddresses.Add(match.Groups[1].Value);
            }
            if (_quickPanelKind == kind) await RefreshQuickPanelAsync();
        }
        finally { _deviceScanRefreshRunning = false; }
    }

    private async Task RescanBluetoothAsync()
    {
        if (_quickPanelKind != "bluetooth" || QuickPanelToggle.IsChecked != true || _bluetoothScanRunning || _bluetoothPairingRunning) return;
        _bluetoothScanRunning = true;
        var generation = _quickPanelRefreshGeneration;
        QuickPanelState.Text = "Scanning…";
        var before = await RunCommandAsync("bluetoothctl", "devices");
        try
        {
            var scan = await RunCommandAsync("vlt.scanner", "scan", "bluetooth");
            var after = await RunCommandAsync("bluetoothctl", "devices");
            if (_quickPanelKind != "bluetooth" || generation != _quickPanelRefreshGeneration) return;
            _nearbyBluetoothAddresses.Clear();
            foreach (Match match in Regex.Matches(scan, @"\b(?:Device|dev_)\s+([0-9A-Fa-f:]{17})\b"))
                _nearbyBluetoothAddresses.Add(match.Groups[1].Value);
            var previous = Regex.Matches(before, @"\bDevice\s+([0-9A-Fa-f:]{17})\b")
                .Select(match => match.Groups[1].Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in Regex.Matches(after, @"\bDevice\s+([0-9A-Fa-f:]{17})\b"))
                if (!previous.Contains(match.Groups[1].Value)) _nearbyBluetoothAddresses.Add(match.Groups[1].Value);
            _quickPanelRowsSignature = "";
            await RefreshQuickPanelAsync();
        }
        finally
        {
            _bluetoothScanRunning = false;
        }
    }

    private async Task<List<(string Address, string Name)>> FindBluetoothAudioWithoutSinkAsync(List<AudioDevice> sinks)
    {
        var missing = new List<(string Address, string Name)>();
        var connected = await RunCommandAsync("bluetoothctl", "devices", "Connected");
        foreach (var line in connected.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line, @"^Device\s+([0-9A-Fa-f:]{17})\s+(.*)$");
            if (!match.Success) continue;
            var address = match.Groups[1].Value;
            var info = await RunCommandAsync("bluetoothctl", "info", address);
            var isAudio = Regex.IsMatch(info, @"Icon:\s*audio-") || info.Contains("Audio Sink", StringComparison.OrdinalIgnoreCase);
            if (!isAudio) continue;
            var token = address.Replace(':', '_');
            if (sinks.Any(sink => sink.Name.Contains(token, StringComparison.OrdinalIgnoreCase))) continue;
            missing.Add((address, match.Groups[2].Value.Trim()));
        }
        return missing;
    }

    private async Task ReconnectBluetoothAudioAsync(string address)
    {
        var token = address.Replace(':', '_');
        // A card without a usable profile only needs one selected; otherwise reconnect the device so
        // WirePlumber sees it appear and creates the card and sink.
        var cards = await RunCommandAsync("pactl", "list", "short", "cards");
        var card = cards.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .FirstOrDefault(fields => fields.Length > 1 && fields[1].Contains(token, StringComparison.OrdinalIgnoreCase))?[1];
        if (card is not null)
        {
            await RunCommandAsync("pactl", "set-card-profile", card, "a2dp-sink");
            await Task.Delay(800);
            return;
        }
        await RunCommandAsync("bluetoothctl", "disconnect", address);
        await Task.Delay(1200);
        await RunCommandAsync("bluetoothctl", "connect", address);
        await Task.Delay(2500);
        // Still no card: WirePlumber's Bluetooth monitor has lost its endpoints (for example after bluetoothd restarted).
        // Restarting it makes it re-register and pick the connected device up.
        if (!(await RunCommandAsync("pactl", "list", "short", "cards")).Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            await RunCommandAsync("systemctl", "--user", "restart", "wireplumber");
            await Task.Delay(3500);
        }
    }

    private async Task<string> RunCommandAsync(string command, params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo(command) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return "";
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(command == "vlt.hardware" ? 15 : command == "bluetoothctl" ? 20 : 4)); }
            catch (TimeoutException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return "";
            }
            var output = await outputTask;
            _ = await errorTask;
            return process.ExitCode == 0 ? output : "";
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { return ""; }
    }

    private async Task<(bool Success, string Output)> PairBluetoothDeviceAsync(string address)
    {
        if (_bluetoothPairingRunning) return (false, "A pairing request is already in progress.");
        _bluetoothPairingRunning = true;
        Process? process = null;
        try
        {
            var start = new ProcessStartInfo("bluetoothctl")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };
            start.Environment["LC_ALL"] = "C";
            foreach (var arg in new[] { "--agent", "KeyboardDisplay" })
                start.ArgumentList.Add(arg);

            process = Process.Start(start);
            if (process is null) return (false, "Bluetooth service did not start.");
            var output = new System.Text.StringBuilder();
            var agentReady = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pairingFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stdout = ReadBluetoothPairOutputAsync(process, output, agentReady, pairingFinished);
            var stderr = process.StandardError.ReadToEndAsync();
            await agentReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
            await process.StandardInput.WriteLineAsync("default-agent");
            await process.StandardInput.WriteLineAsync("pairable on");
            // Keep discovery owned by this agent while pairing; short-lived
            // rescans otherwise leave cached devices unavailable to BlueZ.
            await process.StandardInput.WriteLineAsync("scan on");
            await process.StandardInput.FlushAsync();
            await Task.Delay(2000);
            await process.StandardInput.WriteLineAsync($"pair {address}");
            await process.StandardInput.FlushAsync();

            var paired = await pairingFinished.Task.WaitAsync(TimeSpan.FromSeconds(90));
            await process.StandardInput.WriteLineAsync("scan off");
            await process.StandardInput.WriteLineAsync("quit");
            await process.StandardInput.FlushAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await stdout;
            output.AppendLine(await stderr);
            var result = Regex.Replace(output.ToString(), @"\[[0-?]*[ -/]*[@-~]", "").Replace("\r", "");
            var logDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state", "voltrix");
            try
            {
                Directory.CreateDirectory(logDirectory);
                await File.WriteAllTextAsync(Path.Combine(logDirectory, "bluetooth-pair.log"), result);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return (paired, result);
        }
        catch (TimeoutException)
        {
            try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (false, "Pairing timed out.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            return (false, ex.Message);
        }
        finally
        {
            _bluetoothPairingRunning = false;
            process?.Dispose();
        }
    }

    private async Task ReadBluetoothPairOutputAsync(
        Process process,
        System.Text.StringBuilder output,
        TaskCompletionSource<bool> agentReady,
        TaskCompletionSource<bool> pairingFinished)
    {
        var pending = new System.Text.StringBuilder();
        var buffer = new char[512];
        while (true)
        {
            var count = await process.StandardOutput.ReadAsync(buffer.AsMemory());
            if (count == 0) break;
            var chunk = new string(buffer, 0, count);
            output.Append(chunk);
            pending.Append(chunk);
            var text = pending.ToString();

            if (text.Contains("Agent registered", StringComparison.OrdinalIgnoreCase))
                agentReady.TrySetResult(true);
            if (text.Contains("Pairing successful", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Paired: yes", StringComparison.OrdinalIgnoreCase))
                pairingFinished.TrySetResult(true);
            if (text.Contains("Failed to pair", StringComparison.OrdinalIgnoreCase)
                || text.Contains("AuthenticationCanceled", StringComparison.OrdinalIgnoreCase))
                pairingFinished.TrySetResult(false);

            if (text.Contains("Accept pairing", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Authorize service", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Request authorization", StringComparison.OrdinalIgnoreCase))
            {
                var accepted = await RequestBluetoothPairResponseAsync(
                    "Allow this Bluetooth device to pair or authorize its requested service?", confirmation: true);
                await process.StandardInput.WriteLineAsync(accepted ? "yes" : "no");
                await process.StandardInput.FlushAsync();
                pending.Clear();
            }
            else if (text.Contains("Confirm passkey", StringComparison.OrdinalIgnoreCase))
            {
                var passkey = new string(text.Skip(text.IndexOf("Confirm passkey", StringComparison.OrdinalIgnoreCase) + "Confirm passkey".Length)
                    .TakeWhile(character => !char.IsLetter(character))
                    .Where(char.IsDigit).ToArray());
                var accepted = await RequestBluetoothPairResponseAsync(
                    $"Confirm that the keyboard shows passkey {passkey}.", confirmation: true);
                await process.StandardInput.WriteLineAsync(accepted ? "yes" : "no");
                await process.StandardInput.FlushAsync();
                pending.Clear();
            }
            else if (text.Contains("Enter passkey", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Enter PIN", StringComparison.OrdinalIgnoreCase))
            {
                var value = await RequestBluetoothPairValueAsync(text);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    await process.StandardInput.WriteLineAsync(value);
                    await process.StandardInput.FlushAsync();
                }
                pending.Clear();
            }
            else if (text.Contains("Passkey:", StringComparison.OrdinalIgnoreCase))
            {
                var marker = text.IndexOf("Passkey:", StringComparison.OrdinalIgnoreCase) + "Passkey:".Length;
                var passkey = new string(text[marker..].TakeWhile(character => !char.IsLetter(character))
                    .Where(char.IsDigit).ToArray());
                if (passkey.Length < 6) continue;
                Dispatcher.UIThread.Post(() =>
                {
                    QuickPanelState.Text = "Type the passkey on your Bluetooth keyboard";
                    QuickPanelSummary.Text = $"Passkey: {passkey} — type it on the keyboard and press Enter.";
                });
                pending.Clear();
            }
            else
            {
                if (text.Contains("Agent registered", StringComparison.OrdinalIgnoreCase))
                    pending.Clear();
            }
        }
        if (!pairingFinished.Task.IsCompleted)
            pairingFinished.TrySetResult(false);
    }

    private Task<bool> RequestBluetoothPairResponseAsync(string message, bool confirmation)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            QuickPanelState.Text = "Bluetooth confirmation required";
            QuickPanelSummary.Text = message;
            var buttons = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
            };
            var confirm = new Button { Content = confirmation ? "Confirm" : "Continue", Classes = { "quick-panel-connect" } };
            confirm.Click += (_, _) => completion.TrySetResult(true);
            var cancel = new Button { Content = "Cancel", Classes = { "quick-panel-connect" } };
            cancel.Click += (_, _) => completion.TrySetResult(false);
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            QuickPanelItems.Children.Clear();
            QuickPanelItems.Children.Add(buttons);
        });
        return completion.Task;
    }

    private Task<string?> RequestBluetoothPairValueAsync(string prompt)
    {
        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(() =>
        {
            QuickPanelState.Text = "Bluetooth passkey required";
            QuickPanelSummary.Text = prompt;
            var entry = new TextBox { PlaceholderText = "Enter passkey or PIN", MaxLength = 16 };
            var submit = new Button { Content = "Continue", Classes = { "quick-panel-connect" } };
            submit.Click += (_, _) => completion.TrySetResult(entry.Text?.Trim());
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(entry);
            row.Children.Add(submit);
            QuickPanelItems.Children.Clear();
            QuickPanelItems.Children.Add(row);
            entry.Focus();
        });
        return completion.Task;
    }

    private static string? SafeRead(string path)
    {
        try { return File.ReadAllText(path).Trim(); }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private bool? _wasAcPlugged;

    private static bool IsAcPlugged(bool batteryCharging)
    {
        if (batteryCharging) return true;
        if (!Directory.Exists("/sys/class/power_supply")) return false;
        foreach (var dir in Directory.GetDirectories("/sys/class/power_supply"))
        {
            var type = SafeRead(Path.Combine(dir, "type"));
            if (!string.Equals(type, "Mains", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(type, "USB", StringComparison.OrdinalIgnoreCase))
                continue;
            if (SafeRead(Path.Combine(dir, "online")) == "1") return true;
        }
        return false;
    }

    private static void PlayAudioEvent(string eventName)
    {
        try
        {
            var helper = File.Exists("/usr/local/bin/vlt.audio")
                ? "/usr/local/bin/vlt.audio"
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "manager", "vlt.audio"));
            if (!File.Exists(helper)) return;
            Process.Start(new ProcessStartInfo
            {
                FileName = helper,
                ArgumentList = { "play", eventName },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
        }
        catch { }
    }

    private void StartPowerSupplyWatcher()
    {
        if (!OperatingSystem.IsLinux()) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "udevadm",
                    ArgumentList = { "monitor", "--udev", "--subsystem-match=power_supply" },
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                });
                if (proc is null) return;
                _powerSupplyWatcher = proc;
                while (!proc.HasExited)
                {
                    var line = await proc.StandardOutput.ReadLineAsync();
                    if (line is null) break;
                    if (line.StartsWith("UDEV", StringComparison.Ordinal))
                        Dispatcher.UIThread.Post(() => UpdateBatteryIcon());
                }
            }
            catch { }
        });
    }

    private static readonly IBrush SidebarInactiveTint = new SolidColorBrush(Color.Parse("#8A909E"));
    private bool _wifiIconActive;
    private bool _bluetoothIconActive;
    private bool _batteryIconActive;
    private bool _monitorIconActive;
    private bool _audioOutputIconActive = true;
    private bool _audioIconRefreshRunning;

    private static void SetSidebarIconTint(SvgIcon? icon, bool active, Button? button = null)
    {
        if (icon is not null)
            icon.Foreground = active ? Voltrix.Shared.AccentTheme.Solid() : SidebarInactiveTint;
        button?.Classes.Set("inactive", !active);
    }

    private void RefreshAllSidebarIconTints()
    {
        SetSidebarIconTint(WifiIcon, _wifiIconActive, NetworkButton);
        SetSidebarIconTint(BluetoothIcon, _bluetoothIconActive, BluetoothButton);
        SetSidebarIconTint(BatteryIcon, _batteryIconActive, BatteryButton);
        SetSidebarIconTint(MonitorsIcon, _monitorIconActive, MonitorsButton);
        SetSidebarIconTint(AudioIcon, _audioOutputIconActive, AudioButton);
    }

    private void UpdateMonitorIconTint()
    {
        var count = Screens?.All?.Count ?? 1;
        _monitorIconActive = count > 1;
        SetSidebarIconTint(MonitorsIcon, _monitorIconActive, MonitorsButton);
    }

    private async Task UpdateAudioIconTintAsync()
    {
        if (_audioIconRefreshRunning) return;
        _audioIconRefreshRunning = true;
        try
        {
            var output = await RunCommandAsync("wpctl", "get-volume", "@DEFAULT_AUDIO_SINK@");
            var muted = output.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase);
            _audioOutputIconActive = !muted;
            SetSidebarIconTint(AudioIcon, _audioOutputIconActive, AudioButton);
        }
        finally
        {
            _audioIconRefreshRunning = false;
        }
    }

    private void UpdateBatteryIcon(string? batteryPath = null, string? capacity = null, string? status = null)
    {
        batteryPath ??= Directory.Exists("/sys/class/power_supply")
            ? Directory.GetDirectories("/sys/class/power_supply").FirstOrDefault(path => File.Exists(Path.Combine(path, "capacity")))
            : null;
        capacity ??= batteryPath is not null ? SafeRead(Path.Combine(batteryPath, "capacity")) : null;
        status ??= batteryPath is not null ? SafeRead(Path.Combine(batteryPath, "status")) : null;

        var charging = status?.Equals("Charging", StringComparison.OrdinalIgnoreCase) == true;
        _batteryIconActive = charging;
        SetSidebarIconTint(BatteryIcon, _batteryIconActive, BatteryButton);
        var plugged = IsAcPlugged(charging);
        if (_wasAcPlugged == false && plugged && DisplayIndex == 0)
            PlayAudioEvent("charging");
        _wasAcPlugged = plugged;

        if (!int.TryParse(capacity, out var percent))
        {
            const string fallback = "Assets/quick-settings/xoeris_battery.svg";
            if (_lastBatteryIcon != fallback)
            {
                _lastBatteryIcon = fallback;
                BatteryIcon.Source = fallback;
            }
            return;
        }

        percent = Math.Clamp(percent, 0, 100);
        var level = Math.Clamp((int)Math.Round(percent / 10d, MidpointRounding.AwayFromZero), 0, 10);
        var icon = (charging || plugged) ? $"xoeris_battery_charge_{level}_bar.svg" : $"xoeris_battery_{level}_bar.svg";
        var source = $"avares://VoltDsk/Assets/quick-settings/{icon}";
        if (_lastBatteryIcon != source)
        {
            _lastBatteryIcon = source;
            BatteryIcon.Source = source;
        }
        if (SystemQuickPanel.IsVisible && _quickPanelKind == "battery")
        {
            QuickPanelState.Text = $"Remaining: {percent}%";
            QuickPanelSummary.Text = status == "Full" ? "Fully charged!" : status ?? "Power status unavailable";
        }
    }

    private int _lastWifiSignalLevel = 4;

    private async Task UpdateWifiIconAsync()
    {
        var radio = (await RunCommandAsync("nmcli", "radio", "wifi")).Trim();
        var active = radio.Equals("enabled", StringComparison.OrdinalIgnoreCase);
        var output = active ? await RunCommandAsync("nmcli", "-t", "-f", "IN-USE,SIGNAL", "dev", "wifi", "list", "--rescan", "no") : "";
        var devStatus = active ? await RunCommandAsync("nmcli", "-t", "-f", "TYPE,STATE", "dev") : "";
        var deviceConnected = active && devStatus.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Any(line => line.StartsWith("wifi:connected", StringComparison.OrdinalIgnoreCase));
        UpdateWifiIconFromNetworks(active, output, signalFieldIndex: 1, deviceConnected: deviceConnected);
    }

    private void UpdateWifiIconFromNetworks(bool enabled, string output, int signalFieldIndex = 1, bool deviceConnected = false)
    {
        var level = 0;
        var foundActiveAp = false;
        if (enabled)
        {
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var fields = line.Split(':');
                if (fields.ElementAtOrDefault(0) != "*") continue;
                foundActiveAp = true;
                if (int.TryParse(fields.ElementAtOrDefault(signalFieldIndex)?.Trim(), out var signal))
                    level = signal switch { >= 76 => 4, >= 51 => 3, >= 26 => 2, > 0 => 1, _ => 0 };
                break;
            }
        }

        var connected = enabled && (foundActiveAp || deviceConnected);
        if (connected)
        {
            if (level > 0) _lastWifiSignalLevel = level;
            else level = Math.Clamp(_lastWifiSignalLevel, 1, 4);
        }

        _wifiIconActive = connected;
        SetSidebarIconTint(WifiIcon, _wifiIconActive, NetworkButton);

        var icon = level switch
        {
            1 => "xoeris_wifi_1_bar.svg",
            2 => "xoeris_wifi_2_bar.svg",
            3 => "xoeris_wifi_3_bar.svg",
            4 => "xoeris_wifi_4_bar.svg",
            _ => "xoeris_wifi_0_bar.svg"
        };
        WifiIcon.Source = $"avares://VoltDsk/Assets/quick-settings/{icon}";
    }

    private void PowerButton_Click(object? sender, RoutedEventArgs e)
    {
        CloseQuickPanel();
        if (PowerOverlay.IsVisible)
            _ = HidePowerOverlayAsync();
        else
            ShowPowerOverlay();
    }

    private void SettingsButton_Click(object? sender, RoutedEventArgs e)
    {
        CloseQuickPanel();
        Launch(CreateSettingsApp());
    }

    private void ShowPowerOverlay()
    {
        var generation = ++_powerOverlayTransitionGeneration;
        // The captured desktop is only there in the CPU blur modes. In realtime (GPU) blur there is none: the old fallback drew the raw
        // wallpaper file stretched over the whole screen (wrong aspect) and its opaque image hid the compositor's blur behind the card.
        PowerBackdrop.Source = CapturedBackdropOrNull();
        PowerPanel.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
        PowerOverlay.Opacity = 1;
        PowerOverlay.IsVisible = true;
        var powerAnchor = this.FindControl<Control>("PowerButton") ?? (Control)HardwareButton;
        MorphAnimator.MorphOpen(powerAnchor, PowerPanel, DesktopRoot);
    }

    private Task HidePowerOverlayAsync()
    {
        if (CaptureUiFrozen) return Task.CompletedTask;
        if (!PowerOverlay.IsVisible) return Task.CompletedTask;
        var generation = ++_powerOverlayTransitionGeneration;
        var tcs = new TaskCompletionSource();
        var powerAnchor = this.FindControl<Control>("PowerButton") ?? (Control)HardwareButton;
        MorphAnimator.MorphClose(PowerPanel, powerAnchor, DesktopRoot, () =>
        {
            if (generation == _powerOverlayTransitionGeneration)
            {
                PowerOverlay.IsVisible = false;
                PowerBackdrop.Source = null;
                PowerPanel.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
            }
            tcs.TrySetResult();
        });
        return tcs.Task;
    }

    private void PowerOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsFromPanel(e.Source, PowerPanel)) _ = HidePowerOverlayAsync();
    }

    private async void PowerAction_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string action }) return;
        _ = HidePowerOverlayAsync();
        if (action == "lock") { LockButton_Click(sender, e); return; }
        if (action == "logout")
        {
            var path = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET");
            if (!string.IsNullOrWhiteSpace(path))
            {
                using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try {
                    await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(path), timeout.Token);
                    await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes("logout"), System.Net.Sockets.SocketFlags.None, timeout.Token);
                } catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException) { }
            }
            return;
        }
        if (action == "update")
        {
            var updater = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Update.sh"));
            if (File.Exists(updater))
            {
                try { Process.Start(new ProcessStartInfo("/bin/sh", updater) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(updater)! }); }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return;
        }
        var argument = action switch { "suspend" => "suspend", "reboot" => "reboot", "poweroff" => "poweroff", _ => null };
        if (argument is not null) await RunCommandAsync("systemctl", argument);
    }

    private void LoadApps()
    {
        _allApps.Clear();
        foreach (var entry in Voltrix.AppRegistry.DesktopAppRegistry.Load())
        {
            var item = DesktopApp.Parse(entry);
            // An Android (Waydroid) app with the same name as a Voltrix app (Musify, Filewave) must not take its place, whatever the load order.
            if (item is not null && item.Id.StartsWith("voltrix-", StringComparison.OrdinalIgnoreCase))
                _allApps.RemoveAll(existing => existing.Id.StartsWith("waydroid.", StringComparison.OrdinalIgnoreCase) && existing.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
            if (item is not null && !_allApps.Any(existing => existing.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase))) _allApps.Add(item);
        }

        if (!_allApps.Any(app => app.Id.Equals("voltrix-settings.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateSettingsApp());
        if (!_allApps.Any(app => app.Name.Equals("Filewave", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateFilewaveApp());
        if (!_allApps.Any(app => app.Id.Equals("voltrix-terminal.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateTerminalApp());
        // VoltMsc is Musify here; a separately installed Musify with its own desktop entry takes this place instead.
        DesktopIconResolver.MusifyIsVoltMsc = !_allApps.Any(app =>
            app.Name.Equals("Musify", StringComparison.OrdinalIgnoreCase)
            && !app.Id.Equals("voltrix-musify.desktop", StringComparison.OrdinalIgnoreCase));
        if (!_allApps.Any(app => app.Name.Equals("Musify", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-musify.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateMusifyApp());
        if (!_allApps.Any(app => app.Name.Equals("Aurevia", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-aurevia.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateAureviaApp());
        if (!_allApps.Any(app => app.Name.Equals("Medialux", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-medialux.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateMedialuxApp());
        if (!_allApps.Any(app => app.Name.Equals("XoArx", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-arx.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateArxApp());
        if (!_allApps.Any(app => app.Name.Equals("HIDE", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-hide.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateHideApp());
        if (!_allApps.Any(app => app.Name.Equals("HIDE-Lite", StringComparison.OrdinalIgnoreCase) || app.Id.Equals("voltrix-hide-lite.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateHideLiteApp());
        if (!_allApps.Any(app => app.Id.Equals("voltrix-ariasphere.desktop", StringComparison.OrdinalIgnoreCase)))
            _allApps.Add(CreateAriasphereApp());

        _allApps.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        LoadDockPins();
        LoadDockOrder();
        UpdateDockApps();
        ApplyDrawerFilter(resetScroll: false);   // a refresh, not a new search: keep the drawer where it is

    }

    private void UpdateDockApps()
    {
        foreach (var app in _allApps)
        {
            app.IsPinned = _pinnedAppIds.Contains(app.Id, StringComparer.OrdinalIgnoreCase);
            var matches = _dockWindows.Where(window => MatchesApp(app, window.AppId)).ToList();
            app.Tasks = matches.Select(window => new DockTask(window.FrameId, window.Title, window.IsMinimized, window.IsMinimizing, window.IsActive))
                .OrderByDescending(task => task.IsActive).ThenBy(task => task.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
            var tracked = matches.FirstOrDefault(window => window.IsActive) ??
                          matches.FirstOrDefault(window => window.IsMinimized) ??
                          matches.FirstOrDefault(window => window.IsMinimizing) ?? matches.LastOrDefault();
            app.IsRunning = tracked is not null;
            app.IsMinimized = tracked?.IsMinimized ?? false;
            app.IsMinimizing = tracked?.IsMinimizing ?? false;
            app.RunningFrameId = tracked?.FrameId;
        }
        var selected = _pinnedAppIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => _allApps.FirstOrDefault(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? ResolveSteamPinnedApp(id))
            .Where(app => app is not null)
            .Cast<DesktopApp>()
            .ToList();
        foreach (var window in _dockWindows)
        {
            var app = selected.FirstOrDefault(candidate => MatchesApp(candidate, window.AppId))
                ?? _allApps.FirstOrDefault(candidate => MatchesApp(candidate, window.AppId));
            if (app is null)
            {
                string label;
                if (window.AppId.StartsWith("steam_app_", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(window.Title) &&
                    !window.Title.Equals("Untitled window", StringComparison.OrdinalIgnoreCase))
                {
                    label = window.Title.Trim();
                }
                else
                {
                    label = window.AppId.Split(['.', '/', '-'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? window.AppId;
                    label = label.Length == 0 ? "Application" : char.ToUpperInvariant(label[0]) + label[1..];
                }
                var icon = DesktopIconResolver.LoadForAppId(window.AppId);
                var exec = "";
                if (window.AppId.StartsWith("steam_app_", StringComparison.OrdinalIgnoreCase))
                {
                    var steamId = window.AppId["steam_app_".Length..].Trim();
                    if (!string.IsNullOrEmpty(steamId)) exec = $"steam steam://rungameid/{steamId}";
                }
                app = new DesktopApp(window.AppId, "", label, exec, [], "Application", "Open application", "✦", icon)
                {
                    IsPinned = _pinnedAppIds.Contains(window.AppId, StringComparer.OrdinalIgnoreCase)
                };
                var related = _dockWindows.Where(item => item.AppId.Equals(window.AppId, StringComparison.OrdinalIgnoreCase)).ToList();
                app.Tasks = related.Select(item => new DockTask(item.FrameId, item.Title, item.IsMinimized, item.IsMinimizing, item.IsActive))
                    .OrderByDescending(task => task.IsActive).ThenBy(task => task.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                var tracked = related.FirstOrDefault(item => item.IsActive) ??
                              related.FirstOrDefault(item => item.IsMinimized) ??
                              related.FirstOrDefault(item => item.IsMinimizing) ?? related.Last();
                app.IsRunning = true;
                app.IsMinimized = tracked.IsMinimized;
                app.IsMinimizing = tracked.IsMinimizing;
                app.RunningFrameId = tracked.FrameId;
            }
            if (!selected.Any(item => item.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)))
                selected.Add(app);
        }
        // Built-in apps live in MiniDock: their running tasks show on the MiniDock icon, never as separate Dock icons.
        selected.RemoveAll(IsMiniDockApp);
        // FavDock is separate from the Dock: an app kept in FavDock (pinned or running) shows there and never as a Dock icon.
        selected.RemoveAll(app => IsFav(app.Id));
        var addedToOrder = false;
        foreach (var app in selected)
        {
            if (AddDockOrderId(app.Id) && _allApps.Any(known => known.Id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)))
                addedToOrder = true;
        }
        // Pinned apps keep their saved (draggable) order on the left. Everything else is a running app that is not pinned: those
        // follow in the order they were opened, so a new app always appears at the right and never among the pinned ones, even
        // if it sat somewhere else in the saved order the last time it ran.
        var pinned = selected.Where(app => _pinnedAppIds.Contains(app.Id, StringComparer.OrdinalIgnoreCase))
            .OrderBy(app => _dockOrderAppIds.FindIndex(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase))).ToList();
        var unpinned = selected.Except(pinned).ToList();
        _dockOpenOrder.RemoveAll(id => !unpinned.Any(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)));
        // Apps already running when the Dock starts (or unpinned just now) are ordered by their oldest window, which has the lowest frame id.
        foreach (var app in unpinned.Where(app => !_dockOpenOrder.Contains(app.Id, StringComparer.OrdinalIgnoreCase))
                     .OrderBy(app => _dockWindows.Where(window => MatchesApp(app, window.AppId) || window.AppId.Equals(app.Id, StringComparison.OrdinalIgnoreCase))
                         .Select(window => window.FrameId).DefaultIfEmpty(ulong.MaxValue).Min()))
            _dockOpenOrder.Add(app.Id);
        selected = pinned.Concat(unpinned.OrderBy(app => _dockOpenOrder.FindIndex(id => id.Equals(app.Id, StringComparison.OrdinalIgnoreCase)))).ToList();
        if (addedToOrder) SaveDockOrder();
        SetDockApps(selected);
        RefreshMiniDockApps();
        RefreshFavDockApps();
        ApplyDrawerFilter(resetScroll: false);   // a refresh, not a new search: keep the drawer where it is
    }

    private DesktopApp? ResolveSteamPinnedApp(string id)
    {
        if (!id.StartsWith("steam_app_", StringComparison.OrdinalIgnoreCase)) return null;
        var steamId = id["steam_app_".Length..].Trim();
        if (string.IsNullOrEmpty(steamId)) return null;

        string? label = _dockWindows.FirstOrDefault(w => w.AppId.Equals(id, StringComparison.OrdinalIgnoreCase))?.Title;
        if (string.IsNullOrWhiteSpace(label) || label.Equals("Untitled window", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var manifest = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".local", "share", "Steam", "steamapps", $"appmanifest_{steamId}.acf");
                if (File.Exists(manifest))
                {
                    foreach (var line in File.ReadLines(manifest))
                    {
                        var trimmed = line.Trim();
                        if (trimmed.StartsWith("\"name\"", StringComparison.OrdinalIgnoreCase))
                        {
                            var parts = trimmed.Split('"');
                            if (parts.Length >= 4 && !string.IsNullOrWhiteSpace(parts[3]))
                            {
                                label = parts[3].Trim();
                                break;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        label = string.IsNullOrWhiteSpace(label) ? $"Steam Game {steamId}" : label.Trim();
        var icon = DesktopIconResolver.LoadForAppId(id);
        var app = new DesktopApp(id, "", label, $"steam steam://rungameid/{steamId}", [], "Game", "Launch Steam game", "✦", icon)
        {
            IsPinned = true
        };
        var matches = _dockWindows.Where(w => w.AppId.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        app.Tasks = matches.Select(w => new DockTask(w.FrameId, w.Title, w.IsMinimized, w.IsMinimizing, w.IsActive))
            .OrderByDescending(t => t.IsActive).ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        var tracked = matches.FirstOrDefault(w => w.IsActive) ??
                      matches.FirstOrDefault(w => w.IsMinimized) ??
                      matches.FirstOrDefault(w => w.IsMinimizing) ?? matches.LastOrDefault();
        app.IsRunning = tracked is not null;
        app.IsMinimized = tracked?.IsMinimized ?? false;
        app.IsMinimizing = tracked?.IsMinimizing ?? false;
        app.RunningFrameId = tracked?.FrameId;
        return app;
    }

    private static bool MatchesApp(DesktopApp app, string runtimeId)
    {
        static string Normalize(string value)
        {
            // Only drop real file suffixes: stripping any extension turned both Voltrix.Settings and Voltrix.Terminal into 'voltrix',
            // so the Terminal window was matched to the Settings app (Settings icon and label in the dock).
            var normalized = value.Trim();
            if (normalized.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) normalized = normalized[..^8];
            normalized = normalized.ToLowerInvariant();
            return normalized switch
            {
                "chromium-browser" or "google-chrome" or "google-chrome-stable" => "chromium",
                "opera-gx-stable" or "opera gx" or "operagx" => "opera-gx",
                _ => normalized
            };
        }
        var runtime = Normalize(runtimeId);
        var aliases = app.RuntimeAliases.Append(app.Id).Append(app.Name);
        return aliases.Select(Normalize).Where(alias => alias.Length > 0).Any(alias =>
            runtime.Equals(alias, StringComparison.Ordinal) ||
            runtime.EndsWith('.' + alias, StringComparison.Ordinal) ||
            alias.EndsWith('.' + runtime, StringComparison.Ordinal));
    }

    private void RefreshMaximizeBlur()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            var blurPath = Path.Combine(directory, $"maximize-blur-{DisplayIndex}");
            var text = File.Exists(blurPath) ? File.ReadAllText(blurPath).Trim() : "";
            var visible = text.Length > 0 && text != "0";
            _wallpaperBlurVisible = visible;
            if (_blurredWallpaperImage is not null)
            {
                var targetOpacity = visible && _blurredWallpaperBitmap is not null ? 1d : 0d;
                if (_blurredWallpaperImage.Opacity != targetOpacity)
                    _blurredWallpaperImage.Opacity = targetOpacity;
            }
        }
        catch (IOException) { }
        RequestAnimationFrame(_ => RefreshMaximizeBlur());
    }

    private void RefreshDockState()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try { _windowDragActive = File.Exists(Path.Combine(directory, "window-drag-active")); }
        catch (IOException) { _windowDragActive = false; }
        // Keep the pressed/clicked icon alive while cycling; replacing its
        // ItemsSource between press and release loses the next Click event.
        if (_dockReorderAppId is not null || Environment.TickCount64 - _dockCycleLastClick < 250) return;
        var path = Path.Combine(directory, $"dock-state-{DisplayIndex}.tsv");
        string state;
        try { state = File.Exists(path) ? File.ReadAllText(path) : ""; }
        catch (IOException) { return; }
        if (state == _dockStateSignature) return;
        _dockStateSignature = state;
        _dockWindows = state.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('\t'))
            .Where(fields => fields.Length >= 3 && ulong.TryParse(fields[0], out _) && !string.IsNullOrWhiteSpace(fields[1]))
            .Select(fields => new DockWindow(ulong.Parse(fields[0]), fields[1], fields[2] == "1", fields[2] == "2",
                fields.Length > 3 && fields[3] == "1", fields.Length > 4 ? string.Join(" ", fields.Skip(4)) : "Untitled window"))
            .ToList();
        var liveIds = _dockWindows.Select(window => window.FrameId).ToHashSet();
        _recentWindowOrder.RemoveAll(id => !liveIds.Contains(id));
        foreach (var id in _dockWindows.Select(window => window.FrameId)
                     .Where(id => !_recentWindowOrder.Contains(id)).OrderBy(id => id))
            _recentWindowOrder.Insert(0, id);
        var activeWindow = _dockWindows.FirstOrDefault(window => window.IsActive);
        if (activeWindow is not null)
        {
            _recentWindowOrder.Remove(activeWindow.FrameId);
            _recentWindowOrder.Insert(0, activeWindow.FrameId);
        }
        var activeFrameId = activeWindow?.FrameId;
        var focusChangedToApp = activeFrameId is not null && activeFrameId != _lastActiveDockFrameId;
        _lastActiveDockFrameId = activeFrameId;
        UpdateDockApps();
        var pointerKeepsDockVisible = _dockPointerHovered ||
            (_hasPointerPosition && IsPointerInDockKeepAliveArea(_lastPointerPosition));
        // With nothing focused and a window minimized the Dock is shown once, as a hint. It used to be re-shown on every tick; the pointer
        // logic hides it again 100 ms later, so opening the Drawer (which takes the focus) made the Dock flicker open and shut.
        var wantsDockHint = activeFrameId is null && !_drawerTargetVisible && !AppsDrawer.IsVisible &&
                            _dockWindows.Any(window => window.IsMinimized || window.IsMinimizing);
        if (focusChangedToApp && !pointerKeepsDockVisible && !_dockMenuOpen)
            SetDockVisible(false);
        else if (wantsDockHint && !_dockHintShown)
            SetDockVisible(true);
        _dockHintShown = wantsDockHint;
    }

    private bool _dockHintShown;

    // ---- Workspaces: the compositor owns them (windows of other workspaces are hidden); this draws the indicator and sends requests ----
    private const int WorkspacesPerPage = 2;
    private const double WorkspaceSlotPitch = 32.0; // 30px button + 2px spacing
    private static readonly Dictionary<int, int> _workspaceShapes = new();
    private int _workspaceCurrent;
    private int _workspaceCount;
    private double _workspaceScrollOffset;
    private readonly TranslateTransform _workspaceScrollTransform = new()
    {
        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new CubicEaseOut(),
            }
        }
    };
    private StackPanel? _workspaceScrollPanel;
    private int[] _workspaceOccupied = [];
    private string _workspaceSignature = "";
    private long _workspaceLightningSeq = -1;
    private readonly DispatcherTimer _workspaceLightningTimer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private bool _workspaceLightningTimerStarted;

    private static int GetWorkspaceShapeKind(int index)
    {
        if (_workspaceShapes.TryGetValue(index, out var kind)) return kind;
        int prev = index > 0 && _workspaceShapes.TryGetValue(index - 1, out var p) ? p : -1;
        int picked = Random.Shared.Next(5);
        if (picked == prev) picked = (picked + 1 + Random.Shared.Next(4)) % 5;
        _workspaceShapes[index] = picked;
        return picked;
    }

    private static Avalonia.Controls.Shapes.Shape CreateWorkspaceShape(int shapeKind, Avalonia.Media.IBrush accent, bool isCurrent, bool hasWindows)
    {
        var fill = isCurrent || hasWindows ? accent : Avalonia.Media.Brushes.Transparent;
        var opacity = isCurrent ? 1.0 : hasWindows ? 0.5 : 0.85;

        static Avalonia.Points RegularPolygon(int sides, double radius, double startAngleDeg)
        {
            var pts = new Avalonia.Points();
            const double cx = 9.0;
            // A triangle reaches only half its radius below its centre: move it down so it is centred like the others.
            var cy = sides == 3 ? 9.0 + radius / 4 : 9.0;
            for (var i = 0; i < sides; i++)
            {
                var rad = (startAngleDeg + i * (360.0 / sides)) * Math.PI / 180.0;
                pts.Add(new Point(cx + radius * Math.Cos(rad), cy + radius * Math.Sin(rad)));
            }
            return pts;
        }

        Avalonia.Controls.Shapes.Shape shape = shapeKind switch
        {
            // Triangle
            1 => new Avalonia.Controls.Shapes.Polygon
            {
                Width = 18, Height = 18,
                Points = RegularPolygon(3, 8.2, -90),
                StrokeJoin = Avalonia.Media.PenLineJoin.Round,
            },
            // Square
            2 => new Avalonia.Controls.Shapes.Rectangle
            {
                Width = 16, Height = 16, RadiusX = 1.5, RadiusY = 1.5,
            },
            // Hexagon
            3 => new Avalonia.Controls.Shapes.Polygon
            {
                Width = 18, Height = 18,
                Points = RegularPolygon(6, 8.0, -90),
                StrokeJoin = Avalonia.Media.PenLineJoin.Round,
            },
            // Octagon
            4 => new Avalonia.Controls.Shapes.Polygon
            {
                Width = 18, Height = 18,
                Points = RegularPolygon(8, 8.0, -67.5),
                StrokeJoin = Avalonia.Media.PenLineJoin.Round,
            },
            // Circle (0)
            _ => new Avalonia.Controls.Shapes.Ellipse
            {
                Width = 18, Height = 18,
            },
        };
        shape.Stroke = accent;
        shape.StrokeThickness = 2;
        shape.Fill = fill;
        shape.Opacity = opacity;
        return shape;
    }

    private void RefreshWorkspaces()
    {
        if (!_workspaceLightningTimerStarted)
        {
            _workspaceLightningTimerStarted = true;
            _workspaceLightningTimer.Tick += (_, _) => CheckWorkspaceLightning();
            _workspaceLightningTimer.Start();
        }
        CheckWorkspaceLightning();
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        string text;
        var perDisplayPath = Path.Combine(directory, $"workspace-state-{DisplayIndex}");
        var statePath = File.Exists(perDisplayPath) ? perDisplayPath : Path.Combine(directory, "workspace-state");
        try { text = File.ReadAllText(statePath); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        if (text == _workspaceSignature) return;
        _workspaceSignature = text;
        var fields = text.Trim().Split('\t');
        if (fields.Length != 3 || !int.TryParse(fields[0], out var current) || !int.TryParse(fields[1], out var count) || count < 1) return;
        _workspaceOccupied = fields[2].Split(',').Select(value => int.TryParse(value, out var n) ? n : 0).ToArray();
        var prevCurrent = _workspaceCurrent;
        var prevCount = _workspaceCount;
        _workspaceCurrent = current;
        _workspaceCount = count;

        var maxOffset = Math.Max(0.0, (count - WorkspacesPerPage) * WorkspaceSlotPitch);
        if (current != prevCurrent || count != prevCount)
        {
            var topY = current * WorkspaceSlotPitch;
            var bottomY = topY + 30.0;
            var viewH = WorkspacesPerPage * 30.0 + (WorkspacesPerPage - 1) * 2.0;
            if (topY < _workspaceScrollOffset)
                _workspaceScrollOffset = topY;
            else if (bottomY > _workspaceScrollOffset + viewH)
                _workspaceScrollOffset = bottomY - viewH;
        }
        _workspaceScrollOffset = Math.Clamp(_workspaceScrollOffset, 0.0, maxOffset);

        RenderWorkspaceStrip();
    }

    private void RenderWorkspaceStrip()
    {
        var count = _workspaceCount;
        if (count < 1) return;
        var current = _workspaceCurrent;
        var accent = Voltrix.Shared.AccentTheme.Solid();

        WorkspaceDots.Children.Clear();

        var scrollPanel = new StackPanel
        {
            Spacing = 2,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            RenderTransform = _workspaceScrollTransform,
        };
        _workspaceScrollPanel = scrollPanel;

        for (var index = 0; index < count; index++)
        {
            var captured = index;
            var windows = index < _workspaceOccupied.Length ? _workspaceOccupied[index] : 0;
            var shape = CreateWorkspaceShape(GetWorkspaceShapeKind(index), accent, index == current, windows > 0);
            var button = new Button { Classes = { "sidebar-nav-button" }, Height = 30, MinHeight = 30, Margin = new Thickness(0), Content = shape };
            var scrollHint = count > WorkspacesPerPage ? $"  ·  {index + 1}/{count}" : "";
            ToolTip.SetTip(button, windows > 0
                ? $"Workspace {index + 1}  ·  {windows} window{(windows == 1 ? "" : "s")}{scrollHint}"
                : $"Workspace {index + 1}{scrollHint}");
            button.Click += (_, _) => SendWorkspaceRequest($"switch {captured}");
            button.PointerPressed += (_, e) =>
            {
                if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed && _workspaceCount > 1) { e.Handled = true; SendWorkspaceRequest("remove"); }
            };
            scrollPanel.Children.Add(button);
        }

        _workspaceScrollTransform.Y = -_workspaceScrollOffset;

        var visibleSlots = Math.Min(count, WorkspacesPerPage);
        var viewport = new Border
        {
            ClipToBounds = true,
            Height = visibleSlots * 30 + Math.Max(0, visibleSlots - 1) * 2,
            Child = scrollPanel,
        };
        WorkspaceDots.Children.Add(viewport);

        if (count < 9)
        {
            var add = new Button
            {
                Classes = { "sidebar-nav-button" }, Height = 30, MinHeight = 30, Margin = new Thickness(0),
                // Drawn, not a text "+": a glyph sits off-centre in its line box and makes the gap above look different.
                Content = new Avalonia.Controls.Shapes.Path
                {
                    Width = 18, Height = 18, Stroke = accent, StrokeThickness = 2,
                    Data = Avalonia.Media.Geometry.Parse("M 9,2 L 9,16 M 2,9 L 16,9"),
                },
            };
            ToolTip.SetTip(add, count > WorkspacesPerPage ? "New workspace (Scroll to browse)" : "New workspace");
            add.Click += (_, _) => SendWorkspaceRequest("add");
            WorkspaceDots.Children.Add(add);
        }
        WorkspaceGroup.IsVisible = true;
    }

    private void CheckWorkspaceLightning()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var perDisplayPath = Path.Combine(directory, $"workspace-lightning-{DisplayIndex}");
        var path = File.Exists(perDisplayPath) ? perDisplayPath : Path.Combine(directory, "workspace-lightning");
        string text;
        try { text = File.ReadAllText(path); }
        catch (IOException)
        {
            if (_workspaceLightningSeq < 0) _workspaceLightningSeq = 0;
            return;
        }
        catch (UnauthorizedAccessException) { return; }

        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2) return;
        var header = lines[0].Trim().Split('\t');
        if (header.Length < 2 || !long.TryParse(header[0], out var seq) || !int.TryParse(header[1], out var targetWs))
            return;

        if (_workspaceLightningSeq < 0)
        {
            // Ignore any stale file from before this shell instance started.
            _workspaceLightningSeq = seq;
            return;
        }
        if (seq == _workspaceLightningSeq) return;
        _workspaceLightningSeq = seq;

        var targets = new List<Rect>();
        for (var i = 1; i < lines.Length; i++)
        {
            var parts = lines[i].Trim().Split('\t');
            if (parts.Length < 5 || !int.TryParse(parts[0], out var disp) || disp != DisplayIndex) continue;
            if (int.TryParse(parts[1], out var x) && int.TryParse(parts[2], out var y) &&
                int.TryParse(parts[3], out var w) && int.TryParse(parts[4], out var h) && w > 0 && h > 0)
                targets.Add(new Rect(x, y, w, h));
        }
        if (targets.Count == 0) return;

        Point origin = new Point(30, Bounds.Height * 0.25);
        Control? sourceButton = (_workspaceScrollPanel is not null && targetWs >= 0 && targetWs < _workspaceScrollPanel.Children.Count)
            ? _workspaceScrollPanel.Children[targetWs]
            : WorkspaceGroup;
        if (sourceButton is not null)
        {
            var localCenter = new Point(sourceButton.Bounds.Width * 0.5, sourceButton.Bounds.Height * 0.5);
            origin = sourceButton.TranslatePoint(localCenter, this) ?? origin;
        }

        TriggerWorkspaceLightning(origin, targets);
    }

    private void Workspace_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_workspaceCount < 2) return;
        if (_workspaceCount > WorkspacesPerPage)
        {
            var maxOffset = Math.Max(0.0, (_workspaceCount - WorkspacesPerPage) * WorkspaceSlotPitch);
            var delta = -e.Delta.Y * WorkspaceSlotPitch;
            if (Math.Abs(delta) < 0.1) return;
            _workspaceScrollOffset = Math.Clamp(_workspaceScrollOffset + delta, 0.0, maxOffset);
            _workspaceScrollTransform.Y = -_workspaceScrollOffset;
        }
        else
        {
            var step = e.Delta.Y > 0 ? -1 : 1;
            SendWorkspaceRequest($"switch {((_workspaceCurrent + step) % _workspaceCount + _workspaceCount) % _workspaceCount}");
        }
        e.Handled = true;
    }

    private void SendWorkspaceRequest(string request)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            var fileName = ModeSystemManager.IsMultiMonitor ? $"workspace-request-{DisplayIndex}" : "workspace-request";
            var path = Path.Combine(directory, fileName);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, request);
            File.Move(temporary, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void SendDockAction(string action, ulong frameId)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            var path = Path.Combine(directory, "dock-action");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, $"{action}\t{frameId}");
            File.Move(temporary, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string VoltrixConfigFile(string fileName)
    {
        var configRoot = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configRoot, "voltrix", fileName);
    }

    /// <summary>
    /// Resolves a Mode-System scoped config file for this display: on multi-monitor setups,
    /// secondary monitors whose active mode differs from Monitor 0 read and write directly inside
    /// <c>~/.config/voltrix/modes/&lt;mode&gt;/</c> so per-monitor Dock pins, order, FavDock,
    /// App Drawer groups, wallpaper, spacing, and profile stay completely independent.
    /// </summary>
    private string ModeConfigFile(string fileName)
    {
        if (ModeSystemManager.IsMultiMonitor && DisplayIndex > 0)
        {
            var modeId = ModeSystemManager.GetCurrentModeId(DisplayIndex);
            if (!modeId.Equals(ModeSystemManager.CurrentModeId, StringComparison.OrdinalIgnoreCase))
                return Path.Combine(ModeSystemManager.ModeDirectory(modeId), fileName);
        }
        return VoltrixConfigFile(fileName);
    }

    private string DockPinsPath => ModeConfigFile("dock-pins.json");

    private string DockOrderPath => ModeConfigFile("dock-order.json");

    private const int MaxDockOrderEntries = 512;

    /// <summary>Adds an application id to the dock order once (case-insensitive); false if blank, known or the list is full.</summary>
    private bool AddDockOrderId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || _dockOrderAppIds.Count >= MaxDockOrderEntries ||
            _dockOrderAppIds.Contains(id, StringComparer.OrdinalIgnoreCase)) return false;
        _dockOrderAppIds.Add(id);
        return true;
    }

    private static void WriteTextAtomicWithBackup(string path, string content, bool writeBackup)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = $"{path}.tmp.{Environment.ProcessId}";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
        if (writeBackup)
        {
            try
            {
                var bakTmp = $"{path}.bak.tmp.{Environment.ProcessId}";
                File.WriteAllText(bakTmp, content);
                File.Move(bakTmp, path + ".bak", overwrite: true);
            }
            catch { }
        }
    }

    private static List<string>? TryReadStringList(string path, long maxBytes = 1_000_000)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0 || info.Length > maxBytes) return null;
            return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void LoadDockOrder()
    {
        // LoadApps() runs again whenever the application list changes. This used to AddRange() the saved list onto the
        // list already in memory and save it back, doubling it on every reload: the file reached 723 MB (31 million
        // entries, 113 distinct) and loading it took gigabytes and delayed the Dock at every login. Replace, never append.
        var loaded = TryReadStringList(DockOrderPath) ?? TryReadStringList(DockOrderPath + ".bak");
        _dockOrderAppIds.Clear();
        if (loaded is not null)
        {
            foreach (var id in loaded)
                AddDockOrderId(id);
        }
        foreach (var id in _pinnedAppIds) AddDockOrderId(id);
    }

    private void SaveDockOrder()
    {
        try
        {
            // Windows of programs that are not installed apps are identified by their title, which changes constantly;
            // those entries must never be written to disk.
            var persistent = _dockOrderAppIds
                .Where(id => _pinnedAppIds.Contains(id, StringComparer.OrdinalIgnoreCase) ||
                             _allApps.Any(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
                .Take(MaxDockOrderEntries).ToList();
            WriteTextAtomicWithBackup(DockOrderPath, JsonSerializer.Serialize(persistent), writeBackup: persistent.Count > 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private void LoadDockPins()
    {
        var loaded = TryReadStringList(DockPinsPath) ?? TryReadStringList(DockPinsPath + ".bak");
        if (loaded is not null)
        {
            _pinnedAppIds.Clear();
            foreach (var id in loaded)
                if (!string.IsNullOrWhiteSpace(id) && !_pinnedAppIds.Contains(id, StringComparer.OrdinalIgnoreCase)) _pinnedAppIds.Add(id);
            return;
        }

        if (_pinnedAppIds.Count > 0) return; // keep existing in-memory pins if disk read transiently failed

        foreach (var name in new[] { "firefox", "chromium", "dolphin", "builder", "kate", "vlc", "blender", "bottles", "settings", "filewave", "explorer" })
        {
            var app = _allApps.FirstOrDefault(candidate => candidate.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (app is not null && !_pinnedAppIds.Contains(app.Id)) _pinnedAppIds.Add(app.Id);
        }
    }

    private void SaveDockPins()
    {
        try
        {
            WriteTextAtomicWithBackup(DockPinsPath, JsonSerializer.Serialize(_pinnedAppIds), writeBackup: _pinnedAppIds.Count > 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private FileSystemWatcher? _wallpaperWatcher;
    private readonly DispatcherTimer _wallpaperReloadTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private long _suppressWallpaperWatcherUntilMs;

    /// <summary>
    /// Reloads the wallpaper whenever wallpaper.json changes. `vlt set wallpaper ...` only writes that file and starts or stops
    /// the live player (mpvpaper); without this the shell kept showing what it read at start-up, so after switching from a live
    /// wallpaper to a static one the live wallpaper's poster frame stayed on screen, frozen, until the shell was restarted.
    /// </summary>
    private void StartWallpaperWatcher()
    {
        try
        {
            var directory = Path.GetDirectoryName(VoltrixConfigFile("wallpaper.json"))!;
            Directory.CreateDirectory(directory);
            _wallpaperReloadTimer.Tick += (_, _) =>
            {
                _wallpaperReloadTimer.Stop();
                if (Environment.TickCount64 < _suppressWallpaperWatcherUntilMs) return;
                if (ModeSystemManager.IsMultiMonitor && DisplayIndex > 0) return;
                LoadWallpaper();
            };
            // The file is replaced by renaming a temporary file over it, so created and renamed count as changes; the timer
            // waits for the writes to settle and reloads once.
            void Changed() => Dispatcher.UIThread.Post(() => { _wallpaperReloadTimer.Stop(); _wallpaperReloadTimer.Start(); });
            _wallpaperWatcher = new FileSystemWatcher(directory, "wallpaper.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            _wallpaperWatcher.Created += (_, _) => Changed();
            _wallpaperWatcher.Changed += (_, _) => Changed();
            _wallpaperWatcher.Renamed += (_, _) => Changed();
            _wallpaperWatcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _wallpaperWatcher?.Dispose();
            _wallpaperWatcher = null;
        }
    }

    private static string? DefaultModeWallpaper(int modeIndex)
    {
        var slot = ((modeIndex % 3) + 3) % 3 + 1;
        var fileName = $"wallpaper0{slot}.png";
        var installed = Path.Combine("/usr/share/voltrix/wallpapers", fileName);
        if (File.Exists(installed)) return installed;
        var local = Path.Combine(AppContext.BaseDirectory, "assets", fileName);
        if (File.Exists(local)) return local;
        return null;
    }

    private void LoadWallpaper()
    {
        var modeWallpaperConfig = ModeConfigFile("wallpaper.json");
        var hasModeConfig = File.Exists(modeWallpaperConfig);
        var wallpaperConfig = hasModeConfig ? modeWallpaperConfig : VoltrixConfigFile("wallpaper.json");
        var wallpaperMode = "static";
        string? configuredValue = null;
        string? configuredRenderPath = null;

        try
        {
            if (hasModeConfig && File.Exists(wallpaperConfig))
            {
                using var config = JsonDocument.Parse(File.ReadAllText(wallpaperConfig));
                wallpaperMode = config.RootElement.TryGetProperty("mode", out var mode) ? mode.GetString() ?? "static" : "static";
                configuredValue = config.RootElement.TryGetProperty("value", out var value) ? value.GetString() : null;
                configuredRenderPath = config.RootElement.TryGetProperty("render_path", out var renderPath) ? renderPath.GetString() : null;
            }
            else if (!hasModeConfig && DefaultModeWallpaper(ModeSystemManager.GetCurrentMode(DisplayIndex).Index) is { } modeDefault)
            {
                wallpaperMode = "image";
                configuredValue = modeDefault;
            }
            else if (File.Exists(wallpaperConfig))
            {
                using var config = JsonDocument.Parse(File.ReadAllText(wallpaperConfig));
                wallpaperMode = config.RootElement.TryGetProperty("mode", out var mode) ? mode.GetString() ?? "static" : "static";
                configuredValue = config.RootElement.TryGetProperty("value", out var value) ? value.GetString() : null;
                configuredRenderPath = config.RootElement.TryGetProperty("render_path", out var renderPath) ? renderPath.GetString() : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }

        if (wallpaperMode == "color" && configuredValue is { } color && Color.TryParse(color, out var parsedColor))
        {
            _wallpaperBackground = new SolidColorBrush(parsedColor);
            _wallpaperBitmap = null;
            _blurredWallpaperBitmap = null;
            foreach (var panel in GetGlassPanels()) panel.Wallpaper = null;
            ApplyWallpaperWindow();
            return;
        }

        if (wallpaperMode == "animation")
        {
            _wallpaperBackground = Brushes.Transparent;
            _wallpaperBitmap = null;
            _blurredWallpaperBitmap = null;
            if (!string.IsNullOrWhiteSpace(configuredRenderPath) && File.Exists(configuredRenderPath))
            {
                try
                {
                    using var poster = File.OpenRead(configuredRenderPath);
                    _wallpaperBitmap = Bitmap.DecodeToWidth(poster, 1920);
                    _blurredWallpaperBitmap = CreateBlurredWallpaperBitmap(configuredRenderPath);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException) { }
            }
            foreach (var panel in GetGlassPanels()) panel.Wallpaper = _blurredWallpaperBitmap;
            ApplyWallpaperWindow();
            return; // Persistent wallpaper animation is launched by vlt.hardware.
        }

        try
        {
            var configuredDrawable = configuredRenderPath is { Length: > 0 } && File.Exists(configuredRenderPath)
                ? configuredRenderPath
                : configuredValue;
            var wallpaper = (wallpaperMode is "drawable" or "image") && configuredDrawable is { Length: > 0 } configuredImage && File.Exists(configuredImage)
                ? configuredImage
                : Directory.EnumerateFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Wallpapers"))
                .Where(path => new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }
                    .Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (wallpaper is not null)
            {
                _wallpaperBackground = Brushes.Black;
                var (bitmap, blurred) = GetOrLoadCachedWallpaper(wallpaper);
                _wallpaperBitmap = bitmap;
                _blurredWallpaperBitmap = blurred;
                if (blurred is not null)
                {
                    SidebarShell.Wallpaper = blurred;
                    SystemQuickPanel.Wallpaper = blurred;
                    NotificationPanel.Wallpaper = blurred;
                    DrawerPanel.Wallpaper = blurred;
                    DockPanel.Wallpaper = blurred;
                    MiniDock.Wallpaper = blurred;
                    FavDock.Wallpaper = blurred;
                    DynamicIslandShell.Wallpaper = blurred;
                    PowerPanel.Wallpaper = blurred;
                    HardwarePopup.Wallpaper = blurred;
                    BrightnessPopup.Wallpaper = blurred;
                    DockUnpinMenu.Wallpaper = blurred;
                    WindowTitlebarMenu.Wallpaper = blurred;
                    RecentAppsPanel.Wallpaper = blurred;
                    SidebarShell.Desktop = this;
                    SystemQuickPanel.Desktop = this;
                    NotificationPanel.Desktop = this;
                    DrawerPanel.Desktop = this;
                    DockPanel.Desktop = this;
                    MiniDock.Desktop = this;
                    FavDock.Desktop = this;
                    DynamicIslandShell.Desktop = this;
                    PowerPanel.Desktop = this;
                    HardwarePopup.Desktop = this;
                    BrightnessPopup.Desktop = this;
                    DockUnpinMenu.Desktop = this;
                    WindowTitlebarMenu.Desktop = this;
                }
                ApplyWallpaperWindow();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime WriteUtc, Bitmap Wallpaper, Bitmap? Blurred)> WallpaperCache = new(StringComparer.Ordinal);

    private static (Bitmap Wallpaper, Bitmap? Blurred) GetOrLoadCachedWallpaper(string imagePath)
    {
        var writeUtc = File.GetLastWriteTimeUtc(imagePath);
        if (WallpaperCache.TryGetValue(imagePath, out var cached) && cached.WriteUtc == writeUtc)
            return (cached.Wallpaper, cached.Blurred);

        var wallpaper = DecodeAtMostWidth(imagePath, _wallpaperDecodeWidth);
        var blurred = CreateBlurredWallpaperBitmap(imagePath);
        WallpaperCache[imagePath] = (writeUtc, wallpaper, blurred);
        return (wallpaper, blurred);
    }

    // Widest connected screen in pixels; a 4K wallpaper on a 2560px panel otherwise costs 33 MB instead of 15 MB.
    // Read from DRM: Mode wallpapers are prewarmed before Avalonia knows the screens.
    private static int _wallpaperDecodeWidth = ConnectedScreenLongSide();

    private static int ConnectedScreenLongSide()
    {
        var best = 0;
        try
        {
            foreach (var connector in Directory.EnumerateDirectories("/sys/class/drm", "card*-*"))
            {
                if (File.ReadAllText(Path.Combine(connector, "status")).Trim() != "connected") continue;
                foreach (var mode in File.ReadLines(Path.Combine(connector, "modes")))
                {
                    var parts = mode.Split('x');
                    if (parts.Length >= 2 && int.TryParse(parts[0], out var w)
                        && int.TryParse(new string(parts[1].TakeWhile(char.IsDigit).ToArray()), out var h))
                        best = Math.Max(best, Math.Max(w, h));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return best > 0 ? Math.Max(640, best) : 3840;
    }

    internal static Bitmap DecodeAtMostWidth(string path, int maxWidth)
    {
        using (var codec = SKCodec.Create(path))
        {
            if (codec is null || codec.Info.Width <= maxWidth)
                return new Bitmap(path);
        }
        using var stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, maxWidth, BitmapInterpolationMode.HighQuality);
    }

    private static Bitmap? CreateBlurredWallpaperBitmap(string imagePath)
    {
        try
        {
            using var source = SKBitmap.Decode(imagePath);
            if (source is null) return null;
            // Downscale to max 480px width before blurring: a 24px blur at full 4K has identical frequency content
            // to a proportional blur at 480px, while reducing CPU decode+blur+encode time from ~1,800ms to ~12ms.
            var targetW = Math.Clamp(source.Width, 64, 480);
            var scale = (float)targetW / Math.Max(1, source.Width);
            var targetH = Math.Max(36, (int)Math.Round(source.Height * scale));
            var sigma = Math.Max(3f, 24f * scale);
            using var surface = SKSurface.Create(new SKImageInfo(targetW, targetH));
            using var paint = new SKPaint
            {
                IsAntialias = true,
                FilterQuality = SKFilterQuality.Medium,
                ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp)
            };
            surface.Canvas.DrawBitmap(source, new SKRect(0, 0, targetW, targetH), paint);
            surface.Canvas.Flush();
            using var image = surface.Snapshot();
            using var encoded = image.Encode(SKEncodedImageFormat.Jpeg, 88);
            using var stream = new MemoryStream(encoded.ToArray());
            return new Bitmap(stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private void ApplyWallpaperWindow()
    {
        if (_wallpaperWindow is null) return;
        _wallpaperWindow.Background = _wallpaperBackground;
        if (_wallpaperWindow.Content is Grid wallpaperGrid)
            wallpaperGrid.Background = _wallpaperBackground;
        if (_wallpaperImage is not null)
            _wallpaperImage.Source = _wallpaperBitmap;
        if (_blurredWallpaperImage is not null)
        {
            _blurredWallpaperImage.Source = _blurredWallpaperBitmap;
            _blurredWallpaperImage.Opacity = _wallpaperBlurVisible && _blurredWallpaperBitmap is not null ? 1d : 0d;
        }
    }

    private void WakeBackdropFrameLoop(long durationMs = 500)
    {
        if (!_backdropRefreshActive) return;
        var until = Environment.TickCount64 + durationMs;
        if (until > _backdropActiveUntilMs) _backdropActiveUntilMs = until;
        if (_backdropFrameScheduled) return;
        _backdropFrameScheduled = true;
        RequestAnimationFrame(RefreshBackdropFrame);
    }

    private void RefreshBackdropFrame(TimeSpan timestamp)
    {
        _backdropFrameScheduled = false;
        if (!_backdropRefreshActive) return;
        // Render transforms move retained drawing commands without repainting
        // their source crop. Resample only when CPU/wallpaper backdrop mode is active.
        if (!GlassPanel.RealtimeMode && !GlassPanel.SolidMode)
        {
            foreach (var panel in GetGlassPanels()) panel.RefreshBackdropPosition();
        }
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
        if (Environment.TickCount64 < _backdropActiveUntilMs)
        {
            _backdropFrameScheduled = true;
            RequestAnimationFrame(RefreshBackdropFrame);
        }
    }

    private void StartBackdropWatcher()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            _backdropWatcher = new FileSystemWatcher(directory, "backdrop.rgba")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            // The compositor publishes by atomic rename. Watching Changed
            // alone misses replacement frames on some filesystems.
            _backdropWatcher.Created += (_, _) => QueueBackdropRefresh();
            _backdropWatcher.Changed += (_, _) => QueueBackdropRefresh();
            _backdropWatcher.Renamed += (_, _) => QueueBackdropRefresh();
            _backdropWatcher.Error += (_, _) => QueueBackdropRefresh();
            _backdropWatcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            _backdropWatcher?.Dispose();
            _backdropWatcher = null;
        }
    }

    private void QueueBackdropRefresh()
    {
        if (Interlocked.Exchange(ref _backdropRefreshQueued, 1) != 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _backdropRefreshQueued, 0);
            if (_backdropRefreshActive) RefreshBackdrop();
        }, DispatcherPriority.Render);
    }

    /// <summary>
    /// Blur quality (vlt set blur high|balanced|wallpaper|off). High and Balanced show the compositor's captured,
    /// blurred desktop; Wallpaper shows the pre-blurred wallpaper (no per-frame work); Off uses solid panels.
    /// </summary>
    private void ApplyBlurLevel()
    {
        string level, style;
        try
        {
            var blurPath = ModeConfigFile("blur.json");
            var text = File.Exists(blurPath) ? File.ReadAllText(blurPath) : "";
            level = text.Contains("\"realtime\"") ? "realtime" : text.Contains("\"high\"") ? "high" : text.Contains("\"wallpaper\"") ? "wallpaper" : text.Contains("\"off\"") ? "off" : "balanced";
            var blurStylePath = ModeConfigFile("blur-style.json");
            var styleText = File.Exists(blurStylePath) ? File.ReadAllText(blurStylePath) : "";
            style = styleText.Contains("\"glass\"") ? "glass" : "crystal";
            var themePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "theme.json");
            var themeText = File.Exists(themePath) ? File.ReadAllText(themePath) : "";
            var roundedTheme = !themeText.Contains("\"sharped\"");
            if (roundedTheme != _appliedRoundedTheme || roundedTheme != GlassPanel.RoundedTheme)
            {
                _appliedRoundedTheme = roundedTheme;
                GlassPanel.RoundedTheme = roundedTheme;
                if (Application.Current is { } app)
                    app.Resources["SidebarItemCornerRadius"] = new CornerRadius(roundedTheme ? 10 : 0);
                var groupRadius = roundedTheme ? new CornerRadius(10) : new CornerRadius(0);
                WorkspaceGroup.CornerRadius = groupRadius;
                ModeSystemGroup.CornerRadius = groupRadius;
                SidebarTrayBorder.CornerRadius = groupRadius;
                UpdateSidebarInvertedCorners(roundedTheme);
                foreach (var panel in GetGlassPanels())
                {
                    panel.InvalidateArrange();
                    panel.InvalidateVisual();
                }
                if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
            }
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        var styleChanged = style != _blurStyle;
        if (level == _blurLevel && !styleChanged) return;
        _blurStyle = style;
        GlassPanel.CrystalMode = style == "crystal";
        if (level == _blurLevel)
        {
            UpdateSidebarInvertedCorners(GlassPanel.RoundedTheme);
            foreach (var panel in GetGlassPanels()) panel.InvalidateVisual();
            return;
        }
        _blurLevel = level;
        GlassPanel.SolidMode = level == "off";
        GlassPanel.RealtimeMode = level == "realtime";
        _backdropSuspended = level is "wallpaper" or "off" or "realtime";
        if (level != "realtime") { _publishedBlurRegions = ""; WriteBlurRegions(""); }
        if (_backdropSuspended)
        {
            var source = level == "wallpaper" ? _blurredWallpaperBitmap : null;   // realtime and off: no backdrop bitmap
            foreach (var panel in GetGlassPanels()) { panel.Desktop = this; panel.Wallpaper = source; }
        }
        else
        {
            _backdropLastWriteUtc = default;   // force a reload of the newest captured frame
            QueueBackdropRefresh();
        }
        UpdateSidebarInvertedCorners(GlassPanel.RoundedTheme);
        foreach (var panel in GetGlassPanels()) panel.InvalidateVisual();
    }

    /// <summary>Tells the compositor where the glass panels are, so it can draw the blurred desktop under exactly those shapes.</summary>
    private void PublishBlurRegions()
    {
        var lines = new System.Text.StringBuilder(256);
        foreach (var panel in GetGlassPanels())
        {
            if (!panel.IsEffectivelyVisible || panel.Bounds.Width < 2 || panel.Bounds.Height < 2) continue;
            // Panels that are faded out (for example the maximize-gap strips while nothing is maximized) get no blur.
            var fadedOut = false;
            for (Visual? v = panel; v is not null; v = v.GetVisualParent())
            {
                if (v.Opacity < 0.02) { fadedOut = true; break; }
            }
            if (fadedOut) continue;
            var transform = panel.TransformToVisual(this);
            if (transform is null) continue;
            var matrix = transform.Value;
            var w = panel.Bounds.Width;
            var h = panel.Bounds.Height;
            var c0 = matrix.Transform(new Point(0, 0));
            var c1 = matrix.Transform(new Point(w, 0));
            var c2 = matrix.Transform(new Point(0, h));
            var c3 = matrix.Transform(new Point(w, h));
            var left = Math.Min(Math.Min(c0.X, c1.X), Math.Min(c2.X, c3.X));
            var top = Math.Min(Math.Min(c0.Y, c1.Y), Math.Min(c2.Y, c3.Y));
            var right = Math.Max(Math.Max(c0.X, c1.X), Math.Max(c2.X, c3.X));
            var bottom = Math.Max(Math.Max(c0.Y, c1.Y), Math.Max(c2.Y, c3.Y));
            if (right <= 0 || bottom <= 0 || right - left < 2 || bottom - top < 2) continue;
            var isChamfered = panel.Chamfered && !GlassPanel.RoundedTheme;
            var isTopFlush = GlassPanel.RoundedTheme && panel.ChamferBottomCorners;
            var isBottomFlush = GlassPanel.RoundedTheme && (panel.ChamferTopCorners || panel.Name is "DockPanel" or "MiniDock" or "FavDock" or "FavDockPanel" or "FavDockShell");
            double rTL, rTR, rBR, rBL;
            double radiusFlag;
            if (isChamfered)
            {
                radiusFlag = 0; rTL = rTR = rBR = rBL = 0;
            }
            else if (GlassPanel.RoundedTheme)
            {
                if (panel.Name == "SidebarShell") { radiusFlag = -1; rTL = rTR = rBR = rBL = 0; }
                else if (isTopFlush) { radiusFlag = 18; rTL = 0; rTR = 0; rBR = 18; rBL = 18; }
                else if (isBottomFlush) { radiusFlag = 18; rTL = 18; rTR = 18; rBR = 0; rBL = 0; }
                else { radiusFlag = 18; rTL = rTR = rBR = rBL = 18; }
            }
            else
            {
                var cr = panel.CornerRadius;
                rTL = cr.TopLeft; rTR = cr.TopRight; rBR = cr.BottomRight; rBL = cr.BottomLeft;
                radiusFlag = Math.Max(Math.Max(rTL, rTR), Math.Max(rBR, rBL));
            }
            // Match GlassPanel.FillInset (half the outline stroke) so the glass rim kisses the inner edge of the
            // gold border with zero dark gap, while keeping screen-flush edges (Dock bottom, Island top) flush.
            if (GlassPanel.RoundedTheme && panel.Name != "SidebarShell" && panel.BorderThickness.Top > 0 && right - left > 6 && bottom - top > 6)
            {
                var inset = panel.BorderThickness.Top * 0.5;
                left += inset;
                right -= inset;
                if (!isTopFlush) top += inset;
                if (!isBottomFlush) bottom -= inset;
                if (rTL > 0) rTL = Math.Max(0, rTL - inset);
                if (rTR > 0) rTR = Math.Max(0, rTR - inset);
                if (rBR > 0) rBR = Math.Max(0, rBR - inset);
                if (rBL > 0) rBL = Math.Max(0, rBL - inset);
            }
            // Chamfered panels cut 48 units (at most half the shorter side) off two corners, like GlassPanel draws them:
            // top corners for the Dock, bottom corners for the notification panel, otherwise top-left and bottom-right.
            double cutTopLeft = 0, cutTopRight = 0, cutBottomRight = 0, cutBottomLeft = 0;
            if (isChamfered && w > 0)
            {
                var cut = Math.Clamp(48, 0, Math.Min(w, h) / 2) * ((right - left) / w);
                if (panel.ChamferTopCorners) cutTopLeft = cutTopRight = cut;
                else if (panel.ChamferBottomCorners) cutBottomLeft = cutBottomRight = cut;
                else cutTopLeft = cutBottomRight = cut;
            }
            lines.Append(FormattableString.Invariant($"{left:0.#} {top:0.#} {right - left:0.#} {bottom - top:0.#} {radiusFlag:0.#} {cutTopLeft:0.#} {cutTopRight:0.#} {cutBottomRight:0.#} {cutBottomLeft:0.#} {rTL:0.#} {rTR:0.#} {rBR:0.#} {rBL:0.#}\n"));
            if (panel.Name == "SidebarShell" && GlassPanel.RoundedTheme)
            {
                const int cornerR = 18;
                for (int y = 0; y < cornerR; y++)
                {
                    var dy = cornerR - (y + 0.5);
                    var wStrip = cornerR - Math.Sqrt(Math.Max(0, cornerR * cornerR - dy * dy));
                    if (wStrip < 1.0) continue;
                    lines.Append(FormattableString.Invariant($"{right - 1:0.#} {top + y:0.#} {wStrip + 1:0.#} 1 -1 0 0 0 0\n"));
                    lines.Append(FormattableString.Invariant($"{right - 1:0.#} {bottom - 1 - y:0.#} {wStrip + 1:0.#} 1 -1 0 0 0 0\n"));
                }
            }
        }
        var text = lines.ToString();
        if (text == _publishedBlurRegions) return;
        _publishedBlurRegions = text;
        WriteBlurRegions(text, "");
        WakeBackdropFrameLoop(500);
    }

    private sealed record BlurWritePayload(string Text, string BelowText);
    private long _lastBlurFrameTicks;
    private string? _lastBelowBlurRegions;
    private BlurWritePayload? _pendingBlurWrite;
    private int _blurWriteRunning;

    private void WriteBlurRegions(string text, string belowText = "")
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var displayIdx = DisplayIndex;
        System.Threading.Volatile.Write(ref _pendingBlurWrite, new BlurWritePayload(text, belowText));
        if (System.Threading.Interlocked.CompareExchange(ref _blurWriteRunning, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                while (true)
                {
                    var item = System.Threading.Interlocked.Exchange(ref _pendingBlurWrite, null);
                    if (item is null)
                    {
                        System.Threading.Volatile.Write(ref _blurWriteRunning, 0);
                        if (System.Threading.Volatile.Read(ref _pendingBlurWrite) is not null
                            && System.Threading.Interlocked.CompareExchange(ref _blurWriteRunning, 1, 0) == 0)
                            continue;
                        break;
                    }
                    try
                    {
                        var path = Path.Combine(directory, $"blur-regions-{displayIdx}.tsv");
                        File.WriteAllText(path + ".tmp", item.Text);
                        File.Move(path + ".tmp", path, true);
                        if (item.BelowText != _lastBelowBlurRegions)
                        {
                            _lastBelowBlurRegions = item.BelowText;
                            var belowPath = Path.Combine(directory, $"blur-below-regions-{displayIdx}.tsv");
                            File.WriteAllText(belowPath + ".tmp", item.BelowText);
                            File.Move(belowPath + ".tmp", belowPath, true);
                        }
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch
            {
                System.Threading.Volatile.Write(ref _blurWriteRunning, 0);
            }
        });
    }

    /// <summary>The compositor's blurred capture of the desktop, or null when it is not being written (realtime GPU blur, Wallpaper and Off modes),
    /// so a full-screen overlay never falls back to drawing the raw wallpaper file stretched over the screen.</summary>
    private Bitmap? CapturedBackdropOrNull()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        return !string.IsNullOrWhiteSpace(directory) && File.Exists(Path.Combine(directory, "backdrop.rgba")) ? _backdropBitmap : null;
    }

    private void RefreshBackdrop()
    {
        if (_backdropSuspended) return;
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var path = Path.Combine(directory, "backdrop.rgba");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || (info.LastWriteTimeUtc == _backdropLastWriteUtc && info.Length == _backdropLength))
                return;
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 8) return;
            var width = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(0, 4));
            var height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4, 4));
            var rowBytes = checked(width * 4);
            if (width <= 0 || height <= 0 || bytes.Length != 8L + (long)rowBytes * height) return;
            var bitmap = _backdropBitmap is WriteableBitmap current && current.PixelSize == new PixelSize(width, height)
                ? current
                : CreateBackdropBitmap(bytes, width, height, rowBytes);
            if (ReferenceEquals(bitmap, _backdropBitmap))
                UpdateBackdropBitmap(bitmap, bytes, height, rowBytes);
            var previous = _backdropBitmap;
            _backdropBitmap = bitmap;
            _backdropLastWriteUtc = info.LastWriteTimeUtc;
            _backdropLength = info.Length;
            foreach (var panel in GetGlassPanels())
            {
                panel.Desktop = this;
                panel.Wallpaper = bitmap;
            }
            if (PowerOverlay.IsVisible)
            {
                PowerBackdrop.Source = bitmap;
                PowerBackdrop.InvalidateVisual();
            }
            if (RecentAppsOverlay.IsVisible)
            {
                RecentAppsBackdrop.Source = bitmap;
                RecentAppsBackdrop.InvalidateVisual();
            }
            if (previous is not null && !ReferenceEquals(previous, bitmap)) previous.Dispose();
            _backdropFramesConsumed++;
            _backdropSourceAgeMaxMs = Math.Max(_backdropSourceAgeMaxMs,
                Math.Max(0, (DateTime.UtcNow - info.LastWriteTimeUtc).TotalMilliseconds));
            var elapsed = Stopwatch.GetElapsedTime(_backdropMetricsStarted).TotalSeconds;
            if (elapsed >= 1)
            {
                // Runtime diagnostics distinguish capture lag from shell lag.
                var metrics = FormattableString.Invariant($"frames_per_second={_backdropFramesConsumed / elapsed:0.0}\nmax_source_age_ms={_backdropSourceAgeMaxMs:0.0}\n");
                var metricsPath = Path.Combine(directory, "backdrop-consumer.tsv");
                File.WriteAllText(metricsPath + ".tmp", metrics);
                File.Move(metricsPath + ".tmp", metricsPath, true);
                _backdropFramesConsumed = 0;
                _backdropSourceAgeMaxMs = 0;
                _backdropMetricsStarted = Stopwatch.GetTimestamp();
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
    }

    private static WriteableBitmap CreateBackdropBitmap(byte[] bytes, int width, int height, int rowBytes)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        UpdateBackdropBitmap(bitmap, bytes, height, rowBytes);
        return bitmap;
    }

    private static void UpdateBackdropBitmap(WriteableBitmap bitmap, byte[] bytes, int height, int rowBytes)
    {
        using var framebuffer = bitmap.Lock();
        for (var row = 0; row < height; row++)
            Marshal.Copy(bytes, 8 + row * rowBytes, IntPtr.Add(framebuffer.Address, row * framebuffer.RowBytes), rowBytes);
    }

    private GlassPanel[] GetGlassPanels()
    {
        if (_glassPanelsCache is null)
        {
            var list = new List<GlassPanel>
            {
                SidebarShell, SystemQuickPanel, WiFiLoginPanel, PerformanceQuickPanel, TrayOverflowPanel, TrayContextMenuPanel,
                NotificationCompact, NotificationPanel, DrawerPanel, AdvancedDrawerPanel, DockPanel, MiniDock, FavDock, DynamicIslandShell, PowerPanel, PowerBlur, CaptureMenu, HardwarePopup, BrightnessPopup, DockUnpinMenu, WindowTitlebarMenu, RecentAppsPanel
            };
            if (_modeConfigPanel is not null) list.Add(_modeConfigPanel);
            _glassPanelsCache = list.ToArray();
        }
        return _glassPanelsCache;
    }

    private void MainWindow_Opened(object? sender, EventArgs e)
    {
        if (!_backdropRefreshActive)
        {
            _backdropRefreshActive = true;
            StartBackdropWatcher();
            ApplyBlurLevel();
            _blurLevelTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _blurLevelTimer.Tick += (_, _) => ApplyBlurLevel();
            _blurLevelTimer.Start();
            QueueBackdropRefresh();
            WakeBackdropFrameLoop(1000);
        }
        if (DisplayIndex == 0)
        {
            StartAudioOutputWatcher();
            StartTrayWatcher();
            AutorunSystem.Start();
            StartupApps.Start();
        }
        ApplyResponsiveLayout();
        ApplyDisplaySpacing();
        CreateWallpaperWindow();
        RefreshMaximizeBlur();
        WindowFrameAssetRenderer.WriteControls(WindowFrameAssetHost, WindowFrameControlsControl);
        WindowFrameAssetRenderer.RefreshWindowTitles(WindowFrameAssetHost, WindowFrameBrandControl);
        PublishOverlayRegions();
    }

    private void StartAudioOutputWatcher()
    {
        if (Environment.GetEnvironmentVariable("VOLTRIX_MANAGED_HARDWARE_WATCHER") == "1") return;
        if (_audioDeviceWatcher is { HasExited: false }) return;
        try
        {
            var start = new ProcessStartInfo("vlt.hardware") { UseShellExecute = false };
            start.ArgumentList.Add("audio-watch");
            _audioDeviceWatcher = Process.Start(start);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _audioDeviceWatcher = null;
        }
    }

    private void StartTrayWatcher()
    {
        if (_trayWatcher is not null) return;
        _trayWatcher = new TrayWatcher();
        SharedTrayWatcher = _trayWatcher;
        _trayWatcher.ItemsChanged += items => Dispatcher.UIThread.Post(() => SharedTrayItemsChanged?.Invoke(items));
        _trayRefreshTimer.Tick += async (_, _) =>
        {
            if (_trayWatcher is { } watcher) await watcher.RefreshItemsAsync();
        };
        _trayRefreshTimer.Start();
    }

    private const int TrayVisibleSlots = 3;
    private const double TraySlotHeight = 44.0;
    private double _trayScrollOffset;
    private readonly TranslateTransform _trayScrollTransform = new()
    {
        Transitions = new Transitions
        {
            new DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(220),
                Easing = new CubicEaseOut(),
            }
        }
    };

    private void SidebarTray_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_trayItems.Count <= TrayVisibleSlots) return;
        var maxOffset = Math.Max(0.0, (_trayItems.Count - TrayVisibleSlots) * TraySlotHeight);
        var delta = -e.Delta.Y * TraySlotHeight;
        if (Math.Abs(delta) < 0.1) return;
        _trayScrollOffset = Math.Clamp(_trayScrollOffset + delta, 0.0, maxOffset);
        _trayScrollTransform.Y = -_trayScrollOffset;
        e.Handled = true;
    }

    private static IReadOnlyList<TrayIconItem> _allTrayItems = [];
    private static readonly Dictionary<string, string> _trayItemModeMap = new(StringComparer.OrdinalIgnoreCase);
    private static bool _trayModeMapLoaded;

    private static string TrayModeMapPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "tray-mode-map.json");

    private static string TrayModeKey(TrayIconItem item)
    {
        var iconName = item.IconName?.Trim();
        if (!string.IsNullOrWhiteSpace(iconName) && !iconName.All(char.IsDigit))
            return iconName;
        if (!string.IsNullOrWhiteSpace(item.Title))
            return item.Title.Trim();
        return item.Id;
    }

    private static void EnsureTrayModeMapLoaded()
    {
        if (_trayModeMapLoaded) return;
        _trayModeMapLoaded = true;
        try
        {
            if (!File.Exists(TrayModeMapPath)) return;
            var loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(TrayModeMapPath));
            if (loaded is null) return;
            foreach (var (k, v) in loaded)
                if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v))
                    _trayItemModeMap[k] = v;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static void SaveTrayModeMap()
    {
        try
        {
            var dir = Path.GetDirectoryName(TrayModeMapPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            WriteTextAtomicWithBackup(TrayModeMapPath, JsonSerializer.Serialize(_trayItemModeMap), writeBackup: _trayItemModeMap.Count > 0);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void ApplyTrayItems(IReadOnlyList<TrayIconItem> items)
    {
        EnsureTrayModeMapLoaded();
        _allTrayItems = items;
        var activeModeId = ModeSystemManager.CurrentModeId;
        var changed = false;
        foreach (var item in items)
        {
            var key = TrayModeKey(item);
            if (!_trayItemModeMap.ContainsKey(key))
            {
                _trayItemModeMap[key] = activeModeId;
                changed = true;
            }
        }
        if (changed) SaveTrayModeMap();

        var displayModeId = ModeSystemManager.GetCurrentModeId(DisplayIndex);
        var filtered = items.Where(item =>
            _trayItemModeMap.TryGetValue(TrayModeKey(item), out var ownerMode) &&
            ownerMode.Equals(displayModeId, StringComparison.OrdinalIgnoreCase)).ToList();

        _trayItems = filtered;
        SidebarTrayItems.RenderTransform = _trayScrollTransform;
        SidebarTrayItems.Children.Clear();
        for (var index = 0; index < filtered.Count; index++)
            SidebarTrayItems.Children.Add(CreateTrayIconButton(filtered[index]));

        var maxOffset = Math.Max(0.0, (filtered.Count - TrayVisibleSlots) * TraySlotHeight);
        _trayScrollOffset = Math.Clamp(_trayScrollOffset, 0.0, maxOffset);
        _trayScrollTransform.Y = -_trayScrollOffset;
        SidebarTrayItems.IsVisible = filtered.Count > 0;

        TrayOverflowList.Children.Clear();
        TrayOverflowPanel.IsVisible = false;
    }

    private Button CreateTrayIconButton(TrayIconItem item)
    {
        var icon = DesktopIconResolver.Load(item.IconName) ??
                   DesktopIconResolver.LoadForAppId(item.BusName) ??
                   DesktopIconResolver.LoadForAppId(item.Title);
        Control content = icon is null
            ? new MarqueeTextBlock { Text = "◉", FontSize = 20, Foreground = Voltrix.Shared.AccentTheme.Solid(), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }
            : new Image { Source = icon, Width = 24, Height = 24, Stretch = Avalonia.Media.Stretch.Uniform, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var button = new Button
        {
            Classes = { "sidebar-nav-button" },
            Content = content,
            Tag = item.Id,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center
        };
        ToolTip.SetTip(button, item.Title);
        button.Click += TrayIconButton_Click;
        button.PointerPressed += TrayIconButton_PointerPressed;
        return button;
    }

    private Button CreateTrayOverflowButton(TrayIconItem item)
    {
        var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
        var icon = DesktopIconResolver.Load(item.IconName) ??
                   DesktopIconResolver.LoadForAppId(item.BusName) ??
                   DesktopIconResolver.LoadForAppId(item.Title);
        if (icon is not null)
            row.Children.Add(new Image { Source = icon, Width = 24, Height = 24, Stretch = Avalonia.Media.Stretch.Uniform, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        else
            row.Children.Add(new MarqueeTextBlock { Text = "◉", Width = 24, FontSize = 18, Foreground = Voltrix.Shared.AccentTheme.Solid(), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
        row.Children.Add(new MarqueeTextBlock { Text = item.Title, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#F3F0F7")), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
        var button = new Button
        {
            Classes = { "quick-panel-item" },
            Content = row,
            Tag = item.Id,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        ToolTip.SetTip(button, item.Title);
        button.Click += TrayIconButton_Click;
        button.PointerPressed += TrayIconButton_PointerPressed;
        return button;
    }

    private async void TrayIconButton_Click(object? sender, RoutedEventArgs e)
    {
        var watcher = _trayWatcher ?? SharedTrayWatcher;
        if (sender is not Button { Tag: string id } || watcher is null) return;
        TrayOverflowPanel.IsVisible = false;
        HideTrayContextMenu();
        var point = _lastPointerPosition;
        await watcher.ActivateAsync(id, (int)Math.Round(point.X), (int)Math.Round(point.Y));
    }

    private async void TrayIconButton_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var watcher = _trayWatcher ?? SharedTrayWatcher;
        if (sender is not Button { Tag: string id } button || watcher is null ||
            !e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
        e.Handled = true;
        button.ContextMenu = null;
        var point = e.GetPosition(DesktopRoot);
        _trayMenuAppId = id;
        _trayMenuEntries = [];
        _trayMenuParentStack.Clear();
        _trayMenuParentStack.Add(-1);
        TrayOverflowPanel.IsVisible = false;
        TrayContextMenuPanel.IsVisible = true;
        TrayContextMenuTitle.Text = _trayItems.FirstOrDefault(item => item.Id == id)?.Title ?? "Tray application";
        RenderTrayContextMenu();
        PositionTrayContextMenu(point);
        ShowTrayContextMenu(point);
        var menuGeneration = _trayMenuTransitionGeneration;
        TrayContextMenuPanel.Focus();

        // Present the local fallback immediately; app menu discovery can
        // take a noticeable time or fail for items without DBusMenu support.
        var entries = await watcher.ReadMenuAsync(id);
        if (_trayMenuAppId != id || !_trayMenuOpen || menuGeneration != _trayMenuTransitionGeneration) return;
        _trayMenuEntries = entries;
        RenderTrayContextMenu();
        PositionTrayContextMenu(point);
    }

    private void TrayContextMenu_PointerEntered(object? sender, PointerEventArgs e)
    {
        _trayMenuPointerHasEntered = true;
        _trayMenuLeaveTimer.Stop();
    }

    private void TrayContextMenu_PointerExited(object? sender, PointerEventArgs e)
    {
        if (!_trayMenuOpen || !_trayMenuPointerHasEntered) return;
        _trayMenuLeaveTimer.Stop();
        _trayMenuLeaveTimer.Start();
    }

    private bool IsPointerInTrayContextMenuArea(Point point)
    {
        var origin = TrayContextMenuPanel.TranslatePoint(new Point(0, 0), DesktopRoot);
        return origin is { } position &&
            new Rect(position, TrayContextMenuPanel.Bounds.Size).Inflate(10).Contains(point);
    }

    private void ShowTrayContextMenu(Point? anchorPoint = null)
    {
        var generation = ++_trayMenuTransitionGeneration;
        _trayMenuOpen = true;
        _trayMenuPointerHasEntered = false;
        _trayMenuLeaveTimer.Stop();
        TrayContextMenuPanel.IsHitTestVisible = true;
        if (anchorPoint is { } pt)
            MorphAnimator.MorphOpenFromPoint(pt, TrayContextMenuPanel, DesktopRoot);
        else
            MorphAnimator.MorphOpen(SidebarShell, TrayContextMenuPanel, DesktopRoot);
    }

    private void HideTrayContextMenu()
    {
        if (!_trayMenuOpen) return;
        _trayMenuOpen = false;
        ++_trayMenuTransitionGeneration;
        _trayMenuLeaveTimer.Stop();
        TrayContextMenuPanel.IsHitTestVisible = false;
        MorphAnimator.MorphClose(TrayContextMenuPanel, SidebarShell, DesktopRoot);
    }

    private void PositionTrayContextMenu(Point point)
    {
        var gutter = Math.Clamp(DesktopRoot.Bounds.Width * 0.012, 10, 24);
        var width = Math.Min(SystemQuickPanel.Width, Math.Max(1, DesktopRoot.Bounds.Width - gutter * 2));
        var maxHeight = Math.Max(1, DesktopRoot.Bounds.Height - gutter * 2);
        var height = Math.Min(maxHeight, Math.Min(440, Math.Max(92, _trayMenuEntries.Count * 38 + 56)));
        var left = point.X + 4;
        if (left + width > DesktopRoot.Bounds.Width) left = point.X - width - 4;
        var top = point.Y + 4;
        if (top + height > DesktopRoot.Bounds.Height) top = point.Y - height - 4;
        TrayContextMenuPanel.Width = width;
        TrayContextMenuPanel.Padding = SystemQuickPanel.Padding;
        // The same insets the Wi-Fi and the other quick panels open with: 76 from the left edge (rail 60 + 16), 16 from the others.
        const double PanelLeftInset = 76, PanelInset = 16;
        left = Math.Clamp(left, PanelLeftInset, Math.Max(PanelLeftInset, DesktopRoot.Bounds.Width - width - PanelInset));
        top = Math.Clamp(top, PanelInset, Math.Max(PanelInset, DesktopRoot.Bounds.Height - height - PanelInset));
        TrayContextMenuPanel.Margin = new Thickness(left, top, 0, 0);
    }

    private void RenderTrayContextMenu()
    {
        TrayContextMenuItems.Children.Clear();
        var parentId = _trayMenuParentStack.Count == 0 ? -1 : _trayMenuParentStack[^1];
        TrayContextMenuBack.IsVisible = _trayMenuParentStack.Count > 1;
        TrayContextMenuBack.Content = "‹  Back";
        var visibleItems = _trayMenuEntries.Where(item => item.ParentId == parentId).ToArray();
        if (visibleItems.Length == 0)
        {
            if (parentId != -1) return;
            TrayContextMenuItems.Children.Add(new MarqueeTextBlock
            {
                Text = "No app menu provided",
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.Parse("#BDB7C8")),
                Margin = new Thickness(8)
            });
        }
        foreach (var item in visibleItems)
        {
            if (item.IsSeparator)
            {
                TrayContextMenuItems.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#554C4854")), Margin = new Thickness(5, 3) });
                continue;
            }
            var label = item.HasChildren ? $"{item.Label}  ›" : item.Label;
            var row = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            var icon = DesktopIconResolver.Load(item.IconName);
            if (icon is not null)
                row.Children.Add(new Image { Source = icon, Width = 16, Height = 16, Stretch = Avalonia.Media.Stretch.Uniform, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center });
            row.Children.Add(new MarqueeTextBlock { Text = label, FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis });
            var button = new Button
            {
                Classes = { "quick-panel-item" },
                Content = row,
                Tag = item,
                IsEnabled = item.Enabled,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
            };
            button.Click += TrayContextMenuItem_Click;
            TrayContextMenuItems.Children.Add(button);
        }
        if (parentId == -1)
        {
            TrayContextMenuItems.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.Parse("#554C4854")), Margin = new Thickness(5, 3) });
            var closeButton = new Button
            {
                Classes = { "quick-panel-item" },
                Content = new MarqueeTextBlock { Text = "Close app", FontSize = 12, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center },
                Tag = new TrayMenuEntry(-1, -1, 0, "Close app", "", true, false, false, IsCloseAction: true),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
            };
            closeButton.Click += TrayContextMenuItem_Click;
            TrayContextMenuItems.Children.Add(closeButton);
        }
    }

    private void TrayContextMenuBack_Click(object? sender, RoutedEventArgs e)
    {
        if (_trayMenuParentStack.Count > 1) _trayMenuParentStack.RemoveAt(_trayMenuParentStack.Count - 1);
        RenderTrayContextMenu();
    }

    private async void TrayContextMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        var watcher = _trayWatcher ?? SharedTrayWatcher;
        if (sender is not Button { Tag: TrayMenuEntry entry } || watcher is null || _trayMenuAppId is null) return;
        if (entry.HasChildren)
        {
            _trayMenuParentStack.Add(entry.Id);
            RenderTrayContextMenu();
            return;
        }
        HideTrayContextMenu();
        if (entry.IsCloseAction)
        {
            await watcher.CloseTrayAppAsync(_trayMenuAppId);
            return;
        }
        await watcher.ActivateMenuItemAsync(_trayMenuAppId, entry.Id);
    }

    private void StopAudioOutputWatcher()
    {
        var watcher = _audioDeviceWatcher;
        _audioDeviceWatcher = null;
        if (watcher is null) return;
        try
        {
            if (!watcher.HasExited) watcher.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        finally { watcher.Dispose(); }
    }

    private void CreateWallpaperWindow()
    {
        if (_wallpaperWindow is not null) return;
        var content = new Grid { Background = _wallpaperBackground };
        _wallpaperImage = new Image
        {
            Source = _wallpaperBitmap,
            Stretch = Avalonia.Media.Stretch.UniformToFill
        };
        _blurredWallpaperImage = new Image
        {
            Source = _blurredWallpaperBitmap,
            Stretch = Avalonia.Media.Stretch.UniformToFill,
            Opacity = _wallpaperBlurVisible && _blurredWallpaperBitmap is not null ? 1d : 0d,
            Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(200),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut()
                }
            }
        };
        content.Children.Add(_wallpaperImage);
        content.Children.Add(_blurredWallpaperImage);
        var wallpaper = new Window
        {
            Title = $"Voltrix Desktop Background [{DisplayIndex}]",
            Width = Math.Max(320, Bounds.Width), Height = Math.Max(360, Bounds.Height),
            WindowState = WindowState.Normal,
            WindowDecorations = Avalonia.Controls.WindowDecorations.None,
            ShowInTaskbar = false,
            ShowActivated = false,
            CanResize = false,
            Background = _wallpaperBackground,
            Content = content
        };
        _wallpaperWindow = wallpaper;
        wallpaper.Show();
    }


    private void ApplyDisplaySpacing()
    {
        try
        {
            var configPath = ModeConfigFile("display.json");
            if (!File.Exists(configPath)) return;
            using var config = JsonDocument.Parse(File.ReadAllText(configPath));
            var root = config.RootElement;
            var padding = root.TryGetProperty("padding_top", out var paddingValue) ? Math.Clamp(paddingValue.GetDouble(), 0, 1000) : 0;
            var margin = root.TryGetProperty("margin_top", out var marginValue) ? Math.Clamp(marginValue.GetDouble(), 0, 1000) : 0;
            DesktopRoot.Margin = new Thickness(0, margin, 0, 0);
            DesktopRoot.RenderTransform = new TranslateTransform(0, padding);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
    }

    private void PublishOverlayRegions()
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var regions = new List<string>();
        void AddBounds(Control source, Rect localBounds)
        {
            // Translate all corners to the actual Wayland window. This includes
            // the manual UI scale, display spacing, and panel render transforms.
            var corners = new[] { localBounds.TopLeft, localBounds.TopRight, localBounds.BottomLeft, localBounds.BottomRight }
                .Select(point => source.TranslatePoint(point, this)).ToArray();
            if (corners.Any(point => !point.HasValue)) return;
            var left = corners.Min(point => point!.Value.X);
            var top = corners.Min(point => point!.Value.Y);
            var right = corners.Max(point => point!.Value.X);
            var bottom = corners.Max(point => point!.Value.Y);
            var clipped = new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top))
                .Intersect(new Rect(ClientSize));
            if (clipped.Width <= 0 || clipped.Height <= 0) return;
            var x = (int)Math.Floor(clipped.X);
            var y = (int)Math.Floor(clipped.Y);
            regions.Add($"{x} {y} {(int)Math.Ceiling(clipped.Right) - x} {(int)Math.Ceiling(clipped.Bottom) - y}");
        }
        void Add(Control control)
        {
            if (!control.IsVisible) return;
            var margin = OverlayHoverMargin(control);
            AddBounds(control, new Rect(-margin.Left, -margin.Top,
                control.Bounds.Width + margin.Left + margin.Right, control.Bounds.Height + margin.Top + margin.Bottom));
        }

        Add(SidebarShell);
        Add(WiFiLoginPanel);
        if (_fullscreenAppActive && !_fullscreenSidebarRevealed)
            AddActivation(new Rect(0, 0, 4, DesktopRoot.Bounds.Height));
        Add(SystemQuickPanel);
        if (PerformanceQuickPanel.IsVisible) Add(PerformanceQuickPanel);
        if (_modeConfigPanel is { IsVisible: true }) Add(_modeConfigPanel);
        if (TrayOverflowPanel.IsVisible) Add(TrayOverflowPanel);
        if (TrayContextMenuPanel.IsVisible) Add(TrayContextMenuPanel);
        if (HardwarePopup.IsVisible) Add(HardwarePopup);
        if (BrightnessPopup.IsVisible) Add(BrightnessPopup);
        if (ElevatorPickerHost.IsVisible) Add(ElevatorPickerHost);
        if (PowerOverlay.IsVisible) Add(PowerOverlay);
        if (NotificationPanel.IsVisible) Add(NotificationPanel);
        Add(NotificationCompact);
        Add(DynamicIslandShell);
        Add(IslandEdgeTrigger);
        if (DockSurface.IsVisible)
        {
            Add(DockPanel);
            AddActivation(GetDockInteractionArea());
        }
        if (MiniDockSurface.IsVisible) Add(MiniDock);
        if (FavDockSurface.IsVisible) Add(FavDock);
        if (AppsDrawer.IsVisible) Add(DrawerPanel);
        if (AdvancedDrawer.IsVisible) Add(AdvancedDrawerPanel);
        if (DockUnpinMenu.IsVisible || WindowTitlebarMenu.IsVisible) Add(DockMenuOverlay);
        if (_dockMenuOpen || _windowMenuOpen) Add(DockMenuOverlay);
        if (DockUnpinMenu.IsVisible) Add(DockUnpinMenu);
        if (WindowTitlebarMenu.IsVisible) Add(WindowTitlebarMenu);
        if (_recentAppsVisible) Add(RecentAppsOverlay);
        if (_screenshotSelectionActive) Add(ScreenshotSelection);
        if (_captureMenuActive) Add(CaptureMenu);
        if (_windowPickActive) Add(WindowPicker);
        if (_uninstallLayer is { IsVisible: true }) Add(_uninstallLayer);
        if (ModeTransitionView.IsVisible) Add(ModeTransitionView);

        void AddActivation(Rect bounds)
        {
            AddBounds(DesktopRoot, bounds);
        }

        var content = string.Join('\n', regions);
        if (content == _overlayRegionSignature) return;
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"overlay-regions-{DisplayIndex}.tsv");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, content);
            File.Move(temporary, path, true);
            _overlayRegionSignature = content;
            WakeBackdropFrameLoop(500);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void InitSidebarBlobAnimation()
    {
        _sidebarBlobTimer.Tick += (_, _) =>
        {
            if (WindowState == WindowState.Minimized) return;
            _sidebarBlobPhase += 0.035;
            var height = Math.Max(1, SidebarBlobCanvas.Bounds.Height);
            static void Move(Control blob, double x, double y)
            {
                Canvas.SetLeft(blob, x);
                Canvas.SetTop(blob, y);
            }

            Move(SidebarBlob1, -135 + Math.Sin(_sidebarBlobPhase * 0.7) * 42,
                height * 0.5 + Math.Cos(_sidebarBlobPhase * 0.42) * height * 0.34);
        };
        // The drifting sidebar glow stays still: moving it re-blurred the desktop 12 times a second, all day.
    }

    private void MainWindow_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_wallpaperWindow is not null)
        {
            _wallpaperWindow.Width = Bounds.Width;
            _wallpaperWindow.Height = Bounds.Height;
        }
        ApplyResponsiveLayout();
    }

    private void DesktopRoot_SizeChanged(object? sender, SizeChangedEventArgs e) => ApplyResponsiveLayout();

    private void ApplyResponsiveLayout()
    {
        var width = DesktopRoot.Bounds.Width;
        var height = DesktopRoot.Bounds.Height;
        if (_adjustingSidebar || height <= 0 || width <= 0) return;

        _adjustingSidebar = true;
        try
        {
            const double railWidth = 60;
            var panelGutter = Math.Clamp(width * 0.012, 10, 24);
            DesktopRoot.ColumnDefinitions[0].Width = new GridLength(railWidth);
            var availablePanelWidth = Math.Max(1, width - railWidth - panelGutter * 2);
            var hardwarePanel = _quickPanelKind == "hardware";
            var requestedWidth = hardwarePanel ? Math.Min(QuickPanelDefaultWidth, Math.Max(1, (availablePanelWidth - 16) / 2)) : QuickPanelDefaultWidth;
            var maximumPanelWidth = Math.Min(hardwarePanel ? QuickPanelDefaultWidth : QuickPanelMaximumWidth, availablePanelWidth);
            var minimumPanelWidth = Math.Min(hardwarePanel ? 180 : QuickPanelMinimumWidth, maximumPanelWidth);
            var quickPanelWidth = Math.Clamp(requestedWidth, minimumPanelWidth, maximumPanelWidth);
            var quickPanelInset = Math.Clamp(quickPanelWidth * 0.08, 18, 36);
            SystemQuickPanel.Width = quickPanelWidth;
            PerformanceQuickPanel.Width = quickPanelWidth;
            SystemQuickPanel.Padding = new Thickness(quickPanelInset);
            SystemQuickPanel.VerticalAlignment = hardwarePanel || _quickPanelKind == "audio"
                ? Avalonia.Layout.VerticalAlignment.Bottom : Avalonia.Layout.VerticalAlignment.Top;
            SystemQuickPanel.Margin = hardwarePanel
                ? new Thickness(railWidth + panelGutter + quickPanelWidth + 16, 0, 0, panelGutter)
                : _quickPanelKind == "audio"
                    ? new Thickness(railWidth + panelGutter, 0, 0, panelGutter)
                : new Thickness(railWidth + panelGutter, panelGutter, 0, 0);
            SystemQuickPanel.MaxHeight = Math.Min(QuickPanelMaximumHeight, Math.Max(1, height - panelGutter * 2));
            PerformanceQuickPanel.Height = SystemQuickPanel.Height;
            PerformanceQuickPanel.MaxHeight = SystemQuickPanel.MaxHeight;
            PerformanceQuickPanel.Padding = new Thickness(quickPanelInset);
            PerformanceQuickPanel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom;
            PerformanceQuickPanel.Margin = new Thickness(railWidth + panelGutter, 0, 0, panelGutter);
            TrayOverflowPanel.Margin = new Thickness(76, 0, 0, 16);   // like the Wi-Fi and Performance panels
            QuickPanelTitle.Margin = new Thickness(8, 6, 0, 4);
            var halfHeight = Math.Max(220, height / 2.0);
            var brightnessHeight = Math.Min(360, Math.Max(220, halfHeight - 28));
            var volumeHeight = Math.Min(390, Math.Max(240, halfHeight - 28));
            BrightnessPopup.Height = brightnessHeight;
            BrightnessPopup.Margin = new Thickness(0, Math.Max(12, (halfHeight - brightnessHeight) / 2), panelGutter, 0);
            HardwarePopup.Height = volumeHeight;
            HardwarePopup.Margin = new Thickness(0, 0, panelGutter, Math.Max(12, (halfHeight - volumeHeight) / 2));
            NotificationPanel.Width = Math.Min(280, Math.Max(240, width - panelGutter * 2));
            NotificationPanel.Height = Math.Min(374, Math.Max(240, height - panelGutter * 2));
            NotificationPanel.Margin = new Thickness(0, 0, panelGutter, 0);
            DrawerPanel.Width = Math.Max(180, Math.Min(width - railWidth - 32, 460));
            DrawerPanel.Height = Math.Min(height - 48, Math.Clamp(height * 0.63, 300, 460));
            DockPanel.Width = Math.Max(260, Math.Min(width - railWidth - 36, 800));
                UpdateMiniDockLayout();
                UpdateFavDockLayout();
            RecentAppsPanel.Width = Math.Max(1, width - railWidth - 200);
            RecentAppsPanel.Height = Math.Max(1, height - 200);
            PowerPanel.MaxWidth = Math.Max(280, width - 48);
            DynamicIslandShell.MaxWidth = Math.Max(220, width - 32);
            DynamicIslandShell.Width = Math.Min(_dynamicIslandExpanded ? 490.0 : 390.0, DynamicIslandShell.MaxWidth);
            var islandInset = Math.Clamp(Math.Min(DynamicIslandShell.Width * 0.1, width * 0.03), 16, 34);
            DynamicIslandCompactContent.Margin = new Thickness(islandInset, Math.Clamp(height * 0.004, 4, 8));
            DynamicIslandExpandedContent.Margin = new Thickness(Math.Clamp(width * 0.022, 18, 36), Math.Clamp(height * 0.016, 14, 22));
            DynamicIslandNotificationContent.Margin = new Thickness(Math.Clamp(width * 0.016, 14, 24), Math.Clamp(height * 0.012, 10, 16));
            UpdateDockClip();
            if (!_drawerTargetVisible)
                _drawerTranslate.Y = DrawerPanel.Height + 16;

            SidebarShell.InvalidateVisual();
            DrawerPanel.InvalidateVisual();
            DockPanel.InvalidateVisual();
        }
        finally
        {
            _adjustingSidebar = false;
        }
    }

    private void UpdateQuickActionButtonWidths()
    {
        var maxActionWidth = 128d;
        foreach (var button in QuickPanelItems.GetVisualDescendants().OfType<Button>()
                     .Where(button => button.Classes.Contains("quick-panel-connect")))
            button.MaxWidth = maxActionWidth;
    }

    private void UpdateDockClip()
    {
        DockPanel.Clip = null;
    }

    /// <param name="resetScroll">true (search typing, opening the drawer): jump to the top result. false (Dock/app-list refreshes, which only need the
    /// running/pinned indicators redrawn): an open drawer keeps its scroll position and selected app, so it no longer jumps to the top while scrolling.</param>
    private void ApplyDrawerFilter(bool resetScroll = true)
    {
        if (DrawerAppsList is null) return;
        var keepPosition = !resetScroll && AppsDrawer.IsVisible && DrawerAppsList.Scroll is not null;
        var keptOffset = keepPosition ? DrawerAppsList.Scroll!.Offset.Y : 0;
        var keptAppId = keepPosition ? (DrawerAppsList.SelectedItem as DesktopApp)?.Id : null;
        var query = DrawerSearchBox?.Text?.Trim() ?? string.Empty;
        var matches = _allApps
            .Where(app => query.Length == 0 || app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                          app.CategoryLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                          app.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                          app.SearchKeywords.Any(keyword => keyword.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .Take(240)
            .ToList();
        _drawerApps = matches;
        // Rows that were realized for the old items must not be recycled while the list is still scrolled: the scroll position
        // goes back to the top first, the new items are measured, and only then is the top result selected and scrolled to.
        // (Selecting and scrolling before the list has been measured left old rows drawn over the new first row.)
        if (DrawerAppsList.Scroll is { } scroll) scroll.Offset = new Vector(0, 0);
        DrawerAppsList.SelectedIndex = -1;
        DrawerAppsList.ItemsSource = new ObservableCollection<DesktopApp>(matches);
        DrawerAppsList.UpdateLayout();
        if (keepPosition && DrawerAppsList.Scroll is { } kept)
        {
            // New items are measured at the top first (see above); only then is the old position restored, clamped to the new length.
            kept.Offset = new Vector(kept.Offset.X, Math.Clamp(keptOffset, 0, Math.Max(0, kept.Extent.Height - kept.Viewport.Height)));
            DrawerAppsList.UpdateLayout();
            var index = keptAppId is null ? -1 : matches.FindIndex(app => app.Id == keptAppId);
            DrawerAppsList.SelectedIndex = index >= 0 ? index : (matches.Count > 0 ? 0 : -1);
            return;
        }
        // The top result is the pre-selected one: Enter launches it, Up/Down move from there.
        DrawerAppsList.SelectedIndex = matches.Count > 0 ? 0 : -1;
        if (matches.Count > 0)
            Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_drawerApps, matches) && matches.Count > 0) DrawerAppsList.ScrollIntoView(matches[0]);
            }, DispatcherPriority.Loaded);
    }

    private void MoveDrawerSelection(int step)
    {
        if (_drawerApps.Count == 0) return;
        var index = Math.Clamp(DrawerAppsList.SelectedIndex + step, 0, _drawerApps.Count - 1);
        DrawerAppsList.SelectedIndex = index;
        DrawerAppsList.ScrollIntoView(_drawerApps[index]);
    }

    private bool IslandEnabled
    {
        get
        {
            try { using var config = JsonDocument.Parse(File.ReadAllText(VoltrixConfigFile("settings.json")));
                return !config.RootElement.TryGetProperty("IslandEnabled", out var enabled) || enabled.GetBoolean(); }
            catch (Exception error) when (error is IOException or JsonException) { return true; }
        }
    }

    private static readonly List<MainWindow> _openMainWindows = [];
    private static int _sharedPlaybackGeneration;
    private static long _sharedPlaybackUntilMs;
    private static string _sharedPlaybackState = "";
    private static string _sharedPlaybackTitle = "Playback";
    private static string? _sharedLastPlaybackState;
    private static int _sharedVolumeTransferGeneration;
    private static long _sharedVolumePopupUntilMs;
    private static (string Title, string Icon, string Value, string Status, int? Level)? _sharedVolumePresentation;
    private static int _sharedBrightnessTransferGeneration;
    private static long _sharedBrightnessPopupUntilMs;
    private static (string Title, string Icon, string Value, string Status, int? Level)? _sharedBrightnessPresentation;

    private static bool IsCursorOwnerWindow(MainWindow window)
    {
        var cursorDisplay = ActiveCursorDisplayIndex();
        if (window.DisplayIndex == cursorDisplay) return true;
        return window.DisplayIndex == 0 && !_openMainWindows.Any(w => w.DisplayIndex == cursorDisplay);
    }

    private static void SyncAllCursorOverlays()
    {
        foreach (var window in _openMainWindows.ToArray())
            window.SyncCursorBoundPopups();
    }

    private void SyncCursorBoundPopups()
    {
        var now = Environment.TickCount64;
        var isOwner = IsCursorOwnerWindow(this);

        // 1. Dynamic Island playback feedback popup: appears only on the cursor's monitor,
        // and continues its remaining animation seamlessly if the cursor moves to another monitor.
        var playbackActive = now < _sharedPlaybackUntilMs;
        if (playbackActive && isOwner)
        {
            if (IslandEnabled)
            {
                _islandPlaybackVisibleUntil = _sharedPlaybackUntilMs;
                _activeIslandNotification = null;
                IslandPlaybackTitle.Text = _sharedPlaybackTitle;
                IslandPlaybackState.Text = _sharedPlaybackState;
                if (!IslandPlaybackCompact.IsVisible)
                {
                    HardwarePopup.IsVisible = false;
                    SetDynamicIslandExpanded(false);
                    DynamicIslandCompactContent.IsVisible = false;
                    IslandPlaybackCompact.IsVisible = true;
                    MorphAnimator.MorphOpenFromEdge(DynamicIslandShell, MorphEdge.Top);
                    PublishOverlayRegions();
                }
            }
            else if (!HardwarePopup.IsVisible)
            {
                SetHardwarePopupSection(false, ("Playback", "♫", "", _sharedPlaybackState, null));
                HardwarePopup.IsVisible = true;
                MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
                PublishOverlayRegions();
            }
        }
        else if (IslandPlaybackCompact.IsVisible)
        {
            _islandPlaybackVisibleUntil = 0;
            IslandPlaybackCompact.IsVisible = false;
            DynamicIslandCompactContent.IsVisible = true;
            if (!isOwner || (!DynamicIslandShell.IsPointerOver && !IslandEdgeTrigger.IsPointerOver))
            {
                SetDynamicIslandExpanded(false);
                MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
                PublishOverlayRegions();
            }
        }

        // 2. Volume hardware popup: follows cursor across monitors while active.
        var volumeActive = now < _sharedVolumePopupUntilMs && _sharedVolumePresentation.HasValue;
        if (volumeActive && isOwner)
        {
            _sidedialogVolumeVisibleUntil = _sharedVolumePopupUntilMs;
            SetHardwarePopupSection(false, _sharedVolumePresentation!.Value);
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupCloseTimer.Stop();
            if (!HardwarePopup.IsVisible || MorphAnimator.GetTranslateX(HardwarePopup) > 1)
            {
                HardwarePopup.IsVisible = true;
                MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
                _hardwarePopupVolumeSyncTimer.Start();
                PublishOverlayRegions();
            }
        }
        else if (volumeActive && !isOwner && HardwarePopup.IsVisible && !_hardwarePopupEdgeRevealed)
        {
            _sidedialogVolumeVisibleUntil = 0;
            HideHardwarePopupAnimated();
        }

        // 3. Brightness hardware popup: follows cursor across monitors while active.
        var brightnessActive = now < _sharedBrightnessPopupUntilMs && _sharedBrightnessPresentation.HasValue;
        if (brightnessActive && isOwner)
        {
            _sidedialogBrightnessVisibleUntil = _sharedBrightnessPopupUntilMs;
            SetHardwarePopupSection(true, _sharedBrightnessPresentation!.Value);
            _brightnessPopupHideTimer.Stop();
            _brightnessPopupCloseTimer.Stop();
            if (!BrightnessPopup.IsVisible || MorphAnimator.GetTranslateX(BrightnessPopup) > 1)
            {
                BrightnessPopup.IsVisible = true;
                MorphAnimator.MorphOpenFromEdge(BrightnessPopup, MorphEdge.Right);
                PublishOverlayRegions();
            }
        }
        else if (brightnessActive && !isOwner && BrightnessPopup.IsVisible && !_brightnessPopupEdgeRevealed)
        {
            _sidedialogBrightnessVisibleUntil = 0;
            HideBrightnessPopupAnimated();
        }
    }

    private int _playbackFeedbackGeneration;
    private long _islandPlaybackVisibleUntil;
    private string? _lastPlaybackState;
    private async void ShowPlaybackFeedback(string state)
    {
        var generation = ++_sharedPlaybackGeneration;
        _playbackFeedbackGeneration++;
        _sharedPlaybackState = state;
        _sharedPlaybackTitle = _mediaTitle == "Nothing playing" ? "Playback" : _mediaTitle;
        _sharedPlaybackUntilMs = Environment.TickCount64 + 2000;
        SyncAllCursorOverlays();
        await Task.Delay(2000);
        if (generation != _sharedPlaybackGeneration) return;
        SyncAllCursorOverlays();
        if (!IslandEnabled)
        {
            foreach (var window in _openMainWindows.ToArray())
            {
                if (!window._hardwarePopupEdgeRevealed && !window.IsInOverlayHoverArea(window.HardwarePopup, window._lastPointerPosition))
                    window.HideHardwarePopupAnimated();
            }
        }
    }

    private void UpdateIslandClock()
    {
        var now = SystemTime.Now;
        var timeText = SystemTime.FormatTime(now);
        var dateText = now.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        if (_activeIslandNotification is null)
            DynamicIslandTime.Text = timeText;
        DynamicIslandDate.Text = dateText;
        IslandMediaClock.Text = timeText;
        IslandMediaDate.Text = dateText;
        var enabled = IslandEnabled;
        DynamicIslandShell.IsVisible = IslandEdgeTrigger.IsVisible = enabled;
    }

    private void DynamicIsland_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (!IslandEnabled) return;
        _dynamicIslandHideTimer.Stop();
        _notificationToastTimer.Stop();
        MorphAnimator.MorphOpenFromEdge(DynamicIslandShell, MorphEdge.Top);
        PublishOverlayRegions();
    }

    private void LoadIslandProfileArtwork()
    {
        try
        {
            var profilePath = ModeConfigFile("profile.json");
            _profileUsername = Environment.UserName;
            DynamicIslandTitle.Text = _profileUsername;
            DynamicIslandProfileTitle.Text = _profileUsername;
            DynamicIslandSubtitle.Text = _profileBio;
            DynamicIslandStatus.Text = _profileBio;
            if (!File.Exists(profilePath)) return;
            using var document = JsonDocument.Parse(File.ReadAllText(profilePath));
            if (document.RootElement.TryGetProperty("bio", out var bioValue) && bioValue.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(bioValue.GetString()))
                _profileBio = bioValue.GetString()!.Trim();
            DynamicIslandSubtitle.Text = _profileBio;
            DynamicIslandStatus.Text = _profileBio;
            var mode = document.RootElement.TryGetProperty("mode", out var modeValue) ? modeValue.GetString() : "drawable";
            var value = document.RootElement.TryGetProperty("value", out var item) ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(value) || !File.Exists(value)) return;
            if (mode == "animation")
            {
                _islandProfilePlayer = new Voltrix.Shared.ProfileArtworkPlayer(DynamicIslandProfileArtwork, value);
                DynamicIslandCompactAvatar.IsVisible = false;
                DynamicIslandProfileArtwork.IsVisible = true;
                return;
            }
            using var stream = File.OpenRead(value);
            _islandProfileBitmap = Bitmap.DecodeToWidth(stream, 128);
            DynamicIslandProfileArtwork.Source = _islandProfileBitmap;
            DynamicIslandCompactAvatar.IsVisible = false;
            DynamicIslandProfileArtwork.IsVisible = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private async void DynamicIsland_PointerExited(object? sender, PointerEventArgs e)
    {
        await Task.Delay(100);
        if (CaptureUiFrozen || IslandSwipeBusy) return;   // a swipe moves the pointer capture and can report an exit: that is not leaving
        if (Environment.TickCount64 < _islandPlaybackVisibleUntil || DynamicIslandShell.IsPointerOver || IslandEdgeTrigger.IsPointerOver || IsInOverlayHoverArea(DynamicIslandShell, _lastPointerPosition)) return;
        if (_activeIslandNotification is not null && !NotificationPanel.IsVisible) _notificationToastTimer.Start();
        if (!_notificationDragActive && !NotificationPanel.IsVisible)
        {
            var edgePoint = e.GetPosition(DesktopRoot);
            var edge = GetEdgeActivationArea(top: true);
            var center = (DesktopRoot.Bounds.Width + 60) / 2;
            if (edgePoint.Y >= edge.Y && edgePoint.Y <= edge.Y + 4 && Math.Abs(edgePoint.X - center) <= 195.0) return;
            var point = e.GetPosition(DynamicIslandShell);
            if (ReferenceEquals(sender, IslandEdgeTrigger) && new Rect(DynamicIslandShell.Bounds.Size).Contains(point)) return;
            SetDynamicIslandExpanded(false);
            MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
            PublishOverlayRegions();
        }
    }

    private void DynamicIsland_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(DynamicIslandShell).Properties.IsLeftButtonPressed) return;
        _notificationDragStart = e.GetPosition(this);
        _notificationDragActive = true;
        _notificationDragOpened = false;
        _notificationDragFromEdge = false;
        if (!(_dynamicIslandExpanded && DynamicIslandMediaContent.IsVisible && IsFromPanel(e.Source, DynamicIslandMediaContent)))
            e.Pointer.Capture(DynamicIslandShell);
    }

    private void DynamicIsland_PointerMoved(object? sender, PointerEventArgs e)
    {
        // NotiLand opens from its compact panel, not a drag on Island.
    }

    private void DynamicIsland_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_notificationDragActive) return;
        e.Pointer.Capture(null);
        _notificationDragActive = false;
        if (IslandSwipeBusy) return;   // the end of a swipe is not a click that collapses the island
        if (!_notificationDragOpened && !NotificationPanel.IsVisible)
        {
            SetDynamicIslandExpanded(!_dynamicIslandExpanded);
            _dynamicIslandHideTimer.Stop();
        }
    }

    private void NotificationCompact_Entered(object? sender, PointerEventArgs e)
    {
        if (!_notificationPanelTargetVisible)
            MorphAnimator.MorphOpenFromEdge(NotificationCompact, MorphEdge.Top);
        PublishOverlayRegions();
    }

    private async void NotificationCompact_Exited(object? sender, PointerEventArgs e)
    {
        await Task.Delay(100);
        if (CaptureUiFrozen) return;
        if (NotificationCompact.IsPointerOver || IsInOverlayHoverArea(NotificationCompact, _lastPointerPosition)) return;
        var point = e.GetPosition(NotificationCompact);
        var edgePoint = e.GetPosition(DesktopRoot);
        var edge = GetEdgeActivationArea(top: true);
        if (edgePoint.Y >= edge.Y && edgePoint.Y <= edge.Y + 4 &&
            edgePoint.X >= DesktopRoot.Bounds.Width - 296 && edgePoint.X <= DesktopRoot.Bounds.Width - 16) return;
        MorphAnimator.MorphCloseToEdge(NotificationCompact, MorphEdge.Top, hideOnComplete: false);
        PublishOverlayRegions();
    }

    private void NotificationCompact_Pressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        SetNotificationPanelVisible(true);
    }

    private void SetNotificationPanelVisible(bool visible)
    {
        _notificationPanelHideTimer.Stop();
        _notificationPanelTargetVisible = visible;
        MorphAnimator.MorphCloseToEdge(NotificationCompact, MorphEdge.Top, hideOnComplete: false);
        if (visible)
        {
            _dynamicIslandHideTimer.Stop();
            SetDynamicIslandExpanded(false);
            MorphAnimator.MorphOpenFromEdge(NotificationPanel, MorphEdge.Top);
        }
        else
        {
            MorphAnimator.MorphCloseToEdge(NotificationPanel, MorphEdge.Top, () =>
            {
                _overlayRegionSignature = "";
                PublishOverlayRegions();
                if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
            });
        }
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private void OpenNotificationPanel_Click(object? sender, RoutedEventArgs e) => SetNotificationPanelVisible(true);

    private void OnNotificationReceived(DesktopNotification notification)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var existing = _notificationHistory.FindIndex(item => item.Id == notification.Id);
            if (existing >= 0) _notificationHistory.RemoveAt(existing);
            _notificationHistory.Insert(0, notification);
            if (_notificationHistory.Count > 40) _notificationHistory.RemoveAt(_notificationHistory.Count - 1);
            RebuildNotificationItems();

            _activeIslandNotification = notification;
            var appName = string.IsNullOrWhiteSpace(notification.AppName) ? "Notification" : notification.AppName;
            var title = string.IsNullOrWhiteSpace(notification.Summary) ? appName : notification.Summary;
            DynamicIslandTitle.Text = appName;
            DynamicIslandSubtitle.Text = title;
            DynamicIslandNotificationApp.Text = appName;
            DynamicIslandNotificationTitle.Text = title;
            DynamicIslandNotificationBody.Text = System.Net.WebUtility.HtmlDecode(
                Regex.Replace(notification.Body ?? "", "<[^>]+>", " ")).Trim();
            DynamicIslandNotificationTime.Text = notification.ReceivedAt.ToString("h:mm tt");
            DynamicIslandTime.Text = "now";
            // Media apps also send notifications. Update content without
            // revealing an Island the user has not hovered or opened.
            _notificationToastTimer.Stop();
            _notificationToastTimer.Start();
        }, DispatcherPriority.Normal);
    }

    private void ClearIslandNotificationToast()
    {
        _notificationToastTimer.Stop();
        if (_activeIslandNotification is null) return;
        _activeIslandNotification = null;
        DynamicIslandTitle.Text = _profileUsername;
        DynamicIslandSubtitle.Text = _mediaTitle == "Nothing playing" ? _profileBio : _mediaTitle;
        var now = SystemTime.Now;
        DynamicIslandTime.Text = SystemTime.FormatTime(now);
        DynamicIslandDate.Text = now.ToString("dd MMM yyyy", CultureInfo.InvariantCulture);
        SetDynamicIslandExpanded(false);
    }

    private void RebuildNotificationItems()
    {
        NotificationItems.Children.Clear();
        NotificationCompactSummary.Text = _notificationHistory.Count == 0 ? "You're all caught up" : $"{_notificationHistory.Count} notifications · Click to view";
        NotificationPanelCount.Text = _notificationHistory.Count == 0
            ? "All notifications"
            : $"{_notificationHistory.Count} notification{(_notificationHistory.Count == 1 ? "" : "s")}";
        if (_notificationHistory.Count == 0)
        {
            NotificationItems.Children.Add(NotificationEmptyState);
            NotificationEmptyState.IsVisible = true;
            return;
        }
        NotificationEmptyState.IsVisible = false;
        foreach (var notification in _notificationHistory)
        {
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 5.33 };
            header.Children.Add(new MarqueeTextBlock
            {
                Text = string.IsNullOrWhiteSpace(notification.AppName) ? "Notification" : notification.AppName,
                FontSize = 7.33, FontWeight = FontWeight.Bold, Foreground = Voltrix.Shared.AccentTheme.Solid(),
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            var dismiss = new Button
            {
                Content = "×", Tag = notification.Id, Width = 18.67, Height = 18.67, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(0), Background = Brushes.Transparent,
                BorderBrush = new SolidColorBrush(Color.Parse("#554D4858")), BorderThickness = new Thickness(1)
            };
            dismiss.Click += (_, _) => DismissNotification(notification.Id);
            Grid.SetColumn(dismiss, 1);
            header.Children.Add(dismiss);
            var content = new StackPanel { Spacing = 3.33 };
            content.Children.Add(header);
            content.Children.Add(new MarqueeTextBlock
            {
                Text = notification.Summary, FontSize = 9.33, FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#F3F0F7")), TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(notification.Body))
                content.Children.Add(new MarqueeTextBlock
                {
                    Text = System.Net.WebUtility.HtmlDecode(Regex.Replace(notification.Body, "<[^>]+>", " ")).Trim(),
                    FontSize = 8, Foreground = new SolidColorBrush(Color.Parse("#C8C3CE")),
                    TextWrapping = TextWrapping.Wrap, MaxHeight = 66.67
                });
            if (notification.Actions is { Length: >= 2 } actions)
            {
                var actionKey = actions[0];
                var actionLabel = actions[1];
                var actionBtn = new Button
                {
                    Content = actionLabel,
                    FontSize = 7.5,
                    Padding = new Thickness(7, 3),
                    Background = new SolidColorBrush(Color.Parse("#2A2414")),
                    Foreground = Voltrix.Shared.AccentTheme.Solid(),
                    BorderBrush = Voltrix.Shared.AccentTheme.Solid(),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(3),
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                };
                actionBtn.Click += (_, _) =>
                {
                    _notificationServer?.EmitActionInvoked(notification.Id, actionKey);
                    if (actionKey == "open_center" && File.Exists("/usr/lib/voltrix/security/Voltrix.SecurityCenter"))
                    {
                        try { Process.Start(new ProcessStartInfo("/usr/lib/voltrix/security/Voltrix.SecurityCenter") { UseShellExecute = false }); }
                        catch { }
                    }
                    DismissNotification(notification.Id);
                };
                content.Children.Add(actionBtn);
            }
            content.Children.Add(new MarqueeTextBlock
            {
                Text = notification.ReceivedAt.ToString("h:mm tt"), FontSize = 6.67,
                Foreground = new SolidColorBrush(Color.Parse("#8F8B98")), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right
            });
            NotificationItems.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#261F2028")),
                BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")), BorderThickness = new Thickness(1),
                Padding = new Thickness(8), CornerRadius = new CornerRadius(0), Child = content
            });
        }
    }

    private void DismissNotification(uint id)
    {
        _notificationHistory.RemoveAll(notification => notification.Id == id);
        _notificationServer?.EmitClosed(id, 2);
        RebuildNotificationItems();
    }

    private void SetDynamicIslandExpanded(bool expanded)
    {
        if (!expanded && _dynamicIslandExpanded && IslandSwipeBusy) return;   // every collapse path (hover exit, hide timer, outside click ...) waits for a swipe to end
        if (expanded)
        {
            WireIslandPager();
            LayoutIslandPages(0, animate: false);
            IslandPlaybackCompact.IsVisible = false;
            DynamicIslandCompactContent.IsVisible = true;
            MorphAnimator.MorphOpenFromEdge(DynamicIslandShell, MorphEdge.Top);
        }
        _dynamicIslandExpanded = expanded;
        var targetIslandWidth = Math.Min(expanded ? 490.0 : 390.0, Math.Max(220, DesktopRoot.Bounds.Width - 32));
        var targetIslandHeight = expanded ? (_activeIslandNotification is null ? 236.0 : 178.75) : 50.0;   // the media card needs the iOS layout's four rows
        MorphAnimator.MorphSize(DynamicIslandShell, targetIslandWidth, targetIslandHeight, onComplete: () =>
        {
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
        });
        if (!expanded) ShowIslandMediaView("main");
        var islandInset = Math.Clamp(Math.Min(targetIslandWidth * 0.1, DesktopRoot.Bounds.Width * 0.03), 16, 34);
        DynamicIslandCompactContent.Margin = new Thickness(islandInset, Math.Clamp(DesktopRoot.Bounds.Height * 0.004, 4, 8));
        DynamicIslandExpandedContent.Margin = new Thickness(Math.Clamp(DesktopRoot.Bounds.Width * 0.022, 18, 36), Math.Clamp(DesktopRoot.Bounds.Height * 0.016, 14, 22));
        DynamicIslandNotificationContent.Margin = new Thickness(Math.Clamp(DesktopRoot.Bounds.Width * 0.016, 14, 24), Math.Clamp(DesktopRoot.Bounds.Height * 0.012, 10, 16));
        DynamicIslandCompactContent.Opacity = expanded ? 0 : 1;
        DynamicIslandCompactContent.IsHitTestVisible = !expanded;
        DynamicIslandExpandedContent.Opacity = expanded ? 1 : 0;
        DynamicIslandExpandedContent.IsHitTestVisible = expanded;
        DynamicIslandMediaContent.IsVisible = _activeIslandNotification is null;
        DynamicIslandNotificationContent.IsVisible = _activeIslandNotification is not null;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private async Task RefreshMediaStatusAsync()
    {
        if (_mediaRefreshRunning || !OperatingSystem.IsLinux()) return;
        _mediaRefreshRunning = true;
        try
        {
            var playersOutput = await RunBusctlAsync("--user", "--no-pager", "list", "--no-legend");
            var players = playersOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
                .Where(name => name?.StartsWith("org.mpris.MediaPlayer2.", StringComparison.Ordinal) == true)
                .Cast<string>().ToList();
            string? chosen = null;
            foreach (var player in players)
            {
                var statusJson = await RunBusctlAsync("--user", "--json=short", "get-property", player,
                    "/org/mpris/MediaPlayer2", "org.mpris.MediaPlayer2.Player", "PlaybackStatus");
                if (ReadBusValue(statusJson) == "Playing") { chosen = player; break; }
            }
            chosen ??= players.FirstOrDefault();
            _activeMediaService = chosen;
            if (chosen is null)
            {
                if (_sharedLastPlaybackState is not null && _sharedLastPlaybackState != "Stopped")
                {
                    _sharedLastPlaybackState = "Stopped";
                    ShowPlaybackFeedback("Stopped");
                }
                else
                {
                    _sharedLastPlaybackState ??= "Stopped";
                }
                _lastPlaybackState = "Stopped";
                _mediaTitle = "Nothing playing";
                _mediaArtist = "Start playback in your favorite player";
                _mediaLengthSeconds = 0; _mediaPositionSeconds = 0;
                UpdateIslandProgress();
                DynamicIslandTrackTitle.Text = _mediaTitle;
                DynamicIslandTrackArtist.Text = _mediaArtist;
                if (_activeIslandNotification is null) DynamicIslandSubtitle.Text = _profileBio;
                DynamicIslandStatus.Text = _profileBio;
                DynamicIslandPlayPauseIcon.Source = "avares://VoltDsk/Assets/media-controls/xoeris_play.svg";
                return;
            }

            var playbackJson = await RunBusctlAsync("--user", "--json=short", "get-property", chosen,
                "/org/mpris/MediaPlayer2", "org.mpris.MediaPlayer2.Player", "PlaybackStatus");
            var playback = ReadBusValue(playbackJson);
            if (_sharedLastPlaybackState is not null && playback != _sharedLastPlaybackState)
            {
                _sharedLastPlaybackState = playback;
                ShowPlaybackFeedback(playback ?? "");
            }
            else
            {
                _sharedLastPlaybackState ??= playback;
            }
            _lastPlaybackState = playback;
            var metadataJson = await RunBusctlAsync("--user", "--json=short", "get-property", chosen,
                "/org/mpris/MediaPlayer2", "org.mpris.MediaPlayer2.Player", "Metadata");
            using var document = JsonDocument.Parse(metadataJson);
            var data = document.RootElement.GetProperty("data");
            var title = ReadMetadata(data, "xesam:title");
            var artist = ReadMetadata(data, "xesam:artist");
            var artUrl = ReadMetadata(data, "mpris:artUrl");
            _mediaUrl = ReadMetadata(data, "xesam:url");
            double.TryParse(ReadMetadata(data, "mpris:length"), NumberStyles.Float, CultureInfo.InvariantCulture, out var lengthMicro);
            double positionMicro = 0;
            try
            {
                var positionJson = await RunBusctlAsync("--user", "--json=short", "get-property", chosen,
                    "/org/mpris/MediaPlayer2", "org.mpris.MediaPlayer2.Player", "Position");
                double.TryParse(ReadBusValue(positionJson), NumberStyles.Float, CultureInfo.InvariantCulture, out positionMicro);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
            _mediaLengthSeconds = lengthMicro / 1e6;
            _mediaPositionSeconds = positionMicro / 1e6;
            await LoadLyricsForAsync(_mediaUrl);
            UpdateIslandProgress();

            _mediaTitle = string.IsNullOrWhiteSpace(title) ? "Unknown track" : title;
            _mediaArtist = string.IsNullOrWhiteSpace(artist) ? Path.GetFileName(chosen).Replace("instance", "") : artist;
            DynamicIslandTrackTitle.Text = _mediaTitle;
            DynamicIslandTrackArtist.Text = _mediaArtist;
            if (_activeIslandNotification is null)
                DynamicIslandSubtitle.Text = playback == "Playing" ? "Now playing" : "Media paused";
            DynamicIslandStatus.Text = playback == "Playing" ? "Now playing" : "Media paused";
            DynamicIslandPlayPauseIcon.Source = playback == "Playing"
                ? "avares://VoltDsk/Assets/media-controls/xoeris_pause.svg"
                : "avares://VoltDsk/Assets/media-controls/xoeris_play.svg";
            if (!string.IsNullOrWhiteSpace(artUrl) && artUrl != _loadedArtUrl && Uri.TryCreate(artUrl, UriKind.Absolute, out var artUri) && artUri.IsFile && File.Exists(artUri.LocalPath))
            {
                try
                {
                    // The island shows art at pill size; full covers can be 3000px (36 MB decoded).
                    var artwork = DecodeAtMostWidth(artUri.LocalPath, 512);
                    DynamicIslandAlbumArt.Source = artwork;
                    _loadedArtUrl = artUrl;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or System.ComponentModel.Win32Exception or TimeoutException)
        {
            // Player can disappear between listing it and querying its metadata.
        }
        finally { _mediaRefreshRunning = false; }
    }

    private static string? ReadMetadata(JsonElement metadata, string key)
    {
        if (!metadata.TryGetProperty(key, out var item)) return null;
        // busctl's a{sv} JSON representation wraps the dictionary value as
        // { "type": "s", "data": "..." }, while some implementations
        // expose the inner value directly. Accept both forms.
        var value = item;
        if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("data", out var wrapped))
            value = wrapped;
        if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().FirstOrDefault().GetString();
        return value.ValueKind == JsonValueKind.String ? value.GetString()
            : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
            : null;
    }

    private static string? ReadBusValue(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (!root.TryGetProperty("data", out var value)) return null;
        if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("data", out var wrapped)) value = wrapped;
        return value.ValueKind == JsonValueKind.String ? value.GetString()
            : value.ValueKind == JsonValueKind.Number ? value.GetRawText()
            : null;
    }

    private static string FormatTrackTime(double totalSeconds)
    {
        var seconds = Math.Max(0, (int)totalSeconds);
        return seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
    }

    private static async Task<string> RunBusctlAsync(params string[] args)
    {
        var start = new ProcessStartInfo("busctl") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        if (process is null) return "";
        var outputTask = process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        return process.ExitCode == 0 ? await outputTask : "";
    }

    private async Task SendMediaCommandAsync(string command)
    {
        var service = _activeMediaService;
        if (service is null) return;
        await RunBusctlAsync("--user", "call", service, "/org/mpris/MediaPlayer2", "org.mpris.MediaPlayer2.Player", command);
        await Task.Delay(150);
        await RefreshMediaStatusAsync();
        if (command is "Next" or "Previous") ShowPlaybackFeedback(command == "Next" ? "Next track" : "Previous track");
    }

    private async void MediaPrevious_Click(object? sender, RoutedEventArgs e) => await SendMediaCommandAsync("Previous");
    private async void MediaPlayPause_Click(object? sender, RoutedEventArgs e) => await SendMediaCommandAsync("PlayPause");
    private async void MediaNext_Click(object? sender, RoutedEventArgs e) => await SendMediaCommandAsync("Next");

    private void DrawerSearch_Changed(object? sender, TextChangedEventArgs e) => ApplyDrawerFilter();

    private void DrawerApp_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: DesktopApp app } && Launch(app))
        {
            SetAppsDrawerVisible(false);
        }
    }

    private void RecordAppIconOrigin(Control? source, DesktopApp? app)
    {
        if (source is null) return;
        try
        {
            var topLeft = source.TranslatePoint(new Point(0, 0), this);
            if (topLeft is null) return;
            var x = (int)Math.Round(topLeft.Value.X);
            var y = (int)Math.Round(topLeft.Value.Y);
            var w = Math.Max(32, (int)Math.Round(source.Bounds.Width));
            var h = Math.Max(32, (int)Math.Round(source.Bounds.Height));
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrWhiteSpace(runtime)) return;

            var launchPath = Path.Combine(runtime, "voltrix-launch-origin");
            File.WriteAllText(launchPath + ".tmp", $"{x} {y} {w} {h}\n");
            File.Move(launchPath + ".tmp", launchPath, true);

            if (app is not null && !string.IsNullOrWhiteSpace(app.Id))
            {
                var tablePath = Path.Combine(runtime, "voltrix-icon-rects.tsv");
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(tablePath))
                {
                    foreach (var line in File.ReadAllLines(tablePath))
                    {
                        var parts = line.Split('\t');
                        if (parts.Length == 5 && !string.IsNullOrWhiteSpace(parts[0]))
                            map[parts[0]] = line;
                    }
                }
                var key = app.Id.Trim();
                map[key] = $"{key}\t{x}\t{y}\t{w}\t{h}";
                if (!string.IsNullOrWhiteSpace(app.Name))
                    map[app.Name.Trim()] = $"{app.Name.Trim()}\t{x}\t{y}\t{w}\t{h}";
                File.WriteAllText(tablePath + ".tmp", string.Join('\n', map.Values) + "\n");
                File.Move(tablePath + ".tmp", tablePath, true);
            }
        }
        catch { }
    }

    private void DockApp_Click(object? sender, RoutedEventArgs e)
    {
        if (_dockReorderDragging)
        {
            _suppressNextDockClick = true;
            e.Handled = true;
            return;
        }
        if (_suppressNextDockClick)
        {
            _suppressNextDockClick = false;
            e.Handled = true;
            return;
        }
        if (sender is not Button { DataContext: DesktopApp app } button) return;
        RecordAppIconOrigin(button, app);
        if (app.TaskCount > 1)
        {
            var tasks = _dockWindows
                .Where(window => MatchesApp(app, window.AppId))
                .OrderBy(window => window.FrameId)
                .ToList();
            if (tasks.Count == 0)
            {
                ShowDockMenu(app, button);
                return;
            }

            var recentCycle = _dockCycleAppId == app.Id && Environment.TickCount64 - _dockCycleLastClick < 1000;
            var activeIndex = recentCycle ? tasks.FindIndex(window => window.FrameId == _dockCycleFrameId)
                : tasks.FindIndex(window => window.IsActive);
            var next = activeIndex >= 0
                ? tasks[(activeIndex + 1) % tasks.Count]
                : tasks.FirstOrDefault(window => !window.IsMinimized && !window.IsMinimizing) ?? tasks[0];
            _dockCycleAppId = app.Id;
            _dockCycleFrameId = next.FrameId;
            _dockCycleLastClick = Environment.TickCount64;
            SendDockAction(next.IsMinimized || next.IsMinimizing ? "restore" : "activate", next.FrameId);
            return;
        }
        if (app.IsRunning && app.RunningFrameId is { } frameId)
        {
            SendDockAction("toggle", frameId);
            return;
        }
        else if (!Launch(app)) return;
        SetDockVisible(false);
    }

    // MiniDock: a second, smaller Dock on the Dock's bottom-left side, only for Voltrix's own apps. It uses the real app objects,
    // so running state is shared, and it is shown/hidden together with the Dock (SetDockVisible).
    private void RefreshMiniDockApps()
    {
        WireMiniDockTimers();
        var wanted = MiniDockNames;
        SetMiniDockApps(wanted.Select(name => _allApps.FirstOrDefault(app => app.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                  .Where(app => app is not null).Cast<DesktopApp>().ToList());
    }

    private bool _miniDockTargetVisible;
    private readonly DispatcherTimer _miniDockLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _miniDockHideTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _miniDockTimersWired;

    private void WireMiniDockTimers()
    {
        if (_miniDockTimersWired) return;
        _miniDockTimersWired = true;
        _miniDockLeaveTimer.Tick += (_, _) =>
        {
            _miniDockLeaveTimer.Stop();
            if (_miniDockTargetVisible && !_elevatorPickerOpen && !IsPointerInMiniDockKeepAlive(_lastPointerPosition)) SetMiniDockVisible(false);
        };
        _miniDockHideTimer.Tick += (_, _) =>
        {
            _miniDockHideTimer.Stop();
            if (!_miniDockTargetVisible) { MiniDockSurface.IsVisible = false; _overlayRegionSignature = ""; PublishOverlayRegions(); }
        };
    }

    private void UpdateMiniDockLayout()
    {
        // MiniDock is centred in the space between the Sidebar and the Dock; both are measured from the same area, so it works while either is hidden.
        var rail = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var area = DesktopRoot.Bounds.Width - rail;
        if (area <= 0) return;
        var dockLeft = (area - DockPanel.Width) / 2;               // where the Dock starts, measured from the Sidebar's edge
        MiniDockSurface.Margin = new Thickness(Math.Max(8, (dockLeft - MiniDock.Width) / 2), 0, 0, 0);
    }

    /// <summary>MiniDock's own bottom-edge hover strip: only over the place where MiniDock appears, so the Dock's area never triggers it.</summary>
    private Rect GetMiniDockActivationArea()
    {
        var edge = GetEdgeActivationArea(top: false);
        if (edge == default) return default;
        var x = DesktopRoot.ColumnDefinitions[0].Width.Value + MiniDockSurface.Margin.Left;
        return new Rect(x, edge.Y, MiniDock.Width, edge.Height);
    }

    private bool IsPointerInMiniDockKeepAlive(Point point)
    {
        if (_dockMenuOpen && DockUnpinMenu.IsPointerOver) return true;
        var strip = GetMiniDockActivationArea();
        if (strip != default && point.X >= strip.X && point.X < strip.Right && point.Y >= strip.Y && point.Y <= strip.Bottom) return true;
        if (!MiniDockSurface.IsVisible) return false;
        var origin = MiniDock.TranslatePoint(new Point(0, 0), DesktopRoot);
        return origin is { } o && new Rect(o, MiniDock.Bounds.Size).Inflate(6).Contains(point);
    }

    private void SetMiniDockVisible(bool visible)
    {
        _miniDockLeaveTimer.Stop();
        if (_miniDockTargetVisible == visible) return;
        _miniDockTargetVisible = visible;
        if (visible)
        {
            _miniDockHideTimer.Stop();
            UpdateMiniDockLayout();
            MiniDockSurface.IsVisible = true;
            MorphAnimator.MorphOpenFromEdge(MiniDock, MorphEdge.Bottom);
        }
        else
        {
            _miniDockHideTimer.Stop();
            MorphAnimator.MorphCloseToEdge(MiniDock, MorphEdge.Bottom, () =>
            {
                if (!_miniDockTargetVisible)
                {
                    MiniDockSurface.IsVisible = false;
                    _overlayRegionSignature = "";
                    PublishOverlayRegions();
                }
            });
        }
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private void MiniDock_PointerEntered(object? sender, PointerEventArgs e) => _miniDockLeaveTimer.Stop();

    private void MiniDock_PointerExited(object? sender, PointerEventArgs e)
    {
        if (_miniDockTargetVisible && !_miniDockLeaveTimer.IsEnabled) _miniDockLeaveTimer.Start();
    }

    private void UpdateMiniDockHover(Point point)
    {
        if (_drawerTargetVisible || AppsDrawer.IsVisible) { if (_miniDockTargetVisible) SetMiniDockVisible(false); return; }
        if (IsPointerInMiniDockKeepAlive(point))
        {
            _miniDockLeaveTimer.Stop();
            SetMiniDockVisible(true);
        }
        else if (_miniDockTargetVisible && !_miniDockLeaveTimer.IsEnabled)
            _miniDockLeaveTimer.Start();
    }

    // The order the MiniDock shows them in (set by the owner, not A-Z).
    private static readonly string[] MiniDockNames = { "Filewave", "XCU", "Musify", "Aurevia", "Medialux", "HIDE", "HIDE-Lite", "Ariasphere", "XoArx", "Settings" };

    private static bool IsMiniDockApp(DesktopApp app) =>
        MiniDockNames.Any(name => name.Equals(app.Name, StringComparison.OrdinalIgnoreCase));

    private void MiniDockApp_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Button { DataContext: DesktopApp app } button) return;
        if (!e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
        ShowDockMenu(app, button);
        e.Handled = true;
    }

    private void MiniDockApp_Click(object? sender, RoutedEventArgs e)
    {
        // Same behaviour as a pinned app in the Dock: launch when closed, toggle when one window, cycle when several.
        if (sender is not Button { DataContext: DesktopApp app } button) return;
        RecordAppIconOrigin(button, app);
        var tasks = _dockWindows.Where(window => MatchesApp(app, window.AppId)).OrderBy(window => window.FrameId).ToList();
        if (tasks.Count == 0) { Launch(app); SetMiniDockVisible(false); return; }
        if (tasks.Count == 1)
        {
            SendDockAction("toggle", tasks[0].FrameId);
            return;
        }
        var recentCycle = _dockCycleAppId == app.Id && Environment.TickCount64 - _dockCycleLastClick < 1000;
        var activeIndex = recentCycle ? tasks.FindIndex(window => window.FrameId == _dockCycleFrameId)
            : tasks.FindIndex(window => window.IsActive);
        var next = activeIndex >= 0
            ? tasks[(activeIndex + 1) % tasks.Count]
            : tasks.FirstOrDefault(window => !window.IsMinimized && !window.IsMinimizing) ?? tasks[0];
        _dockCycleAppId = app.Id;
        _dockCycleFrameId = next.FrameId;
        _dockCycleLastClick = Environment.TickCount64;
        SendDockAction(next.IsMinimized || next.IsMinimizing ? "restore" : "activate", next.FrameId);
    }

    private string? _drawerMenuAppId;

    private void DrawerRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { DataContext: DesktopApp app } row) return;
        if (!e.GetCurrentPoint(row).Properties.IsRightButtonPressed) return;
        e.Handled = true;
        _drawerMenuAppId = app.Id;
        DrawerMenuTitle.Text = app.Name;
        DrawerMenuPin.Content = app.IsPinned ? "Unpin app from Dock" : "Pin app to Dock";
        DrawerMenuFav.Content = IsFav(app.Id) ? "Remove from FavDock" : "Add to FavDock";
        DrawerMenuClose.IsVisible = app.IsRunning;
        DrawerMenuUninstall.IsVisible = CanUninstall(app);
        DrawerMenuLayer.IsVisible = true;
        DrawerMenu.Measure(DrawerMenuLayer.Bounds.Size);
        var size = DrawerMenu.DesiredSize;
        var point = e.GetPosition(DrawerMenuLayer);
        var bounds = DrawerMenuLayer.Bounds.Size;
        Canvas.SetLeft(DrawerMenu, Math.Clamp(point.X, 0, Math.Max(0, bounds.Width - size.Width)));
        Canvas.SetTop(DrawerMenu, Math.Clamp(point.Y, 0, Math.Max(0, bounds.Height - size.Height)));
        DrawerMenu.Opacity = 0;
        Dispatcher.UIThread.Post(() => { if (DrawerMenuLayer.IsVisible) DrawerMenu.Opacity = 1; }, DispatcherPriority.Render);
    }

    private void HideDrawerMenu()
    {
        _drawerMenuAppId = null;
        DrawerMenu.Opacity = 0;
        DrawerMenuLayer.IsVisible = false;
    }

    private void DrawerMenuLayer_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        HideDrawerMenu();
        e.Handled = true;
    }

    private void DrawerMenu_PointerPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    private void DrawerMenuItem_Click(object? sender, RoutedEventArgs e)
    {
        var id = _drawerMenuAppId;
        var action = (sender as Button)?.Tag as string;
        HideDrawerMenu();
        var app = id is null ? null : _allApps.FirstOrDefault(candidate => candidate.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (app is null) return;
        switch (action)
        {
            case "open":
                if (Launch(app)) SetAppsDrawerVisible(false);
                break;
            case "pin":
                if (app.IsPinned) UnpinApp(app.Id); else PinApp(app.Id);
                break;
            case "fav":
                ToggleFavDock(app.Id);
                break;
            case "close":
                _dockMenuAppId = app.Id;
                DockEndTask_Click(null, e);
                break;
            case "uninstall":
                UninstallApp(app);
                break;
        }
    }

    private void PinApp_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem item)
            PinApp((item.CommandParameter as string) ?? (item.DataContext as DesktopApp)?.Id);
    }

    private void PinAppButton_Click(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { Tag: string id }) return;
        if (_pinnedAppIds.Contains(id, StringComparer.OrdinalIgnoreCase)) UnpinApp(id);
        else PinApp(id);
    }

    private void PinApp(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var isSteamGame = id.StartsWith("steam_app_", StringComparison.OrdinalIgnoreCase);
        if ((!isSteamGame && !_allApps.Any(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            || _pinnedAppIds.Contains(id, StringComparer.OrdinalIgnoreCase)) return;
        _pinnedAppIds.Add(id);
        SaveDockPins();
        UpdateDockApps();
    }

    private void ResetDockReorder()
    {
        if (_dockReorderButton is not null)
        {
            _dockReorderButton.RenderTransform = null;
            _dockReorderButton.ZIndex = 0;
        }
        _dockReorderAppId = null;
        _dockReorderButton = null;
        _dockReorderDragging = false;
    }

    // A rebuilt dock or an interrupted grab can drop the release; without this the stale
    // drag state blocks the next drag and freezes dock state refreshes.
    private void DockApp_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!ReferenceEquals(sender, _dockReorderButton)) return;
        if (_dockReorderDragging)
        {
            _suppressNextDockClick = true;
            Dispatcher.UIThread.Post(() => _suppressNextDockClick = false, DispatcherPriority.Background);
        }
        ResetDockReorder();
    }

    private static Button? DockButtonOf(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = visual.GetVisualParent())
            if (visual is Button button && button.Classes.Contains("dock-app")) return button;
        return null;
    }

    private void DockApp_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DockButtonOf(e.Source) is not { DataContext: DesktopApp app } button) return;
        if (e.Source is Visual source && source.GetVisualAncestors().OfType<Button>()
            .Any(control => control.Classes.Contains("dock-pin-toggle"))) return;
        if (e.GetCurrentPoint(button).Properties.IsRightButtonPressed)
        {
            ShowDockMenu(app, button);
            e.Handled = true;
            return;
        }
        if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        ResetDockReorder();
        _dockReorderAppId = app.Id;
        _dockReorderButton = button;
        _dockReorderStart = e.GetPosition(DockAppsList);
        _dockReorderDragging = false;
        e.Pointer.Capture(button);
    }

    private void DockApp_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dockReorderAppId is null || !ReferenceEquals(DockButtonOf(e.Source), _dockReorderButton) || _dockReorderButton is null) return;
        if (!e.GetCurrentPoint(_dockReorderButton).Properties.IsLeftButtonPressed) return;
        var position = e.GetPosition(DockAppsList);
        var delta = position - _dockReorderStart;
        if (!_dockReorderDragging && Math.Abs(delta.X) + Math.Abs(delta.Y) < 10) return;
        _dockReorderDragging = true;
        _dockReorderButton.ZIndex = 10;
        _dockReorderButton.RenderTransform = new TranslateTransform(delta.X, -5);
        e.Handled = true;
    }

    private void DockApp_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dockReorderAppId is null || !ReferenceEquals(DockButtonOf(e.Source), _dockReorderButton)) return;
        var draggedId = _dockReorderAppId;
        var dragged = _dockReorderDragging;
        var pressedButton = _dockReorderButton;
        ResetDockReorder();
        // A plain click must reach the button untouched: releasing the capture here (this tunnel handler runs
        // before the button's own release handling) would cancel its pressed state and swallow Click, which
        // drives launching and the multi-window cycle. Only a finished drag releases the capture itself.
        if (!dragged)
        {
            // Let the button finish its own release (and raise Click) first, then drop the capture we took on press.
            var pointer = e.Pointer;
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(pointer.Captured, pressedButton)) pointer.Capture(null); }, DispatcherPriority.Input);
            return;
        }
        e.Pointer.Capture(null);

        _suppressNextDockClick = true;
        Dispatcher.UIThread.Post(() => _suppressNextDockClick = false, DispatcherPriority.Background);
        var pointerX = e.GetPosition(DockAppsList).X;
        var target = DockAppsList.GetVisualDescendants().OfType<Button>()
            .Where(button => button.DataContext is DesktopApp { IsElevator: false } app && !app.Id.Equals(draggedId, StringComparison.OrdinalIgnoreCase))
            .Select(button => (App: (DesktopApp)button.DataContext!, Center: button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), DockAppsList)?.X ?? double.MaxValue))
            .OrderBy(item => item.Center)
            .FirstOrDefault(item => item.Center >= pointerX);
        var oldIndex = _dockOrderAppIds.FindIndex(id => id.Equals(draggedId, StringComparison.OrdinalIgnoreCase));
        if (oldIndex >= 0)
        {
            _dockOrderAppIds.RemoveAt(oldIndex);
            var targetIndex = target.App is null
                ? _dockOrderAppIds.Count
                : _dockOrderAppIds.FindIndex(id => id.Equals(target.App.Id, StringComparison.OrdinalIgnoreCase));
            if (targetIndex < 0) targetIndex = _dockOrderAppIds.Count;
            _dockOrderAppIds.Insert(Math.Clamp(targetIndex, 0, _dockOrderAppIds.Count), draggedId);
            // Dragging an app that is not pinned reorders it among the other unpinned apps only; it cannot move in among the pinned ones.
            if (!_pinnedAppIds.Contains(draggedId, StringComparer.OrdinalIgnoreCase) && _dockOpenOrder.RemoveAll(id => id.Equals(draggedId, StringComparison.OrdinalIgnoreCase)) > 0)
            {
                var before = target.App is not null ? _dockOpenOrder.FindIndex(id => id.Equals(target.App.Id, StringComparison.OrdinalIgnoreCase)) : -1;
                _dockOpenOrder.Insert(before >= 0 ? before : target.App is null ? _dockOpenOrder.Count : 0, draggedId);
            }
            SaveDockOrder();
            UpdateDockApps();
        }
        e.Handled = true;
    }

    private void ShowDockMenu(DesktopApp app, Button button)
    {
        _favMenuFromFavDock = false;   // FavDock_PointerPressed sets it again right after this returns
        _dockMenuAppId = app.Id;
        DockMenuTitle.Text = app.Name;
        DockTaskActions.Children.Clear();
        DockTaskActions.IsVisible = app.TaskCount > 1;
        DockTaskActionsScroll.IsVisible = app.TaskCount > 1;
        foreach (var task in app.Tasks)
        {
            var title = string.IsNullOrWhiteSpace(task.Title) ? "Untitled window" : task.Title;
            var taskButton = new Button
            {
                Content = $"{(task.IsMinimized ? "↗  " : task.IsActive ? "●  " : "○  ")}{title}",
                Classes = { "quick-panel-item" },
                Tag = task.FrameId.ToString(),
                BorderThickness = new Thickness(0),
                Foreground = task.IsActive ? Voltrix.Shared.AccentTheme.Solid() : new SolidColorBrush(Color.Parse("#F4F0FA")),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(10, 7),
                MaxWidth = 320
            };
            taskButton.Click += DockTaskItem_Click;
            DockTaskActions.Children.Add(taskButton);
        }
        DockOpenNewTaskButton.IsVisible = app.IsRunning;
        DockEndTaskButton.IsVisible = app.IsRunning;
        DockEndTaskForceButton.IsVisible = true;
        DockEndTaskForceButton.IsEnabled = true;
        DockEndAllTasksButton.IsVisible = _dockWindows.Count > 0;
        DockEndAllTasksButton.Content = "End all tasks";
        var fromMiniDock = IsFromPanel(button, MiniDock);
        var hidePin = fromMiniDock || IsMiniDockApp(app);
        DockUnpinButton.Content = app.IsPinned ? "Unpin app from Dock" : "Pin app to Dock";
        DockUnpinButton.IsVisible = !hidePin;
        DockFavButton.Content = IsFav(app.Id) ? "Remove from FavDock" : "Add to FavDock";
        var appFrameIds = app.Tasks.Select(t => t.FrameId).Distinct().ToArray();
        DockMoveModeDropdown.IsVisible = false;
        DockMoveModeButton.Content = "Move to Mode-System ▸";
        DockMoveModeButton.IsVisible = app.IsRunning && appFrameIds.Length > 0;
        if (DockMoveModeButton.IsVisible)
            PopulateMoveModeList(DockMoveModeList, appFrameIds, ModeSystemManager.GetCurrentMode(DisplayIndex).Index, () => SetDockMenuVisible(false));
        DockEndTaskButton.Content = "Close app";
        DockContextActions.Spacing = app.IsRunning ? 2 : 0;
        if (!app.IsRunning && !app.IsPinned && !IsFav(app.Id) && !fromMiniDock)
        {
            DockOpenNewTaskButton.IsVisible = false;
            DockEndTaskButton.IsVisible = false;
            DockEndTaskForceButton.IsVisible = false;
            SetDockMenuVisible(false);
            return;
        }
        DockUnpinMenu.IsVisible = true;
        var viewport = DesktopRoot.Bounds.Size;
        DockUnpinMenu.MaxHeight = Math.Max(1, viewport.Height - 16);
        DockUnpinMenu.MaxWidth = Math.Max(1, viewport.Width - 16);
        // The action list can be shorter or taller than the previous app's.
        // Finish layout before using its height as the Dock anchor offset.
        DockUnpinMenu.InvalidateMeasure();
        DockUnpinMenu.UpdateLayout();
        DockUnpinMenu.Measure(viewport);
        var menuSize = DockUnpinMenu.DesiredSize;
        if (menuSize.Width <= 0 || menuSize.Height <= 0)
            menuSize = DockUnpinMenu.Bounds.Size;
        var fromFavDock = IsFromPanel(button, FavDock);
        var anchorPanel = fromFavDock ? (Control)FavDock : fromMiniDock ? MiniDock : DockPanel;
        var icon = button.TranslatePoint(new Point(button.Bounds.Width / 2, 0), DockMenuOverlay);
        var dock = anchorPanel.TranslatePoint(new Point(0, 0), DockMenuOverlay);
        if (icon is null || dock is null) { SetDockMenuVisible(false); return; }
        var menuX = Math.Clamp(icon.Value.X - menuSize.Width / 2, 8,
            Math.Max(8, viewport.Width - menuSize.Width - 8));
        var anchorY = fromFavDock
            ? Math.Min(dock.Value.Y, viewport.Height - Math.Max(anchorPanel.Bounds.Height, 66))
            : dock.Value.Y;
        var above = anchorY - menuSize.Height - 8;
        var below = anchorY + anchorPanel.Bounds.Height + 8;
        var menuY = above >= 8 ? above : Math.Min(below, Math.Max(8, viewport.Height - menuSize.Height - 8));
        Canvas.SetLeft(DockUnpinMenu, menuX);
        Canvas.SetTop(DockUnpinMenu, menuY);
        SetDockMenuVisible(true, button);
        _dockLeaveTimer.Stop();
        _miniDockLeaveTimer.Stop();
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private void DockTaskItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string value } || !ulong.TryParse(value, out var frameId)) return;
        var task = _dockWindows.FirstOrDefault(window => window.FrameId == frameId);
        if (task is null) return;
        SendDockAction(task.IsMinimized ? "restore" : "activate", frameId);
        SetDockMenuVisible(false);
    }

    private void DockMenu_PointerEntered(object? sender, PointerEventArgs e) => _dockMenuLeaveTimer.Stop();

    private void DockMenu_PointerExited(object? sender, PointerEventArgs e)
    {
        if (_dockMenuOpen) _dockMenuLeaveTimer.Start();
    }

    private void SetDockMenuVisible(bool visible, Control? anchor = null)
    {
        if (visible)
        {
            _dockMenuLeaveTimer.Stop();
            ++_dockMenuTransitionGeneration;
            _dockMenuOpen = true;
            DockMenuOverlay.IsHitTestVisible = true;
            MorphAnimator.MorphOpen(anchor ?? DockPanel, DockUnpinMenu, DesktopRoot);
            return;
        }
        if (!_dockMenuOpen) return;
        _dockMenuLeaveTimer.Stop();
        _dockMenuOpen = false;
        DockMoveModeDropdown.IsVisible = false;
        ++_dockMenuTransitionGeneration;
        if (!_windowMenuOpen)
            DockMenuOverlay.IsHitTestVisible = false;
        MorphAnimator.MorphClose(DockUnpinMenu, anchor, DesktopRoot, () =>
        {
            _overlayRegionSignature = "";
            PublishOverlayRegions();
        });
    }

    private async Task FinishDockMenuCloseAsync(int generation)
    {
        await Task.Delay(240);
        if (generation == _dockMenuTransitionGeneration && !_dockMenuOpen)
            DockUnpinMenu.IsVisible = false;
    }

    private void DockUnpinButton_Click(object? sender, RoutedEventArgs e)
    {
        SetDockMenuVisible(false);
        if (_dockMenuAppId is { } id)
        {
            if (_pinnedAppIds.Contains(id, StringComparer.OrdinalIgnoreCase)) UnpinApp(id);
            else PinApp(id);
        }
        _dockMenuAppId = null;
    }

    private void DockOpenNewTask_Click(object? sender, RoutedEventArgs e)
    {
        var app = _allApps.FirstOrDefault(candidate => candidate.Id.Equals(_dockMenuAppId, StringComparison.OrdinalIgnoreCase));
        SetDockMenuVisible(false);
        if (app is not null) Launch(app);
    }

    private async void DockEndTask_Click(object? sender, RoutedEventArgs e)
    {
        SetDockMenuVisible(false);
        if (_dockMenuAppId is null) return;
        var app = _allApps.FirstOrDefault(candidate => candidate.Id.Equals(_dockMenuAppId, StringComparison.OrdinalIgnoreCase));
        var frames = _dockWindows.Where(window => app is not null
                ? MatchesApp(app, window.AppId)
                : window.AppId.Equals(_dockMenuAppId, StringComparison.OrdinalIgnoreCase))
            .Select(window => window.FrameId).ToArray();
        if (frames.Length == 0) return;
        var trayWatcher = _trayWatcher ?? SharedTrayWatcher;
        if (app is not null && trayWatcher is not null)
        {
            foreach (var item in _trayItems)
            {
                var processId = await trayWatcher.GetProcessIdAsync(item.Id);
                if (processId is not { } pid) continue;
                string[] commandLine;
                try { commandLine = File.ReadAllText($"/proc/{pid}/cmdline").Split('\0', StringSplitOptions.RemoveEmptyEntries); }
                catch (IOException) { continue; }
                if (commandLine.Length == 0 || !MatchesApp(app, Path.GetFileNameWithoutExtension(commandLine[0]))) continue;
                StartupApps.HideToTray(pid);
                return;
            }
        }
        foreach (var frameId in frames) SendDockAction("minimize", frameId);
    }

    private void UnpinApp(string id)
    {
        _pinnedAppIds.RemoveAll(pinned => pinned.Equals(id, StringComparison.OrdinalIgnoreCase));
        SaveDockPins();
        UpdateDockApps();
    }

    private void CloseAppsDrawer_Click(object? sender, RoutedEventArgs e) => SetAppsDrawerVisible(false);

    private void ForceDismissSystemOverlays()
    {
        if (_screenshotSelectionActive) CancelScreenshotSelection();
        if (_advancedDrawerVisible) SetAdvancedDrawerVisible(false);
        _dockMenuLeaveTimer.Stop();
        _dockLeaveTimer.Stop();
        _quickPanelHideTimer.Stop();
        _hardwarePopupHideTimer.Stop();
        _hardwarePopupCloseTimer.Stop();
        _hardwarePopupVolumeSyncTimer.Stop();
        _brightnessPopupHideTimer.Stop();
        _brightnessPopupCloseTimer.Stop();
        _dynamicIslandHideTimer.Stop();
        _notificationPanelHideTimer.Stop();
        _trayMenuLeaveTimer.Stop();
        _overlayLeaveSince.Clear();
        SetDockMenuVisible(false);
        HideTrayContextMenu();
        SetAppsDrawerVisible(false);
        SetAdvancedDrawerVisible(false);
        SetDockVisible(false);
        CloseQuickPanel();
        SetNotificationPanelVisible(false);
        CloseRecentApps();
        SetDynamicIslandExpanded(false);
        _ = HidePowerOverlayAsync();
        WiFiLoginPanel.IsVisible = false;
        WiFiPassword.Text = "";
        _sidedialogVolumeVisibleUntil = 0;
        _sidedialogBrightnessVisibleUntil = 0;
        HideHardwarePopupAnimated();
        HideBrightnessPopupAnimated();
        TrayOverflowPanel.IsVisible = false;
        MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
        MorphAnimator.MorphCloseToEdge(NotificationCompact, MorphEdge.Top, hideOnComplete: false);
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private void Desktop_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift)
            _heldShiftKeys.Add(e.Key);
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
            _heldCtrlKeys.Add(e.Key);
        _shiftModifierDown = _heldShiftKeys.Count > 0 || (e.KeyModifiers & KeyModifiers.Shift) != 0;
        _ctrlModifierDown = _heldCtrlKeys.Count > 0 || (e.KeyModifiers & KeyModifiers.Control) != 0;
        UpdateShiftActionButtonLabels();
        if (_uninstallDialogOpen && e.Key == Key.Escape) { CloseUninstallDialog(); e.Handled = true; return; }
        if (e.Key == Key.Escape && (_windowMenuOpen || _dockMenuOpen))
        {
            SetWindowMenuVisible(false);
            SetDockMenuVisible(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && (_windowMenuOpen || _dockMenuOpen))
        {
            SetWindowMenuVisible(false);
            SetDockMenuVisible(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && TrayContextMenuPanel.IsVisible)
        {
            _trayMenuLeaveTimer.Stop();
            HideTrayContextMenu();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _modeConfigPanel is { IsVisible: true })
        {
            HideModeConfigPanel();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && NotificationPanel.IsVisible)
        {
            SetNotificationPanelVisible(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && PowerOverlay.IsVisible)
        {
            _ = HidePowerOverlayAsync();
            e.Handled = true;
            return;
        }
        if (_recentAppsVisible)
        {
            if (e.Key == Key.Escape)
            {
                CloseRecentApps();
                e.Handled = true;
            }
            else if (e.Key is Key.Left or Key.Up)
            {
                MoveRecentAppsSelection(e.Key == Key.Up ? -Math.Max(1, RecentAppsGrid.ColumnDefinitions.Count) : -1);
                e.Handled = true;
            }
            else if (e.Key is Key.Right or Key.Down)
            {
                MoveRecentAppsSelection(e.Key == Key.Down ? Math.Max(1, RecentAppsGrid.ColumnDefinitions.Count) : 1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ActivateSelectedRecentApp();
                e.Handled = true;
            }
            return;
        }
        if (e.Key is Key.LWin or Key.RWin)
        {
            if (_advancedDrawerVisible)
            {
                SetAdvancedDrawerVisible(false);
                SetAppsDrawerVisible(true);
            }
            else SetAppsDrawerVisible(!_drawerTargetVisible);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _advancedDrawerVisible && IsFolderOpen)
        {
            CloseFolderMorph();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _drawerTargetVisible)
        {
            SetAppsDrawerVisible(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _dynamicIslandExpanded)
        {
            SetDynamicIslandExpanded(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _dockTargetVisible)
        {
            SetDockVisible(false);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && _drawerTargetVisible)
        {
            var chosen = DrawerAppsList.SelectedItem as DesktopApp ?? _drawerApps.FirstOrDefault();
            if (chosen is not null && Launch(chosen)) SetAppsDrawerVisible(false);
            e.Handled = true;
        }
    }

    private void Desktop_KeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftShift or Key.RightShift)
            _heldShiftKeys.Remove(e.Key);
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
            _heldCtrlKeys.Remove(e.Key);
        _shiftModifierDown = _heldShiftKeys.Count > 0
            || (e.Key is not (Key.LeftShift or Key.RightShift) && (e.KeyModifiers & KeyModifiers.Shift) != 0);
        _ctrlModifierDown = _heldCtrlKeys.Count > 0
            || (e.Key is not (Key.LeftCtrl or Key.RightCtrl) && (e.KeyModifiers & KeyModifiers.Control) != 0);
        UpdateShiftActionButtonLabels();
    }

    private void UpdateShiftActionButtonLabels()
    {
        foreach (var update in _shiftActionButtonUpdates)
            update(_shiftModifierDown, _ctrlModifierDown);
    }

    private void Desktop_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (CaptureUiFrozen) return;
        if (_windowDragActive) return;
        var height = DesktopRoot.Bounds.Height;
        var width = DesktopRoot.Bounds.Width;
        if (height <= 0 || width <= 0) return;

        var point = e.GetPosition(DesktopRoot);
        var topEdge = GetEdgeActivationArea(top: true);
        var compactWidth = Math.Min(312.5, Math.Max(0, width - 92));
        var islandCenter = (width + 60) / 2;
        if (point.Y >= topEdge.Y && point.Y <= topEdge.Bottom &&
            Math.Abs(point.X - islandCenter) <= compactWidth / 2)
            DynamicIsland_PointerEntered(sender, e);
        if (point.Y >= topEdge.Y && point.Y <= topEdge.Bottom && point.X >= width - 296 && point.X <= width - 16)
            NotificationCompact_Entered(sender, e);
        _lastPointerPosition = point;
        _hasPointerPosition = true;
        foreach (var overlay in new Control[] { NotificationPanel, DrawerPanel, SystemQuickPanel, PerformanceQuickPanel, HardwarePopup, BrightnessPopup, TrayOverflowPanel, RecentAppsPanel })
            if (overlay.IsEffectivelyVisible && !overlay.IsPointerOver && !IsInOverlayHoverArea(overlay, point))
                OverlayDismiss_PointerExited(overlay, e);

        if (DockUnpinMenu.IsVisible)
        {
            var menuOrigin = DockUnpinMenu.TranslatePoint(new Point(0, 0), DesktopRoot);
            if (menuOrigin is not null && new Rect(menuOrigin.Value, DockUnpinMenu.Bounds.Size).Contains(point))
                _dockMenuLeaveTimer.Stop();
            else if (!_dockMenuLeaveTimer.IsEnabled)
                _dockMenuLeaveTimer.Start();
        }
        var onRightEdgeBrightness = IsInRightEdgeBrightnessArea(point);
        var insideBrightnessPopup = BrightnessPopup.IsVisible && GetPopupInteractionArea(BrightnessPopup).Contains(point);
        if (onRightEdgeBrightness && !_brightnessPopupEdgeRevealed && !BrightnessPopup.IsVisible)
        {
            _brightnessPopupEdgeRevealed = true;
            _ = RevealBrightnessPopupFromEdgeAsync();
        }
        else if (!onRightEdgeBrightness)
            _brightnessPopupEdgeRevealed = false;

        if (BrightnessPopup.IsVisible && (onRightEdgeBrightness || insideBrightnessPopup))
        {
            _brightnessPopupHideTimer.Stop();
            _brightnessPopupCloseTimer.Stop();
            MorphAnimator.MorphOpenFromEdge(BrightnessPopup, MorphEdge.Right);
        }
        else if (BrightnessPopup.IsVisible && !_brightnessPopupHideTimer.IsEnabled && !_brightnessPopupCloseTimer.IsEnabled)
        {
            _brightnessPopupHideTimer.Start();
        }

        var onRightEdgeVolume = IsInRightEdgeVolumeArea(point);
        var insideRightPopup = HardwarePopup.IsVisible && GetHardwarePopupInteractionArea().Contains(point);
        if (onRightEdgeVolume && !_hardwarePopupEdgeRevealed && !HardwarePopup.IsVisible)
        {
            _hardwarePopupEdgeRevealed = true;
            _ = RevealHardwarePopupFromEdgeAsync();
        }
        else if (!onRightEdgeVolume)
            _hardwarePopupEdgeRevealed = false;

        if (HardwarePopup.IsVisible && (onRightEdgeVolume || insideRightPopup))
        {
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupCloseTimer.Stop();
            MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
        }
        else if (HardwarePopup.IsVisible && !_hardwarePopupHideTimer.IsEnabled && !_hardwarePopupCloseTimer.IsEnabled)
        {
            _hardwarePopupHideTimer.Start();
        }
        if (_fullscreenAppActive)
        {
            if (point.X <= 3) SetFullscreenSidebarRevealed(true);
            else if (_fullscreenSidebarRevealed && point.X >= 62) SetFullscreenSidebarRevealed(false);
        }
        UpdateMiniDockHover(point);
        UpdateFavDockHover(point);
        // The drawer is Super-only. The bottom edge exclusively controls the Dock.
        if (_drawerTargetVisible || AppsDrawer.IsVisible) return;
        if (_dockMenuOpen)
        {
            _dockLeaveTimer.Stop();
            return;
        }

        var dockActivationArea = IsInDockActivationArea(point);
        var dockPanelArea = IsFromPanel(e.Source, DockPanel) || IsPointerInDockKeepAliveArea(point);
        _dockPointerHovered = _dockTargetVisible && IsPointerInsideDock(point);
        if (_dockTargetVisible || DockSurface.IsVisible)
        {
            if (dockPanelArea || dockActivationArea)
            {
                _dockLeaveTimer.Stop();
                SetDockVisible(true);
                return;
            }
            if (_dockTargetVisible && !_dockLeaveTimer.IsEnabled) _dockLeaveTimer.Start();
            return;
        }

        // The Dock opens from the bottom edge.
        if (dockActivationArea)
            SetDockVisible(true);
    }

    private void RefreshFullscreenSidebarState()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var active = File.Exists(Path.Combine(directory, "fullscreen-active"));
        if (_fullscreenAppActive == active) return;
        _fullscreenAppActive = active;
        SetFullscreenSidebarRevealed(active && IsPointerNearLeftEdge());
        _overlayRegionSignature = "";
    }

    private bool IsPointerNearLeftEdge()
    {
        return _hasPointerPosition && _lastPointerPosition.X <= 3;
    }

    private void SetFullscreenSidebarRevealed(bool revealed)
    {
        var changed = _fullscreenSidebarRevealed != revealed;
        _fullscreenSidebarRevealed = revealed;
        _sidebarTranslate.X = revealed || !_fullscreenAppActive ? 0 : -60;
        if (!changed) return;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private readonly Dictionary<Control, long> _overlayLeaveSince = new();
    private void RefreshOverlayPointer()
    {
        if (CaptureUiFrozen) return;
        SyncCursorBoundPopups();
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var isCursorDisplay = IsCursorOwnerWindow(this);
        try
        {
            var fields = File.ReadAllText(Path.Combine(directory, $"overlay-pointer-{DisplayIndex}")).Split(' ');
            if (fields.Length != 2 || !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
                !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)) return;
            var point = this.TranslatePoint(new Point(x, y), DesktopRoot);
            if (point is null) return;
            _lastPointerPosition = point.Value;
            UpdateFloatingDragTab(x, y, isCursorDisplay);
            UpdateMiniDockHover(point.Value);
            UpdateFavDockHover(point.Value);
            foreach (var panel in new Control[] { DockPanel, DynamicIslandShell, HardwarePopup, BrightnessPopup, NotificationCompact, NotificationPanel })
            {
                var inside = isCursorDisplay && panel.IsVisible && IsInOverlayHoverArea(panel, point.Value);
                if (isCursorDisplay && ReferenceEquals(panel, DynamicIslandShell) && Environment.TickCount64 < _islandPlaybackVisibleUntil) inside = true;
                if (isCursorDisplay && ReferenceEquals(panel, DockPanel)) inside |= _dockMenuOpen || IsInDockActivationArea(point.Value);
                if (isCursorDisplay && ReferenceEquals(panel, HardwarePopup)) inside |= IsInRightEdgeVolumeArea(point.Value) || Environment.TickCount64 < _sidedialogVolumeVisibleUntil;
                if (isCursorDisplay && ReferenceEquals(panel, BrightnessPopup)) inside |= IsInRightEdgeBrightnessArea(point.Value) || Environment.TickCount64 < _sidedialogBrightnessVisibleUntil;
                if (inside || _windowDragActive || _notificationDragActive)
                {
                    _overlayLeaveSince.Remove(panel);
                    if (ReferenceEquals(panel, HardwarePopup)) { _hardwarePopupHideTimer.Stop(); _hardwarePopupCloseTimer.Stop(); }
                    if (ReferenceEquals(panel, BrightnessPopup)) { _brightnessPopupHideTimer.Stop(); _brightnessPopupCloseTimer.Stop(); }
                    if (ReferenceEquals(panel, DockPanel)) _dockLeaveTimer.Stop();
                    continue;
                }
                if (!_overlayLeaveSince.TryGetValue(panel, out var since)) { _overlayLeaveSince[panel] = Environment.TickCount64; continue; }
                if (Environment.TickCount64 - since < 100) continue;
                if (ReferenceEquals(panel, DockPanel)) SetDockVisible(false);
                else if (ReferenceEquals(panel, DynamicIslandShell))
                {
                    SetDynamicIslandExpanded(false);
                    MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
                }
                else if (ReferenceEquals(panel, NotificationCompact)) MorphAnimator.MorphCloseToEdge(NotificationCompact, MorphEdge.Top, hideOnComplete: false);
                else if (ReferenceEquals(panel, NotificationPanel) && _notificationPanelTargetVisible) SetNotificationPanelVisible(false);
                else if (ReferenceEquals(panel, HardwarePopup)) HideHardwarePopupAnimated();
                else if (ReferenceEquals(panel, BrightnessPopup)) HideBrightnessPopupAnimated();
            }
            if (!isCursorDisplay)
            {
                if ((SystemQuickPanel.IsVisible || PerformanceQuickPanel.IsVisible) && !WiFiLoginPanel.IsVisible && !_wifiReturnToWireless)
                    CloseQuickPanel();
                if (TrayOverflowPanel.IsVisible)
                    TrayOverflowPanel.IsVisible = false;
            }
        }
        catch (IOException) { }
    }

    private Thickness OverlayHoverMargin(Control panel)
    {
        if (ReferenceEquals(panel, DockPanel) || ReferenceEquals(panel, DynamicIslandShell) ||
            ReferenceEquals(panel, HardwarePopup) || ReferenceEquals(panel, BrightnessPopup) || ReferenceEquals(panel, NotificationCompact) || ReferenceEquals(panel, NotificationPanel))
            return new Thickness(10);

        double left = 0, top = 0, right = 0, bottom = 0;
        for (Control? current = panel; current is not null && current != DesktopRoot; current = current.Parent as Control)
        {
            left += Math.Max(0, current.Margin.Left); top += Math.Max(0, current.Margin.Top);
            right += Math.Max(0, current.Margin.Right); bottom += Math.Max(0, current.Margin.Bottom);
        }
        return new Thickness(left, top, right, bottom);
    }

    private bool IsInOverlayHoverArea(Control panel, Point point)
    {
        if (!panel.IsEffectivelyVisible) return false;
        var margin = OverlayHoverMargin(panel);
        var start = panel.TranslatePoint(new Point(-margin.Left, -margin.Top), DesktopRoot);
        var end = panel.TranslatePoint(new Point(panel.Bounds.Width + margin.Right, panel.Bounds.Height + margin.Bottom), DesktopRoot);
        return start is { } a && end is { } b && new Rect(a, b).Contains(point);
    }

    private long _sidedialogVolumeVisibleUntil;
    private int _sidedialogVolumeGeneration;
    private async void HoldSidedialogFeedback()
    {
        var generation = ++_sidedialogVolumeGeneration;
        _sidedialogVolumeVisibleUntil = Environment.TickCount64 + 2000;
        _hardwarePopupHideTimer.Stop();
        _hardwarePopupCloseTimer.Stop();
        HardwarePopup.IsVisible = true;
        MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
        PublishOverlayRegions();
        await Task.Delay(2000);
        if (generation == _sidedialogVolumeGeneration && !IsInOverlayHoverArea(HardwarePopup, _lastPointerPosition))
            HideHardwarePopupAnimated();
    }

    private long _sidedialogBrightnessVisibleUntil;
    private int _sidedialogBrightnessGeneration;
    private async void HoldBrightnessSidedialogFeedback()
    {
        var generation = ++_sidedialogBrightnessGeneration;
        _sidedialogBrightnessVisibleUntil = Environment.TickCount64 + 2000;
        _brightnessPopupHideTimer.Stop();
        _brightnessPopupCloseTimer.Stop();
        BrightnessPopup.IsVisible = true;
        MorphAnimator.MorphOpenFromEdge(BrightnessPopup, MorphEdge.Right);
        PublishOverlayRegions();
        await Task.Delay(2000);
        if (generation == _sidedialogBrightnessGeneration && !IsInOverlayHoverArea(BrightnessPopup, _lastPointerPosition))
            HideBrightnessPopupAnimated();
    }

    private void HideBrightnessPopupAnimated()
    {
        if (CaptureUiFrozen) return;
        if (Environment.TickCount64 < _sidedialogBrightnessVisibleUntil || !BrightnessPopup.IsVisible || _brightnessPopupCloseTimer.IsEnabled) return;
        _brightnessPopupHideTimer.Stop();
        MorphAnimator.MorphCloseToEdge(BrightnessPopup, MorphEdge.Right);
        _brightnessPopupCloseTimer.Start();
    }

    private void HideHardwarePopupAnimated()
    {
        if (CaptureUiFrozen) return;
        if (Environment.TickCount64 < _sidedialogVolumeVisibleUntil || !HardwarePopup.IsVisible || _hardwarePopupCloseTimer.IsEnabled) return;
        _hardwarePopupHideTimer.Stop();
        MorphAnimator.MorphCloseToEdge(HardwarePopup, MorphEdge.Right);
        _hardwarePopupCloseTimer.Start();
    }

    private async void OverlayDismiss_PointerExited(object? sender, PointerEventArgs e)
    {
        await Task.Delay(100);
        if (CaptureUiFrozen) return;
        if (sender is Control hovered && (hovered.IsPointerOver || IsInOverlayHoverArea(hovered, _lastPointerPosition))) return;
        if (sender is not Control panel || !panel.IsEffectivelyVisible || panel.IsPointerOver || e.Pointer.Captured is not null || _windowDragActive) return;
        var point = _lastPointerPosition;
        if (IsInOverlayHoverArea(panel, point)) return;
        if (ReferenceEquals(panel, SystemQuickPanel) && (WiFiLoginPanel.IsVisible || _wifiReturnToWireless)) return;
        if (ReferenceEquals(panel, DockPanel))
        {
            if (!IsPointerInDockKeepAliveArea(point) && !_dockMenuOpen) SetDockVisible(false);
        }
        else if (ReferenceEquals(panel, DrawerPanel)) SetAppsDrawerVisible(false);
        else if (ReferenceEquals(panel, SystemQuickPanel) || ReferenceEquals(panel, PerformanceQuickPanel))
        {
            if (!SystemQuickPanel.IsPointerOver && !PerformanceQuickPanel.IsPointerOver) CloseQuickPanel();
        }
        else if (ReferenceEquals(panel, NotificationPanel)) SetNotificationPanelVisible(false);
        else if (ReferenceEquals(panel, RecentAppsPanel)) CloseRecentApps();
        else if (ReferenceEquals(panel, PowerPanel)) _ = HidePowerOverlayAsync();
        else if (ReferenceEquals(panel, DockUnpinMenu)) SetDockMenuVisible(false);
        else if (ReferenceEquals(panel, TrayContextMenuPanel)) HideTrayContextMenu();
        else if (ReferenceEquals(panel, HardwarePopup))
        {
            if (IsInRightEdgeVolumeArea(point) || GetHardwarePopupInteractionArea().Contains(point)) return;
            HideHardwarePopupAnimated();
        }
        else if (ReferenceEquals(panel, BrightnessPopup))
        {
            if (IsInRightEdgeBrightnessArea(point) || GetPopupInteractionArea(BrightnessPopup).Contains(point)) return;
            HideBrightnessPopupAnimated();
        }
        else panel.IsVisible = false;
        PublishOverlayRegions();
    }

    private async void Desktop_PointerExited(object? sender, PointerEventArgs e)
    {
        await Task.Delay(100);
        if (CaptureUiFrozen) return;
        if (IsPointerOver) return;
        var point = e.GetPosition(DesktopRoot);
        _lastPointerPosition = point;
        _hasPointerPosition = true;
        _dockPointerHovered = false;
        if (_hardwarePopupEdgeRevealed)
        {
            _hardwarePopupEdgeRevealed = false;
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupCloseTimer.Stop();
            _brightnessPopupHideTimer.Stop();
            _brightnessPopupCloseTimer.Stop();
            _hardwarePopupHideTimer.Start();
        }
        if (IsPointerOver || _windowDragActive) return;
        if (_wifiReturnToWireless || WiFiLoginPanel.IsVisible || GetGlassPanels().Any(panel => IsInOverlayHoverArea(panel, point))) return;
        MorphAnimator.MorphCloseToEdge(NotificationCompact, MorphEdge.Top, hideOnComplete: false);
        PublishOverlayRegions();
        if (!_notificationDragActive && Environment.TickCount64 >= _islandPlaybackVisibleUntil)
        {
            SetDynamicIslandExpanded(false);
            MorphAnimator.MorphCloseToEdge(DynamicIslandShell, MorphEdge.Top, hideOnComplete: false);
            PublishOverlayRegions();
        }
        if (_fullscreenAppActive) SetFullscreenSidebarRevealed(false);
        if (_dockTargetVisible && !_dockMenuOpen && !IsPointerInDockKeepAliveArea(point)) SetDockVisible(false);
        if (_drawerTargetVisible) SetAppsDrawerVisible(false);
        if (SystemQuickPanel.IsVisible || PerformanceQuickPanel.IsVisible) CloseQuickPanel();
        if (NotificationPanel.IsVisible) SetNotificationPanelVisible(false);
        if (PowerOverlay.IsVisible) _ = HidePowerOverlayAsync();
        if (!IsInOverlayHoverArea(HardwarePopup, point)) HideHardwarePopupAnimated();
        TrayOverflowPanel.IsVisible = false;
        if (_recentAppsVisible) CloseRecentApps();
        HideTrayContextMenu();
        if (_dockMenuOpen && !_dockMenuLeaveTimer.IsEnabled) _dockMenuLeaveTimer.Start();
        PublishOverlayRegions();
    }

    private Rect GetDockActivationArea()
    {
        // As wide as the Dock itself and centered like it (the way the Island's trigger is as wide as the Island),
        // not the whole bottom edge of the screen.
        var edge = GetEdgeActivationArea(top: false);
        if (edge == default) return edge;
        var width = Math.Min(edge.Width, double.IsNaN(DockPanel.Width) || DockPanel.Width <= 0 ? 680 : DockPanel.Width);
        return new Rect(edge.X + (edge.Width - width) / 2, edge.Y, width, edge.Height);
    }

    private Rect NarrowToSideDialog(Rect edge) => edge;

    private bool IsInRightEdgeBrightnessArea(Point point)
    {
        var area = GetRightEdgeInteractionArea();
        if (area == default) return false;
        var midY = area.Y + area.Height / 2;
        return point.X >= area.X && point.X < area.Right &&
            point.Y >= area.Y && point.Y < midY;
    }

    private bool IsInRightEdgeVolumeArea(Point point)
    {
        var area = GetRightEdgeInteractionArea();
        if (area == default) return false;
        var midY = area.Y + area.Height / 2;
        return point.X >= area.X && point.X < area.Right &&
            point.Y >= midY && point.Y <= area.Bottom;
    }

    private bool IsInDockActivationArea(Point point)
    {
        var area = GetDockActivationArea();
        // The compositor clamps pointer coordinates to the inclusive bottom
        // edge, while Avalonia Rect.Contains treats its bottom as exclusive.
        // Include that boundary so Dock activates at the edge itself.
        return point.X >= area.X && point.X < area.Right &&
            point.Y >= area.Y && point.Y <= area.Bottom;
    }

    private Rect GetDockRoutingArea()
    {
        return GetEdgeRoutingArea(top: false);
    }

    private Rect GetRightEdgeInteractionArea()
    {
        var top = this.TranslatePoint(new Point(ClientSize.Width, 0), DesktopRoot);
        var bottom = this.TranslatePoint(new Point(ClientSize.Width, ClientSize.Height), DesktopRoot);
        if (top is null || bottom is null) return default;
        return NarrowToSideDialog(new Rect(top.Value.X - 1, Math.Min(top.Value.Y, bottom.Value.Y), 1,
            Math.Abs(bottom.Value.Y - top.Value.Y)));
    }

    private bool IsInRightEdgeActivationArea(Point point)
    {
        var area = GetRightEdgeInteractionArea();
        return point.X >= area.X && point.X < area.Right &&
            point.Y >= area.Y && point.Y <= area.Bottom;
    }

    private Rect GetRightEdgeRoutingArea()
    {
        var top = this.TranslatePoint(new Point(ClientSize.Width, 0), DesktopRoot);
        var bottom = this.TranslatePoint(new Point(ClientSize.Width, ClientSize.Height), DesktopRoot);
        if (top is null || bottom is null) return default;
        const double routingDepth = 10;
        return NarrowToSideDialog(new Rect(top.Value.X - routingDepth, Math.Min(top.Value.Y, bottom.Value.Y), routingDepth,
            Math.Abs(bottom.Value.Y - top.Value.Y)));
    }

    private Rect GetPopupInteractionArea(Control popup)
    {
        var origin = popup.TranslatePoint(new Point(0, 0), DesktopRoot);
        var margin = OverlayHoverMargin(popup);
        return origin is null ? default : new Rect(origin.Value.X - margin.Left, origin.Value.Y - margin.Top,
            popup.Bounds.Width + margin.Left + margin.Right, popup.Bounds.Height + margin.Top + margin.Bottom);
    }

    private Rect GetHardwarePopupInteractionArea() => GetPopupInteractionArea(HardwarePopup);

    private void BrightnessPopup_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (!BrightnessPopup.IsVisible) return;
        _brightnessPopupHideTimer.Stop();
        _brightnessPopupCloseTimer.Stop();
        MorphAnimator.MorphOpenFromEdge(BrightnessPopup, MorphEdge.Right);
    }

    private void BrightnessPopup_PointerExited(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(DesktopRoot);
        if (IsInRightEdgeBrightnessArea(point) || GetPopupInteractionArea(BrightnessPopup).Contains(point))
        {
            BrightnessPopup_PointerEntered(sender, e);
            return;
        }
        _brightnessPopupEdgeRevealed = false;
        if (BrightnessPopup.IsVisible && !_brightnessPopupHideTimer.IsEnabled && !_brightnessPopupCloseTimer.IsEnabled)
            _brightnessPopupHideTimer.Start();
    }

    private void HardwarePopup_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (!HardwarePopup.IsVisible) return;
        _hardwarePopupHideTimer.Stop();
        _hardwarePopupCloseTimer.Stop();
        MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
    }

    private void HardwarePopup_PointerExited(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(DesktopRoot);
        if (IsInRightEdgeVolumeArea(point) || GetHardwarePopupInteractionArea().Contains(point))
        {
            HardwarePopup_PointerEntered(sender, e);
            return;
        }
        _hardwarePopupEdgeRevealed = false;
        if (HardwarePopup.IsVisible && !_hardwarePopupHideTimer.IsEnabled && !_hardwarePopupCloseTimer.IsEnabled)
            _hardwarePopupHideTimer.Start();
    }

    private Rect GetEdgeRoutingArea(bool top)
    {
        // Both panels use the same output-edge transform; route a few pixels
        // so compositor coordinate rounding cannot drop the edge event. Start
        // after the Sidebar so its top and bottom edges never activate panels.
        var width = DesktopRoot.Bounds.Width;
        if (width <= 0) return default;
        var sidebarWidth = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var windowEdge = new Point(0, top ? 0 : ClientSize.Height);
        var edge = this.TranslatePoint(windowEdge, DesktopRoot);
        if (edge is null) return default;
        const double routingDepth = 10;
        return new Rect(sidebarWidth, top ? edge.Value.Y : edge.Value.Y - routingDepth,
            Math.Max(0, width - sidebarWidth), routingDepth);
    }

    private Rect GetEdgeActivationArea(bool top)
    {
        // Convert the physical window edge into DesktopRoot coordinates for
        // the Dock so display spacing/transforms affect it alike.
        var width = DesktopRoot.Bounds.Width;
        if (width <= 0) return default;
        var sidebarWidth = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var windowEdge = new Point(0, top ? 0 : ClientSize.Height);
        var edge = this.TranslatePoint(windowEdge, DesktopRoot);
        if (edge is null) return default;
        var edgeDepth = 10;
        return top
            ? new Rect(sidebarWidth, edge.Value.Y, Math.Max(0, width - sidebarWidth), edgeDepth)
            : new Rect(sidebarWidth, edge.Value.Y - edgeDepth, Math.Max(0, width - sidebarWidth), edgeDepth);
    }

    private bool IsPointerInsideDrawer(Point point)
    {
        var rootWidth = DesktopRoot.Bounds.Width;
        var rootHeight = DesktopRoot.Bounds.Height;
        var sidebarWidth = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var panelWidth = DrawerPanel.Width;
        var panelHeight = DrawerPanel.Height;
        if (rootWidth <= 0 || rootHeight <= 0 || panelWidth <= 0 || panelHeight <= 0) return false;

        // Use the drawer's resting layout rectangle, not its animated render
        // transform. This keeps the complete panel, including the search/footer
        // area at the bottom, inside the hover region throughout the slide.
        var bottomMargin = AppsDrawer.Margin.Bottom;
        var mainWidth = rootWidth - sidebarWidth;
        var left = sidebarWidth + (mainWidth - panelWidth) / 2;
        var top = rootHeight - bottomMargin - panelHeight;
        var restingRect = new Rect(left, top, panelWidth, panelHeight)
            .Inflate(new Thickness(12, 12, 12, bottomMargin + 24));
        return restingRect.Contains(point);
    }

    private bool IsPointerInsideDock(Point point)
        => GetDockInteractionArea().Contains(point);

    private void DockPanel_PointerEntered(object? sender, PointerEventArgs e)
    {
        _dockPointerHovered = true;
        _dockLeaveTimer.Stop();
    }

    private void DockPanel_PointerExited(object? sender, PointerEventArgs e)
    {
        var point = e.GetPosition(DesktopRoot);
        _dockPointerHovered = IsPointerInsideDock(point);
        if (!_dockPointerHovered && _dockTargetVisible && !_drawerTargetVisible &&
            !IsPointerInDockKeepAliveArea(point) && !_dockLeaveTimer.IsEnabled)
            _dockLeaveTimer.Start();
    }

    private bool IsPointerInDockKeepAliveArea(Point point)
    {
        if (IsPointerInsideDock(point) || IsInOverlayHoverArea(DockPanel, point)) return true;
        var edge = GetDockActivationArea();
        return point.X >= edge.X && point.X <= edge.Right &&
            point.Y >= edge.Y && point.Y <= edge.Bottom;
    }

    private Rect GetDockInteractionArea()
    {
        if (DockPanel.Bounds.Width <= 0 || DockPanel.Bounds.Height <= 0) return default;
        // Use the Dock's current rendered bounds. A large resting-layout
        // activation rectangle kept the Dock alive while the pointer had
        // already moved onto an app, Sidebar, or desktop wallpaper.
        var origin = DockPanel.TranslatePoint(new Point(0, 0), DesktopRoot);
        return origin is null
            ? default
            : new Rect(origin.Value, DockPanel.Bounds.Size).Inflate(2);
    }

    private void Desktop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsFromPanel(e.Source, NotificationCompact) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            e.Handled = true;
            SetNotificationPanelVisible(true);
            return;
        }

        var windowPoint = e.GetPosition(this);
        var dismissedNotificationPanel = NotificationPanel.IsVisible && !IsFromPanel(e.Source, NotificationPanel);
        if (dismissedNotificationPanel)
            SetNotificationPanelVisible(false);
        var point = e.GetPosition(DesktopRoot);
        if (TrayOverflowPanel.IsVisible &&
            !IsFromPanel(e.Source, TrayOverflowPanel) &&
            !IsFromPanel(e.Source, SidebarTrayItems))
            TrayOverflowPanel.IsVisible = false;
        if (TrayContextMenuPanel.IsVisible &&
            !IsFromPanel(e.Source, TrayContextMenuPanel) &&
            !IsFromPanel(e.Source, SidebarTrayItems) &&
            !IsFromPanel(e.Source, TrayOverflowPanel))
            HideTrayContextMenu();
        if (_dockMenuOpen && !IsFromPanel(e.Source, DockUnpinMenu) && !IsFromPanel(e.Source, DockPanel) && !IsFromPanel(e.Source, FavDock))
            SetDockMenuVisible(false);
        if (_windowMenuOpen && !IsFromPanel(e.Source, WindowTitlebarMenu))
            SetWindowMenuVisible(false);
        if (_dynamicIslandExpanded &&
            !IsFromPanel(e.Source, DynamicIslandCompactContent) &&
            !IsFromPanel(e.Source, DynamicIslandExpandedContent))
            SetDynamicIslandExpanded(false);
        var dockActivation = IsInDockActivationArea(point);
        if (!_drawerTargetVisible && !_dockTargetVisible && dockActivation)
            SetDockVisible(true);
        var insideDrawer = _drawerTargetVisible &&
            (IsFromPanel(e.Source, AppsDrawer) || IsPointerInsideDrawer(point));
        var insideDock = _dockTargetVisible &&
            (IsFromPanel(e.Source, DockPanel) || IsPointerInDockKeepAliveArea(point) || dockActivation);
        if (DockUnpinMenu.IsVisible)
        {
            var menuOrigin = DockUnpinMenu.TranslatePoint(new Point(0, 0), DesktopRoot);
            if (menuOrigin is not null && new Rect(menuOrigin.Value, DockUnpinMenu.Bounds.Size).Contains(point))
                _dockMenuLeaveTimer.Stop();
        }
        if (_drawerTargetVisible && !insideDrawer)
            SetAppsDrawerVisible(false);
        if (_dockTargetVisible && !insideDock && !insideDrawer && !_dockMenuOpen)
            SetDockVisible(false);
    }

    private void Desktop_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
    }

    private static bool IsFromPanel(object? source, Visual panel) =>
        source is Visual visual &&
        (ReferenceEquals(visual, panel) || visual.GetVisualAncestors().Contains(panel));

    private void ConsumeLauncherToggle()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var request = Path.Combine(directory, $"launcher-toggle-{DisplayIndex}");
        try
        {
            if (!File.Exists(request)) return;
            var raw = File.ReadAllText(request);
            File.Delete(request);
            var actions = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var action in actions)
            {
                if (action == "recent")
                {
                    ToggleRecentApps();
                    continue;
                }
                if (action == "recent-open")
                {
                    if (!_recentAppsVisible) ToggleRecentApps();
                    continue;
                }
                if (action == "recent-close")
                {
                    if (_recentAppsVisible) CloseRecentApps();
                    continue;
                }
                if (action == "recent-alt-next")
                {
                    StepAltTabRecentApps(1);
                    continue;
                }
                if (action == "recent-alt-prev")
                {
                    StepAltTabRecentApps(-1);
                    continue;
                }
                if (action == "recent-alt-commit")
                {
                    CommitAltTabRecentApps();
                    continue;
                }
                if (action is "capture-screenshot" or "capture-record")
                {
                    ShowCaptureMenu(action == "capture-record" ? "record" : "screenshot");
                    continue;
                }
                if (action == "close")
                {
                    SetAppsDrawerVisible(false);
                    if (_recentAppsVisible) CloseRecentApps();
                    continue;
                }
                if (_advancedDrawerVisible)
                {
                    // Super alone while the Advanced Drawer is open: it slides down and the normal drawer slides up.
                    SetAdvancedDrawerVisible(false);
                    SetAppsDrawerVisible(true);
                    continue;
                }
                SetAppsDrawerVisible(action == "open" || !_drawerTargetVisible);
                Dispatcher.UIThread.Post(() =>
                {
                    if (_drawerTargetVisible) DrawerSearchBox.Focus();
                }, DispatcherPriority.Loaded);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ToggleRecentApps()
    {
        if (_recentAppsVisible) { CloseRecentApps(); return; }
        OpenRecentApps(altTabMode: false, initialDelta: 0);
    }

    private void OpenRecentApps(bool altTabMode, int initialDelta)
    {
        SetAppsDrawerVisible(false);
        var generation = ++_recentAppsTransitionGeneration;
        var tasks = GetRecentAppWindows();
        _recentAppsAltTabMode = altTabMode;
        if (tasks.Count <= 1 || initialDelta == 0)
            _recentAppsSelectedIndex = 0;
        else if (initialDelta > 0)
            _recentAppsSelectedIndex = 1 % tasks.Count;
        else
            _recentAppsSelectedIndex = tasks.Count - 1;
        _recentAppsVisible = true;
        RecentAppsPanel.IsVisible = true;
        _recentTasksForPreview = tasks;
        RecentAppsPanel.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
        RecentAppsBackdrop.Source = CapturedBackdropOrNull();   // null in realtime blur: the live desktop shows through (see ShowPowerOverlay)
        RecentAppsPanel.Width = Math.Max(1, DesktopRoot.Bounds.Width - 60 - 200);
        RecentAppsPanel.Height = Math.Max(1, DesktopRoot.Bounds.Height - 200);
        RecentAppsScrollViewer.Offset = new Vector(0, 0);
        RebuildRecentAppsGrid(tasks);
        MorphAnimator.MorphOpen(null, RecentAppsPanel, DesktopRoot);
        if (!RecentAppsOverlay.IsVisible)
            RecentAppsOverlay.Opacity = 0;
        RecentAppsOverlay.IsVisible = true;
        RecentAppsOverlay.IsHitTestVisible = true;
        if (!_recentPreviewFramesActive)
        {
            _recentPreviewFramesActive = true;
            RequestAnimationFrame(RefreshRecentPreviewFrame);
        }
        Dispatcher.UIThread.Post(() =>
        {
            if (generation == _recentAppsTransitionGeneration && _recentAppsVisible)
            {
                RecentAppsOverlay.Opacity = 1;
            }
        }, DispatcherPriority.Render);
        Dispatcher.UIThread.Post(PublishRecentTaskPreviews, DispatcherPriority.Render);
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        FocusRecentAppCard();
    }

    private void StepAltTabRecentApps(int delta)
    {
        if (!_recentAppsVisible)
        {
            OpenRecentApps(altTabMode: true, initialDelta: delta);
            return;
        }
        _recentAppsAltTabMode = true;
        MoveRecentAppsSelection(delta);
    }

    private void CommitAltTabRecentApps()
    {
        if (!_recentAppsVisible) return;
        _recentAppsAltTabMode = false;
        ActivateSelectedRecentApp();
    }

    private List<DockWindow> GetRecentAppWindows()
    {
        var recentOrder = _recentWindowOrder.Select((id, index) => (id, index))
            .ToDictionary(entry => entry.id, entry => entry.index);
        return _dockWindows
            .OrderByDescending(window => window.IsActive)
            .ThenBy(window => recentOrder.TryGetValue(window.FrameId, out var index) ? index : int.MaxValue)
            .ThenByDescending(window => window.FrameId)
            .ToList();
    }

    private void RebuildRecentAppsGrid(List<DockWindow> tasks)
    {
        _recentTasksForPreview = tasks;
        RecentAppsGrid.Children.Clear();
        RecentAppsGrid.ColumnDefinitions.Clear();
        RecentAppsGrid.RowDefinitions.Clear();
        _recentAppCards.Clear();
        _recentPreviewSlots.Clear();
        if (tasks.Count == 0)
        {
            RecentAppsGrid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            RecentAppsGrid.RowDefinitions.Add(new RowDefinition(1, GridUnitType.Star));
            RecentAppsGrid.Children.Add(new MarqueeTextBlock
            {
                Text = "No open windows",
                Foreground = new SolidColorBrush(Color.Parse("#BDB7C8")),
                FontSize = 12,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
            });
            return;
        }

        var availableWidth = Math.Max(280, RecentAppsPanel.Width - 35);
        var columns = Math.Clamp((int)(availableWidth / 347), 1, 3);
        var cardWidth = (availableWidth - (columns - 1) * RecentAppsGrid.ColumnSpacing) / columns;
        var previewHeight = (cardWidth - 9) * 9 / 16;
        var cardHeight = previewHeight + 52;
        RecentAppsGrid.Width = availableWidth;
        var rows = (int)Math.Ceiling(tasks.Count / (double)columns);
        for (var column = 0; column < columns; column++)
            RecentAppsGrid.ColumnDefinitions.Add(new ColumnDefinition(cardWidth, GridUnitType.Pixel));
        for (var row = 0; row < rows; row++)
            RecentAppsGrid.RowDefinitions.Add(new RowDefinition(cardHeight, GridUnitType.Pixel));

        for (var index = 0; index < tasks.Count; index++)
        {
            var task = tasks[index];
            var selected = index == _recentAppsSelectedIndex;
            var title = string.IsNullOrWhiteSpace(task.Title) ? "Untitled window" : task.Title;
            var appName = task.AppId.Split(['.', '/', '-'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? task.AppId;
            var taskLabels = new StackPanel { Spacing = 2.67 };
            taskLabels.Children.Add(new MarqueeTextBlock
            {
                Text = title,
                FontSize = 10,
                FontWeight = FontWeight.SemiBold,
                Foreground = new SolidColorBrush(Color.Parse("#F5F1FA")),
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 29.33
            });
            taskLabels.Children.Add(new MarqueeTextBlock
            {
                Text = $"{appName}  ·  {(task.IsMinimized || task.IsMinimizing ? "Minimized" : task.IsActive ? "Active" : "Open")}",
                FontSize = 8,
                Foreground = new SolidColorBrush(Color.Parse("#BDB7C8")),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var cardBody = new Grid { RowDefinitions = new RowDefinitions("*,Auto"), ClipToBounds = true };
            var previewSlot = new Border { Margin = new Thickness(4), ClipToBounds = true, Background = Brushes.Transparent };
            cardBody.Children.Add(previewSlot);
            _recentPreviewSlots.Add(previewSlot);
            var footer = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#D919181F")),
                Padding = new Thickness(8, 6),
                Child = taskLabels,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom
            };
            Grid.SetRow(footer, 1);
            cardBody.Children.Add(footer);
            var card = new Button
            {
                Content = new Border
                {
                    Padding = new Thickness(0),
                    Background = Brushes.Transparent,
                    BorderBrush = new SolidColorBrush((selected ? Voltrix.Shared.AccentTheme.Accent : Color.Parse("#554D4858"))),
                    BorderThickness = new Thickness(selected ? 1.33 : 0.67),
                    Child = cardBody
                },
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(3.33),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                Width = cardWidth,
                Height = cardHeight,
                Tag = task.FrameId
            };
            card.Click += (_, _) => ActivateRecentApp(task.FrameId);
            _recentAppCards.Add(card);
            RecentAppsGrid.Children.Add(card);
            Grid.SetColumn(card, index % columns);
            Grid.SetRow(card, index / columns);
        }
        Dispatcher.UIThread.Post(PublishRecentTaskPreviews, DispatcherPriority.Render);
    }

    private void RefreshRecentPreviewFrame(TimeSpan elapsed)
    {
        if (!_recentAppsVisible) { _recentPreviewFramesActive = false; return; }
        PublishRecentTaskPreviews();
        RequestAnimationFrame(RefreshRecentPreviewFrame);
    }

    private void PublishRecentTaskPreviews()
    {
        if (!_recentAppsVisible) return;
        var lines = new List<string>();
        var viewportOrigin = RecentAppsScrollViewer.TranslatePoint(new Point(0, 0), DesktopRoot);
        if (viewportOrigin is null) return;
        Rect ToWindow(Rect bounds)
        {
            var topLeft = DesktopRoot.TranslatePoint(bounds.TopLeft, this);
            var bottomRight = DesktopRoot.TranslatePoint(bounds.BottomRight, this);
            return topLeft is { } start && bottomRight is { } end ? new Rect(start, end) : default;
        }
        var viewport = ToWindow(new Rect(viewportOrigin.Value, RecentAppsScrollViewer.Bounds.Size)).Intersect(new Rect(ClientSize));
        for (var index = 0; index < Math.Min(_recentTasksForPreview.Count, _recentAppCards.Count); index++)
        {
            var task = _recentTasksForPreview[index];
            if (task.IsMinimized || task.IsMinimizing) continue;
            var card = _recentAppCards[index];
            if (index >= _recentPreviewSlots.Count) continue;
            var slot = _recentPreviewSlots[index];
            var topLeft = slot.TranslatePoint(new Point(0, 0), this);
            var bottomRight = slot.TranslatePoint(new Point(slot.Bounds.Width, slot.Bounds.Height), this);
            if (topLeft is not { } start || bottomRight is not { } end || slot.Bounds.Width <= 0 || slot.Bounds.Height <= 0) continue;
            var previewBounds = new Rect(start, end);
            var visible = previewBounds.Intersect(viewport);
            if (visible.Width <= 0 || visible.Height <= 0) continue;
            // Keep the preview's scale tied to the full card preview area.
            // The compositor receives the viewport clip separately; using
            // `visible` as the target itself would shrink the entire thumbnail
            // when only part of the card is visible while scrolling.
            lines.Add($"{task.FrameId}\t{(int)Math.Round(previewBounds.X)}\t{(int)Math.Round(previewBounds.Y)}\t{(int)Math.Round(previewBounds.Width)}\t{(int)Math.Round(previewBounds.Height)}\t{(int)Math.Round(visible.X)}\t{(int)Math.Round(visible.Y)}\t{(int)Math.Round(visible.Width)}\t{(int)Math.Round(visible.Height)}");
        }
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var path = Path.Combine(directory, "recent-task-preview-request");
        try
        {
            if (lines.Count == 0) { File.Delete(path); return; }
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, string.Join('\n', lines));
            File.Move(temporary, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void MoveRecentAppsSelection(int delta)
    {
        if (_recentAppCards.Count == 0) return;
        _recentAppsSelectedIndex = (_recentAppsSelectedIndex + delta + _recentAppCards.Count) % _recentAppCards.Count;
        UpdateRecentAppsCardSelection();
        FocusRecentAppCard();
    }

    private void UpdateRecentAppsCardSelection()
    {
        var accent = new SolidColorBrush(Voltrix.Shared.AccentTheme.Accent);
        var normal = new SolidColorBrush(Color.Parse("#554D4858"));
        for (var i = 0; i < _recentAppCards.Count; i++)
        {
            if (_recentAppCards[i].Content is Border border)
            {
                var selected = i == _recentAppsSelectedIndex;
                border.BorderBrush = selected ? accent : normal;
                border.BorderThickness = new Thickness(selected ? 1.33 : 0.67);
            }
        }
    }

    private void FocusRecentAppCard()
    {
        if (_recentAppCards.Count == 0) { RecentAppsOverlay.Focus(); return; }
        var card = _recentAppCards[Math.Clamp(_recentAppsSelectedIndex, 0, _recentAppCards.Count - 1)];
        card.Focus();
        card.BringIntoView();
    }

    private void ActivateSelectedRecentApp()
    {
        var tasks = _recentTasksForPreview.Count > 0 ? _recentTasksForPreview : GetRecentAppWindows();
        if (tasks.Count == 0) { CloseRecentApps(); return; }
        var selected = tasks[Math.Clamp(_recentAppsSelectedIndex, 0, tasks.Count - 1)];
        ActivateRecentApp(selected.FrameId);
    }

    private void ActivateRecentApp(ulong frameId)
    {
        var task = _dockWindows.FirstOrDefault(window => window.FrameId == frameId);
        if (task is not null)
            SendDockAction(task.IsMinimized || task.IsMinimizing ? "restore" : "activate", task.FrameId);
        CloseRecentApps();
    }

    private void CloseRecentApps()
    {
        if (CaptureUiFrozen) return;
        _recentAppsVisible = false;
        _recentAppsAltTabMode = false;
        var generation = ++_recentAppsTransitionGeneration;
        RecentAppsOverlay.IsHitTestVisible = false;
        if (RecentAppsOverlay.IsVisible)
            MorphAnimator.MorphClose(RecentAppsPanel, null, DesktopRoot);
        RecentAppsOverlay.Opacity = 0;
        _ = FinishRecentAppsCloseAsync(generation);
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try { File.Delete(Path.Combine(directory, "recent-task-preview-request")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private async Task FinishRecentAppsCloseAsync(int generation)
    {
        await Task.Delay(TimeSpan.FromSeconds(Cinematic.CloseSeconds + 0.04));
        if (generation != _recentAppsTransitionGeneration || _recentAppsVisible) return;
        RecentAppsOverlay.IsVisible = false;
        RecentAppsBackdrop.Source = null;
        RecentAppsPanel.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
    }

    private void RecentAppsOverlay_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsFromPanel(e.Source, RecentAppsPanel)) CloseRecentApps();
    }

    private void RecentAppsScrollViewer_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        var viewer = RecentAppsScrollViewer;
        var maxOffset = Math.Max(0, viewer.Extent.Height - viewer.Viewport.Height);
        if (maxOffset <= 0) return;
        var next = Math.Clamp(viewer.Offset.Y - e.Delta.Y * 72, 0, maxOffset);
        viewer.Offset = new Vector(viewer.Offset.X, next);
        e.Handled = true;
    }

    private void RecentAppsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_recentAppsVisible)
            Dispatcher.UIThread.Post(PublishRecentTaskPreviews, DispatcherPriority.Render);
    }

    private async Task ConsumeHardwareControlAsync()
    {
        if (!IsCursorOwnerWindow(this)) return;
        if (_hardwarePopupRefreshRunning) return;
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var request = Path.Combine(directory, "hardware-control");
        string action;
        try
        {
            if (!File.Exists(request)) return;
            action = File.ReadAllText(request).Trim();
            File.Delete(request);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        if (action.Length == 0) return;
        if (action == "screenshot-cancel")
        {
            CancelScreenshotSelection();
            PauseTint.IsVisible = false;
            return;
        }
        if (action == "pause-on" || action == "pause-off")
        {
            PauseTint.IsVisible = action == "pause-on";
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            return;
        }
        if (action == "screenshot")
        {
            ShowScreenshotFlash();
            return;
        }
        if (action.StartsWith("screenrecord-saved:", StringComparison.Ordinal))
        {
            var saved = action["screenrecord-saved:".Length..];
            _ = RunCommandAsync("notify-send", "-a", "Voltrix", "-i", "video-x-generic", "Screen recording saved", "In your Screen Recordings folder");
            return;
        }
        if (action is "play-pause" or "pause" or "stop" or "next" or "previous")
        {
            var status = (await RunCommandAsync("playerctl", "status")).Trim();
            ShowPlaybackFeedback(action == "next" ? "Next track" : action == "previous" ? "Previous track" : status);
            return;
        }
        var brightnessAction = action.StartsWith("brightness-", StringComparison.Ordinal);
        if (brightnessAction)
        {
            if (_brightnessPopupRefreshRunning) return;
            _brightnessPopupRefreshRunning = true;
            var generation = ++_brightnessPopupGeneration;
            try
            {
                var presentation = await ReadHardwarePopupPresentationAsync(action);
                if (generation != _brightnessPopupGeneration) return;
                _sharedBrightnessPresentation = presentation;
                _sharedBrightnessPopupUntilMs = Environment.TickCount64 + 2000;
                var transferGen = ++_sharedBrightnessTransferGeneration;
                HoldBrightnessSidedialogFeedback();
                SyncAllCursorOverlays();
                _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
                {
                    if (transferGen != _sharedBrightnessTransferGeneration) return;
                    foreach (var window in _openMainWindows.ToArray())
                    {
                        if (!window._brightnessPopupEdgeRevealed && !window.IsInOverlayHoverArea(window.BrightnessPopup, window._lastPointerPosition))
                            window.HideBrightnessPopupAnimated();
                    }
                }));
            }
            finally
            {
                _brightnessPopupRefreshRunning = false;
            }
            return;
        }
        if (_hardwarePopupRefreshRunning) return;
        _hardwarePopupRefreshRunning = true;
        var volumeGen = ++_hardwarePopupGeneration;
        try
        {
            var presentation = await ReadHardwarePopupPresentationAsync(action);
            if (volumeGen != _hardwarePopupGeneration) return;
            _sharedVolumePresentation = presentation;
            _sharedVolumePopupUntilMs = Environment.TickCount64 + 2000;
            var volTransferGen = ++_sharedVolumeTransferGeneration;
            if (action is "volume-up" or "volume-down" or "mute") HoldSidedialogFeedback();
            SyncAllCursorOverlays();
            _ = Task.Delay(2000).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
            {
                if (volTransferGen != _sharedVolumeTransferGeneration) return;
                foreach (var window in _openMainWindows.ToArray())
                {
                    if (!window._hardwarePopupEdgeRevealed && !window.IsInOverlayHoverArea(window.HardwarePopup, window._lastPointerPosition))
                        window.HideHardwarePopupAnimated();
                }
            }));
        }
        finally
        {
            _hardwarePopupRefreshRunning = false;
        }
    }

    private async Task RevealBrightnessPopupFromEdgeAsync()
    {
        if (_brightnessPopupRefreshRunning) return;
        _brightnessPopupRefreshRunning = true;
        var generation = ++_brightnessPopupGeneration;
        try
        {
            var brightness = await ReadHardwarePopupPresentationAsync("brightness-up");
            if (generation != _brightnessPopupGeneration || !_brightnessPopupEdgeRevealed) return;
            SetHardwarePopupSection(true, brightness);
            _brightnessPopupHideTimer.Stop();
            _brightnessPopupCloseTimer.Stop();
            BrightnessPopup.IsVisible = true;
            MorphAnimator.MorphOpenFromEdge(BrightnessPopup, MorphEdge.Right);
        }
        finally
        {
            _brightnessPopupRefreshRunning = false;
        }
    }

    private async Task RevealHardwarePopupFromEdgeAsync()
    {
        if (_hardwarePopupRefreshRunning) return;
        _hardwarePopupRefreshRunning = true;
        var generation = ++_hardwarePopupGeneration;
        try
        {
            var volume = await ReadHardwarePopupPresentationAsync("volume-up");
            if (generation != _hardwarePopupGeneration || !_hardwarePopupEdgeRevealed) return;
            SetHardwarePopupSection(false, volume);
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupCloseTimer.Stop();
            HardwarePopup.IsVisible = true;
            MorphAnimator.MorphOpenFromEdge(HardwarePopup, MorphEdge.Right);
            _hardwarePopupVolumeSyncTimer.Start();
        }
        finally
        {
            _hardwarePopupRefreshRunning = false;
        }
    }

    private void SetHardwareMoreExpanded(bool expanded)
    {
        _hardwareMoreExpanded = expanded;
        HardwareSystemVolumeColumn.IsVisible = expanded;
        var targetWidth = expanded ? 151.0 : 78.0;
        var targetHeight = double.IsNaN(HardwarePopup.Height) ? HardwarePopup.Bounds.Height : HardwarePopup.Height;
        if (HardwarePopup.IsVisible && targetHeight > 0)
        {
            MorphAnimator.MorphSize(HardwarePopup, targetWidth, targetHeight, onComplete: () =>
            {
                _overlayRegionSignature = "";
                PublishOverlayRegions();
                if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
            });
        }
        else
        {
            HardwarePopup.Width = targetWidth;
        }
        if (expanded) _ = SyncHardwareSystemVolumeAsync();
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private async void HardwareMoreButton_Click(object? sender, RoutedEventArgs e)
    {
        HoldSidedialogFeedback();
        SetHardwareMoreExpanded(!_hardwareMoreExpanded);
        if (_hardwareMoreExpanded) await SyncHardwareSystemVolumeAsync();
    }

    private async Task SyncHardwareSystemVolumeAsync()
    {
        var raw = (await RunCommandAsync("vlt.audio", "volume")).Trim();
        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
            UpdateSystemVolumeUi(Math.Clamp(level, 0, 200));
    }

    private void UpdateSystemVolumeUi(int level)
    {
        _hardwareSystemVolume = Math.Clamp(level, 0, 200);
        if (_hardwareSystemVolume > 0) _hardwareSystemVolumeBeforeMute = _hardwareSystemVolume;
        HardwareSystemVolumeLevelFill.Value = _hardwareSystemVolume;
        HardwareSystemVolumeValue.Text = _hardwareSystemVolume == 0 ? "Muted" : $"{_hardwareSystemVolume}%";
        HardwareSystemVolumeIcon.Source = _hardwareSystemVolume == 0
            ? "Assets/quick-settings/xoeris_audio_mute.svg"
            : "Assets/quick-settings/xoeris_audio_on.svg";
    }

    private async void HardwareVolumeIcon_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        if (_hardwareMuteToggleRunning) return;
        _hardwareMuteToggleRunning = true;
        HoldSidedialogFeedback();
        _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
        try
        {
            await RunCommandAsync("sh", "-c", "wpctl set-mute @DEFAULT_AUDIO_SINK@ toggle 2>/dev/null || pactl set-sink-mute @DEFAULT_SINK@ toggle");
            SetHardwarePopupSection(false, await ReadHardwarePopupPresentationAsync("mute"));
            _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
            if (!_hardwarePopupEdgeRevealed)
            {
                _hardwarePopupHideTimer.Stop();
                _hardwarePopupHideTimer.Start();
            }
        }
        finally
        {
            _hardwareMuteToggleRunning = false;
        }
    }

    private async void HardwareSystemVolumeIcon_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        HoldSidedialogFeedback();
        _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
        var next = _hardwareSystemVolume > 0 ? 0 : (_hardwareSystemVolumeBeforeMute > 0 ? _hardwareSystemVolumeBeforeMute : 50);
        UpdateSystemVolumeUi(next);
        await RunCommandAsync("vlt.audio", "volume", next.ToString(CultureInfo.InvariantCulture));
        if (!_hardwarePopupEdgeRevealed)
        {
            _hardwarePopupHideTimer.Stop();
            _hardwarePopupHideTimer.Start();
        }
    }

    private async void BrightnessPopup_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!BrightnessPopup.IsVisible || _brightnessPopupWheelRunning || Math.Abs(e.Delta.Y) < 0.01) return;
        HoldBrightnessSidedialogFeedback();
        e.Handled = true;
        _brightnessPopupWheelRunning = true;
        try
        {
            var delta = e.Delta.Y > 0 ? "+5" : "-5";
            await RunCommandAsync("vlt.hardware", "display-brightness",
                (DisplayIndex + 1).ToString(CultureInfo.InvariantCulture), "adjust", delta);
            SetHardwarePopupSection(true, await ReadHardwarePopupPresentationAsync("brightness-up"));
            if (!_brightnessPopupEdgeRevealed)
            {
                _brightnessPopupHideTimer.Stop();
                _brightnessPopupHideTimer.Start();
            }
        }
        finally
        {
            _brightnessPopupWheelRunning = false;
        }
    }

    private async void HardwarePopup_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!HardwarePopup.IsVisible || _hardwarePopupWheelRunning || Math.Abs(e.Delta.Y) < 0.01) return;
        var pos = e.GetPosition(HardwarePopup);
        var onSystemColumn = _hardwareMoreExpanded && pos.X >= 78;
        HoldSidedialogFeedback();
        _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
        e.Handled = true;
        _hardwarePopupWheelRunning = true;
        try
        {
            if (onSystemColumn)
            {
                var next = Math.Clamp(_hardwareSystemVolume + (e.Delta.Y > 0 ? 5 : -5), 0, 200);
                UpdateSystemVolumeUi(next);
                await RunCommandAsync("vlt.audio", "volume", next.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                var delta = e.Delta.Y > 0 ? "+5" : "-5";
                await RunCommandAsync("vlt.hardware", "audio-volume", "adjust", delta);
                SetHardwarePopupSection(false, await ReadHardwarePopupPresentationAsync("volume-up"));
            }
            _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
            if (!_hardwarePopupEdgeRevealed)
            {
                _hardwarePopupHideTimer.Stop();
                _hardwarePopupHideTimer.Start();
            }
        }
        finally
        {
            _hardwarePopupWheelRunning = false;
        }
    }

    private void SetHardwarePopupSection(bool brightness, (string Title, string Icon, string Value, string Status, int? Level) presentation)
    {
        var title = brightness ? HardwareBrightnessTitle : HardwareVolumeTitle;
        var icon = brightness ? HardwareBrightnessIcon : HardwareVolumeIcon;
        var value = brightness ? HardwareBrightnessValue : HardwareVolumeValue;
        var status = brightness ? HardwareBrightnessStatus : HardwareVolumeStatus;
        var fill = brightness ? HardwareBrightnessLevelFill : HardwareVolumeLevelFill;
        title.Text = presentation.Title;
        icon.Source = brightness
            ? "Assets/dialogs/xoeris_brightness.svg"
            : presentation.Status == "Muted" || presentation.Value == "Muted"
                ? "Assets/quick-settings/xoeris_audio_mute.svg"
                : "Assets/quick-settings/xoeris_audio_on.svg";
        value.Text = presentation.Value;
        status.Text = presentation.Status;
        status.IsVisible = presentation.Status.Length > 0;
        fill.IsVisible = presentation.Level.HasValue && presentation.Status.Length == 0;
        fill.Value = presentation.Level is { } level ? Math.Clamp(level, 0, brightness ? 100 : 200) : 0;
    }

    private void HardwareLevelHost_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0) return;
        var fill = ReferenceEquals(sender, HardwareBrightnessLevelHost)
            ? HardwareBrightnessLevelFill
            : ReferenceEquals(sender, HardwareSystemVolumeLevelHost)
                ? HardwareSystemVolumeLevelFill
                : HardwareVolumeLevelFill;
        fill.Width = e.NewSize.Height;
    }

    private void HardwareLevel_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control track) return;
        if (e.Pointer.Type != PointerType.Touch && !e.GetCurrentPoint(track).Properties.IsLeftButtonPressed) return;
        _hardwareLevelDragTarget = track;
        _hardwareLevelDragPointer = e.Pointer;
        e.Pointer.Capture(track);
        UpdateHardwareLevelFromPointer(track, e.GetPosition(track).Y);
        e.Handled = true;
    }

    private void HardwareLevel_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (sender is not Control track || !ReferenceEquals(_hardwareLevelDragTarget, track) ||
            !ReferenceEquals(_hardwareLevelDragPointer, e.Pointer)) return;
        if (e.Pointer.Type == PointerType.Touch || e.GetCurrentPoint(track).Properties.IsLeftButtonPressed)
            UpdateHardwareLevelFromPointer(track, e.GetPosition(track).Y);
        e.Handled = true;
    }

    private void HardwareLevel_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Control track || !ReferenceEquals(_hardwareLevelDragTarget, track) ||
            !ReferenceEquals(_hardwareLevelDragPointer, e.Pointer)) return;
        UpdateHardwareLevelFromPointer(track, e.GetPosition(track).Y);
        e.Pointer.Capture(null);
        _hardwareLevelDragTarget = null;
        _hardwareLevelDragPointer = null;
        e.Handled = true;
    }

    private void HardwareLevel_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _hardwareLevelDragTarget = null;
        _hardwareLevelDragPointer = null;
    }

    private void UpdateHardwareLevelFromPointer(Control track, double pointerY)
    {
        if (track.Bounds.Height <= 0) return;
        var ratio = Math.Clamp(1 - pointerY / track.Bounds.Height, 0, 1);
        if (ReferenceEquals(track, HardwareBrightnessLevelTrack))
            HoldBrightnessSidedialogFeedback();
        else
        {
            HoldSidedialogFeedback();
            _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
        }
        if (ReferenceEquals(track, HardwareSystemVolumeLevelTrack))
        {
            var level = Math.Clamp((int)Math.Round(ratio * 200), 0, 200);
            UpdateSystemVolumeUi(level);
            _pendingHardwareLevels[HardwareLevelTarget.SystemVolume] = level;
        }
        else
        {
            var brightness = ReferenceEquals(track, HardwareBrightnessLevelTrack);
            var max = brightness ? 100 : 200;
            var level = Math.Clamp((int)Math.Round(ratio * max), 0, max);
            var fill = brightness ? HardwareBrightnessLevelFill : HardwareVolumeLevelFill;
            var value = brightness ? HardwareBrightnessValue : HardwareVolumeValue;
            var status = brightness ? HardwareBrightnessStatus : HardwareVolumeStatus;
            fill.IsVisible = true;
            fill.Value = level;
            value.Text = $"{level}%";
            status.IsVisible = false;
            _pendingHardwareLevels[brightness ? HardwareLevelTarget.Brightness : HardwareLevelTarget.Volume] = level;
        }
        if (!_hardwareLevelUpdateRunning) _ = FlushHardwareLevelUpdatesAsync();
    }

    private async Task FlushHardwareLevelUpdatesAsync()
    {
        if (_hardwareLevelUpdateRunning) return;
        _hardwareLevelUpdateRunning = true;
        HardwareLevelTarget? lastTarget = null;
        try
        {
            while (_pendingHardwareLevels.Count > 0)
            {
                await Task.Delay(60);
                var batch = _pendingHardwareLevels.ToList();
                _pendingHardwareLevels.Clear();
                foreach (var (target, level) in batch)
                {
                    lastTarget = target;
                    if (target != HardwareLevelTarget.Brightness)
                        _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
                    if (target == HardwareLevelTarget.Brightness)
                        await RunCommandAsync("vlt.hardware", "display-brightness",
                            (DisplayIndex + 1).ToString(CultureInfo.InvariantCulture), "set", level.ToString(CultureInfo.InvariantCulture));
                    else if (target == HardwareLevelTarget.SystemVolume)
                        await RunCommandAsync("vlt.audio", "volume",
                            level.ToString(CultureInfo.InvariantCulture));
                    else
                        await RunCommandAsync("vlt.hardware", "audio-volume", "set",
                            level.ToString(CultureInfo.InvariantCulture));
                    if (target != HardwareLevelTarget.Brightness)
                        _hardwareVolumeSyncCooldownUntil = DateTime.UtcNow.AddMilliseconds(900);
                }
            }
        }
        finally { _hardwareLevelUpdateRunning = false; }

        if (BrightnessPopup.IsVisible && lastTarget == HardwareLevelTarget.Brightness &&
            _pendingHardwareLevels.Count == 0 && _hardwareLevelDragTarget is null)
            SetHardwarePopupSection(true, await ReadHardwarePopupPresentationAsync("brightness-up"));
        if (_pendingHardwareLevels.Count > 0) _ = FlushHardwareLevelUpdatesAsync();
    }

    private void ScreenshotSelection_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_screenshotSelectionActive || !e.GetCurrentPoint(ScreenshotSelection).Properties.IsLeftButtonPressed) return;
        _screenshotSelectionDragging = true;
        _screenshotSelectionStart = e.GetPosition(ScreenshotSelection);
        ScreenshotSelectionRect.IsVisible = true;
        UpdateScreenshotSelection(e.GetPosition(ScreenshotSelection));
        e.Pointer.Capture(ScreenshotSelection);
        e.Handled = true;
    }

    private void ScreenshotSelection_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_screenshotSelectionActive && _screenshotSelectionDragging)
        {
            UpdateScreenshotSelection(e.GetPosition(ScreenshotSelection));
            e.Handled = true;
        }
    }

    private void ScreenshotSelection_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        Rect? pendingCrop = null;
        if (!_screenshotSelectionActive || !_screenshotSelectionDragging) return;
        var end = e.GetPosition(ScreenshotSelection);
        UpdateScreenshotSelection(end);
        var left = Math.Clamp(Math.Min(_screenshotSelectionStart.X, end.X), 0, ScreenshotSelection.Bounds.Width);
        var top = Math.Clamp(Math.Min(_screenshotSelectionStart.Y, end.Y), 0, ScreenshotSelection.Bounds.Height);
        var width = Math.Clamp(Math.Abs(end.X - _screenshotSelectionStart.X), 0, ScreenshotSelection.Bounds.Width - left);
        var height = Math.Clamp(Math.Abs(end.Y - _screenshotSelectionStart.Y), 0, ScreenshotSelection.Bounds.Height - top);
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (width >= 2 && height >= 2 && !string.IsNullOrWhiteSpace(directory))
        {
            // Keep the crop in window logical coordinates. The compositor maps it to the actual captured framebuffer size,
            // avoiding a second DPI/output-scale multiplication and accounting for the root's display padding or translation.
            var start = ScreenshotSelection.TranslatePoint(new Point(left, top), this) ?? new Point(left, top);
            var selectionEnd = ScreenshotSelection.TranslatePoint(new Point(left + width, top + height), this)
                ?? new Point(left + width, top + height);
            pendingCrop = new Rect(start, selectionEnd);
        }
        e.Pointer.Capture(null);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try { File.Delete(Path.Combine(directory, "screenshot-region-active")); } catch (IOException) { }
        }
        _screenshotSelectionActive = false;
        _screenshotSelectionDragging = false;
        _screenshotSelectionDestination = null;
        ScreenshotSelection.IsVisible = false;
        ScreenshotSelectionRect.IsVisible = false;
        ScreenshotSelectionDim.IsVisible = false;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        e.Handled = true;
        // The selection UI and the dim must be out of the frame before the picture is taken.
        if (pendingCrop is { } crop) _ = SubmitAfterHideAsync(crop);
        else EndCaptureFreeze();
    }

    private void CancelScreenshotSelection()
    {
        CloseCaptureUi();
        EndCaptureFreeze();
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (!string.IsNullOrWhiteSpace(directory))
        {
            try { File.Delete(Path.Combine(directory, "screenshot-region-start")); } catch (IOException) { }
            try { File.Delete(Path.Combine(directory, "screenshot-region-active")); } catch (IOException) { }
            try { File.Delete(Path.Combine(directory, "screenshot-request")); } catch (IOException) { }
        }
        _screenshotSelectionActive = false;
        _screenshotSelectionDragging = false;
        _screenshotSelectionDestination = null;
        ScreenshotSelection.IsVisible = false;
        ScreenshotSelectionRect.IsVisible = false;
        ScreenshotSelectionDim.IsVisible = false;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode)
        {
            var nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if ((nowTicks - _lastBlurFrameTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency >= 16.0)
            {
                _lastBlurFrameTicks = nowTicks;
                PublishBlurRegions();
            }
        }
    }

    private void UpdateScreenshotSelection(Point end)
    {
        var x = Math.Min(_screenshotSelectionStart.X, end.X);
        var y = Math.Min(_screenshotSelectionStart.Y, end.Y);
        ScreenshotSelectionRect.Width = Math.Abs(end.X - _screenshotSelectionStart.X);
        ScreenshotSelectionRect.Height = Math.Abs(end.Y - _screenshotSelectionStart.Y);
        Canvas.SetLeft(ScreenshotSelectionRect, x);
        Canvas.SetTop(ScreenshotSelectionRect, y);
    }

    private void ShowScreenshotFlash()
    {
        _screenshotFlashPeakTimer.Stop();
        _screenshotFlashCloseTimer.Stop();
        ScreenshotFlash.Opacity = 0;
        ScreenshotFlash.IsVisible = true;
        Dispatcher.UIThread.Post(() => ScreenshotFlash.Opacity = 0.46, DispatcherPriority.Render);
        _screenshotFlashPeakTimer.Start();
    }

    private async Task SyncHardwarePopupVolumeAsync()
    {
        if (!HardwarePopup.IsVisible || _hardwarePopupRefreshRunning ||
            _hardwareLevelUpdateRunning || _hardwarePopupWheelRunning ||
            _pendingHardwareLevels.Count > 0 ||
            _hardwareLevelDragTarget is not null ||
            DateTime.UtcNow < _hardwareVolumeSyncCooldownUntil) return;
        _hardwarePopupRefreshRunning = true;
        try
        {
            var volume = await ReadHardwarePopupPresentationAsync("volume-up");
            if (HardwarePopup.IsVisible &&
                !_hardwareLevelUpdateRunning && !_hardwarePopupWheelRunning &&
                _pendingHardwareLevels.Count == 0 &&
                _hardwareLevelDragTarget is null &&
                DateTime.UtcNow >= _hardwareVolumeSyncCooldownUntil)
            {
                SetHardwarePopupSection(false, volume);
                if (_hardwareMoreExpanded) await SyncHardwareSystemVolumeAsync();
            }
        }
        finally
        {
            _hardwarePopupRefreshRunning = false;
        }
    }

    private async Task<(string Title, string Icon, string Value, string Status, int? Level)> ReadHardwarePopupPresentationAsync(string action)
    {
        if (action is "volume-up" or "volume-down" or "mute")
        {
            var output = await RunCommandAsync("vlt.hardware", "audio-volume", "get");
            var parts = output.Trim().Split('\t');
            if (parts.Length < 2 || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level))
                return ("Volume", "♫", "", "No audio output for this monitor", null);
            var muted = parts[1] == "1";
            return ("Volume", "♫", muted ? "Muted" : $"{level}%", muted ? "Muted" : "", muted ? null : level);
        }

        if (action is "brightness-up" or "brightness-down" or "keyboard-up" or "keyboard-down")
        {
            var keyboard = action.StartsWith("keyboard-", StringComparison.Ordinal);
            int? level = null;
            if (keyboard)
            {
                var deviceArgs = new[] { "--class=leds", "--device=*kbd_backlight*" };
                var current = await RunCommandAsync("brightnessctl", [.. deviceArgs, "get"]);
                var maximum = await RunCommandAsync("brightnessctl", [.. deviceArgs, "max"]);
                if (int.TryParse(current.Trim(), out var value) && int.TryParse(maximum.Trim(), out var max) && max > 0)
                    level = Math.Clamp((int)Math.Round(value * 100d / max), 0, 100);
            }
            else
            {
                var current = await RunCommandAsync("vlt.hardware", "display-brightness",
                    (DisplayIndex + 1).ToString(CultureInfo.InvariantCulture), "get");
                if (int.TryParse(current.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    level = Math.Clamp(value, 0, 100);
            }
            return level is { } resolved
                ? (keyboard ? "Keyboard light" : "Brightness", keyboard ? "⌨" : "☼", $"{resolved}%", "", resolved)
                : (keyboard ? "Keyboard light" : "Brightness", keyboard ? "⌨" : "☼", "", keyboard ? "Unavailable" : "Monitor brightness control unavailable", null);
        }

        if (action == "mic-mute")
        {
            var output = await RunCommandAsync("wpctl", "get-volume", "@DEFAULT_AUDIO_SOURCE@");
            var muted = output.Contains("[MUTED]", StringComparison.OrdinalIgnoreCase);
            if (output.Length == 0)
                muted = (await RunCommandAsync("pactl", "get-source-mute", "@DEFAULT_SOURCE@")).Contains("yes", StringComparison.OrdinalIgnoreCase);
            return ("Microphone", "◉", muted ? "Muted" : "On", muted ? "Muted" : "", null);
        }

        var media = action switch
        {
            "previous" => ("Previous track", "◀", "Previous", ""),
            "next" => ("Next track", "▶", "Next", ""),
            "stop" => ("Media", "■", "Stopped", "Stopped"),
            "pause" => ("Media", "Ⅱ", "Paused", "Paused"),
            "play-pause" => ("Media", "♫", "", (await RunCommandAsync("playerctl", "status")).Trim()),
            _ => ("Hardware control", "•", "", action)
        };
        var mediaStatus = media.Item4;
        return (media.Item1, media.Item2, media.Item3, mediaStatus, null);
    }

    private static int ParseFirstNumber(string output, int volumeScale)
    {
        foreach (var part in output.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value))
                return Math.Clamp((int)Math.Round(value * volumeScale), 0, 100);
        }
        return 0;
    }

    private static int ParsePercent(string output)
    {
        foreach (var part in output.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var value = part.TrimEnd('%');
            if (part.EndsWith('%') && int.TryParse(value, out var percent))
                return Math.Clamp(percent, 0, 100);
        }
        return 0;
    }

    private bool _drawerOpenedFromDock;

    private void SetAppsDrawerVisible(bool visible)
    {
        if (_drawerTargetVisible == visible) return;

        _drawerTargetVisible = visible;
        HideDrawerMenu();
        if (visible)
        {
            DrawerSearchBox.Text = string.Empty;
            if (DrawerAppsList.Scroll is { } scroll)
                scroll.Offset = new Vector(0, 0);
            _drawerHideTimer.Stop();
            AppsDrawer.IsVisible = true;
            _drawerTranslate.Y = 0;
            _drawerOpenedFromDock = DockPanel.IsVisible && DockPanel.Bounds.Width >= 2 && DockPanel.Bounds.Height >= 2;
            if (_drawerOpenedFromDock)
                MorphAnimator.MorphOpen(DockPanel, DrawerPanel, DesktopRoot);
            else
                MorphAnimator.MorphOpenFromEdge(DrawerPanel, MorphEdge.Bottom);
            DrawerPanel.InvalidateVisual();
            Dispatcher.UIThread.Post(() =>
            {
                if (_drawerTargetVisible) DrawerSearchBox.Focus();
            }, DispatcherPriority.Loaded);
        }
        else
        {
            _drawerHideTimer.Stop();
            var closeToDock = _drawerOpenedFromDock && DockPanel.IsVisible && DockPanel.Bounds.Width >= 2 && DockPanel.Bounds.Height >= 2;
            Action onDone = () =>
            {
                if (!_drawerTargetVisible)
                    AppsDrawer.IsVisible = false;
            };
            if (closeToDock)
                MorphAnimator.MorphClose(DrawerPanel, DockPanel, DesktopRoot, onDone);
            else
                MorphAnimator.MorphCloseToEdge(DrawerPanel, MorphEdge.Bottom, onDone);
        }
    }

    private void SetDockVisible(bool visible)
    {
        _dockLeaveTimer.Stop();
        if (_dockTargetVisible == visible) return;
        _dockTargetVisible = visible;
        // Keep the drawer above the dock when both panels are open.
        AppsDrawer.Margin = new Thickness(0, 0, 0, visible ? DockPanel.Height + 24 : 12);
        DrawerPanel.InvalidateVisual();
        if (visible)
        {
            _dockHideTimer.Stop();
            DockSurface.IsVisible = true;
            _dockTranslate.Y = 0;
            MorphAnimator.MorphOpenFromEdge(DockPanel, MorphEdge.Bottom);
            DockPanel.InvalidateVisual();
            RefreshDockState();
        }
        else
        {
            ResetDockReorder();
            SetDockMenuVisible(false);
            _dockHideTimer.Stop();
            MorphAnimator.MorphCloseToEdge(DockPanel, MorphEdge.Bottom, () =>
            {
                if (!_dockTargetVisible)
                    DockSurface.IsVisible = false;
            });
        }
    }

    private bool Launch(DesktopApp app)
    {
        // Process creation and app-specific setup must not stall Avalonia's UI
        // thread. Close the launcher immediately; report failures asynchronously.
        _ = Task.Run(() => LaunchCore(app));
        return true;
    }

    private bool LaunchCore(DesktopApp app)
    {
        var arguments = ParseDesktopExecArguments(app.Exec);
        if (arguments.Count == 0)
        {
            ReportLaunchFailure(app, "Its desktop entry has no executable command.");
            return false;
        }
        var originalExecutable = arguments[0];
        var resolvedExecutable = ResolveApplicationExecutable(originalExecutable, app);
        var directStart = resolvedExecutable is null ? null : new ProcessStartInfo(resolvedExecutable) { UseShellExecute = false };
        if (directStart is not null)
            foreach (var argument in arguments.Skip(1)) directStart.ArgumentList.Add(argument);

        var inVoltrixSession = Environment.GetEnvironmentVariable("VOLTRIX_SESSION") == "1" &&
                            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
                            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));
        var staleDesktopCommand = !ExecutableExists(originalExecutable);
        if (inVoltrixSession || staleDesktopCommand)
        {
            if (directStart is null)
            {
                ReportLaunchFailure(app, $"Could not find the application command '{originalExecutable}'.");
                return false;
            }
            if (inVoltrixSession) ConfigureVoltrixApplicationEnvironment(directStart, app);
            if (IsChromiumApp(app, originalExecutable))
            {
                var dataRoot = Environment.GetEnvironmentVariable("XDG_DATA_HOME") ??
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
                var profile = Path.Combine(dataRoot, "voltrix", "profiles", "chromium");
                Directory.CreateDirectory(profile);
                directStart.ArgumentList.Add($"--user-data-dir={profile}");
                if (!directStart.ArgumentList.Any(a => a.StartsWith("--ozone-platform", StringComparison.OrdinalIgnoreCase)))
                    directStart.ArgumentList.Add("--ozone-platform-hint=auto");
            }
            try { return Process.Start(directStart) is not null; }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                ReportLaunchFailure(app, error.Message);
                return false;
            }
        }

        try
        {
            // Let GLib honor the desktop entry's Exec, Terminal and DBus settings.
            var start = new ProcessStartInfo("gio") { UseShellExecute = false };
            start.ArgumentList.Add("launch");
            start.ArgumentList.Add(app.DesktopFilePath);
            if (Process.Start(start) is not null) return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException) { }

        if (directStart is not null)
        {
            try { return Process.Start(directStart) is not null; }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                ReportLaunchFailure(app, error.Message);
                return false;
            }
        }
        ReportLaunchFailure(app, $"Could not resolve the application command '{originalExecutable}'.");
        return false;
    }

    private void ConfigureVoltrixApplicationEnvironment(ProcessStartInfo start, DesktopApp app)
    {
        start.Environment["WAYLAND_DISPLAY"] = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")!;
        start.Environment["XDG_RUNTIME_DIR"] = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")!;
        start.Environment["XDG_SESSION_TYPE"] = "wayland";
        start.Environment["XDG_CURRENT_DESKTOP"] = "Voltrix";
        start.Environment["XDG_SESSION_DESKTOP"] = "Voltrix";
                start.Environment["DESKTOP_SESSION"] = "voltrix";
        var (cursorTheme, cursorSize) = Voltrix.Shared.VoltrixCursorTheme.ReadConfiguredCursor();
        if (!string.IsNullOrEmpty(cursorTheme))
            start.Environment["XCURSOR_THEME"] = cursorTheme;
        start.Environment["XCURSOR_SIZE"] = cursorSize.ToString();
        start.Environment.Remove("DISPLAY");
        var voltrixWaylandApp = app.RuntimeAliases.Any(alias =>
            alias.Equals("Voltrix.Settings", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("voltrix-settings", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("Voltrix.Terminal", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("Filewave", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("voltrix-filewave", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("VoltMsc", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("voltrix-musify", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("VoltAfx", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("voltrix-ariasphere", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("VoltArx", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("voltrix-arx", StringComparison.OrdinalIgnoreCase) ||
            alias.Equals("Voltrix.Launcher", StringComparison.OrdinalIgnoreCase));
        if (!voltrixWaylandApp && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
            start.Environment["DISPLAY"] = Environment.GetEnvironmentVariable("DISPLAY")!;
        start.Environment.Remove("DBUS_STARTER_ADDRESS");
        start.Environment.Remove("DBUS_STARTER_BUS_TYPE");
        start.Environment.Remove("WAYLAND_SOCKET");
        start.Environment.Remove("GIO_LAUNCHED_DESKTOP_FILE");
        start.Environment.Remove("GIO_LAUNCHED_DESKTOP_FILE_PID");
        ApplyGpuChoice(start, app);
    }

    private static (bool Present, string? PciId, int VramMb) DetectNvidiaGpuInfo()
    {
        string? pciId = null;
        try
        {
            if (Directory.Exists("/sys/class/drm"))
            {
                foreach (var card in Directory.EnumerateDirectories("/sys/class/drm", "card*"))
                {
                    if (Path.GetFileName(card).Contains('-', StringComparison.Ordinal)) continue;
                    var vendor = SafeRead(Path.Combine(card, "device/vendor"));
                    if (!string.Equals(vendor, "0x10de", StringComparison.OrdinalIgnoreCase)) continue;
                    var device = SafeRead(Path.Combine(card, "device/device"))?.Trim();
                    if (!string.IsNullOrWhiteSpace(device) && device.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                        pciId = $"10de:{device[2..].ToLowerInvariant()}";
                    break;
                }
            }
        }
        catch (IOException) { }
        var present = pciId is not null || File.Exists("/dev/nvidia0");
        if (!present) return (false, null, 0);
        var vramMb = 0;
        var vramText = ReadNvidiaQuery("memory.total");
        if (int.TryParse(vramText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0)
            vramMb = parsed;
        return (true, pciId, vramMb);
    }

    private static void ApplyNvidiaGpuEnvironment(ProcessStartInfo start, string? pciId)
    {
        start.Environment["__NV_PRIME_RENDER_OFFLOAD"] = "1";
        start.Environment["__NV_PRIME_RENDER_OFFLOAD_PROVIDER"] = "NVIDIA-G0";
        start.Environment["__GLX_VENDOR_LIBRARY_NAME"] = "nvidia";
        start.Environment["__VK_LAYER_NV_optimus"] = "NVIDIA_only";
        // Do NOT set DRI_PRIME=1 with proprietary NVIDIA: DRI_PRIME is Mesa-only and forces
        // Mesa OpenGL/EGL apps onto llvmpipe (CPU software rendering) on Intel+NVIDIA hybrids.
        start.Environment.Remove("DRI_PRIME");
        // Keep Mesa EGL ahead of NVIDIA EGL on hybrid laptops: forcing only 10_nvidia.json hides
        // Mesa EGL (panicking khronos-egl) and breaks Wayland wgpu GL surfaces ("gl not compatible
        // with provided surface") against an Intel-primary Wayland compositor, while keeping
        // 10_nvidia.json in the list still exposes NVIDIA EGL device/GBM/NVENC platforms.
        const string mesaEgl = "/usr/share/glvnd/egl_vendor.d/50_mesa.json";
        const string nvidiaEgl = "/usr/share/glvnd/egl_vendor.d/10_nvidia.json";
        if (File.Exists(mesaEgl) && File.Exists(nvidiaEgl))
            start.Environment["__EGL_VENDOR_LIBRARY_FILENAMES"] = $"{mesaEgl}:{nvidiaEgl}";
        else if (File.Exists(nvidiaEgl))
            start.Environment["__EGL_VENDOR_LIBRARY_FILENAMES"] = nvidiaEgl;
        const string nvidiaVulkanIcd = "/usr/share/vulkan/icd.d/nvidia_icd.json";
        if (File.Exists(nvidiaVulkanIcd))
        {
            start.Environment["VK_DRIVER_FILES"] = nvidiaVulkanIcd;
            start.Environment["VK_ICD_FILENAMES"] = nvidiaVulkanIcd;
        }
        if (!string.IsNullOrWhiteSpace(pciId))
            start.Environment["MESA_VK_DEVICE_SELECT"] = $"{pciId}!";
    }

    /// <summary>
    /// Rendering mode for this hybrid laptop (`vlt set rendering-mode gpu|cpu|both ["App"]`, stored in
    /// ~/.config/voltrix/rendering-mode.json; a per-app mode beats the system one). gpu = the NVIDIA GPU, cpu = the
    /// Intel graphics in the CPU, both = no override (apps use Intel unless they pick the NVIDIA GPU themselves or
    /// declare PrefersNonDefaultGPU=true).
    /// </summary>
    private static void ApplyGpuChoice(ProcessStartInfo start, DesktopApp app)
    {
        string? choice = null;
        try
        {
            var path = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "voltrix", "rendering-mode.json");
            if (File.Exists(path))
            {
                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                static string Key(string value) => new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                var names = new[] { app.Name, Path.GetFileNameWithoutExtension(app.Id) }.Concat(app.RuntimeAliases)
                    .Where(n => !string.IsNullOrWhiteSpace(n)).Select(Key).ToHashSet();
                if (json.RootElement.TryGetProperty("apps", out var apps) && apps.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var entry in apps.EnumerateObject())
                        if (names.Contains(Key(entry.Name))) { choice = entry.Value.GetString(); break; }
                if (choice is null && json.RootElement.TryGetProperty("mode", out var all) && all.ValueKind == System.Text.Json.JsonValueKind.String)
                    choice = all.GetString();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { }
        // Windows 11's "Let Windows decide": heavy apps get the NVIDIA GPU while on mains power; everything else, and
        // every app on battery, keeps the power-saving default.
        if (choice == "auto") choice = OnMainsPower() && IsGpuHeavyApp(app) ? "gpu" : null;

        var isEffectCraft = app.Name.Contains("EffectCraft", StringComparison.OrdinalIgnoreCase)
            || app.Id.Contains("effectcraft", StringComparison.OrdinalIgnoreCase)
            || app.Exec.Contains("effectcraft", StringComparison.OrdinalIgnoreCase);

        if (choice == "cpu")
        {
            // Also hides the NVIDIA GPU from apps (like EffectCraft) that pick the discrete GPU on their own.
            start.Environment.Remove("__NV_PRIME_RENDER_OFFLOAD");
            start.Environment.Remove("__NV_PRIME_RENDER_OFFLOAD_PROVIDER");
            start.Environment.Remove("__EGL_VENDOR_LIBRARY_FILENAMES");
            start.Environment.Remove("VK_DRIVER_FILES");
            start.Environment.Remove("VK_ICD_FILENAMES");
            start.Environment.Remove("MESA_VK_DEVICE_SELECT");
            start.Environment.Remove("DRI_PRIME");
            start.Environment["__GLX_VENDOR_LIBRARY_NAME"] = "mesa";
            start.Environment["__VK_LAYER_NV_optimus"] = "non_NVIDIA_only";
            return;
        }

        var (hasNvidia, pciId, vramMb) = DetectNvidiaGpuInfo();
        if (!hasNvidia) return;

        if (choice == "gpu" || app.PrefersNonDefaultGpu || isEffectCraft)
            ApplyNvidiaGpuEnvironment(start, pciId);

        // EffectCraft defaults to a 3072 MiB VRAM cap that triggers wgpu Out-of-Memory -> CPU fallback on 8+ GB GPUs.
        // Raise the default cap to ~75% of detected NVIDIA VRAM unless the user already configured one.
        if (isEffectCraft && vramMb >= 6000
            && !start.Environment.ContainsKey("EFFECTCRAFT_GPU_MEMCAP_MB")
            && !app.Exec.Contains("EFFECTCRAFT_GPU_MEMCAP_MB=", StringComparison.Ordinal))
        {
            var autoCap = Math.Clamp((int)Math.Round(vramMb * 0.75 / 256.0) * 256, 4096, 16384);
            start.Environment["EFFECTCRAFT_GPU_MEMCAP_MB"] = autoCap.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static readonly string[] GpuHeavyCategories = ["Game", "3DGraphics", "VideoEditing", "AudioVideoEditing"];
    private static readonly string[] GpuHeavyNames = ["blender", "resolve", "davinci", "effectcraft", "steam", "obs", "godot", "unity", "unreal", "krita", "kdenlive", "shotcut"];

    private static bool IsGpuHeavyApp(DesktopApp app)
    {
        if (app.Categories.Any(c => GpuHeavyCategories.Contains(c, StringComparer.OrdinalIgnoreCase))) return true;
        if (app.Categories.Contains("Graphics", StringComparer.OrdinalIgnoreCase) && app.Categories.Contains("Video", StringComparer.OrdinalIgnoreCase)) return true;
        // Display name and program only: desktop ids like com.blackmagicdesign.resolve-CaptureLogs would drag helper tools in.
        var names = new[] { app.Name, Path.GetFileName(ParseDesktopExecArguments(app.Exec).FirstOrDefault() ?? "") };
        return names.Any(n => GpuHeavyNames.Any(h => n.Contains(h, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>True when a charger (mains or USB-C power delivery) is connected; a machine without a battery counts too.</summary>
    private static bool OnMainsPower()
    {
        try
        {
            var supplies = new DirectoryInfo("/sys/class/power_supply").GetDirectories();
            string Read(DirectoryInfo d, string name) { var f = Path.Combine(d.FullName, name); return File.Exists(f) ? File.ReadAllText(f).Trim() : ""; }
            if (!supplies.Any(d => Read(d, "type") == "Battery")) return true;
            return supplies.Any(d => Read(d, "type") is "Mains" or "USB" && Read(d, "online") == "1");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool IsChromiumApp(DesktopApp app, string executable) =>
        Path.GetFileName(executable).Equals("chromium", StringComparison.OrdinalIgnoreCase) ||
        app.RuntimeAliases.Any(alias => alias.Equals("chromium", StringComparison.OrdinalIgnoreCase));

    private static string? ResolveApplicationExecutable(string executable, DesktopApp app)
    {
        if (Path.IsPathRooted(executable) && File.Exists(executable)) return executable;
        var resolved = FindExecutableOnPath(Path.IsPathRooted(executable) ? Path.GetFileName(executable) : executable);
        if (resolved is not null) return resolved;
        if (app.Name.Contains("Android Studio", StringComparison.OrdinalIgnoreCase) ||
            app.Id.StartsWith("android-studio", StringComparison.OrdinalIgnoreCase))
            return FindExecutableOnPath("android-studio");
        return null;
    }

    private static bool ExecutableExists(string executable) =>
        Path.IsPathRooted(executable) ? File.Exists(executable) : FindExecutableOnPath(executable) is not null;

    private static string? FindExecutableOnPath(string name)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static List<string> ParseDesktopExecArguments(string command)
    {
        var result = new List<string>();
        var token = new System.Text.StringBuilder();
        var quoted = '\0';
        var escaped = false;
        var started = false;
        foreach (var character in command)
        {
            if (escaped)
            {
                token.Append(character);
                escaped = false;
                started = true;
            }
            else if (character == '\\') escaped = true;
            else if ((character == '"' || character == '\'') && (quoted == '\0' || quoted == character))
            {
                quoted = quoted == '\0' ? character : '\0';
                started = true;
            }
            else if (char.IsWhiteSpace(character) && quoted == '\0')
            {
                if (started) { result.Add(token.ToString()); token.Clear(); started = false; }
            }
            else
            {
                token.Append(character);
                started = true;
            }
        }
        if (escaped) token.Append('\\');
        if (started) result.Add(token.ToString());
        return result;
    }

    private void ReportLaunchFailure(DesktopApp app, string reason) => Dispatcher.UIThread.Post(() =>
    {
        if (!_drawerTargetVisible) SetAppsDrawerVisible(true);
        DrawerSearchBox.PlaceholderText = $"Could not launch {app.Name}: {reason}";
    });

    private static string QuoteShellArgument(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private sealed record TempDevice(string Name, string Controller, string InputPath, double Celsius);
    private sealed record TempReadout(string InputPath, TextBlock Value);
    private sealed record FanDevice(string Name, string Controller, string InputPath, string? PwmPath, string? EnablePath, bool CanControl, int Rpm);
    private sealed class FanReadout(string inputPath, TextBlock speed, FanRotor rotor, int rpm)
    {
        public string InputPath { get; } = inputPath;
        public TextBlock Speed { get; } = speed;
        public FanRotor Rotor { get; } = rotor;
        public int Rpm { get; set; } = rpm;
    }
    private sealed record AudioPort(string Name, string Description, string Availability);
    private sealed record AudioDevice(string Name, string Description, int Volume, string ActivePort = "", IReadOnlyList<AudioPort>? Ports = null, double BasePercent = 100);
    private sealed record AudioApplication(string Id, string Name, int Volume, string Sink);
    private sealed record DockWindow(ulong FrameId, string AppId, bool IsMinimized, bool IsMinimizing, bool IsActive, string Title);
    private sealed record DockTask(ulong FrameId, string Title, bool IsMinimized, bool IsMinimizing, bool IsActive);

    private sealed record DesktopApp(string Id, string DesktopFilePath, string Name, string Exec, string[] Categories, string CategoryLabel,
        string Description, string Glyph, Bitmap? Icon) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        private void Notify(string name) => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
        private bool _isPinned, _isRunning, _isMinimized, _isMinimizing;
        private List<DockTask> _tasks = [];

        public string Category => CategoryLabel;
        public string[] RuntimeAliases { get; private set; } = [];
        public void SetRuntimeAliases(string[] aliases) => RuntimeAliases = aliases;
        public bool PrefersNonDefaultGpu { get; private set; }
        /// <summary>Extra words the App Drawer search matches (short names such as cfg, cmd, flw).</summary>
        public string[] SearchKeywords { get; set; } = [];
        /// <summary>The middle-slot marker of a dock row that is paged (ElevatorMenu): not an app, it becomes the elevator button.</summary>
        public bool IsElevator => Id.StartsWith(ElevatorPager.IdPrefix, StringComparison.Ordinal);
        public int ElevatorPage { get; init; }
        public int ElevatorPages { get; init; } = 1;
        public static DesktopApp Elevator(string key, int page, int pages) =>
            new(ElevatorPager.IdPrefix + key, "", "", "", [], "", "", "", null) { ElevatorPage = page, ElevatorPages = pages };
        /// <summary>An empty slot of a partly filled page: it keeps the elevator button in the middle.</summary>
        public static DesktopApp Spacer(string key) => Elevator(key, 0, 0);
        public bool IsPinned { get => _isPinned; set { if (_isPinned == value) return; _isPinned = value; Notify(nameof(IsPinned)); Notify(nameof(PinLabel)); } }
        public bool IsRunning { get => _isRunning; set { if (_isRunning == value) return; _isRunning = value; Notify(nameof(IsRunning)); } }
        public bool IsMinimized { get => _isMinimized; set { if (_isMinimized == value) return; _isMinimized = value; Notify(nameof(IsMinimized)); } }
        public bool IsMinimizing { get => _isMinimizing; set { if (_isMinimizing == value) return; _isMinimizing = value; Notify(nameof(IsMinimizing)); } }
        public ulong? RunningFrameId { get; set; }
        public List<DockTask> Tasks { get => _tasks; set { _tasks = value; Notify(nameof(Tasks)); Notify(nameof(TaskCount)); Notify(nameof(IsMultipleTasks)); } }
        public int TaskCount => _tasks.Count;
        public bool IsMultipleTasks => TaskCount > 1;
        public string PinLabel => _isPinned ? "−" : "+";
        public bool HasIcon => Icon is not null;
        public string? CategoryIconSource => Category switch
        {
            "Internet" => "Assets/category-icons/xoeris_globe.svg",
            "Development" => "Assets/category-icons/xoeris_code.svg",
            "AudioVideo" => "Assets/category-icons/xoeris_music_note.svg",
            "Graphics" => "Assets/category-icons/xoeris_dualarity.svg",
            "Utility" => "Assets/category-icons/xoeris_settings.svg",
            "Office" => "Assets/category-icons/xoeris_files.svg",
            "Application" => "Assets/category-icons/xoeris_device.svg",
            _ => null
        };
        public bool HasCategoryIcon => Icon is null && CategoryIconSource is not null;
        public bool HasNoCategoryIcon => Icon is null && CategoryIconSource is null;
        public bool HasNoIcon => Icon is null;

        public static DesktopApp? Parse(Voltrix.AppRegistry.RegistryEntry entry)
        {
            var path = entry.Path;
            if (!Voltrix.AppRegistry.DesktopAppRegistry.Visible(entry)) return null;
            var values = entry.Values;
            if (!values.TryGetValue("Name", out var name) || !values.TryGetValue("Exec", out var exec) ||
                values.GetValueOrDefault("NoDisplay") == "true" || values.GetValueOrDefault("Hidden") == "true") return null;
            var categories = values.GetValueOrDefault("Categories", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            var category = categories.FirstOrDefault(c => new[] { "Internet", "Development", "AudioVideo", "Graphics", "Utility", "Office" }.Contains(c, StringComparer.OrdinalIgnoreCase)) ?? "Application";
            var description = values.GetValueOrDefault("Comment", values.GetValueOrDefault("GenericName", category));
            var glyph = "✦";
            exec = System.Text.RegularExpressions.Regex.Replace(exec, "%[fFuUdDnNickvm]", "").Trim();
            var app = new DesktopApp(Path.GetFileName(path), path, name, exec, categories, category, description,
                glyph, DesktopIconResolver.Bundled(Path.GetFileName(path)) ?? DesktopIconResolver.Bundled(name)
                    ?? DesktopIconResolver.Load(values.GetValueOrDefault("Icon")));
            var execWords = exec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var execAlias = execWords.FirstOrDefault() ?? "";
            // Every Waydroid app entry starts with "waydroid app launch <package>"; using the shared
            // "waydroid" word would make the plain Waydroid window match all of them (first one wins).
            if (execWords.Length >= 4 && execAlias.Equals("waydroid", StringComparison.OrdinalIgnoreCase) &&
                execWords[1] == "app" && execWords[2] == "launch")
                execAlias = "waydroid." + execWords[3];
            app.PrefersNonDefaultGpu =
                string.Equals(values.GetValueOrDefault("PrefersNonDefaultGPU"), "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(values.GetValueOrDefault("X-KDE-RunOnDiscreteGpu"), "true", StringComparison.OrdinalIgnoreCase);
            app.RuntimeAliases = [
                Path.GetFileNameWithoutExtension(path),
                name,
                values.GetValueOrDefault("StartupWMClass", ""),
                values.GetValueOrDefault("Icon", ""),
                execAlias
            ];
            return app;
        }
    }
}
