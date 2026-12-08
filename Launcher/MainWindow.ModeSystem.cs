using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// Mode-System sidebar wiring and live full-desktop reload across all displays.
/// Switches between Programming (Yellow icon), Design (Green icon), Work (Blue icon), and Gaming (Red icon)
/// while keeping the Global Accent Color across all modes.
/// </summary>
public partial class MainWindow
{
    private bool _modeSystemWired;
    private Window? _modeVfxWindow;
    private ModeTransitionOverlay? _modeVfxOverlay;

    private ModeTransitionOverlay ActiveModeTransition => _modeVfxOverlay ?? ModeTransitionView;

    private void EnsureModeVfxWindow()
    {
        ModeTransitionView.TargetDisplayIndex = DisplayIndex;
        if (_modeVfxWindow is not null)
        {
            if (_modeVfxOverlay is not null) _modeVfxOverlay.TargetDisplayIndex = DisplayIndex;
            return;
        }
        _modeVfxOverlay = new ModeTransitionOverlay { TargetDisplayIndex = DisplayIndex };
        _modeVfxWindow = new Window
        {
            Title = $"Voltrix VFX [{DisplayIndex}]",
            WindowDecorations = WindowDecorations.None,
            Background = Brushes.Transparent,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            CanResize = false,
            ShowInTaskbar = false,
            Focusable = false,
            IsHitTestVisible = false,
            Content = new Panel { Children = { _zenithWave, _modeVfxOverlay } },
        };
        _modeVfxWindow.Show();
    }

    private IReadOnlyList<(string Id, string Name)> ModeAppDescriptors()
        => _allApps.Select(app => (app.Id, app.Name)).ToList();

    private void InitializeModeSystem()
    {
        if (_modeSystemWired) return;
        _modeSystemWired = true;

        EnsureModeVfxWindow();
        ModeSystemManager.EnsureInitialized(ModeAppDescriptors());
        ModeSystemManager.RegisterDisplay(DisplayIndex);
        ModeSystemManager.TransitionRequested += OnModeTransitionRequested;
        ModeSystemManager.ModeChangedForDisplay += OnModeChangedForDisplayReload;
        ModeSystemManager.ModesListChanged += OnModesListChanged;
        XIME.Animation.MorphAnimator.OnMorphStateChanged = () =>
        {
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        };

        RebuildModeSystemRail();
        UpdateModeSystemVisuals(ModeSystemManager.GetCurrentMode(DisplayIndex));
        if (DisplayIndex > 0 && !ModeSystemManager.GetCurrentModeId(DisplayIndex).Equals(ModeSystemManager.CurrentModeId, StringComparison.OrdinalIgnoreCase))
        {
            LoadWallpaper();
            LoadDockPins();
            LoadDockOrder();
            ReloadFavDockForMode();
            UpdateDockApps();
            RefreshFavDockApps();
            _appGroups = AppGroupsStore.Load(ModeConfigFile("app-groups.json"));
            EnsureAppsAssigned();
            ApplyDisplaySpacingForMode();
            ReloadIslandProfileForMode();
        }
        PrewarmAllModeWallpapersInBackground();
    }

    private void DisposeModeSystem()
    {
        if (!_modeSystemWired) return;
        _modeSystemWired = false;
        ModeSystemManager.UnregisterDisplay(DisplayIndex);
        ModeSystemManager.TransitionRequested -= OnModeTransitionRequested;
        ModeSystemManager.ModeChangedForDisplay -= OnModeChangedForDisplayReload;
        ModeSystemManager.ModesListChanged -= OnModesListChanged;
        ActiveModeTransition.Cancel();
        try { _modeVfxWindow?.Close(); } catch { }
        _modeVfxWindow = null;
        _modeVfxOverlay = null;
    }

    private void ModeSystemButton_Click(object? sender, RoutedEventArgs e)
    {
        if (ActiveModeTransition.IsTransitionRunning) return;
        if (sender is not Button button || button.Tag is not string rawId) return;

        var target = ModeSystemManager.GetDefinition(rawId);
        if (target.Id.Equals(ModeSystemManager.GetCurrentModeId(DisplayIndex), StringComparison.OrdinalIgnoreCase))
            return;

        // Warm the target mode's wallpaper in the background during the thunder strike so SwitchMode is instant (< 0.5ms).
        PrewarmModeWallpaperInBackground(target.Id);

        // Close open quick panels, drawers, and menus cleanly before thunder strikes.
        ForceDismissSystemOverlays();

        // Compute the exact center of the clicked Mode-System icon in display coordinates.
        var localCenter = new Point(button.Bounds.Width * 0.5, button.Bounds.Height * 0.5);
        var mapped = button.TranslatePoint(localCenter, this)
                  ?? new Point(30, Bounds.Height * 0.5);

        ModeSystemManager.RequestTransition(target, DisplayIndex, mapped.X, mapped.Y);
    }

    private void TriggerModeSwitchFromCli(string rawId)
    {
        if (ActiveModeTransition.IsTransitionRunning) return;
        var target = ModeSystemManager.GetDefinition(rawId);
        if (target.Id.Equals(ModeSystemManager.GetCurrentModeId(DisplayIndex), StringComparison.OrdinalIgnoreCase))
            return;

        ForceDismissSystemOverlays();
        PrewarmModeWallpaperInBackground(target.Id);

        Button button = target.Id switch
        {
            ModeSystemManager.ModeDesign => ModeDesignButton,
            ModeSystemManager.ModeGaming => ModeGamingButton,
            _ => ModeProgrammingButton,
        };
        var localCenter = new Point(button.Bounds.Width * 0.5, button.Bounds.Height * 0.5);
        var mapped = button.TranslatePoint(localCenter, this)
                  ?? new Point(30, Bounds.Height * 0.5);

        ModeSystemManager.RequestTransition(target, DisplayIndex, mapped.X, mapped.Y);
    }

    internal void TriggerWorkspaceLightning(Point origin, IReadOnlyList<Rect> targets, Color? accentOverride = null,
        double? durationOverride = null, bool syncWithWave = false, bool waveOutward = true, Point? strikeTargetOverride = null)
    {
        if (targets.Count == 0 && strikeTargetOverride is null) return;
        EnsureModeVfxWindow();
        var vfx = ActiveModeTransition;
        if (vfx.IsTransitionRunning) return;
        vfx.StartWorkspaceLightning(origin, targets, accentOverride ?? Voltrix.Shared.AccentTheme.Accent,
            durationOverride, syncWithWave, waveOutward, strikeTargetOverride);
    }

    private void OnModeTransitionRequested(DesktopModeDefinition target, int sourceDisplayIndex, double iconCenterX, double iconCenterY)
    {
        // When multiple monitors are connected, Mode-System is independent per monitor:
        // only animate and swap on the display where the switch was triggered.
        if (ModeSystemManager.IsMultiMonitor && DisplayIndex != sourceDisplayIndex)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            EnsureModeVfxWindow();
            var vfx = ActiveModeTransition;
            if (vfx.IsTransitionRunning) return;
            var isOriginDisplay = DisplayIndex == sourceDisplayIndex;
            Point? origin = isOriginDisplay ? new Point(iconCenterX, iconCenterY) : null;

            vfx.Start(
                target,
                origin,
                isPrimaryController: isOriginDisplay,
                onSwap: isOriginDisplay ? () => ModeSystemManager.SwitchModeForDisplay(DisplayIndex, target.Id, ModeAppDescriptors()) : null,
                onComplete: () =>
                {
                    _overlayRegionSignature = "";
                    PublishOverlayRegions();
                    if (GlassPanel.RealtimeMode) PublishBlurRegions();
                },
                fallbackViewport: Bounds.Size);

            _overlayRegionSignature = "";
            PublishOverlayRegions();
        });
    }

    private void OnModeChangedForDisplayReload(int targetDisplayIndex, DesktopModeDefinition mode)
    {
        if (targetDisplayIndex >= 0 && targetDisplayIndex != DisplayIndex)
            return;

        Dispatcher.UIThread.Post(() =>
        {
            // 1. Repaint app-theme if light/dark changed (Global Accent Color stays shared across all modes).
            Voltrix.Shared.AccentTheme.ForceReload();

            // 2. Reload wallpaper from pre-warmed memory cache (< 0.5ms on UI thread, zero animation stall).
            _suppressWallpaperWatcherUntilMs = Environment.TickCount64 + 1200;
            _wallpaperReloadTimer.Stop();
            LoadWallpaper();
            foreach (var panel in GetGlassPanels())
            {
                panel.Desktop = this;
                panel.Wallpaper = _blurredWallpaperBitmap;
                panel.InvalidateVisual();
            }

            // 3. Reload Dock pins, Dock order, and FavDock completely cleanly.
            LoadDockPins();
            LoadDockOrder();
            ReloadFavDockForMode();
            UpdateDockApps();
            RefreshFavDockApps();

            // 4. Reload Advanced App Drawer groups.
            _appGroups = AppGroupsStore.Load(ModeConfigFile("app-groups.json"));
            _appGroupIndex = 0;
            _openFolder = null;
            EnsureAppsAssigned();
            if (_advancedDrawerVisible) RebuildAdvancedDrawer();

            // 5. Reload display spacing, blur, profile/island artwork, and time/settings.
            ApplyDisplaySpacingForMode();
            ApplyBlurLevel();
            ReloadIslandProfileForMode();
            UpdateIslandClock();

            // 6. Force workspace & dock-state refresh so the new mode's windows and workspace dots show immediately.
            _workspaceSignature = "";
            RefreshWorkspaces();
            RefreshDockState();
            UpdateModeSystemVisuals(mode);
            ApplyTrayItems(_allTrayItems);
            SyncZenithStateFromSystem();
            ApplyZenithVisualState();
            RefreshAllSidebarIconTints();
            WindowFrameAssetRenderer.RefreshWindowTitles(WindowFrameAssetHost, WindowFrameBrandControl);

            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        });
    }

    private readonly Dictionary<string, (Button Button, Border Badge, SvgIcon Icon)> _modeButtons = new(StringComparer.OrdinalIgnoreCase);
    private GlassPanel? _modeConfigPanel;
    private Control? _modeConfigAnchor;
    private DispatcherTimer? _modeConfigLeaveTimer;
    private bool _appliedRoundedTheme;
    private Grid? _sidebarTopInvertedCorner;
    private Grid? _sidebarBottomInvertedCorner;

    private Avalonia.Controls.Shapes.Path? _sidebarTopArc, _sidebarBottomArc;
    private Avalonia.Controls.Shapes.Path? _sidebarTopTintPath, _sidebarTopBgPath;
    private Avalonia.Controls.Shapes.Path? _sidebarBottomTintPath, _sidebarBottomBgPath;

    private void UpdateSidebarInvertedCorners(bool rounded)
    {
        // No sidebar in the other desktop themes, so no corners reaching out of it.
        rounded &= !CustomTheme;
        var shell = this.FindControl<GlassPanel>("SidebarShell");
        if (_sidebarTopInvertedCorner is null)
        {
            // Geometry is derived from the shell's real right-border thickness t so the arc centre-line sits
            // exactly on the straight line (c = t/2). Radius R=18; GlassPanel stops its line R+c-1 px from the ends.
            const double R = 18;
            var t = shell?.BorderThickness.Right ?? 2;
            if (t <= 0) t = 2;
            var c = t / 2;
            var size = R + t;
            string F(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

            Grid Build(Avalonia.Layout.VerticalAlignment va, string wedge, string arc,
                out Avalonia.Controls.Shapes.Path tintPath, out Avalonia.Controls.Shapes.Path bgPath, out Avalonia.Controls.Shapes.Path arcPath)
            {
                arcPath = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(arc), StrokeThickness = t };
                var outsideClip = new RectangleGeometry(new Rect(t, 0, size - t, size));
                tintPath = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(wedge), Clip = outsideClip };
                bgPath = new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(wedge), Clip = outsideClip };
                return new Grid
                {
                    Width = size,
                    Height = size,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                    VerticalAlignment = va,
                    Margin = new Thickness(-t, 0, 0, 0),
                    IsHitTestVisible = false,
                    ZIndex = 2000001,
                    Children = { tintPath, bgPath, arcPath }
                };
            }

            _sidebarTopInvertedCorner = Build(Avalonia.Layout.VerticalAlignment.Top,
                $"M 0,0 L {F(c + R)},0 L {F(c + R)},{F(c)} A {F(R)},{F(R)} 0 0 0 {F(c)},{F(R + c)} L 0,{F(R + c)} Z",
                $"M {F(c)},{F(R + c)} A {F(R)},{F(R)} 0 0 1 {F(c + R)},{F(c)}",
                out _sidebarTopTintPath, out _sidebarTopBgPath, out _sidebarTopArc);
            _sidebarBottomInvertedCorner = Build(Avalonia.Layout.VerticalAlignment.Bottom,
                $"M 0,{F(size)} L {F(c + R)},{F(size)} L {F(c + R)},{F(R + c)} A {F(R)},{F(R)} 0 0 1 {F(c)},{F(c)} L 0,{F(c)} Z",
                $"M {F(c)},{F(c)} A {F(R)},{F(R)} 0 0 0 {F(c + R)},{F(R + c)}",
                out _sidebarBottomTintPath, out _sidebarBottomBgPath, out _sidebarBottomArc);
            Grid.SetColumn(_sidebarTopInvertedCorner, 1);
            Grid.SetColumn(_sidebarBottomInvertedCorner, 1);
            DesktopRoot.Children.Add(_sidebarTopInvertedCorner);
            DesktopRoot.Children.Add(_sidebarBottomInvertedCorner);
            Voltrix.Shared.AccentTheme.Changed += ApplySidebarArcColors;
        }
        // Keep the wedge fill layers in exact 1:1 sync with GlassPanel.Render (Crystal, Glass, and Solid modes).
        var baseTint = shell?.BackdropTintOpacity ?? (byte)120;
        IBrush tintBrush = GlassPanel.SolidMode
            ? new SolidColorBrush(Color.FromArgb(0xF0, 24, 23, 32))
            : new SolidColorBrush(Color.FromArgb(
                GlassPanel.RealtimeMode ? GlassPanel.EffectiveRealtimeTintOpacity(baseTint) : baseTint, 18, 17, 24));
        var bgOpacity = GlassPanel.EffectiveRealtimeBgOpacity;
        IBrush? shellBg = shell?.Background;
        if (_sidebarTopTintPath is not null) _sidebarTopTintPath.Fill = tintBrush;
        if (_sidebarBottomTintPath is not null) _sidebarBottomTintPath.Fill = tintBrush;
        if (_sidebarTopBgPath is not null) { _sidebarTopBgPath.Fill = shellBg; _sidebarTopBgPath.Opacity = bgOpacity; }
        if (_sidebarBottomBgPath is not null) { _sidebarBottomBgPath.Fill = shellBg; _sidebarBottomBgPath.Opacity = bgOpacity; }

        ApplySidebarArcColors();
        var showCorners = rounded && !GlassPanel.HideChromeInCrystal;
        _sidebarTopInvertedCorner.IsVisible = showCorners;
        if (_sidebarBottomInvertedCorner is not null)
            _sidebarBottomInvertedCorner.IsVisible = showCorners;
        shell?.InvalidateVisual();
    }

    // Arcs continue the sidebar's gold gradient: top = start of the gradient, bottom = its end colour.
    private void ApplySidebarArcColors()
    {
        if (_sidebarTopArc is not null) _sidebarTopArc.Stroke = new SolidColorBrush(GlassPanel.GoldEdgeColor(0));
        if (_sidebarBottomArc is not null) _sidebarBottomArc.Stroke = new SolidColorBrush(GlassPanel.GoldEdgeColor(1));
    }

    private static readonly string[] ModeIconChoices =
    {
        "Assets/mode-system/xoeris_coding.svg",
        "Assets/mode-system/xoeris_work.svg",
        "Assets/mode-system/xoeris_gaming.svg",
        "Assets/icons/xoeris_settings.svg",
        "Assets/icons/xoeris_search.svg",
        "Assets/icons/xoeris_refresh.svg",
    };

    private static readonly string[] ModeColorChoices =
    {
        "#FFE600", "#3B82F6", "#EF4444", "#22C55E",
        "#A855F7", "#06B6D4", "#F97316", "#EC4899"
    };

    private void OnModesListChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            RebuildModeSystemRail();
            UpdateModeSystemVisuals(ModeSystemManager.GetCurrentMode(DisplayIndex));
        });
    }

    private void RebuildModeSystemRail()
    {
        _modeButtons.Clear();
        ModeSystemItems.Children.Clear();
        foreach (var mode in ModeSystemManager.AllModes)
        {
            var icon = new SvgIcon
            {
                Source = mode.IconAsset,
                Width = 22,
                Height = 22,
                Foreground = new SolidColorBrush(mode.Color),
                StrokeThicknessOverride = 1.9,
                StretchMode = SvgStretchMode.RawViewBox,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            };
            var badge = new Border
            {
                Width = 32,
                Height = 32,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(0),
                BorderBrush = Brushes.Transparent,
                Background = Brushes.Transparent,
                Child = icon,
            };
            var btn = new Button
            {
                Width = 32,
                Height = 32,
                MinHeight = 32,
                Margin = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Tag = mode.Id,
                Content = badge,
            };
            btn.Classes.Add("sidebar-nav-button");
            ToolTip.SetTip(btn, $"{mode.Label} Mode (Right-click to configure)");
            btn.Click += ModeSystemButton_Click;
            var capturedId = mode.Id;
            btn.PointerPressed += (_, ev) =>
            {
                if (ev.GetCurrentPoint(btn).Properties.IsRightButtonPressed)
                {
                    ev.Handled = true;
                    ShowModeConfigPanel(ModeSystemManager.GetDefinition(capturedId), btn);
                }
            };
            _modeButtons[mode.Id] = (btn, badge, icon);
            ModeSystemItems.Children.Add(btn);
        }
    }

    private void ShowModeConfigPanel(DesktopModeDefinition mode, Control anchor)
    {
        _modeConfigAnchor = anchor;
        if (_modeConfigPanel is null)
        {
            _modeConfigPanel = new GlassPanel
            {
                Width = 300,
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Margin = new Thickness(76, 0, 0, 0),
                Padding = new Thickness(24),
                CornerRadius = new CornerRadius(18),
                GoldGradientBorder = true,
                Background = new SolidColorBrush(Color.Parse("#3319181F")),
                BackdropTintOpacity = 120,
                Wallpaper = _backdropBitmap ?? _wallpaperBitmap,
                BorderBrush = new SolidColorBrush(Color.Parse("#886B6577")),
                BorderThickness = new Thickness(2),
                ZIndex = 1000020,
                IsVisible = false,
                Focusable = true,
            };
            _modeConfigLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _modeConfigLeaveTimer.Tick += (_, _) =>
            {
                _modeConfigLeaveTimer.Stop();
                if (_modeConfigPanel is { IsVisible: true, IsPointerOver: false })
                    HideModeConfigPanel();
            };
            _modeConfigPanel.PointerEntered += (_, _) => _modeConfigLeaveTimer?.Stop();
            _modeConfigPanel.PointerExited += (_, _) =>
            {
                if (_modeConfigPanel is { IsVisible: true })
                {
                    _modeConfigLeaveTimer?.Stop();
                    _modeConfigLeaveTimer?.Start();
                }
            };
            _modeConfigPanel.KeyDown += (_, ev) =>
            {
                if (ev.Key == Avalonia.Input.Key.Escape)
                {
                    ev.Handled = true;
                    HideModeConfigPanel();
                }
            };
            DesktopRoot.Children.Add(_modeConfigPanel);
            _glassPanelsCache = null;
        }
        _modeConfigLeaveTimer?.Stop();

        var currentMode = mode;
        var rootStack = new StackPanel { Spacing = 10 };

        // Header
        var header = new Avalonia.Controls.DockPanel();
        var titleText = new TextBlock
        {
            Text = $"Configure {currentMode.Label}",
            FontSize = 20,
            FontWeight = FontWeight.Bold,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        titleText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("AccentAFF"));
        header.Children.Add(titleText);
        rootStack.Children.Add(header);

        // Rename
        rootStack.Children.Add(new TextBlock { Text = "Mode Name", FontSize = 11, Foreground = Brushes.LightGray });
        var nameRow = new Avalonia.Controls.DockPanel { LastChildFill = true };
        var saveNameBtn = new Button { Content = "Save", Margin = new Thickness(6, 0, 0, 0) };
        Avalonia.Controls.DockPanel.SetDock(saveNameBtn, Dock.Right);
        var nameBox = new TextBox { Text = currentMode.Label, Watermark = "Mode name" };
        saveNameBtn.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(nameBox.Text))
                currentMode = ModeSystemManager.UpdateMode(currentMode.Id, displayName: nameBox.Text.Trim());
        };
        nameRow.Children.Add(saveNameBtn);
        nameRow.Children.Add(nameBox);
        rootStack.Children.Add(nameRow);

        // Change Icon
        rootStack.Children.Add(new TextBlock { Text = "Icon", FontSize = 11, Foreground = Brushes.LightGray });
        var iconWrap = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        foreach (var asset in ModeIconChoices)
        {
            var capturedAsset = asset;
            var iconBtn = new Button
            {
                Width = 36,
                Height = 36,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(4),
                BorderThickness = new Thickness(string.Equals(currentMode.IconAsset, asset, StringComparison.OrdinalIgnoreCase) ? 2 : 1),
                BorderBrush = new SolidColorBrush(string.Equals(currentMode.IconAsset, asset, StringComparison.OrdinalIgnoreCase) ? currentMode.Color : Color.Parse("#55FFFFFF")),
                Content = new SvgIcon
                {
                    Source = asset,
                    Width = 20,
                    Height = 20,
                    Foreground = new SolidColorBrush(currentMode.Color),
                    StrokeThicknessOverride = 1.8,
                }
            };
            iconBtn.Click += (_, _) =>
            {
                currentMode = ModeSystemManager.UpdateMode(currentMode.Id, iconAsset: capturedAsset);
                ShowModeConfigPanel(currentMode, anchor);
            };
            iconWrap.Children.Add(iconBtn);
        }
        rootStack.Children.Add(iconWrap);

        // Change Mode-Color
        rootStack.Children.Add(new TextBlock { Text = "Mode Color", FontSize = 11, Foreground = Brushes.LightGray });
        var colorWrap = new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        foreach (var hex in ModeColorChoices)
        {
            var c = Color.Parse(hex);
            var swatch = new Button
            {
                Width = 28,
                Height = 28,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(c),
                BorderThickness = new Thickness(c == currentMode.Color ? 2.5 : 1),
                BorderBrush = Brushes.White,
            };
            swatch.Click += (_, _) =>
            {
                currentMode = ModeSystemManager.UpdateMode(currentMode.Id, color: c);
                ShowModeConfigPanel(currentMode, anchor);
            };
            colorWrap.Children.Add(swatch);
        }
        rootStack.Children.Add(colorWrap);

        // Add New Mode
        var addBtn = new Button
        {
            Content = "+ Add New Mode",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        addBtn.Click += (_, _) =>
        {
            var created = ModeSystemManager.AddMode(
                $"Mode {ModeSystemManager.AllModes.Count + 1}",
                "Assets/mode-system/xoeris_coding.svg",
                Color.Parse("#22C55E"));
            if (_modeButtons.TryGetValue(created.Id, out var createdEntry))
                ShowModeConfigPanel(created, createdEntry.Button);
        };
        rootStack.Children.Add(addBtn);

        if (!ModeSystemManager.IsBuiltIn(currentMode.Id))
        {
            var deleteBtn = new Button
            {
                Content = "Delete Mode",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                Foreground = new SolidColorBrush(Color.Parse("#F87171")),
            };
            deleteBtn.Click += (_, _) =>
            {
                HideModeConfigPanel();
                ModeSystemManager.DeleteMode(currentMode.Id);
            };
            rootStack.Children.Add(deleteBtn);
        }

        _modeConfigPanel.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
        _modeConfigPanel.Child = rootStack;
        XIME.Animation.MorphAnimator.MorphOpen(anchor, _modeConfigPanel, DesktopRoot);
        Dispatcher.UIThread.Post(() =>
        {
            _modeConfigPanel?.Focus();
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        }, DispatcherPriority.Loaded);
    }

    private void HideModeConfigPanel()
    {
        if (_modeConfigPanel is null || !_modeConfigPanel.IsVisible) return;
        XIME.Animation.MorphAnimator.MorphClose(_modeConfigPanel, _modeConfigAnchor, DesktopRoot, () =>
        {
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        });
    }

    private void UpdateModeSystemVisuals(DesktopModeDefinition activeMode)
    {
        if (_modeButtons.Count == 0)
            RebuildModeSystemRail();
        foreach (var mode in ModeSystemManager.AllModes)
        {
            if (_modeButtons.TryGetValue(mode.Id, out var entry))
            {
                entry.Icon.Source = mode.IconAsset;
                ApplyModeButtonState(entry.Button, entry.Badge, entry.Icon, mode,
                    activeMode.Id.Equals(mode.Id, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    private static void ApplyModeButtonState(
        Button button,
        Border badge,
        SvgIcon icon,
        DesktopModeDefinition def,
        bool isActive)
    {
        var c = def.Color;
        icon.Foreground = new SolidColorBrush(c);
        // Keep all 4 icons at full 1.0 opacity so their Yellow, Green, Blue, and Red outlines are always crisp and visible.
        icon.Opacity = 1.0;
        badge.BorderBrush = Brushes.Transparent;
        badge.Background = isActive
            ? new SolidColorBrush(Color.FromArgb(0x40, c.R, c.G, c.B))
            : Brushes.Transparent;
        ToolTip.SetTip(button, isActive ? $"{def.Label} Mode  ·  Active" : $"Switch to {def.Label} Mode");
    }

    private void ReloadFavDockForMode()
    {
        _favAppIds.Clear();
        _favDockLoaded = false;
        LoadFavDock();
    }

    private void ApplyDisplaySpacingForMode()
    {
        var configPath = ModeConfigFile("display.json");
        if (!File.Exists(configPath))
        {
            DesktopRoot.Margin = new Thickness(0);
            DesktopRoot.RenderTransform = new TranslateTransform(0, 0);
            return;
        }
        ApplyDisplaySpacing();
    }

    private void ReloadIslandProfileForMode()
    {
        try
        {
            _islandProfilePlayer?.Dispose();
            _islandProfilePlayer = null;
            _islandProfileBitmap?.Dispose();
            _islandProfileBitmap = null;
            DynamicIslandProfileArtwork.Source = null;
            DynamicIslandProfileArtwork.IsVisible = false;
            DynamicIslandCompactAvatar.IsVisible = true;
            _profileBio = "No bio set";
            LoadIslandProfileArtwork();
            if (_activeIslandNotification is null && _mediaTitle == "Nothing playing")
            {
                DynamicIslandTitle.Text = _profileUsername;
                DynamicIslandSubtitle.Text = _profileBio;
            }
        }
        catch { }
    }

    private static void PrewarmAllModeWallpapersInBackground()
    {
        _ = Task.Run(() =>
        {
            foreach (var mode in ModeSystemManager.Modes)
                PrewarmModeWallpaperSync(mode.Id);
        });
    }

    private static void PrewarmModeWallpaperInBackground(string modeId)
    {
        _ = Task.Run(() => PrewarmModeWallpaperSync(modeId));
    }

    private static void PrewarmModeWallpaperSync(string modeId)
    {
        try
        {
            var wpJsonPath = Path.Combine(ModeSystemManager.ModeDirectory(modeId), "wallpaper.json");
            if (!File.Exists(wpJsonPath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(wpJsonPath));
            var mode = doc.RootElement.TryGetProperty("mode", out var m) ? m.GetString() ?? "static" : "static";
            if (mode is not ("drawable" or "image")) return;
            var renderPath = doc.RootElement.TryGetProperty("render_path", out var rp) ? rp.GetString() : null;
            var value = doc.RootElement.TryGetProperty("value", out var v) ? v.GetString() : null;
            var target = !string.IsNullOrWhiteSpace(renderPath) && File.Exists(renderPath) ? renderPath : value;
            if (!string.IsNullOrWhiteSpace(target) && File.Exists(target))
                GetOrLoadCachedWallpaper(target);
        }
        catch { }
    }

    private static string QuickSettingsUsagePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "voltrix", "quick-settings-usage.json");

    private static Dictionary<string, int> LoadQuickSettingsUsage()
    {
        try
        {
            if (File.Exists(QuickSettingsUsagePath))
                return JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(QuickSettingsUsagePath))
                       ?? new Dictionary<string, int>();
        }
        catch { }
        return new Dictionary<string, int>();
    }

    private static void RecordQuickSettingUse(string key)
    {
        try
        {
            var map = LoadQuickSettingsUsage();
            map[key] = map.TryGetValue(key, out var c) ? c + 1 : 1;
            Directory.CreateDirectory(Path.GetDirectoryName(QuickSettingsUsagePath)!);
            File.WriteAllText(QuickSettingsUsagePath, JsonSerializer.Serialize(map));
        }
        catch { }
    }

    private void RenderQuickSettingsPanel()
    {
        QuickPanelState.Text = "Most-used adjustments";
        QuickPanelSummary.Text = "Sorted by your usage";
        QuickPanelItems.Children.Clear();

        var appThemePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "app-theme.json");
        bool isLight = false;
        try
        {
            if (File.Exists(appThemePath))
                isLight = File.ReadAllText(appThemePath).Contains("\"light\"", StringComparison.OrdinalIgnoreCase);
        }
        catch { }

        bool isRounded = GlassPanel.RoundedTheme;
        var usage = LoadQuickSettingsUsage();

        var items = new (string Key, string Label, Action Run)[]
        {
            ("app_theme", isLight ? "App Theme: Light  →  Switch to Dark" : "App Theme: Dark  →  Switch to Light", () =>
            {
                RecordQuickSettingUse("app_theme");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(appThemePath)!);
                    File.WriteAllText(appThemePath, isLight ? "{\"theme\":\"dark\"}\n" : "{\"theme\":\"light\"}\n");
                }
                catch { }
                RenderQuickSettingsPanel();
            }),
            ("window_style", isRounded ? "Window Style: Rounded  →  Switch to Sharp" : "Window Style: Sharp  →  Switch to Rounded", () =>
            {
                RecordQuickSettingUse("window_style");
                var themePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "theme.json");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(themePath)!);
                    File.WriteAllText(themePath, isRounded ? "{\"theme\":\"sharp\"}\n" : "{\"theme\":\"rounded\"}\n");
                }
                catch { }
                _ = RunCommandAsync("vlt", "reload");
                RenderQuickSettingsPanel();
            }),
            ("reload_shell", "Reload Voltrix Shell (vlt reload)", () =>
            {
                RecordQuickSettingUse("reload_shell");
                _ = RunCommandAsync("vlt", "reload");
            }),
            ("lock_screen", "Lock Screen", () =>
            {
                RecordQuickSettingUse("lock_screen");
                _ = RunCommandAsync("vlt", "lock");
            }),
        };

        foreach (var item in items.OrderByDescending(i => usage.TryGetValue(i.Key, out var n) ? n : 0))
        {
            var btn = new Button
            {
                Content = item.Label,
                Classes = { "quick-panel-item" },
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
                Padding = new Thickness(14, 12),
                Margin = new Thickness(0, 4),
            };
            var action = item.Run;
            btn.Click += (_, _) => action();
            QuickPanelItems.Children.Add(btn);
        }
    }
}
