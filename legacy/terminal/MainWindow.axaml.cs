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
    private sealed class TabItem(TerminalView view, Border header, TextBlock label)
    {
        public TerminalView View { get; } = view;
        public Border Header { get; } = header;
        public TextBlock Label { get; } = label;
    }

    private readonly List<TabItem> _tabs = [];
    private readonly LaunchOptions _options;
    private TabItem? _active;
    private double _fontSize = 14;

    internal MainWindow(LaunchOptions options)
    {
        _options = options;
        InitializeComponent();
        AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) => { if (_tabs.Count == 0) NewTab(_options.Command, _options.WorkingDirectory); };
    }

    public MainWindow() : this(LaunchOptions.Parse([])) { }

    /// <summary>Double-click on the empty part of the tab bar (not on a tab or a button) opens a new tab.</summary>
    private void TabBar_DoubleTapped(object? sender, Avalonia.Input.TappedEventArgs e)
    {
        for (var node = e.Source as Avalonia.Visual; node is not null && node != sender; node = node.GetVisualParent())
            if (node is Button || node.GetVisualParent() == TabStrip) return;
        NewTab(LaunchOptions.DefaultShell(), _active?.View.WorkingDirectory ?? _options.WorkingDirectory);
        e.Handled = true;
    }

    private void NewTab_Click(object? sender, RoutedEventArgs e) => NewTab(LaunchOptions.DefaultShell(), _active?.View.WorkingDirectory ?? _options.WorkingDirectory);

    private void NewTab(string[] command, string workingDirectory)
    {
        var view = new TerminalView(command, workingDirectory, _fontSize) { IsVisible = false };
        var label = new Voltrix.Shared.MarqueeTextBlock { Text = "Terminal", Foreground = new SolidColorBrush(Color.Parse("#D8D8E2")), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var close = new Button { Content = "×", Classes = { "chrome" }, Width = 20, Height = 20 };
        ToolTip.SetTip(close, "Close tab");
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        grid.Children.Add(label);
        Grid.SetColumn(close, 1);
        grid.Children.Add(close);
        var header = new Border { Classes = { "tab" }, Child = grid };
        var tab = new TabItem(view, header, label);

        header.PointerPressed += (_, e) =>
        {
            var point = e.GetCurrentPoint(header);
            if (point.Properties.IsMiddleButtonPressed) CloseTab(tab);
            else if (point.Properties.IsLeftButtonPressed) Activate(tab);
        };
        close.Click += (_, e) => { CloseTab(tab); e.Handled = true; };
        view.TitleChanged += title => { label.Text = title; if (_active == tab) Title = title + " — Terminal"; };
        view.ProcessExited += () => CloseTab(tab);
        view.FontSizeChanged += size => _fontSize = size;
        view.Notice += ShowToast;

        _tabs.Add(tab);
        TabStrip.Children.Add(header);
        Content.Children.Add(view);
        Activate(tab);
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
        tab.View.Focus();
    }

    private void CloseTab(TabItem tab)
    {
        var index = _tabs.IndexOf(tab);
        if (index < 0) return;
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
        foreach (var tab in _tabs.ToArray()) tab.View.Shutdown();
        base.OnClosed(e);
    }
}
