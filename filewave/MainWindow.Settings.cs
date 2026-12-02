using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Voltrix.Filewave;

public partial class MainWindow
{
    private const int SettingsMorphMs = 260;

    private sealed class AnimState { public bool Cancelled; }
    private readonly Dictionary<object, AnimState> _animations = new();
    private bool _settingsClosing;
    private double _settingsSnapSidebar = 216;
    private int _settingsToken;
    private string _activeSettingsCategory = "General";

    private ColumnDefinition SidebarCol => MainContentGrid.ColumnDefinitions[0];
    private bool IsSettingsOpen => SettingsShellHost.IsVisible && !_settingsClosing;

    private void InitSettings()
    {
        SettingsBtn.Click += (_, _) => { if (IsSettingsOpen) CloseSettings(); else OpenSettings(); };
        ShellBackBtn.Click += (_, _) => CloseSettings();
    }

    private void OpenSettings(string? category = null)
    {
        if (category is not null) _activeSettingsCategory = category;
        BuildSettingsView();

        if (SettingsShellHost.IsVisible && !_settingsClosing) return;
        var wasClosing = _settingsClosing;
        _settingsClosing = false;

        ShellColumnsEnter();
        TitleBarShell(true);
        SettingsShellHost.IsVisible = true;

        var from = wasClosing ? SettingsShellHost.Opacity : 0;
        Animate("shellF", from, 1, v => SettingsShellHost.Opacity = v, null, 200, wasClosing ? 0 : 60);
        Animate("shell", wasClosing ? 1 - from : 0, 1, v =>
        {
            SetShellOffset(24 * (1 - v));
            SetShellScale(0.97 + 0.03 * v);
        }, null, SettingsMorphMs);
    }

    private void CloseSettings()
    {
        if (!SettingsShellHost.IsVisible || _settingsClosing) return;
        _settingsClosing = true;

        Animate("shellF", SettingsShellHost.Opacity, 0, v => SettingsShellHost.Opacity = v, () =>
        {
            SettingsShellHost.IsVisible = false;
            _settingsClosing = false;
        }, 140);
        Animate("shell", 1, 0, v =>
        {
            SetShellOffset(24 * (1 - v));
            SetShellScale(0.97 + 0.03 * v);
        }, null, SettingsMorphMs);

        ShellColumnsExit();
        TitleBarShell(false);
    }

    private void TitleBarShell(bool on)
    {
        CancelAnimations("tb");
        SettingsBtn.Foreground = on
            ? (Application.Current?.FindResource("AccentBrush") as IBrush ?? Brushes.Gold)
            : (Application.Current?.FindResource("TextBrush") as IBrush ?? Brushes.White);

        if (on)
        {
            SettingsHeaderLabel.IsVisible = true;
            Animate("tb", 0, 1, v =>
            {
                TabScrollViewer.Opacity = 1 - v;
                NewTabBtn.Opacity = 1 - v;
                SettingsHeaderLabel.Opacity = v;
            }, () =>
            {
                TabScrollViewer.IsVisible = false;
                NewTabBtn.IsVisible = false;
            }, 200);
        }
        else
        {
            TabScrollViewer.IsVisible = true;
            NewTabBtn.IsVisible = true;
            Animate("tb", 0, 1, v =>
            {
                TabScrollViewer.Opacity = v;
                NewTabBtn.Opacity = v;
                SettingsHeaderLabel.Opacity = 1 - v;
            }, () => SettingsHeaderLabel.IsVisible = false, 200);
        }
    }

    private void ShellColumnsEnter()
    {
        ++_settingsToken;
        CancelAnimations("s:");
        _settingsSnapSidebar = SidebarCol.Width.IsAbsolute && SidebarCol.Width.Value > 0 ? SidebarCol.Width.Value : 216;
        ToolbarBorder.IsHitTestVisible = false;
        MainContentGrid.IsHitTestVisible = false;

        Animate("s:col", SidebarCol.Width.Value, 0, v => SidebarCol.Width = new GridLength(v), null, SettingsMorphMs);
        Animate("s:main", MainContentGrid.Opacity, 0, v =>
        {
            MainContentGrid.Opacity = v;
            ToolbarBorder.Opacity = v;
        }, null, 150);
    }

    private void ShellColumnsExit()
    {
        var token = ++_settingsToken;
        CancelAnimations("s:");
        var targetWidth = _settingsSnapSidebar > 0 ? _settingsSnapSidebar : 216;

        Animate("s:col", SidebarCol.Width.Value, targetWidth, v => SidebarCol.Width = new GridLength(v), null, SettingsMorphMs);
        Animate("s:main", MainContentGrid.Opacity, 1, v =>
        {
            MainContentGrid.Opacity = v;
            ToolbarBorder.Opacity = v;
        }, null, 200, 60);

        DispatcherTimer.RunOnce(() =>
        {
            if (token != _settingsToken) return;
            CancelAnimations("s:");
            SidebarCol.Width = new GridLength(targetWidth);
            MainContentGrid.Opacity = 1;
            ToolbarBorder.Opacity = 1;
            MainContentGrid.IsHitTestVisible = true;
            ToolbarBorder.IsHitTestVisible = true;
        }, TimeSpan.FromMilliseconds(SettingsMorphMs + 20));
    }

    private void SetShellOffset(double y)
    {
        if (SettingsShellHost.RenderTransform is TransformGroup g && g.Children[1] is TranslateTransform t) t.Y = y;
    }

    private void SetShellScale(double k)
    {
        if (SettingsShellHost.RenderTransform is TransformGroup g && g.Children[0] is ScaleTransform sc)
        {
            sc.ScaleX = k;
            sc.ScaleY = k;
        }
    }

    private void Animate(object key, double from, double to, Action<double> apply, Action? done = null, int ms = SettingsMorphMs, int delayMs = 0)
    {
        if (_animations.Remove(key, out var old)) old.Cancelled = true;
        if (delayMs <= 0 && (ms <= 0 || Math.Abs(from - to) < 0.001))
        {
            apply(to);
            done?.Invoke();
            return;
        }

        var state = new AnimState();
        _animations[key] = state;
        var clock = Stopwatch.StartNew();
        void Frame(TimeSpan _)
        {
            if (state.Cancelled) return;
            var elapsed = clock.Elapsed.TotalMilliseconds - delayMs;
            if (elapsed < 0) { RequestAnimationFrame(Frame); return; }
            var t = ms <= 0 ? 1 : Math.Min(1, elapsed / ms);
            apply(from + (to - from) * (1 - Math.Pow(1 - t, 3)));
            if (t < 1) { RequestAnimationFrame(Frame); return; }
            if (_animations.TryGetValue(key, out var current) && ReferenceEquals(current, state)) _animations.Remove(key);
            done?.Invoke();
        }
        RequestAnimationFrame(Frame);
    }

    private void CancelAnimations(string prefix)
    {
        foreach (var k in _animations.Keys.Where(k => k is string str && str.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _animations[k].Cancelled = true;
            _animations.Remove(k);
        }
    }

    private void BuildSettingsView()
    {
        var panelBrush = Application.Current?.FindResource("PanelBrush") as IBrush ?? Brushes.Transparent;
        var surfaceBrush = Application.Current?.FindResource("SurfaceBrush") as IBrush ?? Brushes.Transparent;
        var borderBrush = Application.Current?.FindResource("BorderBrush") as IBrush ?? Brushes.Gray;
        var textBrush = Application.Current?.FindResource("TextBrush") as IBrush ?? Brushes.White;
        var mutedBrush = Application.Current?.FindResource("MutedBrush") as IBrush ?? Brushes.Gray;
        var accentBrush = Application.Current?.FindResource("AccentBrush") as IBrush ?? Brushes.Gold;

        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") };

        // Left category rail
        var rail = new Border
        {
            Background = panelBrush,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(0, 0, 1, 0),
            Padding = new Thickness(12, 16)
        };
        var railStack = new StackPanel { Spacing = 4 };
        foreach (var cat in new[] { "General", "Devices", "Shortcuts", "About" })
        {
            var active = cat == _activeSettingsCategory;
            var btn = new Button
            {
                Content = cat,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 8),
                CornerRadius = new CornerRadius(8),
                Background = active ? surfaceBrush : Brushes.Transparent,
                BorderBrush = active ? accentBrush : Brushes.Transparent,
                BorderThickness = new Thickness(active ? 1 : 0),
                Foreground = active ? textBrush : mutedBrush,
                FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal,
                FontSize = 13,
                Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand)
            };
            var captured = cat;
            btn.Click += (_, _) => { _activeSettingsCategory = captured; BuildSettingsView(); };
            railStack.Children.Add(btn);
        }
        rail.Child = railStack;
        Grid.SetColumn(rail, 0);
        layout.Children.Add(rail);

        // Right category content
        var contentStack = new StackPanel { Spacing = 14, MaxWidth = 680, Margin = new Thickness(32, 24) };
        contentStack.Children.Add(new TextBlock
        {
            Text = _activeSettingsCategory,
            FontSize = 22,
            FontWeight = FontWeight.SemiBold,
            Foreground = textBrush,
            Margin = new Thickness(0, 0, 0, 6)
        });

        Border Card(string title, string? subtitle, Control control)
        {
            var grid = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                RowDefinitions = new RowDefinitions("Auto,Auto"),
                ColumnSpacing = 16,
                RowSpacing = 0
            };
            var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.Medium, Foreground = textBrush, TextWrapping = TextWrapping.WrapWithOverflow });
            if (!string.IsNullOrEmpty(subtitle))
                labels.Children.Add(new TextBlock { Text = subtitle, FontSize = 12, Foreground = mutedBrush, TextWrapping = TextWrapping.WrapWithOverflow });
            Grid.SetRow(labels, 0);
            Grid.SetColumn(labels, 0);
            Grid.SetRow(control, 0);
            Grid.SetColumn(control, 1);
            control.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(labels);
            grid.Children.Add(control);

            var stacked = false;
            void UpdateLayout(double width)
            {
                if (width <= 0) return;
                if (!control.IsMeasureValid) control.Measure(Size.Infinity);
                var controlWidth = Math.Max(control.DesiredSize.Width, control.MinWidth);
                var shouldStack = width < 180 + grid.ColumnSpacing + controlWidth;
                if (shouldStack == stacked) return;
                stacked = shouldStack;
                if (stacked)
                {
                    Grid.SetColumnSpan(labels, 2);
                    Grid.SetRow(control, 1);
                    Grid.SetColumn(control, 0);
                    Grid.SetColumnSpan(control, 2);
                    grid.RowSpacing = 10;
                }
                else
                {
                    Grid.SetColumnSpan(labels, 1);
                    Grid.SetRow(control, 0);
                    Grid.SetColumn(control, 1);
                    Grid.SetColumnSpan(control, 1);
                    grid.RowSpacing = 0;
                }
            }

            grid.SizeChanged += (_, e) => UpdateLayout(e.NewSize.Width);
            control.SizeChanged += (_, _) => UpdateLayout(grid.Bounds.Width);

            return new Border
            {
                Background = surfaceBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(16, 13),
                Child = grid
            };
        }

        if (_activeSettingsCategory == "General")
        {
            var hiddenToggle = new ToggleSwitch { IsChecked = _showHidden, OnContent = "On", OffContent = "Off" };
            hiddenToggle.IsCheckedChanged += (_, _) =>
            {
                _showHidden = hiddenToggle.IsChecked == true;
                SavePreferences();
                ApplyFilterAndSort();
            };
            contentStack.Children.Add(Card("Show hidden files", "Include dotfiles and hidden folders in the directory listing (Ctrl+H).", hiddenToggle));

            var extToggle = new ToggleSwitch { IsChecked = _showExtensions, OnContent = "On", OffContent = "Off" };
            extToggle.IsCheckedChanged += (_, _) =>
            {
                SetShowExtensions(extToggle.IsChecked == true);
            };
            contentStack.Children.Add(Card("Show file extensions", "Display filename extensions such as .txt and .png in listings.", extToggle));

            var foldersToggle = new ToggleSwitch { IsChecked = _foldersFirst, OnContent = "On", OffContent = "Off" };
            foldersToggle.IsCheckedChanged += (_, _) =>
            {
                _foldersFirst = foldersToggle.IsChecked == true;
                SyncSortMenuState();
                SavePreferences();
                ApplyFilterAndSort(SelectedEntries().Select(e => e.FullPath).ToHashSet());
            };
            contentStack.Children.Add(Card("Folders first", "Keep directories grouped above files when sorting.", foldersToggle));

            var viewBox = new ComboBox
            {
                ItemsSource = new[] { "Icon Grid", "Details List" },
                SelectedIndex = _details ? 1 : 0,
                MinWidth = 140
            };
            viewBox.SelectionChanged += (_, _) =>
            {
                var nextDetails = viewBox.SelectedIndex == 1;
                if (nextDetails == _details) return;
                ViewToggle.IsChecked = nextDetails;
            };
            contentStack.Children.Add(Card("Default view", "Switch between icon grid and details columns.", viewBox));

            var sortKeys = Enum.GetValues<SortKey>();
            var sortBox = new ComboBox
            {
                ItemsSource = sortKeys.Select(SortKeyLabel).ToArray(),
                SelectedIndex = Array.IndexOf(sortKeys, _sortKey),
                MinWidth = 150
            };
            sortBox.SelectionChanged += (_, _) =>
            {
                if (sortBox.SelectedIndex < 0) return;
                _sortKey = sortKeys[sortBox.SelectedIndex];
                SyncSortMenuState();
                SavePreferences();
                ApplyFilterAndSort(SelectedEntries().Select(e => e.FullPath).ToHashSet());
            };
            contentStack.Children.Add(Card("Sort by", "Default field used to order entries in folders without a custom sort.", sortBox));

            var descToggle = new ToggleSwitch { IsChecked = _sortDescending, OnContent = "Descending", OffContent = "Ascending" };
            descToggle.IsCheckedChanged += (_, _) =>
            {
                _sortDescending = descToggle.IsChecked == true;
                SyncSortMenuState();
                SavePreferences();
                ApplyFilterAndSort(SelectedEntries().Select(e => e.FullPath).ToHashSet());
            };
            contentStack.Children.Add(Card("Sort order", "Reverse the default sort direction.", descToggle));
        }
        else if (_activeSettingsCategory == "Devices")
        {
            var hideWinToggle = new ToggleSwitch { IsChecked = _hideWindowsDisks, OnContent = "Hidden", OffContent = "Visible" };
            hideWinToggle.IsCheckedChanged += (_, _) =>
            {
                _hideWindowsDisks = hideWinToggle.IsChecked == true;
                HideWindowsDisksItem.IsChecked = _hideWindowsDisks;
                SavePreferences();
                BuildSidebar();
            };
            contentStack.Children.Add(Card("Hide Windows disks", "Omit NTFS / Microsoft Windows partitions from the Devices sidebar.", hideWinToggle));
        }
        else if (_activeSettingsCategory == "Shortcuts")
        {
            (string Key, string Desc)[] shortcuts =
            [
                ("Ctrl + ,", "Open or close Filewave Settings"),
                ("Ctrl + H", "Toggle hidden files"),
                ("Ctrl + T / Ctrl + W", "Open or close tab"),
                ("Ctrl + F / Ctrl + L", "Search folder / Focus address bar"),
                ("Ctrl + Shift + N", "Create new folder"),
                ("F2 / F5", "Rename selection / Refresh folder"),
                ("Delete / Shift + Delete", "Move to Trash / Permanently delete"),
                ("Ctrl + Z / Ctrl + Y", "Undo / Redo delete"),
                ("Alt + Enter", "Item properties"),
            ];
            foreach (var (key, desc) in shortcuts)
            {
                var badge = new Border
                {
                    Background = panelBrush,
                    BorderBrush = borderBrush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 4),
                    Child = new TextBlock { Text = key, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = textBrush }
                };
                contentStack.Children.Add(Card(desc, null, badge));
            }
        }
        else
        {
            var openBtn = new Button { Classes = { "dialog" }, Content = "Open Folder" };
            openBtn.Click += (_, _) =>
            {
                var dir = Path.GetDirectoryName(PreferencesPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    CloseSettings();
                    Navigate(dir);
                }
            };
            contentStack.Children.Add(Card("Voltrix Filewave", $"Preferences stored in {PreferencesPath}", openBtn));
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = contentStack
        };
        Grid.SetColumn(scroller, 1);
        layout.Children.Add(scroller);

        SettingsShellBody.Child = layout;
    }
}
