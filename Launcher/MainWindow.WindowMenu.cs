using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// App Window Titlebar Right-Click Context Menu (Minimize, Restore/Maximize, Fullscreen,
/// Move to Mode-System dropdown, Exit, End task) and shared Move-to-Mode-System dropdown
/// for all Dock context menus (Dock, MiniDock, FavDock).
/// </summary>
public partial class MainWindow
{
    private bool _windowMenuOpen;
    private int _windowMenuTransitionGeneration;
    private ulong _windowMenuFrameId;
    private string _windowMenuAppId = "";
    private int _windowMenuModeIndex;
    private double _windowMenuAnchorX;
    private double _windowMenuAnchorY;
    private DispatcherTimer? _windowMenuLeaveTimer;

    private static void SendDockActions(IEnumerable<string> lines)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var payload = string.Join('\n', lines.Where(l => !string.IsNullOrWhiteSpace(l)));
        if (string.IsNullOrEmpty(payload)) return;
        try
        {
            var path = System.IO.Path.Combine(directory, "dock-action");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, payload + "\n");
            File.Move(temporary, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void SendMoveWindowsToMode(IEnumerable<ulong> frameIds, int targetModeIndex)
    {
        var lines = frameIds.Distinct().Select(fid => $"move-mode\t{fid}\t{targetModeIndex}").ToList();
        if (lines.Count > 0)
            SendDockActions(lines);
    }

    private void ConsumeWindowMenuRequest()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var path = System.IO.Path.Combine(directory, $"window-menu-request-{DisplayIndex}");
        if (!File.Exists(path)) return;

        string text;
        try
        {
            text = File.ReadAllText(path).Trim();
            File.Delete(path);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        var parts = text.Split('\t');
        if (parts.Length < 6) return;
        if (!ulong.TryParse(parts[0], out var frameId)) return;
        if (!double.TryParse(parts[1], out var localX)) return;
        if (!double.TryParse(parts[2], out var localY)) return;
        var isMaximized = parts[3] == "1";
        var isFullscreen = parts[4] == "1";
        var modeIndex = int.TryParse(parts[5], out var parsedMode) ? parsedMode : ModeSystemManager.GetCurrentMode(DisplayIndex).Index;
        var appId = parts.Length > 6 ? parts[6] : "";
        var title = parts.Length > 7 ? parts[7] : "";
        var isPinned = parts.Length > 8 && parts[8] == "1";

        ShowWindowTitlebarMenu(frameId, localX, localY, isMaximized, isFullscreen, isPinned, modeIndex, appId, title);
    }

    private void ShowWindowTitlebarMenu(
        ulong frameId,
        double localX,
        double localY,
        bool isMaximized,
        bool isFullscreen,
        bool isPinned,
        int modeIndex,
        string appId,
        string title)
    {
        SetDockMenuVisible(false);
        _windowMenuFrameId = frameId;
        _windowMenuAppId = appId;
        _windowMenuModeIndex = modeIndex;
        _windowMenuAnchorX = localX;
        _windowMenuAnchorY = localY;

        var label = !string.IsNullOrWhiteSpace(title) ? title : !string.IsNullOrWhiteSpace(appId) ? appId : "Window";
        WindowMenuTitle.Text = label;
        WindowMenuMaximizeButton.Content = isMaximized ? "Restore" : "Maximize";
        WindowMenuFullscreenButton.Content = isFullscreen ? "Exit Fullscreen" : "Fullscreen";
        WindowMenuPinTopButton.Content = isPinned ? "Unpin from Top" : "Pin to Top";
        WindowMenuPinTopButton.Foreground = isPinned
            ? (Application.Current?.TryFindResource("AccentAFF", out var acc) == true && acc is IBrush accBrush
                ? accBrush
                : new SolidColorBrush(Color.Parse("#FFD600")))
            : new SolidColorBrush(Color.Parse("#F4F0FA"));
        WindowMenuMoveModeDropdown.IsVisible = false;
        WindowMenuMoveModeButton.Content = "Move to Mode-System ▸";

        PopulateMoveModeList(
            WindowMenuMoveModeList,
            [frameId],
            modeIndex,
            () => SetWindowMenuVisible(false));

        SetWindowMenuVisible(true);
        PositionWindowTitlebarMenu();
    }

    private void PositionWindowTitlebarMenu()
    {
        var viewport = DesktopRoot.Bounds.Size;
        if (viewport.Width <= 0 || viewport.Height <= 0) return;

        WindowTitlebarMenu.MaxHeight = Math.Max(1, viewport.Height - 16);
        WindowTitlebarMenu.MaxWidth = Math.Max(1, viewport.Width - 16);
        WindowTitlebarMenu.InvalidateMeasure();
        WindowTitlebarMenu.UpdateLayout();
        WindowTitlebarMenu.Measure(viewport);
        var menuSize = WindowTitlebarMenu.DesiredSize;
        if (menuSize.Width <= 0 || menuSize.Height <= 0)
            menuSize = WindowTitlebarMenu.Bounds.Size;

        var menuX = Math.Clamp(_windowMenuAnchorX, 8, Math.Max(8, viewport.Width - menuSize.Width - 8));
        var menuY = Math.Clamp(_windowMenuAnchorY, 8, Math.Max(8, viewport.Height - menuSize.Height - 8));
        Canvas.SetLeft(WindowTitlebarMenu, menuX);
        Canvas.SetTop(WindowTitlebarMenu, menuY);

        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
    }

    private void SetWindowMenuVisible(bool visible)
    {
        if (visible)
        {
            _windowMenuLeaveTimer?.Stop();
            var generation = ++_windowMenuTransitionGeneration;
            _windowMenuOpen = true;
            if (!WindowTitlebarMenu.IsVisible)
            {
                WindowTitlebarMenu.Opacity = 0;
                ((TranslateTransform)WindowTitlebarMenu.RenderTransform!).Y = 8;
            }
            WindowTitlebarMenu.IsVisible = true;
            DockMenuOverlay.IsHitTestVisible = true;
            WindowTitlebarMenu.Focus();
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _windowMenuTransitionGeneration || !_windowMenuOpen) return;
                WindowTitlebarMenu.Opacity = 1;
                ((TranslateTransform)WindowTitlebarMenu.RenderTransform!).Y = 0;
            }, DispatcherPriority.Render);
            return;
        }
        if (!_windowMenuOpen) return;
        _windowMenuLeaveTimer?.Stop();
        _windowMenuOpen = false;
        WindowMenuMoveModeDropdown.IsVisible = false;
        var closeGeneration = ++_windowMenuTransitionGeneration;
        if (!_dockMenuOpen)
            DockMenuOverlay.IsHitTestVisible = false;
        WindowTitlebarMenu.Opacity = 0;
        ((TranslateTransform)WindowTitlebarMenu.RenderTransform!).Y = 8;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        _ = FinishWindowMenuCloseAsync(closeGeneration);
    }

    private async Task FinishWindowMenuCloseAsync(int generation)
    {
        await Task.Delay(200);
        if (generation == _windowMenuTransitionGeneration && !_windowMenuOpen)
        {
            WindowTitlebarMenu.IsVisible = false;
            _overlayRegionSignature = "";
            PublishOverlayRegions();
            if (GlassPanel.RealtimeMode) PublishBlurRegions();
        }
    }

    private void WindowTitlebarMenu_PointerEntered(object? sender, PointerEventArgs e)
    {
        _windowMenuLeaveTimer?.Stop();
    }

    private void WindowTitlebarMenu_PointerExited(object? sender, PointerEventArgs e)
    {
        if (!_windowMenuOpen) return;
        _windowMenuLeaveTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        _windowMenuLeaveTimer.Stop();
        _windowMenuLeaveTimer.Tick -= WindowMenuLeaveTimer_Tick;
        _windowMenuLeaveTimer.Tick += WindowMenuLeaveTimer_Tick;
        _windowMenuLeaveTimer.Start();
    }

    private void WindowMenuLeaveTimer_Tick(object? sender, EventArgs e)
    {
        _windowMenuLeaveTimer?.Stop();
        if (!_windowMenuOpen || WindowTitlebarMenu.IsPointerOver) return;
        var origin = WindowTitlebarMenu.TranslatePoint(new Point(0, 0), DesktopRoot);
        var inArea = origin is not null && new Rect(origin.Value, WindowTitlebarMenu.Bounds.Size).Inflate(10).Contains(_lastPointerPosition);
        if (!inArea)
            SetWindowMenuVisible(false);
    }

    private void PopulateMoveModeList(StackPanel panel, ulong[] frameIds, int currentModeIndex, Action onAfterMove)
    {
        panel.Children.Clear();
        foreach (var mode in ModeSystemManager.Modes)
        {
            if (mode.Index == currentModeIndex) continue;
            var targetMode = mode;
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = new SolidColorBrush(targetMode.Color),
                VerticalAlignment = VerticalAlignment.Center
            });
            row.Children.Add(new TextBlock
            {
                Text = targetMode.Label,
                Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")),
                VerticalAlignment = VerticalAlignment.Center
            });
            var btn = new Button
            {
                Content = row,
                Classes = { "quick-panel-item" },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 6),
                BorderThickness = new Thickness(0)
            };
            btn.Click += (_, _) =>
            {
                SendMoveWindowsToMode(frameIds, targetMode.Index);
                onAfterMove();
            };
            panel.Children.Add(btn);
        }
    }

    private void WindowMenuMinimize_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        SetWindowMenuVisible(false);
        if (fid != 0) SendDockAction("minimize", fid);
    }

    private void WindowMenuMaximize_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        SetWindowMenuVisible(false);
        if (fid != 0) SendDockAction("maximize", fid);
    }

    private void WindowMenuFullscreen_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        SetWindowMenuVisible(false);
        if (fid != 0) SendDockAction("fullscreen", fid);
    }

    private void WindowMenuPinTop_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        SetWindowMenuVisible(false);
        if (fid != 0) SendDockAction("pin-top", fid);
    }

    private void WindowMenuMoveModeButton_Click(object? sender, RoutedEventArgs e)
    {
        var open = !WindowMenuMoveModeDropdown.IsVisible;
        WindowMenuMoveModeDropdown.IsVisible = open;
        WindowMenuMoveModeButton.Content = open ? "Move to Mode-System ▾" : "Move to Mode-System ▸";
        PositionWindowTitlebarMenu();
    }

    private void WindowMenuExit_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        SetWindowMenuVisible(false);
        if (fid != 0) SendDockAction("close", fid);
    }

    private async void WindowMenuEndTask_Click(object? sender, RoutedEventArgs e)
    {
        var fid = _windowMenuFrameId;
        var appId = _windowMenuAppId;
        SetWindowMenuVisible(false);
        if (fid == 0) return;
        await EndTaskForFramesAsync(new HashSet<ulong> { fid }, appId);
    }

    private void DockMoveModeButton_Click(object? sender, RoutedEventArgs e)
    {
        var open = !DockMoveModeDropdown.IsVisible;
        DockMoveModeDropdown.IsVisible = open;
        DockMoveModeButton.Content = open ? "Move to Mode-System ▾" : "Move to Mode-System ▸";
        RepositionOpenDockMenu();
    }

    private void RepositionOpenDockMenu()
    {
        if (!_dockMenuOpen || !DockUnpinMenu.IsVisible) return;
        var viewport = DesktopRoot.Bounds.Size;
        DockUnpinMenu.InvalidateMeasure();
        DockUnpinMenu.UpdateLayout();
        DockUnpinMenu.Measure(viewport);
        var size = DockUnpinMenu.DesiredSize;
        if (size.Width <= 0 || size.Height <= 0) size = DockUnpinMenu.Bounds.Size;
        var left = Canvas.GetLeft(DockUnpinMenu);
        var top = Canvas.GetTop(DockUnpinMenu);
        if (double.IsNaN(left)) left = 8;
        if (double.IsNaN(top)) top = 8;
        Canvas.SetLeft(DockUnpinMenu, Math.Clamp(left, 8, Math.Max(8, viewport.Width - size.Width - 8)));
        Canvas.SetTop(DockUnpinMenu, Math.Clamp(top, 8, Math.Max(8, viewport.Height - size.Height - 8)));
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        if (GlassPanel.RealtimeMode) PublishBlurRegions();
    }
}
