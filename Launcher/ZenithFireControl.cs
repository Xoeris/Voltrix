using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace VoltDsk;

/// <summary>
/// High-FPS animated glowing aura and realistic multi-layered volumetric fire + rising embers effect
/// rendered behind and around the sidebar Zenith (Maximum Overclock) button.
/// </summary>
public sealed class ZenithFireControl : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<ZenithFireControl, bool>(nameof(IsActive));

    public static readonly StyledProperty<bool> IsHoveredProperty =
        AvaloniaProperty.Register<ZenithFireControl, bool>(nameof(IsHovered));

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public bool IsHovered
    {
        get => GetValue(IsHoveredProperty);
        set => SetValue(IsHoveredProperty, value);
    }

    private struct Ember
    {
        public double X;       // normalized -0.5..0.5
        public double Y;       // normalized 0..1 (0 = bottom, 1 = top)
        public double Vx;
        public double Vy;
        public double Life;    // 0..1
        public double MaxLife;
        public double Size;
        public double Phase;
    }

    private const int EmberCount = 26;

    private readonly Ember[] _embers = new Ember[EmberCount];
    private readonly Random _rng = new(4242);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _loopGeneration;
    private double _lastSeconds;
    private double _time;
    private double _heat = 0.0; // smooth 0..1 intensity (off -> full roaring Zenith fire when active)

    private static readonly (Color Color, double Scale, double Phase)[] FlameLayers =
    {
        (Color.Parse("#E5280C"), 1.00, 0.0),
        (Color.Parse("#FF6A0E"), 0.80, 1.3),
        (Color.Parse("#FFB21C"), 0.60, 2.9),
        (Color.Parse("#FFE98A"), 0.40, 4.4),
    };

    // Tongues: centre (-1..1), half-width, height, organic sway speed (rad/s).
    private static readonly (double U, double Width, double Height, double Speed)[] Tongues =
    {
        (-0.72, 0.34, 0.60, 1.85),
        (-0.34, 0.40, 0.84, 1.45),
        ( 0.08, 0.46, 1.00, 1.20),
        ( 0.46, 0.38, 0.78, 1.60),
        ( 0.76, 0.30, 0.54, 2.05),
    };

    /// <summary>Round-bottomed flame whose upper edge is a set of independently swaying, pointed tongues.</summary>
    private static StreamGeometry BuildFlame(double cx, double baseY, double halfW, double height, double t, double phase)
    {
        const int Steps = 64;
        var geometry = new StreamGeometry();
        using var gc = geometry.Open();
        gc.BeginFigure(new Point(cx - halfW, baseY - height * 0.22), isFilled: true);
        for (var i = 1; i <= Steps; i++)
        {
            var u = -1.0 + 2.0 * i / Steps;
            var edge = Math.Sqrt(Math.Max(0, 1 - u * u)); // 0 at both sides, 1 in the middle
            var top = 0.34 * edge;
            foreach (var tongue in Tongues)
            {
                var a = t * tongue.Speed + phase + tongue.U * 5.0;
                var d = 1 - Math.Abs(u - tongue.U - 0.09 * Math.Sin(a)) / tongue.Width;
                if (d <= 0) continue;
                var reach = tongue.Height * (0.85 + 0.11 * Math.Sin(a * 1.4) + 0.05 * Math.Sin(a * 2.1));
                top = Math.Max(top, 0.30 * edge + (reach - 0.30 * edge) * Math.Pow(d, 1.7));
            }
            var y = 0.22 + top * 0.78;
            // The higher the point, the more it bends: a wave travelling up gives the S-shaped lick.
            var bend = y * y * halfW * (0.14 * Math.Sin(t * 2.1 - y * 3.8 + phase) + 0.05 * Math.Sin(t * 3.5 - y * 6.2));
            gc.LineTo(new Point(cx + u * halfW + bend, baseY - height * y));
        }
        gc.CubicBezierTo(
            new Point(cx + halfW * 0.98, baseY + height * 0.03),
            new Point(cx - halfW * 0.98, baseY + height * 0.03),
            new Point(cx - halfW, baseY - height * 0.22));
        gc.EndFigure(isClosed: true);
        return geometry;
    }

    public ZenithFireControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = false;
        for (var i = 0; i < EmberCount; i++)
            RespawnEmber(ref _embers[i], randomProgress: true);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        var gen = ++_loopGeneration;
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        RequestNextFrame(gen);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != IsActiveProperty) return;
        var gen = ++_loopGeneration;     // restart the loop; any older one ends
        _lastSeconds = _clock.Elapsed.TotalSeconds;
        RequestNextFrame(gen);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _loopGeneration++;
        base.OnDetachedFromVisualTree(e);
    }

    private void RequestNextFrame(int generation)
    {
        if (generation != _loopGeneration) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        topLevel.RequestAnimationFrame(_ => OnAnimationFrame(generation));
    }

    private void OnAnimationFrame(int generation)
    {
        if (generation != _loopGeneration) return;

        var now = _clock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _lastSeconds, 0.0, 0.05);
        _lastSeconds = now;
        _time += dt;

        var prevHeat = _heat;
        var targetHeat = IsActive ? 1.0 : 0.0;
        var rate = targetHeat > _heat ? 3.8 : 3.2;
        _heat += (targetHeat - _heat) * Math.Min(1.0, dt * rate);
        if (!IsActive && _heat < 0.005)
            _heat = 0.0;

        if (_heat > 0.0)
        {
            var speedScale = 0.55 + _heat * 0.65;
            for (var i = 0; i < EmberCount; i++)
            {
                ref var em = ref _embers[i];
                em.Life += dt * speedScale;
                if (em.Life >= em.MaxLife)
                {
                    RespawnEmber(ref em, randomProgress: false);
                    continue;
                }
                var curl = Math.Sin(_time * 1.9 + em.Phase + em.Y * 3.2) * 0.14;
                em.X += (em.Vx + curl) * dt;
                em.Y += em.Vy * dt * speedScale;
            }
        }

        if (IsEffectivelyVisible && (_heat > 0.0 || prevHeat > 0.0))
            InvalidateVisual();

        // Stop once the fire is out: asking for frames while idle redraws the sidebar at every screen refresh.
        if (IsActive || _heat > 0.0) RequestNextFrame(generation);
    }

    private void RespawnEmber(ref Ember em, bool randomProgress)
    {
        em.X = (_rng.NextDouble() - 0.5) * 0.80;
        em.Y = -0.08 + _rng.NextDouble() * 0.22;
        em.Vx = (_rng.NextDouble() - 0.5) * 0.10;
        em.Vy = 0.22 + _rng.NextDouble() * 0.34;
        em.MaxLife = 1.25 + _rng.NextDouble() * 1.35;
        em.Life = randomProgress ? _rng.NextDouble() * em.MaxLife : 0;
        em.Size = 0.5 + _rng.NextDouble() * 1.0;
        em.Phase = _rng.NextDouble() * Math.PI * 2.0;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        var cx = w * 0.5;
        var cy = h * 0.5;
        var heat = Math.Clamp(_heat, 0.0, 1.0);
        if (heat <= 0.005) return;
        var pulse = 0.91 + 0.07 * Math.Sin(_time * (IsActive ? 2.8 : 1.6))
                         + 0.025 * Math.Sin(_time * 4.5);

        // 1. Wide atmospheric glowing heat aura behind the Zenith button.
        var auraRadius = Math.Max(w, h) * (0.72 + heat * 0.42) * pulse;
        var auraCenter = new Point(cx, cy + h * 0.06);
        var auraBrush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb((byte)(175 * heat * pulse), 255, 224, 110), 0.0),
                new GradientStop(Color.FromArgb((byte)(150 * heat), 255, 112, 20), 0.38),
                new GradientStop(Color.FromArgb((byte)(85 * heat), 220, 28, 16), 0.68),
                new GradientStop(Color.FromArgb(0, 180, 10, 0), 1.0),
            }
        };
        context.DrawEllipse(auraBrush, null, auraCenter, auraRadius, auraRadius);

        // 2. Layered flame silhouettes in the same palette as the Zenith icon frames (red -> pale core).
        var baseLine = h * 0.96;
        var alpha01 = Math.Clamp(heat * 0.85, 0.0, 0.85); // translucent so the icon in front stays readable
        for (var layer = 0; layer < FlameLayers.Length; layer++)
        {
            var (color, scale, phase) = FlameLayers[layer];
            var flame = BuildFlame(cx, baseLine, w * (0.34 + heat * 0.26) * scale,
                h * (0.62 + heat * 0.78) * scale, _time * (0.65 + heat * 0.35), phase);
            var brush = new SolidColorBrush(Color.FromArgb((byte)(255 * alpha01), color.R, color.G, color.B));
            context.DrawGeometry(brush, null, flame);
        }

        // 3. Rising glowing sparks & embers drifting upward into the sidebar above the button.
        var activeEmbers = (int)Math.Round(EmberCount * heat);
        for (var i = 0; i < activeEmbers; i++)
        {
            var em = _embers[i];
            var progress = Math.Clamp(em.Life / em.MaxLife, 0.0, 1.0);
            var fade = progress < 0.15
                ? progress / 0.15
                : Math.Pow(1.0 - (progress - 0.15) / 0.85, 1.35);

            var ex = cx + em.X * w * (0.95 + heat * 0.25);
            var ey = baseLine - em.Y * h * (0.95 + heat * 0.72);
            var r = em.Size * (1.0 - progress * 0.55) * (0.72 + heat * 0.45);
            if (r <= 0.2 || fade <= 0.02) continue;

            // Color cools from incandescent white-gold -> bright orange -> deep ember crimson as it rises.
            byte cr = 255;
            byte cg = (byte)Math.Clamp(248 - progress * 175, 45, 255);
            byte cb = (byte)Math.Clamp(190 - progress * 190, 0, 200);
            var alpha = (byte)Math.Clamp(255 * fade * heat, 0, 255);

            // Soft ember halo
            var haloBrush = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.42), cr, cg, cb));
            context.DrawEllipse(haloBrush, null, new Point(ex, ey), r * 1.7, r * 1.7);

            // Bright hot spark core
            var coreBrush = new SolidColorBrush(Color.FromArgb(alpha, 255, (byte)Math.Min(255, cg + 40), (byte)Math.Min(255, cb + 50)));
            context.DrawEllipse(coreBrush, null, new Point(ex, ey), r, r);
        }

        // 4. Inner incandescent ring glow when Zenith Maximum Overclock is active.
        if (heat > 0.35)
        {
            var ringAlpha = (byte)Math.Clamp((heat - 0.35) / 0.65 * 185 * pulse, 0, 220);
            var ringPen = new Pen(new SolidColorBrush(Color.FromArgb(ringAlpha, 255, 168, 42)), 1.6);
            context.DrawRectangle(null, ringPen, new Rect(1, 1, w - 2, h - 2), 4, 4);
        }
    }
}
