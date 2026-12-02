using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Aurevia.Services;

namespace Aurevia.Views;

/// <summary>Opera GX "Snapshot": the captured page with a drag-to-select region, then copy, save as PNG, or pin to a Pinboard.</summary>
public sealed class SnapshotWindow : Window
{
    private readonly WriteableBitmap _shot;
    private readonly Canvas _overlay = new() { Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Cross) };
    private readonly Rectangle _top = Dim(), _bottom = Dim(), _left = Dim(), _right = Dim();
    private readonly Rectangle _frame = new() { StrokeThickness = 1.5, IsHitTestVisible = false };
    private readonly TextBlock _info = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#9DA1A6")) };
    private Point? _start;
    private Rect _sel;   // in view coordinates; empty = whole image

    private static Rectangle Dim() => new() { Fill = new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), IsHitTestVisible = false };

    public SnapshotWindow(WriteableBitmap shot, Action<WriteableBitmap> pin)
    {
        _shot = shot;
        Title = "Snapshot";
        Topmost = true;
        Background = new SolidColorBrush(Color.Parse("#141418"));
        _frame.Bind(Shape.StrokeProperty, _frame.GetResourceObservable("Accent"));
        foreach (var r in new[] { _top, _bottom, _left, _right }) _overlay.Children.Add(r);
        _overlay.Children.Add(_frame);

        Button Btn(string text, Action a, bool accent = false)
        {
            var b = new Button { Content = text, Classes = { accent ? "accentFlat" : "inactive" }, Margin = new Thickness(6, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            b.Click += (_, _) => a();
            return b;
        }
        var bar = new DockPanel { Margin = new Thickness(12, 8) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Btn("Whole area", () => { _sel = default; Redraw(); }),
                Btn("Pin to Pinboard", () => { pin(Result()); Close(); }),
                Btn("Save...", async () => await SaveAsync()),
                Btn("Copy", async () => await CopyAsync(), accent: true),
                Btn("Cancel", Close),
            },
        };
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(_info);

        var image = new Image { Source = shot, Stretch = Stretch.Fill };
        var stage = new Panel { Children = { image, _overlay } };
        var root = new DockPanel();
        var barHost = new Border { Child = bar, Background = new SolidColorBrush(Color.Parse("#181818")), BorderBrush = new SolidColorBrush(Color.Parse("#2B2B2B")), BorderThickness = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(barHost, Dock.Bottom);
        root.Children.Add(barHost);
        root.Children.Add(stage);
        Content = root;

        _overlay.PointerPressed += (_, e) => { _start = e.GetPosition(_overlay); e.Pointer.Capture(_overlay); };
        _overlay.PointerMoved += (_, e) =>
        {
            if (_start is not { } s) return;
            var p = e.GetPosition(_overlay);
            _sel = new Rect(Math.Min(s.X, p.X), Math.Min(s.Y, p.Y), Math.Abs(p.X - s.X), Math.Abs(p.Y - s.Y)).Intersect(new Rect(_overlay.Bounds.Size));
            Redraw();
        };
        _overlay.PointerReleased += (_, e) => { _start = null; e.Pointer.Capture(null); if (_sel.Width < 4 || _sel.Height < 4) { _sel = default; Redraw(); } };
        _overlay.SizeChanged += (_, _) => Redraw();
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            else if (e.Key == Key.Enter || (e.Key == Key.C && e.KeyModifiers.HasFlag(KeyModifiers.Control))) await CopyAsync();
        };
    }

    private void Redraw()
    {
        double w = _overlay.Bounds.Width, h = _overlay.Bounds.Height;
        var s = _sel.Width > 0 ? _sel : new Rect(0, 0, w, h);
        void Put(Rectangle r, double x, double y, double rw, double rh) { Canvas.SetLeft(r, x); Canvas.SetTop(r, y); r.Width = Math.Max(0, rw); r.Height = Math.Max(0, rh); }
        Put(_top, 0, 0, w, s.Top);
        Put(_bottom, 0, s.Bottom, w, h - s.Bottom);
        Put(_left, 0, s.Top, s.Left, s.Height);
        Put(_right, s.Right, s.Top, w - s.Right, s.Height);
        Put(_frame, s.X, s.Y, s.Width, s.Height);
        var px = ToPixels();
        _info.Text = _sel.Width > 0 ? $"Selection {px.Width} × {px.Height}  ·  drag to change, Enter to copy" : $"Whole area {px.Width} × {px.Height}  ·  drag to select a region";
    }

    /// <summary>The selection in snapshot pixels (the view stretches the image to fill it).</summary>
    private PixelRect ToPixels()
    {
        var full = new PixelRect(_shot.PixelSize);
        if (_sel.Width <= 0 || _overlay.Bounds.Width <= 0) return full;
        double sx = _shot.PixelSize.Width / _overlay.Bounds.Width, sy = _shot.PixelSize.Height / _overlay.Bounds.Height;
        var r = new PixelRect((int)(_sel.X * sx), (int)(_sel.Y * sy), Math.Max(1, (int)(_sel.Width * sx)), Math.Max(1, (int)(_sel.Height * sy)));
        return r.Intersect(full);
    }

    private WriteableBitmap Result() => _sel.Width > 0 ? Snapshot.Crop(_shot, ToPixels()) : _shot;

    private async Task CopyAsync()
    {
        if (Clipboard is { } cb) await cb.SetBitmapAsync(Result());
        Sounds.Play("snapshot");
        Close();
    }

    private async Task SaveAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save snapshot", DefaultExtension = "png", SuggestedFileName = $"Snapshot {DateTime.Now:yyyy-MM-dd HH.mm.ss}.png",
            FileTypeChoices = new[] { new FilePickerFileType("PNG image") { Patterns = new[] { "*.png" } } },
        });
        if (file == null) return;
        await using (var s = await file.OpenWriteAsync()) Result().Save(s);
        Sounds.Play("snapshot");
        Close();
    }
}
