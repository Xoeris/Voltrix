using Avalonia.Animation;
using Avalonia.Animation.Easings;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>A folder inside a group: a named set of app ids, shown as one tile.</summary>
internal sealed class AppGroupFolder
{
    public string Name { get; set; } = "";
    public List<string> Apps { get; set; } = [];
}

/// <summary>A group is one page of the advanced drawer. Its apps are shown by category; folders collect apps within it.</summary>
internal sealed class AppGroup
{
    public string Name { get; set; } = "";
    public List<string> Apps { get; set; } = [];
    public List<AppGroupFolder> Folders { get; set; } = [];
    /// <summary>Automatic category folders the user deleted from this page (the apps stay installed and searchable).</summary>
    public List<string> HiddenCategories { get; set; } = [];
}

internal sealed class AppGroupsFile
{
    public List<AppGroup> Groups { get; set; } = [];
}

/// <summary>Reads and writes ~/.config/voltrix/app-groups.json. A missing or broken file yields one "Home" group.</summary>
internal static class AppGroupsStore
{
    public static string FilePath
    {
        get
        {
            var config = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(config, "voltrix", "app-groups.json");
        }
    }

    public static AppGroupsFile Load(string? pathOverride = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(pathOverride) ? FilePath : pathOverride;
            var file = JsonSerializer.Deserialize<AppGroupsFile>(File.ReadAllText(path));
            if (file is { Groups.Count: > 0 }) return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new AppGroupsFile { Groups = [new AppGroup { Name = "Home" }] };
    }

    public static void Save(AppGroupsFile file, string? pathOverride = null)
    {
        try
        {
            var path = string.IsNullOrWhiteSpace(pathOverride) ? FilePath : pathOverride;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public partial class MainWindow
{
    private TranslateTransform _advancedTranslate = null!;
    private AppGroupsFile _appGroups = AppGroupsStore.Load();
    private int _appGroupIndex;
    private string? _openFolder;
    private bool _advancedDrawerVisible;

    private AppGroup CurrentAppGroup => _appGroups.Groups[Math.Clamp(_appGroupIndex, 0, _appGroups.Groups.Count - 1)];

    /// <summary>Every installed app belongs to exactly one place: a folder, a group, or (when new) the first group.</summary>
    private void EnsureAppsAssigned()
    {
        var known = new HashSet<string>(_allApps.Select(app => app.Id), StringComparer.OrdinalIgnoreCase);
        var assigned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in _appGroups.Groups)
        {
            group.Apps.RemoveAll(id => !known.Contains(id));
            foreach (var folder in group.Folders)
            {
                folder.Apps.RemoveAll(id => !known.Contains(id));
                foreach (var id in folder.Apps) assigned.Add(id);
            }
            group.Folders.RemoveAll(folder => folder.Apps.Count == 0);
            foreach (var id in group.Apps) assigned.Add(id);
        }
        var first = _appGroups.Groups[0];
        foreach (var app in _allApps)
            if (!assigned.Contains(app.Id)) first.Apps.Add(app.Id);
    }

    private void SetAdvancedDrawerVisible(bool visible)
    {
        if (_advancedDrawerVisible == visible) return;
        _advancedDrawerVisible = visible;
        if (visible)
        {
            SetAppsDrawerVisible(false);
            _openFolder = null;
            EnsureAppsAssigned();
            RebuildAdvancedDrawer();
            _advancedHideTimer.Stop();
            AdvancedDrawer.IsVisible = true;
            _advancedTranslate.Y = 0;
            XIME.Animation.MorphAnimator.MorphOpenFromEdge(AdvancedDrawerPanel, XIME.Animation.MorphEdge.Bottom);
            AdvancedDrawerPanel.InvalidateVisual();
            Dispatcher.UIThread.Post(() => { if (_advancedDrawerVisible) AdvancedSearchBox.Focus(); }, DispatcherPriority.Loaded);
        }
        else
        {
            _advancedHideTimer.Stop();
            XIME.Animation.MorphAnimator.MorphCloseToEdge(AdvancedDrawerPanel, XIME.Animation.MorphEdge.Bottom, () =>
            {
                if (!_advancedDrawerVisible)
                    AdvancedDrawer.IsVisible = false;
            });
        }
    }

    private readonly Avalonia.Threading.DispatcherTimer _advancedHideTimer = new() { Interval = TimeSpan.FromMilliseconds(380) };

    private void InitializeAdvancedDrawer()
    {
        _advancedTranslate = (TranslateTransform)AdvancedDrawerPanel.RenderTransform!;
        _advancedHideTimer.Tick += (_, _) => { _advancedHideTimer.Stop(); if (!_advancedDrawerVisible) AdvancedDrawer.IsVisible = false; };
        AdvancedSearchBox.TextChanged += (_, _) => RebuildAdvancedDrawer();
    }

    /// <summary>Polled with the launcher toggle: the compositor writes advanced-drawer-toggle-N for this display.</summary>
    private void ConsumeAdvancedDrawerToggle()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        var request = Path.Combine(directory, $"advanced-drawer-toggle-{DisplayIndex}");
        try
        {
            if (!File.Exists(request)) return;
            var action = File.ReadAllText(request).Trim();
            File.Delete(request);
            SetAdvancedDrawerVisible(action == "toggle" ? !_advancedDrawerVisible : false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void RebuildAdvancedDrawer()
    {
        if (AdvancedContent is null) return;
        var query = AdvancedSearchBox.Text?.Trim() ?? string.Empty;

        // Rebuild only the parts that change; the search box (row 1) stays in place.
        foreach (var child in AdvancedContent.Children.ToList())
            if (Grid.GetRow(child) != 1) AdvancedContent.Children.Remove(child);

        // Page dots (one per group) like a home screen; "+" adds a page.
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        for (var index = 0; index < _appGroups.Groups.Count; index++)
        {
            var captured = index;
            var dot = AdvancedDot(index == _appGroupIndex && query.Length == 0);
            dot.Click += (_, _) => { _appGroupIndex = captured; _openFolder = null; _folderSelection.Clear(); AdvancedSearchBox.Text = ""; RebuildAdvancedDrawer(); };
            dot.ContextMenu = PageMenu(captured);
            dots.Children.Add(dot);
        }
        var add = AdvancedDot(false);
        add.Content = new TextBlock { Text = "+", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")), HorizontalAlignment = HorizontalAlignment.Center };
        add.Click += (_, _) =>
        {
            _appGroups.Groups.Add(new AppGroup { Name = $"Page {_appGroups.Groups.Count + 1}" });
            _appGroupIndex = _appGroups.Groups.Count - 1;
            _openFolder = null;
            AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
            RebuildAdvancedDrawer();
        };
        dots.Children.Add(add);
        Grid.SetRow(dots, 0);
        AdvancedContent.Children.Add(dots);

        var body = new StackPanel { Spacing = 18 };
        var group = CurrentAppGroup;
        string? folderTitle = null; List<DesktopApp> folderApps = [];
        if (query.Length == 0 && _openFolder is { } openedKey)
        {
            if (openedKey.StartsWith("cat:", StringComparison.Ordinal))
            {
                folderTitle = openedKey[4..];
                folderApps = UngroupedApps(group).Where(app => app.CategoryLabel == folderTitle).ToList();
            }
            else if (group.Folders.FirstOrDefault(f => f.Name == openedKey) is { } userFolder)
            {
                folderTitle = userFolder.Name;
                folderApps = AppsFor(userFolder.Apps);
            }
        }
        if (query.Length > 0)
        {
            body.Children.Add(AdvancedTiles(_allApps.Where(app => app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || app.CategoryLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList()));
        }
        else
        {
            // Home-screen grid: user folders first, then one automatic folder per category.
            var grid = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            foreach (var folder in group.Folders)
            {
                var name = folder.Name;
                grid.Children.Add(AdvancedFolderTile(folder.Name, AppsFor(folder.Apps), box => OpenFolderMorph(name, box), name));
            }
            foreach (var section in UngroupedApps(group).Where(app => !group.HiddenCategories.Contains(app.CategoryLabel)).GroupBy(app => app.CategoryLabel).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var key = "cat:" + section.Key;
                grid.Children.Add(AdvancedFolderTile(section.Key, section.ToList(), box => OpenFolderMorph(key, box), key));
            }
            body.Children.Add(grid);
        }
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = body };
        Grid.SetRow(scroll, 2);
        AdvancedContent.Children.Add(scroll);
        if (folderTitle is not null)
        {
            scroll.Opacity = 0.3;
            AdvancedContent.Children.Add(BuildFolderOverlay(folderTitle, folderApps));
        }
        else { _folderCard = null; _folderContent = null; _morphFrom = null; }
    }

    private Rect? _morphFrom;
    private Border? _folderCard;
    private Control? _folderContent;
    private static readonly TimeSpan MorphTime = TimeSpan.FromMilliseconds(380);

    /// <summary>iOS-style open: remember where the tile's icon box is, then rebuild with the folder card growing out of it.</summary>
    private void OpenFolderMorph(string key, Control box)
    {
        _morphFrom = box.TranslatePoint(new Point(0, 0), AdvancedContent) is { } origin ? new Rect(origin, box.Bounds.Size) : null;
        _openFolder = key;
        RebuildAdvancedDrawer();
    }

    private Rect FolderTarget()
    {
        var area = AdvancedContent.Bounds;
        var width = Math.Min(600, Math.Max(240, area.Width - 80));
        var height = Math.Min(420, Math.Max(200, area.Height - 60));
        return new Rect((area.Width - width) / 2, (area.Height - height) / 2, width, height);
    }

    /// <summary>The opened folder: a rounded card that starts as the tile's box and morphs to a larger panel with the apps fading in.</summary>
    private Control BuildFolderOverlay(string title, List<DesktopApp> apps)
    {
        var back = AdvancedDot(false);
        back.Content = new TextBlock { Text = "‹", FontSize = 16, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")), HorizontalAlignment = HorizontalAlignment.Center };
        back.Click += (_, _) => CloseFolderMorph();
        var content = new Avalonia.Controls.DockPanel { Margin = new Thickness(22, 18), Opacity = 0, IsHitTestVisible = false };
        var close = AdvancedDot(false);
        close.Content = new TextBlock { Text = "✕", FontSize = 10, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")), HorizontalAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => CloseFolderMorph();
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { back, AdvancedSectionTitle(title) } };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Children = { left, close } };
        Grid.SetColumn(close, 1);
        Avalonia.Controls.DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);
        content.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 12, 0, 0),
            Content = AdvancedTiles(apps),
        });
        content.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(220), Easing = new CubicEaseOut() }];

        var card = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#E61E1D24")),
            BorderBrush = new SolidColorBrush(Color.Parse("#44FFFFFF")),
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = content,
        };
        card.Transitions =
        [
            new DoubleTransition { Property = Layoutable.WidthProperty, Duration = MorphTime, Easing = new CubicEaseOut() },
            new DoubleTransition { Property = Layoutable.HeightProperty, Duration = MorphTime, Easing = new CubicEaseOut() },
            new DoubleTransition { Property = Canvas.LeftProperty, Duration = MorphTime, Easing = new CubicEaseOut() },
            new DoubleTransition { Property = Canvas.TopProperty, Duration = MorphTime, Easing = new CubicEaseOut() },
            new CornerRadiusTransition { Property = Border.CornerRadiusProperty, Duration = MorphTime, Easing = new CubicEaseOut() },
        ];
        var canvas = new Canvas { Background = new SolidColorBrush(Color.Parse("#01000000")), ZIndex = 10 };
        Grid.SetRowSpan(canvas, 3);
        canvas.Children.Add(card);
        // A press outside the card closes the folder; the card handles its own presses.
        canvas.PointerPressed += (_, e) => { if (!ReferenceEquals(e.Source, card) && !card.IsPointerOver) CloseFolderMorph(); };
        _folderCard = card;
        _folderContent = content;

        void Place(Rect rect, double radius)
        {
            Canvas.SetLeft(card, rect.X); Canvas.SetTop(card, rect.Y);
            card.Width = rect.Width; card.Height = rect.Height;
            card.CornerRadius = new CornerRadius(radius);
        }
        if (_morphFrom is { } from)
        {
            Place(from, 20);   // start exactly on the tile's icon box (no transition yet: it is not in the tree)
            Dispatcher.UIThread.Post(() =>
            {
                if (_folderCard != card) return;
                Place(FolderTarget(), 32);
                content.Opacity = 1; content.IsHitTestVisible = true;
            }, DispatcherPriority.Loaded);
        }
        else
        {
            card.Transitions = null;
            content.Transitions = null;
            Dispatcher.UIThread.Post(() =>
            {
                if (_folderCard != card) return;
                Place(FolderTarget(), 32);
                content.Opacity = 1; content.IsHitTestVisible = true;
            }, DispatcherPriority.Loaded);
        }
        _morphFrom ??= null;
        return canvas;
    }

    /// <summary>Reverse morph: the card shrinks back into the tile, then the normal grid is rebuilt.</summary>
    private bool IsFolderOpen => _openFolder is not null && _folderCard is not null;

    private async void CloseFolderMorph()
    {
        if (_folderCard is not { } card || _folderContent is not { } content) { _openFolder = null; RebuildAdvancedDrawer(); return; }
        if (_morphFrom is { } from)
        {
            content.Opacity = 0; content.IsHitTestVisible = false;
            Canvas.SetLeft(card, from.X); Canvas.SetTop(card, from.Y);
            card.Width = from.Width; card.Height = from.Height;
            card.CornerRadius = new CornerRadius(20);
            await Task.Delay(MorphTime);
        }
        if (_folderCard != card) return;
        _openFolder = null;
        _morphFrom = null;
        RebuildAdvancedDrawer();
    }

    /// <summary>Apps of a group that are not inside one of its user folders.</summary>
    private List<DesktopApp> UngroupedApps(AppGroup group) =>
        AppsFor(group.Apps).Where(app => !group.Folders.Any(folder => folder.Apps.Contains(app.Id, StringComparer.OrdinalIgnoreCase))).ToList();

    private static Button AdvancedDot(bool selected) => new()
    {
        Width = 14,
        Height = 14,
        MinWidth = 14,
        MinHeight = 14,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(7),
        Background = selected ? new SolidColorBrush(Color.Parse("#FFDE00")) : new SolidColorBrush(Color.Parse("#66F4F0FA")),
        BorderThickness = new Thickness(0),
    };

    /// <summary>A home-screen folder: a translucent rounded square with a 2x2 preview of its apps and the name below.</summary>
    private readonly HashSet<string> _folderSelection = new();

    private Button AdvancedFolderTile(string title, List<DesktopApp> apps, Action<Control> open, string key)
    {
        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("*,*"), Margin = new Thickness(12) };
        var slots = apps.Take(4).ToList();
        for (var i = 0; i < slots.Count; i++)
        {
            var app = slots[i];
            Control art = app.Icon is not null
                ? new Image { Source = app.Icon, Width = 28, Height = 28, Stretch = Avalonia.Media.Stretch.Uniform }
                : new TextBlock { Text = app.Glyph, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#FFDE00")) };
            art.HorizontalAlignment = HorizontalAlignment.Center;
            art.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(art, i / 2);
            Grid.SetColumn(art, i % 2);
            preview.Children.Add(art);
        }
        var box = new Border
        {
            Width = 92,
            Height = 92,
            CornerRadius = new CornerRadius(20),
            Background = new SolidColorBrush(Color.Parse("#4D2A2B31")),
            BorderBrush = new SolidColorBrush(Color.Parse(_folderSelection.Contains(key) ? "#FFDE00" : "#33FFFFFF")),
            BorderThickness = new Thickness(_folderSelection.Contains(key) ? 3 : 1),
            Child = preview,
        };
        var tile = new Button
        {
            Width = 124,
            Height = 124,
            Margin = new Thickness(6),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.Parse("#00000000")),
            BorderThickness = new Thickness(0),
            Content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    box,
                    new TextBlock { Text = title, FontSize = 12, TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Width = 120, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")) },
                },
            },
        };
        tile.ContextMenu = FolderMenu(key, title);
        tile.Click += (_, _) =>
        {
            if (_folderSelection.Count > 0) { ToggleFolderSelection(key); return; }  // while categories are selected a click selects more
            open(box);
        };
        return tile;
    }

    private List<DesktopApp> AppsFor(IEnumerable<string> ids)
    {
        var byId = _allApps.ToDictionary(app => app.Id, StringComparer.OrdinalIgnoreCase);
        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    private static Button AdvancedChip(string text, bool selected) => new()
    {
        Content = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.Medium, Foreground = selected ? Brushes.Black : new SolidColorBrush(Color.Parse("#F4F0FA")) },
        Background = selected ? new SolidColorBrush(Color.Parse("#FFDE00")) : new SolidColorBrush(Color.Parse("#332A2B31")),
        BorderBrush = new SolidColorBrush(Color.Parse("#554C4854")),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(0),
        Padding = new Thickness(12, 6),
    };

    private static TextBlock AdvancedSectionTitle(string text) => new()
    {
        Text = text.ToUpperInvariant(),
        FontSize = 11,
        FontWeight = FontWeight.SemiBold,
        Foreground = new SolidColorBrush(Color.Parse("#A89E62")),
        Margin = new Thickness(2, 0, 0, 2),
    };

    private WrapPanel AdvancedTiles(List<DesktopApp> apps)
    {
        var panel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var app in apps) panel.Children.Add(AdvancedTile(app));
        return panel;
    }

    private Button AdvancedTile(DesktopApp app)
    {
        var art = app.Icon is not null
            ? (Control)new Image { Source = app.Icon, Width = 40, Height = 40, Stretch = Avalonia.Media.Stretch.Uniform }
            : new TextBlock { Text = app.Glyph, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center, Foreground = new SolidColorBrush(Color.Parse("#FFDE00")) };
        var tile = new Button
        {
            Width = 124,
            Height = 104,
            Margin = new Thickness(4),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.Parse("#1419181F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#334A4654")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    art,
                    new TextBlock { Text = app.Name, FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 110, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")) },
                },
            },
        };
        tile.Click += (_, _) => { if (Launch(app)) SetAdvancedDrawerVisible(false); };
        tile.ContextMenu = AdvancedAppMenu(app);
        return tile;
    }

    /// <summary>Right-click menu of a page dot at the top of the drawer: delete that page (the last page cannot be deleted).</summary>
    private ContextMenu PageMenu(int index)
    {
        var menu = new ContextMenu();
        var delete = new MenuItem
        {
            Header = $"Delete \"{_appGroups.Groups[index].Name}\"",
            IsEnabled = _appGroups.Groups.Count > 1,
            Foreground = new SolidColorBrush(Color.Parse("#FF8A8A")),
        };
        delete.Click += (_, _) => DeletePage(index);
        menu.Items.Add(delete);
        return menu;
    }

    /// <summary>Removes a page. Its apps and folders move to the page before it (or the first page), so nothing disappears.</summary>
    private void DeletePage(int index)
    {
        if (_appGroups.Groups.Count <= 1 || index < 0 || index >= _appGroups.Groups.Count) return;
        var gone = _appGroups.Groups[index];
        _appGroups.Groups.RemoveAt(index);
        var target = _appGroups.Groups[Math.Max(0, index - 1)];
        target.Apps.AddRange(gone.Apps.Where(id => !target.Apps.Contains(id, StringComparer.OrdinalIgnoreCase)));
        foreach (var folder in gone.Folders)
        {
            var name = folder.Name;
            while (target.Folders.Any(existing => existing.Name == name)) name += " (2)";
            folder.Name = name;
            target.Folders.Add(folder);
        }
        _appGroupIndex = Math.Clamp(index - 1, 0, _appGroups.Groups.Count - 1);
        _openFolder = null;
        _folderSelection.Clear();
        AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
        RebuildAdvancedDrawer();
    }

    private void ToggleFolderSelection(string key)
    {
        if (!_folderSelection.Remove(key)) _folderSelection.Add(key);
        RebuildAdvancedDrawer();
    }

    /// <summary>Right-click menu of a category/folder tile: select several, then delete them together. A user folder is removed (its apps go
    /// back to the page); an automatic category is hidden from this page (the apps stay installed and searchable).</summary>
    private ContextMenu FolderMenu(string key, string title)
    {
        var menu = new ContextMenu();
        var select = new MenuItem { Header = _folderSelection.Contains(key) ? "Deselect" : "Select" };
        select.Click += (_, _) => ToggleFolderSelection(key);
        menu.Items.Add(select);
        var targets = _folderSelection.Count > 0 ? _folderSelection.ToList() : [key];
        var delete = new MenuItem
        {
            Header = _folderSelection.Count > 1 ? $"Delete {_folderSelection.Count} selected" : $"Delete \"{title}\"",
            Foreground = new SolidColorBrush(Color.Parse("#FF8A8A")),
        };
        delete.Click += (_, _) => DeleteFolders(targets);
        menu.Items.Add(new Separator());
        menu.Items.Add(delete);
        if (_folderSelection.Count > 0)
        {
            var clear = new MenuItem { Header = "Clear selection" };
            clear.Click += (_, _) => { _folderSelection.Clear(); RebuildAdvancedDrawer(); };
            menu.Items.Add(clear);
        }
        if (CurrentAppGroup.HiddenCategories.Count > 0)
        {
            var restore = new MenuItem { Header = $"Restore deleted categories ({CurrentAppGroup.HiddenCategories.Count})" };
            restore.Click += (_, _) =>
            {
                CurrentAppGroup.HiddenCategories.Clear();
                AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
                RebuildAdvancedDrawer();
            };
            menu.Items.Add(restore);
        }
        return menu;
    }

    private void DeleteFolders(IEnumerable<string> keys)
    {
        var group = CurrentAppGroup;
        foreach (var key in keys)
        {
            if (key.StartsWith("cat:", StringComparison.Ordinal))
            {
                var name = key[4..];
                if (!group.HiddenCategories.Contains(name)) group.HiddenCategories.Add(name);
            }
            else if (group.Folders.FirstOrDefault(folder => folder.Name == key) is { } folder)
            {
                group.Apps.AddRange(folder.Apps.Where(id => !group.Apps.Contains(id, StringComparer.OrdinalIgnoreCase)));
                group.Folders.Remove(folder);
            }
        }
        _folderSelection.Clear();
        _openFolder = null;
        AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
        RebuildAdvancedDrawer();
    }

    private ContextMenu AdvancedAppMenu(DesktopApp app)
    {
        var menu = new ContextMenu();
        if (!string.IsNullOrWhiteSpace(app.Exec))
        {
            var runPrivileged = new MenuItem { Header = "Run as Priviledge" };
            runPrivileged.Click += (_, _) => RunAppPrivileged(app);
            menu.Items.Add(runPrivileged);
            menu.Items.Add(new Separator());
        }
        var toGroup = new MenuItem { Header = "Move to group" };
        for (var index = 0; index < _appGroups.Groups.Count; index++)
        {
            var group = _appGroups.Groups[index];
            var item = new MenuItem { Header = group.Name };
            var target = group;
            item.Click += (_, _) =>
            {
                RemoveFromAllAppGroups(app.Id);
                target.Apps.Add(app.Id);
                AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
                RebuildAdvancedDrawer();
            };
            toGroup.Items.Add(item);
        }
        menu.Items.Add(toGroup);

        var toFolder = new MenuItem { Header = "Add to folder" };
        foreach (var folder in CurrentAppGroup.Folders)
        {
            var item = new MenuItem { Header = folder.Name };
            var target = folder;
            item.Click += (_, _) =>
            {
                RemoveFromAllAppGroups(app.Id);
                target.Apps.Add(app.Id);
                AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
                RebuildAdvancedDrawer();
            };
            toFolder.Items.Add(item);
        }
        var newFolder = new MenuItem { Header = "New folder" };
        newFolder.Click += (_, _) =>
        {
            var group = CurrentAppGroup;
            RemoveFromAllAppGroups(app.Id);
            group.Folders.Add(new AppGroupFolder { Name = $"Folder {group.Folders.Count + 1}", Apps = [app.Id] });
            AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
            RebuildAdvancedDrawer();
        };
        toFolder.Items.Add(new Separator());
        toFolder.Items.Add(newFolder);
        menu.Items.Add(toFolder);

        var remove = new MenuItem { Header = "Remove from folder", IsEnabled = CurrentAppGroup.Folders.Any(folder => folder.Apps.Contains(app.Id, StringComparer.OrdinalIgnoreCase)) };
        remove.Click += (_, _) =>
        {
            RemoveFromAllAppGroups(app.Id);
            CurrentAppGroup.Apps.Add(app.Id);
            AppGroupsStore.Save(_appGroups, ModeConfigFile("app-groups.json"));
            RebuildAdvancedDrawer();
        };
        menu.Items.Add(remove);
        if (CanUninstall(app))
        {
            var uninstall = new MenuItem { Header = "Uninstall", Foreground = new SolidColorBrush(Color.Parse("#FF8A8A")) };
            uninstall.Click += (_, _) => UninstallApp(app);
            menu.Items.Add(new Separator());
            menu.Items.Add(uninstall);
        }
        return menu;
    }

    private void RemoveFromAllAppGroups(string id)
    {
        foreach (var group in _appGroups.Groups)
        {
            group.Apps.RemoveAll(existing => existing.Equals(id, StringComparison.OrdinalIgnoreCase));
            foreach (var folder in group.Folders) folder.Apps.RemoveAll(existing => existing.Equals(id, StringComparison.OrdinalIgnoreCase));
            group.Folders.RemoveAll(folder => folder.Apps.Count == 0);
        }
    }
}
