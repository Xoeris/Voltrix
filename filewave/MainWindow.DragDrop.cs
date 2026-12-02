using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Voltrix.Filewave;

/// <summary>
/// Drag and drop: drag files out of the list (icon or details view, any tab, filtered or not) and drop them onto folders,
/// the file list, Places, other tabs or other Filewave windows. Folders dropped on Places are pinned there (never moved).
/// </summary>
public partial class MainWindow
{
    private static readonly DataFormat<string> PathsFormat = DataFormat.CreateStringApplicationFormat("voltrix.explorer.paths");
    private static readonly DataFormat<string> UriListFormat = DataFormat.CreateStringPlatformFormat("text/uri-list");

    private sealed record DropPlan(List<string> Sources, string Target, bool Move);

    private PointerPressedEventArgs? _dragPress;
    private Point _dragPressPoint;
    private FileEntry? _dragPressedEntry;
    private bool _dragHoldSelection;
    private bool _dragRunning;
    private Control? _dropHighlight;
    private readonly DispatcherTimer _tabHoverTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private TabState? _tabHover;
    private List<MountInfo>? _mountCache;
    private DateTime _mountCacheTime;

    private void SetupDragAndDrop()
    {
        // The list is both a drag source and a drop target. Handlers run on the tunnel route and also for handled
        // events, because ListBoxItem marks presses as handled while it updates the selection.
        FilesList.AddHandler(InputElement.PointerPressedEvent, FilesList_DragPress, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerMovedEvent, FilesList_DragMove, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerReleasedEvent, FilesList_DragRelease, RoutingStrategies.Tunnel, handledEventsToo: true);
        FilesList.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => { _dragPress = null; _dragHoldSelection = false; CancelInternalDrag(); }, RoutingStrategies.Tunnel, handledEventsToo: true);

        DragDrop.SetAllowDrop(FilesList, true);
        FilesList.AddHandler(DragDrop.DragOverEvent, FilesList_DragOver);
        FilesList.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearHighlight());
        FilesList.AddHandler(DragDrop.DropEvent, FilesList_Drop);

        _tabHoverTimer.Tick += (_, _) =>
        {
            _tabHoverTimer.Stop();
            if (_tabHover is { } tab && tab != _tab && _tabs.Contains(tab)) ActivateTab(tab);
        };
    }

    // ------------------------------------------------------------------ data transfer

    /// <summary>
    /// One item per path carrying the standard file format (Avalonia exports it as text/uri-list, which Qt, GTK, Chromium and
    /// XWayland targets accept). The first item also carries the plain path list and Filewave's own format.
    /// </summary>
    private async Task<DataTransfer> BuildTransferAsync(IReadOnlyList<string> paths)
    {
        var data = new DataTransfer();
        var first = true;
        foreach (var path in paths)
        {
            var item = new DataTransferItem();
            IStorageItem? stored = null;
            try
            {
                var uri = new Uri(path);
                stored = Directory.Exists(path) ? await StorageProvider.TryGetFolderFromPathAsync(uri) : await StorageProvider.TryGetFileFromPathAsync(uri);
            }
            catch (Exception ex) when (ex is UriFormatException or IOException or NotSupportedException or InvalidOperationException)
            {
                Diag.Log($"drag: no storage item for {path}: {ex.Message}");
            }
            if (stored is not null) item.SetFile(stored);
            else if (first) item.Set(UriListFormat, string.Concat(paths.Select(p => new Uri(p).AbsoluteUri + "\r\n")));
            if (first)
            {
                item.Set(PathsFormat, string.Join('\n', paths));
                item.SetText(string.Join('\n', paths));
                first = false;
            }
            data.Add(item);
        }
        return data;
    }

    private static List<string> ReadPaths(IDataTransfer? data)
    {
        var result = new List<string>();
        if (data is null) return result;
        void Add(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.TrimEnd('/');
            if (path.Length == 0) return;
            if ((File.Exists(path) || Directory.Exists(path)) && !result.Contains(path)) result.Add(path);
        }
        foreach (var item in data.Items)
        {
            try
            {
                if (item.TryGetRaw(PathsFormat) is string raw)
                {
                    var before = result.Count;
                    foreach (var line in raw.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Add(line);
                    if (result.Count > before) continue;
                }
                if (item.TryGetRaw(UriListFormat) is string uris)
                    foreach (var line in uris.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
                        if (!line.StartsWith('#') && Uri.TryCreate(line.Trim(), UriKind.Absolute, out var uri) && uri.IsFile) Add(uri.LocalPath);
                if (item.TryGetRaw(DataFormat.File) is IStorageItem stored) Add(stored.TryGetLocalPath());
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException) { }
        }
        return result;
    }

    // ------------------------------------------------------------------ drag source

    private void FilesList_DragPress(object? sender, PointerPressedEventArgs e)
    {
        _dragPress = null;
        _dragHoldSelection = false;
        if (_picker is not null || _dragRunning || !e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed) return;
        if (e.Source is not Visual source) return;
        if (source.FindAncestorOfType<TextBox>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: FileEntry entry } item) return;
        _dragPress = e;
        _dragPressPoint = e.GetPosition(FilesList);
        _dragPressedEntry = entry;

        // Pressing an already-selected item of a multi-selection must not collapse it:
        // dragging carries all selected items, and a plain click narrows selection on release.
        if (e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None && item.IsSelected && FilesList.SelectedItems?.Count > 1)
        {
            _dragHoldSelection = true;
            e.Handled = true;
            item.Focus();
        }
    }

    private void FilesList_DragMove(object? sender, PointerEventArgs e)
    {
        if (_internalDrag is not null) { UpdateInternalDrag(e); return; }
        if (_dragPress is not { } press || _dragRunning || _dragPressedEntry is null) return;
        if (!e.GetCurrentPoint(FilesList).Properties.IsLeftButtonPressed) { _dragPress = null; _dragHoldSelection = false; return; }
        var distance = e.GetPosition(FilesList) - _dragPressPoint;
        if (Math.Abs(distance.X) + Math.Abs(distance.Y) < 8) return;

        var selected = SelectedEntries();
        var dragged = selected.Any(entry => entry.FullPath == _dragPressedEntry.FullPath) ? selected : [_dragPressedEntry];
        var paths = dragged.Select(entry => entry.FullPath).ToList();
        _dragPress = null;
        _dragHoldSelection = false;
        BeginInternalDrag(press, e, paths, dragged.Count == 1 ? dragged[0].Name : $"{dragged.Count} items");
    }

    private void FilesList_DragRelease(object? sender, PointerReleasedEventArgs e)
    {
        var held = _dragHoldSelection;
        var pressed = _dragPressedEntry;
        _dragPress = null;
        _dragHoldSelection = false;
        if (_internalDrag is not null)
        {
            FinishInternalDrag(e);
            return;
        }
        if (held && pressed is not null && e.InitialPressMouseButton == MouseButton.Left)
        {
            var index = FilesList.Items.IndexOf(pressed);
            if (index >= 0)
            {
                FilesList.Selection.BeginBatchUpdate();
                try
                {
                    FilesList.Selection.Clear();
                    FilesList.Selection.Select(index);
                }
                finally
                {
                    FilesList.Selection.EndBatchUpdate();
                }
                if (FilesList.ContainerFromIndex(index) is ListBoxItem container) container.Focus();
            }
        }
    }

    /// <summary>A real system drag, for dropping on other applications and other windows (started when the pointer leaves Filewave).</summary>
    private async Task StartExternalDragAsync(PointerPressedEventArgs press, List<string> paths, string label)
    {
        _dragRunning = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            SetStatus(paths.Count == 1 ? $"Dragging {label}" : $"Dragging {paths.Count} items");
            Diag.Log($"drag start: {paths.Count} item(s), first={paths[0]}");
            // Wayland only knows copy and move, so file drags do not offer 'link' (that made some targets refuse the drop).
            var effect = await DragDrop.DoDragDropAsync(press, await BuildTransferAsync(paths), DragDropEffects.Move | DragDropEffects.Copy);
            Diag.Log($"drag end: effect={effect} after {started.ElapsedMilliseconds} ms");
            if (effect == DragDropEffects.None)
                SetStatus(started.ElapsedMilliseconds < 200
                    ? "The drag could not start (the compositor refused it) — see ~/.local/state/voltrix/filewave.log"
                    : "Nothing accepted the drop");
            else SetStatus(effect.HasFlag(DragDropEffects.Move) ? "Dropped (moved)" : "Dropped (copied)");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
            Diag.Log($"drag failed: {ex.GetType().Name}: {ex.Message}");
            SetStatus("Drag and drop is not available here: " + ex.Message);
        }
        finally
        {
            _dragRunning = false;
            ClearHighlight();
        }
    }

    // ------------------------------------------------------------------ planning a drop

    private List<MountInfo> Mounts()
    {
        if (_mountCache is null || DateTime.UtcNow - _mountCacheTime > TimeSpan.FromSeconds(3))
        {
            _mountCache = ReadMounts();
            _mountCacheTime = DateTime.UtcNow;
        }
        return _mountCache;
    }

    private bool SameMount(string a, string b)
    {
        string? MountOf(string path) => Mounts().Where(mount => IsSameOrInside(path, mount.MountPoint)).OrderByDescending(mount => mount.MountPoint.Length).FirstOrDefault()?.MountPoint;
        return MountOf(a) == MountOf(b);
    }

    /// <summary>Works out what dropping <paramref name="data"/> on the folder <paramref name="target"/> would do, or null if nothing.</summary>
    private DropPlan? PlanDrop(IDataTransfer data, KeyModifiers modifiers, string target)
    {
        if (_picker is not null || !Directory.Exists(target)) return null;
        return PlanFor(ReadPaths(data), modifiers, target);
    }

    private DropPlan? PlanFor(List<string> sources, KeyModifiers modifiers, string target)
    {
        if (_picker is not null || !Directory.Exists(target) || sources.Count == 0) return null;
        var toTrash = target == TrashFiles;
        // Move by default on the same file system, copy across file systems; Ctrl forces copy and Shift forces move.
        var move = modifiers.HasFlag(KeyModifiers.Control) ? false
            : modifiers.HasFlag(KeyModifiers.Shift) || toTrash || SameMount(sources[0], target);
        if (toTrash) move = true;
        var usable = sources.Where(source =>
        {
            if (source == target) return false;
            if (Directory.Exists(source) && IsSameOrInside(target, source)) return false;          // into itself
            if (move && Path.GetDirectoryName(source) == target) return false;                      // already there
            return true;
        }).ToList();
        return usable.Count == 0 ? null : new DropPlan(usable, target, move);
    }

    private static DragDropEffects EffectFor(DropPlan? plan, DragDropEffects allowed)
    {
        if (plan is null) return DragDropEffects.None;
        var wanted = plan.Move ? DragDropEffects.Move : DragDropEffects.Copy;
        if (allowed.HasFlag(wanted)) return wanted;
        return allowed.HasFlag(DragDropEffects.Copy) ? DragDropEffects.Copy : allowed.HasFlag(DragDropEffects.Move) ? DragDropEffects.Move : DragDropEffects.None;
    }

    // ------------------------------------------------------------------ highlight helpers

    private void Highlight(Control? control)
    {
        if (ReferenceEquals(control, _dropHighlight)) return;
        ClearHighlight();
        if (control is null) return;
        control.Classes.Add("drop-target");
        _dropHighlight = control;
    }

    private void ClearHighlight()
    {
        _dropHighlight?.Classes.Remove("drop-target");
        _dropHighlight = null;
        ClearMarker();
        ListDropOutline.IsVisible = false;
        _tabHoverTimer.Stop();
        _tabHover = null;
    }

    // ------------------------------------------------------------------ VoltArx drag-extraction

    private static readonly DataFormat<string> ArxExtractFormat = DataFormat.CreateStringApplicationFormat("voltrix.arx.extract");

    private sealed record ArxExtractPayload(string Archive, string BaseFolder, List<string> Entries);

    private static ArxExtractPayload? ReadArxExtract(IDataTransfer? data)
    {
        if (data is null) return null;
        foreach (var item in data.Items)
        {
            try
            {
                if (item.TryGetRaw(ArxExtractFormat) is not string json || string.IsNullOrWhiteSpace(json)) continue;
                var payload = System.Text.Json.JsonSerializer.Deserialize<ArxExtractPayload>(
                    json, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (payload is not null && !string.IsNullOrWhiteSpace(payload.Archive) && File.Exists(payload.Archive) && payload.Entries is { Count: > 0 })
                    return payload;
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.Text.Json.JsonException) { }
        }
        return null;
    }

    private bool CanExtractTo(string target) =>
        !string.IsNullOrWhiteSpace(target) && Directory.Exists(target) && !IsSameOrInside(target, TrashFiles);

    private async Task ExtractArxDropAsync(ArxExtractPayload payload, string target)
    {
        var archiveName = Path.GetFileName(payload.Archive);
        SetStatus(payload.Entries.Count == 1
            ? $"Extracting 1 item from {archiveName}…"
            : $"Extracting {payload.Entries.Count} items from {archiveName}…");
        try
        {
            var (ok, written, error) = await VoltrixApps.ExtractFromArxAsync(payload.Archive, payload.BaseFolder ?? "", payload.Entries, target);
            if (!ok)
            {
                SetStatus($"Extract failed: {error ?? "unknown error"}");
                return;
            }
            if (string.Equals(Path.GetFullPath(target).TrimEnd('/'), Path.GetFullPath(_currentPath).TrimEnd('/'), StringComparison.Ordinal))
                _ = LoadEntriesAsync();
            var folderName = Path.GetFileName(target.TrimEnd('/'));
            if (string.IsNullOrEmpty(folderName)) folderName = target;
            SetStatus($"Extracted {written} {(written == 1 ? "file" : "files")} to {folderName}");
        }
        catch (Exception ex)
        {
            SetStatus($"Extract failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ the file list as a drop target

    private (string Target, Control? Item) ListTarget(DragEventArgs e, List<string> sources)
    {
        if (e.Source is Visual visual && visual.FindAncestorOfType<ListBoxItem>() is { DataContext: FileEntry { IsDirectory: true } folder } item &&
            !sources.Contains(folder.FullPath))
            return (folder.FullPath, item);
        return (_currentPath, null);
    }

    private void FilesList_DragOver(object? sender, DragEventArgs e)
    {
        if (ReadArxExtract(e.DataTransfer) is not null)
        {
            var (arxTarget, arxItem) = ListTarget(e, []);
            if (!CanExtractTo(arxTarget)) { e.DragEffects = DragDropEffects.None; ClearHighlight(); return; }
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
            if (e.DragEffects == DragDropEffects.None) { ClearHighlight(); return; }
            if (arxItem is not null) { ListDropOutline.IsVisible = false; Highlight(arxItem); }
            else { Highlight(null); ListDropOutline.IsVisible = true; }
            e.Handled = true;
            return;
        }
        var sources = ReadPaths(e.DataTransfer);
        var (target, item) = ListTarget(e, sources);
        var plan = PlanDrop(e.DataTransfer, e.KeyModifiers, target);
        e.DragEffects = EffectFor(plan, e.DragEffects);
        if (plan is null) { ClearHighlight(); return; }
        if (item is not null) { ListDropOutline.IsVisible = false; Highlight(item); }
        else { Highlight(null); ListDropOutline.IsVisible = true; }
        e.Handled = true;
    }

    private void FilesList_Drop(object? sender, DragEventArgs e)
    {
        if (ReadArxExtract(e.DataTransfer) is { } arx)
        {
            var (arxTarget, _) = ListTarget(e, []);
            ClearHighlight();
            if (!CanExtractTo(arxTarget)) return;
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
            if (e.DragEffects == DragDropEffects.None) return;
            e.Handled = true;
            _ = ExtractArxDropAsync(arx, arxTarget);
            return;
        }
        var sources = ReadPaths(e.DataTransfer);
        var (target, _) = ListTarget(e, sources);
        var plan = PlanDrop(e.DataTransfer, e.KeyModifiers, target);
        ClearHighlight();
        if (plan is null) return;
        e.DragEffects = EffectFor(plan, e.DragEffects);
        e.Handled = true;
        _ = TransferAsync(plan.Sources, plan.Target, plan.Move);
    }

    // ------------------------------------------------------------------ Places, pinned folders and tabs

    /// <summary>Makes <paramref name="control"/> accept drops that are transferred into the folder returned by <paramref name="folder"/>.</summary>
    private void RegisterFolderDropTarget(Control control, Func<string> folder, Action? entered)
    {
        DragDrop.SetAllowDrop(control, true);
        control.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
            if (ReadArxExtract(e.DataTransfer) is not null)
            {
                var target = folder();
                if (!CanExtractTo(target)) { e.DragEffects = DragDropEffects.None; ClearHighlight(); return; }
                e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
                if (e.DragEffects == DragDropEffects.None) { ClearHighlight(); return; }
                Highlight(control);
                entered?.Invoke();
                e.Handled = true;
                return;
            }
            var plan = PlanDrop(e.DataTransfer, e.KeyModifiers, folder());
            e.DragEffects = EffectFor(plan, e.DragEffects);
            if (plan is null) { ClearHighlight(); return; }
            Highlight(control);
            entered?.Invoke();
            e.Handled = true;
        });
        control.AddHandler(DragDrop.DragLeaveEvent, (_, _) => { if (ReferenceEquals(_dropHighlight, control)) ClearHighlight(); });
        control.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
            if (ReadArxExtract(e.DataTransfer) is { } arx)
            {
                var target = folder();
                ClearHighlight();
                if (!CanExtractTo(target)) return;
                e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
                if (e.DragEffects == DragDropEffects.None) return;
                e.Handled = true;
                _ = ExtractArxDropAsync(arx, target);
                return;
            }
            var plan = PlanDrop(e.DataTransfer, e.KeyModifiers, folder());
            ClearHighlight();
            if (plan is null) return;
            e.DragEffects = EffectFor(plan, e.DragEffects);
            e.Handled = true;
            _ = TransferAsync(plan.Sources, plan.Target, plan.Move);
        });
    }

    private void RegisterTabDropTarget(TabState tab) =>
        RegisterFolderDropTarget(tab.Header, () => tab.Path, () =>
        {
            // Hovering a tab while dragging switches to it so the drop can go anywhere inside.
            if (tab == _tab || ReferenceEquals(_tabHover, tab)) return;
            _tabHover = tab;
            _tabHoverTimer.Stop();
            _tabHoverTimer.Start();
        });

    // ------------------------------------------------------------------ Places

    private static readonly DataFormat<string> PlaceFormat = DataFormat.CreateStringApplicationFormat("voltrix.explorer.place");

    private StackPanel? _placesStack;
    private List<string> _shownPlaces = [];
    private Button? _marker;
    private string? _markerClass;
    private PointerPressedEventArgs? _placePress;
    private Point _placePressPoint;
    private string? _placePressPath;

    private static List<string> DefaultPlaces()
    {
        var places = new List<string> { Home };
        foreach (var folder in new[] { "Desktop", "Documents", "Downloads", "Music", "Pictures", "Videos" })
        {
            var path = Path.Combine(Home, folder);
            if (Directory.Exists(path)) places.Add(path);
        }
        places.Add(TrashFiles);
        return places;
    }

    private List<string> CurrentPlaces() => _places ?? DefaultPlaces();

    private static Place DescribePlace(string path)
    {
        if (path == Home) return new Place("Home", path, "IconHome");
        if (path == TrashFiles) return new Place("Trash", path, "IconTrash");
        if (Path.GetDirectoryName(path) == Home)
        {
            var icon = Path.GetFileName(path) switch
            {
                "Desktop" => "IconDesktop", "Documents" => "IconDocument", "Downloads" => "IconDownload",
                "Music" => "IconMusic", "Pictures" => "IconImage", "Videos" => "IconVideo", _ => null
            };
            if (icon is not null) return new Place(Path.GetFileName(path), path, icon);
        }
        return new Place(TabTitle(path), path, "IconFolder");
    }

    private void BuildPlacesSection()
    {
        AddHeader("PLACES");
        _placesStack = new StackPanel { Spacing = 2 };
        _shownPlaces = [];
        foreach (var path in CurrentPlaces())
        {
            if (path != TrashFiles && !Directory.Exists(path)) continue;
            _shownPlaces.Add(path);
            AddPlace(DescribePlace(path), into: _placesStack, isPlace: true);
        }
        _placesStack.Children.Add(new TextBlock
        {
            Text = "Drag folders here to pin them. Right-click a place to unpin it.", FontSize = 10.5, TextWrapping = TextWrapping.Wrap,
            Foreground = (IBrush)Res("MutedBrush")!, Opacity = 0.7, Margin = new Thickness(10, 6, 8, 2)
        });

        var zone = new Border { Classes = { "pin-zone" }, Child = _placesStack, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent };
        var menu = new ContextMenu();
        var reset = new MenuItem { Header = "Reset Places to default" };
        reset.Click += (_, _) => ResetPlaces();
        menu.Items.Add(reset);
        zone.ContextMenu = menu;

        DragDrop.SetAllowDrop(zone, true);
        zone.AddHandler(DragDrop.DragOverEvent, PlacesDragOver);
        zone.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearHighlight());
        zone.AddHandler(DragDrop.DropEvent, PlacesDrop);
        SidebarPanel.Children.Add(zone);
    }

    private static string? ReadPlace(IDataTransfer? data)
    {
        if (data is null) return null;
        foreach (var item in data.Items)
        {
            try { if (item.TryGetRaw(PlaceFormat) is string path && path.Length > 0) return path; }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
        }
        return null;
    }

    /// <summary>Index in the full Places list where a drop at the pointer would insert.</summary>
    private int InsertionIndex(DragEventArgs e) =>
        _placesStack is null ? CurrentPlaces().Count : InsertionIndexAt(e.GetPosition(_placesStack).Y);

    /// <summary>Same, for a pointer <paramref name="y"/> pixels below the top of the Places list.</summary>
    private int InsertionIndexAt(double y)
    {
        var list = CurrentPlaces();
        if (_placesStack is null) return list.Count;
        var position = new Point(0, y);
        var buttons = _placesStack.Children.OfType<Button>().ToList();
        for (var i = 0; i < buttons.Count && i < _shownPlaces.Count; i++)
        {
            var bounds = buttons[i].Bounds;
            if (position.Y < bounds.Y + bounds.Height / 2)
            {
                var at = list.IndexOf(_shownPlaces[i]);
                return at < 0 ? list.Count : at;
            }
        }
        return list.Count;
    }

    private void ShowInsertMarker(int listIndex)
    {
        ClearMarker();
        if (_placesStack is null) return;
        var buttons = _placesStack.Children.OfType<Button>().ToList();
        if (buttons.Count == 0) return;
        var list = CurrentPlaces();
        var before = listIndex < list.Count ? _shownPlaces.IndexOf(list[listIndex]) : -1;
        if (before >= 0 && before < buttons.Count) { _marker = buttons[before]; _markerClass = "drop-before"; }
        else { _marker = buttons[Math.Min(buttons.Count, _shownPlaces.Count) - 1]; _markerClass = "drop-after"; }
        _marker.Classes.Add(_markerClass);
    }

    private void ClearMarker()
    {
        if (_marker is not null && _markerClass is not null) _marker.Classes.Remove(_markerClass);
        _marker = null;
        _markerClass = null;
    }

    private Button? PlaceButtonUnder(DragEventArgs e)
    {
        for (var visual = e.Source as Visual; visual is not null; visual = visual.GetVisualParent())
            if (visual is Button { Tag: string } button && _placeButtons.ContainsKey(button)) return button;
        return null;
    }

    private static DragDropEffects Pick(DragDropEffects allowed, params DragDropEffects[] preferred)
    {
        foreach (var effect in preferred) if (allowed.HasFlag(effect)) return effect;
        return DragDropEffects.None;
    }

    // Rules: a dragged place reorders; folders dropped on Places are PINNED at the pointer and never moved or trashed;
    // only plain files are transferred, into the place under the pointer.
    private void PlacesDragOver(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_picker is not null) { e.DragEffects = DragDropEffects.None; return; }
        if (ReadPlace(e.DataTransfer) is not null)
        {
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Move, DragDropEffects.Copy);
            if (e.DragEffects == DragDropEffects.None) { ClearHighlight(); return; }
            Highlight(null);
            ShowInsertMarker(InsertionIndex(e));
            return;
        }
        if (ReadArxExtract(e.DataTransfer) is not null)
        {
            var arxButton = PlaceButtonUnder(e);
            if (arxButton is null || !CanExtractTo((string)arxButton.Tag!)) { e.DragEffects = DragDropEffects.None; ClearHighlight(); return; }
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
            if (e.DragEffects == DragDropEffects.None) { ClearHighlight(); return; }
            ClearMarker();
            Highlight(arxButton);
            return;
        }
        var sources = ReadPaths(e.DataTransfer);
        if (sources.Count == 0) { e.DragEffects = DragDropEffects.None; ClearHighlight(); return; }
        if (sources.Any(Directory.Exists))
        {
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Link, DragDropEffects.Copy, DragDropEffects.Move);
            if (e.DragEffects == DragDropEffects.None) { ClearHighlight(); return; }
            Highlight(null);
            ShowInsertMarker(InsertionIndex(e));
            return;
        }
        var button = PlaceButtonUnder(e);
        var plan = button is null ? null : PlanDrop(e.DataTransfer, e.KeyModifiers, (string)button.Tag!);
        e.DragEffects = EffectFor(plan, e.DragEffects);
        if (plan is null) { ClearHighlight(); return; }
        ClearMarker();
        Highlight(button);
    }

    private void PlacesDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;
        if (_picker is not null) return;
        var index = InsertionIndex(e);
        var button = PlaceButtonUnder(e);
        if (ReadArxExtract(e.DataTransfer) is { } arx)
        {
            ClearHighlight();
            if (button is null || !CanExtractTo((string)button.Tag!)) return;
            e.DragEffects = Pick(e.DragEffects, DragDropEffects.Copy);
            if (e.DragEffects == DragDropEffects.None) return;
            _ = ExtractArxDropAsync(arx, (string)button.Tag!);
            return;
        }
        var sources = ReadPaths(e.DataTransfer);
        var place = ReadPlace(e.DataTransfer);
        var plan = button is null || sources.Any(Directory.Exists) ? null : PlanDrop(e.DataTransfer, e.KeyModifiers, (string)button.Tag!);
        ClearHighlight();
        if (place is not null) { MovePlace(place, index); return; }
        if (sources.Any(Directory.Exists)) { PinPaths(sources.Where(Directory.Exists), index); return; }
        if (plan is null) return;
        e.DragEffects = EffectFor(plan, e.DragEffects);
        _ = TransferAsync(plan.Sources, plan.Target, plan.Move);
    }

    /// <summary>Lets a place be dragged to a new position in the Places list.</summary>
    private void EnablePlaceReordering(Button button, string path)
    {
        button.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
        {
            _placePress = e.GetCurrentPoint(button).Properties.IsLeftButtonPressed ? e : null;
            _placePressPath = path;
            _placePressPoint = e.GetPosition(this);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.AddHandler(InputElement.PointerReleasedEvent, (_, _) => _placePress = null, RoutingStrategies.Tunnel, handledEventsToo: true);
        button.AddHandler(InputElement.PointerMovedEvent, async (_, e) =>
        {
            if (_picker is not null || _placePress is not { } press || _dragRunning || _placePressPath is null) return;
            if (!e.GetCurrentPoint(button).Properties.IsLeftButtonPressed) { _placePress = null; return; }
            var distance = e.GetPosition(this) - _placePressPoint;
            if (Math.Abs(distance.X) + Math.Abs(distance.Y) < 8) return;
            _placePress = null;
            _dragRunning = true;
            try
            {
                var item = new DataTransferItem();
                item.Set(PlaceFormat, _placePressPath);
                var data = new DataTransfer();
                data.Add(item);
                await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            finally { _dragRunning = false; ClearHighlight(); }
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    private void SetPlaces(List<string> places, string status)
    {
        _places = places;
        SavePreferences();
        BuildSidebar();
        SetStatus(status);
    }

    private void PinPaths(IEnumerable<string> paths, int? index = null)
    {
        var list = CurrentPlaces().ToList();
        var at = Math.Min(index ?? list.Count, list.Count);
        var added = 0;
        foreach (var path in paths.Where(Directory.Exists).Select(path => Path.GetFullPath(path).TrimEnd('/')).Where(path => path.Length > 0).Distinct())
        {
            var existing = list.IndexOf(path);
            if (existing >= 0)
            {
                if (index is null) continue;
                list.RemoveAt(existing);
                if (existing < at) at--;
            }
            else added++;
            list.Insert(at++, path);
        }
        if (index is null && added == 0) { SetStatus("Already in Places"); return; }
        SetPlaces(list, added == 0 ? "Moved in Places" : added == 1 ? "Pinned to Places" : $"Pinned {added} folders to Places");
    }

    private void MovePlace(string path, int index)
    {
        var list = CurrentPlaces().ToList();
        var from = list.IndexOf(path);
        if (from < 0) return;
        list.RemoveAt(from);
        if (from < index) index--;
        list.Insert(Math.Clamp(index, 0, list.Count), path);
        if (list.SequenceEqual(CurrentPlaces())) return;
        SetPlaces(list, "Places reordered");
    }

    private void PinSelectedFolders() => PinPaths(SelectedEntries().Where(entry => entry.IsDirectory).Select(entry => entry.FullPath));

    private void UnpinPlace(string path)
    {
        var list = CurrentPlaces().ToList();
        if (!list.Remove(path)) return;
        SetPlaces(list, "Removed from Places");
    }

    private void ResetPlaces()
    {
        _places = null;
        SavePreferences();
        BuildSidebar();
        SetStatus("Places reset to default");
    }
}
