using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>
/// The new-tab page (Opera GX "Speed Dial"): Google search box, site tiles with an add tile, and suggestions from history,
/// over Horizone IDE's animated-blob backdrop tinted with the accent colour.
/// </summary>
public sealed class SpeedDialView : UserControl
{
    public event Action<string, bool>? Navigate;   // url, inNewTab

    private readonly bool _private;
    private readonly Canvas _blobs = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly WrapPanel _tiles = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly WrapPanel _suggest = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _suggestTitle = new() { Text = "Suggestions", FontSize = 14, FontWeight = FontWeight.SemiBold, Margin = new Thickness(10, 26, 0, 6) };
    public readonly AutoCompleteBox SearchBox;

    public SpeedDialView(bool isPrivate)
    {
        _private = isPrivate;
        Background = Brush("#141418");
        SearchBox = BrowserWindow.MakeOmnibox("Search the web", isPrivate, s => Navigate?.Invoke(s, false));
        SearchBox.FontSize = 15;

        var g = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(4), Background = Brushes.White, Margin = new Thickness(8, 0, 6, 0),
            Child = new TextBlock { Text = "G", FontSize = 20, FontWeight = FontWeight.Bold, Foreground = Brush("#4285F4"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var searchGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        searchGrid.Children.Add(g);
        Grid.SetColumn(SearchBox, 1); searchGrid.Children.Add(SearchBox);
        var searchField = new Border { Classes = { "field" }, Height = 50, MaxWidth = 760, Margin = new Thickness(16, 0), Child = searchGrid };

        var logo = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 56, 0, 6), Spacing = 4,
            Children =
            {
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 10,
                    Children =
                    {
                        new LogoMark(44),
                        new TextBlock { Text = isPrivate ? "AUREVIA  PRIVATE" : "AUREVIA", FontSize = 30, FontWeight = FontWeight.Black, LetterSpacing = 2, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
                new TextBlock
                {
                    Text = isPrivate ? "Nothing from this window is saved: no history, cookies or cache." : "Yours to browse, yours to own",
                    FontSize = 15, Foreground = Brush("#666D7D"), HorizontalAlignment = HorizontalAlignment.Center,
                },
            },
        };

        var column = new StackPanel { MaxWidth = 1180, Margin = new Thickness(0, 0, 0, 40), Spacing = 0 };
        column.Children.Add(logo);
        column.Children.Add(new Border { Height = 28 });
        column.Children.Add(searchField);
        column.Children.Add(new Border { Height = 56 });
        column.Children.Add(_tiles);
        column.Children.Add(_suggestTitle);
        column.Children.Add(_suggest);

        Content = new Panel { Children = { _blobs, new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled } } };

        BuildBlobs();
        AccentTheme.Changed += BuildBlobs;
        _blobTimer.Tick += (_, _) => MoveBlobs();
        DetachedFromVisualTree += (_, _) => { AccentTheme.Changed -= BuildBlobs; _blobTimer.Stop(); };
        AttachedToVisualTree += (_, _) => { AccentTheme.Changed -= BuildBlobs; AccentTheme.Changed += BuildBlobs; _blobTimer.Start(); };
        Refresh();
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>Horizone IDE's blob layer (IDEWindow.axaml BlobCanvas): the gold blobs follow the accent, the blue ones stay.</summary>
    // Horizone IDE's drifting glows (IDEWindow.Blobs.cs): radial gradients that already fade out, so moving them is a cheap re-composite.
    private readonly Avalonia.Threading.DispatcherTimer _blobTimer = new(Avalonia.Threading.DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
    private double _blobT;

    private void MoveBlobs()
    {
        // nothing to animate while a page covers the Speed Dial or the window is minimised
        if (!IsEffectivelyVisible || TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.Minimized } || _blobs.Children.Count < 5) return;
        _blobT += 0.02;
        var b = _blobs.Children;
        Canvas.SetLeft(b[0], -100 + Math.Sin(_blobT * 0.7) * 400 + Math.Cos(_blobT * 0.4) * 200);
        Canvas.SetTop(b[0], -100 + Math.Cos(_blobT * 0.6) * 300 + Math.Sin(_blobT * 0.3) * 150);
        Canvas.SetLeft(b[1], 600 + Math.Sin(_blobT * 0.5 + 2) * 350);
        Canvas.SetTop(b[1], 100 + Math.Cos(_blobT * 0.8 + 1) * 400);
        Canvas.SetLeft(b[2], 100 + Math.Cos(_blobT * 0.6 + 4) * 500);
        Canvas.SetTop(b[2], 300 + Math.Sin(_blobT * 0.7 + 3) * 250);
        Canvas.SetLeft(b[3], 500 + Math.Sin(_blobT * 0.4 + 5) * 450 + Math.Cos(_blobT * 0.2 + 1) * 200);
        Canvas.SetTop(b[3], -50 + Math.Cos(_blobT * 0.5 + 6) * 250);
        Canvas.SetLeft(b[4], 300 + Math.Cos(_blobT * 0.8 + 7) * 400);
        Canvas.SetTop(b[4], 200 + Math.Sin(_blobT * 0.4 + 8) * 350 + Math.Cos(_blobT * 0.5) * 150);
    }

    private void BuildBlobs()
    {
        var a = AccentTheme.Accent;
        _blobs.Children.Clear();   // a new accent rebuilds the brushes; MoveBlobs carries on from the same _blobT
        void Blob(double size, double left, double top, Color c, byte alpha)
        {
            var e = new Ellipse
            {
                Width = size, Height = size,
                Fill = new RadialGradientBrush { GradientStops = { new GradientStop(AccentTheme.WithAlpha(c, alpha), 0), new GradientStop(AccentTheme.WithAlpha(c, 0), 1) } },
            };
            Canvas.SetLeft(e, left); Canvas.SetTop(e, top);
            _blobs.Children.Add(e);
        }
        Blob(620, -160, -200, a, 0x40);
        Blob(680, 900, 260, Color.Parse("#3B82F6"), 0x33);
        Blob(520, -80, 480, a, 0x30);
        Blob(560, 1100, -160, Color.Parse("#6366D4"), 0x28);
        Blob(420, 380, 260, a, 0x22);
        MoveBlobs();   // start where the animation is, not at the static layout
    }

    public void Refresh()
    {
        _tiles.Children.Clear();
        foreach (var link in Store.Data.SpeedDial.ToList()) _tiles.Children.Add(Tile(link, removable: true));
        _tiles.Children.Add(AddTile());

        _suggest.Children.Clear();
        if (!_private)
        {
            var dial = Store.Data.SpeedDial.Select(l => Host(l.Url)).ToHashSet();
            var top = Store.Data.History
                .Where(h => Uri.TryCreate(h.Url, UriKind.Absolute, out _))
                .GroupBy(h => Host(h.Url)).Where(gr => gr.Key.Length > 0 && !dial.Contains(gr.Key))
                .OrderByDescending(gr => gr.Count()).Take(6)
                .Select(gr => new Link { Title = gr.Key, Url = "https://" + gr.Key });
            foreach (var l in top) _suggest.Children.Add(Tile(l, removable: false));
        }
        _suggestTitle.IsVisible = _suggest.Children.Count > 0;
    }

    private static string Host(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host.Replace("www.", "") : "";

    /// <summary>A stable tile colour per site, so a tile keeps its look between runs.</summary>
    private static Color TileColor(string key)
    {
        string[] palette = { "#E8364F", "#2D7FF9", "#7B3FE4", "#F26B1D", "#1DB954", "#0EA5A4", "#D63AA7", "#4B5563", "#C2410C", "#2563EB" };
        int h = 0; foreach (char ch in key) h = h * 31 + ch;
        return Color.Parse(palette[Math.Abs(h % palette.Length)]);
    }

    private Control Tile(Link link, bool removable)
    {
        var c = TileColor(Host(link.Url));
        var icon = new Image { Width = 34, Height = 34, HorizontalAlignment = HorizontalAlignment.Center };
        if (!_private) _ = SetIconAsync(icon, link.Url);
        var body = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        body.Children.Add(new Border
        {
            Width = 50, Height = 50, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Child = icon,
        });
        var title = new TextBlock { Text = link.Title, FontSize = 15, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 8, 10) };
        Grid.SetRow(title, 1); body.Children.Add(title);

        var tile = new Border
        {
            Width = 176, Height = 108, Margin = new Thickness(10), CornerRadius = new CornerRadius(8), Cursor = new Cursor(StandardCursorType.Hand),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(c, 0), new GradientStop(AccentTheme.Mix(c, Colors.Black, 0.35), 1) },
            },
            BorderThickness = new Thickness(1), BorderBrush = Brushes.Transparent, Child = body,
            RenderTransform = new TranslateTransform(),
        };
        ToolTip.SetTip(tile, link.Url);
        tile.PointerEntered += (_, _) => { tile.BorderBrush = (IBrush?)Application.Current!.FindResource("Accent"); ((TranslateTransform)tile.RenderTransform!).Y = -2; };
        tile.PointerExited += (_, _) => { tile.BorderBrush = Brushes.Transparent; ((TranslateTransform)tile.RenderTransform!).Y = 0; };
        tile.PointerReleased += (_, e) =>
        {
            if (e.InitialPressMouseButton == MouseButton.Left) Navigate?.Invoke(link.Url, e.KeyModifiers.HasFlag(KeyModifiers.Control));
            else if (e.InitialPressMouseButton == MouseButton.Middle) Navigate?.Invoke(link.Url, true);
        };

        var menu = new ContextMenu();
        menu.Items.Add(Item("Open in new tab", () => Navigate?.Invoke(link.Url, true)));
        if (removable) menu.Items.Add(Item("Remove from Speed Dial", () => { Store.Data.SpeedDial.Remove(link); Store.Save(); Refresh(); }));
        else menu.Items.Add(Item("Add to Speed Dial", () => { Store.Data.SpeedDial.Add(link); Store.Save(); Refresh(); }));
        tile.ContextMenu = menu;
        return tile;
    }

    private static MenuItem Item(string header, Action a) { var m = new MenuItem { Header = header }; m.Click += (_, _) => a(); return m; }

    private static async Task SetIconAsync(Image img, string url) => img.Source = await Favicons.GetAsync(url);

    private Control AddTile()
    {
        var title = new TextBox { Watermark = "Title", Margin = new Thickness(0, 0, 0, 6) };
        var url = new TextBox { Watermark = "https://example.com" };
        var add = new Button { Content = "Add to Speed Dial", Classes = { "accentFlat" }, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
        var flyout = new Flyout { Content = new StackPanel { Width = 260, Children = { new TextBlock { Text = "New Speed Dial", FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 0, 10) }, title, url, add } } };
        add.Click += (_, _) =>
        {
            string u = Search.Normalize(url.Text ?? "", Search.Template);
            if (!Uri.TryCreate(u, UriKind.Absolute, out var parsed) || (parsed.Scheme != "http" && parsed.Scheme != "https")) { url.Text = ""; url.Watermark = "Enter a web address"; return; }
            Store.Data.SpeedDial.Add(new Link { Title = string.IsNullOrWhiteSpace(title.Text) ? parsed.Host.Replace("www.", "") : title.Text!.Trim(), Url = u });
            Store.Save();
            title.Text = url.Text = "";
            flyout.Hide();
            Refresh();
        };
        var tile = new Border
        {
            Width = 176, Height = 108, Margin = new Thickness(10), CornerRadius = new CornerRadius(8), Cursor = new Cursor(StandardCursorType.Hand),
            Background = new SolidColorBrush(Color.FromArgb(0x40, 0x24, 0x24, 0x2E)), BorderBrush = Brush("#2B2B2B"), BorderThickness = new Thickness(1),
            Child = new SvgIcon { Source = BrowserWindow.Svg("IconPlus"), Width = 28, Height = 28, Foreground = Brush("#CCCCCC") },
        };
        ToolTip.SetTip(tile, "Add a site");
        FlyoutBase.SetAttachedFlyout(tile, flyout);
        tile.PointerReleased += (_, _) => FlyoutBase.ShowAttachedFlyout(tile);
        return tile;
    }
}
