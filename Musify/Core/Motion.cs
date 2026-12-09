using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Musify;

/// <summary>
/// Voltrix Compositor motion system (Compositor/src/shell/ssd.rs), ported 1:1:
/// same spring maths, damping ratios, durations and easing curves.
/// </summary>
public static class Motion
{
    public const int GrowMs = 700, ShrinkMs = 440, TerminateMs = 260, ResizeMs = 360;
    public const double OpenDamping = 0.76, ResizeDamping = 0.82, Squeeze = 0.03, SpringSpan = 1.45;

    /// <summary>Underdamped spring 0..1 over raw 0..1 with its decay envelope. Exactly 1 at the end.</summary>
    public static (double T, double Decay) Spring(double raw, double damping)
    {
        if (raw >= 1.0) return (1.0, 0.0);
        double omega = Math.Tau;
        double time = Math.Max(0.0, raw) * SpringSpan;
        double root = Math.Sqrt(1.0 - damping * damping);
        double decay = Math.Exp(-damping * omega * time);
        double phase = omega * root * time;
        return (1.0 - decay * (Math.Cos(phase) + damping / root * Math.Sin(phase)), decay);
    }

    public static double EaseOutCubic(double x) { x = Math.Clamp(x, 0, 1); return 1 - Math.Pow(1 - x, 3); }
    public static double EaseInOutQuint(double t) => t < 0.5 ? 16 * Math.Pow(t, 5) : 1 - Math.Pow(-2 * t + 2, 5) / 2;
    public static double Smooth(double x) { x = Math.Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    public static double ZoomEase(double raw) { double u = raw - 1, s = 0.45; return 1 + (s + 1) * u * u * u + s * u * u; }

    /// <summary>Frame-driven animation: calls <paramref name="step"/> with raw progress 0..1, then 1 exactly once.</summary>
    public static void Run(Visual host, int durationMs, Action<double> step, Action? done = null)
    {
        var top = TopLevel.GetTopLevel(host);
        long start = Stopwatch.GetTimestamp();
        void Frame(TimeSpan _)
        {
            double raw = Math.Clamp((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency / durationMs, 0, 1);
            step(raw);
            if (raw < 1) top?.RequestAnimationFrame(Frame); else done?.Invoke();
        }
        if (top == null) { step(1); done?.Invoke(); return; }
        step(0);
        top.RequestAnimationFrame(Frame);
    }

    /// <summary>Window-style open: rises from slightly smaller and below, springs, overshoots and settles.</summary>
    public static void Open(Control c, Action? done = null)
    {
        var scale = new ScaleTransform(); var move = new TranslateTransform();
        c.RenderTransformOrigin = RelativePoint.Center;
        c.RenderTransform = new TransformGroup { Children = { scale, move } };
        Run(c, GrowMs, raw =>
        {
            var (t, decay) = Spring(raw, OpenDamping);
            double s = 0.86 + 0.14 * t;
            scale.ScaleX = scale.ScaleY = s;
            move.Y = 26 * (1 - t);
            c.Opacity = raw >= 1 ? 1 : EaseOutCubic(raw * SpringSpan / 0.42);
        }, () => { c.RenderTransform = null; c.Opacity = 1; done?.Invoke(); });
    }

    /// <summary>Minimize/close: ease in and out with a fade, back towards the rise position.</summary>
    public static void Close(Control c, Action done)
    {
        var scale = new ScaleTransform(); var move = new TranslateTransform();
        c.RenderTransformOrigin = RelativePoint.Center;
        c.RenderTransform = new TransformGroup { Children = { scale, move } };
        Run(c, ShrinkMs, raw =>
        {
            double t = EaseInOutQuint(raw);
            scale.ScaleX = scale.ScaleY = 1 - 0.14 * t;
            move.Y = 26 * t;
            c.Opacity = Math.Clamp(1 - raw * raw, 0, 1);
        }, () => { c.RenderTransform = null; c.Opacity = 1; done(); });
    }

    // ── Morph from / to a source control (Compositor "between": centre to centre, with a squeeze) ──────────────────────

    private static (double cx, double cy, double w, double h)? CentreIn(Control c, Visual root)
    {
        var tl = c.TranslatePoint(new Point(0, 0), root);
        if (tl == null || c.Bounds.Width <= 0 || c.Bounds.Height <= 0) return null;
        return (tl.Value.X + c.Bounds.Width / 2, tl.Value.Y + c.Bounds.Height / 2, c.Bounds.Width, c.Bounds.Height);
    }

    private static void ApplyBetween(Control target, ScaleTransform scale, TranslateTransform move,
        (double cx, double cy, double w, double h) from, (double cx, double cy, double w, double h) to, double t, double squeeze)
    {
        double sx = Math.Max(0.06, from.w / to.w), sy = Math.Max(0.06, from.h / to.h);
        double w = (sx + (1 - sx) * t), h = (sy + (1 - sy) * t);
        if (Math.Abs(to.cx - from.cx) >= Math.Abs(to.cy - from.cy)) { w *= 1 + squeeze; h *= 1 - squeeze * 0.65; }
        else { h *= 1 + squeeze; w *= 1 - squeeze * 0.65; }
        scale.ScaleX = Math.Max(0.01, w); scale.ScaleY = Math.Max(0.01, h);
        move.X = (from.cx - to.cx) * (1 - t);
        move.Y = (from.cy - to.cy) * (1 - t);
    }

    /// <summary>Morph <paramref name="target"/> out of <paramref name="source"/> (open and restore: spring, overshoot, settle).</summary>
    public static void MorphFrom(Control? source, Control target, Visual root, Action? done = null)
    {
        if (!target.IsVisible) target.IsVisible = true;
        var from = source == null ? null : CentreIn(source, root);
        if (from == null) { Open(target, done); return; }
        var scale = new ScaleTransform(); var move = new TranslateTransform();
        target.RenderTransformOrigin = RelativePoint.Center;
        target.RenderTransform = new TransformGroup { Children = { scale, move } };
        // Layout may not have run for a just-shown target; measure it where it will rest.
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            var to = CentreIn(target, root);
            if (to == null) { target.RenderTransform = null; done?.Invoke(); return; }
            Run(target, GrowMs, raw =>
            {
                var (t, decay) = Spring(raw, OpenDamping);
                double squeeze = Squeeze * Math.Sin(Math.Min(raw * SpringSpan / 0.75, 1.0) * Math.PI) * decay;
                ApplyBetween(target, scale, move, from.Value, to.Value, t, raw >= 1 ? 0 : squeeze);
                target.Opacity = raw >= 1 ? 1 : EaseOutCubic(raw * SpringSpan / 0.42);
            }, () => { target.RenderTransform = null; target.Opacity = 1; done?.Invoke(); });
        }, Avalonia.Threading.DispatcherPriority.Loaded);
        target.Opacity = 0;
    }

    /// <summary>Morph <paramref name="target"/> back into <paramref name="source"/> (minimize and close: ease in and out).</summary>
    public static void MorphTo(Control target, Control? source, Visual root, Action done)
    {
        var to = source == null ? null : CentreIn(source, root);
        var from = CentreIn(target, root);
        if (to == null || from == null) { Close(target, done); return; }
        var scale = new ScaleTransform(); var move = new TranslateTransform();
        target.RenderTransformOrigin = RelativePoint.Center;
        target.RenderTransform = new TransformGroup { Children = { scale, move } };
        Run(target, ShrinkMs, raw =>
        {
            double t = EaseInOutQuint(raw);
            double squeeze = -Squeeze * 0.65 * Math.Sin(raw * Math.PI);
            // Interpolate the target's rest rect towards the source rect (inverse of MorphFrom).
            ApplyBetween(target, scale, move, to.Value, from.Value, 1 - t, squeeze);
            target.Opacity = Math.Clamp(1 - raw * raw, 0, 1);
        }, () => { target.RenderTransform = null; target.Opacity = 1; done(); });
    }
}
