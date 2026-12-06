using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using VoltArx.Services;

namespace VoltArx.Views.Viewers;

/// <summary>
/// Archive browser for zip / jar / apk, tar / tar.gz and ISO 9660 images: browse folders, filter by name, sort by any column,
/// extract everything or a selection (to a chosen folder or straight next to the archive), drag files out to any other
/// application, and open a file straight from the archive.
/// </summary>
public sealed class ArchiveViewerView : UserControl
{
    private sealed record Row(string Name, bool IsFolder, string FullName, string Size, string Packed, string Type, string Modified, string Crc32,
        long SizeBytes = 0, long PackedBytes = 0, DateTime ModifiedAt = default);

    private static readonly string[] Columns = { "Name", "Size", "Packed", "Type", "Modified", "CRC32" };
    private const string ColumnWidths = "*,90,90,90,150,90";
    private static readonly DataFormat<string> UriListFormat = DataFormat.CreateStringPlatformFormat("text/uri-list");
    private static readonly DataFormat<string> ArxExtractFormat = DataFormat.CreateStringApplicationFormat("voltrix.arx.extract");

    private readonly string _path;
    private readonly bool _isIso;
    private readonly Action<string> _openFile;
    private List<ArchiveEntryModel> _all = new();
    private string _current = "";                    // virtual folder, "" or "a/b/"

    private readonly ListBox _list = new() { SelectionMode = SelectionMode.Multiple, Background = Brushes.Transparent, BorderThickness = new Thickness(0) };
    private readonly WrapPanel _crumbs = new() { Margin = new Thickness(12, 4) };
    private readonly TextBox _find = new() { Width = 180, MinHeight = 0, Padding = new Thickness(6, 3), PlaceholderText = "Filter…", Margin = new Thickness(6, 0) };
    private readonly TextBlock _status = new() { Foreground = VoltArx.Services.Theme.Brush("#AAAAAA"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _selection = new() { Foreground = VoltArx.Services.Theme.Brush("#8A8E9B"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
    private readonly TextBlock _format = new() { Foreground = VoltArx.Services.Theme.Brush("#666672"), FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock[] _headers = new TextBlock[Columns.Length];

    private int _sortColumn;
    private bool _sortAscending = true;

    private CancellationTokenSource? _cts;
    private bool _busy;

    private PointerPressedEventArgs? _dragPress;
    private Point _dragPoint;
    private Row? _dragRow;
    private List<Row>? _pressSelection;     // the selection as it was when the button went down, before the list item collapses it
    private bool _dragHoldSelection;
    private bool _dragRunning;
    private readonly List<string> _dragDirs = new();

    /// <summary>True while files are being staged or dragged out, so the window ignores its own drop.</summary>
    public bool DragInProgress => _dragRunning;
    /// <summary>The virtual folder being shown ("" or "a/b/"); files added to the archive land here.</summary>
    public string CurrentFolder => _current;
    /// <summary>Raised by the context menu; the window owns the (rewriting) delete.</summary>
    public event Action? DeleteRequested;

    public ArchiveViewerView(string path, Action<string> openFile)
    {
        _path = path;
        _openFile = openFile;
        _isIso = ArchiveReader.IsIso(path);
        Background = VoltArx.Services.Theme.Brush("#181818");

        Button Tool(string text, Action click)
        {
            var b = new Button { Content = text, Padding = new Thickness(10, 3), MinHeight = 0, Margin = new Thickness(0, 0, 6, 0), Classes = { "inactive" } };
            b.Click += (_, _) => click();
            return b;
        }
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 6) };
        bar.Children.Add(Tool("Extract All", ExtractAllNow));
        bar.Children.Add(Tool("Extract Selected", ExtractSelectedNow));
        bar.Children.Add(Tool("Quick Extract", QuickExtractNow));
        bar.Children.Add(Tool("View", ViewSelected));
        bar.Children.Add(_find);
        bar.Children.Add(Tool("Refresh", Reload));
        _find.TextChanged += (_, _) => Navigate(_current);

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions(ColumnWidths), Background = VoltArx.Services.Theme.Brush("#202024"), Height = 22 };
        for (int i = 0; i < Columns.Length; i++)
        {
            int column = i;
            var t = new TextBlock { Foreground = VoltArx.Services.Theme.Brush("#8A8E9B"), FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0) };
            _headers[i] = t;
            var cell = new Border { Background = Brushes.Transparent, Child = t, Cursor = new Cursor(StandardCursorType.Hand) };
            cell.PointerPressed += (_, e) => { if (e.GetCurrentPoint(cell).Properties.IsLeftButtonPressed) SortBy(column); };
            Grid.SetColumn(cell, i);
            header.Children.Add(cell);
        }
        UpdateHeaders();

        _list.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<Row>((r, _) =>
        {
            if (r == null) return new Panel();   // the list recycles rows while its source is being replaced
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions(ColumnWidths), Background = Brushes.Transparent };
            void Cell(int c, string s, IBrush? fg = null) { var t = new TextBlock { Text = s, Foreground = fg ?? VoltArx.Services.Theme.Brush("#CCCCCC"), FontSize = 12, Margin = new Thickness(8, 3), TextTrimming = TextTrimming.CharacterEllipsis }; Grid.SetColumn(t, c); g.Children.Add(t); }
            Cell(0, (r!.IsFolder ? "📁  " : "📄  ") + r.Name, r.IsFolder ? VoltArx.Services.Theme.Brush("#FFC94A") : null);
            Cell(1, r.Size); Cell(2, r.Packed); Cell(3, r.Type); Cell(4, r.Modified); Cell(5, r.Crc32);
            return g;
        });
        _list.DoubleTapped += (_, _) => OpenRow(_list.SelectedItem as Row);
        _list.SelectionChanged += (_, _) => UpdateSelectionInfo();
        _list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { OpenRow(_list.SelectedItem as Row); e.Handled = true; }
            else if (e.Key == Key.Back && _current.Length > 0) { _find.Text = ""; Navigate(ParentOf(_current)); e.Handled = true; }
        };
        _list.ContextMenu = BuildContextMenu();

        // Dragging rows out to other applications. Handlers run on the tunnel route and also for handled events, because the
        // list item marks the press as handled while it updates the selection.
        _list.AddHandler(InputElement.PointerPressedEvent, List_Press, RoutingStrategies.Tunnel, handledEventsToo: true);
        _list.AddHandler(InputElement.PointerMovedEvent, List_Move, RoutingStrategies.Tunnel, handledEventsToo: true);
        _list.AddHandler(InputElement.PointerReleasedEvent, List_Release, RoutingStrategies.Tunnel, handledEventsToo: true);

        var footer = new Border
        {
            Background = VoltArx.Services.Theme.Brush("#202024"),
            Padding = new Thickness(10, 3),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Children = { _status, _selection, _format } },
        };
        Grid.SetColumn(_selection, 1);
        Grid.SetColumn(_format, 2);

        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(_crumbs, Dock.Top);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(bar); root.Children.Add(_crumbs); root.Children.Add(header); root.Children.Add(footer); root.Children.Add(_list);
        Content = root;

        Reload();
    }

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();
        void Item(string header, Action click) { var m = new MenuItem { Header = header }; m.Click += (_, _) => click(); menu.Items.Add(m); }
        Item("Extract Selected…", ExtractSelectedNow);
        Item("Quick Extract", QuickExtractNow);
        Item("View", ViewSelected);
        menu.Items.Add(new Separator());
        Item("Select All", SelectAllNow);
        Item("Delete", () => DeleteRequested?.Invoke());
        return menu;
    }

    private List<Row> SelectedRows() => _list.SelectedItems?.OfType<Row>().Where(row => row.Name != "..").ToList() ?? new List<Row>();

    /// <summary>Full names of the selected rows (folders end with '/'); the ".." row is never included.</summary>
    public IReadOnlyList<string> SelectedFullNames() => SelectedRows().Select(row => row.FullName).ToList();

    // ---- menu / shortcut access ----
    public void ExtractAllNow() => _ = ExtractAllAsync();
    public void ExtractSelectedNow() => _ = ExtractSelectedAsync();
    public void QuickExtractNow() => _ = QuickExtractAsync();
    public void ViewSelectedNow() => ViewSelected();
    public void RefreshNow() => Reload();
    public void SelectAllNow() { _list.Focus(); _list.SelectAll(); }
    public void FocusFilter() { _find.Focus(); _find.SelectAll(); }
    /// <summary>Cancels a running extraction (Esc).</summary>
    public bool CancelNow() { if (_cts is null) return false; _cts.Cancel(); return true; }

    /// <summary>Deletes the staging folders made for drag-out. Called when the archive is closed.</summary>
    public void CleanupTemp()
    {
        foreach (var directory in _dragDirs)
        {
            try { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _dragDirs.Clear();
    }

    private void Reload()
    {
        _all.Clear();
        try
        {
            _format.Text = _isIso ? "ISO 9660 DISC IMAGE"
                : SevenZipReader.Handles(_path) ? (_path.EndsWith(".xoarx", StringComparison.OrdinalIgnoreCase) ? "XOARX ARCHIVE" : "7-ZIP ARCHIVE")
                : ArchiveOps.IsTarGz(_path) ? "TAR.GZ ARCHIVE"
                : ArchiveOps.IsTar(_path) ? "TAR ARCHIVE"
                : Path.GetExtension(_path).ToLowerInvariant() switch { ".jar" => "JAVA ARCHIVE (.JAR)", ".apk" => "ANDROID PACKAGE (.APK)", _ => "ZIP ARCHIVE" };
            _all = ArchiveReader.ReadEntries(_path);
        }
        catch (Exception ex) { _status.Text = "Failed to read archive: " + ex.Message; }
        Navigate(_current);
    }

    private static string Fmt(long b) => b < 1024 ? b + " B" : b < 1024 * 1024 ? (b / 1024.0).ToString("0.#") + " KB" : b < 1024L * 1024 * 1024 ? (b / 1048576.0).ToString("0.#") + " MB" : (b / 1073741824.0).ToString("0.##") + " GB";

    private void Navigate(string folder)
    {
        _current = folder;
        string filter = _find.Text?.Trim() ?? "";
        var rows = new List<Row>();
        if (folder.Length > 0) rows.Add(new Row("..", true, ParentOf(folder), "", "", "Folder", "", ""));

        var seen = new HashSet<string>();
        foreach (var e in _all)
        {
            if (!e.FullName.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;
            string rel = e.FullName[folder.Length..];
            if (rel.Length == 0) continue;
            int slash = rel.IndexOf('/');
            if (slash >= 0)
            {
                string name = rel[..slash];
                if (seen.Add(name) && (filter.Length == 0 || name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                    rows.Add(new Row(name, true, folder + name + "/", "", "", "Folder", "", ""));
            }
            else if (!e.IsFolder && (filter.Length == 0 || e.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new Row(e.Name, false, e.FullName, Fmt(e.Size), Fmt(e.Packed), Path.GetExtension(e.Name),
                    e.Modified != DateTime.MinValue ? e.Modified.ToString("yyyy-MM-dd HH:mm") : "-", e.Crc32, e.Size, e.Packed, e.Modified));
        }
        _list.ItemsSource = Sort(rows);
        _status.Text = $"{rows.Count(r => !r.IsFolder)} file(s) here · {_all.Count(e => !e.IsFolder)} in archive";
        UpdateSelectionInfo();
        BuildCrumbs();
    }

    // ---- sorting ----------------------------------------------------------------------

    private void SortBy(int column)
    {
        _sortAscending = _sortColumn != column || !_sortAscending;
        _sortColumn = column;
        UpdateHeaders();
        Navigate(_current);
    }

    private void UpdateHeaders()
    {
        for (int i = 0; i < Columns.Length; i++)
            _headers[i].Text = Columns[i] + (i == _sortColumn ? (_sortAscending ? "  ▲" : "  ▼") : "");
    }

    /// <summary>".." first, then folders, then files; each group ordered by the chosen column.</summary>
    private List<Row> Sort(List<Row> rows)
    {
        List<Row> Group(IEnumerable<Row> group)
        {
            var ordered = _sortColumn switch
            {
                1 => group.OrderBy(r => r.SizeBytes),
                2 => group.OrderBy(r => r.PackedBytes),
                3 => group.OrderBy(r => r.Type, StringComparer.OrdinalIgnoreCase),
                4 => group.OrderBy(r => r.ModifiedAt),
                5 => group.OrderBy(r => r.Crc32, StringComparer.OrdinalIgnoreCase),
                _ => group.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            };
            var list = ordered.ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
            if (!_sortAscending) list.Reverse();
            return list;
        }
        var rest = rows.Where(r => r.Name != "..").ToList();
        return rows.Where(r => r.Name == "..").Concat(Group(rest.Where(r => r.IsFolder))).Concat(Group(rest.Where(r => !r.IsFolder))).ToList();
    }

    private void UpdateSelectionInfo()
    {
        var rows = SelectedRows();
        if (rows.Count == 0) { _selection.Text = ""; return; }
        long bytes = rows.Where(r => !r.IsFolder).Sum(r => r.SizeBytes);
        _selection.Text = $"{rows.Count} selected" + (bytes > 0 ? " · " + Fmt(bytes) : "");
    }

    private static string ParentOf(string folder)
    {
        var t = folder.TrimEnd('/');
        int i = t.LastIndexOf('/');
        return i < 0 ? "" : t[..(i + 1)];
    }

    private void BuildCrumbs()
    {
        _crumbs.Children.Clear();
        void Crumb(string text, string target)
        {
            var b = new Button { Content = text, Padding = new Thickness(6, 1), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = VoltArx.Services.Theme.Brush("#FFC94A") };
            b.Click += (_, _) => { _find.Text = ""; Navigate(target); };
            _crumbs.Children.Add(b);
            _crumbs.Children.Add(new TextBlock { Text = "›", Foreground = VoltArx.Services.Theme.Brush("#808080"), VerticalAlignment = VerticalAlignment.Center });
        }
        Crumb(Path.GetFileName(_path), "");
        string acc = "";
        foreach (var part in _current.Split('/', StringSplitOptions.RemoveEmptyEntries)) { acc += part + "/"; Crumb(part, acc); }
    }

    private void OpenRow(Row? row)
    {
        if (row is null) return;
        if (row.IsFolder) { _find.Text = ""; Navigate(row.FullName); }
        else OpenEntry(row.FullName);
    }

    // ---- extraction ----------------------------------------------------------------

    private IStorageProvider Storage() => TopLevel.GetTopLevel(this)!.StorageProvider;

    /// <summary>The entries behind the rows: a folder takes everything under it (empty folders included).</summary>
    private List<ArchiveEntryModel> EntriesFor(IEnumerable<Row> rows)
    {
        var result = new List<ArchiveEntryModel>();
        foreach (var r in rows)
            result.AddRange(r.IsFolder ? _all.Where(e => e.FullName.StartsWith(r.FullName, StringComparison.OrdinalIgnoreCase))
                                       : _all.Where(e => !e.IsFolder && e.FullName.Equals(r.FullName, StringComparison.OrdinalIgnoreCase)));
        return result.DistinctBy(e => e.FullName).ToList();
    }

    private static string BaseName(string archive)
    {
        var name = Path.GetFileName(archive);
        foreach (var suffix in new[] { ".tar.gz", ".tgz", ".tar" })
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return name[..^suffix.Length];
        return Path.GetFileNameWithoutExtension(name);
    }

    public async Task ExtractAllAsync() => await ExtractWithPickerAsync(_all.ToList(), "");

    public async Task ExtractSelectedAsync()
    {
        var picked = SelectedRows();
        if (picked.Count == 0) { _status.Text = "Select files or folders to extract."; return; }
        // Names are taken relative to the folder being viewed, so a file picked in a/b/ lands directly in the destination.
        await ExtractWithPickerAsync(EntriesFor(picked), _current);
    }

    /// <summary>Extracts the selection (or everything when nothing is selected) into a folder named after the archive, next to it.</summary>
    public async Task QuickExtractAsync()
    {
        var picked = SelectedRows();
        var entries = picked.Count > 0 ? EntriesFor(picked) : _all.ToList();
        var dest = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".", BaseName(_path));
        await RunExtractAsync(entries, dest, picked.Count > 0 ? _current : "");
    }

    private async Task ExtractWithPickerAsync(List<ArchiveEntryModel> entries, string basePath)
    {
        if (entries.Count == 0) { _status.Text = "Nothing to extract."; return; }
        var folders = await Storage().OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Extract to…", AllowMultiple = false });
        if (folders.Count == 0 || folders[0].TryGetLocalPath() is not { } dest) return;
        await RunExtractAsync(entries, dest, basePath);
    }

    private async Task RunExtractAsync(List<ArchiveEntryModel> entries, string dest, string basePath)
    {
        if (_busy) { _status.Text = "Another extraction is still running."; return; }
        if (entries.Count == 0) { _status.Text = "Nothing to extract."; return; }
        _busy = true;
        _cts = new CancellationTokenSource();
        try
        {
            var mode = OverwriteMode.Overwrite;
            int existing = await Task.Run(() => ArchiveReader.CountExisting(entries, dest, basePath));
            if (existing > 0 && TopLevel.GetTopLevel(this) is Window owner)
            {
                var choice = await Dialogs.AskOverwriteAsync(owner, existing);
                if (choice == OverwriteChoice.Cancel) { _status.Text = "Extraction cancelled."; return; }
                if (choice == OverwriteChoice.Skip) mode = OverwriteMode.Skip;
            }

            int total = entries.Count(e => !e.IsFolder);
            var progress = new Progress<int>(done => _status.Text = $"Extracting {done}/{total}…  (Esc to cancel)");
            _status.Text = $"Extracting {total} file(s)…  (Esc to cancel)";
            var token = _cts.Token;
            int n = await Task.Run(() => ArchiveReader.Extract(_path, entries, dest, mode, basePath, progress, token));
            _status.Text = $"Extracted {n} file(s) to {Path.GetFileName(dest.TrimEnd('\\', '/'))}" + (n < total ? $" ({total - n} skipped)" : "");
        }
        catch (OperationCanceledException) { _status.Text = "Extraction cancelled."; }
        catch (Exception ex) { _status.Text = "Failed to extract: " + ex.Message; }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _busy = false;
        }
    }

    // ---- drag out to other applications ---------------------------------------------

    private void List_Press(object? sender, PointerPressedEventArgs e)
    {
        _dragPress = null;
        _dragHoldSelection = false;
        // Remember the current selection on tunnel press before the ListBoxItem runs. With Ctrl/Shift the user is editing selection.
        _pressSelection = e.KeyModifiers == KeyModifiers.None ? SelectedRows() : null;
        if (_dragRunning || _busy || !e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) return;
        if (e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not { DataContext: Row { Name: not ".." } row } item) return;
        _dragPress = e;
        _dragPoint = e.GetPosition(_list);
        _dragRow = row;

        // Pressing an already-selected item of a multi-selection must not collapse it:
        // dragging carries all selected items, and a plain click narrows selection on release (WinRAR / Filewave UX).
        if (e.ClickCount == 1 && e.KeyModifiers == KeyModifiers.None && item.IsSelected && _list.SelectedItems?.Count > 1)
        {
            _dragHoldSelection = true;
            e.Handled = true;
            item.Focus();
        }
    }

    private void List_Release(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragHoldSelection && _dragRow is not null && !_dragRunning)
        {
            _list.SelectedItems?.Clear();
            _list.SelectedItems?.Add(_dragRow);
        }
        _dragPress = null;
        _dragHoldSelection = false;
    }

    private void List_Move(object? sender, PointerEventArgs e)
    {
        if (_dragPress is not { } press || _dragRunning || _dragRow is null) return;
        if (!e.GetCurrentPoint(_list).Properties.IsLeftButtonPressed) { _dragPress = null; _dragHoldSelection = false; return; }
        var distance = e.GetPosition(_list) - _dragPoint;
        if (Math.Abs(distance.X) + Math.Abs(distance.Y) < 8) return;

        // Dragging a row that was part of the selection drags the whole selection (Select All, then drag = extract everything).
        var selected = _pressSelection is { Count: > 0 } remembered && remembered.Contains(_dragRow) ? remembered : SelectedRows();
        var dragged = selected.Contains(_dragRow) ? selected : new List<Row> { _dragRow };
        _dragPress = null;
        _pressSelection = null;
        _dragHoldSelection = false;
        RestoreSelection(dragged);
        _ = StartDragAsync(press, dragged);
    }

    /// <summary>Puts the selection back to the dragged rows, so what is highlighted is what is being dragged.</summary>
    private void RestoreSelection(List<Row> rows)
    {
        if (_list.SelectedItems is not { } items) return;
        var current = SelectedRows();
        if (current.Count == rows.Count && current.All(rows.Contains)) return;
        items.Clear();
        foreach (var row in rows) items.Add(row);
    }

    /// <summary>
    /// Starts a WinRAR-style drag-extraction immediately (no async work before DoDragDropAsync so Wayland never refuses
    /// the pointer grab). Filewave reads the voltrix.arx.extract payload and extracts all selected files/folders straight
    /// into the drop target folder via VoltArx.
    /// </summary>
    private async Task StartDragAsync(PointerPressedEventArgs press, List<Row> rows)
    {
        _dragRunning = true;
        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (rows.Count == 0) return;

            var payload = JsonSerializer.Serialize(new
            {
                archive = _path,
                baseFolder = _current,
                entries = rows.Select(r => r.FullName).ToList(),
            });

            var item = new DataTransferItem();
            item.Set(ArxExtractFormat, payload);
            item.SetText(string.Join('\n', rows.Select(r => r.Name)));
            var data = new DataTransfer();
            data.Add(item);

            _status.Text = rows.Count == 1 ? $"Dragging {rows[0].Name} to extract…" : $"Dragging {rows.Count} items to extract…";
            var effect = await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Copy);
            _status.Text = effect == DragDropEffects.None
                ? (started.ElapsedMilliseconds < 400 ? "The drag could not start (the compositor refused it)" : "Drag cancelled")
                : (rows.Count == 1 ? $"Extracted {rows[0].Name} via drag" : $"Extracted {rows.Count} items via drag");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            _status.Text = "Drag and drop failed: " + ex.Message;
        }
        finally { _dragRunning = false; }
    }

    /// <summary>One item per path carrying the standard file format (exported as text/uri-list, which Qt, GTK, Chromium and XWayland targets accept).</summary>
    private async Task<DataTransfer> BuildTransferAsync(IReadOnlyList<string> paths)
    {
        var storage = Storage();
        var data = new DataTransfer();
        var first = true;
        foreach (var path in paths)
        {
            var item = new DataTransferItem();
            IStorageItem? stored = null;
            try
            {
                var uri = new Uri(path);
                stored = Directory.Exists(path) ? await storage.TryGetFolderFromPathAsync(uri) : await storage.TryGetFileFromPathAsync(uri);
            }
            catch (Exception ex) when (ex is UriFormatException or IOException or NotSupportedException or InvalidOperationException) { }
            if (stored is not null) item.SetFile(stored);
            else if (first) item.Set(UriListFormat, string.Concat(paths.Select(p => new Uri(p).AbsoluteUri + "\r\n")));
            if (first)
            {
                item.SetText(string.Join('\n', paths));
                first = false;
            }
            data.Add(item);
        }
        return data;
    }

    // ---- open a file from inside the archive ----------------------------------------

    private void ViewSelected()
    {
        if (_list.SelectedItem is Row { IsFolder: false } r) OpenEntry(r.FullName);
        else _status.Text = "No file selected to view.";
    }

    private void OpenEntry(string fullName)
    {
        try
        {
            var model = _all.FirstOrDefault(e => e.FullName.Equals(fullName, StringComparison.OrdinalIgnoreCase));
            if (model == null) return;
            string dir = Path.Combine(Path.GetTempPath(), "VoltArx", "ArchiveView", BaseName(_path));
            Directory.CreateDirectory(dir);
            ArchiveReader.Extract(_path, new List<ArchiveEntryModel> { model }, dir);
            string extracted = Path.GetFullPath(Path.Combine(dir, model.FullName.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(extracted)) _openFile(extracted);
        }
        catch (Exception ex) { _status.Text = "Failed to extract and view file: " + ex.Message; }
    }
}
