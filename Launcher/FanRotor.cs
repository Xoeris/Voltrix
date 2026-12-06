using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VoltDsk;

/// <summary>Small DPI-aware cooling fan drawing used in the Sidebar fan panel.</summary>
internal sealed class FanRotor : Control
{
    private double _angle;

    public double Angle
    {
        get => _angle;
        set
        {
            _angle = value % 360;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(76, 76);

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        var size = Math.Min(bounds.Width, bounds.Height);
        if (size <= 0) return;
        var scale = size / 76;
        var center = new Point(bounds.Width / 2, bounds.Height / 2);
        var radius = 34 * scale;
        var gold = Voltrix.Shared.AccentTheme.Solid();
        var dim = Voltrix.Shared.AccentTheme.Solid(0x3D);
        context.DrawEllipse(null, new Pen(dim, 1.2 * scale), center, radius, radius);

        // Four swept blades, rotated as one rotor. Their shape is drawn in
        // logical units so Avalonia applies the current output DPI uniformly.
        var blade = new[]
        {
            new Point(-3, -5), new Point(-8, -17), new Point(-10, -27),
            new Point(-6, -32), new Point(0, -29), new Point(4, -20), new Point(4, -7)
        };
        for (var index = 0; index < 4; index++)
        {
            var angle = (_angle + index * 90) * Math.PI / 180;
            var points = blade.Select(point =>
            {
                var x = point.X * scale;
                var y = point.Y * scale;
                return new Point(center.X + x * Math.Cos(angle) - y * Math.Sin(angle),
                    center.Y + x * Math.Sin(angle) + y * Math.Cos(angle));
            }).ToArray();
            context.DrawGeometry(dim, new Pen(gold, 0.8 * scale), Polygon(points));
        }

        context.DrawEllipse(new SolidColorBrush(Color.Parse("#231F28")), new Pen(gold, 1.4 * scale), center,
            6.1 * scale, 6.1 * scale);
        context.DrawEllipse(gold, null, center, 2.1 * scale, 2.1 * scale);
    }

    private static Geometry Polygon(Point[] points)
    {
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        path.BeginFigure(points[0], true);
        foreach (var point in points.Skip(1)) path.LineTo(point);
        path.EndFigure(true);
        return geometry;
    }
}
