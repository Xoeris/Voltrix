using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Voltrix.Terminal;

public partial class MainWindow : Window
{
    private sealed class TabItem(TerminalView view, Border header, TextBlock label, Button closeButton)
    {
        public TerminalView View { get; } = view;
        public Border Header { get; } = header;
        public TextBlock Label { get; } = label;
        public Button CloseButton { get; } = closeButton;
        public bool IsPinned { get; set; }
        /// <summary>Unhooks this window from the view (used when the tab moves to another window).</summary>
        public Action? Detach { get; set; }
    }

    private readonly List<TabItem> _tabs = [];
    private TerminalView? _adopt;   // set for a window made by tearing a tab off another one
    private string? _adoptTitle;
    private readonly LaunchOptions _options;
    private TabItem? _active;
    private double _fontSize = 14;

    internal MainWindow(LaunchOptions options)
    {
        _options = options;
        TerminalTheme.ApplyApplicationResources();
        InitializeComponent();
        Voltrix.Shared.TabReorder.AcceptTabDrops(this, TabStrip, "xcu", AdoptDraggedTab);
        UpdateThemeChrome();
        TerminalTheme.Changed += OnThemeChanged;
        TabScrollViewer.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) < 0.001) return;
            var maxOffset = Math.Max(0, TabScrollViewer.Extent.Width - TabScrollViewer.Viewport.Width);
            TabScrollViewer.Offset = new Vector(Math.Clamp(TabScrollViewer.Offset.X - delta * 60, 0, maxOffset), 0);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        InitSettings();
        // A torn-off window must not overwrite the pinned-tab list, nor a window whose last tab was dragged elsewhere.
        Closing += (_, _) => { if (_adopt is null && _tabs.Count > 0) SavePinnedTabs(); };
        Opened += (_, _) =>
        {
            if (_adopt is { } adopted) { Activate(AttachView(adopted, initialTitle: _adoptTitle)); return; }
            RestorePinnedTabs();
            if (_tabs.Count == 0) NewTab(_options.Command, _options.WorkingDirectory);
        };
    }

    private Voltrix.Shared.SettingsMorph? _settingsMorph;
    private string _activeSettingsCategory = "General";

    private void InitSettings()
    {
        _settingsMorph = new Voltrix.Shared.SettingsMorph(
            owner: this,
            shellHost: SettingsShellHost,
            fadeOutTargets: [WorkspaceHost],
            headerHideTargets: [TabScrollViewer, NewTabBtn],
            headerShowTargets: [SettingsHeaderLabel],
            settingsButton: SettingsBtn,
            backButton: ShellBackBtn,
            onOpen: BuildSettingsView);
    }

    private void BuildSettingsView()
    {
        (string Name, Action<StackPanel> Populate)[] categories =
        [
            ("General", stack =>
            {
                var fontBox = new ComboBox
                {
                    ItemsSource = new[] { "11 pt", "12 pt", "13 pt", "14 pt", "16 pt", "18 pt", "20 pt" },
                    SelectedItem = $"{(int)_fontSize} pt",
                    MinWidth = 110
                };
                fontBox.SelectionChanged += (_, _) =>
                {
                    if (fontBox.SelectedItem is string s && int.TryParse(s.Split(' ')[0], out var sz))
                    {
                        _fontSize = sz;
                        foreach (var tab in _tabs) tab.View.SetFontSize(_fontSize);
                    }
                };
                stack.Children.Add(Voltrix.Shared.SettingsMorph.Card("Terminal font size", "Adjust the font size across all open terminal tabs.", fontBox));

                var themeBtn = new Button { Content = TerminalTheme.IsLight ? "Switch to Dark" : "Switch to Light", Padding = new Thickness(12, 6) };
                themeBtn.Click += (_, _) =>
                {
                    ToggleTheme_Click(null, new RoutedEventArgs());
                    themeBtn.Content = TerminalTheme.IsLight ? "Switch to Dark" : "Switch to Light";
                };
                stack.Children.Add(Voltrix.Shared.SettingsMorph.Card("Color theme", "Toggle XCU between Dark and Light mode (Ctrl+Shift+L).", themeBtn));
            }),
            ("Shortcuts", stack =>
            {
                (string Key, string Desc)[] shortcuts =
                [
                    ("Ctrl + ,", "Open or close XCU Settings"),
                    ("Ctrl + Shift + T", "Open new terminal tab"),
                    ("Ctrl + Shift + W", "Close current tab"),
                    ("Ctrl + Shift + K", "Clear current terminal tab (or run xcu clear)"),
                    ("Ctrl + Shift + L", "Toggle Dark / Light theme"),
                    ("Ctrl + + / - / 0", "Zoom terminal font size"),
                ];
                foreach (var (key, desc) in shortcuts)
                    stack.Children.Add(Voltrix.Shared.SettingsMorph.Card(desc, null, new TextBlock { Text = key, FontSize = 12, FontWeight = FontWeight.SemiBold }));
            }),
            ("About", stack =>
            {
                stack.Children.Add(Voltrix.Shared.SettingsMorph.Card("Voltrix XCU", "GPU-friendly Wayland terminal emulator with Xalme & XCU suite integration.", new TextBlock { Text = "v1.0", FontSize = 12 }));
            }),
        ];

        SettingsShellBody.Child = Voltrix.Shared.SettingsMorph.BuildCategoryPage(
            categories,
            _activeSettingsCategory,
            cat => { _activeSettingsCategory = cat; BuildSettingsView(); });
    }

    private void OnThemeChanged() => UpdateThemeChrome();

    private void UpdateThemeChrome()
    {
        // Sun icon when in Dark mode (click for Light), crescent moon icon when in Light mode (click for Dark).
        ThemeToggleIcon.Source = TerminalTheme.IsLight ? "Assets/icons/xoeris_moon.svg" : "Assets/icons/xoeris_sun.svg";
        var tabBrush = new SolidColorBrush(TerminalTheme.TabForeground);
        foreach (var tab in _tabs) tab.Label.Foreground = tabBrush;
    }

    private void ToggleTheme_Click(object? sender, RoutedEventArgs e)
    {
        TerminalTheme.IsLight = !TerminalTheme.IsLight;
        ShowToast(TerminalTheme.IsLight ? "Switched to Light Mode" : "Switched to Dark Mode");
    }

    public MainWindow() : this(LaunchOptions.Parse([])) { }

    /// <summary>Dragging the empty part of the extended tab bar moves the window; right-clicking it opens the Voltrix titlebar menu (separate from in-app tab context menus).</summary>
    private void TabBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node is not null && node != sender; node = node.GetVisualParent())
            if (node is Button || node.GetVisualParent() == TabStrip) return;
        if (props.IsRightButtonPressed)
        {
            if (Voltrix.Shared.TitlebarMenu.Request()) e.Handled = true;
            return;
        }
        if (e.ClickCount > 1) return;
        BeginMoveDrag(e);
    }

    /// <summary>Double-click on the empty part of the tab bar (not on a tab or a button) opens a new tab.</summary>
    private void TabBar_DoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        for (var node = e.Source as Avalonia.Visual; node is not null && node != sender; node = node.GetVisualParent())
            if (node is Button || node.GetVisualParent() == TabStrip) return;
        NewTab(LaunchOptions.DefaultShell(), _active?.View.WorkingDirectory ?? _options.WorkingDirectory);
        e.Handled = true;
    }

    private void NewTab_Click(object? sender, RoutedEventArgs e) => NewTab(LaunchOptions.DefaultShell(), _active?.View.WorkingDirectory ?? _options.WorkingDirectory);

    /// <summary>A window for a terminal torn off another window: it shows only that (still running) terminal.</summary>
    internal MainWindow(LaunchOptions options, TerminalView adopt, string? adoptTitle = null) : this(options)
    {
        _adopt = adopt;
        _adoptTitle = adoptTitle;
    }

    private TabItem NewTab(string[] command, string workingDirectory, int? insertAt = null)
        => AttachView(new TerminalView(command, workingDirectory, _fontSize) { IsVisible = false }, insertAt);

    private TabItem AttachView(TerminalView view, int? insertAt = null, string? initialTitle = null)
    {
        var label = new Voltrix.Shared.MarqueeTextBlock { Text = string.IsNullOrWhiteSpace(initialTitle) ? "XCU" : initialTitle, Foreground = new SolidColorBrush(TerminalTheme.TabForeground), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button { Content = "×", Classes = { "chrome" }, Width = 20, Height = 20 };
        ToolTip.SetTip(close, "Close tab");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(label);
        Grid.SetColumn(close, 1);
        grid.Children.Add(close);
        var header = new Border { Classes = { "tab" }, Child = grid };
        var tab = new TabItem(view, header, label, close);

        header.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(header);
            if (point.Properties.IsMiddleButtonPressed) CloseTab(tab);
            else if (point.Properties.IsRightButtonPressed)
            {
                tab.Header.ContextMenu?.Open(tab.Header);
                e.Handled = true;
            }
            else if (point.Properties.IsLeftButtonPressed) Activate(tab);
        };
        close.Click += (_, e) => { CloseTab(tab, force: true); e.Handled = true; };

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
        header.ContextMenu = tabMenu;

        Action<string> onTitle = title => { label.Text = title; if (_active == tab) Title = title + " — Terminal"; };
        Action onExit = () => CloseTab(tab, force: true, closeWindowIfLast: true);   // `exit` in the last tab still closes the window
        Action<double> onFont = size => _fontSize = size;
        Action<string> onNotice = ShowToast;
        view.TitleChanged += onTitle;
        view.ProcessExited += onExit;
        view.FontSizeChanged += onFont;
        view.Notice += onNotice;
        tab.Detach = () => { view.TitleChanged -= onTitle; view.ProcessExited -= onExit; view.FontSizeChanged -= onFont; view.Notice -= onNotice; };

        var index = insertAt is { } idx ? Math.Clamp(idx, 0, _tabs.Count) : _tabs.Count;
        _tabs.Insert(index, tab);
        TabStrip.Children.Insert(index, header);
        Voltrix.Shared.TabReorder.Attach(
            header,
            TabStrip,
            (oldIndex, newIndex) =>
            {
                if (oldIndex < 0 || oldIndex >= _tabs.Count || newIndex < 0 || newIndex >= _tabs.Count) return;
                var moved = _tabs[oldIndex];
                _tabs.RemoveAt(oldIndex);
                _tabs.Insert(newIndex, moved);
                SavePinnedTabs();
            },
            screen => TearOffTab(tab, screen),
            canTearOff: () => _tabs.Count >= 2,
            getLabel: () => label.Text ?? "XCU",
            dragKind: "xcu",
            dragTab: tab,
            getPayload: () => string.IsNullOrWhiteSpace(tab.View.WorkingDirectory) ? _options.WorkingDirectory : tab.View.WorkingDirectory,
            adoptedExternally: () => CloseTab(tab, force: true, closeWindowIfLast: true));
        Content.Children.Add(view);
        Activate(tab);
        return tab;
    }

    private static string PinnedTabsPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "xcu-pinned-tabs.json");

    private void SavePinnedTabs()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PinnedTabsPath)!);
            var dirs = _tabs.Where(t => t.IsPinned)
                .Select(t => string.IsNullOrWhiteSpace(t.View.WorkingDirectory) ? _options.WorkingDirectory : t.View.WorkingDirectory)
                .ToArray();
            var tmp = PinnedTabsPath + ".tmp";
            File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(dirs));
            File.Move(tmp, PinnedTabsPath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void RestorePinnedTabs()
    {
        try
        {
            if (!File.Exists(PinnedTabsPath)) return;
            var dirs = System.Text.Json.JsonSerializer.Deserialize<string[]>(File.ReadAllText(PinnedTabsPath));
            if (dirs is null) return;
            foreach (var dir in dirs)
            {
                var wd = !string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir) ? dir : _options.WorkingDirectory;
                var tab = NewTab(LaunchOptions.DefaultShell(), wd);
                tab.IsPinned = true;
                tab.Header.Classes.Set("pinned", true);
                tab.CloseButton.IsVisible = false;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
    }

    private void TogglePinTab(TabItem tab)
    {
        tab.IsPinned = !tab.IsPinned;
        tab.Header.Classes.Set("pinned", tab.IsPinned);
        tab.CloseButton.IsVisible = !tab.IsPinned;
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
        SavePinnedTabs();
    }

    private void DuplicateTab(TabItem tab)
    {
        var pinnedCount = _tabs.Count(t => t.IsPinned);
        var insertAt = Math.Max(_tabs.IndexOf(tab) + 1, pinnedCount);
        NewTab(LaunchOptions.DefaultShell(), tab.View.WorkingDirectory, insertAt);
    }

    private void CloseOtherTabs(TabItem keep)
    {
        foreach (var other in _tabs.Where(t => t != keep && !t.IsPinned).ToList())
            CloseTab(other, force: true);
    }

    private readonly Avalonia.Threading.DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        Toast.IsVisible = true;
        _toastTimer.Stop();
        _toastTimer.Tick -= HideToast;
        _toastTimer.Tick += HideToast;
        _toastTimer.Start();
    }

    private void HideToast(object? sender, EventArgs e)
    {
        _toastTimer.Stop();
        Toast.IsVisible = false;
    }

    private void Activate(TabItem tab)
    {
        _active = tab;
        foreach (var other in _tabs)
        {
            var isActive = other == tab;
            other.View.IsVisible = isActive;
            other.Header.Classes.Set("active", isActive);
        }
        Title = tab.Label.Text + " — Terminal";
        Avalonia.Threading.Dispatcher.UIThread.Post(() => tab.Header.BringIntoView(), Avalonia.Threading.DispatcherPriority.Loaded);
        tab.View.Focus();
    }

    /// <summary>A tab dropped off the tab strip moves to a new window; its shell keeps running.</summary>
    private void TearOffTab(TabItem tab, PixelPoint screen)
    {
        if (_tabs.Count < 2 || !_tabs.Contains(tab)) return;
        var title = tab.Label.Text;
        DetachForMove(tab);
        var window = new MainWindow(_options, tab.View, title);
        if (screen.X > 0 || screen.Y > 0)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(Math.Max(0, screen.X - 160), Math.Max(0, screen.Y - 20));
        }
        Voltrix.Shared.TabReorder.AnimateWindowOpen(window);
        window.Show();
    }

    /// <summary>Takes a tab out of this window with its shell still running (it moves to another window); a window
    /// left without tabs closes.</summary>
    private void DetachForMove(TabItem tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        _tabs.RemoveAt(index);
        TabStrip.Children.Remove(tab.Header);
        Content.Children.Remove(tab.View);
        tab.Detach?.Invoke();
        tab.View.IsVisible = false;
        // Flush this window's LayoutManager before another window adopts tab.View (prevents InvalidateArrange on wrong LayoutManager).
        UpdateLayout();
        if (_tabs.Count == 0) { Close(); return; }
        if (_active == tab) Activate(_tabs[Math.Min(index, _tabs.Count - 1)]);
        SavePinnedTabs();
    }

    /// <summary>A tab dragged here from another XCU window joins this one at <paramref name="index"/>.</summary>
    private bool AdoptDraggedTab(Voltrix.Shared.TabReorder.TabDrag drag, int index)
    {
        if (drag.Source is MainWindow source && drag.Tab is TabItem tab && source._tabs.Contains(tab))
        {
            var title = tab.Label.Text;
            source.DetachForMove(tab);
            Activate(AttachView(tab.View, index, title));
            Activate();
            return true;
        }
        // Cross-process XCU drag: open a shell tab in the transferred working directory at the drop index.
        if (!string.IsNullOrWhiteSpace(drag.Payload))
        {
            var wd = Directory.Exists(drag.Payload) ? drag.Payload : _options.WorkingDirectory;
            var created = NewTab(LaunchOptions.DefaultShell(), wd);
            var from = _tabs.IndexOf(created);
            var target = Math.Clamp(index, 0, _tabs.Count - 1);
            if (from >= 0 && from != target)
            {
                _tabs.RemoveAt(from);
                _tabs.Insert(target, created);
                TabStrip.Children.Move(from, target);
            }
            Activate(created);
            Activate();
            return true;
        }
        return false;
    }

    /// <summary>Closing the last tab opens a fresh default one in its place, unless the window should go with it
    /// (the shell exited, or the tab moved to another window).</summary>
    private void CloseTab(TabItem tab, bool force = false, bool closeWindowIfLast = false)
    {
        if (tab.IsPinned && !force) return;
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
        if (_tabs.Count == 1 && !closeWindowIfLast)
        {
            NewTab(LaunchOptions.DefaultShell(), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            index = _tabs.IndexOf(tab);
        }
        _tabs.RemoveAt(index);
        TabStrip.Children.Remove(tab.Header);
        Content.Children.Remove(tab.View);
        tab.View.Shutdown();
        if (_tabs.Count == 0) { Close(); return; }
        if (_active == tab) Activate(_tabs[Math.Min(index, _tabs.Count - 1)]);
    }

    private void Cycle(int step)
    {
        if (_active is null || _tabs.Count < 2) return;
        Activate(_tabs[(_tabs.IndexOf(_active) + step + _tabs.Count) % _tabs.Count]);
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (ctrl && shift && e.Key == Key.T) NewTab(LaunchOptions.DefaultShell(), _active?.View.WorkingDirectory ?? _options.WorkingDirectory);
        else if (ctrl && shift && e.Key == Key.W) { if (_active is not null) CloseTab(_active); }
        else if (ctrl && shift && e.Key == Key.N) StartNewWindow();
        else if (ctrl && shift && e.Key == Key.L) ToggleTheme_Click(null, new RoutedEventArgs());
        else if (ctrl && e.Key == Key.Tab) Cycle(shift ? -1 : 1);
        else if (ctrl && shift && e.Key == Key.PageDown) Cycle(1);
        else if (ctrl && shift && e.Key == Key.PageUp) Cycle(-1);
        else if (alt && !ctrl && e.Key is >= Key.D1 and <= Key.D9 && !shift)
        {
            var index = e.Key - Key.D1;
            if (index < _tabs.Count) Activate(_tabs[index]);
        }
        else return;
        e.Handled = true;
    }

    private bool _exitConfirmed;

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_exitConfirmed && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            var busyCommands = _tabs
                .Select(t => t.View.ForegroundCommandName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Cast<string>()
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var busyCount = _tabs.Count(t => t.View.HasRunningCommand);

            string? title = null, message = null, confirmLabel = null;
            bool destructive = true;
            if (busyCount > 0)
            {
                title = "Command still running";
                var names = busyCommands.Count > 0 ? $"“{string.Join(", ", busyCommands.Take(4))}”" : (busyCount == 1 ? "A command" : $"{busyCount} commands");
                message = $"{names} {(busyCount == 1 ? "is" : "are")} still running in XCU. Closing this window will terminate {(busyCount == 1 ? "the active process" : "all active processes")}.";
                confirmLabel = "Terminate & Exit";
            }
            else if (_tabs.Count > 1)
            {
                title = "Close XCU Terminal?";
                message = $"You have {_tabs.Count} terminal tabs open. Closing this window will end all shell sessions.";
                confirmLabel = "Close all tabs";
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
        _exitConfirmed = true;
        Close();
    }

    private void StartNewWindow()
    {
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath ?? "Voltrix.Terminal") { UseShellExecute = false };
            start.ArgumentList.Add("--working-directory");
            start.ArgumentList.Add(_active?.View.WorkingDirectory ?? _options.WorkingDirectory);
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    protected override void OnClosed(EventArgs e)
    {
        TerminalTheme.Changed -= OnThemeChanged;
        foreach (var tab in _tabs.ToArray()) tab.View.Shutdown();
        base.OnClosed(e);
    }
}
