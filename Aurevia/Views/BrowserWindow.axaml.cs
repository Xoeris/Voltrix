using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Aurevia.Controls;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>One browser tab. Url "" is the Speed Dial; Web == null with a Url means the tab is asleep (unloaded by GX Control).</summary>
public sealed class BrowserTab
{
    public string Title = "Speed Dial";
    public string Url = "";
    public AureviaWebView? Web;
    public bool Loading, Muted, Pinned, CanGoBack, CanGoForward;
    public double Zoom = 1;
    public DateTime LastActive = DateTime.Now;
    public Border Header = null!;
    public Grid HeaderGrid = null!;
    public TextBlock TitleText = null!;
    public Image Icon = null!;
    public SvgIcon PinIcon = null!;
    public SvgIcon MuteIcon = null!;
    public Button CloseBtn = null!;
    public PopOutWindow? PopOut;   // set while the page plays in the pop-out window
}

public partial class BrowserWindow : Window
{
    private readonly bool _incognito;
    private readonly List<BrowserTab> _tabs = new();
    private readonly Stack<string> _closed = new();
    private readonly SpeedDialView _dial;
    private readonly AutoCompleteBox _address;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private BrowserTab? _active;
    private ContextMenu? _openTabMenu;
    private int _adsBlocked;
    private long _ramMb;
    private bool _windowInitialized;

    /// <summary>Bundled Chromium 156 (CEF) engine — always available with no external WebKitGTK dependency.</summary>
    internal static readonly bool EngineMissing = false;
    internal const string EngineMissingText = "Aurevia needs WebKitGTK 4.1 to show web pages on Linux.\n\nInstall it, then restart Aurevia:\n  Arch: sudo pacman -S webkit2gtk-4.1\n  Debian/Ubuntu: sudo apt install libwebkit2gtk-4.1-0\n  Fedora: sudo dnf install webkit2gtk4.1";
    private readonly Border _engineNotice = new()
    {
        IsVisible = false, Background = new SolidColorBrush(Color.Parse("#141418")),
        Child = new SelectableTextBlock { Text = EngineMissingText, FontSize = 14, Margin = new Thickness(40), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
    };

    public BrowserWindow() : this(false, null, true) { }

    public BrowserWindow(bool incognito, IEnumerable<string>? urls, bool restoreSession = true)
    {
        _incognito = incognito;
        InitializeComponent();
        if (OperatingSystem.IsLinux() && (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Contains("Voltrix", StringComparison.OrdinalIgnoreCase) == true || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))))
        {
            ExtendClientAreaToDecorationsHint = false;
        }
        LogoHost.Content = new LogoMark(22);
        if (incognito) { Title = "Aurevia - Private"; PrivateBadge.IsVisible = true; }
        if (OperatingSystem.IsMacOS()) { LogoStack.Margin = new Thickness(78, 0, 4, 0); CaptionButtonsSpace.Width = 0; }   // native traffic lights sit on the left

        _address = MakeOmnibox("Enter search or web address", incognito, Go);
        AddressHost.Content = _address;
        _dial = new SpeedDialView(incognito);
        _dial.Navigate += (u, newTab) => { if (newTab) OpenTab(Search.Normalize(u, Search.Template), activate: false); else Go(u); };
        PageHost.Children.Add(_dial);
        PageHost.Children.Add(_engineNotice);

        NewTabBtn.Click += (_, _) => OpenTab("");
        BackBtn.Click += (_, _) => GoBackTab(_active);
        ForwardBtn.Click += (_, _) => GoForwardTab(_active);
        ReloadBtn.Click += (_, _) => Reload();
        HomeBtn.Click += (_, _) =>
        {
            AureviaWebView.PageForceDark = !AureviaWebView.PageForceDark;
            HomeBtn.Classes.Set("active", AureviaWebView.PageForceDark);
            PageDarkModeIcon.Source = AureviaWebView.PageForceDark
                ? "avares://Aurevia/Assets/icons/xoeris_light_mode.svg"
                : "avares://Aurevia/Assets/icons/xoeris_dark_mode.svg";
            foreach (var tab in _tabs)
                tab.Web?.SetPageForceDark(AureviaWebView.PageForceDark);
        };
        BookmarkBtn.Click += (_, _) => ToggleBookmark();
        AdBlockBtn.Click += (_, _) => { Store.Data.AdBlock = !Store.Data.AdBlock; Store.Save(); UpdateChrome(); Status(Store.Data.AdBlock ? "Ad blocker on" : "Ad blocker off"); };
        AiBtn.Click += (_, _) => OpenPanel("ai");
        SidebarToggleBtn.Click += (_, _) => { Store.Data.SidebarVisible = !Store.Data.SidebarVisible; Store.Save(); ApplySidebarVisibility(); };
        LogoBtn.Click += (_, _) => MainMenu().ShowAt(LogoBtn);
        TabSearchBtn.Click += (_, _) => TabMenu().ShowAt(TabSearchBtn);
        ZoomText.PointerReleased += (_, _) => SetZoom(1);
        StatusRam.PointerReleased += (_, _) => OpenPanel("control");
        SidePanelCloseBtn.Click += (_, _) => ClosePanel();
        SidePanelPopOutBtn.Click += (_, _) => PopOutPanel();
        FindBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Find(back: e.KeyModifiers.HasFlag(KeyModifiers.Shift)); e.Handled = true; }
            else if (e.Key == Key.Escape) { HideFind(); e.Handled = true; }
        };
        FindNextBtn.Click += (_, _) => Find(false);
        FindPrevBtn.Click += (_, _) => Find(true);
        FindCloseBtn.Click += (_, _) => HideFind();

        BuildSidebar();
        ApplySidebarVisibility();
        InitFeatures();
        InitTabLink();
        InitSettings();
        OutlineBorder.SizeChanged += (_, _) => { ApplyOutline(); WakeActiveWebView(); };
        Activated += (_, _) =>
        {
            WakeActiveWebView();
            DispatcherTimer.RunOnce(WakeActiveWebView, TimeSpan.FromMilliseconds(180));
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized)
                DispatcherTimer.RunOnce(WakeActiveWebView, TimeSpan.FromMilliseconds(80));
        };
        TabScroller.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) =>
        {
            var delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
            if (Math.Abs(delta) < 0.001) return;
            var maxOffset = Math.Max(0, TabScroller.Extent.Width - TabScroller.Viewport.Width);
            TabScroller.Offset = new Vector(Math.Clamp(TabScroller.Offset.X - delta * 60, 0, maxOffset), 0);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        AccentTheme.Changed += OnThemeChanged;
        AddHandler(KeyDownEvent, OnKey, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnWindowPointerPressedForMenus, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => _openTabMenu?.Close();

        _timer.Tick += async (_, _) => await TickAsync();
        _timer.Start();

        var start = (urls ?? Enumerable.Empty<string>()).Select(u => Search.Normalize(u, Search.Template)).Where(u => u.Length > 0).ToList();
        if (!incognito && restoreSession)
        {
            foreach (var pu in Store.Data.PinnedTabs.Where(u => !string.IsNullOrWhiteSpace(u)))
                OpenTab(pu, activate: false, pinned: true);
        }
        if (start.Count == 0 && !incognito && restoreSession && Store.Data.RestoreTabs) start = Store.Data.Session.ToList();
        foreach (var u in start) OpenTab(u);
        if (_tabs.Count == 0) OpenTab("");
        else if (_active == null) Activate(_tabs[0]);
        _windowInitialized = true;

        Closing += (_, e) =>
        {
            if (!_exitConfirmed && Store.Data.ConfirmExit
                && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown)
                && (_tabs.Count > 1 || _incognito))
            {
                e.Cancel = true;
                _ = PromptConfirmExitAsync();
                return;
            }
            _timer.Stop();
            AccentTheme.Changed -= OnThemeChanged;
            if (!incognito) SaveSessionState(force: true);
        };
    }

    private bool _exitConfirmed;
    private bool _exitDialogOpen;

    private async Task PromptConfirmExitAsync()
    {
        if (_exitDialogOpen) return;
        _exitDialogOpen = true;
        try
        {
            bool confirmed = false;
            string title = _incognito ? "Close Private Window?" : "Close Aurevia?";
            string message = _incognito
                ? $"You have {_tabs.Count} private tab{(_tabs.Count == 1 ? "" : "s")} open. Closing this window will discard your private session."
                : $"You have {_tabs.Count} tabs open. Closing this window won't remove or delete your tabs—they will be restored when you reopen Aurevia.";

            var dontAsk = new CheckBox
            {
                Content = "Don't ask again before closing multiple tabs",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.Parse("#A6A6B6")),
            };

            var dlg = new Window
            {
                Title = title,
                Width = 440,
                SizeToContent = SizeToContent.Height,
                CanResize = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = new SolidColorBrush(Color.Parse("#1C1C22")),
            };

            var cancelBtn = new Button { Content = "Cancel", Classes = { "inactive" }, MinWidth = 92, Padding = new Thickness(14, 7), HorizontalContentAlignment = HorizontalAlignment.Center };
            var closeBtn = new Button { Content = _incognito ? "Close window" : "Exit anyway", Classes = { "accentFlat" }, MinWidth = 110, Padding = new Thickness(14, 7), HorizontalContentAlignment = HorizontalAlignment.Center };
            cancelBtn.Click += (_, _) => { confirmed = false; dlg.Close(); };
            closeBtn.Click += (_, _) => { confirmed = true; dlg.Close(); };

            dlg.Content = new Border
            {
                Padding = new Thickness(22),
                BorderBrush = new SolidColorBrush(Color.Parse("#32323D")),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 12,
                    Children =
                    {
                        new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                        new TextBlock { Text = message, FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#A6A6B6")), TextWrapping = TextWrapping.Wrap, LineHeight = 19 },
                        dontAsk,
                        new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            HorizontalAlignment = HorizontalAlignment.Right,
                            Spacing = 8,
                            Margin = new Thickness(0, 4, 0, 0),
                            Children = { cancelBtn, closeBtn },
                        },
                    },
                },
            };
            dlg.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) { confirmed = false; dlg.Close(); e.Handled = true; }
                else if (e.Key == Key.Enter) { confirmed = true; dlg.Close(); e.Handled = true; }
            };

            // NativeWebView is an embedded child window: a separate modal ShowDialog window renders cleanly on top of it.
            await dlg.ShowDialog(this);
            if (!confirmed) return;
            if (dontAsk.IsChecked == true)
            {
                Store.Data.ConfirmExit = false;
                Store.Save();
            }
            _exitConfirmed = true;
            Close();
        }
        finally
        {
            _exitDialogOpen = false;
        }
    }

    // ---------------------------------------------------------------- helpers shared with SpeedDialView

    /// <summary>Theme icon file for an icon key (Xoeris icon set, Designs/Drawables/new/svg, bundled in Assets/icons).</summary>
    public static string Svg(string key) => "avares://Aurevia/Assets/icons/xoeris_" + IconFiles[key] + ".svg";

    private static readonly Dictionary<string, string> IconFiles = new()
    {
        ["IconBack"] = "arrow_left",
        ["IconForward"] = "arrow_right",
        ["IconChevronUp"] = "arrow_up",
        ["IconChevronDown"] = "arrow_down",
        ["IconRefresh"] = "refresh",
        ["IconClose"] = "window_close",
        ["IconPlus"] = "add",
        ["IconSearch"] = "search",
        ["IconSpeedDial"] = "speed_dial",
        ["IconGauge"] = "gauge",
        ["IconBroom"] = "cleaner",
        ["IconHistory"] = "chat_history",
        ["IconStar"] = "star_filled",
        ["IconStarOutline"] = "star",
        ["IconSettings"] = "settings",
        ["IconShield"] = "shield",
        ["IconMenu"] = "menu",
        ["IconSparkle"] = "ai_sparkle",
        ["IconDots"] = "more_options",
        ["IconMute"] = "mute",
        ["IconVolume"] = "volume",
        ["IconSidebar"] = "panel_left",
        ["IconOpenTab"] = "open_external",
        ["IconIncognito"] = "incognito",
        ["IconCamera"] = "camera",
        ["IconExtension"] = "extensions",
        ["IconDownload"] = "download",
        ["IconPin"] = "pin",
        ["IconPopOut"] = "pop_out",
    };

    public static SvgIcon AccentedSvg(SvgIcon c)
    {
        c.Bind(SvgIcon.ForegroundProperty, c.GetResourceObservable("Accent"));
        return c;
    }

    private static bool IsNoisyAuthUrl(string url) =>
        url.Contains("code_challenge=", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("/signin/oauth/", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("/v3/signin/accountchooser", StringComparison.OrdinalIgnoreCase) ||
        url.Contains("/o/oauth2/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Address/search box: history and bookmark matches, then Google suggestions (none in private windows).</summary>
    public static AutoCompleteBox MakeOmnibox(string watermark, bool isPrivate, Action<string> go)
    {
        var box = new AutoCompleteBox
        {
            Classes = { "bare" }, Watermark = watermark, FilterMode = AutoCompleteFilterMode.None, MinimumPrefixLength = 1,
            MinimumPopulateDelay = TimeSpan.FromMilliseconds(150), VerticalAlignment = VerticalAlignment.Center, MaxDropDownHeight = 340,
            ItemTemplate = new FuncDataTemplate<object>((item, _) => new TextBlock
            {
                Text = item?.ToString() ?? "",
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Center,
            }),
        };
        Popup? popup = null;
        SelectingItemsControl? list = null;
        void SyncDropDownWidth()
        {
            double w = box.Bounds.Width;
            if (w <= 0) return;
            if (popup != null)
            {
                popup.Width = w;
                popup.MaxWidth = w;
                if (popup.Child is Control child) { child.Width = w; child.MaxWidth = w; }
            }
            if (list != null)
            {
                list.Width = w;
                list.MaxWidth = w;
                ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            }
        }
        box.TemplateApplied += (_, e) =>
        {
            popup = e.NameScope.Find<Popup>("PART_Popup");
            list = e.NameScope.Find<SelectingItemsControl>("PART_SelectingItemsControl");
            SyncDropDownWidth();
        };
        box.SizeChanged += (_, _) => SyncDropDownWidth();
        box.DropDownOpening += (_, _) => SyncDropDownWidth();
        box.AsyncPopulator = async (text, ct) =>
        {
            string t = (text ?? "").Trim();
            var local = Store.Data.Bookmarks.Select(b => b.Url)
                .Concat(isPrivate ? Enumerable.Empty<string>() : Store.Data.History.Select(h => h.Url).Where(u => !IsNoisyAuthUrl(u)))
                .Where(u => u.Contains(t, StringComparison.OrdinalIgnoreCase)).Distinct().Take(4);
            var listItems = new List<object>(local);
            if (!isPrivate) listItems.AddRange(await Search.SuggestAsync(t, ct));
            return listItems;
        };
        var entering = false;
        box.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            var text = box.Text ?? "";   // read first: closing the list can rewrite the box
            entering = true;
            box.IsDropDownOpen = false;
            entering = false;
            go(text);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        // like other browsers, the click that focuses the box selects everything, so typing replaces the address
        var selectOnRelease = false;
        box.AddHandler(PointerPressedEvent, (_, _) => selectOnRelease = !box.IsKeyboardFocusWithin, RoutingStrategies.Tunnel);
        box.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (selectOnRelease && e.Source is Avalonia.Visual v && v.FindAncestorOfType<TextBox>(true) is { } input
                && input.SelectionStart == input.SelectionEnd) input.SelectAll();
            selectOnRelease = false;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        // a suggestion picked with the mouse commits the box text; go there
        box.DropDownClosed += (_, _) => { if (!entering && box.SelectedItem is string s && s == box.Text) go(s); };
        return box;
    }

    private void Status(string text) => StatusText.Text = text;

    private static void Post(Action a) => Dispatcher.UIThread.Post(a);

    // ---------------------------------------------------------------- tabs

    private void OnWindowPointerPressedForMenus(object? sender, PointerPressedEventArgs e)
    {
        if (_openTabMenu is { IsOpen: true } menu)
            menu.Close();
    }

    public BrowserTab OpenTab(string url, bool activate = true, bool pinned = false)
    {
        var tab = new BrowserTab { Pinned = pinned };
        BuildHeader(tab);
        int pinnedCount = _tabs.Count(t => t.Pinned);
        int at;
        if (pinned)
        {
            at = pinnedCount;
        }
        else
        {
            at = _active != null && url.Length > 0 ? _tabs.IndexOf(_active) + 1 : _tabs.Count;   // links open next to their opener, new tabs at the end
            at = Math.Max(pinnedCount, at);
        }
        _tabs.Insert(at, tab);
        TabStrip.Children.Insert(at, tab.Header);
        if (_windowInitialized) AnimateTabMorphIn(tab);
        EnableTabDrag(tab);
        Sounds.Play("tab-open");
        if (activate || _active == null) Activate(tab);
        if (url.Length > 0) Navigate(tab, url);
        if (url.Length == 0 && activate) Dispatcher.UIThread.Post(() => _address.Focus(), DispatcherPriority.Background);
        return tab;
    }

    private void AnimateTabMorphIn(BrowserTab tab)
    {
        var header = tab.Header;
        double targetWidth = tab.Pinned ? 44 : 220;
        var dur = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEaseOut();

        header.Width = 28;
        header.Opacity = 0;
        header.CornerRadius = new CornerRadius(14);
        header.RenderTransformOrigin = RelativePoint.Center;
        header.RenderTransform = TransformOperations.Parse("scale(0.86, 0.88) translateY(5px)");
        header.Transitions = new Transitions
        {
            new DoubleTransition { Property = Layoutable.WidthProperty, Duration = dur, Easing = ease },
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = ease },
            new CornerRadiusTransition { Property = Border.CornerRadiusProperty, Duration = dur, Easing = ease },
            new TransformOperationsTransition { Property = Visual.RenderTransformProperty, Duration = dur, Easing = ease },
        };

        Dispatcher.UIThread.Post(() =>
        {
            header.Width = tab.Pinned ? 44 : targetWidth;
            header.Opacity = 1;
            header.CornerRadius = new CornerRadius(6, 6, 0, 0);
            header.RenderTransform = TransformOperations.Identity;
        }, DispatcherPriority.Render);

        // Clear transient transitions after the morph settles so tab drag transforms stay immediate.
        DispatcherTimer.RunOnce(() =>
        {
            if (_dragTab != tab)
            {
                header.Transitions = null;
                header.RenderTransform = null;
            }
        }, TimeSpan.FromMilliseconds(280));
    }

    private void BuildHeader(BrowserTab tab)
    {
        tab.Icon = new Image { Width = 14, Height = 14, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        tab.PinIcon = new SvgIcon { Source = Svg("IconPin"), Width = 13, Height = 13, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
        var iconSlot = new Grid { VerticalAlignment = VerticalAlignment.Center };
        iconSlot.Children.Add(tab.Icon);
        iconSlot.Children.Add(tab.PinIcon);

        tab.TitleText = new TextBlock { Text = tab.Title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        tab.MuteIcon = new SvgIcon { Source = Svg("IconMute"), Width = 12, Height = 12, Margin = new Thickness(4, 0), IsVisible = false, IsHitTestVisible = true, Cursor = new Cursor(StandardCursorType.Hand) };
        tab.MuteIcon.PointerReleased += (_, e) => { ToggleMute(tab); e.Handled = true; };
        var close = new Button { Classes = { "tabClose" }, Content = new SvgIcon { Source = Svg("IconClose"), Width = 10, Height = 10 } };
        ToolTip.SetTip(close, "Close tab (Ctrl+W)");
        close.Click += (_, _) => CloseTab(tab);
        tab.CloseBtn = close;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(10, 0, 6, 0) };
        grid.Children.Add(iconSlot);
        Grid.SetColumn(tab.TitleText, 1); grid.Children.Add(tab.TitleText);
        Grid.SetColumn(tab.MuteIcon, 2); grid.Children.Add(tab.MuteIcon);
        Grid.SetColumn(close, 3); grid.Children.Add(close);
        tab.HeaderGrid = grid;
        tab.Header = new Border { Classes = { "tab" }, Width = 220, Margin = new Thickness(0, 0, 2, 0), Child = grid };
        tab.Header.PointerPressed += (_, e) => { if (e.GetCurrentPoint(tab.Header).Properties.IsLeftButtonPressed) Activate(tab); };
        tab.Header.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Middle && !tab.Pinned) CloseTab(tab); };

        var pinItem = Item("Pin tab", () => TogglePin(tab));
        var menu = new ContextMenu();
        menu.Items.Add(Item("New tab", () => OpenTab("")));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Reload", () => { Activate(tab); Reload(); }));
        menu.Items.Add(Item("Duplicate", () => OpenTab(tab.Url)));
        menu.Items.Add(pinItem);
        menu.Items.Add(Item("Mute / unmute tab", () => ToggleMute(tab)));
        menu.Items.Add(Item("Put tab to sleep", () => Unload(tab)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Close tab", () => CloseTab(tab)));
        menu.Items.Add(Item("Close other tabs", () => { foreach (var t in _tabs.Where(t => t != tab && !t.Pinned).ToList()) CloseTab(t); }));
        menu.Items.Add(Item("Reopen closed tab", ReopenClosed));
        menu.Opening += (_, _) =>
        {
            if (_openTabMenu != null && !ReferenceEquals(_openTabMenu, menu)) _openTabMenu.Close();
            pinItem.Header = tab.Pinned ? "Unpin tab" : "Pin tab";
        };
        menu.Opened += (_, _) => _openTabMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(_openTabMenu, menu)) _openTabMenu = null; };
        menu.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                menu.Close();
                e.Handled = true;
            }
        };
        tab.Header.ContextMenu = menu;
        ApplyPinnedVisual(tab);
    }

    private void TogglePin(BrowserTab tab)
    {
        int from = _tabs.IndexOf(tab);
        if (from < 0) return;
        tab.Pinned = !tab.Pinned;
        int dest = _tabs.Count(t => t != tab && t.Pinned);
        if (from != dest)
        {
            _tabs.RemoveAt(from);
            _tabs.Insert(dest, tab);
            TabStrip.Children.Move(from, dest);
        }
        ApplyPinnedVisual(tab);
        if (!_incognito) SaveSessionState();
        Status(tab.Pinned ? $"Pinned \"{tab.Title}\"" : $"Unpinned \"{tab.Title}\"");
    }

    private static void ApplyPinnedVisual(BrowserTab tab)
    {
        tab.Header.Classes.Set("pinned", tab.Pinned);
        tab.Header.Width = tab.Pinned ? 44 : 220;
        tab.HeaderGrid.Margin = tab.Pinned ? new Thickness(0) : new Thickness(10, 0, 6, 0);
        tab.HeaderGrid.HorizontalAlignment = tab.Pinned ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        tab.Icon.Margin = tab.Pinned ? new Thickness(0) : new Thickness(0, 0, 8, 0);
        tab.TitleText.IsVisible = !tab.Pinned;
        tab.CloseBtn.IsVisible = !tab.Pinned;
        tab.PinIcon.IsVisible = tab.Pinned && tab.Icon.Source == null;
    }

    private static MenuItem Item(string header, Action a, string? gesture = null)
    {
        var m = new MenuItem { Header = header };
        if (gesture != null) m.InputGesture = KeyGesture.Parse(gesture);
        m.Click += (_, _) => a();
        return m;
    }

    private void Activate(BrowserTab tab)
    {
        _active = tab;
        tab.LastActive = DateTime.Now;
        foreach (var t in _tabs) t.Header.Classes.Set("active", t == tab);
        if (tab.Url.Length > 0 && tab.Web == null && !EngineMissing) Navigate(tab, tab.Url);   // wake a sleeping tab
        ShowActive(forceAddress: true);
        tab.Header.BringIntoView();
    }

    private void ShowActive(bool forceAddress = false)
    {
        bool covered = SettingsShellHost.IsVisible;   // native pages cannot sit under the Settings screen
        foreach (var t in _tabs) if (t.Web != null && t.PopOut == null) t.Web.IsVisible = !covered && t == _active && t.Url.Length > 0;
        _dial.IsVisible = _active == null || _active.Url.Length == 0;
        _engineNotice.IsVisible = EngineMissing && !_dial.IsVisible;
        _popNotice.IsVisible = _active?.PopOut != null;
        if (_dial.IsVisible) _dial.Refresh();
        UpdateChrome(forceAddress);
    }

    /// <summary>Closing the last tab opens a new blank (Speed Dial) tab in its place, unless the tab moved to
    /// another window, in which case this window closes.</summary>
    private void CloseTab(BrowserTab? tab, bool closeWindowIfLast = false)
    {
        if (tab == null) return;
        int i = _tabs.IndexOf(tab);
        if (i < 0) return;
        if (tab.Url.Length > 0) _closed.Push(tab.Url);
        if (_tabs.Count == 1 && !closeWindowIfLast)
        {
            OpenTab("");
            i = _tabs.IndexOf(tab);
        }
        if (tab.PopOut is { } pop) { tab.PopOut = null; pop.Content = null; pop.Close(); }
        Sounds.Play("tab-close");
        if (tab.Web != null) PageHost.Children.Remove(tab.Web);
        tab.Web = null;
        _tabs.RemoveAt(i);
        TabStrip.Children.Remove(tab.Header);
        if (_tabs.Count == 0) { Close(); return; }
        if (tab == _active) Activate(_tabs[Math.Min(i, _tabs.Count - 1)]);
    }

    private void ReopenClosed() { if (_closed.Count > 0) OpenTab(_closed.Pop()); }

    private void CycleTab(int dir)
    {
        if (_tabs.Count < 2 || _active == null) return;
        int i = (_tabs.IndexOf(_active) + dir + _tabs.Count) % _tabs.Count;
        Activate(_tabs[i]);
    }

    private void ShowSpeedDial()
    {
        if (_active?.Url.Length == 0) return;
        var existing = _tabs.FirstOrDefault(t => t.Url.Length == 0);
        if (existing != null) Activate(existing); else OpenTab("");
    }

    private void UpdateHeader(BrowserTab tab)
    {
        tab.TitleText.Text = tab.Title;
        ToolTip.SetTip(tab.Header, tab.Url.Length > 0 ? tab.Title + "\n" + tab.Url : tab.Title);
        tab.MuteIcon.IsVisible = tab.Muted;
        tab.Header.Classes.Set("sleeping", tab.Url.Length > 0 && tab.Web == null && !EngineMissing);
        if (tab.Url.Length == 0) { tab.Icon.Source = null; tab.PinIcon.IsVisible = tab.Pinned; }
        else if (!_incognito) _ = SetIconAsync(tab);   // no favicon lookups from private windows: they would tell Google which sites are open
        else tab.PinIcon.IsVisible = tab.Pinned && tab.Icon.Source == null;
    }

    private static async Task SetIconAsync(BrowserTab tab)
    {
        tab.Icon.Source = await Favicons.GetAsync(tab.Url);
        tab.PinIcon.IsVisible = tab.Pinned && tab.Icon.Source == null;
    }

    // ---------------------------------------------------------------- navigation

    private void Go(string input)
    {
        string raw = input.Trim();
        if (AureviaWebView.TryOpenExternalProtocol(raw))
        {
            Status("Opened in external app: " + raw);
            return;
        }
        string url = Search.Normalize(input, Search.Template);
        if (url.Length == 0) return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https" && u.Scheme != "about"))
        {
            Status("Only http and https addresses can be opened: " + url);
            return;
        }
        if (_active == null) OpenTab(u.AbsoluteUri); else Navigate(_active, u.AbsoluteUri);
        UpdateChrome(forceAddress: true);
        _active?.Web?.Focus();
    }

    private void Navigate(BrowserTab tab, string url)
    {
        tab.Url = url;
        if (EngineMissing) { tab.Title = url; UpdateHeader(tab); if (tab == _active) ShowActive(); Status("Web engine missing: install WebKitGTK 4.1"); return; }
        if (tab.Web == null) CreateWeb(tab);
        var web = tab.Web!;
        // Make the active web view visible BEFORE navigating so AvaloniaCefBrowser attaches & initializes its CEF host immediately.
        if (tab == _active) ShowActive();
        try
        {
            var uri = new Uri(url);
            CookieKeeper.WhenReady(web, _incognito, () =>   // saved sign-ins go back in before the first page asks for them
            {
                try { NavigateSafe(web, uri); }
                catch (Exception ex) { Status("Could not open the page: " + ex.Message); }
            });
        }
        catch (Exception ex) { Status("Could not open the page: " + ex.Message); }
        UpdateHeader(tab);
    }

    private AureviaWebView NewWebView()
    {
        var web = new AureviaWebView { Incognito = _incognito };
        return web;
    }

    private void CreateWeb(BrowserTab tab)
    {
        var web = NewWebView();
        web.IsVisible = false;
        web.AddressChanged += (_, address) => Post(() =>
        {
            if (string.IsNullOrWhiteSpace(address) || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase)) return;
            if (!string.Equals(tab.Url, address, StringComparison.Ordinal))
            {
                tab.Url = address;
                UpdateHeader(tab);
            }
            if (tab == _active) UpdateChrome();
        });
        web.TitleChanged += (_, title) =>
        {
            if (string.IsNullOrWhiteSpace(title)) return;
            tab.Title = title;
            UpdateHeader(tab);
            if (tab == _active) Title = title + (_incognito ? " - Aurevia Private" : " - Aurevia");
        };
        web.NavigationStarted += (_, e) =>
        {
            if (Store.Data.AdBlock && AdBlock.IsBlocked(e.Request)) { e.Cancel = true; Post(() => { _adsBlocked++; UpdateAds(); }); return; }
            string? u = e.Request?.AbsoluteUri;
            Post(() =>
            {
                tab.Loading = true;
                if (!string.IsNullOrEmpty(u) && !u.StartsWith("about:")) tab.Url = u;
                if (tab == _active) UpdateChrome();
            });
        };
        web.NavigationCompleted += (_, e) => Post(() => _ = OnLoadedAsync(tab, e.IsSuccess));
        web.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            string? u = e.Request?.AbsoluteUri;
            if (string.IsNullOrWhiteSpace(u)) return;
            Post(() =>
            {
                if (e.IsPopup || e.IsNewWindow)
                {
                    var win = new BrowserWindow(_incognito, new[] { u }, restoreSession: false);
                    if (e.IsPopup)
                    {
                        win.Width = e.Width is >= 320 and <= 1600 ? e.Width.Value : 540;
                        win.Height = e.Height is >= 320 and <= 1200 ? e.Height.Value : 720;
                    }
                    win.Show();
                }
                else
                {
                    OpenTab(u, activate: !e.Background);
                }
            });
        };
        HookPageFeatures(web, () => tab, () => tab.Url);
        tab.Web = web;
        PageHost.Children.Add(web);
        web.AdBlocked += (_, _) => { _adsBlocked++; UpdateAds(); };
        tab.Header.Classes.Set("sleeping", false);
    }

    private async Task OnLoadedAsync(BrowserTab tab, bool ok)
    {
        tab.Loading = false;
        if (tab.Web != null)
        {
            tab.CanGoBack = tab.Web.CanGoBack;
            tab.CanGoForward = tab.Web.CanGoForward;
            if (tab.Web.Source is { } src && src.Scheme != "about")
                tab.Url = src.AbsoluteUri;
        }
        string title = !string.IsNullOrWhiteSpace(tab.Web?.CurrentTitle) ? tab.Web!.CurrentTitle : await ScriptAsync(tab, "document.title");
        tab.Title = !string.IsNullOrWhiteSpace(title) ? title : Uri.TryCreate(tab.Url, UriKind.Absolute, out var u) ? u.Host : tab.Url;
        if (ok && !_incognito) Store.AddHistory(tab.Title, tab.Url);
        if (Store.Data.AdBlock && int.TryParse(await ScriptAsync(tab, AdBlock.Script), out int n) && n > 0) { _adsBlocked += n; UpdateAds(); }
        await InjectPageScriptsAsync(tab);
        if (!ok) _ = CheckAttachmentAsync(tab, tab.Url);
        if (Math.Abs(tab.Zoom - 1) > 0.01) await ApplyZoomAsync(tab);
        if (tab.Muted) await ScriptAsync(tab, MuteScript(true));
        UpdateHeader(tab);
        if (tab == _active) UpdateChrome();
        if (!ok) Status("The page could not be loaded");
    }

    private static void NavigateSafe(AureviaWebView web, Uri uri) => web.Navigate(uri);

    private static void GoBackTab(BrowserTab? tab) => tab?.Web?.GoBack();

    private static void GoForwardTab(BrowserTab? tab) => tab?.Web?.GoForward();

    private Task RefreshNavStateAsync(BrowserTab? tab)
    {
        if (tab?.Web == null) return Task.CompletedTask;
        tab.CanGoBack = tab.Web.CanGoBack;
        tab.CanGoForward = tab.Web.CanGoForward;
        if (tab == _active)
        {
            BackBtn.IsEnabled = tab.CanGoBack;
            ForwardBtn.IsEnabled = tab.CanGoForward;
        }
        return Task.CompletedTask;
    }

    private static async Task<string> ScriptAsync(BrowserTab tab, string js)
    {
        if (tab.Web == null) return "";
        try
        {
            string? r = await tab.Web.InvokeScript(js);
            if (string.IsNullOrEmpty(r) || r == "null") return "";
            return r.StartsWith('"') ? JsonSerializer.Deserialize<string>(r) ?? "" : r;
        }
        catch { return ""; }
    }

    private void Reload()
    {
        if (_active?.Web == null) return;
        if (_active.Loading) _active.Web.Stop(); else _active.Web.Refresh();
    }

    internal void UpdateChrome(bool forceAddress = false)
    {
        var t = _active;
        if (t?.Web?.Source is { } liveSrc && !liveSrc.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase))
            t.Url = liveSrc.AbsoluteUri;
        bool page = t != null && t.Url.Length > 0;
        if (forceAddress || !_address.IsKeyboardFocusWithin)
        {
            _address.IsDropDownOpen = false;
            var targetUrl = page ? t!.Url : "";
            if (!string.Equals(_address.Text, targetUrl, StringComparison.Ordinal))
                _address.Text = targetUrl;
        }
        BackBtn.IsEnabled = t?.CanGoBack == true;
        ForwardBtn.IsEnabled = t?.CanGoForward == true;
        _ = RefreshNavStateAsync(t);
        ReloadBtn.IsEnabled = page;
        ReloadIcon.Source = Svg(t?.Loading == true ? "IconClose" : "IconRefresh");
        ToolTip.SetTip(ReloadBtn, t?.Loading == true ? "Stop" : "Reload (F5)");
        bool marked = page && Store.Data.Bookmarks.Any(b => b.Url == t!.Url);
        BookmarkIcon.Source = Svg(marked ? "IconStar" : "IconStarOutline");
        BookmarkBtn.Tag = marked ? "Active" : null;
        BookmarkBtn.IsEnabled = page;
        AdBlockBtn.Tag = Store.Data.AdBlock ? "Active" : null;
        ToolTip.SetTip(AdBlockBtn, Store.Data.AdBlock ? "Ad blocker: on" : "Ad blocker: off");
        ZoomText.IsVisible = page && Math.Abs(t!.Zoom - 1) > 0.01;
        ZoomText.Text = t != null ? $"{t.Zoom * 100:0}%" : "";
        Title = (t?.Title ?? "Speed Dial") + (_incognito ? " - Aurevia Private" : " - Aurevia");
        Status(t?.Loading == true ? "Loading " + t.Url : page ? t!.Url : "Speed Dial");
        UpdateAds();
    }

    private void UpdateAds() => StatusAds.Text = Store.Data.AdBlock ? $"Ads blocked: {_adsBlocked}" : "Ad blocker off";

    // ---------------------------------------------------------------- page tools: bookmarks, mute, zoom, find, print

    private void ToggleBookmark()
    {
        var t = _active;
        if (t == null || t.Url.Length == 0) return;
        var existing = Store.Data.Bookmarks.FirstOrDefault(b => b.Url == t.Url);
        if (existing != null) { Store.Data.Bookmarks.Remove(existing); Status("Bookmark removed"); }
        else { Store.Data.Bookmarks.Insert(0, new Link { Title = t.Title, Url = t.Url }); Status("Bookmarked: " + t.Title); }
        Store.Save();
        UpdateChrome();
        if (_openPanel == "bookmarks") ShowNativePanel("bookmarks");
    }

    private static string MuteScript(bool on) =>
        "(()=>{window.__am=" + (on ? "true" : "false") + ";const f=()=>document.querySelectorAll('video,audio').forEach(m=>m.muted=window.__am);f();if(!window.__amI){window.__amI=setInterval(f,800);}return 1;})()";

    private async void ToggleMute(BrowserTab tab)
    {
        tab.Muted = !tab.Muted;
        UpdateHeader(tab);
        await ScriptAsync(tab, MuteScript(tab.Muted));
        Status(tab.Muted ? "Tab muted" : "Tab unmuted");
    }

    private async void SetZoom(double z)
    {
        if (_active?.Web == null) return;
        _active.Zoom = Math.Clamp(Math.Round(z, 2), 0.3, 3);
        await ApplyZoomAsync(_active);
        UpdateChrome();
    }

    private static Task<string> ApplyZoomAsync(BrowserTab t) =>
        ScriptAsync(t, "document.documentElement.style.zoom='" + t.Zoom.ToString(CultureInfo.InvariantCulture) + "'");

    private void ShowFind()
    {
        if (_active?.Web == null) return;
        FindBar.IsVisible = true;
        FindBox.Focus();
        FindBox.SelectAll();
    }

    private void HideFind() { FindBar.IsVisible = false; _active?.Web?.Focus(); }

    private async void Find(bool back)
    {
        if (_active == null || string.IsNullOrEmpty(FindBox.Text)) return;
        string found = await ScriptAsync(_active, $"window.find({JsonSerializer.Serialize(FindBox.Text)},false,{(back ? "true" : "false")},true)");
        Status(found == "false" ? $"\"{FindBox.Text}\" not found" : "");
    }

    private void Print() { try { _active?.Web?.ShowPrintUI(); } catch (Exception ex) { Status("Printing is not available: " + ex.Message); } }

    private async void SaveAsPdf()
    {
        var t = _active;
        if (t?.Web == null) return;
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save page as PDF", DefaultExtension = "pdf",
                SuggestedFileName = string.Concat(t.Title.Split(Path.GetInvalidFileNameChars())).Trim() + ".pdf",
                FileTypeChoices = new[] { new FilePickerFileType("PDF document") { Patterns = new[] { "*.pdf" } } },
            });
            if (file == null) return;
            await using var pdf = await t.Web.PrintToPdfStreamAsync();
            await using var output = await file.OpenWriteAsync();
            await pdf.CopyToAsync(output);
            Status("Saved " + file.Name);
        }
        catch (Exception ex) { Status("Could not save as PDF: " + ex.Message); }
    }

    // ---------------------------------------------------------------- menus

    private MenuFlyout MainMenu()
    {
        var m = new MenuFlyout();
        m.Items.Add(Item("New tab", () => OpenTab(""), "Ctrl+T"));
        m.Items.Add(Item("New private window", NewPrivateWindow, "Ctrl+Shift+N"));
        m.Items.Add(Item("Reopen closed tab", ReopenClosed, "Ctrl+Shift+T"));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Bookmark this page", ToggleBookmark, "Ctrl+D"));
        m.Items.Add(Item("Bookmarks", () => OpenPanel("bookmarks")));
        m.Items.Add(Item("History", () => OpenPanel("history"), "Ctrl+H"));
        m.Items.Add(Item("Downloads", () => OpenPanel("downloads"), "Ctrl+J"));
        m.Items.Add(Item("Pinboards", () => OpenPanel("pinboards")));
        m.Items.Add(Item("Extensions", () => OpenPanel("extensions")));
        m.Items.Add(new Separator());
        var zoom = new MenuItem { Header = "Zoom" };
        zoom.Items.Add(Item("Zoom in", () => SetZoom((_active?.Zoom ?? 1) + 0.1), "Ctrl+OemPlus"));
        zoom.Items.Add(Item("Zoom out", () => SetZoom((_active?.Zoom ?? 1) - 0.1), "Ctrl+OemMinus"));
        zoom.Items.Add(Item("Reset", () => SetZoom(1), "Ctrl+D0"));
        m.Items.Add(zoom);
        m.Items.Add(Item("Find in page", ShowFind, "Ctrl+F"));
        m.Items.Add(Item("Print...", Print, "Ctrl+P"));
        m.Items.Add(Item("Save page as PDF...", SaveAsPdf));
        m.Items.Add(Item("Full screen", ToggleFullScreen, "F11"));
        m.Items.Add(Item("Snapshot", TakeSnapshot, "Ctrl+Shift+D5"));
        m.Items.Add(Item("Pop out video", () => PopOut(_active)));
        m.Items.Add(new Separator());
        m.Items.Add(Item("GX Control", () => OpenPanel("control")));
        m.Items.Add(Item("GX Cleaner", () => OpenPanel("cleaner")));
        m.Items.Add(Item("Settings", () => OpenSettings(), "Ctrl+OemComma"));
        m.Items.Add(new Separator());
        m.Items.Add(Item("Exit", () => { foreach (var w in (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.ToList() ?? new()) w.Close(); }));
        return m;
    }

    private MenuFlyout TabMenu()
    {
        var m = new MenuFlyout();
        foreach (var t in _tabs)
        {
            var tab = t;
            m.Items.Add(Item((tab == _active ? "● " : "    ") + tab.Title, () => Activate(tab)));
        }
        if (_closed.Count > 0)
        {
            m.Items.Add(new Separator());
            var recent = new MenuItem { Header = "Recently closed" };
            foreach (var u in _closed.Take(10)) { string url = u; recent.Items.Add(Item(url, () => OpenTab(url))); }
            m.Items.Add(recent);
        }
        return m;
    }

    private void NewPrivateWindow() => new BrowserWindow(incognito: true, null).Show();

    private void ToggleFullScreen() => WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    // ---------------------------------------------------------------- keyboard

    private void OnKey(object? sender, KeyEventArgs e)
    {
        // shortcut: these only fire while Aurevia's own UI has focus; keys typed into a page go to the native web engine
        // Meta is the shortcut key only on macOS; on Linux it is Super, and a Super left "held" made plain letters act as Ctrl+letter.
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool handled = true;
        switch (e.Key)
        {
            case Key.T when ctrl && shift: ReopenClosed(); break;
            case Key.T when ctrl: OpenTab(""); break;
            case Key.W when ctrl: CloseTab(_active); break;
            case Key.N when ctrl && shift: NewPrivateWindow(); break;
            case Key.N when ctrl: new BrowserWindow(_incognito, null).Show(); break;
            case Key.Tab when ctrl: CycleTab(shift ? -1 : 1); break;
            case Key.L when ctrl: case Key.F6: _address.Focus(); break;
            case Key.F5: case Key.R when ctrl: Reload(); break;
            case Key.Left when alt: GoBackTab(_active); break;
            case Key.Right when alt: GoForwardTab(_active); break;
            case Key.F when ctrl && IsSettingsOpen: FocusSettingsSearch(); break;
            case Key.F when ctrl: ShowFind(); break;
            case Key.Escape when _openTabMenu is { IsOpen: true }: _openTabMenu.Close(); break;
            case Key.Escape when IsSettingsOpen: CloseSettings(); break;
            case Key.OemComma when ctrl: ToggleSettings(); break;
            case Key.Escape when FindBar.IsVisible: HideFind(); break;
            case Key.D when ctrl: ToggleBookmark(); break;
            case Key.H when ctrl: OpenPanel("history"); break;
            case Key.J when ctrl: OpenPanel("downloads"); break;
            case Key.D5 when ctrl && shift: TakeSnapshot(); break;
            case Key.P when ctrl: Print(); break;
            case Key.F11: ToggleFullScreen(); break;
            case Key.OemPlus or Key.Add when ctrl: SetZoom((_active?.Zoom ?? 1) + 0.1); break;
            case Key.OemMinus or Key.Subtract when ctrl: SetZoom((_active?.Zoom ?? 1) - 0.1); break;
            case Key.D0 or Key.NumPad0 when ctrl: SetZoom(1); break;
            case >= Key.D1 and <= Key.D8 when ctrl:
                int i = e.Key - Key.D1;
                if (i < _tabs.Count) Activate(_tabs[i]);
                break;
            case Key.D9 when ctrl: if (_tabs.Count > 0) Activate(_tabs[^1]); break;
            default: handled = false; break;
        }
        if (handled) e.Handled = true;
    }

    // ---------------------------------------------------------------- look: Horizone gradient outline

    private void OnThemeChanged() { OutlineBorder.BorderBrush = null; ApplyOutline(); WakeActiveWebView(); }

    private void WakeActiveWebView()
    {
        try
        {
            InvalidateMeasure();
            InvalidateArrange();
            InvalidateVisual();
            _active?.Web?.WakeRenderer();
        }
        catch { }
    }

    /// <summary>Horizone's PanelGradient: WPF-style (0,0)→(1,1) gradient geometry, accent in the top-left corner fading to slate.</summary>
    private void ApplyOutline()
    {
        double w = OutlineBorder.Bounds.Width, h = OutlineBorder.Bounds.Height;
        if (w <= 0 || h <= 0) return;
        double a = 1.0 / (2 * w), c = 1.0 / (2 * h), n = a * a + c * c;
        var end = new RelativePoint(a / n, c / n, RelativeUnit.Absolute);
        if (OutlineBorder.BorderBrush is LinearGradientBrush lg) { lg.EndPoint = end; return; }
        OutlineBorder.BorderBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Absolute), EndPoint = end,
            GradientStops =
            {
                new GradientStop(AccentTheme.Accent, 0), new GradientStop(AccentTheme.Mix(AccentTheme.Accent, Colors.Black, 0.15), 0.08),
                new GradientStop(Color.Parse("#3A3A4A"), 0.45), new GradientStop(Color.Parse("#1E1E2A"), 0.8), new GradientStop(Color.Parse("#1E1E2A"), 1),
            },
        };
    }

    // ---------------------------------------------------------------- GX Control: RAM limiter, CPU limiter, hot tabs

    private static readonly string[] EngineProcessNames =
    {
        "WebKitWebProcess", "WebKitNetworkProcess", "WebKitGPUProcess", "msedgewebview2",
        "com.apple.WebKit.WebContent", "com.apple.WebKit.Networking", "com.apple.WebKit.GPU",
    };

    // shortcut: engine processes are matched by name, so another WebKit/WebView2 app running at the same time is counted too; walk the parent-process tree if that matters
    private static List<Process> EngineProcesses() => EngineProcessNames.SelectMany(n => { try { return Process.GetProcessesByName(n); } catch { return Array.Empty<Process>(); } }).ToList();

    /// <summary>Every tick (3 s): the open tabs go to disk if they changed, so a crash, force shutdown or reboot loses at most a few seconds of
    /// state instead of everything since the last clean close. (Cookies are kept by WebKit itself, see CookieKeeper.)</summary>
    private void SaveSessionState(bool force = false)
    {
        var pinned = _tabs.Where(t => t.Pinned && t.Url.Length > 0).Select(t => t.Url).ToList();
        var urls = _tabs.Where(t => !t.Pinned && t.Url.Length > 0).Select(t => t.Url).ToList();
        if (force || !pinned.SequenceEqual(Store.Data.PinnedTabs) || !urls.SequenceEqual(Store.Data.Session))
        {
            Store.Data.PinnedTabs = pinned;
            Store.Data.Session = urls;
            Store.Save();
        }
    }

    private async Task TickAsync()
    {
        bool lowPriority = Store.Data.LowPriorityEngine;
        _ramMb = await Task.Run(() =>
        {
            long bytes = Environment.WorkingSet;
            foreach (var p in EngineProcesses())
            {
                try
                {
                    bytes += p.WorkingSet64;
                    if (lowPriority && p.PriorityClass == ProcessPriorityClass.Normal) p.PriorityClass = ProcessPriorityClass.BelowNormal;
                    else if (!lowPriority && p.PriorityClass == ProcessPriorityClass.BelowNormal) p.PriorityClass = ProcessPriorityClass.Normal;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return bytes / (1024 * 1024);
        });
        if (!_incognito) SaveSessionState();
        StatusRam.Text = Store.Data.RamLimiter ? $"RAM {_ramMb} / {Store.Data.RamLimitMb} MB" : $"RAM {_ramMb} MB";
        UpdateControlPanel();

        // hard limit: put the least recently used background tab to sleep, one per tick, until under the limit
        if (Store.Data.RamLimiter && _ramMb > Store.Data.RamLimitMb)
        {
            var victim = _tabs.Where(t => t != _active && t.Web != null && t.PopOut == null).OrderBy(t => t.Pinned).ThenBy(t => t.LastActive).FirstOrDefault();
            if (victim != null) { Sounds.Play("alert"); Unload(victim); Status($"GX Control: RAM over {Store.Data.RamLimitMb} MB, put \"{victim.Title}\" to sleep"); }
        }
    }

    private void Unload(BrowserTab tab)
    {
        if (tab == _active || tab.Web == null || tab.PopOut != null) return;
        PageHost.Children.Remove(tab.Web);
        tab.Web = null;
        tab.Loading = false;
        UpdateHeader(tab);
        UpdateControlPanel();
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        if (e.Source is Control src)
        {
            for (StyledElement? cur = src; cur != null && cur != sender; cur = cur.Parent)
            {
                if (cur is Button or TextBox || ReferenceEquals(cur, TabStrip)) return;
            }
        }
        if (props.IsRightButtonPressed)
        {
            var dir = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
            if (!string.IsNullOrWhiteSpace(dir))
            {
                try
                {
                    var path = System.IO.Path.Combine(dir, "dock-action");
                    var tmp = path + $".menu-{Environment.ProcessId}.tmp";
                    System.IO.File.WriteAllText(tmp, "window-menu\n");
                    System.IO.File.Move(tmp, path, true);
                    e.Handled = true;
                }
                catch { }
            }
            return;
        }
        BeginMoveDrag(e);
    }

    private void TitleBar_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control src)
        {
            for (StyledElement? cur = src; cur != null && cur != sender; cur = cur.Parent)
            {
                if (cur is Button or TextBox || ReferenceEquals(cur, TabStrip)) return;
            }
        }
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }
}
