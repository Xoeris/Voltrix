using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Voltrix.Shared;
using XIME.Animation;

namespace VoltDsk;

/// <summary>The desktop's overall layout. Chosen in ~/.config/voltrix/desktop-theme.json.</summary>
public enum DesktopTheme
{
    /// <summary>Sidebar, docks, island and notiland: the original Voltrix desktop.</summary>
    Voltrix,
    /// <summary>A centred taskbar along the bottom, after Windows 11.</summary>
    Windows11,
    /// <summary>A menu bar with a Liquid Glass island, and a magnifying dock, after macOS.</summary>
    MacOS,
}

public partial class MainWindow
{
    // The compositor reserves the same strips for maximised windows (Compositor/src/shell/mod.rs).
    private const double TaskbarHeight = 52, MenuBarHeight = 34, MacDockHeight = 76;

    private DesktopTheme _desktopTheme = DesktopTheme.Voltrix;
    private GlassPanel? _themeBar, _themeDock;
    private StackPanel? _themeLeft, _themeCentre, _themeRight, _themeDockItems;
    private TextBlock? _themeClock;
    private string _themeSignature = "";
    private DispatcherTimer? _themeTimer;

    private bool CustomTheme => _desktopTheme != DesktopTheme.Voltrix;
    private bool IslandPinned => _desktopTheme == DesktopTheme.MacOS;

    private static string DesktopThemePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "desktop-theme.json");

    private static DesktopTheme ReadDesktopTheme()
    {
        try
        {
            var text = File.ReadAllText(DesktopThemePath);
            if (text.Contains("\"windows11\"", StringComparison.OrdinalIgnoreCase)) return DesktopTheme.Windows11;
            if (text.Contains("\"macos\"", StringComparison.OrdinalIgnoreCase)) return DesktopTheme.MacOS;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return DesktopTheme.Voltrix;
    }

    /// <summary>Called with the other appearance settings; switches live.</summary>
    private void ApplyDesktopTheme()
    {
        var wanted = ReadDesktopTheme();
        if (wanted == _desktopTheme) return;
        if (_desktopTheme == DesktopTheme.Voltrix)
        {
            // Put the Voltrix surfaces away before they are hidden.
            SetDockVisible(false);
            SetMiniDockVisible(false);
            SetFavDockVisible(false);
        }
        RemoveThemeChrome();
        _desktopTheme = wanted;
        DesktopRoot.ColumnDefinitions[0].Width = new GridLength(CustomTheme ? 0 : 60);
        SidebarShell.IsVisible = !CustomTheme;
        NotificationCompact.IsVisible = !CustomTheme;
        DynamicIslandShell.IsVisible = IslandEdgeTrigger.IsVisible = IslandEnabled && _desktopTheme != DesktopTheme.Windows11;
        DynamicIslandShell.Chamfered = _desktopTheme != DesktopTheme.MacOS;
        SetIslandCapsule(_desktopTheme == DesktopTheme.MacOS);
        UpdateSidebarInvertedCorners(GlassPanel.RoundedTheme);
        if (CustomTheme) BuildThemeChrome();
        else RestoreDrawersForVoltrix();
        _themeAnchor = null;
        ApplyResponsiveLayout();
        if (IslandPinned && IslandEnabled) GrowIslandFromPill();
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        PublishBlurRegions();
    }

    private void RemoveThemeChrome()
    {
        _themeTimer?.Stop();
        foreach (var panel in new[] { _themeBar, _themeDock })
            if (panel is not null) DesktopRoot.Children.Remove(panel);
        _themeBar = _themeDock = null;
        _themeLeft = _themeCentre = _themeRight = _themeDockItems = null;
        _themeClock = null;
        _themeSignature = "";
        _glassPanelsCache = null;
    }

    private static StackPanel Row(double spacing = 4) => new()
    {
        Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center,
    };

    private GlassPanel ThemeSurface(double height, double radius) => new()
    {
        Height = height, CornerRadius = new CornerRadius(radius), Chamfered = false, ZIndex = 2000000,
        Background = new SolidColorBrush(Color.Parse("#4419181F")), BorderBrush = new SolidColorBrush(Color.Parse("#33FFFFFF")),
        BorderThickness = new Thickness(1), Desktop = this, ExactCorners = true,
    };

    private void BuildThemeChrome()
    {
        var mac = _desktopTheme == DesktopTheme.MacOS;
        _themeBar = ThemeSurface(mac ? MenuBarHeight : TaskbarHeight, 0);
        _themeBar.VerticalAlignment = mac ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        _themeBar.HorizontalAlignment = HorizontalAlignment.Stretch;
        _themeLeft = Row();
        _themeCentre = Row(6);
        _themeRight = Row();
        _themeLeft.HorizontalAlignment = HorizontalAlignment.Left;
        _themeCentre.HorizontalAlignment = HorizontalAlignment.Center;
        _themeRight.HorizontalAlignment = HorizontalAlignment.Right;
        var grid = new Grid { Margin = new Thickness(10, 0) };
        grid.Children.Add(_themeLeft);
        grid.Children.Add(_themeCentre);
        grid.Children.Add(_themeRight);
        _themeBar.Child = grid;
        Grid.SetColumnSpan(_themeBar, 2);
        // The island floats over the menu bar, so the bar sits just beneath it.
        if (mac) _themeBar.ZIndex = 1000000;
        DesktopRoot.Children.Add(_themeBar);

        if (mac)
        {
            _themeDock = ThemeSurface(MacDockHeight, 24);
            _themeDock.HorizontalAlignment = HorizontalAlignment.Center;
            _themeDock.VerticalAlignment = VerticalAlignment.Bottom;
            _themeDock.Margin = new Thickness(0, 0, 0, 8);
            _themeDockItems = Row(6);
            _themeDockItems.Margin = new Thickness(12, 0);
            _themeDock.Child = _themeDockItems;
            Grid.SetColumnSpan(_themeDock, 2);
            DesktopRoot.Children.Add(_themeDock);
        }

        _glassPanelsCache = null;
        RefreshThemeChrome();
        _themeTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _themeTimer.Tick -= ThemeTick;
        _themeTimer.Tick += ThemeTick;
        _themeTimer.Start();
    }

    private void ThemeTick(object? sender, EventArgs e) => RefreshThemeChrome();

    private Button ThemeButton(object content, string tip, Action click, double width = double.NaN)
    {
        var button = new Button
        {
            Content = content, Width = width, MinHeight = 28, Padding = new Thickness(7, 2), Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(6), Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(button, tip);
        button.Click += (_, _) => { _themeAnchor = button; click(); };
        return button;
    }

    private static SvgIcon ThemeIcon(string source, double size = 18) => new()
    {
        Source = source, Width = size, Height = size, Foreground = Brushes.White,
        StretchMode = SvgStretchMode.RawViewBox, StrokeThicknessOverride = 1.8,
    };

    private Button QuickButton(string kind, string icon, string tip) =>
        ThemeButton(ThemeIcon("Assets/quick-settings/" + icon, 17), tip, () => _ = OpenQuickPanelAsync(kind));

    private static TextBlock Label(string text, double size = 12, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
    };

    /// <summary>The apps on the taskbar or dock: everything pinned, then whatever else is running.</summary>
    private List<DesktopApp> ThemeApps()
    {
        var pinned = _pinnedAppIds.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => _allApps.FirstOrDefault(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .OfType<DesktopApp>().ToList();
        pinned.AddRange(_allApps.Where(app => app.IsRunning && !pinned.Contains(app)));
        return pinned;
    }

    private void RefreshThemeChrome()
    {
        if (_themeBar is null || _themeLeft is null || _themeCentre is null || _themeRight is null) return;
        var now = DateTime.Now;
        var mac = _desktopTheme == DesktopTheme.MacOS;
        var time = SystemTime.FormatTime(now);
        if (_themeClock is not null) _themeClock.Text = mac ? $"{now:ddd d MMM}  {time}" : $"{time}\n{now:dd/MM/yyyy}";

        var apps = ThemeApps();
        var mode = ModeSystemManager.GetCurrentMode(DisplayIndex);
        // Rebuild only when something shown has changed, so hovering is not interrupted.
        var signature = string.Join("|", apps.Select(a => $"{a.Id}:{a.IsRunning}:{a.IsMinimized}:{a.Tasks.Any(t => t.IsActive)}"))
                        + $"/{_workspaceCurrent}/{_workspaceCount}/{mode.Id}/{WifiIcon.Source}/{BatteryIcon.Source}/" + string.Join(",", _trayItems.Select(t => t.Id));
        if (signature == _themeSignature) return;
        _themeSignature = signature;

        _themeLeft.Children.Clear();
        _themeCentre.Children.Clear();
        _themeRight.Children.Clear();

        // Modes: click to move to the next one.
        var modes = ModeSystemManager.AllModes;
        var modeContent = Row(6);
        modeContent.Children.Add(new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = new SolidColorBrush(mode.Color), VerticalAlignment = VerticalAlignment.Center });
        modeContent.Children.Add(Label(mode.Label, 12, FontWeight.SemiBold));
        var modeButton = ThemeButton(modeContent, "Switch mode", () =>
        {
            var next = modes[(modes.ToList().FindIndex(m => m.Id == mode.Id) + 1) % modes.Count];
            TriggerModeSwitchFromCli(next.Id);
        });

        // Workspaces: numbered, with + to add one.
        var spaces = Row(2);
        for (var i = 0; i < _workspaceCount; i++)
        {
            var index = i;
            var button = ThemeButton(Label((i + 1).ToString(), 12, i == _workspaceCurrent ? FontWeight.Bold : FontWeight.Normal),
                $"Workspace {i + 1}", () => SendWorkspaceRequest($"switch {index}"), 28);
            if (i == _workspaceCurrent) button.Background = new SolidColorBrush(Color.Parse("#40FFFFFF"));
            spaces.Children.Add(button);
        }
        spaces.Children.Add(ThemeButton(Label("+", 15), "Add workspace", () => SendWorkspaceRequest("add"), 28));

        var tray = Row(2);
        foreach (var item in _trayItems)
        {
            var trayButton = CreateTrayIconButton(item);
            // Its menu morphs back into this icon, not into the hidden sidebar.
            trayButton.AddHandler(PointerPressedEvent, (_, _) => _themeAnchor = trayButton, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            tray.Children.Add(trayButton);
        }

        _themeRight.Children.Add(tray);
        // Wi-Fi and battery mirror the live state the sidebar icons already track.
        _themeRight.Children.Add(ThemeButton(ThemeIcon(WifiIcon.Source, 17), "Wi-Fi", () => _ = OpenQuickPanelAsync("wifi")));
        _themeRight.Children.Add(QuickButton("bluetooth", "xoeris_bluetooth.svg", "Bluetooth"));
        _themeRight.Children.Add(QuickButton("audio", "xoeris_audio.svg", "Sound"));
        _themeRight.Children.Add(ThemeButton(ThemeIcon(BatteryIcon.Source, 19), "Battery", () => _ = OpenQuickPanelAsync("battery")));
        _themeRight.Children.Add(QuickButton("settings", "xoeris_settings.svg", "Quick settings"));
        _themeRight.Children.Add(ThemeButton(Label("⏻", 14), "Power", ShowPowerOverlay));
        _themeClock = Label("", mac ? 12 : 11);
        _themeRight.Children.Add(ThemeButton(_themeClock, "Notifications", () => SetNotificationPanelVisible(true)));

        // The start button: a plain four-square tile, or the Voltrix menu glyph. No third-party marks.
        var start = ThemeButton(mac ? Label("◆", 15) : StartGlyph(), "Apps", () => SetAppsDrawerVisible(!_drawerTargetVisible), mac ? 34 : 40);

        if (mac)
        {
            _themeLeft.Children.Add(start);
            _themeLeft.Children.Add(modeButton);
            _themeLeft.Children.Add(spaces);
            _themeDockItems!.Children.Clear();
            foreach (var app in apps) _themeDockItems.Children.Add(DockTile(app));
        }
        else
        {
            _themeLeft.Children.Add(modeButton);
            _themeCentre.Children.Add(start);
            _themeCentre.Children.Add(spaces);
            foreach (var app in apps) _themeCentre.Children.Add(TaskbarTile(app));
        }

        _themeClock.Text = mac ? $"{now:ddd d MMM}  {time}" : $"{time}\n{now:dd/MM/yyyy}";
        Dispatcher.UIThread.Post(() => { _overlayRegionSignature = ""; PublishOverlayRegions(); PublishBlurRegions(); }, DispatcherPriority.Background);
    }

    private static Control StartGlyph()
    {
        var grid = new Avalonia.Controls.Primitives.UniformGrid { Rows = 2, Columns = 2, Width = 18, Height = 18 };
        for (var i = 0; i < 4; i++)
            grid.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#4CC2FF")), Margin = new Thickness(1), CornerRadius = new CornerRadius(1.5) });
        return grid;
    }

    private static Control AppImage(DesktopApp app, double size) => app.Icon is not null
        ? new Image { Source = app.Icon, Width = size, Height = size, Stretch = Stretch.Uniform }
        : Label(app.Name.Length > 0 ? app.Name[..1] : "•", size * .6, FontWeight.Bold);

    /// <summary>Focus or restore a running app (or minimise the one in front); otherwise start it.</summary>
    private void ThemeActivate(DesktopApp app)
    {
        var active = app.Tasks.FirstOrDefault(task => task.IsActive);
        if (active is not null && app.Tasks.Count == 1) SendDockAction("minimize", active.FrameId);
        else if (app.Tasks.Count > 0)
        {
            var next = app.Tasks.FirstOrDefault(task => !task.IsActive) ?? app.Tasks[0];
            SendDockAction(next.IsMinimized || next.IsMinimizing ? "restore" : "activate", next.FrameId);
        }
        else Launch(app);
    }

    private static Border RunningMark(DesktopApp app, bool dot) => new()
    {
        Width = dot ? 4 : app.Tasks.Any(t => t.IsActive) ? 18 : 7, Height = dot ? 4 : 3, CornerRadius = new CornerRadius(2),
        Background = new SolidColorBrush(Color.Parse(dot ? "#DDFFFFFF" : app.Tasks.Any(t => t.IsActive) ? "#4CC2FF" : "#99FFFFFF")),
        Opacity = app.IsRunning ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Center,
    };

    private Control TaskbarTile(DesktopApp app)
    {
        var stack = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center };
        stack.Children.Add(AppImage(app, 28));
        stack.Children.Add(RunningMark(app, false));
        var button = ThemeButton(stack, app.Name, () => ThemeActivate(app), 44);
        button.Height = 44;
        if (app.Tasks.Any(t => t.IsActive)) button.Background = new SolidColorBrush(Color.Parse("#28FFFFFF"));
        return button;
    }

    private Control DockTile(DesktopApp app)
    {
        var icon = AppImage(app, 48);
        // Magnify toward the pointer; the transition gives the morph.
        icon.RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative);
        icon.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)");
        icon.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.TransformOperationsTransition
            {
                Property = Visual.RenderTransformProperty, Duration = TimeSpan.FromMilliseconds(180),
                Easing = new Avalonia.Animation.Easings.BackEaseOut(),
            },
        };
        var stack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(icon);
        stack.Children.Add(RunningMark(app, true));
        var button = ThemeButton(stack, app.Name, () => ThemeActivate(app), 58);
        button.Height = 70;
        button.Padding = new Thickness(0);
        button.PointerEntered += (_, _) => icon.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(-6px) scale(1.3)");
        button.PointerExited += (_, _) => icon.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("scale(1)");
        return button;
    }

    // ── macOS island ───────────────────────────────────────────────────────────
    // Measured frame by frame from a 30 fps recording of a macOS notch island (Notchy):
    //  - a solid black notch hanging from the top edge: flat top, only the bottom corners rounded,
    //    about 14 px when compact and up to 32 px when expanded;
    //  - it never slides in: it grows out of the notch and every resize is top-centred;
    //  - growing is a spring that peaks at ~0.33 s with 5–7 % overshoot (response ~0.49 s, damping ~0.67);
    //  - shrinking settles in ~0.45 s with no visible bounce;
    //  - the content fades in from a blur over ~0.2 s, starting once the shape is mostly there.

    private static readonly MorphOptions IslandGrowSpring = new()
    {
        OpenResponseSeconds = 0.49, OpenDampingRatio = 0.67, SqueezeIntensity = 0, StartOpacity = 1,
    };

    // MorphSize shrinks with response x0.82 and damping +0.06 (capped at 0.84): this gives ~0.55 s, 0.84.
    private static readonly MorphOptions IslandShrinkSpring = new()
    {
        OpenResponseSeconds = 0.67, OpenDampingRatio = 0.80, SqueezeIntensity = 0, StartOpacity = 1,
    };

    private const double IslandNotchWidth = 185, IslandNotchHeight = 32;
    private bool _islandNotch;
    private (IBrush? Background, Thickness Border, bool Gold, byte Tint)? _islandVoltrixLook;
    private DispatcherTimer? _islandRevealTimer;

    // The concave fillets that flare the notch into the top edge, as in the recording (~8 px).
    private const double IslandFilletRadius = 8;
    private Avalonia.Controls.Shapes.Path? _islandFilletLeft, _islandFilletRight;

    private Avalonia.Controls.Shapes.Path IslandFillet(bool left)
    {
        var r = IslandFilletRadius.ToString(System.Globalization.CultureInfo.InvariantCulture);
        // A square beside the notch's top corner with a quarter circle cut out of its lower outer corner.
        var data = left ? $"M0,0 H{r} V{r} A{r},{r} 0 0 0 0,0 Z" : $"M0,0 H{r} A{r},{r} 0 0 0 0,{r} Z";
        return new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(data), Fill = Brushes.Black, Width = IslandFilletRadius, Height = IslandFilletRadius,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false, ZIndex = DynamicIslandShell.ZIndex, RenderTransform = new TranslateTransform(),
        };
    }

    private void SetIslandFillets(bool on)
    {
        if (DynamicIslandShell.Parent is not Panel parent) return;
        foreach (var fillet in new[] { _islandFilletLeft, _islandFilletRight })
            if (fillet is not null) parent.Children.Remove(fillet);
        _islandFilletLeft = _islandFilletRight = null;
        if (!on) return;
        _islandFilletLeft = IslandFillet(true);
        _islandFilletRight = IslandFillet(false);
        foreach (var fillet in new[] { _islandFilletLeft, _islandFilletRight })
        {
            Grid.SetColumn(fillet, Grid.GetColumn(DynamicIslandShell));
            Grid.SetColumnSpan(fillet, Grid.GetColumnSpan(DynamicIslandShell));
            parent.Children.Add(fillet);
        }
        PlaceIslandFillets();
    }

    /// <summary>Keeps the fillets on the notch's top corners as it resizes, and hidden with it.</summary>
    private void PlaceIslandFillets()
    {
        if (_islandFilletLeft is null || _islandFilletRight is null) return;
        var width = double.IsNaN(DynamicIslandShell.Width) ? DynamicIslandShell.Bounds.Width : DynamicIslandShell.Width;
        var offset = width / 2 + IslandFilletRadius / 2;
        ((TranslateTransform)_islandFilletLeft.RenderTransform!).X = -offset;
        ((TranslateTransform)_islandFilletRight.RenderTransform!).X = offset;
        var shown = DynamicIslandShell.IsVisible && DynamicIslandShell.Opacity > 0;
        _islandFilletLeft.IsVisible = _islandFilletRight.IsVisible = shown;
        _islandFilletLeft.Margin = _islandFilletRight.Margin = new Thickness(0, DynamicIslandShell.Margin.Top, 0, 0);
    }

    /// <summary>The spring for a resize of the macOS island, picked by direction.</summary>
    private MorphOptions IslandSpring(double toWidth, double toHeight)
    {
        var w = double.IsNaN(DynamicIslandShell.Width) ? DynamicIslandShell.Bounds.Width : DynamicIslandShell.Width;
        var h = double.IsNaN(DynamicIslandShell.Height) ? DynamicIslandShell.Bounds.Height : DynamicIslandShell.Height;
        return toWidth * toHeight >= w * h ? IslandGrowSpring : IslandShrinkSpring;
    }

    /// <summary>Voltrix slides the island out of the top edge; the pinned macOS island is already there.</summary>
    private void OpenIslandMorph()
    {
        if (IslandPinned) { DynamicIslandShell.IsVisible = true; DynamicIslandShell.Opacity = 1; return; }
        MorphAnimator.MorphOpenFromEdge(DynamicIslandShell, MorphEdge.Top);
    }

    /// <summary>Shows the island at the size of the notch and springs it out to its resting size.</summary>
    private void GrowIslandFromPill()
    {
        MorphAnimator.Cancel(DynamicIslandShell);
        DynamicIslandShell.RenderTransform = null;
        DynamicIslandShell.IsVisible = true;
        DynamicIslandShell.Opacity = 1;
        DynamicIslandShell.Width = IslandNotchWidth;
        DynamicIslandShell.Height = IslandNotchHeight;
        UpdateIslandNotchCorners();
        var width = Math.Min(390.0, Math.Max(220, DesktopRoot.Bounds.Width - 32));
        MorphAnimator.MorphSize(DynamicIslandShell, width, 50.0, options: IslandGrowSpring, onComplete: () =>
        {
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            PublishBlurRegions();
        });
    }

    /// <summary>The solid black notch look in the macOS theme; the Voltrix glass island otherwise.</summary>
    private void SetIslandCapsule(bool on)
    {
        if (on == _islandNotch) return;
        _islandNotch = on;
        var island = DynamicIslandShell;
        island.ExactCorners = on;
        if (on)
        {
            _islandVoltrixLook ??= (island.Background, island.BorderThickness, island.GoldGradientBorder, island.BackdropTintOpacity);
            island.Background = Brushes.Black;
            island.BorderThickness = new Thickness(0);
            island.GoldGradientBorder = false;
            island.BackdropTintOpacity = 255;
            island.SizeChanged += IslandNotchSizeChanged;
            SetIslandFillets(true);
            UpdateIslandNotchCorners();
        }
        else
        {
            island.SizeChanged -= IslandNotchSizeChanged;
            SetIslandFillets(false);
            if (_islandVoltrixLook is { } look)
            {
                island.Background = look.Background;
                island.BorderThickness = look.Border;
                island.GoldGradientBorder = look.Gold;
                island.BackdropTintOpacity = look.Tint;
            }
            island.CornerRadius = new CornerRadius(0);
            DynamicIslandExpandedContent.Effect = null;
            island.InvalidateVisual();
        }
    }

    private void IslandNotchSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateIslandNotchCorners();

    /// <summary>Flat top against the screen edge; bottom corners grow with the height (14 px compact, 32 px max).</summary>
    private void UpdateIslandNotchCorners()
    {
        var height = double.IsNaN(DynamicIslandShell.Height) ? DynamicIslandShell.Bounds.Height : DynamicIslandShell.Height;
        var radius = Math.Clamp(height * 0.28, 10, 32);
        DynamicIslandShell.CornerRadius = new CornerRadius(0, 0, radius, radius);
        DynamicIslandShell.InvalidateVisual();
        PlaceIslandFillets();
    }

    /// <summary>The expanded content comes in from a blur once the notch has mostly grown.</summary>
    private void RevealIslandContent()
    {
        if (!_islandNotch) return;
        var content = DynamicIslandExpandedContent;
        var blur = new BlurEffect { Radius = 12 };
        content.Effect = blur;
        var start = DateTime.UtcNow;
        const double delay = 0.15, duration = 0.2;
        _islandRevealTimer?.Stop();
        _islandRevealTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            var t = Math.Clamp(((DateTime.UtcNow - start).TotalSeconds - delay) / duration, 0, 1);
            var eased = 1 - Math.Pow(1 - t, 3);
            blur.Radius = 12 * (1 - eased);
            if (t >= 1) { content.Effect = null; _islandRevealTimer?.Stop(); }
        });
        _islandRevealTimer.Start();
    }

    // ── Morph sources and edges ────────────────────────────────────────────────
    // The Voltrix overlays morph out of sidebar, dock and island controls. Those are hidden in the
    // other themes, so each overlay morphs out of (and back into) the bar button that opened it,
    // and the edge-anchored ones slide from the edge their bar sits on.

    /// <summary>The bar button (or tray icon) that opened the current overlay.</summary>
    private Control? _themeAnchor;

    /// <summary>The bar button that opened the overlay, or the bar itself once that button was rebuilt.</summary>
    private Control? ThemeAnchorOrNull()
    {
        if (!CustomTheme) return null;
        if (_themeAnchor is { IsVisible: true } anchor && anchor.IsAttachedToVisualTree() && anchor.Bounds.Width >= 2) return anchor;
        return _themeBar;
    }

    /// <summary>The control an overlay morphs from and to: <paramref name="voltrix"/> on the Voltrix desktop.</summary>
    private Control ThemeAnchor(Control voltrix) => ThemeAnchorOrNull() ?? voltrix;

    /// <summary>The screen edge of the theme's bar: bottom for the taskbar, top for the menu bar.</summary>
    private MorphEdge ThemeEdge(MorphEdge voltrix) => _desktopTheme switch
    {
        DesktopTheme.Windows11 => MorphEdge.Bottom,
        DesktopTheme.MacOS => MorphEdge.Top,
        _ => voltrix,
    };

    /// <summary>The Wi-Fi sign-in panel sits left of the quick panel in the other themes, so it slides out of it.</summary>
    private MorphEdge WiFiLoginEdge => CustomTheme ? MorphEdge.Right : MorphEdge.Left;

    /// <summary>Keep edge overlays clear of the theme's bars; called after every layout pass and theme switch.</summary>
    private void PlaceOverlaysForTheme()
    {
        var mac = _desktopTheme == DesktopTheme.MacOS;
        var win = _desktopTheme == DesktopTheme.Windows11;
        // Notifications open beside the clock: above the taskbar, or under the menu bar.
        NotificationPanel.VerticalAlignment = win ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        NotificationPanel.GoldGradientBorderVerticalMirror = !win;
        var gutter = NotificationPanel.Margin.Right;
        NotificationPanel.Margin = win ? new Thickness(0, 0, gutter, TaskbarHeight + 8)
            : mac ? new Thickness(0, MenuBarHeight + 8, gutter, 0)
            : new Thickness(0, 0, gutter, 0);
        // The side sliders keep their right edge; only the end that meets a bar moves in.
        var b = BrightnessPopup.Margin;
        if (mac && b.Top < MenuBarHeight + 8) BrightnessPopup.Margin = new Thickness(b.Left, b.Top + MenuBarHeight, b.Right, b.Bottom);
        var h = HardwarePopup.Margin;
        if (win && h.Bottom < TaskbarHeight + 8) HardwarePopup.Margin = new Thickness(h.Left, h.Top, h.Right, h.Bottom + TaskbarHeight);
        PlaceDrawersForTheme();
    }

    /// <summary>The apps drawers open above the taskbar, or under the menu bar next to the apps button.</summary>
    private void PlaceDrawersForTheme()
    {
        if (!CustomTheme) return;
        var mac = _desktopTheme == DesktopTheme.MacOS;
        foreach (var host in new Control[] { AppsDrawer, AdvancedDrawer })
        {
            host.VerticalAlignment = mac ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            host.Margin = mac ? new Thickness(0, MenuBarHeight + 8, 0, 0) : new Thickness(0, 0, 0, TaskbarHeight + 8);
        }
    }

    /// <summary>Puts the drawers back where the Voltrix desktop has them.</summary>
    private void RestoreDrawersForVoltrix()
    {
        foreach (var host in new Control[] { AppsDrawer, AdvancedDrawer })
        {
            host.VerticalAlignment = VerticalAlignment.Bottom;
            host.Margin = new Thickness(0, 0, 0, host == AdvancedDrawer ? 8 : 12);
        }
    }

    /// <summary>Quick panels open beside the bar of the current theme instead of beside the sidebar.</summary>
    private void PlaceQuickPanelForTheme()
    {
        if (!CustomTheme) return;
        var mac = _desktopTheme == DesktopTheme.MacOS;
        SystemQuickPanel.HorizontalAlignment = HorizontalAlignment.Right;
        SystemQuickPanel.VerticalAlignment = mac ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        SystemQuickPanel.Margin = mac ? new Thickness(0, MenuBarHeight + 8, 12, 0) : new Thickness(0, 0, 12, TaskbarHeight + 8);
        Grid.SetColumn(SystemQuickPanel, 0);
        Grid.SetColumnSpan(SystemQuickPanel, 2);
    }
}
