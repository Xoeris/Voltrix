using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Voltrix.Settings;

public partial class SettingsWindow : Window
{
    private readonly List<SettingsPage> _pages =
    [
        new GeneralPage(), new AppearancePage(), new DisplayPage(), new SoundPage(),
        new NetworkPage(), new PowerPage(), new UpdatePage(), new ShortcutsPage(), new AboutPage()
    ];
    private readonly Dictionary<SettingsPage, Control> _built = [];
    private readonly Dictionary<SettingsPage, Button> _buttons = [];
    private SettingsPage? _current;
    private FileSystemWatcher? _modeWatcher;
    private readonly DispatcherTimer _modeReloadTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };

    public SettingsWindow() : this("General") { }

    public SettingsWindow(string initialPage)
    {
        InitializeComponent();
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, isLight => ThemeToggleIcon.Source = isLight ? "Assets/icons/xoeris_moon.svg" : "Assets/icons/xoeris_sun.svg");
        Ui.ErrorHandler = message => PageDescription.Text = "Something went wrong: " + message;
        foreach (var page in _pages) AddNavigation(page);
        Navigate(Resolve(initialPage));
        StartModeWatcher();
        Closed += (_, _) =>
        {
            _modeReloadTimer.Stop();
            _modeWatcher?.Dispose();
            _modeWatcher = null;
        };
    }

    private void TitleBar_PointerPressed(object? sender, Avalonia.Input.PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node is not null && !ReferenceEquals(node, sender); node = Avalonia.VisualTree.VisualExtensions.GetVisualParent(node))
            if (node is Button) return;
        if (props.IsRightButtonPressed)
        {
            if (Voltrix.Shared.TitlebarMenu.Request()) e.Handled = true;
            return;
        }
        BeginMoveDrag(e);
    }

    private void StartModeWatcher()
    {
        try
        {
            var dir = Path.GetDirectoryName(Voltrix.Shared.AccentTheme.ConfigPath)!;
            Directory.CreateDirectory(dir);
            _modeReloadTimer.Tick += (_, _) =>
            {
                _modeReloadTimer.Stop();
                Voltrix.Shared.AccentTheme.ForceReload();
                _built.Clear();
                if (_current is not null) Navigate(_current);
            };
            void OnChanged(object? _, FileSystemEventArgs e)
            {
                if (e.Name is not null && !e.Name.StartsWith("current-mode.json", StringComparison.Ordinal)) return;
                Dispatcher.UIThread.Post(() => { _modeReloadTimer.Stop(); _modeReloadTimer.Start(); });
            }
            _modeWatcher = new FileSystemWatcher(dir, "*.json*")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            _modeWatcher.Changed += OnChanged;
            _modeWatcher.Created += OnChanged;
            _modeWatcher.Renamed += (_, e) => OnChanged(null, e);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private SettingsPage Resolve(string key)
    {
        key = key.ToLowerInvariant() switch
        {
            "connectivity" or "bluetooth" or "wifi" or "wi-fi" => "network",
            "dock" or "island" or "input" or "keyboard" or "touchpad" => "general",
            "display" or "monitors" => "display",
            "battery" or "thermal" => "power",
            "updates" or "upgrade" or "packages" => "update",
            var other => other
        };
        return _pages.FirstOrDefault(page => page.Key.Equals(key, StringComparison.OrdinalIgnoreCase)) ?? _pages[0];
    }

    private void AddNavigation(SettingsPage page)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        row.Children.Add(new VoltrixIcons.SvgIcon
        {
            Source = page.Icon, Width = 18, Height = 18,
            Foreground = new SolidColorBrush(Color.Parse("#9A9AAA")), VerticalAlignment = VerticalAlignment.Center
        });
        row.Children.Add(new Voltrix.Shared.MarqueeTextBlock { Text = page.Title, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 160 });
        var button = new Button { Classes = { "nav" }, Content = row };
        button.Click += (_, _) => Navigate(page);
        _buttons[page] = button;
        NavPanel.Children.Add(button);
    }

    private async void Navigate(SettingsPage page)
    {
        _current = page;
        foreach (var (candidate, button) in _buttons) button.Classes.Set("active", candidate == page);
        PageTitle.Text = page.Title;
        PageDescription.Text = page.Description;
        if (!_built.TryGetValue(page, out var content)) _built[page] = content = page.Build(this);
        PageHost.Content = content;
        try { await page.OnShownAsync(); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (_current == page) PageDescription.Text = page.Description + " (some values could not be loaded)";
        }
    }
}
