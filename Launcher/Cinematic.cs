using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Media;
using Avalonia.Threading;
using XIME.Animation;

namespace VoltDsk;

/// <summary>
/// The Welcomer's motion in the shell: a slower, softer morph spring for every overlay, and the rows of an overlay
/// flowing into place one after another as it opens.
/// </summary>
internal static class Cinematic
{
    /// <summary>How long an overlay takes to morph closed. Timers that hide a closing overlay must wait at least this long.</summary>
    public const double CloseSeconds = 0.34;

    private const int MaxRows = 60;

    /// <summary>One running entrance per control; disposing puts the control back exactly as it was.</summary>
    private static readonly Dictionary<Control, Entrance> Running = new();

    private sealed class Entrance
    {
        public IDisposable? Opacity;
        public IDisposable? Transform;
        public IDisposable? Origin;

        public void Release()
        {
            Opacity?.Dispose();
            Transform?.Dispose();
            Origin?.Dispose();
        }
    }

    public static void UseWelcomerSpring() => MorphOptions.Default = new MorphOptions
    {
        OpenResponseSeconds = 0.50,
        OpenDampingRatio = 0.76,
        CloseDurationSeconds = CloseSeconds,
        StartOpacity = 0.0,
        MinScale = 0.12,
        SqueezeIntensity = 0.045
    };

    /// <summary>Cascades the rows of <paramref name="content"/> every time <paramref name="overlay"/> is shown.</summary>
    public static void Cascade(Control overlay, Control? content = null)
    {
        overlay.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && e.NewValue is true)
                FlowRowsSoon(content ?? overlay);
        };
    }

    /// <summary>Cascades the rows of <paramref name="content"/> into place now.</summary>
    public static void FlowRows(Control content)
    {
        var rows = Rows(content);
        for (var i = 0; i < rows.Count; i++)
            FlowIn(rows[i], 70 + Math.Min(i * 46, 520), 24 + Math.Min(i, 6) * 2);
    }

    /// <summary>The same, once the code that is showing or refilling it has finished and it is laid out.</summary>
    public static void FlowRowsSoon(Control content) =>
        Dispatcher.UIThread.Post(() => { if (content.IsEffectivelyVisible) FlowRows(content); }, DispatcherPriority.Loaded);

    private static List<Control> Rows(Control root)
    {
        var node = root;
        for (var depth = 0; depth < 8; depth++)
        {
            var children = VisibleChildren(node);
            if (children.Count == 0) break;
            if (children.Count == 1) { node = children[0]; continue; }

            var rows = new List<Control>();
            foreach (var child in children)
            {
                var list = child is ScrollViewer { Content: Control scrolled } ? scrolled : child;
                var isList = list is WrapPanel or UniformGrid or StackPanel { Orientation: Avalonia.Layout.Orientation.Vertical };
                var items = isList ? VisibleChildren(list) : [];
                if (items.Count >= 3) rows.AddRange(items);
                else rows.Add(child);
            }
            return rows.Take(MaxRows).ToList();
        }
        return [];
    }

    private static List<Control> VisibleChildren(Control control) => control switch
    {
        Panel panel => panel.Children.Where(child => child.IsVisible && child is not Image).ToList(),
        Decorator { Child: { IsVisible: true } child } => [child],
        Viewbox { Child: { IsVisible: true } child } => [child],
        ScrollViewer { Content: Control { IsVisible: true } child } => [child],
        _ => []
    };

    private static void FlowIn(Control target, double delayMs, double fromY, double fromScale = 0.95, double durationMs = 720)
    {
        if (Running.Remove(target, out var previous)) previous.Release();
        // A control with its own transform keeps it.
        var topLevel = TopLevel.GetTopLevel(target);
        if (topLevel is null || target.RenderTransform is not null) return;

        var scale = new ScaleTransform(fromScale, fromScale);
        var translate = new TranslateTransform(0, fromY);
        var group = new TransformGroup { Children = { scale, translate } };
        var entrance = new Entrance
        {
            Origin = target.SetValue(Visual.RenderTransformOriginProperty, RelativePoint.Center, BindingPriority.Animation),
            Transform = target.SetValue(Visual.RenderTransformProperty, (ITransform)group, BindingPriority.Animation),
            Opacity = target.SetValue(Visual.OpacityProperty, 0.0, BindingPriority.Animation)
        };
        Running[target] = entrance;
        var start = Stopwatch.GetTimestamp();

        void Step(TimeSpan _)
        {
            if (!Running.TryGetValue(target, out var current) || current != entrance) return;
            var t = Math.Clamp(((Stopwatch.GetTimestamp() - start) * 1000.0 / Stopwatch.Frequency - delayMs) / durationMs, 0, 1);
            if (t >= 1)
            {
                Running.Remove(target);
                entrance.Release();
                return;
            }

            // Scale overshoots a little (ease-out-back), the rise and the fade do not.
            const double overshoot = 1.6;
            var back = 1 + (overshoot + 1) * Math.Pow(t - 1, 3) + overshoot * Math.Pow(t - 1, 2);
            scale.ScaleX = scale.ScaleY = fromScale + (1 - fromScale) * back;
            translate.Y = fromY * Math.Pow(1 - t, 5);

            // Release first so the fade is relative to the control's own opacity, whatever it is now.
            entrance.Opacity?.Dispose();
            var own = target.Opacity;
            var fade = 1 - Math.Pow(1 - Math.Min(1, t * 1.35), 3);
            entrance.Opacity = target.SetValue(Visual.OpacityProperty, own * fade, BindingPriority.Animation);
            topLevel.RequestAnimationFrame(Step);
        }

        topLevel.RequestAnimationFrame(Step);
    }
}
