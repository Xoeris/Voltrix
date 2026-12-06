using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Animation;
using Avalonia.Controls.Shapes;
using Avalonia.Threading;
using Voltrix.Shared;
using Avalonia.VisualTree;
using VoltDsk;
using XIME.Animation;

namespace VoltWlc;

/// <summary>
/// Motion design for the Welcomer: staggered page cascades, a shell that morphs between steps, a living background
/// (third orb, drifting particles, per-step parallax) and tactile selection pops. Everything runs on the VSync frame loop.
/// </summary>
public partial class MainWindow
{
    // Page size per wizard step: the glass shell morphs between these as the pages change.
    private static readonly (double W, double H)[] StepShellSizes =
    [
        (920, 656), (944, 664), (904, 640), (884, 648), (868, 604), (928, 664), (904, 640), (812, 588)
    ];

    private static readonly MorphOptions ShellMorphOptions = new()
    {
        OpenResponseSeconds = 0.58,
        OpenDampingRatio = 0.78,
        SqueezeIntensity = 0.03
    };

    private static readonly MorphOptions ShellOpenOptions = new()
    {
        OpenResponseSeconds = 0.74,
        OpenDampingRatio = 0.72,
        SqueezeIntensity = 0.05,
        StartOpacity = 0.0,
        MinScale = 0.1
    };

    private sealed record FxOriginal(double Opacity, ITransform? Transform, RelativePoint Origin, Transitions? Transitions);

    private readonly Dictionary<Control, int> _fxTokens = new();
    private readonly Dictionary<Control, FxOriginal> _fxOriginals = new();
    private int _fxToken;

    // Background life
    private sealed class Particle
    {
        public required Ellipse Shape { get; init; }
        public double X, Y, Speed, Drift, Phase, Size;
    }

    private readonly List<Particle> _particles = [];
    private Ellipse? _auroraOrbC;
    private double _parX, _parY, _parTargetX, _parTargetY;
    private TimeSpan _lastAuroraTime = TimeSpan.Zero;

    private static double EaseOutCubic(double t) { var i = 1 - t; return 1 - i * i * i; }
    private static double EaseOutQuint(double t) { var i = 1 - t; return 1 - i * i * i * i * i; }
    private static double EaseOutBack(double t, double overshoot = 1.9)
    {
        var c3 = overshoot + 1;
        var x = t - 1;
        return 1 + c3 * x * x * x + overshoot * x * x;
    }

    // ------------------------------------------------------------------
    // Staggered entrance for any control
    // ------------------------------------------------------------------
    private void FlowIn(Control target, double delayMs, double fromY = 26, double fromScale = 0.94, double durationMs = 720, double overshoot = 1.6)
    {
        if (!_fxOriginals.TryGetValue(target, out var original))
        {
            original = new FxOriginal(target.Opacity, target.RenderTransform, target.RenderTransformOrigin, target.Transitions);
            _fxOriginals[target] = original;
        }

        var scale = new ScaleTransform(fromScale, fromScale);
        var translate = new TranslateTransform(0, fromY);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);

        target.Transitions = null;
        target.RenderTransformOrigin = RelativePoint.Center;
        target.RenderTransform = group;
        target.Opacity = 0;

        var token = ++_fxToken;
        _fxTokens[target] = token;
        var start = Stopwatch.GetTimestamp();

        void Step(TimeSpan _)
        {
            if (!_fxTokens.TryGetValue(target, out var current) || current != token) return;
            var ms = (Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency - delayMs;
            if (ms < 0)
            {
                RequestAnimationFrame(Step);
                return;
            }

            var t = Math.Clamp(ms / durationMs, 0, 1);
            var s = fromScale + (1 - fromScale) * EaseOutBack(t, overshoot);
            scale.ScaleX = s;
            scale.ScaleY = s;
            translate.Y = fromY * (1 - EaseOutQuint(t));
            target.Opacity = original.Opacity * EaseOutCubic(Math.Min(1, t * 1.35));

            if (t >= 1)
            {
                RestoreFx(target);
                return;
            }
            RequestAnimationFrame(Step);
        }

        RequestAnimationFrame(Step);
    }

    private void RestoreFx(Control target)
    {
        if (!_fxOriginals.TryGetValue(target, out var original)) return;
        target.RenderTransform = original.Transform;
        target.RenderTransformOrigin = original.Origin;
        target.Transitions = original.Transitions;
        target.Opacity = original.Opacity;
        _fxTokens.Remove(target);
    }

    /// <summary>Cascades the page's beats (headings, rows, then each card of a card row) into place one after another.</summary>
    private void StaggerStep(Control step, double baseDelayMs = 0)
    {
        var panel = step switch
        {
            ScrollViewer { Content: Panel p } => p,
            Panel p => p,
            _ => null
        };
        if (panel is null) return;

        var beats = new List<Control>();
        foreach (var child in panel.Children)
        {
            if (child is Panel row && row.Children.Count >= 2 && row.Children.All(c => c is Button or Border or Panel { Children.Count: > 0 }) && IsCardRow(row))
                beats.AddRange(row.Children.OfType<Control>());
            else
                beats.Add(child);
        }

        for (var i = 0; i < beats.Count; i++)
        {
            var beat = beats[i];
            if (!beat.IsVisible) continue;
            if (beat.Classes.Contains("primary-cta") || beat.Classes.Contains("secondary-cta")) continue;
            var delay = baseDelayMs + Math.Min(i * 46.0, 520.0);
            FlowIn(beat, delay, fromY: 24 + Math.Min(i, 6) * 2, fromScale: 0.95);
        }
    }

    private static bool IsCardRow(Panel row) =>
        row is WrapPanel or UniformGrid or StackPanel { Orientation: Avalonia.Layout.Orientation.Horizontal }
        || (row is Grid g && g.ColumnDefinitions.Count >= 2)
        || row.Children.OfType<Button>().Count() >= 2;

    // ------------------------------------------------------------------
    // Selection pop: choice cards, pills and swatches spring when chosen
    // ------------------------------------------------------------------
    private void WireSelectionPop()
    {
        AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button b && (b.Classes.Contains("choice-card") || b.Classes.Contains("pill-chip") || b.Classes.Contains("swatch-dot")))
                PopSelect(b);
        }, Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void PopSelect(Control target)
    {
        var scale = new ScaleTransform(1, 1);
        var original = target.RenderTransform;
        var originalOrigin = target.RenderTransformOrigin;
        target.RenderTransformOrigin = RelativePoint.Center;
        target.RenderTransform = scale;

        var token = ++_fxToken;
        _fxTokens[target] = token;
        var start = Stopwatch.GetTimestamp();
        const double duration = 520;

        void Step(TimeSpan _)
        {
            if (!_fxTokens.TryGetValue(target, out var current) || current != token) return;
            var t = Math.Clamp((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency / duration, 0, 1);
            // dip, overshoot, settle
            var s = 1 + 0.07 * Math.Sin(t * Math.PI * 2.2) * Math.Pow(1 - t, 1.6) - 0.04 * Math.Pow(1 - t, 6);
            scale.ScaleX = s;
            scale.ScaleY = s;
            if (t >= 1)
            {
                target.RenderTransform = original;
                target.RenderTransformOrigin = originalOrigin;
                _fxTokens.Remove(target);
                return;
            }
            RequestAnimationFrame(Step);
        }

        RequestAnimationFrame(Step);
    }

    // ------------------------------------------------------------------
    // Living background: third orb, particles, per-step parallax
    // ------------------------------------------------------------------
    private void BuildLivingBackground()
    {
        _auroraOrbC = new Ellipse
        {
            Width = 460,
            Height = 460,
            IsHitTestVisible = false,
            Fill = new RadialGradientBrush
            {
                GradientStops =
                [
                    new GradientStop(Color.Parse("#2A7C5CFF"), 0),
                    new GradientStop(Color.Parse("#107C5CFF"), 0.5),
                    new GradientStop(Color.Parse("#007C5CFF"), 1)
                ]
            }
        };
        Canvas.SetLeft(_auroraOrbC, 380);
        Canvas.SetTop(_auroraOrbC, 120);
        AuroraCanvas.Children.Insert(0, _auroraOrbC);

        var rng = new Random(7);
        for (var i = 0; i < 34; i++)
        {
            var size = 1.6 + rng.NextDouble() * 3.6;
            var dot = new Ellipse { Width = size, Height = size, IsHitTestVisible = false, Opacity = 0 };
            var p = new Particle
            {
                Shape = dot,
                X = rng.NextDouble(),
                Y = rng.NextDouble(),
                Speed = 5 + rng.NextDouble() * 15,
                Drift = (rng.NextDouble() - 0.5) * 10,
                Phase = rng.NextDouble() * Math.PI * 2,
                Size = size
            };
            _particles.Add(p);
            AuroraCanvas.Children.Add(dot);
        }

        RecolorParticles();
        AccentTheme.Changed += RecolorParticles;
        Closed += (_, _) => AccentTheme.Changed -= RecolorParticles;
    }

    private void RecolorParticles()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var brush = AccentTheme.Solid(255);
            foreach (var p in _particles) p.Shape.Fill = brush;
        });
    }

    private void TickLivingBackground(double t, double dt, double w, double h)
    {
        // Parallax eases toward the current step's offset so the whole scene drifts as pages change.
        var follow = 1 - Math.Pow(0.012, dt);
        _parX += (_parTargetX - _parX) * follow;
        _parY += (_parTargetY - _parY) * follow;

        if (_auroraOrbC is not null)
        {
            Canvas.SetLeft(_auroraOrbC, w * 0.38 + Math.Sin(t * 0.19 + 1.3) * (w * 0.1) + _parX * 1.6);
            Canvas.SetTop(_auroraOrbC, h * 0.2 + Math.Cos(t * 0.24) * (h * 0.1) - _parY * 1.3);
        }

        foreach (var p in _particles)
        {
            p.Y -= p.Speed * dt / Math.Max(h, 1);
            p.X += p.Drift * dt / Math.Max(w, 1);
            if (p.Y < -0.05) { p.Y = 1.05; p.X = Random.Shared.NextDouble(); }
            if (p.X < -0.05) p.X = 1.05;
            if (p.X > 1.05) p.X = -0.05;
            var twinkle = 0.5 + 0.5 * Math.Sin(t * 1.4 + p.Phase);
            var edge = Math.Min(1, Math.Min(p.Y, 1 - p.Y) * 6);
            p.Shape.Opacity = Math.Clamp(twinkle * 0.55 * edge, 0, 0.6);
            Canvas.SetLeft(p.Shape, p.X * w + _parX * (0.4 + p.Size * 0.12));
            Canvas.SetTop(p.Shape, p.Y * h - _parY * (0.3 + p.Size * 0.1));
        }

        SyncChamferStrokes();

        // Hello hero: rings counter-rotate, the glow and logo breathe.
        if (HelloStage.IsVisible)
        {
            HelloRingOuter.RenderTransform = new RotateTransform(t * 14 % 360);
            HelloRingInner.RenderTransform = new RotateTransform(-(t * 22) % 360);
            var breathe = 1 + Math.Sin(t * 1.6) * 0.035;
            HelloGlow.RenderTransform = new ScaleTransform(1 + Math.Sin(t * 1.6) * 0.09, 1 + Math.Sin(t * 1.6) * 0.09);
            HelloGlow.Opacity = 0.75 + Math.Sin(t * 1.6) * 0.25;
            if (!_fxTokens.ContainsKey(HelloLogoCard))
            {
                HelloLogoCard.RenderTransform = new ScaleTransform(breathe, breathe);
            }
        }
    }

    private void SetParallaxForStep(int step)
    {
        _parTargetX = (step - 3) * -46;
        _parTargetY = Math.Sin(step * 1.1) * 38;
    }

    // ------------------------------------------------------------------
    // Hello entrance and the morph into the wizard
    // ------------------------------------------------------------------
    private void PlayHelloIntro()
    {
        FlowIn(HelloLogoStack, 0, fromY: 18, fromScale: 0.35, durationMs: 1100, overshoot: 2.4);
        FlowIn(HelloGreetingText, 260, fromY: 42, fromScale: 0.9, durationMs: 900);
        FlowIn(HelloSubtitleText, 420, fromY: 28, fromScale: 0.97, durationMs: 800);
        if (StartSetupButton.Parent is Control buttonRow) FlowIn(buttonRow, 560, fromY: 34, fromScale: 0.9, durationMs: 860, overshoot: 2.2);
    }

    private void MorphIntoWizard()
    {
        var size = StepShellSizes[0];
        WizardShell.Width = size.W;
        WizardShell.Height = size.H;
        WizardShell.IsVisible = false;
        MorphAnimator.MorphOpen(StartSetupButton, WizardShell, RootGrid, ShellOpenOptions);
        StaggerStep(_steps[0], baseDelayMs: 380);
    }
}

public partial class MainWindow
{
    private readonly Dictionary<string, bool> _appChoices = new();

    private void BuildAppChoices()
    {
        foreach (var (key, name, blurb, _) in WelcomerConfig.BuiltInApps)
        {
            _appChoices[key] = true;
            var title = new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeight.Bold, Foreground = Brushes.White };
            var sub = new TextBlock { Text = blurb, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#A9ACC0")), TextWrapping = TextWrapping.Wrap };
            var state = new TextBlock { Text = "INSTALLED", FontSize = 9.5, FontWeight = FontWeight.Bold, LetterSpacing = 1.6, Tag = "state" };
            state.Bind(TextBlock.ForegroundProperty, state.GetResourceObservable("AccentAFF"));
            var btn = new Button
            {
                Classes = { "choice-card", "selected" },
                Width = 262,
                Margin = new Thickness(0, 0, 12, 12),
                Tag = key,
                Content = new StackPanel { Spacing = 3, Children = { state, title, sub } }
            };
            btn.Click += (_, _) =>
            {
                var on = !_appChoices[key];
                _appChoices[key] = on;
                btn.Classes.Set("selected", on);
                state.Text = on ? "INSTALLED" : "HIDDEN";
                title.Opacity = sub.Opacity = on ? 1 : 0.5;
            };
            BuiltInAppsPanel.Children.Add(btn);
        }
    }

    private void SetAllApps(bool on)
    {
        foreach (var child in BuiltInAppsPanel.Children.OfType<Button>())
        {
            var key = (string)child.Tag!;
            if (_appChoices[key] != on) child.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
    }

    private void AppsSelectAll_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SetAllApps(true);
    private void AppsSelectNone_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => SetAllApps(false);
}

public partial class MainWindow
{
    private static bool WantsChamfer(Control c) =>
        c is Button b && (b.Classes.Contains("choice-card") || b.Classes.Contains("primary-cta") || b.Classes.Contains("secondary-cta") || b.Classes.Contains("pill-chip"));

    private readonly Dictionary<Control, Avalonia.Controls.Shapes.Path> _chamferStrokes = new();

    private void ApplyChamfer(Control c)
    {
        if (GlassPanel.RoundedTheme || c.Bounds.Width < 12 || c.Bounds.Height < 12)
        {
            c.Clip = null;
            if (c is Button rb) rb.ClearValue(Button.CornerRadiusProperty);
            if (_chamferStrokes.Remove(c, out var old)) (old.Parent as Avalonia.Controls.Panel)?.Children.Remove(old);
            return;
        }
        var cut = Math.Min(12, Math.Min(c.Bounds.Width, c.Bounds.Height) * 0.28);
        c.Clip = ChamferGeometry.Create(new Rect(0, 0, c.Bounds.Width, c.Bounds.Height), cut);
        if (c is Button sb) sb.CornerRadius = new CornerRadius(0);

        var borderT = c is Button bb ? bb.BorderThickness.Top : 0;
        if (borderT <= 0 || c.Classes.Contains("primary-cta"))
        {
            if (_chamferStrokes.Remove(c, out var stale)) (stale.Parent as Avalonia.Controls.Panel)?.Children.Remove(stale);
            return;
        }
        // The clip removes the border along the cut corners, so a stroke follows the full chamfer outline on top.
        var layer = Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(c);
        if (layer is null) return;
        if (!_chamferStrokes.TryGetValue(c, out var path))
        {
            path = new Avalonia.Controls.Shapes.Path { IsHitTestVisible = false, StrokeJoin = PenLineJoin.Miter };
            _chamferStrokes[c] = path;
            layer.Children.Add(path);
            Avalonia.Controls.Primitives.AdornerLayer.SetAdornedElement(path, c);
        }
        var t = borderT;
        var inner = new Rect(t / 2, t / 2, Math.Max(0, c.Bounds.Width - t), Math.Max(0, c.Bounds.Height - t));
        path.Data = ChamferGeometry.Create(inner, Math.Max(0, cut - t / 2));
        path.StrokeThickness = t;
        path.Width = c.Bounds.Width;
        path.Height = c.Bounds.Height;
    }

    private void SyncChamferStrokes()
    {
        if (GlassPanel.RoundedTheme) return;
        foreach (var (c, path) in _chamferStrokes)
        {
            path.IsVisible = c.IsVisible && c.IsEffectivelyVisible;
            var presenter = c.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>().FirstOrDefault();
            path.Stroke = presenter?.BorderBrush ?? (c as Button)?.BorderBrush;
            path.Opacity = c.Opacity;
        }
    }

    /// <summary>Sharped theme: cards and buttons get the same cut corners as the shell.</summary>
    private void WireChamferedControls()
    {
        AddHandler(SizeChangedEvent, (_, e) => { if (e.Source is Control c && WantsChamfer(c)) ApplyChamfer(c); },
            Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void RefreshChamfers()
    {
        foreach (var c in this.GetVisualDescendants().OfType<Control>().Where(WantsChamfer).ToList())
            if (WantsChamfer(c)) ApplyChamfer(c);
    }
}
