using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Voltrix.Filewave;

/// <summary>
/// Rubber-band / marquee rectangle selection on empty space inside <see cref="FilesList"/>.
/// </summary>
public partial class MainWindow
{
    private bool _rectSelecting;
    private bool _rectActive;
    private bool _rectAdditive;
    private Point _rectStart;
    private HashSet<FileEntry> _rectInitialSelection = [];

    private void SetupRectangleSelection()
    {
        FilesList.AddHandler(InputElement.PointerPressedEvent, FilesList_RectPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerMovedEvent, FilesList_RectMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerReleasedEvent, FilesList_RectRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => CancelRectangleSelection(), RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void FilesList_RectPress(object? sender, PointerPressedEventArgs e)
    {
        CancelRectangleSelection();
        if (_dragRunning || (_picker is not null && !_picker.Multiple)) return;
        if (!e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed) return;
        if (e.Source is Visual source)
        {
            if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null) return;
            if (source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null) return;
        }

        _rectSelecting = true;
        _rectActive = false;
        _rectStart = ClampToFilesList(e.GetPosition(FilesList));
        _rectAdditive = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        _rectInitialSelection = _rectAdditive
            ? FilesList.SelectedItems?.OfType<FileEntry>().ToHashSet() ?? []
            : [];
    }

    private void FilesList_RectMove(object? sender, PointerEventArgs e)
    {
        if (!_rectSelecting) return;
        if (_dragRunning || !e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed)
        {
            CancelRectangleSelection(e.Pointer);
            return;
        }

        var pos = ClampToFilesList(e.GetPosition(FilesList));
        if (!_rectActive)
        {
            var delta = pos - _rectStart;
            if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 5) return;
            _rectActive = true;
            e.Pointer.Capture(FilesList);
            SelectionRect.IsVisible = true;
        }

        var rect = new Rect(
            Math.Min(_rectStart.X, pos.X),
            Math.Min(_rectStart.Y, pos.Y),
            Math.Abs(pos.X - _rectStart.X),
            Math.Abs(pos.Y - _rectStart.Y));

        Canvas.SetLeft(SelectionRect, rect.X);
        Canvas.SetTop(SelectionRect, rect.Y);
        SelectionRect.Width = rect.Width;
        SelectionRect.Height = rect.Height;

        ApplyRectangleSelection(rect);
    }

    private void FilesList_RectRelease(object? sender, PointerReleasedEventArgs e)
    {
        if (!_rectSelecting) return;
        if (!_rectActive && !_rectAdditive && e.InitialPressMouseButton == MouseButton.Left)
            FilesList.SelectedItems?.Clear();
        CancelRectangleSelection(e.Pointer);
    }

    private void CancelRectangleSelection(IPointer? pointer = null)
    {
        if (!_rectSelecting && !_rectActive) return;
        _rectSelecting = false;
        _rectActive = false;
        _rectInitialSelection.Clear();
        SelectionRect.IsVisible = false;
        if (pointer is not null && ReferenceEquals(pointer.Captured, FilesList))
            pointer.Capture(null);
    }

    private Point ClampToFilesList(Point p) => new(
        Math.Clamp(p.X, 0, Math.Max(0, FilesList.Bounds.Width)),
        Math.Clamp(p.Y, 0, Math.Max(0, FilesList.Bounds.Height)));

    private void ApplyRectangleSelection(Rect rect)
    {
        if (FilesList.ItemsSource is not List<FileEntry> entries || FilesList.SelectedItems is not { } selected) return;

        var target = new HashSet<FileEntry>();
        if (_rectAdditive)
        {
            foreach (var entry in _rectInitialSelection)
                target.Add(entry);
        }

        foreach (var entry in entries)
        {
            if (FilesList.ContainerFromItem(entry) is not ListBoxItem container || !container.IsEffectivelyVisible)
                continue;
            var origin = container.TranslatePoint(default, FilesList);
            if (origin is null) continue;
            var itemRect = new Rect(origin.Value, container.Bounds.Size);
            if (rect.Intersects(itemRect))
                target.Add(entry);
        }

        var current = selected.OfType<FileEntry>().ToHashSet();
        foreach (var item in current)
        {
            if (!target.Contains(item))
                selected.Remove(item);
        }
        foreach (var item in target)
        {
            if (!current.Contains(item))
                selected.Add(item);
        }
    }
}
