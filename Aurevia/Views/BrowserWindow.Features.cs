using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Aurevia.Controls;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>Features the system web view does not provide, built in Aurevia: downloads, extensions, video pop-out, snapshot,
/// pinboards, network limiter, GX sounds, tab dragging.</summary>
public partial class BrowserWindow
{
    private static readonly string BridgeScript = LoadAsset("page-bridge.js");

    private static string LoadAsset(string name)
    {
        using var s = AssetLoader.Open(new Uri("avares://Aurevia/Assets/" + name));
        return new StreamReader(s).ReadToEnd();
    }

    private readonly Border _popNotice = new() { IsVisible = false, Background = new SolidColorBrush(Color.Parse("#141418")) };

    /// <summary>Called once from the constructor: everything here hooks into the window built in BrowserWindow.axaml.cs.</summary>
    private void InitFeatures()
    {
        var back = new Button { Content = "Bring the video back", Classes = { "accentFlat" }, HorizontalAlignment = HorizontalAlignment.Center };
        back.Click += (_, _) => _active?.PopOut?.Close();
        _popNotice.Child = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 14,
            Children =
            {
                AccentedSvg(new SvgIcon { Source = Svg("IconPopOut"), Width = 48, Height = 48 }),
                new TextBlock { Text = "This tab is playing in the pop-out window", FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center },
                back,
            },
        };
        PageHost.Children.Add(_popNotice);

        SnapshotBtn.Click += (_, _) => TakeSnapshot();

        Downloads.Changed += OnDownloadsChanged;
        Downloads.Started += OnDownloadStarted;
        Downloads.Finished += OnDownloadFinished;
        Downloads.Failed += OnDownloadFailed;
        Sounds.SetHost(PageHost);
        // GX sounds: every button click, and typing in the address bar
        AddHandler(Button.ClickEvent, (_, _) => Sounds.Play("click"), RoutingStrategies.Bubble, handledEventsToo: true);
        _address.AddHandler(KeyDownEvent, (_, e) => { if (e.Key is >= Key.A and <= Key.Z or >= Key.D0 and <= Key.D9 or Key.Space or Key.Back) Sounds.Play("type"); }, RoutingStrategies.Tunnel);
        Closing += (_, _) =>
        {
            Downloads.Changed -= OnDownloadsChanged;
            Downloads.Started -= OnDownloadStarted;
            Downloads.Finished -= OnDownloadFinished;
            Downloads.Failed -= OnDownloadFailed;
            _downloadPopup?.Close();
            _downloadPopup = null;
            Sounds.ReleaseHost(PageHost);
            foreach (var t in _tabs.Where(t => t.PopOut != null).ToList()) t.PopOut!.Close();
        };
    }

    // ---------------------------------------------------------------- page scripts and messages

    private async Task InjectPageScriptsAsync(BrowserTab tab)
    {
        await ScriptAsync(tab, BridgeScript);
        if (Extensions.ScriptFor(tab.Url) is { } ext) await ScriptAsync(tab, ext);
    }

    /// <summary>Downloads/pop-out wiring shared by tabs and sidebar panels.</summary>
    private void HookPageFeatures(AureviaWebView web, Func<BrowserTab?> tab, Func<string> pageUrl)
    {
        web.WebMessageReceived += (_, e) => { string body = e.Body ?? ""; Post(() => OnPageMessage(web, tab(), body)); };
    }

    private Window? _downloadPopup;
    private DispatcherTimer? _downloadPopupTimer;

    private void OnDownloadStarted(DownloadItem item) => Post(() =>
    {
        Status("Downloading " + item.FileName);
        Sounds.Play("switch");
        ShowDownloadPopup("started", item);
    });

    private void OnDownloadFinished(DownloadItem item) => Post(() =>
    {
        Status("Downloaded " + item.FileName);
        Sounds.Play("switch");
        ShowDownloadPopup("finished", item);
    });

    private void OnDownloadFailed(DownloadItem item) => Post(() =>
    {
        Status("Download failed: " + item.FileName);
        ShowDownloadPopup("failed", item);
    });

    private void ShowDownloadPopup(string kind, DownloadItem item)
    {
        try
        {
            _downloadPopupTimer?.Stop();
            _downloadPopup?.Close();
            _downloadPopup = null;

            var (title, accentHex, detail) = kind switch
            {
                "finished" => ("Download finished", "#4ADE80", Downloads.Size(item.Received) + "  ·  Saved to Downloads"),
                "failed" => ("Download failed", "#F87171", string.IsNullOrWhiteSpace(item.Error) ? "Transfer interrupted" : item.Error!),
                _ => ("Download started", "#22D3EE", item.Total > 0 ? Downloads.Size(item.Total) : "Downloading…"),
            };

            var accent = new SolidColorBrush(Color.Parse(accentHex));
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };

            Button ActionBtn(string label, Action onClick)
            {
                var btn = new Button
                {
                    Content = label,
                    FontSize = 11.5,
                    Padding = new Thickness(10, 4),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Color.Parse("#24242E")),
                    Foreground = new SolidColorBrush(Color.Parse("#F0F0F5")),
                    BorderBrush = new SolidColorBrush(Color.Parse("#343442")),
                    BorderThickness = new Thickness(1),
                };
                btn.Click += (_, _) =>
                {
                    _downloadPopup?.Close();
                    onClick();
                };
                return btn;
            }

            if (kind == "finished")
            {
                actions.Children.Add(ActionBtn("Open", () => Downloads.OpenWithSystem(item.Path)));
                actions.Children.Add(ActionBtn("Folder", () => Downloads.OpenWithSystem(Path.GetDirectoryName(item.Path) ?? Downloads.Folder)));
            }
            else if (kind == "failed" && item.Url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                actions.Children.Add(ActionBtn("Retry", () =>
                {
                    Downloads.RemoveItem(item);
                    StartDownload(_active?.Web, item.Url, item.FileName, null);
                }));
            }
            else
            {
                actions.Children.Add(ActionBtn("Downloads", () => ShowNativePanel("downloads")));
            }

            var closeBtn = new Button
            {
                Content = "✕",
                FontSize = 11,
                Width = 22,
                Height = 22,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = new SolidColorBrush(Color.Parse("#9A9AAA")),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
            };

            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            header.Children.Add(new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = accent, VerticalAlignment = VerticalAlignment.Center });
            var titleBlock = new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeight.Bold, Foreground = accent, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(titleBlock, 1);
            header.Children.Add(titleBlock);
            Grid.SetColumn(closeBtn, 2);
            header.Children.Add(closeBtn);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#F216161C")),
                BorderBrush = accent,
                BorderThickness = new Thickness(1.2),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14, 12),
                Width = 320,
                Child = new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        header,
                        new TextBlock { Text = item.FileName, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")), TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = detail, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#A0A0B2")), TextTrimming = TextTrimming.CharacterEllipsis },
                        actions,
                    }
                }
            };

            var popup = new Window
            {
                SystemDecorations = SystemDecorations.None,
                CanResize = false,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                SizeToContent = SizeToContent.WidthAndHeight,
                Background = Brushes.Transparent,
                TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
                Content = card,
            };

            closeBtn.Click += (_, _) => popup.Close();
            popup.Closed += (_, _) =>
            {
                if (ReferenceEquals(_downloadPopup, popup)) _downloadPopup = null;
                _downloadPopupTimer?.Stop();
            };

            // Position near top-right of the browser window
            var scale = RenderScaling > 0 ? RenderScaling : 1.0;
            int px = Position.X + (int)((Bounds.Width - 336) * scale);
            int py = Position.Y + (int)(86 * scale);
            popup.Position = new PixelPoint(Math.Max(0, px), Math.Max(0, py));

            _downloadPopup = popup;
            popup.Show(this);

            _downloadPopupTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(kind == "failed" ? 6.0 : 4.5) };
            _downloadPopupTimer.Tick += (_, _) =>
            {
                _downloadPopupTimer.Stop();
                popup.Close();
            };
            _downloadPopupTimer.Start();
        }
        catch { }
    }

    private void OnPageMessage(AureviaWebView web, BrowserTab? tab, string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.String) { OnPageMessage(web, tab, root.GetString() ?? ""); return; }
            string Str(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            switch (Str("t"))
            {
                case "download":
                    if (Uri.TryCreate(Str("url"), UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https"))
                        StartDownload(web, u.AbsoluteUri, Str("name"), tab?.Url);
                    break;
                case "blob":
                    string data = Str("data");
                    int comma = data.IndexOf(',');
                    if (comma < 0 || !data[..comma].EndsWith(";base64")) break;
                    var item = Downloads.SaveBytes(Str("name"), Convert.FromBase64String(data[(comma + 1)..]));
                    Status("Saved " + item.FileName);
                    break;
                case "popout":
                    if (tab != null) PopOut(tab);
                    break;
            }
        }
        catch (Exception ex) { Status("Page request failed: " + ex.Message); }
    }

    // ---------------------------------------------------------------- downloads

    private void StartDownload(AureviaWebView? source, string url, string? name, string? referer)
    {
        var item = Downloads.Start(url, null, string.IsNullOrWhiteSpace(name) ? null : name, referer);
        Status("Downloading " + item.FileName);
        Sounds.Play("switch");
    }

    /// <summary>A navigation the engine could not show may be an attachment (Content-Disposition); if so, download it.</summary>
    private async Task CheckAttachmentAsync(BrowserTab tab, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            using var resp = await http.GetAsync(u, HttpCompletionOption.ResponseHeadersRead);
            bool attachment = resp.Content.Headers.ContentDisposition?.DispositionType?.Equals("attachment", StringComparison.OrdinalIgnoreCase) == true;
            string type = resp.Content.Headers.ContentType?.MediaType ?? "";
            bool binary = type.StartsWith("application/") && !type.Contains("json") && !type.Contains("xml") && !type.Contains("javascript") && type != "application/pdf";
            if (!attachment && !binary) return;
            StartDownload(tab.Web, url, null, null);
            GoBackTab(tab);
        }
        catch { }
    }

    private DateTime _lastDownloadsRender;

    private void OnDownloadsChanged() => Post(() =>
    {
        int active = Downloads.ActiveDownloadCount;
        if (_openPanel == "downloads" && (active == 0 || DateTime.Now - _lastDownloadsRender > TimeSpan.FromMilliseconds(180)))
        {
            _lastDownloadsRender = DateTime.Now;
            ShowNativePanel("downloads");
        }
    });

    private static Color ThemeColor(string key, string fallback)
    {
        if (Application.Current?.TryFindResource(key, out var val) == true)
        {
            if (val is ISolidColorBrush b) return b.Color;
            if (val is Color c) return c;
        }
        return Color.Parse(fallback);
    }

    private Control BuildDownloadsPanel()
    {
        var list = new StackPanel();
        var items = Downloads.SnapshotItems();
        int activeCount = items.Count(i => i.Active);
        var accentColor = ThemeColor("Accent", "#22D3EE");
        var onAccentColor = ThemeColor("OnAccent", "#0A0A0F");

        if (activeCount > 0)
        {
            int totalThreads = items.Where(i => i.Active).Sum(i => Math.Max(1, i.ThreadCount));
            list.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6),
                Margin = new Thickness(0, 0, 0, 6),
                Background = new SolidColorBrush(Color.FromArgb(28, accentColor.R, accentColor.G, accentColor.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(90, accentColor.R, accentColor.G, accentColor.B)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = $"Turbo · {activeCount} active ({totalThreads} threads) · Ad-shield on",
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(accentColor),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            });
        }

        foreach (var it in items)
        {
            var item = it;
            string threadSuffix = item.IsMultiThreaded ? $"  ·  {item.ThreadCount} threads" : "";
            string line = item.State switch
            {
                "Starting" => item.IsMultiThreaded ? $"Starting ({item.ThreadCount} threads)..." : "Starting...",
                "Downloading" => (item.Total > 0 ? $"{Downloads.Size(item.Received)} of {Downloads.Size(item.Total)}" : Downloads.Size(item.Received)) + $"  ·  {Downloads.Size(item.BytesPerSecond)}/s" + threadSuffix,
                "Done" => Downloads.Size(item.Received) + "  ·  " + Path.GetDirectoryName(item.Path),
                "Failed" => "Failed: " + item.Error,
                _ => item.State,
            };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 6, 0, 0) };
            Button B(string text, Action a) { var b = new Button { Classes = { "inactive" }, Content = text }; b.Click += (_, _) => a(); buttons.Children.Add(b); return b; }
            if (item.Active) B("Cancel", () => item.Cts.Cancel());
            if (item.State == "Done") { B("Open", () => Downloads.OpenWithSystem(item.Path)); B("Show in folder", () => Downloads.OpenWithSystem(Path.GetDirectoryName(item.Path)!)); }
            if (item.State is "Failed" or "Cancelled" && item.Url.StartsWith("http")) B("Retry", () => { Downloads.RemoveItem(item); StartDownload(_active?.Web, item.Url, item.FileName, null); });
            if (!item.Active) B("Remove", () => { Downloads.RemoveItem(item); ShowNativePanel("downloads"); });

            var card = new StackPanel { Margin = new Thickness(0, 6) };
            card.Children.Add(new TextBlock { Text = item.FileName, FontSize = 12, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            card.Children.Add(Dim(line));
            if (item.Active)
            {
                card.Children.Add(new XimeProgressBar
                {
                    ProgressStyle = XimeProgressStyle.Segments,
                    ProgressColor = accentColor,
                    IndicatorColor = accentColor,
                    IndicatorTextColor = onAccentColor,
                    TrackColor = Color.Parse("#262833"),
                    BarHeight = 4,
                    Maximum = item.Total > 0 ? item.Total : 100,
                    Value = item.Total > 0 ? Math.Min(item.Received, item.Total) : 0,
                    IsIndeterminate = item.Total <= 0,
                    Margin = new Thickness(0, 6, 0, 0),
                });
            }
            card.Children.Add(buttons);
            list.Children.Add(new Border { Classes = { "field" }, Padding = new Thickness(10, 8), Margin = new Thickness(0, 4), Child = card });
        }
        var shown = items.Select(i => i.Path).ToHashSet();
        var earlier = Store.Data.Downloads.Where(d => !shown.Contains(d.Path)).Take(60).ToList();
        if (earlier.Count > 0)
        {
            list.Children.Add(Section("EARLIER"));
            foreach (var d in earlier)
            {
                var rec = d;
                bool exists = File.Exists(d.Path);
                var b = new Button { Classes = { "popupItem" }, IsEnabled = exists, Content = new StackPanel { Children = { new TextBlock { Text = Path.GetFileName(d.Path), FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }, Dim((exists ? Downloads.Size(d.Size) : "Deleted") + "  ·  " + d.When.ToString("d MMM, HH:mm")) } } };
                b.Click += (_, _) => Downloads.OpenWithSystem(rec.Path);
                list.Children.Add(b);
            }
        }
        if (list.Children.Count == 0) list.Children.Add(Dim("No downloads yet. Files you download are saved to " + Downloads.Folder + "."));
        var open = new Button { Classes = { "inactive" }, Content = "Open downloads folder", HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(14, 8) };
        open.Click += (_, _) => Downloads.OpenWithSystem(Downloads.Folder);
        var dock = new DockPanel();
        DockPanel.SetDock(open, Dock.Bottom); dock.Children.Add(open);
        dock.Children.Add(Scroll(new Border { Height = 6 }, list));
        return dock;
    }

    // ---------------------------------------------------------------- video pop-out

    private async void PopOut(BrowserTab? tab)
    {
        tab ??= _active;
        if (tab?.Web == null || tab.PopOut != null) return;
        var web = tab.Web;
        var win = new PopOutWindow(tab.Title);
        win.Show();
        UpdateLayout();   // settle this window first: pending layout for the web view must not run after it moved
        await using (web.BeginReparentingAsync())
        {
            PageHost.Children.Remove(web);
            UpdateLayout();   // let this window drop its queued layout for the view while it is detached
            win.Content = web;
        }
        web.IsVisible = true;   // only after the move: a property change before it queues layout in the old window, which then crashes
        tab.PopOut = win;
        win.Closing += (_, _) => PopIn(tab);
        ShowActive();
        string r = await ScriptAsync(tab, "window.__aurPopOut ? window.__aurPopOut() : 'missing'");
        if (r == "missing") { await ScriptAsync(tab, BridgeScript); r = await ScriptAsync(tab, "window.__aurPopOut()"); }
        Status(r == "ok" ? "Video popped out" : "No video on this page: the whole page is in the pop-out window");
    }

    private void PopIn(BrowserTab tab)
    {
        var win = tab.PopOut;
        if (win == null) return;
        tab.PopOut = null;
        var web = tab.Web;
        if (web != null && _tabs.Contains(tab)) _ = ReturnPageAsync(tab, web, win);
        else win.Content = null;
        ShowActive();
    }

    private async Task ReturnPageAsync(BrowserTab tab, AureviaWebView web, PopOutWindow win)
    {
        win.UpdateLayout();
        await using (web.BeginReparentingAsync())
        {
            win.Content = null;
            win.UpdateLayout();
            PageHost.Children.Add(web);
        }
        ShowActive();
        await ScriptAsync(tab, "window.__aurPopIn && window.__aurPopIn()");
    }

    // ---------------------------------------------------------------- snapshot

    private async void TakeSnapshot()
    {
        var (shot, topLeft, size) = await CapturePageAsync();
        if (shot == null) { Status("Snapshot failed (on macOS, allow Screen Recording for Aurevia)"); return; }
        Sounds.Play("snapshot");
        var w = new SnapshotWindow(shot, PinImage)
        {
            Width = size.Width, Height = size.Height + 46,
            WindowStartupLocation = WindowStartupLocation.Manual, Position = topLeft,
        };
        w.Show(this);
    }

    /// <summary>The page area as pixels, plus where it is on screen (for placing the snapshot window over it).</summary>
    private async Task<(WriteableBitmap? Shot, PixelPoint TopLeft, Size Size)> CapturePageAsync()
    {
        if (PageHost.Bounds.Width < 2) return (null, default, default);
        double s = RenderScaling;
        var origin = PageHost.TranslatePoint(new Point(0, 0), this) ?? default;
        var size = PageHost.Bounds.Size;
        var client = new PixelRect((int)(origin.X * s), (int)(origin.Y * s), (int)(size.Width * s), (int)(size.Height * s));
        var topLeft = PageHost.PointToScreen(new Point(0, 0));
        // shortcut: macOS `screencapture -R` wants points; assumes Avalonia screen pixels = points × scaling there, verify on a Retina Mac
        var screen = OperatingSystem.IsMacOS()
            ? new PixelRect((int)(topLeft.X / s), (int)(topLeft.Y / s), (int)size.Width, (int)size.Height)
            : new PixelRect(topLeft, client.Size);
        return (await Snapshot.CaptureAsync(TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, client, screen), topLeft, size);
    }

    // ---------------------------------------------------------------- pinboards

    private int _board;

    private Pinboard CurrentBoard
    {
        get
        {
            if (Store.Data.Pinboards.Count == 0) Store.Data.Pinboards.Add(new Pinboard());
            _board = Math.Clamp(_board, 0, Store.Data.Pinboards.Count - 1);
            return Store.Data.Pinboards[_board];
        }
    }

    private void AddPin(Pin pin, string what)
    {
        CurrentBoard.Pins.Insert(0, pin);
        Store.Save();
        Status($"Pinned {what} to \"{CurrentBoard.Name}\"");
        if (_openPanel == "pinboards") ShowNativePanel("pinboards");
    }

    private void PinImage(WriteableBitmap bmp)
    {
        string dir = Path.Combine(Store.Dir, "pins");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".png");
        using (var f = File.Create(file)) bmp.Save(f);
        AddPin(new Pin { Kind = "image", Url = file, Text = "Snapshot " + DateTime.Now.ToString("d MMM HH:mm") }, "a snapshot");
    }

    private Control BuildPinboardsPanel()
    {
        var board = CurrentBoard;
        var boards = Store.Data.Pinboards;
        var picker = new ComboBox { ItemsSource = boards.Select(b => b.Name).ToList(), SelectedIndex = _board, HorizontalAlignment = HorizontalAlignment.Stretch };
        picker.SelectionChanged += (_, _) => { if (picker.SelectedIndex >= 0 && picker.SelectedIndex != _board) { _board = picker.SelectedIndex; ShowNativePanel("pinboards"); } };
        var add = new Button { Classes = { "inactive" }, Content = "New", Margin = new Thickness(6, 0, 0, 0) };
        add.Click += (_, _) => { boards.Add(new Pinboard { Name = $"Pinboard {boards.Count + 1}" }); _board = boards.Count - 1; Store.Save(); ShowNativePanel("pinboards"); };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 10, 0, 0) };
        head.Children.Add(picker);
        Grid.SetColumn(add, 1); head.Children.Add(add);

        var name = new TextBox { Classes = { "bare" }, Text = board.Name };
        void Rename() { if (!string.IsNullOrWhiteSpace(name.Text) && name.Text != board.Name) { board.Name = name.Text.Trim(); Store.Save(); ShowNativePanel("pinboards"); } }
        name.LostFocus += (_, _) => Rename();
        name.KeyDown += (_, e) => { if (e.Key == Key.Enter) Rename(); };

        var pinPage = new Button { Classes = { "accentFlat" }, Content = "Pin this page", IsEnabled = _active?.Url.Length > 0 };
        pinPage.Click += (_, _) => { if (_active is { Url.Length: > 0 } t) AddPin(new Pin { Kind = "link", Text = t.Title, Url = t.Url }, "the page"); };
        var addImage = new Button { Classes = { "inactive" }, Content = "Add image...", Margin = new Thickness(6, 0, 0, 0) };
        addImage.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add image", FileTypeFilter = new[] { FilePickerFileTypes.ImageAll } });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } src) return;
            string dir = Path.Combine(Store.Dir, "pins");
            Directory.CreateDirectory(dir);
            string dst = Path.Combine(dir, Guid.NewGuid().ToString("N") + Path.GetExtension(src));
            File.Copy(src, dst);
            AddPin(new Pin { Kind = "image", Url = dst, Text = Path.GetFileName(src) }, "an image");
        };
        var note = new TextBox { Watermark = "Write a note...", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 60, Margin = new Thickness(0, 10, 0, 6) };
        note.AddHandler(KeyDownEvent, (_, e) =>   // Ctrl+Up / Ctrl+Down: top / bottom of the note
        {
            if (e.Key is not (Key.Up or Key.Down) || e.KeyModifiers != KeyModifiers.Control) return;
            note.CaretIndex = note.SelectionStart = note.SelectionEnd = e.Key == Key.Up ? 0 : note.Text?.Length ?? 0;
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var addNote = new Button { Classes = { "inactive" }, Content = "Add note", HorizontalAlignment = HorizontalAlignment.Left };
        addNote.Click += (_, _) => { if (!string.IsNullOrWhiteSpace(note.Text)) AddPin(new Pin { Kind = "note", Text = note.Text.Trim() }, "a note"); };

        var pins = new StackPanel();
        foreach (var p in board.Pins.ToList())
        {
            var pin = p;
            void Remove()
            {
                board.Pins.Remove(pin);
                if (pin.Kind == "image" && pin.Url.StartsWith(Path.Combine(Store.Dir, "pins"))) try { File.Delete(pin.Url); } catch { }
                Store.Save();
                ShowNativePanel("pinboards");
            }
            Control card = pin.Kind switch
            {
                "link" => LinkRow(pin.Text, pin.Url, "Pinned " + pin.Created.ToString("d MMM"), Remove),
                "image" => ImageCard(pin, Remove),
                _ => NoteCard(pin, Remove),
            };
            pins.Children.Add(card);
        }
        if (pins.Children.Count == 0) pins.Children.Add(Dim("This board is empty. Pin pages, notes, images, or snapshots (camera button in the toolbar)."));

        var delete = new Button { Classes = { "inactive" }, Content = "Delete this board", IsVisible = boards.Count > 1, Margin = new Thickness(0, 16, 0, 0) };
        delete.Click += (_, _) =>
        {
            if ((string?)delete.Content != "Click again to delete") { delete.Content = "Click again to delete"; return; }
            foreach (var pin in board.Pins.Where(x => x.Kind == "image")) try { File.Delete(pin.Url); } catch { }
            boards.Remove(board); _board = 0; Store.Save(); ShowNativePanel("pinboards");
        };

        return Scroll(head,
            Section("NAME"), new Border { Classes = { "field" }, Height = 30, Child = name },
            Section("ADD"), new StackPanel { Orientation = Orientation.Horizontal, Children = { pinPage, addImage } }, note, addNote,
            Section($"PINS ({board.Pins.Count})"), pins, delete);
    }

    private Control NoteCard(Pin pin, Action remove)
    {
        var card = new Border
        {
            Classes = { "field" }, Padding = new Thickness(12, 10), Margin = new Thickness(0, 4),
            Child = new StackPanel { Children = { new SelectableTextBlock { Text = pin.Text, TextWrapping = TextWrapping.Wrap, FontSize = 12 }, Dim(pin.Created.ToString("d MMM, HH:mm")) } },
        };
        var menu = new ContextMenu();
        menu.Items.Add(Item("Remove", remove));
        card.ContextMenu = menu;
        return card;
    }

    private Control ImageCard(Pin pin, Action remove)
    {
        Control body;
        try { body = new Image { Source = new Bitmap(pin.Url), MaxHeight = 200, Stretch = Stretch.Uniform, Cursor = new Cursor(StandardCursorType.Hand) }; }
        catch { body = Dim("Image missing: " + pin.Url); }
        body.PointerReleased += (_, e) => { if (e.InitialPressMouseButton == MouseButton.Left) Downloads.OpenWithSystem(pin.Url); };
        var card = new Border { Classes = { "field" }, Padding = new Thickness(6), Margin = new Thickness(0, 4), Child = new StackPanel { Spacing = 4, Children = { body, Dim(pin.Text) } } };
        var menu = new ContextMenu();
        menu.Items.Add(Item("Open", () => Downloads.OpenWithSystem(pin.Url)));
        menu.Items.Add(Item("Remove", remove));
        card.ContextMenu = menu;
        return card;
    }

    // ---------------------------------------------------------------- extensions

    private Control BuildExtensionsPanel()
    {
        var list = new StackPanel();
        foreach (var e in Extensions.All)
        {
            var ext = e;
            var toggle = new ToggleSwitch { IsChecked = ext.Enabled, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Top };
            toggle.IsCheckedChanged += (_, _) =>
            {
                if (toggle.IsChecked == true) Store.Data.DisabledExtensions.Remove(ext.Id); else if (!Store.Data.DisabledExtensions.Contains(ext.Id)) Store.Data.DisabledExtensions.Add(ext.Id);
                Store.Save();
                Status($"{ext.Name} {(toggle.IsChecked == true ? "enabled" : "disabled")}: reload pages to apply");
            };
            var remove = new Button { Classes = { "inactive" }, Content = "Remove", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
            remove.Click += (_, _) =>
            {
                if ((string?)remove.Content != "Click again to remove") { remove.Content = "Click again to remove"; return; }
                try { Extensions.Remove(ext); Store.Save(); Extensions.Load(); } catch (Exception ex) { Status("Could not remove: " + ex.Message); }
                ShowNativePanel("extensions");
            };
            var text = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = ext.Name + (ext.Version.Length > 0 ? "  " + ext.Version : ""), FontSize = 12, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    Dim((ext.IsUserScript ? "Userscript" : "Extension") + (ext.Description.Length > 0 ? "  ·  " + ext.Description : "")),
                    remove,
                },
            };
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            grid.Children.Add(text);
            Grid.SetColumn(toggle, 1); grid.Children.Add(toggle);
            list.Children.Add(new Border { Classes = { "field" }, Padding = new Thickness(12, 10), Margin = new Thickness(0, 4), Child = grid });
        }
        if (list.Children.Count == 0) list.Children.Add(Dim("No extensions installed."));

        var install = new Button { Classes = { "accentFlat" }, Content = "Install from file..." };
        install.Click += async (_, _) =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a userscript (.user.js) or an unpacked extension's manifest.json",
                FileTypeFilter = new[] { new FilePickerFileType("Userscript or manifest") { Patterns = new[] { "*.user.js", "manifest.json" } } },
            });
            if (files.Count == 0 || files[0].TryGetLocalPath() is not { } path) return;
            try { string id = Extensions.Install(path); Extensions.Load(); Status("Installed " + id + ": reload pages to apply"); }
            catch (Exception ex) { Status("Could not install: " + ex.Message); }
            ShowNativePanel("extensions");
        };
        var folder = new Button { Classes = { "inactive" }, Content = "Open folder", Margin = new Thickness(6, 0, 0, 0) };
        folder.Click += (_, _) => { Directory.CreateDirectory(Extensions.Dir); Downloads.OpenWithSystem(Extensions.Dir); };
        var reload = new Button { Classes = { "inactive" }, Content = "Reload", Margin = new Thickness(6, 0, 0, 0) };
        reload.Click += (_, _) => { Extensions.Load(); ShowNativePanel("extensions"); Status($"{Extensions.All.Count} extension(s) loaded"); };

        return Scroll(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0), Children = { install, folder, reload } },
            Section("INSTALLED"), list,
            Section("HOW IT WORKS"),
            Dim("Aurevia runs content scripts and styles from unpacked Chrome extensions (manifest.json \"content_scripts\") and Greasemonkey userscripts (@match / @include, GM_addStyle, GM_getValue / GM_setValue). Toolbar popups, background pages and chrome.* APIs are not available."));
    }

    // ---------------------------------------------------------------- GX Control: network limiter

    private TextBlock? _netText;

    private Control[] NetworkLimiterSection()
    {
        if (OperatingSystem.IsMacOS())
            return new Control[] { Section("NETWORK LIMITER"), Dim("Not available on macOS: the system web view takes no proxy setting.") };
        var label = new TextBlock { FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
        void Label() => label.Text = Store.Data.NetLimitKBps == 0 ? "Download limit: unlimited" : $"Download limit: {Downloads.Size(Store.Data.NetLimitKBps * 1024.0)}/s";
        var slider = new Slider { Minimum = 0, Maximum = 10240, SmallChange = 64, LargeChange = 512, TickFrequency = 64, IsSnapToTickEnabled = true, Value = Store.Data.NetLimitKBps, IsEnabled = Store.Data.NetLimiter };
        slider.ValueChanged += (_, _) => { Store.Data.NetLimitKBps = (int)slider.Value; Label(); Store.Save(); };
        Label();
        var restart = new Button { Classes = { "accentFlat" }, Content = "Restart Aurevia to apply", IsVisible = Store.Data.NetLimiter != NetLimiter.Running, Margin = new Thickness(0, 6, 0, 0) };
        restart.Click += (_, _) => RestartApp();
        _netText = Dim("");
        UpdateNetText();
        return new Control[]
        {
            Section("NETWORK LIMITER"),
            Switch("Limit page download speed", Store.Data.NetLimiter, on =>
            {
                Store.Data.NetLimiter = on; Store.Save();
                slider.IsEnabled = on;
                restart.IsVisible = on != NetLimiter.Running;   // the engine reads its proxy at start
            }),
            restart, label, slider, _netText,
        };
    }

    private void UpdateNetText()
    {
        if (_netText == null) return;
        _netText.Text = NetLimiter.Running
            ? $"Active on 127.0.0.1:{NetLimiter.Port}  ·  {Downloads.Size(Interlocked.Read(ref NetLimiter.TotalBytes))} received this session. Speed changes apply immediately."
            : "Pages connect directly. Turn the limiter on and restart to route them through it.";
    }

    private void RestartApp()
    {
        Store.Save();
        string exe = Environment.ProcessPath!;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(App).Assembly.Location);
        foreach (var t in _tabs.Where(t => t.Url.Length > 0)) psi.ArgumentList.Add(t.Url);   // reopen the same tabs
        Process.Start(psi);
        foreach (var w in (Application.Current!.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.Windows.ToList() ?? new()) w.Close();
    }

    // ---------------------------------------------------------------- tab drag to reorder & tear-off

    private BrowserTab? _dragTab;
    private Point _dragStart;
    private bool _dragging;
    private bool _dragReordering;
    // The tab is pulled out of the strip (40 px clear of it, or out of the window). What happens is decided on release
    // (DropTabAt): another Aurevia window takes it, its own window cancels, anywhere else opens a new window.
    private bool _dragOut;
    private const double DragOutDistance = 40;
    private double _dragAnchorX, _dragGrab;   // last X inside the strip; pointer offset inside the tab
    private PixelPoint _dragLastScreen;
    private Border? _dragGhost;
    private TextBlock? _dragGhostText;
    private Border? _dragGhostBadge;
    private ScaleTransform? _dragGhostScale;
    private bool _dragHooksAttached;

    private static PixelPoint SafeTabScreen(Control control, Point pt)
    {
        try { return control.IsAttachedToVisualTree() ? control.PointToScreen(pt) : default; }
        catch { return default; }
    }

    private static void AnimateTabNeighborSlide(Control neighbor, double fromOffsetX)
    {
        if (Math.Abs(fromOffsetX) < 1) return;
        // Transitions, not Animation: Avalonia animates Transform properties through TransformAnimator, which needs a
        // Visual target and throws InvalidCastException for a transform (this crashed XCU on every tear-off).
        var tt = new TranslateTransform(fromOffsetX, 0);
        neighbor.RenderTransform = tt;
        tt.Transitions = [new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() }];
        Dispatcher.UIThread.Post(() => tt.X = 0, DispatcherPriority.Render);
        DispatcherTimer.RunOnce(() =>
        {
            if (ReferenceEquals(neighbor.RenderTransform, tt)) neighbor.RenderTransform = null;
        }, TimeSpan.FromMilliseconds(200));
    }

    private static void PublishMorphSpawn(PixelPoint screen)
    {
        if (screen.X <= 0 && screen.Y <= 0) return;
        try
        {
            var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (string.IsNullOrWhiteSpace(rt)) return;
            var path = Path.Combine(rt, "voltrix-morph-spawn");
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, $"{screen.X} {screen.Y}\n");
            File.Move(tmp, path, true);
        }
        catch { }
    }

    private static void AnimateTornOffWindowOpen(BrowserWindow window) { }

    private Color TabAccentColor()
        => this.TryFindResource("Accent", out var res) && res is ISolidColorBrush sb ? sb.Color : Color.Parse("#22D3EE");

    private static string DragTabOverlayFile()
    {
        var rt = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return Path.Combine(string.IsNullOrWhiteSpace(rt) ? Path.GetTempPath() : rt, "voltrix-drag-tab.json");
    }

    private string? _lastPublishedDragBadge;

    private void UpdateTabGhost(Point winPos, string title, double progress, bool armed)
    {
        var label = string.IsNullOrWhiteSpace(title) ? "Tab" : title;
        var badge = armed ? "↗ New window" : "↩ Keep here";
        if (badge != _lastPublishedDragBadge)
        {
            _lastPublishedDragBadge = badge;
            try
            {
                var path = DragTabOverlayFile();
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new { pid = Environment.ProcessId, title = label, badge }));
                File.Move(tmp, path, true);
            }
            catch { }
        }
    }

    private void DismissTabGhost(bool launchBurst)
    {
        if (_lastPublishedDragBadge != null)
        {
            _lastPublishedDragBadge = null;
            try { File.Delete(DragTabOverlayFile()); } catch { }
        }
    }

    private void HookTabDragWindowEvents()
    {
        if (_dragHooksAttached) return;
        _dragHooksAttached = true;
        AddHandler(InputElement.KeyDownEvent, OnTabDragWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void UnhookTabDragWindowEvents()
    {
        if (!_dragHooksAttached) return;
        _dragHooksAttached = false;
        RemoveHandler(InputElement.KeyDownEvent, OnTabDragWindowKeyDown);
    }

    private void EndTabDrag(IPointer? pointer = null, bool launchBurst = false)
    {
        var tab = _dragTab;
        _dragTab = null;
        _dragging = false;
        _dragOut = false;
        DismissTabGhost(launchBurst);
        UnhookTabDragWindowEvents();
        if (tab != null)
        {
            tab.Header.Opacity = 1;
            tab.Header.RenderTransform = null;
            if (pointer != null && ReferenceEquals(pointer.Captured, tab.Header)) pointer.Capture(null);
        }
    }

    private void OnTabDragWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _dragTab == null) return;
        e.Handled = true;
        EndTabDrag();   // Esc cancels: the tab stays where it was
    }

    /// <summary>A tab dropped off the tab strip opens in a new Aurevia window (private windows stay private).</summary>
    private void TearOffTab(BrowserTab tab, PixelPoint screen)
    {
        if (_tabs.Count < 2 || !_tabs.Contains(tab)) return;
        var url = tab.Url;
        var window = new BrowserWindow(_incognito, url.Length > 0 ? new[] { url } : null, restoreSession: false);
        if (screen.X > 0 || screen.Y > 0)
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(Math.Max(0, screen.X - 120), Math.Max(0, screen.Y - 16));
        }
        PublishMorphSpawn(screen);
        AnimateTornOffWindowOpen(window);
        CloseTab(tab);
        window.Show();
    }

    private PixelRect ScreenRect() => new(Position, PixelSize.FromSize(Bounds.Size, RenderScaling));

    private bool IsOverOwnTabStrip(PixelPoint screen)
    {
        var origin = TabStrip.TranslatePoint(default, this);
        if (origin is not { } o) return false;
        double lx = (screen.X - Position.X) / RenderScaling;
        double ly = (screen.Y - Position.Y) / RenderScaling;
        return lx >= 0 && lx <= Bounds.Width && ly >= Math.Max(0, o.Y - 14) && ly <= o.Y + TabStrip.Bounds.Height + 14;
    }

    /// <summary>
    /// The release of a pulled-out tab, like Windows 11 / Chrome: over another Aurevia window of the same kind (same
    /// process or another process) the tab moves into its tab bar; over this window's own tab strip nothing happens;
    /// anywhere else (including over the window body when maximized) it opens in a new window with a morph transition.
    /// </summary>
    private async void DropTabAt(BrowserTab tab, PixelPoint screen)
    {
        var target = (Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
            .Windows.OfType<BrowserWindow>()
            .FirstOrDefault(w => !ReferenceEquals(w, this) && w.IsVisible && w._incognito == _incognito && w.ScreenRect().Contains(screen));
        if (target != null)
        {
            var url = tab.Url;
            var x = (screen.X - target.Position.X) / target.RenderScaling - (target.TabStrip.TranslatePoint(default, target)?.X ?? 0);
            var index = target.TabStrip.Children.Count(c => c.Bounds.X + c.Bounds.Width / 2 < x);
            target.AdoptTab(url, index);
            CloseTab(tab, closeWindowIfLast: true);
            target.Activate();
            return;
        }
        if (ExternalAureviaWindowAt(screen) is { } external)
        {
            if (await HandOverTabAsync(external, _incognito, screen.X, tab.Url))
            {
                CloseTab(tab, closeWindowIfLast: true);
                return;
            }
        }
        if (IsOverOwnTabStrip(screen)) return;
        if (_tabs.Count >= 2) TearOffTab(tab, screen);
    }

    /// <summary>Opens a tab dragged in from another Aurevia window at <paramref name="index"/> of the strip.</summary>
    private void AdoptTab(string url, int index)
    {
        var tab = OpenTab(url);
        var from = _tabs.IndexOf(tab);
        index = Math.Clamp(index, 0, _tabs.Count - 1);
        if (from < 0 || from == index) return;
        _tabs.RemoveAt(from);
        _tabs.Insert(index, tab);
        TabStrip.Children.Move(from, index);
    }

    private void EnableTabDrag(BrowserTab tab)
    {
        var h = tab.Header;
        h.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(h).Properties.IsLeftButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<Button>() != null) return;
            _dragTab = tab;
            _dragStart = e.GetPosition(TabStrip);
            _dragAnchorX = _dragStart.X;
            _dragGrab = _dragStart.X - h.Bounds.X;
            _dragging = false;
            _dragOut = false;
            _dragLastScreen = SafeTabScreen(h, e.GetPosition(h));
            HookTabDragWindowEvents();
            Sounds.Play("switch");
        };
        h.PointerMoved += (_, e) =>
        {
            if (_dragTab != tab) return;
            if (!e.GetCurrentPoint(h).Properties.IsLeftButtonPressed) { EndTabDrag(e.Pointer); return; }
            var p = e.GetPosition(TabStrip);
            var screenNow = SafeTabScreen(h, e.GetPosition(h));
            if (screenNow.X != 0 || screenNow.Y != 0) _dragLastScreen = screenNow;
            var winPos = e.GetPosition(this);

            if (!_dragging)
            {
                bool vertical = Math.Abs(p.Y - _dragStart.Y) >= 6;
                if (Math.Abs(p.X - _dragStart.X) < 6 && !vertical) return;
                _dragging = true;
                e.Pointer.Capture(h);
                if (_dragTab != tab || !_dragging) return;
            }

            // Vertical distance outside the strip. Only a deliberate pull (40 px) or leaving the window picks the tab
            // up; coming back near the strip puts it down again, so a wobbly sideways drag never tears a tab off.
            double pullAbove = Math.Max(0.0, -p.Y);
            double pullBelow = Math.Max(0.0, p.Y - TabStrip.Bounds.Height);
            double pullPx = Math.Max(pullAbove, pullBelow);
            bool outside = !new Rect(Bounds.Size).Contains(winPos);
            // Steeper than ~30 degrees since leaving the strip is a pull-out; a shallower diagonal keeps reordering.
            if (pullPx == 0) _dragAnchorX = p.X;
            _dragOut = pullPx >= 3 * DragOutDistance || pullPx >= DragOutDistance && pullPx >= 0.58 * Math.Abs(p.X - _dragAnchorX)
                       || outside && (winPos.X < -DragOutDistance || winPos.X > Bounds.Width + DragOutDistance);

            if (_dragOut || pullPx >= DragOutDistance / 2)
            {
                double progress = Math.Clamp(pullPx / DragOutDistance, 0.0, 1.0);
                h.Opacity = _dragOut ? 0.28 : 0.9 - 0.55 * progress;
                UpdateTabGhost(winPos, tab.Title, progress, _dragOut);
            }
            else
            {
                DismissTabGhost(launchBurst: false);
                h.Opacity = 0.9;
            }

            if (_dragOut) { h.RenderTransform = null; e.Handled = true; return; }

            int from = _tabs.IndexOf(tab);
            if (from < 0 || from >= TabStrip.Children.Count) { EndTabDrag(e.Pointer); return; }
            int pinnedCount = _tabs.Count(t => t.Pinned);
            int minIdx = tab.Pinned ? 0 : pinnedCount;
            int maxIdx = tab.Pinned ? Math.Max(0, pinnedCount - 1) : _tabs.Count - 1;
            int target = Math.Clamp(TabStrip.Children.Count(c => c != h && p.X > c.Bounds.X + c.Bounds.Width / 2), minIdx, maxIdx);
            // The tab follows the pointer along the strip only, whatever the vertical wobble.
            void Follow() => h.RenderTransform = new TranslateTransform(
                Math.Clamp(p.X - _dragGrab, 0, Math.Max(0, TabStrip.Bounds.Width - h.Bounds.Width)) - h.Bounds.X, 0);
            if (target == from) { Follow(); return; }

            var oldPositions = new Dictionary<Control, double>(TabStrip.Children.Count);
            foreach (var child in TabStrip.Children)
                if (!ReferenceEquals(child, h)) oldPositions[child] = child.Bounds.X;

            _dragReordering = true;
            try
            {
                _tabs.RemoveAt(from);
                _tabs.Insert(target, tab);
                TabStrip.Children.Move(from, target);
                TabStrip.UpdateLayout();
            }
            finally
            {
                _dragReordering = false;
            }

            foreach (var (child, oldX) in oldPositions)
            {
                double delta = oldX - child.Bounds.X;
                if (Math.Abs(delta) >= 1) AnimateTabNeighborSlide(child, delta);
            }
            Follow();
        };
        h.PointerReleased += (_, e) =>
        {
            if (_dragTab != tab) return;
            var dropped = _dragging && _dragOut;
            var pt = SafeTabScreen(h, e.GetPosition(h));
            if (pt.X == 0 && pt.Y == 0) pt = _dragLastScreen;
            EndTabDrag(e.Pointer, launchBurst: dropped);
            if (dropped) DropTabAt(tab, pt);
        };
        h.PointerCaptureLost += (_, _) =>
        {
            // Capture lost without a release (focus change, the window went away): cancel, never open a window.
            if (_dragTab != tab || _dragReordering) return;
            EndTabDrag();
        };
    }
}
