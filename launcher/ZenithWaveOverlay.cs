using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VoltDsk;

/// <summary>Zenith on/off wave: draws the glowing front and publishes it so the compositor bends the screen beneath.</summary>
internal sealed class ZenithWaveOverlay : Control
{
    private static readonly Color CoreColor = Color.FromRgb(255, 62, 16);
    private static readonly Color BorderColor = Color.FromRgb(255, 138, 42);
    private const double IntroSeconds = 1.6;
    private const double OutroSeconds = 0.90;

    private readonly BlurEffect _waveBlur = new() { Radius = 38 };
    private readonly BlurEffect _borderBlur = new() { Radius = 75 };
    private readonly IBrush _edgeTop = EdgeFadeBrush(CoreColor, true, false), _edgeBottom = EdgeFadeBrush(CoreColor, true, true),
        _edgeLeft = EdgeFadeBrush(CoreColor, false, false), _edgeRight = EdgeFadeBrush(CoreColor, false, true);
    private double _fx, _fy;
    private bool _outward;
    private int _display;
    private int _run;
    private TimeSpan? _start;
    private double _elapsed = double.MaxValue;

    private double Duration => _outward ? IntroSeconds : OutroSeconds;

    public ZenithWaveOverlay() => IsHitTestVisible = false;

    public void Trigger(double normX, double normY, bool outward, int displayIndex)
    {
        if (!double.IsFinite(normX) || !double.IsFinite(normY) || TopLevel.GetTopLevel(this) is not { } top) return;
        _fx = Math.Clamp(normX, 0, 1);
        _fy = Math.Clamp(normY, 0, 1);
        _outward = outward;
        _display = displayIndex;
        _start = null;
        _elapsed = 0;
        var run = ++_run;   // a newer toggle retires the previous frame loop
        top.RequestAnimationFrame(t => Tick(top, run, t));
    }

    private void Tick(TopLevel top, int run, TimeSpan now)
    {
        if (run != _run) return;
        _start ??= now;
        _elapsed = (now - _start.Value).TotalSeconds;
        if (_elapsed < Duration)
        {
            var (front, alpha, _) = Envelope();
            Publish(front, _outward ? -alpha : alpha);
            top.RequestAnimationFrame(t => Tick(top, run, t));
        }
        else Clear();
        InvalidateVisual();
    }

    private (double Front, double Alpha, double P) Envelope()
    {
        var t = Math.Clamp(_elapsed / Duration, 0, 1);
        var p = _outward ? t : 1 - t;   // closing plays the front backwards
        return (Bezier(0.25, 0.1, 0.25, 1.0, p), Math.Clamp(Math.Sin(Math.PI * Math.Pow(p, 0.7)) * 1.2, 0, 1), p);
    }

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (_elapsed >= Duration || w < 80 || h < 80) return;
        var (flood, alpha, p) = Envelope();
        if (alpha < 0.005 || flood < 0.003) return;

        var sx = _fx * w; var sy = _fy * h;
        var r = Math.Sqrt(w * w + h * h) * 1.15 * flood;
        var waveBlur = ctx.PushEffect(_waveBlur, new Rect(0, 0, w, h));
        // A distorted front: the radius wobbles around the circle (several slow harmonics that drift as it travels) and the
        // ring is stroked in a few wide, soft layers, then blurred, so it reads as a molten lens edge rather than a clean circle.
        var max = Math.Max(w, h);
        var width = max * (0.05 + 0.09 * Math.Sin(Math.PI * Math.Clamp(flood, 0, 1)));
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            const int steps = 120;
            for (var i = 0; i <= steps; i++)
            {
                var a = i * 2 * Math.PI / steps;
                var wob = 1 + 0.045 * Math.Sin(3 * a + flood * 7) + 0.03 * Math.Sin(5 * a - flood * 11) + 0.02 * Math.Sin(9 * a + flood * 17);
                var pt = new Point(sx + Math.Cos(a) * r * wob, sy + Math.Sin(a) * r * wob);
                if (i == 0) g.BeginFigure(pt, false); else g.LineTo(pt);
            }
            g.EndFigure(true);
        }
        var soft = new SolidColorBrush(CoreColor);
        using (ctx.PushOpacity(alpha * 0.22)) ctx.DrawGeometry(null, new Pen(soft, width * 2.4), geo);
        using (ctx.PushOpacity(alpha * 0.35)) ctx.DrawGeometry(null, new Pen(soft, width * 1.4), geo);
        using (ctx.PushOpacity(alpha * 0.55)) ctx.DrawGeometry(null, new Pen(soft, width * 0.6), geo);

        // The wave leaves its colour on the screen edges as soft feathered fades, which linger and fade out after the front passes.
        var edge = Math.Clamp(flood * 1.6, 0, 1) * (1 - Math.Clamp((p - 0.55) / 0.45, 0, 1));
        if (edge > 0.01)
        {
            var depth = Math.Clamp(Math.Min(w, h) * 0.12, 56, 190);
            using (ctx.PushOpacity(edge))
            {
                ctx.DrawRectangle(_edgeTop, null, new Rect(0, 0, w, depth));
                ctx.DrawRectangle(_edgeBottom, null, new Rect(0, h - depth, w, depth));
                ctx.DrawRectangle(_edgeLeft, null, new Rect(0, 0, depth, h));
                ctx.DrawRectangle(_edgeRight, null, new Rect(w - depth, 0, depth, h));
            }
        }

        waveBlur.Dispose();   // everything below is drawn sharp, outside the blur

        // A crisp white outer border along the front. Deliberately not smooth: the radius carries fast, small, uneven jitter
        // and the polyline is coarse, so the line looks rough rather than polished.
        var outer = new StreamGeometry();
        using (var g = outer.Open())
        {
            const int steps = 240;
            for (var i = 0; i <= steps; i++)
            {
                var a = i * 2 * Math.PI / steps;
                var wob = 1 + 0.045 * Math.Sin(3 * a + flood * 7) + 0.03 * Math.Sin(5 * a - flood * 11) + 0.02 * Math.Sin(9 * a + flood * 17);
                var rough = 1 + 0.004 * Math.Sin(31 * a + flood * 40) + 0.0025 * Math.Sin(53 * a - flood * 61) + 0.0015 * Math.Sin(89 * a + flood * 97);
                var rr = r * wob * rough + width * 0.5;
                var pt = new Point(sx + Math.Cos(a) * rr, sy + Math.Sin(a) * rr);
                if (i == 0) g.BeginFigure(pt, false); else g.LineTo(pt);
            }
            g.EndFigure(true);
        }
        using (ctx.PushEffect(_borderBlur, new Rect(0, 0, w, h)))
        using (ctx.PushOpacity(alpha * 0.9))
            ctx.DrawGeometry(null, new Pen(new SolidColorBrush(BorderColor), 50, lineJoin: PenLineJoin.Round), outer);
    }

    /// <summary>CSS-style cubic-bezier easing: the curve through (0,0), (x1,y1), (x2,y2), (1,1), solved for y at time x.</summary>
    private static double Bezier(double x1, double y1, double x2, double y2, double x)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        double t = x;
        for (var i = 0; i < 8; i++)   // Newton's method on the x curve; 8 steps is plenty for these smooth curves
        {
            var cx = ((1 - t) * (1 - t) * 3 * t * x1) + ((1 - t) * 3 * t * t * x2) + t * t * t - x;
            var dx = 3 * (1 - t) * (1 - t) * x1 + 6 * (1 - t) * t * (x2 - x1) + 3 * t * t * (1 - x2);
            if (Math.Abs(dx) < 1e-6) break;
            t = Math.Clamp(t - cx / dx, 0, 1);
        }
        return 3 * (1 - t) * (1 - t) * t * y1 + 3 * (1 - t) * t * t * y2 + t * t * t;
    }

    private static IBrush EdgeFadeBrush(Color color, bool vertical, bool reverse)
    {
        var start = vertical ? new RelativePoint(0.5, reverse ? 1 : 0, RelativeUnit.Relative) : new RelativePoint(reverse ? 1 : 0, 0.5, RelativeUnit.Relative);
        var end = vertical ? new RelativePoint(0.5, reverse ? 0 : 1, RelativeUnit.Relative) : new RelativePoint(reverse ? 0 : 1, 0.5, RelativeUnit.Relative);
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(200, color.R, color.G, color.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(110, color.R, color.G, color.B), 0.35));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1));
        return brush.ToImmutable();
    }

    private string? WavePath()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        return string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, $"zenith-wave-{_display}");
    }

    private void Publish(double front, double alpha)
    {
        if (WavePath() is not { } path) return;
        try
        {
            File.WriteAllText(path + ".tmp", string.Create(CultureInfo.InvariantCulture,
                $"{Math.Clamp(front, 0, 1):0.####} {_fx:0.####} {_fy:0.####} {Math.Clamp(alpha, -1, 1):0.####}"));
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Clear()
    {
        if (WavePath() is not { } path) return;
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
