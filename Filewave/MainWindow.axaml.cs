using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Voltrix.Filewave;

public partial class MainWindow : Window
{
    public static readonly StyledProperty<GridLength> ModifiedColumnWidthProperty =
        AvaloniaProperty.Register<MainWindow, GridLength>(nameof(ModifiedColumnWidth), new GridLength(150));
    public static readonly StyledProperty<GridLength> SizeColumnWidthProperty =
        AvaloniaProperty.Register<MainWindow, GridLength>(nameof(SizeColumnWidth), new GridLength(90));
    public static readonly StyledProperty<GridLength> TypeColumnWidthProperty =
        AvaloniaProperty.Register<MainWindow, GridLength>(nameof(TypeColumnWidth), new GridLength(150));

    public GridLength ModifiedColumnWidth { get => GetValue(ModifiedColumnWidthProperty); set => SetValue(ModifiedColumnWidthProperty, value); }
    public static readonly StyledProperty<double> GridTileWidthProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridTileWidth), 116);
    public static readonly StyledProperty<double> GridTileHeightProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridTileHeight), 112);
    public static readonly StyledProperty<double> GridThumbWidthProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridThumbWidth), 96);
    public static readonly StyledProperty<double> GridThumbHeightProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridThumbHeight), 66);
    public static readonly StyledProperty<double> GridIconSizeProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridIconSize), 42);
    public static readonly StyledProperty<double> GridLabelMaxWidthProperty =
        AvaloniaProperty.Register<MainWindow, double>(nameof(GridLabelMaxWidth), 100);

    public GridLength SizeColumnWidth { get => GetValue(SizeColumnWidthProperty); set => SetValue(SizeColumnWidthProperty, value); }
    public GridLength TypeColumnWidth { get => GetValue(TypeColumnWidthProperty); set => SetValue(TypeColumnWidthProperty, value); }
    public double GridTileWidth { get => GetValue(GridTileWidthProperty); set => SetValue(GridTileWidthProperty, value); }
    public double GridTileHeight { get => GetValue(GridTileHeightProperty); set => SetValue(GridTileHeightProperty, value); }
    public double GridThumbWidth { get => GetValue(GridThumbWidthProperty); set => SetValue(GridThumbWidthProperty, value); }
    public double GridThumbHeight { get => GetValue(GridThumbHeightProperty); set => SetValue(GridThumbHeightProperty, value); }
    public double GridIconSize { get => GetValue(GridIconSizeProperty); set => SetValue(GridIconSizeProperty, value); }
    public double GridLabelMaxWidth { get => GetValue(GridLabelMaxWidthProperty); set => SetValue(GridLabelMaxWidthProperty, value); }

    private enum SortKey { Name, Modified, Created, Accessed, Size, Type, Extension, NameLength }

    private sealed record Place(string Title, string Path, string Icon);
    private sealed record MountInfo(string Device, string MountPoint);
    private sealed record FolderSortPreference(string Sort = "Name", bool Descending = false, bool FoldersFirst = true);
    private sealed record FolderViewPreference(bool Details = false, int GridZoom = 1);
    private sealed record ExplorerPreferences(
        bool Details = false,
        bool Hidden = false,
        string Sort = "Name",
        bool Descending = false,
        bool FoldersFirst = true,
        string[]? Pinned = null,
        string[]? Places = null,
        bool HideWindowsDisks = false,
        bool ShowExtensions = true,
        Dictionary<string, FolderSortPreference>? FolderSorts = null,
        double ModifiedColWidth = 150,
        double SizeColWidth = 90,
        double TypeColWidth = 150,
        int GridZoom = 1,
        Dictionary<string, FolderViewPreference>? FolderViews = null);

    private readonly Dictionary<string, FolderViewPreference> _folderViews = new(StringComparer.Ordinal);
    private int _gridZoomLevel = 1;
    private bool _syncingViewToggle;

    private sealed record TabSession(string[] Paths, int Active, bool[]? Pinned = null);
    private sealed record TrashedItem(string OriginalPath, string TrashFilePath);
    private sealed record TrashUndoEntry(List<TrashedItem> Items);

    private sealed class TabState(string path)
    {
        public string Path { get; set; } = path;
        public List<string> Back { get; } = [];
        public List<string> Forward { get; } = [];
        public Border Header { get; set; } = null!;
        public TextBlock Label { get; set; } = null!;
        public Button CloseButton { get; set; } = null!;
        public bool IsPinned { get; set; }
    }

    private readonly List<TabState> _tabs = [];
    private readonly bool _detached;
    private TabState _tab = new(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    // The folder, back and forward history belong to the active tab.
    private string _currentPath { get => _tab.Path; set => _tab.Path = value; }
    private List<string> _back => _tab.Back;
    private List<string> _forward => _tab.Forward;
    private List<FileEntry> _all = [];
    private string? _pendingSelect;
    private SortKey _sortKey = SortKey.Name;
    private bool _sortDescending;
    private bool _foldersFirst = true;
    private bool _showHidden;
    private bool _showExtensions = true;
    private readonly Dictionary<string, FolderSortPreference> _folderSorts = new(StringComparer.Ordinal);
    private bool _hideWindowsDisks;
    private bool _details;
    private bool _loadingPreferences = true;
    private List<string> _clipboard = [];
    private bool _clipboardCut;
    private readonly Stack<TrashUndoEntry> _deleteUndo = new();
    private readonly Stack<TrashUndoEntry> _deleteRedo = new();
    private CancellationTokenSource? _loadCancel;
    private FileSystemWatcher? _watcher;
    private readonly DispatcherTimer _watchDebounce = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private string _deviceSignature = "";
    private readonly Dictionary<Button, string> _placeButtons = [];
    private Func<bool>? _dialogAccept;
    private CancellationTokenSource? _sizeCancel;
    // Ordered Places shown in the sidebar; null means the built-in defaults. Every entry can be unpinned.
    private List<string>? _places;

    private static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string TrashFiles => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Home, ".local/share"), "Trash", "files");

    private readonly PickerOptions? _picker;

    public MainWindow() : this(null, null) { }

    /// <param name="detached">A window made by tearing a tab off: it opens just that folder and never touches the saved tabs.</param>
    internal MainWindow(string? startPath, PickerOptions? picker, bool detached = false)
    {
        _detached = detached;
        _picker = picker;
        InitializeComponent();
        if (picker is null) Voltrix.Shared.TabReorder.AcceptTabDrops(this, TabStrip, "filewave", AdoptDraggedTab);
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, isLight => ThemeToggleIcon.Source = isLight ? "Assets/icons/xoeris_moon.svg" : "Assets/icons/xoeris_sun.svg");
        InitializeJobs();
        LoadPreferences();
        BuildSidebar();
        BuildContextMenu();
        SetupDragAndDrop();
        SetupRectangleSelection();
        SetupInlineRename();
        TabScrollViewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) < 0.001) return;
            var maxOffset = Math.Max(0, TabScrollViewer.Extent.Width - TabScrollViewer.Viewport.Width);
            TabScrollViewer.Offset = new Vector(Math.Clamp(TabScrollViewer.Offset.X - delta * 60, 0, maxOffset), 0);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ApplyViewMode();
        UpdateGridZoomProperties();
        FilesList.AddHandler(InputElement.PointerWheelChangedEvent, FilesList_PointerWheelChanged, RoutingStrategies.Tunnel);
        if (_picker is not null) SetupPicker();

        HideWindowsDisksItem.IsChecked = _hideWindowsDisks;
        ViewToggle.IsChecked = _details;
        FileEntry.ShowFileExtensions = _showExtensions;
        ShowExtensionsItem.IsChecked = _showExtensions;
        SyncSortMenuState();
        _loadingPreferences = false;

        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        InitSettings();
        AddHandler(PointerPressedEvent, DismissTextInputsOnClick, RoutingStrategies.Tunnel, handledEventsToo: true);
        _watchDebounce.Tick += (_, _) => { _watchDebounce.Stop(); _ = LoadEntriesAsync(); };
        _deviceTimer.Tick += (_, _) => BuildSidebar(rebuildIfChanged: true);
        _deviceTimer.Start();

        if (_picker is not null && string.IsNullOrWhiteSpace(startPath)) startPath = LoadPickerLastFolder();
        var initial = startPath;
        string? select = null;
        if (!string.IsNullOrWhiteSpace(initial))
        {
            initial = ExpandPath(initial);
            if (File.Exists(initial)) { select = initial; initial = Path.GetDirectoryName(initial); }
        }
        var explicitStart = initial is not null && Directory.Exists(initial);
        var firstPath = explicitStart ? initial! : Home;

        // Reopen the tabs that were open last time (not for the file chooser, which is a one-shot dialog).
        if (_picker is null && !_detached && LoadTabs() is { } saved)
        {
            _restoringTabs = true;
            TabState? active = null;
            for (var i = 0; i < saved.Paths.Count; i++)
            {
                var restored = AddTab(saved.Paths[i]);
                if (saved.Pinned[i]) SetTabPinnedVisual(restored, true);
                if (i == saved.Active) active = restored;
            }
            _tab = active ?? _tabs[0];
            // Opened on a specific folder (command line, "open with"): show it too, without dropping the saved tabs.
            if (explicitStart) _tab = _tabs.FirstOrDefault(tab => tab.Path == firstPath) ?? AddTab(firstPath);
            _restoringTabs = false;
            UpdateTabHeaders();
            Navigate(_tab.Path, record: false, select: select);
            SaveTabs();
            return;
        }
        _tab = AddTab(firstPath);
        UpdateTabHeaders();
        Navigate(firstPath, record: false, select: select);
    }

    // ------------------------------------------------------------------ saved tabs

    private bool _restoringTabs;

    private static string TabsPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Home, ".config"), "voltrix", "explorer-tabs.json");

    /// <summary>The saved tab folders that still exist, and which of them was active; null when there is nothing to restore.</summary>
    private static (List<string> Paths, List<bool> Pinned, int Active)? LoadTabs()
    {
        try
        {
            if (!File.Exists(TabsPath)) return null;
            var session = JsonSerializer.Deserialize<TabSession>(File.ReadAllText(TabsPath));
            if (session?.Paths is null) return null;
            var paths = new List<string>();
            var pinned = new List<bool>();
            var active = 0;
            for (var i = 0; i < session.Paths.Length && paths.Count < 50; i++)
            {
                if (string.IsNullOrWhiteSpace(session.Paths[i]) || !Directory.Exists(session.Paths[i])) continue;
                if (i == session.Active) active = paths.Count;
                paths.Add(session.Paths[i]);
                pinned.Add(session.Pinned is not null && i < session.Pinned.Length && session.Pinned[i]);
            }
            return paths.Count == 0 ? null : (paths, pinned, active);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Writes the open tabs (folder of each, pinned state, and the active one) so the next Filewave window can reopen them.</summary>
    private void SaveTabs()
    {
        if (_picker is not null || _detached || _restoringTabs || _tabs.Count == 0) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TabsPath)!);
            var temporary = TabsPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new TabSession(
                _tabs.Select(tab => tab.Path).ToArray(),
                Math.Max(0, _tabs.IndexOf(_tab)),
                _tabs.Select(tab => tab.IsPinned).ToArray())));
            File.Move(temporary, TabsPath, true);     // replaced in one step, so a second window never reads a half-written file
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ tabs

    private static string TabTitle(string path) => path == "/" ? "Filesystem" : Path.GetFileName(path.TrimEnd('/')) is { Length: > 0 } name ? name : path;

    private TabState AddTab(string path, int? insertAt = null)
    {
        var tab = new TabState(path);
        tab.Label = new Voltrix.Shared.MarqueeTextBlock { Text = TabTitle(path), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        tab.CloseButton = new Button { Content = "×", Classes = { "tool" }, Width = 20, Height = 20, FontSize = 13 };
        ToolTip.SetTip(tab.CloseButton, "Close tab (Ctrl+W)");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(tab.Label);
        Grid.SetColumn(tab.CloseButton, 1);
        grid.Children.Add(tab.CloseButton);
        tab.Header = new Border { Classes = { "tab" }, Child = grid };
        tab.Header.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(tab.Header);
            if (point.Properties.IsMiddleButtonPressed) CloseTab(tab);
            else if (point.Properties.IsRightButtonPressed)
            {
                tab.Header.ContextMenu?.Open(tab.Header);
                e.Handled = true;
            }
            else if (point.Properties.IsLeftButtonPressed && tab != _tab) ActivateTab(tab);
        };
        tab.CloseButton.Click += (_, e) => { CloseTab(tab, force: true); e.Handled = true; };

        var tabMenu = new ContextMenu();
        var pinItem = new MenuItem();
        pinItem.Click += (_, _) => TogglePinTab(tab);
        var dupItem = new MenuItem { Header = "Duplicate Tab" };
        dupItem.Click += (_, _) => DuplicateTab(tab);
        var closeItem = new MenuItem { Header = "Close Tab" };
        closeItem.Click += (_, _) => CloseTab(tab, force: true);
        var closeOthersItem = new MenuItem { Header = "Close Other Tabs" };
        closeOthersItem.Click += (_, _) => CloseOtherTabs(tab);
        tabMenu.Opening += (_, _) =>
        {
            pinItem.Header = tab.IsPinned ? "Unpin Tab" : "Pin Tab";
            closeOthersItem.IsEnabled = _tabs.Any(other => other != tab && !other.IsPinned);
        };
        tabMenu.Items.Add(pinItem);
        tabMenu.Items.Add(dupItem);
        tabMenu.Items.Add(new Separator());
        tabMenu.Items.Add(closeItem);
        tabMenu.Items.Add(closeOthersItem);
        tab.Header.ContextMenu = tabMenu;

        RegisterTabDropTarget(tab);
        var index = insertAt is { } idx ? Math.Clamp(idx, 0, _tabs.Count) : _tabs.Count;
        _tabs.Insert(index, tab);
        TabStrip.Children.Insert(index, tab.Header);
        Voltrix.Shared.TabReorder.Attach(
            tab.Header,
            TabStrip,
            (oldIndex, newIndex) =>
            {
                if (oldIndex < 0 || oldIndex >= _tabs.Count || newIndex < 0 || newIndex >= _tabs.Count) return;
                var moved = _tabs[oldIndex];
                _tabs.RemoveAt(oldIndex);
                _tabs.Insert(newIndex, moved);
                SaveTabs();
            },
            screen => TearOffTab(tab, screen),
            canTearOff: () => _tabs.Count >= 2,
            getLabel: () => tab.Label.Text ?? "",
            dragKind: _picker is null ? "filewave" : null,
            dragTab: tab,
            getPayload: () => tab.Path,
            adoptedExternally: () => CloseTab(tab, force: true, closeWindowIfLast: true));
        UpdateTabHeaders();
        return tab;
    }

    /// <summary>A tab dropped off the tab strip opens its folder in a new Filewave window.</summary>
    private void TearOffTab(TabState tab, PixelPoint screen)
    {
        if (_tabs.Count < 2 || !_tabs.Contains(tab)) return;
        var window = new MainWindow(tab.Path, null, detached: true);
        if (screen.X > 0 || screen.Y > 0)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(Math.Max(0, screen.X - 160), Math.Max(0, screen.Y - 20));
        }
        Voltrix.Shared.TabReorder.AnimateWindowOpen(window);
        CloseTab(tab, force: true);
        window.Show();
    }

    /// <summary>A tab dragged here from another Filewave window opens its folder here at <paramref name="index"/> and
    /// leaves the other window (which closes if that was its last tab).</summary>
    private bool AdoptDraggedTab(Voltrix.Shared.TabReorder.TabDrag drag, int index)
    {
        if (drag.Source is MainWindow source && drag.Tab is TabState tab && source._tabs.Contains(tab))
        {
            var adopted = AddTab(tab.Path, index);
            source.CloseTab(tab, force: true, closeWindowIfLast: true);
            ActivateTab(adopted);
            Activate();
            return true;
        }
        // Cross-process Filewave drag: open the transferred folder path at the drop index.
        if (!string.IsNullOrWhiteSpace(drag.Payload) && Directory.Exists(drag.Payload))
        {
            var adopted = AddTab(drag.Payload, index);
            ActivateTab(adopted);
            Activate();
            return true;
        }
        return false;
    }

    private static void SetTabPinnedVisual(TabState tab, bool pinned)
    {
        tab.IsPinned = pinned;
        tab.Header.Classes.Set("pinned", pinned);
        tab.CloseButton.IsVisible = !pinned;
    }

    private void TogglePinTab(TabState tab)
    {
        SetTabPinnedVisual(tab, !tab.IsPinned);
        var currentIndex = _tabs.IndexOf(tab);
        if (currentIndex >= 0)
        {
            var pinnedEnd = _tabs.Count(t => t.IsPinned && t != tab);
            var targetIndex = tab.IsPinned ? pinnedEnd : Math.Max(pinnedEnd, currentIndex);
            if (targetIndex != currentIndex)
            {
                _tabs.RemoveAt(currentIndex);
                _tabs.Insert(targetIndex, tab);
                TabStrip.Children.Remove(tab.Header);
                TabStrip.Children.Insert(targetIndex, tab.Header);
            }
        }
        UpdateTabHeaders();
        SaveTabs();
    }

    private void DuplicateTab(TabState tab)
    {
        if (_picker is not null) return;
        var pinnedCount = _tabs.Count(t => t.IsPinned);
        var insertAt = Math.Max(_tabs.IndexOf(tab) + 1, pinnedCount);
        _tab = AddTab(tab.Path, insertAt);
        UpdateTabHeaders();
        Navigate(tab.Path, record: false);
        SaveTabs();
        FilesList.Focus();
    }

    private void CloseOtherTabs(TabState keep)
    {
        foreach (var other in _tabs.Where(t => t != keep && !t.IsPinned).ToList())
            CloseTab(other, force: true);
    }

    private void UpdateTabHeaders()
    {
        foreach (var tab in _tabs) tab.Header.Classes.Set("active", tab == _tab);
        TabBar.IsVisible = true;
        Dispatcher.UIThread.Post(() => _tab.Header?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void NewTab(string? path = null)
    {
        if (_picker is not null) return;
        var target = path ?? _currentPath;
        _tab = AddTab(target);
        UpdateTabHeaders();     // AddTab refreshed the headers while _tab was still the old tab: make the new one active (and the old one inactive) right now
        Navigate(target, record: false);
        SaveTabs();
        FilesList.Focus();
    }

    private void ActivateTab(TabState tab)
    {
        _tab = tab;
        UpdateTabHeaders();
        Navigate(tab.Path, record: false);
        SaveTabs();
    }

    /// <summary>Closing the last tab opens a new Home tab in its place, unless the window should go with it
    /// (the tab moved to another window, or this is the file chooser, which has no new tabs).</summary>
    private void CloseTab(TabState tab, bool force = false, bool closeWindowIfLast = false)
    {
        if (tab.IsPinned && !force) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (_tabs.Count == 1)
        {
            if (closeWindowIfLast || _picker is not null) { Close(); return; }
            NewTab(Home);
            index = _tabs.IndexOf(tab);
        }
        _tabs.RemoveAt(index);
        TabStrip.Children.Remove(tab.Header);
        if (tab == _tab) ActivateTab(_tabs[Math.Min(index, _tabs.Count - 1)]);
        else { UpdateTabHeaders(); SaveTabs(); }
    }

    private void CycleTab(int step) => ActivateTab(_tabs[(_tabs.IndexOf(_tab) + step + _tabs.Count) % _tabs.Count]);

    /// <summary>Dragging the empty part of the extended tab bar moves the window; right-clicking it opens the Voltrix titlebar menu (separate from in-app tab context menus).</summary>
    private void TabBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node is not null && !ReferenceEquals(node, sender); node = Avalonia.VisualTree.VisualExtensions.GetVisualParent(node))
            if (node is Button || ReferenceEquals(Avalonia.VisualTree.VisualExtensions.GetVisualParent(node), TabStrip)) return;
        if (props.IsRightButtonPressed)
        {
            if (Voltrix.Shared.TitlebarMenu.Request()) e.Handled = true;
            return;
        }
        if (e.ClickCount > 1) return;
        BeginMoveDrag(e);
    }

    /// <summary>Double-click on the empty part of the tab bar (not on a tab or a button) opens a new tab, as in XCU.</summary>
    private void TabBar_DoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        for (var node = e.Source as Avalonia.Visual; node is not null && !ReferenceEquals(node, sender); node = Avalonia.VisualTree.VisualExtensions.GetVisualParent(node))
            if (node is Button || ReferenceEquals(Avalonia.VisualTree.VisualExtensions.GetVisualParent(node), TabStrip)) return;
        NewTab_Click(sender, new RoutedEventArgs());
        e.Handled = true;
    }

    private void NewTab_Click(object? sender, RoutedEventArgs e) => NewTab();

    private object? Res(string key)
    {
        if (Resources.TryGetResource(key, ActualThemeVariant, out var local)) return local;
        return Application.Current is { } app && app.TryGetResource(key, app.ActualThemeVariant, out var value) ? value : null;
    }

    // ------------------------------------------------------------------ preferences

    private static string PreferencesPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Home, ".config"), "voltrix", "explorer.json");

    private void LoadPreferences()
    {
        try
        {
            if (!File.Exists(PreferencesPath)) return;
            var preferences = JsonSerializer.Deserialize<ExplorerPreferences>(File.ReadAllText(PreferencesPath));
            if (preferences is null) return;
            _details = preferences.Details;
            _showHidden = preferences.Hidden;
            _showExtensions = preferences.ShowExtensions;
            FileEntry.ShowFileExtensions = _showExtensions;
            _hideWindowsDisks = preferences.HideWindowsDisks;
            _sortDescending = preferences.Descending;
            _foldersFirst = preferences.FoldersFirst;
            if (Enum.TryParse<SortKey>(preferences.Sort, out var key)) _sortKey = key;
            _folderSorts.Clear();
            if (preferences.FolderSorts is not null)
            {
                foreach (var (folderPath, folderSort) in preferences.FolderSorts)
                {
                    if (!string.IsNullOrWhiteSpace(folderPath) && folderSort is not null)
                        _folderSorts[NormalizeFolderKey(folderPath)] = folderSort;
                }
            }
            if (preferences.ModifiedColWidth is >= 90 and <= 360) ModifiedColumnWidth = new GridLength(preferences.ModifiedColWidth);
            if (preferences.SizeColWidth is >= 64 and <= 240) SizeColumnWidth = new GridLength(preferences.SizeColWidth);
            if (preferences.TypeColWidth is >= 72 and <= 360) TypeColumnWidth = new GridLength(preferences.TypeColWidth);
            _gridZoomLevel = Math.Clamp(preferences.GridZoom, 0, 3);
            _folderViews.Clear();
            if (preferences.FolderViews is not null)
            {
                foreach (var (folderPath, folderView) in preferences.FolderViews)
                {
                    if (!string.IsNullOrWhiteSpace(folderPath) && folderView is not null)
                        _folderViews[NormalizeFolderKey(folderPath)] = folderView;
                }
            }
            _places = preferences.Places?.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct().ToList();
            // Earlier versions kept pinned folders in a separate list; fold them into Places.
            if (_places is null && preferences.Pinned is { Length: > 0 } legacy)
                _places = DefaultPlaces().Concat(legacy.Where(path => !string.IsNullOrWhiteSpace(path))).Distinct().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SavePreferences()
    {
        if (_loadingPreferences) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
            File.WriteAllText(PreferencesPath, JsonSerializer.Serialize(new ExplorerPreferences(
                _details,
                _showHidden,
                _sortKey.ToString(),
                _sortDescending,
                _foldersFirst,
                null,
                _places?.ToArray(),
                _hideWindowsDisks,
                _showExtensions,
                _folderSorts.Count > 0 ? new Dictionary<string, FolderSortPreference>(_folderSorts) : null,
                ModifiedColumnWidth.Value,
                SizeColumnWidth.Value,
                TypeColumnWidth.Value,
                _gridZoomLevel,
                _folderViews.Count > 0 ? new Dictionary<string, FolderViewPreference>(_folderViews) : null)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ------------------------------------------------------------------ sidebar

    private static string Unescape(string value) =>
        System.Text.RegularExpressions.Regex.Replace(value, @"\\([0-7]{3})", match => ((char)Convert.ToInt32(match.Groups[1].Value, 8)).ToString());

    private static List<MountInfo> ReadMounts()
    {
        var mounts = new List<MountInfo>();
        try
        {
            foreach (var line in File.ReadLines("/proc/self/mounts"))
            {
                var fields = line.Split(' ');
                if (fields.Length >= 2) mounts.Add(new MountInfo(fields[0], Unescape(fields[1])));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return mounts;
    }

    private static IEnumerable<MountInfo> UserVisibleMounts(List<MountInfo> mounts) =>
        mounts.Where(mount => mount.Device.StartsWith("/dev/", StringComparison.Ordinal) && !mount.Device.StartsWith("/dev/loop", StringComparison.Ordinal) &&
                              (mount.MountPoint is "/" or "/home" ||
                               mount.MountPoint.StartsWith("/run/media/", StringComparison.Ordinal) ||
                               mount.MountPoint.StartsWith("/media/", StringComparison.Ordinal) ||
                               mount.MountPoint.StartsWith("/mnt/", StringComparison.Ordinal)))
               .GroupBy(mount => mount.MountPoint).Select(group => group.First());

    private void BuildSidebar(bool rebuildIfChanged = false)
    {
        var devices = DiscoverDevices();
        var signature = string.Join('|', devices.Select(device => device.Key + "=" + device.Detail)) + "#" + string.Join('|', CurrentPlaces());
        if (rebuildIfChanged && signature == _deviceSignature) return;
        _deviceSignature = signature;

        SidebarPanel.Children.Clear();
        _placeButtons.Clear();
        BuildPlacesSection();

        AddHeader("DEVICES", top: 16);
        foreach (var device in devices)
        {
            var extra = device.Eject is { } eject ? new (string, Func<Task>)[] { (device.EjectLabel, eject) } : null;
            AddPlace(new Place(device.Title, device.Path ?? "device:" + device.Key, device.Icon), device.Detail,
                activate: device.Path is null ? device.Open : null, extraActions: extra);
        }
        UpdateSidebarSelection();
    }

    private static string? FreeSpaceText(string mountPoint)
    {
        try
        {
            var drive = new DriveInfo(mountPoint);
            return drive.IsReady ? $"{FileEntry.FormatSize(drive.AvailableFreeSpace)} free" : null;
        }
        catch (Exception) { return null; }
    }

    private void AddHeader(string text, double top = 0) =>
        SidebarPanel.Children.Add(new TextBlock
        {
            Text = text, FontSize = 10.5, FontWeight = FontWeight.Bold, Foreground = (IBrush)Res("MutedBrush")!,
            Margin = new Thickness(10, top, 0, 6)
        });

    private void AddPlace(Place place, string? detail = null, Panel? into = null, bool isPlace = false,
        Func<Task>? activate = null, (string Label, Func<Task> Run)[]? extraActions = null)
    {
        var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new Voltrix.Shared.MarqueeTextBlock { Text = place.Title, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail is not null)
            text.Children.Add(new TextBlock { Text = detail, FontSize = 10.5, Foreground = (IBrush)Res("MutedBrush")! });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 11 };
        row.Children.Add(new VoltrixIcons.SvgIcon
        {
            Source = VoltrixIcons.FileIcons.Svg(place.Icon), Width = 17, Height = 17,
            Foreground = (IBrush)Res("MutedBrush")!, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var button = new Button { Classes = { "place" }, Content = row, Tag = place.Path };
        button.Click += async (_, _) =>
        {
            if (activate is not null) { await activate(); return; }   // a device that has to be mounted first
            if (place.Path == TrashFiles) Directory.CreateDirectory(TrashFiles);
            Navigate(place.Path);
        };
        _placeButtons[button] = place.Path;
        button.PointerPressed += (_, e) =>
        {
            if (activate is null && e.GetCurrentPoint(button).Properties.IsMiddleButtonPressed) { NewTab(place.Path); e.Handled = true; }
        };
        var menu = new ContextMenu();
        if (activate is null)
        {
            var openTab = new MenuItem { Header = "Open in new tab" };
            openTab.Click += (_, _) => NewTab(place.Path);
            menu.Items.Add(openTab);
        }
        else
        {
            var mount = new MenuItem { Header = "Open" };
            mount.Click += async (_, _) => await activate();
            menu.Items.Add(mount);
        }
        foreach (var (label, run) in extraActions ?? [])
        {
            var item = new MenuItem { Header = label };
            item.Click += async (_, _) => await run();
            menu.Items.Add(item);
        }
        if (isPlace)
        {
            var unpin = new MenuItem { Header = "Unpin from Places" };
            unpin.Click += (_, _) => UnpinPlace(place.Path);
            menu.Items.Add(unpin);
            var reset = new MenuItem { Header = "Reset Places to default" };
            reset.Click += (_, _) => ResetPlaces();
            menu.Items.Add(new Separator());
            menu.Items.Add(reset);
            EnablePlaceReordering(button, place.Path);
        }
        button.ContextMenu = menu;
        (into ?? SidebarPanel).Children.Add(button);
    }

    private void UpdateSidebarSelection()
    {
        // Prefer the most specific place that contains the current folder.
        string? best = null;
        foreach (var path in _placeButtons.Values)
            if (IsSameOrInside(_currentPath, path) && (best is null || path.Length > best.Length)) best = path;
        foreach (var (button, path) in _placeButtons) button.Classes.Set("selected", path == best);
    }

    private static bool IsSameOrInside(string path, string parent) =>
        parent == "/" ? path == "/" : path == parent || path.StartsWith(parent.TrimEnd('/') + "/", StringComparison.Ordinal);

    // ------------------------------------------------------------------ navigation and loading

    private static string ExpandPath(string path)
    {
        path = path.Trim();
        if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(path, UriKind.Absolute, out var fileUri) && fileUri.IsFile)
            path = fileUri.LocalPath;                         // apps (and xdg-open) may hand over file:///... instead of a path
        path = Environment.ExpandEnvironmentVariables(path);
        if (path == "~") path = Home;
        else if (path.StartsWith("~/", StringComparison.Ordinal)) path = Path.Combine(Home, path[2..]);
        return path;
    }

    private int _navigationTicket;

    /// <summary>Checks a folder can be listed. Runs off the UI thread because a drive without media, a stale mount or a
    /// sleeping disc drive can block or throw I/O errors. Returns a user-readable problem, or null if it can be opened.</summary>
    private static string? ProbeFolder(string path)
    {
        try
        {
            if (!Directory.Exists(path)) return $"“{path}” does not exist.";
            using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
            entries.MoveNext();
            return null;
        }
        catch (UnauthorizedAccessException) { return "Permission denied."; }
        catch (IOException ex)
        {
            var text = ex.Message;
            if (text.Contains("medium", StringComparison.OrdinalIgnoreCase) || text.Contains("not ready", StringComparison.OrdinalIgnoreCase) ||
                text.Contains("Input/output", StringComparison.OrdinalIgnoreCase) || text.Contains("No such device", StringComparison.OrdinalIgnoreCase))
                return $"This drive isn't ready — insert a disc or reconnect the device. ({text})";
            return text;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private async void Navigate(string path, bool record = true, string? select = null)
    {
        try
        {
            string fullPath;
            try { fullPath = Path.GetFullPath(ExpandPath(path)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { SetStatus("Invalid path"); return; }

            var ticket = ++_navigationTicket;
            SetStatus("Opening " + TabTitle(fullPath) + "…");
            var problem = await Task.Run(() =>
            {
                if (File.Exists(fullPath)) return (Path: Path.GetDirectoryName(fullPath) ?? "/", Select: fullPath, Error: (string?)null);
                return (Path: fullPath, Select: (string?)null, Error: ProbeFolder(fullPath));
            });
            if (ticket != _navigationTicket) return;   // a newer navigation superseded this one
            if (problem.Error is not null)
            {
                PathBox.Text = _currentPath;
                UpdateStatus();
                ShowMessage("Can't open this location", problem.Error);
                return;
            }
            fullPath = problem.Path;
            select = problem.Select ?? select;

            if (record && _currentPath != fullPath) { _back.Add(_currentPath); _forward.Clear(); }
            _currentPath = fullPath;
            ApplyCurrentFolderViewMode();
            _pendingSelect = select;
            SearchBox.Text = "";
            PathBox.Text = fullPath;
            if (_picker is null) Title = TabTitle(fullPath) + " — Filewave";
            if (_tab.Label is not null) _tab.Label.Text = TabTitle(fullPath);
            SaveTabs();
            UpdateNavigationState();
            UpdateSidebarSelection();
            RestartWatcher();
            _ = LoadEntriesAsync();
        }
        catch (Exception ex)
        {
            PathBox.Text = _currentPath;
            ShowMessage("Can't open this location", ex.Message);
        }
    }

    /// <summary>Shows an unexpected error without closing Explorer (last-resort hook from App).</summary>
    public void ReportUnexpectedError(string message) => ShowMessage("Something went wrong", message);

    private void UpdateNavigationState()
    {
        BackButton.IsEnabled = _back.Count > 0;
        ForwardButton.IsEnabled = _forward.Count > 0;
        UpButton.IsEnabled = Directory.GetParent(_currentPath) is not null;
        var inTrash = IsSameOrInside(_currentPath, TrashFiles);
        if (NewFolderIcon is not null)
            NewFolderIcon.Source = inTrash ? "Assets/icons/xoeris_terminal_clear.svg" : "Assets/icons/xoeris_folder_add.svg";
        if (NewFolderButton is not null)
            ToolTip.SetTip(NewFolderButton, inTrash ? "Empty Trash" : "New folder (Ctrl+Shift+N)");
        UpdateTrashBar();
        SyncSortMenuState();
    }

    private void UpdateTrashBar()
    {
        if (TrashBar is null) return;
        var inTrash = IsSameOrInside(_currentPath, TrashFiles);
        TrashBar.IsVisible = inTrash;
        if (!inTrash) return;
        var selectedCount = SelectedEntries().Count;
        var totalCount = _all.Count;
        TrashBarText.Text = totalCount == 0
            ? "Trash is empty"
            : selectedCount > 0
                ? $"Trash — {selectedCount} of {totalCount} selected"
                : $"Trash — {totalCount} item{(totalCount == 1 ? "" : "s")}";
        RestoreSelectedBtn.IsEnabled = selectedCount > 0 && !_jobBusy;
        RestoreSelectedBtn.Content = selectedCount > 1 ? $"Restore selected ({selectedCount})" : "Restore selected";
        RestoreAllBtn.IsEnabled = totalCount > 0 && !_jobBusy;
        EmptyTrashBtn.IsEnabled = totalCount > 0 && !_jobBusy;
    }

    private void RestartWatcher()
    {
        _watcher?.Dispose();
        _watcher = null;
        try
        {
            _watcher = new FileSystemWatcher(_currentPath) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size, EnableRaisingEvents = true };
            FileSystemEventHandler changed = (_, _) => Dispatcher.UIThread.Post(() => { _watchDebounce.Stop(); _watchDebounce.Start(); });
            _watcher.Created += changed; _watcher.Deleted += changed; _watcher.Changed += changed;
            _watcher.Renamed += (_, _) => Dispatcher.UIThread.Post(() => { _watchDebounce.Stop(); _watchDebounce.Start(); });
        }
        catch (Exception) { _watcher = null; }
    }

    private async Task LoadEntriesAsync()
    {
        _loadCancel?.Cancel();
        _loadCancel?.Dispose();
        var cancel = new CancellationTokenSource();
        _loadCancel = cancel;
        var path = _currentPath;
        var token = cancel.Token;
        var keep = SelectedEntries().Select(entry => entry.FullPath).ToHashSet();
        if (_pendingSelect is not null) { keep.Clear(); keep.Add(_pendingSelect); }
        try
        {
            var entries = await Task.Run(() =>
            {
                var list = new List<FileEntry>();
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    token.ThrowIfCancellationRequested();
                    list.Add(new FileEntry(entry));
                }
                return list;
            }, token);
            if (token.IsCancellationRequested || path != _currentPath) return;
            _all = entries;
            ApplyFilterAndSort(keep);
            Thumbnails.Start(entries, token);
            _pendingSelect = null;
            FreeText.Text = FreeSpaceFor(path);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _all = [];
            ApplyFilterAndSort(new HashSet<string>());
            SetStatus(ex.Message);
        }
    }

    private static string FreeSpaceFor(string path)
    {
        var mount = ReadMounts().Where(candidate => IsSameOrInside(path, candidate.MountPoint)).OrderByDescending(candidate => candidate.MountPoint.Length).FirstOrDefault();
        return FreeSpaceText(mount?.MountPoint ?? "/") ?? "";
    }

    private void ApplyFilterAndSort(ISet<string>? keepSelected = null)
    {
        var query = SearchBox.Text?.Trim() ?? "";
        IEnumerable<FileEntry> items = _all;
        if (!_showHidden) items = items.Where(entry => !entry.IsHidden);
        if (_picker is { } picking)
            items = picking.Folder ? items.Where(entry => entry.IsDirectory) : items.Where(entry => entry.IsDirectory || picking.Matches(entry.Name));
        if (query.Length > 0) items = items.Where(entry => entry.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));

        var sortKey = ActiveSortKey;
        var sortDescending = ActiveSortDescending;
        var foldersFirst = ActiveFoldersFirst;
        var comparer = StringComparer.CurrentCultureIgnoreCase;
        Comparison<FileEntry> comparison = sortKey switch
        {
            SortKey.Modified => (a, b) => a.Modified.CompareTo(b.Modified),
            SortKey.Created => (a, b) => a.Created.CompareTo(b.Created),
            SortKey.Accessed => (a, b) => a.Accessed.CompareTo(b.Accessed),
            SortKey.Size => (a, b) => a.Size.CompareTo(b.Size),
            SortKey.Type => (a, b) => comparer.Compare(a.TypeText, b.TypeText),
            SortKey.Extension => (a, b) => comparer.Compare(a.Extension, b.Extension),
            SortKey.NameLength => (a, b) => a.Name.Length.CompareTo(b.Name.Length),
            _ => (a, b) => comparer.Compare(a.Name, b.Name)
        };
        var sorted = items.ToList();
        sorted.Sort((a, b) =>
        {
            if (foldersFirst && a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            var result = comparison(a, b);
            if (result == 0) result = comparer.Compare(a.Name, b.Name);
            return sortDescending ? -result : result;
        });

        FilesList.ItemsSource = sorted;
        if (keepSelected is { Count: > 0 })
        {
            FilesList.SelectedItems?.Clear();
            FileEntry? first = null;
            foreach (var entry in sorted.Where(entry => keepSelected.Contains(entry.FullPath)))
            {
                FilesList.SelectedItems?.Add(entry);
                first ??= entry;
            }
            if (first is not null) FilesList.ScrollIntoView(first);
        }
        EmptyState.IsVisible = sorted.Count == 0;
        EmptyText.Text = query.Length > 0 ? $"No items match “{query}”" : "This folder is empty";
        UpdateStatus();
    }

    // ------------------------------------------------------------------ view and sort controls

    private void ApplyViewMode()
    {
        FilesList.ItemTemplate = (Avalonia.Controls.Templates.IDataTemplate)Res(_details ? "DetailsItem" : "GridItem")!;
        FilesList.ItemsPanel = (ITemplate<Panel?>)Res(_details ? "DetailsPanel" : "GridPanel")!;
        DetailsHeader.IsVisible = _details;
        ViewToggleIcon.Source = VoltrixIcons.FileIcons.Svg(_details ? "IconGrid" : "IconList");
    }

    private void UpdateGridZoomProperties()
    {
        var (tileW, tileH, thumbW, thumbH, iconSize, labelW) = _gridZoomLevel switch
        {
            0 => (84.0, 86.0, 64.0, 44.0, 30.0, 72.0),
            2 => (152.0, 146.0, 130.0, 94.0, 58.0, 136.0),
            3 => (196.0, 184.0, 172.0, 128.0, 76.0, 180.0),
            _ => (116.0, 112.0, 96.0, 66.0, 42.0, 100.0),
        };
        GridTileWidth = tileW;
        GridTileHeight = tileH;
        GridThumbWidth = thumbW;
        GridThumbHeight = thumbH;
        GridIconSize = iconSize;
        GridLabelMaxWidth = labelW;
    }

    private void ApplyCurrentFolderViewMode()
    {
        if (string.IsNullOrWhiteSpace(_currentPath)) return;
        if (_folderViews.TryGetValue(NormalizeFolderKey(_currentPath), out var fv))
        {
            var changed = _details != fv.Details || _gridZoomLevel != Math.Clamp(fv.GridZoom, 0, 3);
            _details = fv.Details;
            _gridZoomLevel = Math.Clamp(fv.GridZoom, 0, 3);
            if (changed)
            {
                _syncingViewToggle = true;
                ViewToggle.IsChecked = _details;
                _syncingViewToggle = false;
                UpdateGridZoomProperties();
                ApplyViewMode();
            }
        }
    }

    private void SaveCurrentFolderViewMode()
    {
        if (!string.IsNullOrWhiteSpace(_currentPath))
            _folderViews[NormalizeFolderKey(_currentPath)] = new FolderViewPreference(_details, _gridZoomLevel);
        SavePreferences();
    }

    private void FilesList_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        if (Math.Abs(e.Delta.Y) < 0.001) return;
        e.Handled = true;

        var zoomIn = e.Delta.Y > 0;
        var prevDetails = _details;
        var prevZoom = _gridZoomLevel;

        if (zoomIn)
        {
            if (_details)
            {
                _details = false;
                _gridZoomLevel = 0;
            }
            else if (_gridZoomLevel < 3)
            {
                _gridZoomLevel++;
            }
        }
        else
        {
            if (!_details && _gridZoomLevel > 0)
            {
                _gridZoomLevel--;
            }
            else if (!_details && _gridZoomLevel == 0)
            {
                _details = true;
            }
        }

        if (_details == prevDetails && _gridZoomLevel == prevZoom) return;

        _syncingViewToggle = true;
        ViewToggle.IsChecked = _details;
        _syncingViewToggle = false;
        UpdateGridZoomProperties();
        if (_details != prevDetails) ApplyViewMode();
        SaveCurrentFolderViewMode();
        SetStatus(_details ? "View: Details" : _gridZoomLevel switch
        {
            0 => "View: Small icons",
            1 => "View: Medium icons",
            2 => "View: Large icons",
            _ => "View: Extra large icons",
        });
    }

    private void ViewToggle_Changed(object? sender, RoutedEventArgs e)
    {
        if (_syncingViewToggle) return;
        _details = ViewToggle.IsChecked == true;
        ApplyViewMode();
        SaveCurrentFolderViewMode();
        if (!_loadingPreferences) ApplyFilterAndSort(SelectedEntries().Select(entry => entry.FullPath).ToHashSet());
    }

    private void HideWindowsDisks_Click(object? sender, RoutedEventArgs e)
    {
        _hideWindowsDisks = HideWindowsDisksItem.IsChecked;
        SavePreferences();
        BuildSidebar();
    }

    private static string NormalizeFolderKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar);
        return trimmed.Length == 0 ? "/" : trimmed;
    }

    private static string SortKeyLabel(SortKey key) => key switch
    {
        SortKey.Modified => "Date modified",
        SortKey.Created => "Date created",
        SortKey.Accessed => "Date accessed",
        SortKey.Size => "Size",
        SortKey.Type => "Type",
        SortKey.Extension => "Extension",
        SortKey.NameLength => "Name length",
        _ => "Name",
    };

    private bool IsCurrentFolderCustomSort => _folderSorts.ContainsKey(NormalizeFolderKey(_currentPath));

    private SortKey ActiveSortKey
    {
        get
        {
            if (_folderSorts.TryGetValue(NormalizeFolderKey(_currentPath), out var custom) && Enum.TryParse<SortKey>(custom.Sort, out var key))
                return key;
            return _sortKey;
        }
    }

    private bool ActiveSortDescending =>
        _folderSorts.TryGetValue(NormalizeFolderKey(_currentPath), out var custom) ? custom.Descending : _sortDescending;

    private bool ActiveFoldersFirst =>
        _folderSorts.TryGetValue(NormalizeFolderKey(_currentPath), out var custom) ? custom.FoldersFirst : _foldersFirst;

    private void UpdateActiveSort(SortKey key, bool descending, bool foldersFirst)
    {
        var folderKey = NormalizeFolderKey(_currentPath);
        if (_folderSorts.ContainsKey(folderKey))
        {
            _folderSorts[folderKey] = new FolderSortPreference(key.ToString(), descending, foldersFirst);
        }
        else
        {
            _sortKey = key;
            _sortDescending = descending;
            _foldersFirst = foldersFirst;
        }
        SyncSortMenuState();
        SavePreferences();
        ApplyFilterAndSort(SelectedEntries().Select(entry => entry.FullPath).ToHashSet());
    }

    private void SyncSortMenuState()
    {
        var activeKey = ActiveSortKey;
        if (SortByNameItem is not null) SortByNameItem.IsChecked = activeKey == SortKey.Name;
        if (SortByModifiedItem is not null) SortByModifiedItem.IsChecked = activeKey == SortKey.Modified;
        if (SortByCreatedItem is not null) SortByCreatedItem.IsChecked = activeKey == SortKey.Created;
        if (SortByAccessedItem is not null) SortByAccessedItem.IsChecked = activeKey == SortKey.Accessed;
        if (SortBySizeItem is not null) SortBySizeItem.IsChecked = activeKey == SortKey.Size;
        if (SortByTypeItem is not null) SortByTypeItem.IsChecked = activeKey == SortKey.Type;
        if (SortByExtensionItem is not null) SortByExtensionItem.IsChecked = activeKey == SortKey.Extension;
        if (SortByNameLengthItem is not null) SortByNameLengthItem.IsChecked = activeKey == SortKey.NameLength;
        if (SortDescendingItem is not null) SortDescendingItem.IsChecked = ActiveSortDescending;
        if (FoldersFirstItem is not null) FoldersFirstItem.IsChecked = ActiveFoldersFirst;
        if (SortThisFolderOnlyItem is not null) SortThisFolderOnlyItem.IsChecked = IsCurrentFolderCustomSort;
        if (ShowExtensionsItem is not null) ShowExtensionsItem.IsChecked = _showExtensions;
    }

    private void SetSort(SortKey key)
    {
        var currentKey = ActiveSortKey;
        var nextDescending = currentKey == key ? !ActiveSortDescending : false;
        UpdateActiveSort(key, nextDescending, ActiveFoldersFirst);
    }

    private void SortMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string name } && Enum.TryParse<SortKey>(name, out var key))
            UpdateActiveSort(key, ActiveSortDescending, ActiveFoldersFirst);
    }

    private string? _resizeColTag;
    private double _resizeStartX, _resizeStartMod, _resizeStartSize, _resizeStartType;

    private void DetailsColGrip_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: string tag } grip || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        _resizeColTag = tag;
        _resizeStartX = e.GetPosition(DetailsHeaderGrid).X;
        _resizeStartMod = ModifiedColumnWidth.Value;
        _resizeStartSize = SizeColumnWidth.Value;
        _resizeStartType = TypeColumnWidth.Value;
        e.Pointer.Capture(grip);
        e.Handled = true;
    }

    private void DetailsColGrip_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_resizeColTag is null || sender is not Border grip || !e.GetCurrentPoint(grip).Properties.IsLeftButtonPressed) return;
        var dx = e.GetPosition(DetailsHeaderGrid).X - _resizeStartX;
        var totalWidth = DetailsHeaderGrid.Bounds.Width;
        const double minName = 120, minMod = 90, maxMod = 360, minSize = 64, maxSize = 240, minType = 72, maxType = 360;

        if (_resizeColTag == "Modified")
        {
            var maxAllowed = totalWidth > 0 ? Math.Min(maxMod, Math.Max(minMod, totalWidth - minName - _resizeStartSize - _resizeStartType)) : maxMod;
            ModifiedColumnWidth = new GridLength(Math.Clamp(_resizeStartMod - dx, minMod, maxAllowed));
        }
        else if (_resizeColTag == "Size")
        {
            var pair = _resizeStartMod + _resizeStartSize;
            var nextMod = Math.Clamp(_resizeStartMod + dx, minMod, Math.Min(maxMod, pair - minSize));
            var nextSize = Math.Clamp(pair - nextMod, minSize, maxSize);
            nextMod = Math.Clamp(pair - nextSize, minMod, maxMod);
            ModifiedColumnWidth = new GridLength(nextMod);
            SizeColumnWidth = new GridLength(nextSize);
        }
        else if (_resizeColTag == "Type")
        {
            var pair = _resizeStartSize + _resizeStartType;
            var nextSize = Math.Clamp(_resizeStartSize + dx, minSize, Math.Min(maxSize, pair - minType));
            var nextType = Math.Clamp(pair - nextSize, minType, maxType);
            nextSize = Math.Clamp(pair - nextType, minSize, maxSize);
            SizeColumnWidth = new GridLength(nextSize);
            TypeColumnWidth = new GridLength(nextType);
        }
        e.Handled = true;
    }

    private void DetailsColGrip_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_resizeColTag is null) return;
        _resizeColTag = null;
        e.Pointer.Capture(null);
        SavePreferences();
        e.Handled = true;
    }

    private void DetailsColGrip_DoubleTapped(object? sender, TappedEventArgs e)
    {
        ModifiedColumnWidth = new GridLength(150);
        SizeColumnWidth = new GridLength(90);
        TypeColumnWidth = new GridLength(150);
        SavePreferences();
        e.Handled = true;
    }

    private void HeaderSort_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name } && Enum.TryParse<SortKey>(name, out var key)) SetSort(key);
    }

    private void SortDescending_Click(object? sender, RoutedEventArgs e)
    {
        UpdateActiveSort(ActiveSortKey, SortDescendingItem.IsChecked, ActiveFoldersFirst);
    }

    private void FoldersFirst_Click(object? sender, RoutedEventArgs e)
    {
        UpdateActiveSort(ActiveSortKey, ActiveSortDescending, FoldersFirstItem.IsChecked);
    }

    private void SortThisFolderOnly_Click(object? sender, RoutedEventArgs e)
    {
        var folderKey = NormalizeFolderKey(_currentPath);
        if (SortThisFolderOnlyItem.IsChecked)
        {
            _folderSorts[folderKey] = new FolderSortPreference(ActiveSortKey.ToString(), ActiveSortDescending, ActiveFoldersFirst);
            SetStatus($"Sort settings apply only to “{TabTitle(_currentPath)}”");
        }
        else
        {
            _folderSorts.Remove(folderKey);
            SetStatus($"“{TabTitle(_currentPath)}” now uses default sort settings");
        }
        SyncSortMenuState();
        SavePreferences();
        ApplyFilterAndSort(SelectedEntries().Select(entry => entry.FullPath).ToHashSet());
    }

    private void ShowExtensions_Click(object? sender, RoutedEventArgs e) => SetShowExtensions(ShowExtensionsItem.IsChecked);

    private void SetShowExtensions(bool show)
    {
        _showExtensions = show;
        FileEntry.ShowFileExtensions = show;
        if (ShowExtensionsItem is not null) ShowExtensionsItem.IsChecked = show;
        foreach (var entry in _all) entry.NotifyDisplayNameChanged();
        SavePreferences();
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyFilterAndSort();

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { SearchBox.Text = ""; LeaveTextInput(SearchBox); e.Handled = true; }
        else if (e.Key is Key.Enter or Key.Down) { LeaveTextInput(SearchBox); e.Handled = true; }
    }

    // The path bar and the search box show the accent outline while they have focus. Esc leaves them; so does a click anywhere
    // else, because most of the window is not focusable and a click there would otherwise leave the focus (and the outline) behind.
    private void SearchBox_GotFocus(object? sender, RoutedEventArgs e) => SearchBorder.Classes.Set("focused", true);

    private void SearchBox_LostFocus(object? sender, RoutedEventArgs e) => SearchBorder.Classes.Set("focused", false);

    private void PathBox_LostFocus(object? sender, RoutedEventArgs e) => PathBorder.Classes.Set("focused", false);

    /// <summary>A click outside the path bar or the search bar makes it inactive again (the press still reaches what was clicked).</summary>
    private void DismissTextInputsOnClick(object? sender, PointerPressedEventArgs e)
    {
        var source = e.Source as Avalonia.Visual;
        bool Inside(Avalonia.Visual host) => source is not null
            && (ReferenceEquals(source, host) || Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(source).Contains(host));
        if (PathBox.IsKeyboardFocusWithin && !Inside(PathBorder))
        {
            PathBox.Text = _currentPath;     // left without Enter: the bar shows the open folder again
            LeaveTextInput(PathBox, keepFocusFor: source);
        }
        else if (SearchBox.IsKeyboardFocusWithin && !Inside(SearchBorder)) LeaveTextInput(SearchBox, keepFocusFor: source);
    }

    /// <summary>
    /// Takes the keyboard focus out of the path bar or the search bar. The file list takes it when it can; when it cannot (it is
    /// hidden, or another view covers it) the focus is cleared, so the box never stays active with its caret and outline.
    /// </summary>
    private void LeaveTextInput(TextBox box, Avalonia.Visual? keepFocusFor = null)
    {
        box.ClearSelection();
        // A click on another text box: that box takes the focus itself right after this tunnel handler.
        if (keepFocusFor is not null && (keepFocusFor is TextBox || Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(keepFocusFor).OfType<TextBox>().Any())) return;
        if (FilesList.IsEffectivelyVisible) FilesList.Focus();
        if (box.IsKeyboardFocusWithin) FocusManager?.Focus(null);
        if (box.IsKeyboardFocusWithin) Focus();
        if (ReferenceEquals(box, SearchBox)) SearchBorder.Classes.Set("focused", false);
        else PathBorder.Classes.Set("focused", false);
    }

    // ------------------------------------------------------------------ toolbar actions

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        if (_back.Count == 0) return;
        _forward.Add(_currentPath);
        var target = _back[^1];
        _back.RemoveAt(_back.Count - 1);
        Navigate(target, record: false, select: _currentPath);
    }

    private void Forward_Click(object? sender, RoutedEventArgs e)
    {
        if (_forward.Count == 0) return;
        _back.Add(_currentPath);
        var target = _forward[^1];
        _forward.RemoveAt(_forward.Count - 1);
        Navigate(target, record: false);
    }

    private void Up_Click(object? sender, RoutedEventArgs e)
    {
        if (Directory.GetParent(_currentPath)?.FullName is { } parent) Navigate(parent, select: _currentPath);
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e) { BuildSidebar(); _ = LoadEntriesAsync(); }

    private void PathBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { var target = PathBox.Text ?? ""; LeaveTextInput(PathBox); Navigate(target); e.Handled = true; }
        else if (e.Key == Key.Escape) { PathBox.Text = _currentPath; LeaveTextInput(PathBox); e.Handled = true; }
    }

    private void PathBox_GotFocus(object? sender, FocusChangedEventArgs e)
    {
        PathBorder.Classes.Set("focused", true);
        Dispatcher.UIThread.Post(() => PathBox.SelectAll());
    }

    // ------------------------------------------------------------------ selection and opening

    private List<FileEntry> SelectedEntries() =>
        FilesList.SelectedItems?.OfType<FileEntry>().ToList() ?? [];

    private void FilesList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateStatus();
        UpdatePickerState();
    }

    private void UpdateStatus()
    {
        var shown = (FilesList.ItemsSource as List<FileEntry>)?.Count ?? 0;
        var selected = SelectedEntries();
        if (selected.Count == 0)
        {
            StatusText.Text = $"{shown} item{(shown == 1 ? "" : "s")}";
            SelectionText.Text = "";
        }
        else
        {
            StatusText.Text = selected.Count == 1 ? selected[0].FullPath : $"{shown} items";
            var files = selected.Where(entry => !entry.IsDirectory).Sum(entry => entry.Size);
            SelectionText.Text = $"{selected.Count} selected" + (files > 0 ? $" · {FileEntry.FormatSize(files)}" : "");
        }
        UpdateTrashBar();
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void FilesList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        CancelSlowRename();
        if (e.Source is not Visual source || source.FindAncestorOfType<ListBoxItem>() is null) return;
        if (_inlineBox is not null) return;
        OpenSelected();
    }

    private void OpenSelected()
    {
        var selected = SelectedEntries();
        if (selected.Count == 1 && selected[0].IsDirectory) { Navigate(selected[0].FullPath); return; }
        if (_picker is not null) { AcceptPicker(); return; }
        foreach (var entry in selected.Where(entry => !entry.IsDirectory)) OpenFile(entry);
    }

    /// <summary>
    /// Opens a file with the default application for its type. When none is set, Voltrix's own apps take over: archives open in
    /// VoltArx and other text files are shown in XCU (the terminal).
    /// </summary>
    private async void OpenFile(FileEntry entry)
    {
        try
        {
            if (VoltrixApps.IsPackage(entry.FullPath))
            {
                ShowPackageInstaller(entry.FullPath);
                return;
            }
            if (RavenApps.CanRun(entry.FullPath))
            {
                RavenApps.Run(entry.FullPath);
                SetStatus($"Starting {entry.Name} with RAVEN");
                return;
            }
            if (VoltrixApps.IsArchive(entry.FullPath))
            {
                await OpenArchiveViewerAsync(entry.FullPath);
                return;
            }
            // Photos, videos and text open inside Filewave, like archives; "Open with" still offers every other application.
            if (TryOpenMediaViewer(entry.FullPath)) return;
            if (!VoltrixApps.IsProgram(entry.FullPath) && TryOpenHideLite(entry.FullPath)) return;
            var mime = await OpenWith.MimeTypeAsync(entry.FullPath);
            var handler = await OpenWith.DefaultAppAsync(mime);
            // The default application is started here, not through xdg-open: xdg-open runs its desktop entry exactly as written, and an
            // entry without a file argument (the one an AppImage writes for itself, for example) would start the app without the file.
            // Here the file is added to such a command, the same as in "Open with".
            if (handler.Length > 0 && await Task.Run(() => OpenWith.FindById(handler)) is { } defaultApp)
            {
                OpenWith.Launch(defaultApp, [entry.FullPath]);
                SetStatus($"Opened {entry.Name} with {defaultApp.Name}");
                return;
            }
            if (handler.Length == 0)
            {
                if (VoltrixApps.IsAudio(entry.FullPath) && VoltrixApps.MscExecutable() is not null)
                { VoltrixApps.OpenInMsc([entry.FullPath]); SetStatus($"Opened {entry.Name} with VoltMsc"); return; }
                if (VoltrixApps.LooksLikeText(entry.FullPath))
                { VoltrixApps.OpenInXcu(entry.FullPath); SetStatus($"Opened {entry.Name} with XCU"); return; }
            }
            FileOperations.Open(entry.FullPath);
            SetStatus($"Opened {entry.Name}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { ShowMessage("Could not open file", $"{entry.Name}: {ex.Message}"); }
    }

    // ------------------------------------------------------------------ context menu

    private MenuItem? _installPackageItem, _openWithItem, _openItem, _tabItem, _pinItem, _compressItem, _extractMenu, _splitItem, _mergeItem, _restoreItem, _restoreAllItem, _terminalItem, _cutItem, _copyItem, _pasteItem, _copyPathItem, _copyFullPathItem, _renameItem, _trashItem, _deleteItem, _propertiesItem;

    private void BuildContextMenu()
    {
        MenuItem Item(string header, Action action, string? gesture = null)
        {
            var item = new MenuItem { Header = header, InputGesture = gesture is null ? null : KeyGesture.Parse(gesture) };
            item.Click += (_, _) => action();
            return item;
        }
        _installPackageItem = Item("Install Package…", () => { if (SelectedEntries() is [{ IsDirectory: false } pkg] && VoltrixApps.IsPackage(pkg.FullPath)) ShowPackageInstaller(pkg.FullPath); });
        _openItem = Item("Open", OpenSelected);
        _openWithItem = new MenuItem { Header = "Open with" };
        _tabItem = Item("Open in new tab", () => { if (SelectedEntries() is [{ IsDirectory: true } folder]) NewTab(folder.FullPath); });
        _pinItem = Item("Pin to Places", PinSelectedFolders);
        _compressItem = Item("Compress files…", CompressSelected);
        _extractMenu = new MenuItem { Header = "Extractions" };
        _extractMenu.Items.Add(Item("Extract to…", () => ExtractSelected("to")));
        _extractMenu.Items.Add(Item("Extract here", () => ExtractSelected("here")));
        _extractMenu.Items.Add(Item("Extract here and delete", () => ExtractSelected("here-delete")));
        _extractMenu.Items.Add(new Separator());
        _extractMenu.Items.Add(Item("Test archive", () =>
        {
            if (SelectedEntries().FirstOrDefault(e => !e.IsDirectory && VoltrixApps.IsArchive(e.FullPath)) is { } a)
                _ = TestArchiveAsync(a.FullPath);
        }));
        _splitItem = Item("Split file…", SplitSelected);
        _mergeItem = Item("Merge files…", MergeSelected);
        _restoreItem = Item("Restore", () => _ = RestoreSelectedAsync());
        _restoreAllItem = Item("Restore all", () => _ = RestoreAllAsync());
        _terminalItem = Item("Open terminal here", () => OpenTerminalHere());
        _cutItem = Item("Cut", () => SetClipboard(cut: true), "Ctrl+X");
        _copyItem = Item("Copy", () => SetClipboard(cut: false), "Ctrl+C");
        _pasteItem = Item("Paste", () => _ = PasteAsync(), "Ctrl+V");
        _copyPathItem = Item("Copy path", () => CopyPathText(full: false), "Ctrl+Alt+C");
        _copyFullPathItem = Item("Copy full path", () => CopyPathText(full: true), "Ctrl+Shift+C");
        _renameItem = Item("Rename…", RenameSelected, "F2");
        _trashItem = Item("Move to Trash", () => _ = DeleteSelectedAsync(permanent: false), "Delete");
        _deleteItem = Item("Delete permanently…", () => _ = DeleteSelectedAsync(permanent: true), "Shift+Delete");
        _propertiesItem = Item("Properties", ShowProperties, "Alt+Return");

        var menu = new ContextMenu();
        menu.Items.Add(_installPackageItem);
        menu.Items.Add(_restoreItem);
        menu.Items.Add(_restoreAllItem);
        menu.Items.Add(_openItem);
        menu.Items.Add(_openWithItem);
        menu.Items.Add(_tabItem);
        menu.Items.Add(_pinItem);
        menu.Items.Add(_compressItem);
        menu.Items.Add(_extractMenu);
        menu.Items.Add(_splitItem);
        menu.Items.Add(_mergeItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_cutItem);
        menu.Items.Add(_copyItem);
        menu.Items.Add(_pasteItem);
        menu.Items.Add(_copyPathItem);
        menu.Items.Add(_copyFullPathItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_renameItem);
        menu.Items.Add(_trashItem);
        menu.Items.Add(_deleteItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("New folder", () => NewItem(folder: true), "Ctrl+Shift+N"));
        menu.Items.Add(Item("New empty file", () => NewItem(folder: false)));
        menu.Items.Add(_terminalItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(_propertiesItem);
        menu.Opening += (_, _) =>
        {
            var selected = SelectedEntries();
            var any = selected.Count > 0;
            var inTrash = IsSameOrInside(_currentPath, TrashFiles);
            var allArchives = any && selected.All(entry => !entry.IsDirectory && VoltrixApps.IsArchive(entry.FullPath));
            _installPackageItem!.IsVisible = !inTrash && selected is [{ IsDirectory: false } pkg] && VoltrixApps.IsPackage(pkg.FullPath);
            _restoreItem!.IsVisible = inTrash;
            _restoreItem!.IsEnabled = inTrash && any && !_jobBusy;
            _restoreAllItem!.IsVisible = inTrash;
            _restoreAllItem!.IsEnabled = inTrash && _all.Count > 0 && !_jobBusy;
            _openItem!.IsEnabled = any;
            RefreshOpenWith(selected);
            _tabItem!.IsEnabled = selected is [{ IsDirectory: true }];
            _pinItem!.IsEnabled = selected.Any(entry => entry.IsDirectory && !CurrentPlaces().Contains(entry.FullPath));
            _compressItem!.IsEnabled = any && !inTrash;
            _extractMenu!.IsVisible = !inTrash && allArchives;
            var allFiles = any && selected.All(entry => !entry.IsDirectory);
            _splitItem!.IsVisible = !inTrash && selected is [{ IsDirectory: false }];
            _splitItem!.IsEnabled = !_jobBusy;
            var canMergeSingle = selected is [{ IsDirectory: false } singlePart] && FileOperations.DetectSplitSeries(singlePart.FullPath) is not null;
            _mergeItem!.IsVisible = !inTrash && allFiles && (selected.Count >= 2 || canMergeSingle);
            _mergeItem!.IsEnabled = !_jobBusy;
            _cutItem!.IsEnabled = _copyItem!.IsEnabled = any;
            _renameItem!.IsEnabled = selected.Count == 1;
            _trashItem!.IsEnabled = any && !inTrash;
            _deleteItem!.IsEnabled = any;
            _pasteItem!.IsEnabled = _clipboard.Count > 0;
            _propertiesItem!.IsEnabled = true;
        };
        FilesList.ContextMenu = menu;
    }

    private void CompressSelected()
    {
        var paths = SelectedEntries().Select(e => e.FullPath).ToList();
        if (paths.Count == 0) return;
        _ = ShowCompressWindowAsync(paths);
    }

    private void ExtractSelected(string mode)
    {
        var archives = SelectedEntries()
            .Where(e => !e.IsDirectory && VoltrixApps.IsArchive(e.FullPath))
            .Select(e => e.FullPath)
            .ToList();
        if (archives.Count == 0) return;
        var extractMode = mode switch
        {
            "here" => VoltArx.Views.ExtractMode.ExtractHere,
            "here-delete" => VoltArx.Views.ExtractMode.ExtractHereAndDelete,
            _ => VoltArx.Views.ExtractMode.ExtractTo,
        };
        _ = ShowExtractWindowAsync(archives, extractMode);
    }

    // ------------------------------------------------------------------ file operations

    /// <summary>
    /// Puts the path of the selected items (or of the folder being shown when nothing is selected) on the clipboard, one per line.
    /// Short form: relative to the home folder ("Downloads/path/"); full form: "/home/you/Downloads/path/". Folders end with '/'.
    /// Items outside the home folder have no short form, so they are copied in full.
    /// </summary>
    private void CopyPathText(bool full)
    {
        var selected = SelectedEntries();
        var items = selected.Count > 0 ? selected.Select(entry => (entry.FullPath, entry.IsDirectory)).ToList() : [(_currentPath, true)];
        var text = string.Join('\n', items.Select(item => FormatPath(item.FullPath, item.IsDirectory, full)));
        _clipboard = [];       // the system clipboard now holds text, so a pending cut/copy of files must not paste any more
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) _ = clipboard.SetTextAsync(text);
        SetStatus($"Copied {(full ? "full path" : "path")}{(items.Count == 1 ? "" : "s")}: {(items.Count == 1 ? text : items.Count + " items")}");
    }

    internal static string FormatPath(string path, bool directory, bool full)
    {
        var home = Home.TrimEnd('/');
        var text = path;
        if (!full)
        {
            if (path == home) text = "~";
            else if (path.StartsWith(home + "/", StringComparison.Ordinal)) text = path[(home.Length + 1)..];
        }
        return directory && !text.EndsWith('/') ? text + "/" : text;
    }

    private void SetClipboard(bool cut)
    {
        var selected = SelectedEntries();
        if (selected.Count == 0) return;
        _clipboard = selected.Select(entry => entry.FullPath).ToList();
        _clipboardCut = cut;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            _ = clipboard.SetTextAsync(string.Join('\n', _clipboard));
        SetStatus($"{(cut ? "Cut" : "Copied")} {_clipboard.Count} item{(_clipboard.Count == 1 ? "" : "s")}");
    }

    private async Task RunOperationAsync(string verb, Func<CancellationToken, List<string>> work, Action<List<string>>? after = null)
    {
        SetStatus(verb + "…");
        var errors = new List<string>();
        List<string> produced = [];
        try
        {
            produced = await Task.Run(() =>
            {
                try { return work(CancellationToken.None); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException)
                { errors.Add(ex.Message); return []; }
            });
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        await LoadEntriesAsync();
        after?.Invoke(produced);
        if (errors.Count > 0) ShowMessage($"{verb} failed", string.Join("\n", errors.Distinct()));
        else SetStatus(verb + " finished");
    }

    private async Task PasteAsync()
    {
        if (_clipboard.Count == 0) return;
        var sources = _clipboard.ToList();
        var cut = _clipboardCut;
        await TransferAsync(sources, _currentPath, cut);
        if (cut) { _clipboard = []; _clipboardCut = false; }
    }

    /// <summary>Copies or moves <paramref name="sources"/> into <paramref name="target"/> (paste and drag and drop share this).</summary>
    private async Task TransferAsync(List<string> sources, string target, bool move)
    {
        var toTrash = target == TrashFiles;
        if (toTrash) { await RunJobAsync("Moving to Trash…", JobKind.Trash, sources, target); return; }
        await RunJobAsync(move ? "Moving…" : "Copying…", move ? JobKind.Move : JobKind.Copy, sources, target);
    }

    private async Task DeleteSelectedAsync(bool permanent)
    {
        var selected = SelectedEntries();
        if (selected.Count == 0) return;
        var inTrash = IsSameOrInside(_currentPath, TrashFiles);
        permanent |= inTrash;
        var paths = selected.Select(entry => entry.FullPath).ToList();
        if (permanent)
        {
            var noun = paths.Count == 1 ? $"“{selected[0].Name}”" : $"{paths.Count} items";
            var confirmed = await ConfirmAsync("Delete permanently?", $"{noun} will be deleted for good. This cannot be undone.", "Delete");
            if (!confirmed) return;
        }
        await RunJobAsync(permanent ? "Deleting…" : "Moving to Trash…", permanent ? JobKind.Delete : JobKind.Trash, paths, string.Empty);
    }

    private void RenameSelected()
    {
        var selected = SelectedEntries();
        if (selected.Count != 1) return;
        var entry = selected[0];
        // F2 and the menu rename in place when the item is on screen; the dialog is the fallback.
        if (FilesList.ContainerFromItem(entry) is ListBoxItem container && container.IsEffectivelyVisible)
        {
            BeginInlineRename(entry, container);
            return;
        }
        ShowPrompt("Rename", null, entry.Name, "Rename", name => ApplyRename(entry, name), selectStem: !entry.IsDirectory);
    }

    /// <summary>Renames the item; returns an error message to show, or null when it worked (or nothing changed).</summary>
    private string? ApplyRename(FileEntry entry, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Contains('/') || name is "." or "..") return "That name is not valid.";
        if (name == entry.Name) return null;
        var destination = Path.Combine(Path.GetDirectoryName(entry.FullPath)!, name);
        if (FileOperations.Exists(destination)) return "An item with that name already exists.";
        try { FileOperations.Move(entry.FullPath, destination); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
        _pendingSelect = destination;
        _ = LoadEntriesAsync();
        return null;
    }

    private void NewItem(bool folder)
    {
        var suggestion = Path.GetFileName(FileOperations.UniquePath(_currentPath, folder ? "New folder" : "New file.txt"));
        ShowPrompt(folder ? "New folder" : "New file", null, suggestion, "Create", name =>
        {
            name = name.Trim();
            if (name.Length == 0 || name.Contains('/') || name is "." or "..") return "That name is not valid.";
            var destination = Path.Combine(_currentPath, name);
            if (FileOperations.Exists(destination)) return "An item with that name already exists.";
            try
            {
                if (folder) Directory.CreateDirectory(destination);
                else File.WriteAllBytes(destination, []);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ex.Message; }
            _pendingSelect = destination;
            _ = LoadEntriesAsync();
            return null;
        }, selectStem: !folder);
    }

    private void NewFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (IsSameOrInside(_currentPath, TrashFiles))
        {
            _ = EmptyTrashAsync();
            return;
        }
        NewItem(folder: true);
    }

    private void RestoreSelected_Click(object? sender, RoutedEventArgs e) => _ = RestoreSelectedAsync();
    private void RestoreAll_Click(object? sender, RoutedEventArgs e) => _ = RestoreAllAsync();
    private void EmptyTrashBtn_Click(object? sender, RoutedEventArgs e) => _ = EmptyTrashAsync();

    private async Task RestoreSelectedAsync()
    {
        if (!IsSameOrInside(_currentPath, TrashFiles)) return;
        var selected = SelectedEntries().Select(e => e.FullPath).ToList();
        if (selected.Count == 0) return;
        await RestoreTrashPathsAsync(selected);
    }

    private async Task RestoreAllAsync()
    {
        if (!IsSameOrInside(_currentPath, TrashFiles)) return;
        if (!Directory.Exists(TrashFiles)) { SetStatus("Trash is empty"); return; }
        List<string> paths;
        try { paths = Directory.EnumerateFileSystemEntries(TrashFiles).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Can't read Trash", ex.Message);
            return;
        }
        if (paths.Count == 0) { SetStatus("Trash is empty"); return; }
        await RestoreTrashPathsAsync(paths);
    }

    private async Task RestoreTrashPathsAsync(IReadOnlyList<string> trashPaths)
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        if (trashPaths.Count == 0) return;

        _jobBusy = true;
        UpdateTrashBar();
        var errors = new List<string>();
        var restoredCount = 0;
        SetStatus(trashPaths.Count == 1 ? "Restoring item…" : $"Restoring {trashPaths.Count} items…");
        try
        {
            await Task.Run(() =>
            {
                foreach (var trashPath in trashPaths)
                {
                    var name = Path.GetFileName(trashPath.TrimEnd('/'));
                    try
                    {
                        if (!FileOperations.Exists(trashPath)) { errors.Add($"{name} is no longer in Trash"); continue; }
                        FileOperations.RestoreFromTrash(trashPath);
                        restoredCount++;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        errors.Add($"{name}: {ex.Message}");
                    }
                }
            });
        }
        finally
        {
            _jobBusy = false;
            UpdateTrashBar();
        }

        await LoadEntriesAsync();
        if (errors.Count > 0) ShowMessage("Restore failed", string.Join("\n", errors.Distinct()));
        else SetStatus(restoredCount == 1 ? "Restored 1 item" : $"Restored {restoredCount} items");
    }

    private async Task UndoDeleteAsync()
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        if (_deleteUndo.Count == 0) { SetStatus("Nothing to undo"); return; }

        var entry = _deleteUndo.Pop();
        _jobBusy = true;
        UpdateTrashBar();
        var errors = new List<string>();
        var restored = new List<TrashedItem>();
        SetStatus("Undoing delete…");
        try
        {
            await Task.Run(() =>
            {
                for (var i = entry.Items.Count - 1; i >= 0; i--)
                {
                    var item = entry.Items[i];
                    var name = Path.GetFileName(item.OriginalPath.TrimEnd('/'));
                    try
                    {
                        if (!FileOperations.Exists(item.TrashFilePath))
                        {
                            errors.Add($"{name} is no longer in Trash");
                            continue;
                        }
                        var restoredPath = FileOperations.RestoreFromTrash(item.TrashFilePath, item.OriginalPath);
                        restored.Add(new TrashedItem(restoredPath, item.TrashFilePath));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        errors.Add($"{name}: {ex.Message}");
                    }
                }
            });
        }
        finally
        {
            _jobBusy = false;
            UpdateTrashBar();
        }

        if (restored.Count > 0)
        {
            restored.Reverse();
            _deleteRedo.Push(new TrashUndoEntry(restored));
        }

        await LoadEntriesAsync();
        if (restored.Count > 0)
        {
            var restoredSet = restored.Select(r => r.OriginalPath).ToHashSet(StringComparer.Ordinal);
            var inCurrent = (FilesList.ItemsSource as List<FileEntry> ?? []).Where(e => restoredSet.Contains(e.FullPath)).ToList();
            if (inCurrent.Count > 0)
            {
                FilesList.SelectedItems?.Clear();
                foreach (var e in inCurrent) FilesList.SelectedItems?.Add(e);
                FilesList.ScrollIntoView(inCurrent[0]);
            }
        }
        if (errors.Count > 0) ShowMessage("Undo delete failed", string.Join("\n", errors.Distinct()));
        else SetStatus(restored.Count == 1 ? $"Restored {Path.GetFileName(restored[0].OriginalPath)}" : $"Restored {restored.Count} items");
    }

    private async Task RedoDeleteAsync()
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        if (_deleteRedo.Count == 0) { SetStatus("Nothing to redo"); return; }

        var entry = _deleteRedo.Pop();
        _jobBusy = true;
        UpdateTrashBar();
        var errors = new List<string>();
        var retrash = new List<TrashedItem>();
        SetStatus("Redoing delete…");
        try
        {
            await Task.Run(() =>
            {
                foreach (var item in entry.Items)
                {
                    var name = Path.GetFileName(item.OriginalPath.TrimEnd('/'));
                    try
                    {
                        if (!FileOperations.Exists(item.OriginalPath))
                        {
                            errors.Add($"{name} no longer exists");
                            continue;
                        }
                        var rec = FileOperations.TrashWithRecord(item.OriginalPath);
                        retrash.Add(new TrashedItem(rec.OriginalPath, rec.TrashFilePath));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        errors.Add($"{name}: {ex.Message}");
                    }
                }
            });
        }
        finally
        {
            _jobBusy = false;
            UpdateTrashBar();
        }

        if (retrash.Count > 0)
            _deleteUndo.Push(new TrashUndoEntry(retrash));

        await LoadEntriesAsync();
        if (errors.Count > 0) ShowMessage("Redo delete failed", string.Join("\n", errors.Distinct()));
        else SetStatus(retrash.Count == 1 ? $"Moved {Path.GetFileName(retrash[0].OriginalPath)} back to Trash" : $"Moved {retrash.Count} items back to Trash");
    }

    private async Task EmptyTrashAsync()
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        if (!Directory.Exists(TrashFiles))
        {
            SetStatus("Trash is already empty");
            return;
        }
        List<string> paths;
        try { paths = Directory.EnumerateFileSystemEntries(TrashFiles).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowMessage("Can't read Trash", ex.Message);
            return;
        }
        if (paths.Count == 0)
        {
            SetStatus("Trash is already empty");
            return;
        }
        var noun = paths.Count == 1 ? "1 item" : $"{paths.Count} items";
        var confirmed = await ConfirmAsync("Empty Trash?", $"Permanently delete {noun} in Trash? This cannot be undone.", "Empty Trash");
        if (!confirmed) return;

        var trashInfo = Path.Combine(Path.GetDirectoryName(TrashFiles) ?? "", "info");
        var targets = new List<string>(paths);
        if (Directory.Exists(trashInfo))
        {
            try
            {
                foreach (var info in Directory.EnumerateFiles(trashInfo, "*.trashinfo"))
                    targets.Add(info);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        _jobBusy = true;
        _jobCts = new CancellationTokenSource();
        var token = _jobCts.Token;
        _jobBytesDone = 0;
        _jobBytesTotal = 0;
        _jobItemsDone = 0;
        _jobItemsTotal = paths.Count;
        _jobCurrent = "Emptying Trash…";
        ShowProgressCard("Emptying Trash…");
        string? error = null;
        var cancelled = false;
        try
        {
            var needsElevation = false;
            await Task.Run(() =>
            {
                foreach (var p in targets)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        FileOperations.Delete(p);
                        if (p.StartsWith(TrashFiles, StringComparison.Ordinal))
                            Interlocked.Increment(ref _jobItemsDone);
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                    {
                        needsElevation = true;
                    }
                }
            }, token);

            if (needsElevation)
            {
                _jobCurrent = "Clearing protected Trash items (Force-Bypass)…";
                var (ok, err) = await EmptyTrashDirElevatedAsync(token);
                if (!ok) error = err;
                else _jobItemsDone = paths.Count;
            }
            else
            {
                _jobItemsDone = paths.Count;
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = ex.Message;
        }
        finally
        {
            HideProgressCard();
            _jobBusy = false;
            _jobCts?.Dispose();
            _jobCts = null;
        }

        await LoadEntriesAsync();
        if (cancelled) SetStatus("Emptying Trash cancelled");
        else if (!string.IsNullOrWhiteSpace(error)) ShowMessage("Emptying Trash failed", error);
        else SetStatus("Trash emptied");
    }

    private static readonly HashSet<string> ProtectedSystemRoots = new(StringComparer.Ordinal)
    {
        "/", "/bin", "/boot", "/dev", "/etc", "/home", "/lib", "/lib64",
        "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var"
    };

    private static bool IsSafeForceBypassTarget(string fullPath)
    {
        var normalized = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar);
        if (string.IsNullOrEmpty(normalized)) return false;
        if (ProtectedSystemRoots.Contains(normalized)) return false;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd(Path.DirectorySeparatorChar);
        if (!string.IsNullOrEmpty(home) && string.Equals(normalized, home, StringComparison.Ordinal)) return false;
        return true;
    }

    private static string ShellQuote(string s) => "'" + s.Replace("'", "'\"'\"'") + "'";

    private static async Task<(bool Ok, string Error)> RunElevatedShellAsync(string shellCommand, CancellationToken token)
    {
        string program;
        List<string> args;
        if (HasTool("sudo"))
        {
            var test = await RunToolAsync(TimeSpan.FromSeconds(3), "sudo", "-n", "true");
            token.ThrowIfCancellationRequested();
            if (test.Code == 0)
            {
                program = "sudo";
                args = ["-n", "sh", "-c", shellCommand];
            }
            else if (HasTool("pkexec"))
            {
                program = "pkexec";
                args = ["sh", "-c", shellCommand];
            }
            else
            {
                program = "sudo";
                args = ["sh", "-c", shellCommand];
            }
        }
        else if (HasTool("pkexec"))
        {
            program = "pkexec";
            args = ["sh", "-c", shellCommand];
        }
        else if (HasTool("su"))
        {
            program = "su";
            args = ["-c", shellCommand, "root"];
        }
        else
        {
            return (false, "No privilege elevation tool (sudo, pkexec, or su) is available.");
        }

        var start = new System.Diagnostics.ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = System.Diagnostics.Process.Start(start);
        if (process is null) return (false, $"Could not start {program}.");
        using var killReg = token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { } });
        var stdoutTask = process.StandardOutput.ReadToEndAsync(token);
        var stderrTask = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        var stderr = (await stderrTask).Trim();
        var stdout = (await stdoutTask).Trim();
        if (process.ExitCode == 0) return (true, "");
        return (false, !string.IsNullOrWhiteSpace(stderr) ? stderr : (!string.IsNullOrWhiteSpace(stdout) ? stdout : $"{program} exited with code {process.ExitCode}."));
    }

    /// <summary>
    /// Force-Bypass elevated Empty Trash: clears Trash/files and Trash/info in-place
    /// without passing thousands of individual filenames on the command line (avoids MAX_ARG_STRLEN).
    /// </summary>
    private static async Task<(bool Ok, string Error)> EmptyTrashDirElevatedAsync(CancellationToken token)
    {
        var trashRoot = Path.GetFullPath(Path.GetDirectoryName(TrashFiles) ?? TrashFiles).TrimEnd(Path.DirectorySeparatorChar);
        var filesDir = Path.GetFullPath(TrashFiles).TrimEnd(Path.DirectorySeparatorChar);
        var infoDir = Path.Combine(trashRoot, "info");
        if (!IsSafeForceBypassTarget(filesDir) || !IsSafeForceBypassTarget(infoDir))
            return (false, $"Refusing to clear unsafe Trash directory: {filesDir}");

        var qFiles = ShellQuote(filesDir);
        var qInfo = ShellQuote(infoDir);
        var cmd =
            $"for d in {qFiles} {qInfo}; do " +
            "if [ -d \"$d\" ]; then " +
            "chattr -i -a -R -- \"$d\" 2>/dev/null || true; " +
            "chmod -R u+rwX -- \"$d\" 2>/dev/null || true; " +
            "find \"$d\" -mindepth 1 -maxdepth 1 -exec rm -rf -- {} +; " +
            "fi; done";
        return await RunElevatedShellAsync(cmd, token);
    }

    /// <summary>
    /// Force-Bypass elevated deletion: strips immutable/append flags (chattr -i -a),
    /// unlocks permissions (chmod u+rwX), and removes protected/root-owned files or directories.
    /// Chunks large path lists to avoid Linux MAX_ARG_STRLEN limits.
    /// </summary>
    private static async Task<(bool Ok, string Error)> ForceBypassDeleteElevatedAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        var safePaths = new List<string>(paths.Count);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var full = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar);
            if (!IsSafeForceBypassTarget(full))
                return (false, $"Refusing to delete protected system root: {full}");
            safePaths.Add(full);
        }
        if (safePaths.Count == 0) return (true, "");

        const int chunkSize = 40;
        for (var i = 0; i < safePaths.Count; i += chunkSize)
        {
            var chunk = safePaths.Skip(i).Take(chunkSize);
            var quoted = string.Join(' ', chunk.Select(ShellQuote));
            var cmd = $"chattr -i -a -R -- {quoted} 2>/dev/null || true; chmod -R u+rwX -- {quoted} 2>/dev/null || true; rm -rf -- {quoted}";
            var (ok, err) = await RunElevatedShellAsync(cmd, token);
            if (!ok) return (false, err);
        }
        return (true, "");
    }

    /// <summary>
    /// Force-Bypass elevated move-to-Trash: strips immutable/append flags, unlocks permissions,
    /// moves the protected item into Trash/files with a valid .trashinfo entry, and chowns it to the current user.
    /// </summary>
    private static async Task<(bool Ok, string Error, string OriginalPath, string TrashFilePath)> ForceBypassTrashElevatedAsync(string source, CancellationToken token)
    {
        var full = Path.GetFullPath(source).TrimEnd(Path.DirectorySeparatorChar);
        if (!IsSafeForceBypassTarget(full))
            return (false, $"Refusing to trash protected system root: {full}", full, "");

        var trashRoot = Path.GetFullPath(Path.GetDirectoryName(TrashFiles) ?? TrashFiles).TrimEnd(Path.DirectorySeparatorChar);
        var filesDir = Path.Combine(trashRoot, "files");
        var infoDir = Path.Combine(trashRoot, "info");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(infoDir);

        var baseName = Path.GetFileName(full);
        var destPath = FileOperations.UniquePath(filesDir, baseName);
        var trashName = Path.GetFileName(destPath);
        var infoPath = Path.Combine(infoDir, trashName + ".trashinfo");

        var encodedPath = string.Join('/', full.Split('/').Select(Uri.EscapeDataString));
        var deletionDate = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        await File.WriteAllTextAsync(infoPath, $"[Trash Info]\nPath={encodedPath}\nDeletionDate={deletionDate}\n", token);

        var uid = (await RunToolAsync(TimeSpan.FromSeconds(2), "id", "-u")).Output.Trim();
        var gid = (await RunToolAsync(TimeSpan.FromSeconds(2), "id", "-g")).Output.Trim();
        var ownerClause = !string.IsNullOrEmpty(uid) && !string.IsNullOrEmpty(gid)
            ? $" && chown -R {uid}:{gid} -- {ShellQuote(destPath)} 2>/dev/null || true"
            : "";

        var qSrc = ShellQuote(full);
        var qDst = ShellQuote(destPath);
        var cmd = $"chattr -i -a -R -- {qSrc} 2>/dev/null || true; chmod -R u+rwX -- {qSrc} 2>/dev/null || true; mv -f -- {qSrc} {qDst}{ownerClause}";
        var (ok, err) = await RunElevatedShellAsync(cmd, token);
        if (!ok)
        {
            try { if (File.Exists(infoPath)) File.Delete(infoPath); } catch { }
            return (false, err, full, "");
        }
        return (true, "", full, destPath);
    }

    private static async Task<(bool Ok, string Error)> DeleteTrashPathsElevatedAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        var trashRoot = Path.GetFullPath(Path.GetDirectoryName(TrashFiles) ?? TrashFiles).TrimEnd(Path.DirectorySeparatorChar);
        var trashFilesFull = Path.GetFullPath(TrashFiles).TrimEnd(Path.DirectorySeparatorChar);
        var trashInfoFull = Path.Combine(trashRoot, "info");
        var safePaths = new List<string>(paths.Count);
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var full = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar);
            var insideFiles = full.StartsWith(trashFilesFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            var insideInfo = full.StartsWith(trashInfoFull + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            if (!insideFiles && !insideInfo)
                return (false, $"Refusing to delete path outside Trash: {full}");
            safePaths.Add(full);
        }
        if (safePaths.Count == 0) return (true, "");

        var quoted = string.Join(' ', safePaths.Select(ShellQuote));
        var cmd = $"chattr -i -a -R -- {quoted} 2>/dev/null || true; chmod -R u+rwX -- {quoted} 2>/dev/null || true; rm -rf -- {quoted}";
        return await RunElevatedShellAsync(cmd, token);
    }

    private void OpenTerminalHere()
    {
        var selected = SelectedEntries();
        var directory = selected.Count == 1 && selected[0].IsDirectory ? selected[0].FullPath : _currentPath;
        try { FileOperations.OpenTerminal(directory); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        { ShowMessage("Could not open a terminal", ex.Message); }
    }

    // ------------------------------------------------------------------ dialogs

    private void ShowMessage(string title, string message)
    {
        DialogTitle.Text = title;
        SetDialogBody(message, null, null);
        DialogCancel.IsVisible = false;
        DialogOk.Content = "OK";
        _dialogAccept = () => true;
        DialogLayer.IsVisible = true;
        DialogOk.Focus();
    }

    private Task<bool> ConfirmAsync(string title, string message, string okText)
    {
        var completion = new TaskCompletionSource<bool>();
        DialogTitle.Text = title;
        SetDialogBody(message, null, null);
        DialogCancel.IsVisible = true;
        DialogOk.Content = okText;
        _dialogAccept = () => { completion.TrySetResult(true); return true; };
        _dialogCancelled = () => completion.TrySetResult(false);
        DialogLayer.IsVisible = true;
        DialogOk.Focus();
        return completion.Task;
    }

    private Action? _dialogCancelled;
    private Func<string, string?>? _promptAccept;

    private void ShowPrompt(string title, string? message, string initial, string okText, Func<string, string?> accept, bool selectStem = false)
    {
        DialogTitle.Text = title;
        SetDialogBody(message, initial, null);
        DialogCancel.IsVisible = true;
        DialogOk.Content = okText;
        _promptAccept = accept;
        _dialogAccept = () =>
        {
            var error = accept(DialogInput.Text ?? "");
            if (error is null) return true;
            DialogMessage.Text = error;
            DialogMessage.IsVisible = true;
            DialogMessage.Foreground = new SolidColorBrush(Color.Parse("#FF7B72"));
            return false;
        };
        DialogLayer.IsVisible = true;
        DialogInput.Focus();
        var stem = selectStem && initial.LastIndexOf('.') > 0 ? initial.LastIndexOf('.') : initial.Length;
        DialogInput.SelectionStart = 0;
        DialogInput.SelectionEnd = stem;
    }

    private void SetDialogBody(string? message, string? input, IEnumerable<Control>? details)
    {
        DialogMessage.Foreground = (IBrush)Res("MutedBrush")!;
        DialogMessage.Text = message ?? "";
        DialogMessage.IsVisible = !string.IsNullOrEmpty(message);
        DialogInput.IsVisible = input is not null;
        if (input is not null) DialogInput.Text = input;
        DialogDetails.Children.Clear();
        DialogDetails.IsVisible = details is not null;
        if (details is not null) foreach (var control in details) DialogDetails.Children.Add(control);
        _dialogCancelled = null;
        _promptAccept = null;
    }

    private void CloseDialog()
    {
        DialogLayer.IsVisible = false;
        _dialogAccept = null;
        _sizeCancel?.Cancel();
        FilesList.Focus();
    }

    private void DialogOk_Click(object? sender, RoutedEventArgs e)
    {
        if (_dialogAccept is null || _dialogAccept()) CloseDialog();
    }

    private void DialogCancel_Click(object? sender, RoutedEventArgs e)
    {
        _dialogCancelled?.Invoke();
        CloseDialog();
    }

    private void DialogInput_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { DialogOk_Click(null, e); e.Handled = true; }
    }

    private static Control PropertyRow(string label, string value, out TextBlock valueBlock)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("110,*"), ColumnSpacing = 10 };
        grid.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#8B8B99")) });
        valueBlock = new TextBlock { Text = value, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(valueBlock, 1);
        grid.Children.Add(valueBlock);
        return grid;
    }

    private void ShowProperties()
    {
        var selected = SelectedEntries();
        var rows = new List<Control>();
        TextBlock sizeBlock;
        _sizeCancel?.Cancel();
        _sizeCancel = new CancellationTokenSource();
        var token = _sizeCancel.Token;
        string title;

        if (selected.Count <= 1)
        {
            var path = selected.Count == 1 ? selected[0].FullPath : _currentPath;
            var entry = selected.Count == 1 ? selected[0] : new FileEntry(_currentPath);
            title = entry.Name;
            rows.Add(PropertyRow("Name", entry.Name, out _));
            rows.Add(PropertyRow("Type", entry.TypeText, out _));
            rows.Add(PropertyRow("Location", Path.GetDirectoryName(path) ?? "/", out _));
            rows.Add(PropertyRow("Size", entry.IsDirectory ? "Calculating…" : $"{FileEntry.FormatSize(entry.Size)} ({entry.Size:N0} bytes)", out sizeBlock));
            rows.Add(PropertyRow("Modified", entry.ModifiedText, out _));
            try
            {
                var mode = File.GetUnixFileMode(path);
                rows.Add(PropertyRow("Permissions", FormatMode(mode), out _));
                if (new FileInfo(path).LinkTarget is { } link) rows.Add(PropertyRow("Link target", link, out _));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
            if (entry.IsDirectory)
                _ = Task.Run(() => FileOperations.DirectorySize(path, token)).ContinueWith(task =>
                {
                    if (!task.IsCompletedSuccessfully) return;
                    Dispatcher.UIThread.Post(() => sizeBlock.Text = $"{FileEntry.FormatSize(task.Result)} ({task.Result:N0} bytes)");
                }, TaskScheduler.Default);
        }
        else
        {
            title = $"{selected.Count} items";
            rows.Add(PropertyRow("Selection", $"{selected.Count} items", out _));
            rows.Add(PropertyRow("Location", _currentPath, out _));
            rows.Add(PropertyRow("Total size", "Calculating…", out sizeBlock));
            var paths = selected.Select(entry => (entry.FullPath, entry.IsDirectory, entry.Size)).ToList();
            _ = Task.Run(() => paths.Sum(item => item.IsDirectory ? FileOperations.DirectorySize(item.FullPath, token) : item.Size)).ContinueWith(task =>
            {
                if (!task.IsCompletedSuccessfully) return;
                Dispatcher.UIThread.Post(() => sizeBlock.Text = $"{FileEntry.FormatSize(task.Result)} ({task.Result:N0} bytes)");
            }, TaskScheduler.Default);
        }

        DialogTitle.Text = title;
        SetDialogBody(null, null, rows);
        DialogCancel.IsVisible = false;
        DialogOk.Content = "Close";
        _dialogAccept = () => true;
        DialogLayer.IsVisible = true;
        DialogOk.Focus();
    }

    private static string FormatMode(UnixFileMode mode)
    {
        var text = new char[9];
        var flags = new[] { UnixFileMode.UserRead, UnixFileMode.UserWrite, UnixFileMode.UserExecute, UnixFileMode.GroupRead, UnixFileMode.GroupWrite,
            UnixFileMode.GroupExecute, UnixFileMode.OtherRead, UnixFileMode.OtherWrite, UnixFileMode.OtherExecute };
        for (var i = 0; i < 9; i++) text[i] = mode.HasFlag(flags[i]) ? "rwx"[i % 3] : '-';
        return new string(text);
    }

    // ------------------------------------------------------------------ keyboard

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_internalDrag is not null && e.Key == Key.Escape) { CancelInternalDrag(); e.Handled = true; return; }
        // Esc always leaves the path bar and the search bar, before the text box or any other shortcut can take the key.
        if (e.Key == Key.Escape && PathBox.IsKeyboardFocusWithin) { PathBox.Text = _currentPath; LeaveTextInput(PathBox); e.Handled = true; return; }
        if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin) { SearchBox.Text = ""; LeaveTextInput(SearchBox); e.Handled = true; return; }
        if (SplitLayer.IsVisible)
        {
            if (e.Key == Key.Escape) { SplitCancel_Click(null, e); e.Handled = true; }
            else if (e.Key == Key.Enter && SplitStartBtn.IsEnabled) { SplitStart_Click(null, e); e.Handled = true; }
            return;
        }
        if (MergeLayer.IsVisible)
        {
            if (e.Key == Key.Escape) { MergeCancel_Click(null, e); e.Handled = true; }
            else if (e.Key == Key.Enter && MergeStartBtn.IsEnabled) { MergeStart_Click(null, e); e.Handled = true; }
            return;
        }
        if (IsMediaViewerOpen && !DialogLayer.IsVisible)
        {
            if (_mediaViewer!.HandleKeyDown(e)) e.Handled = true;
            return;
        }
        if (IsEditorOpen && !DialogLayer.IsVisible)
        {
            EditorKeyDown(e);
            return;
        }
        if (ArchiveLayer.IsVisible)
        {
            if (e.Key == Key.Escape) { ArchiveClose_Click(null, e); e.Handled = true; }
            return;
        }
        if (PackageInstallLayer.IsVisible)
        {
            if (e.Key == Key.Escape) { PkgCancel_Click(null, e); e.Handled = true; }
            else if (e.Key == Key.Enter && PkgInstallBtn.IsEnabled && PkgInstallBtn.IsVisible) { PkgInstall_Click(null, e); e.Handled = true; }
            return;
        }
        if (DialogLayer.IsVisible)
        {
            if (e.Key == Key.Escape) { DialogCancel_Click(null, e); e.Handled = true; }
            else if (e.Key == Key.Enter && e.Source is not TextBox) { DialogOk_Click(null, e); e.Handled = true; }
            return;
        }
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && e.Key == Key.OemComma) { if (IsSettingsOpen) CloseSettings(); else OpenSettings(); e.Handled = true; return; }
        if (IsSettingsOpen)
        {
            if (e.Key == Key.Escape) { CloseSettings(); e.Handled = true; }
            return;
        }

        // Global shortcuts that also work from the text boxes.
        if (ctrl && !shift && e.Key == Key.T) { NewTab(); e.Handled = true; return; }
        if (ctrl && !shift && e.Key == Key.W) { CloseTab(_tab); e.Handled = true; return; }
        if (ctrl && e.Key == Key.Tab) { CycleTab(shift ? -1 : 1); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.PageDown) { CycleTab(1); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.PageUp) { CycleTab(-1); e.Handled = true; return; }
        if (alt && !ctrl && !shift && e.Key is >= Key.D1 and <= Key.D9 && e.Key - Key.D1 < _tabs.Count) { ActivateTab(_tabs[e.Key - Key.D1]); e.Handled = true; return; }
        if (ctrl && e.Key == Key.L) { PathBox.Focus(); e.Handled = true; return; }
        if (ctrl && e.Key == Key.F) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; return; }
        if (e.Key == Key.F5 || (ctrl && e.Key == Key.R)) { Refresh_Click(null, e); e.Handled = true; return; }
        if (alt && e.Key == Key.Left) { Back_Click(null, e); e.Handled = true; return; }
        if (alt && e.Key == Key.Right) { Forward_Click(null, e); e.Handled = true; return; }
        if (alt && e.Key == Key.Up) { Up_Click(null, e); e.Handled = true; return; }
        if (ctrl && e.Key == Key.H) { _showHidden = !_showHidden; SavePreferences(); ApplyFilterAndSort(); e.Handled = true; return; }
        if (ctrl && shift && e.Key == Key.N) { NewItem(folder: true); e.Handled = true; return; }
        if (e.Source is TextBox) return;
        if (_picker is null && ctrl && shift && !alt && e.Key == Key.C) { CopyPathText(full: true); e.Handled = true; return; }
        if (_picker is null && ctrl && alt && !shift && e.Key == Key.C) { CopyPathText(full: false); e.Handled = true; return; }

        if (_picker is not null)
        {
            if (e.Key == Key.Enter && !alt) OpenSelected();
            else if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Back) Up_Click(null, e);
            else if (ctrl && e.Key == Key.A && _picker.Multiple) FilesList.SelectAll();
            else return;
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && !alt) OpenSelected();
        else if (e.Key == Key.Enter && alt) ShowProperties();
        else if (e.Key == Key.Back) Up_Click(null, e);
        else if (e.Key == Key.F2) RenameSelected();
        else if (e.Key == Key.Delete) _ = DeleteSelectedAsync(permanent: shift);
        else if (ctrl && e.Key == Key.C) SetClipboard(cut: false);
        else if (ctrl && e.Key == Key.X) SetClipboard(cut: true);
        else if (ctrl && e.Key == Key.V) _ = PasteAsync();
        else if (ctrl && !shift && !alt && e.Key == Key.Z) _ = UndoDeleteAsync();
        else if (ctrl && ((shift && !alt && e.Key == Key.Z) || (!shift && !alt && e.Key == Key.Y))) _ = RedoDeleteAsync();
        else if (ctrl && e.Key == Key.A) FilesList.SelectAll();
        else if (e.Key == Key.Escape) FilesList.SelectedItems?.Clear();
        else return;
        e.Handled = true;
    }

    private bool _exitConfirmed;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_exitConfirmed && _picker is null
            && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            string? title = null, message = null, confirmLabel = null;
            bool destructive = true;
            if (_pkgInstalling)
            {
                title = "Package installation in progress";
                message = "Closing Filewave now will abort the active package installation. Are you sure you want to exit?";
                confirmLabel = "Abort & Exit";
            }
            else if (_jobBusy)
            {
                title = "File operation in progress";
                message = "A file copy, move, or delete operation is currently running. Closing Filewave will cancel it.";
                confirmLabel = "Stop & Exit";
            }
            else if (IsEditorOpen && IsEditorDirty)
            {
                title = "Unsaved changes";
                message = $"{Path.GetFileName(_editorPath)} has unsaved changes in HIDE-Lite. Closing Filewave will discard them.";
                confirmLabel = "Discard & Exit";
            }
            else if (_tabs.Count > 1)
            {
                title = "Close Filewave?";
                message = $"You have {_tabs.Count} tabs open. Closing this window won't remove or delete your tabs—they will be restored when you reopen Filewave.";
                confirmLabel = "Exit anyway";
                destructive = false;
            }
            if (title is not null)
            {
                e.Cancel = true;
                _ = PromptConfirmExitAsync(title, message!, confirmLabel!, destructive);
                return;
            }
        }
        base.OnClosing(e);
    }

    private async Task PromptConfirmExitAsync(string title, string message, string confirmLabel, bool destructive)
    {
        if (Voltrix.Shared.ExitConfirmDialog.IsOpen(this)) return;
        if (!await Voltrix.Shared.ExitConfirmDialog.ConfirmAsync(this, title, message, confirmLabel, "Cancel", destructive)) return;
        _pkgCts?.Cancel();
        _jobCts?.Cancel();
        _exitConfirmed = true;
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        SaveTabs();
        _watcher?.Dispose();
        _deviceTimer.Stop();
        _loadCancel?.Cancel();
        base.OnClosed(e);
    }
}
