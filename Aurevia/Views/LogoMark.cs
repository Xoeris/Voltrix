using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Path = Avalonia.Controls.Shapes.Path;

namespace Aurevia.Views;

/// <summary>
/// The Aurevia mark drawn as vectors: a globe with a tilted orbit passing behind and in front of it, and a spark on the orbit —
/// the same geometry as the app icon (Assets/aurevia.svg, 256-unit canvas). Strokes follow the accent colour unless tinted,
/// and are thickened at small sizes so the globe still reads at 14–20 px.
/// </summary>
public sealed class LogoMark : Viewbox
{
    private readonly List<Shape> _ink = new();
    private readonly Ellipse _glow;

    /// <param name="size">Rendered size in px (square).</param>
    /// <param name="followAccent">False when the owner tints it (e.g. the Settings nav hover/selected colours).</param>
    public LogoMark(double size, bool followAccent = true)
    {
        Width = Height = size;
        Stretch = Stretch.Uniform;
        double k = Math.Max(1, 68.0 / size);   // the main ring stays at least ~1.6 px wide
        bool detailed = size >= 24;            // latitude lines only where there is room for them
        var plate = new SolidColorBrush(Color.Parse("#141418"));

        var canvas = new Canvas { Width = 256, Height = 256 };
        Shape Ink(Shape s, double thickness, double opacity = 1)
        {
            s.StrokeThickness = thickness * k; s.StrokeLineCap = PenLineCap.Round; s.Opacity = opacity;
            _ink.Add(s);
            canvas.Children.Add(s);
            return s;
        }
        // orbit, back half (behind the globe)
        Ink(new Path { Data = Geometry.Parse("M36.7,153.67 A96,28 -18 0 1 219.3,94.33") }, 5, 0.45);
        // globe: plate hides the back orbit, then ring, meridian, equator, latitudes
        var globe = new Ellipse { Width = 124, Height = 124, Fill = plate };
        Canvas.SetLeft(globe, 66); Canvas.SetTop(globe, 62);
        Ink(globe, 6);
        var meridian = new Ellipse { Width = 54, Height = 124 };
        Canvas.SetLeft(meridian, 101); Canvas.SetTop(meridian, 62);
        Ink(meridian, 4.5);
        Ink(new Line { StartPoint = new Point(66, 124), EndPoint = new Point(190, 124) }, 4.5);
        if (detailed)
        {
            Ink(new Line { StartPoint = new Point(73.7, 94), EndPoint = new Point(182.3, 94) }, 3.5, 0.55);
            Ink(new Line { StartPoint = new Point(73.7, 154), EndPoint = new Point(182.3, 154) }, 3.5, 0.55);
        }
        // orbit, front half: a plate-coloured underlay cuts it cleanly across the globe
        canvas.Children.Add(new Path { Data = Geometry.Parse("M36.7,153.67 A96,28 -18 0 0 219.3,94.33"), Stroke = plate, StrokeThickness = 13 * k, StrokeLineCap = PenLineCap.Round });
        Ink(new Path { Data = Geometry.Parse("M36.7,153.67 A96,28 -18 0 0 219.3,94.33") }, 5);
        // spark riding the orbit
        _glow = new Ellipse { Width = 34 * Math.Min(k, 1.6), Height = 34 * Math.Min(k, 1.6) };
        Canvas.SetLeft(_glow, 181.1 - _glow.Width / 2); Canvas.SetTop(_glow, 132.2 - _glow.Height / 2);
        canvas.Children.Add(_glow);
        double core = 13 * Math.Min(k, 2);
        var spark = new Ellipse { Width = core, Height = core, Fill = new SolidColorBrush(Color.Parse("#FFF6DC")) };
        Canvas.SetLeft(spark, 181.1 - core / 2); Canvas.SetTop(spark, 132.2 - core / 2);
        canvas.Children.Add(spark);
        // Crop to the drawing (orbit x 36–220, globe y 62–186, plus the stroke) so the mark fills and centres in its box
        // instead of floating small inside the 256-unit square.
        double padX = 2.5 * k + 6, padY = 3 * k + 4;
        double x0 = 36.3 - padX, x1 = 219.7 + padX, y0 = 62 - padY, y1 = 186 + padY;
        Canvas.SetLeft(canvas, -x0); Canvas.SetTop(canvas, -y0);
        Child = new Canvas { Width = x1 - x0, Height = y1 - y0, Children = { canvas } };

        if (followAccent)
        {
            foreach (var s in _ink) s.Bind(Shape.StrokeProperty, s.GetResourceObservable("Accent"));
            Tint(new SolidColorBrush(Services.AccentTheme.Accent), strokes: false);
            Services.AccentTheme.Changed += OnAccent;
            DetachedFromVisualTree += (_, _) => Services.AccentTheme.Changed -= OnAccent;
            AttachedToVisualTree += (_, _) => { Services.AccentTheme.Changed -= OnAccent; Services.AccentTheme.Changed += OnAccent; };
        }
    }

    private void OnAccent() => Tint(new SolidColorBrush(Services.AccentTheme.Accent), strokes: false);

    /// <summary>Colours the mark (strokes and the spark's glow).</summary>
    public void Tint(IBrush brush, bool strokes = true)
    {
        if (strokes) foreach (var s in _ink) s.Stroke = brush;
        var c = brush is ISolidColorBrush sc ? sc.Color : Colors.White;
        _glow.Fill = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Color.FromArgb(0xCC, c.R, c.G, c.B), 0), new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1) },
        };
    }
}
