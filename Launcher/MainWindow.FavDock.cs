using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace VoltDsk;

/// <summary>
/// FavDock: a second, small dock on the right side of the Dock for favourite apps. Unlike the MiniDock it is not fixed: apps are added and removed
/// from the right-click menus (the Dock's menu and the App Drawer's menu) and the list is saved in fav-dock.json next to the Dock's pins. It is at
/// least as wide as four icons and grows with more. It has its own hover strip at the bottom edge, over the place where it appears (centred between
/// the Dock and the right edge), so the Dock's and the MiniDock's areas never open it. Running state is shared with the Dock because it uses the
/// same app objects.
/// </summary>
public partial class MainWindow
{
    private readonly List<string> _favAppIds = [];
    private bool _favDockTargetVisible, _favDockTimersWired, _favDockLoaded;
    private readonly DispatcherTimer _favDockLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _favDockHideTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };

    private string FavDockPath => ModeConfigFile("fav-dock.json");

    private bool IsFav(string id)
    {
        if (!_favDockLoaded) LoadFavDock();   // the Dock asks before the FavDock has ever been drawn
        return _favAppIds.Contains(id, StringComparer.OrdinalIgnoreCase);
    }

    private void LoadFavDock()
    {
        _favDockLoaded = true;
        try
        {
            if (!File.Exists(FavDockPath)) return;
            foreach (var id in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FavDockPath)) ?? [])
                if (!string.IsNullOrWhiteSpace(id) && !IsFav(id)) _favAppIds.Add(id);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SaveFavDock()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FavDockPath)!);
            File.WriteAllText(FavDockPath, JsonSerializer.Serialize(_favAppIds));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void RefreshFavDockApps()
    {
        WireFavDockTimers();
        if (!_favDockLoaded) LoadFavDock();
        var apps = _favAppIds
            .Select(id => _allApps.FirstOrDefault(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            .Where(app => app is not null).Cast<DesktopApp>().ToList();
        SetFavDockApps(apps);
        FavDockHint.IsVisible = false;
        ToolTip.SetTip(FavDock, apps.Count == 0 ? "Right-click an app, then Add to FavDock" : null);
        UpdateFavDockLayout();
    }

    private void PinToFavDock(string id)
    {
        if (!_allApps.Any(app => app.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) || IsFav(id)) return;
        _favAppIds.Add(id);
        SaveFavDock();
        UpdateDockApps();   // the app leaves the Dock; this also refreshes the FavDock
    }

    private void UnpinFromFavDock(string id)
    {
        if (_favAppIds.RemoveAll(candidate => candidate.Equals(id, StringComparison.OrdinalIgnoreCase)) == 0) return;
        SaveFavDock();
        UpdateDockApps();   // the app returns to the Dock; this also refreshes the FavDock
    }

    private void ToggleFavDock(string id)
    {
        if (IsFav(id)) UnpinFromFavDock(id); else PinToFavDock(id);
    }

    private void WireFavDockTimers()
    {
        if (_favDockTimersWired) return;
        _favDockTimersWired = true;
        _favDockLeaveTimer.Tick += (_, _) =>
        {
            _favDockLeaveTimer.Stop();
            if (_favDockTargetVisible && !_elevatorPickerOpen && !IsPointerInFavDockKeepAlive(_lastPointerPosition)) SetFavDockVisible(false);
        };
        _favDockHideTimer.Tick += (_, _) =>
        {
            _favDockHideTimer.Stop();
            if (!_favDockTargetVisible) { FavDockSurface.IsVisible = false; _overlayRegionSignature = ""; PublishOverlayRegions(); }
        };
    }

    /// <summary>Centred in the free space between the Dock's right edge and the screen's right edge; measured from the sidebar's edge like the MiniDock.</summary>
    private void UpdateFavDockLayout()
    {
        var rail = DesktopRoot.ColumnDefinitions[0].Width.Value;
        var area = DesktopRoot.Bounds.Width - rail;
        if (area <= 0) return;
        var width = FavDock.Width;
        FavDockSurface.Width = width;
        var dockLeft = (area - DockPanel.Width) / 2;
        var dockRight = dockLeft + DockPanel.Width;
        var left = dockRight + Math.Max(8, (area - dockRight - width) / 2);
        FavDockSurface.Margin = new Thickness(Math.Min(left, Math.Max(8, area - width - 8)), 0, 0, 0);
    }

    /// <summary>The FavDock's own bottom-edge hover strip: only over the place where it appears.</summary>
    private Rect GetFavDockActivationArea()
    {
        var edge = GetEdgeActivationArea(top: false);
        if (edge == default) return default;
        var x = DesktopRoot.ColumnDefinitions[0].Width.Value + FavDockSurface.Margin.Left;
        return new Rect(x, edge.Y, FavDockSurface.Width, edge.Height);
    }

    private bool IsPointerInFavDockKeepAlive(Point point)
    {
        var strip = GetFavDockActivationArea();
        if (strip != default && point.X >= strip.X && point.X < strip.Right && point.Y >= strip.Y && point.Y <= strip.Bottom) return true;
        if (!FavDockSurface.IsVisible) return false;
        var origin = FavDock.TranslatePoint(new Point(0, 0), DesktopRoot);
        return origin is { } o && new Rect(o, FavDock.Bounds.Size).Inflate(6).Contains(point);
    }

    private void SetFavDockVisible(bool visible)
    {
        if (visible && CustomTheme) return;
        _favDockLeaveTimer.Stop();
        if (_favDockTargetVisible == visible) return;
        _favDockTargetVisible = visible;
        if (visible)
        {
            _favDockHideTimer.Stop();
            UpdateFavDockLayout();
            FavDockSurface.IsVisible = true;
            XIME.Animation.MorphAnimator.MorphOpenFromEdge(FavDock, XIME.Animation.MorphEdge.Bottom);
        }
        else
        {
            _favDockHideTimer.Stop();
            XIME.Animation.MorphAnimator.MorphCloseToEdge(FavDock, XIME.Animation.MorphEdge.Bottom, () =>
            {
                if (!_favDockTargetVisible)
                {
                    FavDockSurface.IsVisible = false;
                    _overlayRegionSignature = "";
                    PublishOverlayRegions();
                }
            });
        }
        _overlayRegionSignature = "";
        PublishOverlayRegions();
    }

    private void FavDock_PointerEntered(object? sender, PointerEventArgs e) => _favDockLeaveTimer.Stop();

    private void FavDock_PointerExited(object? sender, PointerEventArgs e)
    {
        if (_favDockTargetVisible && !_favDockLeaveTimer.IsEnabled) _favDockLeaveTimer.Start();
    }

    private void UpdateFavDockHover(Point point)
    {
        if (_drawerTargetVisible || AppsDrawer.IsVisible) { if (_favDockTargetVisible) SetFavDockVisible(false); return; }
        if (DockUnpinMenu.IsVisible && IsFavMenuOpenFromFavDock()) { _favDockLeaveTimer.Stop(); return; }   // its right-click menu is open: stay
        if (IsPointerInFavDockKeepAlive(point))
        {
            _favDockLeaveTimer.Stop();
            SetFavDockVisible(true);
        }
        else if (_favDockTargetVisible && !_favDockLeaveTimer.IsEnabled)
            _favDockLeaveTimer.Start();
    }

    private bool _favMenuFromFavDock;
    private bool IsFavMenuOpenFromFavDock() => _favMenuFromFavDock;

    /// <summary>Right-click on a FavDock icon shows the Dock's own menu (open another window, pin to the Dock, close ...) with "Remove from FavDock".</summary>
    private void FavDock_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DockButtonOf(e.Source) is not { DataContext: DesktopApp app } button) return;
        if (!e.GetCurrentPoint(button).Properties.IsRightButtonPressed) return;
        ShowDockMenu(app, button);
        _favMenuFromFavDock = true;
        e.Handled = true;
    }

    private string? _favDragId;
    private Button? _favDragButton;
    private Point _favDragStart;
    private bool _favDragging, _suppressNextFavClick;

    private void ResetFavDrag()
    {
        if (_favDragButton is not null) { _favDragButton.RenderTransform = null; _favDragButton.ZIndex = 0; }
        _favDragId = null;
        _favDragButton = null;
        _favDragging = false;
    }

    /// <summary>Left press on a FavDock icon arms a reorder drag. Tunnel handler: the Button marks left press as handled.</summary>
    private void FavDock_DragPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DockButtonOf(e.Source) is not { DataContext: DesktopApp app } button) return;
        if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) return;
        ResetFavDrag();
        _favDragId = app.Id;
        _favDragButton = button;
        _favDragStart = e.GetPosition(FavDockAppsList);
        e.Pointer.Capture(button);
    }

    private void FavDock_DragMoved(object? sender, PointerEventArgs e)
    {
        if (_favDragId is null || _favDragButton is null || !ReferenceEquals(DockButtonOf(e.Source), _favDragButton)) return;
        if (!e.GetCurrentPoint(_favDragButton).Properties.IsLeftButtonPressed) return;
        var delta = e.GetPosition(FavDockAppsList) - _favDragStart;
        if (!_favDragging && Math.Abs(delta.X) + Math.Abs(delta.Y) < 10) return;
        _favDragging = true;
        _favDragButton.ZIndex = 10;
        _favDragButton.RenderTransform = new TranslateTransform(delta.X, -5);
        e.Handled = true;
    }

    /// <summary>Drops the dragged icon before the first icon whose centre is at or right of the pointer, like the Dock's reorder.</summary>
    private void FavDock_DragReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_favDragId is null || !ReferenceEquals(DockButtonOf(e.Source), _favDragButton)) return;
        var draggedId = _favDragId;
        var dragged = _favDragging;
        var pressedButton = _favDragButton;
        ResetFavDrag();
        if (!dragged)
        {
            // A plain click: drop our capture after the button raises Click, so launching still works.
            var pointer = e.Pointer;
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(pointer.Captured, pressedButton)) pointer.Capture(null); }, DispatcherPriority.Input);
            return;
        }
        e.Pointer.Capture(null);
        _suppressNextFavClick = true;
        Dispatcher.UIThread.Post(() => _suppressNextFavClick = false, DispatcherPriority.Background);
        var pointerX = e.GetPosition(FavDockAppsList).X;
        var target = FavDockAppsList.GetVisualDescendants().OfType<Button>()
            .Where(button => button.DataContext is DesktopApp { IsElevator: false } app && !app.Id.Equals(draggedId, StringComparison.OrdinalIgnoreCase))
            .Select(button => (Id: ((DesktopApp)button.DataContext!).Id, Center: button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), FavDockAppsList)?.X ?? double.MaxValue))
            .OrderBy(item => item.Center)
            .FirstOrDefault(item => item.Center >= pointerX);
        var oldIndex = _favAppIds.FindIndex(id => id.Equals(draggedId, StringComparison.OrdinalIgnoreCase));
        if (oldIndex >= 0)
        {
            _favAppIds.RemoveAt(oldIndex);
            var targetIndex = target.Id is null ? _favAppIds.Count : _favAppIds.FindIndex(id => id.Equals(target.Id, StringComparison.OrdinalIgnoreCase));
            if (targetIndex < 0) targetIndex = _favAppIds.Count;
            _favAppIds.Insert(Math.Clamp(targetIndex, 0, _favAppIds.Count), draggedId);
            SaveFavDock();
            RefreshFavDockApps();
        }
        e.Handled = true;
    }

    private void FavDockApp_Click(object? sender, RoutedEventArgs e)
    {
        // Same behaviour as a pinned app in the Dock: launch when closed, toggle when one window, cycle when several.
        if (_suppressNextFavClick || sender is not Button { DataContext: DesktopApp app } button) return;
        RecordAppIconOrigin(button, app);
        var tasks = _dockWindows.Where(window => MatchesApp(app, window.AppId)).OrderBy(window => window.FrameId).ToList();
        if (tasks.Count == 0) { Launch(app); SetFavDockVisible(false); return; }
        if (tasks.Count == 1) { SendDockAction("toggle", tasks[0].FrameId); return; }
        var recentCycle = _dockCycleAppId == app.Id && Environment.TickCount64 - _dockCycleLastClick < 1000;
        var activeIndex = recentCycle ? tasks.FindIndex(window => window.FrameId == _dockCycleFrameId) : tasks.FindIndex(window => window.IsActive);
        var next = activeIndex >= 0 ? tasks[(activeIndex + 1) % tasks.Count] : tasks.FirstOrDefault(window => !window.IsMinimized && !window.IsMinimizing) ?? tasks[0];
        _dockCycleAppId = app.Id;
        _dockCycleFrameId = next.FrameId;
        _dockCycleLastClick = Environment.TickCount64;
        SendDockAction(next.IsMinimized || next.IsMinimizing ? "restore" : "activate", next.FrameId);
    }

    private void DockFavButton_Click(object? sender, RoutedEventArgs e)
    {
        SetDockMenuVisible(false);
        if (_dockMenuAppId is { } id) ToggleFavDock(id);
        _dockMenuAppId = null;
        _favMenuFromFavDock = false;
    }
}
