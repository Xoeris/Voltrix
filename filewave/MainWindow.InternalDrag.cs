using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Voltrix.Filewave;

/// <summary>
/// Dragging files and folders to another folder inside Filewave. While the pointer stays in the window the drag is Filewave's own:
/// a label follows the pointer, the folder under it is highlighted (folders in the list, Places, tabs and the current folder), and
/// releasing moves the items there (copies with Ctrl, or when the folder is on another disk). This does not depend on the
/// compositor's Wayland drag-and-drop, which is what made drops inside Filewave unreliable. Only when the pointer leaves the window
/// does the drag become a real system drag, so files can still be dropped on other applications.
/// A folder released on the gap or the hint text in Places is pinned there, as before; released on a place it is moved into it.
/// </summary>
public partial class MainWindow
{
    private sealed class InternalDrag(PointerPressedEventArgs press, List<string> paths, string label)
    {
        public PointerPressedEventArgs Press { get; } = press;
        public List<string> Paths { get; } = paths;
        public string Label { get; } = label;
        public Border? Ghost { get; set; }
        public TextBlock? GhostText { get; set; }
    }

    private InternalDrag? _internalDrag;

    private void BeginInternalDrag(PointerPressedEventArgs press, PointerEventArgs e, List<string> paths, string label)
    {
        var text = new TextBlock { FontSize = 12, Foreground = Brushes.White, MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis, Text = label };
        var ghost = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E61A1A20")), BorderBrush = Voltrix.Shared.AccentTheme.Solid(), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 4), IsHitTestVisible = false, Child = text, Opacity = 0.95,
        };
        var drag = new InternalDrag(press, paths, label) { Ghost = ghost, GhostText = text };
        _internalDrag = drag;
        _dragRunning = true;
        OverlayLayer.GetOverlayLayer(this)?.Children.Add(ghost);
        e.Pointer.Capture(FilesList);   // moves and the release keep coming here, wherever in the window the pointer is
        SetStatus(paths.Count == 1 ? $"Dragging {label}" : $"Dragging {paths.Count} items");
        UpdateInternalDrag(e);
    }

    /// <summary>Ends the in-window drag: removes the label and the highlights and lets go of the pointer.</summary>
    private void EndInternalDrag()
    {
        var drag = _internalDrag;
        _internalDrag = null;   // first, so the capture-lost handler below sees nothing to cancel
        _dragRunning = false;
        if (drag is null) return;
        if (drag.Ghost is not null) OverlayLayer.GetOverlayLayer(this)?.Children.Remove(drag.Ghost);
        ClearHighlight();
        drag.Press.Pointer.Capture(null);
    }

    private void CancelInternalDrag()
    {
        if (_internalDrag is null) return;
        EndInternalDrag();
        SetStatus("Drag cancelled");
    }

    private Rect BoundsInWindow(Control control)
    {
        var origin = control.TranslatePoint(default, this);
        return origin is null ? default : new Rect(origin.Value, control.Bounds.Size);
    }

    /// <summary>The folder under <paramref name="position"/> (window coordinates) that a drop would go into, and its control.</summary>
    private (string Path, Control? Control)? DropTargetAt(Point position, List<string> sources)
    {
        foreach (var tab in _tabs)
            if (tab.Header.IsEffectivelyVisible && BoundsInWindow(tab.Header).Contains(position)) return (tab.Path, tab.Header);
        foreach (var (button, path) in _placeButtons)
            if (button.IsEffectivelyVisible && BoundsInWindow(button).Contains(position)) return (path, button);
        if (FilesList.IsEffectivelyVisible && BoundsInWindow(FilesList).Contains(position))
        {
            if ((this.InputHitTest(position) as Visual)?.FindAncestorOfType<ListBoxItem>() is { DataContext: FileEntry { IsDirectory: true } folder } item
                && !sources.Contains(folder.FullPath))
                return (folder.FullPath, item);
            return (_currentPath, null);   // the empty part of the list: the folder being shown
        }
        return null;
    }

    private bool InPlacesGap(Point position) =>
        _placesStack is not null && _placesStack.IsEffectivelyVisible && BoundsInWindow(_placesStack).Contains(position)
        && !_placeButtons.Keys.Any(button => button.IsEffectivelyVisible && BoundsInWindow(button).Contains(position));

    /// <summary>What releasing at <paramref name="position"/> would do: transfer into a folder, or pin folders in Places.</summary>
    private (DropPlan? Plan, int? PinIndex, Control? Control) ResolveInternalDrop(InternalDrag drag, Point position, KeyModifiers modifiers)
    {
        if (drag.Paths.Any(Directory.Exists) && InPlacesGap(position))
            return (null, InsertionIndexAt(position.Y - BoundsInWindow(_placesStack!).Y), null);
        if (DropTargetAt(position, drag.Paths) is not { } hit) return (null, null, null);
        return (PlanFor(drag.Paths, modifiers, hit.Path), null, hit.Control);
    }

    private void UpdateInternalDrag(PointerEventArgs e)
    {
        if (_internalDrag is not { } drag) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) { CancelInternalDrag(); return; }
        var position = e.GetPosition(this);
        if (!new Rect(Bounds.Size).Contains(position)) { SwitchToExternalDrag(); return; }   // left the window: a real drag for other apps

        if (drag.Ghost is not null)
        {
            Canvas.SetLeft(drag.Ghost, position.X + 14);
            Canvas.SetTop(drag.Ghost, position.Y + 14);
        }
        var (plan, pinIndex, control) = ResolveInternalDrop(drag, position, e.KeyModifiers);
        ClearMarker();
        ListDropOutline.IsVisible = false;
        if (pinIndex is { } index)
        {
            Highlight(null);
            ShowInsertMarker(index);
            drag.GhostText!.Text = $"{drag.Label}  ·  pin to Places";
            return;
        }
        if (plan is null)
        {
            Highlight(null);
            _tabHoverTimer.Stop();
            _tabHover = null;
            drag.GhostText!.Text = drag.Label;
            return;
        }
        if (control is null) ListDropOutline.IsVisible = plan.Target == _currentPath;
        Highlight(control);
        // Hovering another tab for a moment switches to it, so the drop can go anywhere inside.
        var hoveredTab = _tabs.FirstOrDefault(tab => ReferenceEquals(tab.Header, control));
        if (hoveredTab is not null && hoveredTab != _tab)
        {
            if (!ReferenceEquals(_tabHover, hoveredTab)) { _tabHover = hoveredTab; _tabHoverTimer.Stop(); _tabHoverTimer.Start(); }
        }
        else { _tabHoverTimer.Stop(); _tabHover = null; }
        var folderName = plan.Target == TrashFiles ? "Trash" : TabTitle(plan.Target);
        drag.GhostText!.Text = $"{drag.Label}  ·  {(plan.Move ? "move" : "copy")} to {folderName}";
    }

    private void FinishInternalDrag(PointerReleasedEventArgs e)
    {
        if (_internalDrag is not { } drag) return;
        var (plan, pinIndex, _) = ResolveInternalDrop(drag, e.GetPosition(this), e.KeyModifiers);
        EndInternalDrag();
        if (pinIndex is { } index) { PinPaths(drag.Paths.Where(Directory.Exists), index); return; }
        if (plan is null) { SetStatus("Nothing to do there"); return; }
        _ = TransferAsync(plan.Sources, plan.Target, plan.Move);
    }

    private void SwitchToExternalDrag()
    {
        if (_internalDrag is not { } drag) return;
        EndInternalDrag();
        _ = StartExternalDragAsync(drag.Press, drag.Paths, drag.Label);
    }
}
