using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>
/// Full-window Settings screen, laid out like Horizone IDE's SettingsView: identity block, search and grouped navigation on the
/// left, a titled card of rows (label + help on the left, control on the right) in the pane. Values save to <see cref="Store"/> as they change.
/// </summary>
public sealed class SettingsView : UserControl
{
    private sealed record Category(string Name, string Title, string? Subtitle, string Icon, string[] Labels, Func<Control> Build);

    private sealed class NavEntry
    {
        public required Category Cat; public required Border Box; public required Action<IBrush> Tint; public required TextBlock Label; public bool Selected;
    }

    // Horizone SettingsView palette
    private static IBrush B(string c) => new SolidColorBrush(Color.Parse(c));
    private static readonly IBrush Bg = B("#181818"), Card = B("#1C1C22"), CardLine = B("#282832"), RowLine = B("#23232C"), Dim = B("#7E7E8C");

    private const string LogoIcon = "logo";
    private readonly BrowserWindow _w;
    private readonly List<NavEntry> _entries = new();
    private readonly List<Control> _separators = new();
    private readonly StackPanel _navStack = new() { Margin = new Thickness(0, 2, 0, 12) };
    private readonly ScrollViewer _pane = new() { Background = Bg, Padding = new Thickness(40, 32, 48, 40), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly Dictionary<string, Control> _panes = new();
    private readonly TextBox _search;
    private NavEntry? _current;

    public SettingsView(BrowserWindow window, bool isPrivate)
    {
        _w = window;
        Background = Bg;
        Resources["ToggleSwitchKnobFillOn"] = Brushes.Black;
        Resources["ToggleSwitchKnobFillOnPointerOver"] = Brushes.Black;
        Resources["ToggleSwitchKnobFillOnPressed"] = Brushes.Black;

        // ---- identity block: Aurevia mark, name and profile
        var mark = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(8), Background = B("#2A2A38"), BorderBrush = B("#3A3A4C"), BorderThickness = new Thickness(1),
            Child = new LogoMark(28),
        };
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        who.Children.Add(new TextBlock { Text = "Aurevia", FontWeight = FontWeight.SemiBold, FontSize = 13, Foreground = Brushes.White });
        who.Children.Add(new TextBlock { Text = isPrivate ? "Private window" : "Default profile", FontSize = 11, Foreground = Dim, Margin = new Thickness(0, 2, 0, 0) });
        var identity = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(16, 16, 16, 8) };
        identity.Children.Add(mark);
        Grid.SetColumn(who, 1);
        identity.Children.Add(who);

        // ---- search
        _search = new TextBox
        {
            Watermark = "Ctrl+F to search", Height = 30, MinHeight = 0, Padding = new Thickness(10, 0), FontSize = 12, Foreground = B("#DDDDDD"),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Classes = { "bare" },
        };
        _search.TextChanged += (_, _) => FilterNav(_search.Text ?? "");
        var searchBox = new Border { Margin = new Thickness(12, 8), Background = B("#1D1D23"), CornerRadius = new CornerRadius(6), BorderBrush = B("#282832"), BorderThickness = new Thickness(1), Child = _search };

        // ---- nav
        var cats = Categories();
        string[][] groups = { new[] { "General", "Appearance", "Privacy" }, new[] { "Sounds", "Control" }, new[] { "Downloads", "Extensions" }, new[] { "About" } };
        for (int g = 0; g < groups.Length; g++)
        {
            if (g > 0)
            {
                var sep = new Border { Height = 1, Background = B("#222228"), Margin = new Thickness(14, 6) };
                _separators.Add(sep);
                _navStack.Children.Add(sep);
            }
            foreach (var name in groups[g])
            {
                var e = MakeNavEntry(cats.First(c => c.Name == name));
                _entries.Add(e);
                _navStack.Children.Add(e.Box);
            }
        }

        var sidebar = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), Background = Bg };
        sidebar.Children.Add(identity);
        Grid.SetRow(searchBox, 1);
        sidebar.Children.Add(searchBox);
        var scroll = new ScrollViewer { Content = _navStack, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 2);
        sidebar.Children.Add(scroll);

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("240,*"), Background = Bg };
        root.Children.Add(sidebar);
        Grid.SetColumn(_pane, 1);
        root.Children.Add(_pane);
        Content = root;
        Choose(_entries[0]);
    }

    public void FocusSearch() { _search.Focus(); _search.SelectAll(); }

    public void Select(string name)
    {
        var e = _entries.FirstOrDefault(x => x.Cat.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (e != null) Choose(e);
    }

    // ---------------------------------------------------------------- navigation (Horizone MakeNavEntry / Paint / Choose / FilterNav)

    private NavEntry MakeNavEntry(Category cat)
    {
        // the About entry shows the Aurevia mark, tinted with the nav colours like the other icons
        Control icon; Action<IBrush> tint;
        if (cat.Icon == LogoIcon) { var m = new LogoMark(16, followAccent: false); icon = m; tint = b => m.Tint(b); }
        else { var p = new SvgIcon { Source = BrowserWindow.Svg(cat.Icon), Width = 14, Height = 14 }; icon = p; tint = b => p.Foreground = b; }
        icon.Margin = new Thickness(0, 0, 10, 0); icon.VerticalAlignment = VerticalAlignment.Center;
        tint(B("#7E7E8C"));
        var label = new TextBlock { Text = cat.Title, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = B("#9E9EA8") };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(icon);
        Grid.SetColumn(label, 1);
        grid.Children.Add(label);
        var box = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 7), Margin = new Thickness(8, 1), Cursor = new Cursor(StandardCursorType.Hand), Child = grid };
        var entry = new NavEntry { Cat = cat, Box = box, Tint = tint, Label = label };
        box.PointerEntered += (_, _) => Paint(entry, hover: true);
        box.PointerExited += (_, _) => Paint(entry, hover: false);
        box.PointerPressed += (_, _) => Choose(entry);
        return entry;
    }

    private static void Paint(NavEntry e, bool hover)
    {
        if (e.Selected)
        {
            e.Box.Background = B("#25252D"); e.Label.Foreground = Brushes.White; e.Label.FontWeight = FontWeight.SemiBold; e.Tint(Brushes.White);
        }
        else
        {
            e.Box.Background = hover ? B("#1F1F24") : Brushes.Transparent;
            e.Label.Foreground = hover ? B("#E0E0E8") : B("#9E9EA8"); e.Label.FontWeight = FontWeight.Normal;
            e.Tint(hover ? B("#B0B0C0") : B("#7E7E8C"));
        }
    }

    private void Choose(NavEntry entry)
    {
        if (_current != null) { _current.Selected = false; Paint(_current, false); }
        _current = entry; entry.Selected = true; Paint(entry, false);
        if (!_panes.TryGetValue(entry.Cat.Name, out var pane)) _panes[entry.Cat.Name] = pane = Page(entry.Cat);
        _pane.Content = pane;
    }

    private void Rebuild(string name) { _panes.Remove(name); if (_current?.Cat.Name == name) Choose(_current); }

    private void FilterNav(string q)
    {
        q = q.Trim();
        foreach (var e in _entries)
            e.Box.IsVisible = q.Length == 0 || e.Cat.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || e.Cat.Labels.Any(l => l.Contains(q, StringComparison.OrdinalIgnoreCase));
        foreach (var s in _separators) s.IsVisible = q.Length == 0;
    }

    // ---------------------------------------------------------------- page building blocks (Horizone Build / BuildRow / LinkRow)

    private static Control Page(Category cat)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock { Text = cat.Title, FontSize = 22, FontWeight = FontWeight.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 0, 0, cat.Subtitle != null ? 6 : 22) });
        if (cat.Subtitle != null) stack.Children.Add(new TextBlock { Text = cat.Subtitle, Foreground = Dim, FontSize = 12, Margin = new Thickness(0, 0, 0, 22), TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(cat.Build());
        return stack;
    }

    /// <summary>A rounded card of rows separated by hairlines.</summary>
    private static Control CardOf(params Control[] rows)
    {
        var card = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) card.Children.Add(new Border { Height = 1, Background = RowLine });
            card.Children.Add(rows[i]);
        }
        return new Border { Background = Card, BorderBrush = CardLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true, Margin = new Thickness(0, 0, 0, 18), Child = card };
    }

    private static StackPanel Label(string label, string? help)
    {
        var s = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
        s.Children.Add(new TextBlock { Text = label, FontSize = 13, Foreground = B("#CCCCCC"), TextWrapping = TextWrapping.Wrap });
        if (help != null) s.Children.Add(new TextBlock { Text = help, Foreground = Dim, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
        return s;
    }

    private static Control Row(string label, string? help, Control editor)
    {
        var g = new Grid { Margin = new Thickness(18, 12), ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        g.Children.Add(Label(label, help));
        editor.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        return g;
    }

    private static Control Wide(string label, string? help, Control editor)
    {
        var s = new StackPanel { Margin = new Thickness(18, 14), Spacing = 10 };
        s.Children.Add(Label(label, help));
        s.Children.Add(editor);
        return s;
    }

    private static Control Info(string text) => new TextBlock { Text = text, Foreground = B("#CCCCCC"), FontSize = 13, Margin = new Thickness(18, 16), TextWrapping = TextWrapping.Wrap };

    private static ToggleSwitch Toggle(bool on, Action<bool> changed)
    {
        var t = new ToggleSwitch { IsChecked = on, OnContent = "", OffContent = "" };
        t.IsCheckedChanged += (_, _) => { changed(t.IsChecked == true); Store.Save(); };
        return t;
    }

    private static Slider Range(double min, double max, double value, double step, Action<double> changed)
    {
        var s = new Slider { Minimum = min, Maximum = max, Value = value, Width = 260, TickFrequency = step, IsSnapToTickEnabled = true };
        s.ValueChanged += (_, _) => { changed(s.Value); Store.Save(); };
        return s;
    }

    private static Control LinkRow(string text, Action action)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var label = new TextBlock { Text = text, FontSize = 13, Foreground = B("#CCCCCC"), VerticalAlignment = VerticalAlignment.Center };
        g.Children.Add(label);
        var glyph = new SvgIcon { Source = BrowserWindow.Svg("IconOpenTab"), Foreground = B("#656575"), Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(glyph, 1);
        g.Children.Add(glyph);
        var box = new Border { Padding = new Thickness(18, 13), Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), Child = g };
        box.PointerEntered += (_, _) => { box.Background = B("#22222A"); label.Foreground = Brushes.White; glyph.Foreground = B("#B0B0C0"); };
        box.PointerExited += (_, _) => { box.Background = Brushes.Transparent; label.Foreground = B("#CCCCCC"); glyph.Foreground = B("#656575"); };
        box.PointerPressed += (_, _) => action();
        return box;
    }

    // ---------------------------------------------------------------- categories

    private Category[] Categories() => new[]
    {
        new Category("General", "General", "Search and startup.", "IconSettings", new[] { "Search engine", "Continue where you left off" }, () => CardOf(
            Row("Search engine", "Used by the address bar and the Speed Dial search box.", EngineBox()),
            Row("Continue where you left off", "Reopen the tabs from last time when Aurevia starts.", Toggle(Store.Data.RestoreTabs, on => Store.Data.RestoreTabs = on)))),

        new Category("Appearance", "Appearance", "Opera GX-style theme colour; it recolours the whole browser at once.", "IconSparkle", new[] { "Theme colour", "Show sidebar" }, () => CardOf(
            Wide("Theme colour", null, Swatches()),
            Row("Show sidebar", "The GX sidebar with tools.", Toggle(Store.Data.SidebarVisible, on => { Store.Data.SidebarVisible = on; _w.ApplySidebarVisibility(); })))),

        new Category("Privacy", "Privacy & Security", null, "IconShield", new[] { "Block ads and trackers", "Clear browsing data", "Private window" }, () => CardOf(
            Row("Block ads and trackers", "Blocks ad and tracker sites and hides ad slots in pages.", Toggle(Store.Data.AdBlock, on => { Store.Data.AdBlock = on; _w.UpdateChrome(); })),
            LinkRow("Clear browsing data (GX Cleaner)", () => _w.OpenFromSettings("cleaner")),
            LinkRow("Open a private window", () => new BrowserWindow(true, null).Show()))),

        new Category("Sounds", "GX Sounds", "Synthesised live: click and tab sounds, and an endless synthwave track.", "IconVolume", new[] { "Browser sounds", "Background music", "Volume" }, () => CardOf(
            Row("Browser sounds", null, Toggle(Store.Data.Sounds, on => { Store.Data.Sounds = on; Sounds.Apply(); Sounds.Play("tab-open"); })),
            Row("Sounds volume", null, Range(0, 100, Store.Data.SoundVolume, 1, v => { Store.Data.SoundVolume = (int)v; Sounds.Apply(); })),
            Row("Background music", null, Toggle(Store.Data.Music, on => { Store.Data.Music = on; Sounds.Apply(); })),
            Row("Music volume", null, Range(0, 100, Store.Data.MusicVolume, 1, v => { Store.Data.MusicVolume = (int)v; Sounds.Apply(); })))),

        new Category("Control", "GX Control", "Limit how much memory, CPU and bandwidth the browser takes.", "IconGauge", new[] { "RAM limiter", "CPU limiter", "Network limiter" }, () => CardOf(
            Row("RAM limiter", "Over the limit, background tabs are put to sleep.", Toggle(Store.Data.RamLimiter, on => Store.Data.RamLimiter = on)),
            Row("RAM limit", null, Range(512, 16384, Store.Data.RamLimitMb, 256, v => Store.Data.RamLimitMb = (int)v)),
            Row("CPU limiter", "Run the web engine at low priority.", Toggle(Store.Data.LowPriorityEngine, on => Store.Data.LowPriorityEngine = on)),
            Row("Network limiter", OperatingSystem.IsMacOS() ? "Not available on macOS." : "Applies after a restart; set the speed in GX Control.", Toggle(Store.Data.NetLimiter, on => Store.Data.NetLimiter = on)),
            LinkRow("Open GX Control", () => _w.OpenFromSettings("control")))),

        new Category("Downloads", "Downloads", null, "IconDownload", new[] { "Download location" }, () => CardOf(
            Info("Files are saved to " + Downloads.Folder),
            LinkRow("Open downloads folder", () => Downloads.OpenWithSystem(Downloads.Folder)),
            LinkRow("Show downloads", () => _w.OpenFromSettings("downloads")))),

        new Category("Extensions", "Extensions", "Content scripts from unpacked Chrome extensions and userscripts.", "IconExtension", new[] { "Manage extensions" }, () => CardOf(
            Info($"{Extensions.All.Count} installed, {Extensions.All.Count(e => e.Enabled)} enabled."),
            LinkRow("Manage extensions", () => _w.OpenFromSettings("extensions")),
            LinkRow("Open extensions folder", () => { Directory.CreateDirectory(Extensions.Dir); Downloads.OpenWithSystem(Extensions.Dir); }))),

        new Category("About", "About", null, LogoIcon, new[] { "Version" }, () => CardOf(AboutHead(),
            LinkRow("Open Aurevia data folder", () => Downloads.OpenWithSystem(Store.Dir)),
            LinkRow("Keyboard shortcuts: Ctrl+T, Ctrl+W, Ctrl+Shift+T, Ctrl+L, Ctrl+F, Ctrl+D, Ctrl+H, Ctrl+J, Ctrl+Shift+5, F11", () => { }))),
    };

    private static Control EngineBox()
    {
        var c = new ComboBox { ItemsSource = Search.Engines.Keys.ToList(), SelectedItem = Store.Data.SearchEngine, Width = 260 };
        c.SelectionChanged += (_, _) => { if (c.SelectedItem is string s) { Store.Data.SearchEngine = s; Store.Save(); } };
        return c;
    }

    private Control Swatches()
    {
        var wrap = new WrapPanel();
        foreach (var (name, hex) in AccentTheme.Presets)
        {
            bool selected = string.Equals(Store.Data.Accent, hex, StringComparison.OrdinalIgnoreCase);
            var dot = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Margin = new Thickness(0, 0, 10, 6), Background = new SolidColorBrush(Color.Parse(hex)),
                BorderThickness = new Thickness(2), BorderBrush = selected ? Brushes.White : Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand),
            };
            ToolTip.SetTip(dot, name);
            dot.PointerPressed += (_, _) => { Store.Data.Accent = hex; Store.Save(); AccentTheme.ApplyAccent(hex); Rebuild("Appearance"); };
            wrap.Children.Add(dot);
        }
        return wrap;
    }

    private static Control AboutHead()
    {
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(18, 16) };
        head.Children.Add(new LogoMark(42) { VerticalAlignment = VerticalAlignment.Center });
        var ver = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        ver.Children.Add(new TextBlock { Text = "Version: " + typeof(SettingsView).Assembly.GetName().Version?.ToString(3), FontWeight = FontWeight.Bold, FontSize = 13.5, Foreground = Brushes.White });
        ver.Children.Add(new TextBlock { Text = "Avalonia · system web engine", FontSize = 11.5, Foreground = Dim, Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(ver, 1);
        head.Children.Add(ver);
        return head;
    }
}
