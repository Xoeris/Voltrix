using Avalonia;
using Avalonia.Media;

namespace VoltDsk;

internal static class ChamferGeometry
{
    public static Geometry CreateTopCorners(Rect bounds, double requestedCut)
    {
        var cut = Math.Clamp(requestedCut, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(bounds.Left, bounds.Top + cut), true);
        context.LineTo(new Point(bounds.Left + cut, bounds.Top));
        context.LineTo(new Point(bounds.Right - cut, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Top + cut));
        context.LineTo(new Point(bounds.Right, bounds.Bottom));
        context.LineTo(new Point(bounds.Left, bounds.Bottom));
        context.EndFigure(true);
        return geometry;
    }

    public static Geometry CreateBottomCorners(Rect bounds, double requestedCut)
    {
        var cut = Math.Clamp(requestedCut, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(bounds.Left, bounds.Top), true);
        context.LineTo(new Point(bounds.Right, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Bottom - cut));
        context.LineTo(new Point(bounds.Right - cut, bounds.Bottom));
        context.LineTo(new Point(bounds.Left + cut, bounds.Bottom));
        context.LineTo(new Point(bounds.Left, bounds.Bottom - cut));
        context.EndFigure(true);
        return geometry;
    }

    public static Geometry CreateTopLeft(Rect bounds, double requestedCut, double inset = 0)
    {
        var left = Math.Clamp(inset, 0, bounds.Width / 2);
        var cut = Math.Clamp(requestedCut, 0, Math.Min(bounds.Width - left, bounds.Height));
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(bounds.Left + left, bounds.Top + cut), true);
        context.LineTo(new Point(bounds.Left + left + cut, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Bottom));
        context.LineTo(new Point(bounds.Left + left, bounds.Bottom));
        context.EndFigure(true);
        return geometry;
    }

    public static Geometry Create(Rect bounds, double requestedCut)
    {
        var cut = Math.Clamp(requestedCut, 0, Math.Min(bounds.Width, bounds.Height) / 2);
        var geometry = new StreamGeometry();
        using var context = geometry.Open();
        context.BeginFigure(new Point(bounds.Left, bounds.Top + cut), true);
        context.LineTo(new Point(bounds.Left + cut, bounds.Top));
        context.LineTo(new Point(bounds.Right - cut, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Top));
        context.LineTo(new Point(bounds.Right, bounds.Bottom - cut));
        context.LineTo(new Point(bounds.Right - cut, bounds.Bottom));
        context.LineTo(new Point(bounds.Left, bounds.Bottom));
        context.EndFigure(true);
        return geometry;
    }
}
