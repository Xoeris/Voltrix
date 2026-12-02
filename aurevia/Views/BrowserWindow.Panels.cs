using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Aurevia.Controls;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>Opera GX sidebar on Horizone's activity bar: messenger/player web panels, GX Control, GX Cleaner, bookmarks, history, settings.</summary>
public partial class BrowserWindow
{
    private sealed record WebPanel(string Id, string Name, string Url, bool ChromeUa = false, string? Icon = null);

    private static readonly WebPanel[] WebPanels = Array.Empty<WebPanel>();
    private static readonly WebPanel AiPanel = new("ai", "AI", "https://claude.ai");
    internal static readonly string[] WebPanelIds = WebPanels.Select(w => w.Id).ToArray();
    internal static readonly string[] WebPanelNames = WebPanels.Select(w => w.Name).ToArray();

    private const string ChromeUa = "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Safari/537.36";

    private static readonly (string Id, string Icon, string Name)[] NativePanels =
    {
        ("control", "IconGauge", "GX Control"), ("cleaner", "IconBroom", "GX Cleaner"),
        ("bookmarks", "IconStar", "Bookmarks"), ("pinboards", "IconPin", "Pinboards"), ("history", "IconHistory", "History"),
        ("downloads", "IconDownload", "Downloads"), ("extensions", "IconExtension", "Extensions"),
    };

    private readonly Dictionary<string, AureviaWebView> _panelViews = new();   // kept alive so messengers stay signed in and keep notifying
    private Control? _nativePanel;
    private string? _openPanel;
    private double _panelWidth = 380;

    internal void ApplySidebarVisibility()
    {
        ContentGrid.ColumnDefinitions[0].Width = new GridLength(Store.Data.SidebarVisible ? 46 : 0);
        ActivityBorder.IsVisible = Store.Data.SidebarVisible;
        SidebarToggleBtn.Tag = Store.Data.SidebarVisible ? "Active" : null;
    }

    private void BuildSidebar()
    {
        ActivityStack.Children.Clear();
        ActivityBottom.Children.Clear();
        Button Act(string id, Control content, string tip, Action click)
        {
            var b = new Button { Classes = { "activity" }, Content = content, Tag = _openPanel == id ? "Active" : null };
            ToolTip.SetTip(b, tip);
            ToolTip.SetPlacement(b, PlacementMode.Right);
            b.Click += (_, _) => click();
            return b;
        }
        SvgIcon Glyph(string key) => new() { Source = Svg(key), Width = 18, Height = 18 };
        Control Sep() => new Border { Height = 1, Margin = new Thickness(10, 6), Background = (IBrush?)Application.Current!.FindResource("T_2B2B2B") };
        (string Id, string Icon, string Name) N(string id) => NativePanels.First(p => p.Id == id);

        ActivityStack.Children.Add(Act("speeddial", Glyph("IconSpeedDial"), "Speed Dial", ShowSpeedDial));
        foreach (var id in new[] { "control", "cleaner" }) { var p = N(id); ActivityStack.Children.Add(Act(id, Glyph(p.Icon), p.Name, () => OpenPanel(id))); }
        ActivityStack.Children.Add(Sep());
        // no Settings entry here: Settings lives on the title-bar gear
        foreach (var id in new[] { "bookmarks", "pinboards", "history", "downloads", "extensions" }) { var p = N(id); ActivityStack.Children.Add(Act(id, Glyph(p.Icon), p.Name, () => OpenPanel(id))); }
    }

    private static async Task SetFaviconAsync(Image img, string url) => img.Source = await Favicons.GetAsync(url);

    internal void TogglePanelEnabled(string id)
    {
        if (!Store.Data.Panels.Remove(id)) Store.Data.Panels.Add(id);
        Store.Save();
        if (_openPanel == id && !Store.Data.Panels.Contains(id)) ClosePanel();
        BuildSidebar();
    }

    private void OpenPanel(string id)
    {
        if (_openPanel == id) { ClosePanel(); return; }
        _openPanel = id;
        SidePanel.IsVisible = SideSplitter.IsVisible = true;
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(_panelWidth);
        ContentGrid.ColumnDefinitions[1].MinWidth = 260;
        ContentGrid.ColumnDefinitions[2].Width = new GridLength(4);

        var web = id == "ai" ? AiPanel : WebPanels.FirstOrDefault(w => w.Id == id);
        foreach (var v in _panelViews.Values) v.IsVisible = false;
        if (_nativePanel != null) { SidePanelHost.Children.Remove(_nativePanel); _nativePanel = null; }
        SidePanelPopOutBtn.IsVisible = web != null;
        if (web != null && EngineMissing)
        {
            SidePanelTitle.Text = web.Name.ToUpperInvariant();
            _nativePanel = Scroll(new SelectableTextBlock { Text = EngineMissingText, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12) });
            SidePanelHost.Children.Add(_nativePanel);
        }
        else if (web != null)
        {
            SidePanelTitle.Text = web.Name.ToUpperInvariant();
            if (!_panelViews.TryGetValue(id, out var view))
            {
                view = NewWebView();
                if (web.ChromeUa) view.UserAgent = ChromeUa;
                var panelView = view;
                HookPageFeatures(view, () => null, () => web.Url);
                view.NavigationCompleted += async (_, _) => { try { await panelView.InvokeScript(BridgeScript); } catch { } };
                view.NewWindowRequested += (_, e) => { e.Handled = true; string? u = e.Request?.AbsoluteUri; if (u != null) Post(() => OpenTab(u)); };
                _panelViews[id] = view;
                SidePanelHost.Children.Add(view);
                CookieKeeper.WhenReady(panelView, _incognito, () => NavigateSafe(panelView, new Uri(web.Url)));   // signed-in side apps (WhatsApp, Telegram, ...) stay signed in
            }
            view.IsVisible = true;
        }
        else ShowNativePanel(id);
        AiBtn.Tag = id == "ai" ? "Active" : null;
        BuildSidebar();
    }

    private void ClosePanel()
    {
        if (ContentGrid.ColumnDefinitions[1].ActualWidth > 0) _panelWidth = ContentGrid.ColumnDefinitions[1].ActualWidth;
        _openPanel = null;
        foreach (var v in _panelViews.Values) v.IsVisible = false;
        if (_nativePanel != null) { SidePanelHost.Children.Remove(_nativePanel); _nativePanel = null; }
        SidePanel.IsVisible = SideSplitter.IsVisible = false;
        ContentGrid.ColumnDefinitions[1].MinWidth = 0;
        ContentGrid.ColumnDefinitions[1].Width = new GridLength(0);
        ContentGrid.ColumnDefinitions[2].Width = new GridLength(0);
        AiBtn.Tag = null;
        BuildSidebar();
    }

    private void PopOutPanel()
    {
        var web = _openPanel == "ai" ? AiPanel : WebPanels.FirstOrDefault(w => w.Id == _openPanel);
        if (web == null) return;
        string url = OperatingSystem.IsLinux() ? web.Url : (_panelViews.TryGetValue(web.Id, out var v) && v.Source != null ? v.Source.AbsoluteUri : web.Url);
        ClosePanel();
        OpenTab(url);
    }

    private void ShowNativePanel(string id)
    {
        if (_nativePanel != null) SidePanelHost.Children.Remove(_nativePanel);
        SidePanelTitle.Text = NativePanels.First(p => p.Id == id).Name.ToUpperInvariant();
        _nativePanel = id switch
        {
            "control" => BuildControlPanel(),
            "cleaner" => BuildCleanerPanel(),
            "bookmarks" => BuildBookmarksPanel(),
            "history" => BuildHistoryPanel(),
            "pinboards" => BuildPinboardsPanel(),
            "downloads" => BuildDownloadsPanel(),
            _ => BuildExtensionsPanel(),
        };
        SidePanelHost.Children.Add(_nativePanel);
    }

    // ---------------------------------------------------------------- building blocks

    private static TextBlock Section(string text) => new() { Classes = { "section" }, Text = text };
    private static TextBlock Dim(string text) => new() { Classes = { "dim" }, Text = text, TextWrapping = TextWrapping.Wrap };

    /// <summary>Panel body; arguments are controls or arrays of controls (whole sections).</summary>
    private static ScrollViewer Scroll(params object[] children)
    {
        var sp = new StackPanel { Margin = new Thickness(14, 2, 14, 14) };
        foreach (var c in children)
            if (c is Control one) sp.Children.Add(one);
            else if (c is IEnumerable<Control> many) foreach (var m in many) sp.Children.Add(m);
        return new ScrollViewer { Content = sp, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    private static ToggleSwitch Switch(string label, bool on, Action<bool> changed)
    {
        var s = new ToggleSwitch { Content = label, IsChecked = on, FontSize = 12 };
        s.IsCheckedChanged += (_, _) => changed(s.IsChecked == true);
        return s;
    }

    /// <summary>A clickable site row (favicon, title, sub-line) as in Horizone's popup items.</summary>
    private Button LinkRow(string title, string url, string sub, Action? remove)
    {
        var icon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (!_incognito) _ = SetFaviconAsync(icon, url);
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = string.IsNullOrWhiteSpace(title) ? url : title, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12 },
                new TextBlock { Text = sub, Classes = { "dim" }, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(icon);
        Grid.SetColumn(text, 1); grid.Children.Add(text);
        var b = new Button { Classes = { "popupItem" }, Content = grid };
        ToolTip.SetTip(b, url);
        b.Click += (_, _) => { if (_active?.Url.Length == 0) Go(url); else OpenTab(url); };
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open in new tab", () => OpenTab(url)));
        menu.Items.Add(Item("Open in private window", () => new BrowserWindow(true, new[] { url }).Show()));
        if (remove != null) menu.Items.Add(Item("Remove", remove));
        b.ContextMenu = menu;
        return b;
    }

    // ---------------------------------------------------------------- History

    private Control BuildHistoryPanel()
    {
        var search = new TextBox { Classes = { "bare" }, Watermark = "Search history" };
        var list = new StackPanel();
        void Fill()
        {
            list.Children.Clear();
            string q = search.Text ?? "";
            var rows = Store.Data.History.Where(h => q.Length == 0 || h.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || h.Url.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(400);
            foreach (var day in rows.GroupBy(h => h.When.Date))
            {
                list.Children.Add(Section(day.Key == DateTime.Today ? "TODAY" : day.Key == DateTime.Today.AddDays(-1) ? "YESTERDAY" : day.Key.ToString("dddd, d MMMM yyyy").ToUpperInvariant()));
                foreach (var h in day)
                {
                    var entry = h;
                    list.Children.Add(LinkRow(h.Title, h.Url, h.When.ToString("HH:mm") + "  ·  " + (Uri.TryCreate(h.Url, UriKind.Absolute, out var u) ? u.Host : h.Url),
                        () => { Store.Data.History.Remove(entry); Store.Save(); Fill(); }));
                }
            }
            if (list.Children.Count == 0) list.Children.Add(Dim(q.Length > 0 ? "No matches." : _incognito ? "Private windows do not save history." : "No history yet."));
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
        var clear = new Button { Classes = { "inactive" }, Content = "Clear browsing history", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(14, 8) };
        clear.Click += (_, _) => { Store.Data.History.Clear(); Store.Save(); Fill(); Status("History cleared"); };
        var top = new Border { Classes = { "field" }, Height = 30, Margin = new Thickness(14, 10, 14, 4), Child = search };
        var dock = new DockPanel();
        DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);
        DockPanel.SetDock(clear, Dock.Bottom); dock.Children.Add(clear);
        dock.Children.Add(Scroll(list));
        return dock;
    }

    // ---------------------------------------------------------------- Bookmarks

    private Control BuildBookmarksPanel()
    {
        var list = new StackPanel();
        foreach (var b in Store.Data.Bookmarks.ToList())
        {
            var bm = b;
            list.Children.Add(LinkRow(b.Title, b.Url, Uri.TryCreate(b.Url, UriKind.Absolute, out var u) ? u.Host : b.Url,
                () => { Store.Data.Bookmarks.Remove(bm); Store.Save(); ShowNativePanel("bookmarks"); UpdateChrome(); }));
        }
        if (list.Children.Count == 0) list.Children.Add(Dim("No bookmarks yet. Press Ctrl+D or the star in the address bar to bookmark a page."));
        var add = new Button { Classes = { "accentFlat" }, Content = "Bookmark current page", Margin = new Thickness(14, 8), IsEnabled = _active?.Url.Length > 0 };
        add.Click += (_, _) => ToggleBookmark();
        var dock = new DockPanel();
        DockPanel.SetDock(add, Dock.Bottom); dock.Children.Add(add);
        dock.Children.Add(Scroll(new Border { Height = 8 }, list));
        return dock;
    }

    // ---------------------------------------------------------------- GX Control

    private TextBlock? _ramText;
    private ProgressBar? _ramBar;
    private StackPanel? _hotTabs;

    private Control BuildControlPanel()
    {
        _ramText = new TextBlock { FontSize = 26, FontWeight = FontWeight.Bold };
        _ramText.Bind(TextBlock.ForegroundProperty, _ramText.GetResourceObservable("Accent"));
        _ramBar = new ProgressBar { Height = 6, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 6, 0, 10) };
        var limitLabel = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        var slider = new Slider { Minimum = 512, Maximum = 16384, SmallChange = 256, LargeChange = 1024, TickFrequency = 256, IsSnapToTickEnabled = true, Value = Store.Data.RamLimitMb };
        void Label() => limitLabel.Text = $"Limit: {Store.Data.RamLimitMb} MB";
        slider.ValueChanged += (_, _) => { Store.Data.RamLimitMb = (int)slider.Value; Label(); Store.Save(); UpdateControlPanel(); };
        Label();
        _hotTabs = new StackPanel();
        UpdateControlPanel();

        return Scroll(
            Section("RAM LIMITER"),
            _ramText, _ramBar,
            Switch("Hard limit", Store.Data.RamLimiter, on => { Store.Data.RamLimiter = on; Store.Save(); UpdateControlPanel(); }),
            limitLabel, slider,
            Dim("Over the limit, Aurevia puts the least recently used background tabs to sleep. A sleeping tab reloads when you open it."),
            Section("CPU LIMITER"),
            Switch("Run the web engine at low priority", Store.Data.LowPriorityEngine, on => { Store.Data.LowPriorityEngine = on; Store.Save(); }),
            Dim("Lowers the priority of the page processes so games and other apps get the CPU first."),
            NetworkLimiterSection(),
            Section("HOT TABS KILLER"),
            _hotTabs);
    }

    private void UpdateControlPanel()
    {
        if (_ramText == null || _ramBar == null || _hotTabs == null || _openPanel != "control") return;
        _ramText.Text = $"{_ramMb} MB";
        UpdateNetText();
        _ramBar.Value = Math.Min(100, _ramMb * 100.0 / Math.Max(1, Store.Data.RamLimitMb));
        _hotTabs.Children.Clear();
        foreach (var t in _tabs.Where(t => t.Url.Length > 0).OrderByDescending(t => t.LastActive))
        {
            var tab = t;
            string state = tab == _active ? "Active" : tab.Web == null ? "Sleeping" : "Loaded";
            var sleep = new Button { Classes = { "inactive" }, Content = "Sleep", IsEnabled = state == "Loaded", Margin = new Thickness(6, 0, 0, 0) };
            sleep.Click += (_, _) => Unload(tab);
            var close = new Button { Classes = { "inactive" }, Content = "Close", Margin = new Thickness(6, 0, 0, 0) };
            close.Click += (_, _) => { CloseTab(tab); UpdateControlPanel(); };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new TextBlock { Text = tab.Title, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }, Dim(state) } };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(0, 3) };
            row.Children.Add(text);
            Grid.SetColumn(sleep, 1); row.Children.Add(sleep);
            Grid.SetColumn(close, 2); row.Children.Add(close);
            _hotTabs.Children.Add(row);
        }
        if (_hotTabs.Children.Count == 0) _hotTabs.Children.Add(Dim("No open pages."));
    }

    // ---------------------------------------------------------------- GX Cleaner

    private Control BuildCleanerPanel()
    {
        var history = new CheckBox { Content = "Browsing history", IsChecked = true };
        var cookies = new CheckBox { Content = "Cookies (signs you out of sites)" };
        var cache = new CheckBox { Content = "Cache and site storage (on next start)" };
        var closed = new CheckBox { Content = "Recently closed tabs", IsChecked = true };
        var result = Dim("");
        var clean = new Button { Classes = { "accentFlat" }, Content = "Clean", Margin = new Thickness(0, 14, 0, 8) };
        clean.Click += async (_, _) =>
        {
            var done = new List<string>();
            if (history.IsChecked == true) { int n = Store.Data.History.Count; Store.Data.History.Clear(); done.Add($"{n} history entries"); }
            if (closed.IsChecked == true) { done.Add($"{_closed.Count} closed tabs"); _closed.Clear(); }
            if (cookies.IsChecked == true) done.Add(await DeleteCookiesAsync());
            if (cache.IsChecked == true) { Store.RequestWebDataWipe(); done.Add("cache and site storage (restart Aurevia to finish)"); }
            Store.Save();
            result.Text = done.Count > 0 ? "Cleaned: " + string.Join(", ", done) + "." : "Nothing selected.";
            Status("GX Cleaner: done");
        };
        return Scroll(Section("CLEAN UP"), history, cookies, cache, closed, clean, result,
            Section("STORAGE"), Dim("Aurevia data: " + Store.Dir));
    }

    private async Task<string> DeleteCookiesAsync()
    {
        var liveViews = _tabs.Select(t => t.Web).Where(w => w != null).Cast<AureviaWebView>()
            .Concat(_panelViews.Values).ToList();
        if (await CookieKeeper.ClearAsync(liveViews)) return "cookies";
        Store.RequestWebDataWipe();
        return "cookies (restart Aurevia to finish)";
    }

}
