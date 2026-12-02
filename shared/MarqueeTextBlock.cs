using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Voltrix.Shared;

/// <summary>
/// A label that scrolls its text in a loop while hovered, when the text is wider than the space the label has.
/// The scrolling is painted inside the label itself (clipped to the visible width), so it works the same in every
/// window and surface; it used to be a separate popup, which some surfaces never painted.
/// Hover is taken from the label, and also from the button it sits in, so a label inside a button scrolls when the
/// button is hovered.
/// </summary>
public sealed class MarqueeTextBlock : TextBlock
{
    private TopLevel? _topLevel;
    private TimeSpan _lastFrameAt;
    private FormattedText? _scrolling;
    private IBrush? _realForeground;
    private bool _foregroundWasSet;
    private double _offset;
    private double _loopWidth;
    private double _viewportWidth;
    private bool _active;
    private Control? _hoverHost;
    private MarqueeAdorner? _adorner;
    private Avalonia.Controls.Primitives.AdornerLayer? _layer;

    public MarqueeTextBlock()
    {
        PointerEntered += (_, _) => StartMarquee();
        PointerExited += (_, _) => { if (_hoverHost is null || !_hoverHost.IsPointerOver) StopMarquee(); };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // A label inside a button: the label itself is rarely hit-tested, the button is what the pointer is over.
        _hoverHost = this.FindAncestorOfType<Button>();
        if (_hoverHost is not null)
        {
            _hoverHost.PointerEntered += HostEntered;
            _hoverHost.PointerExited += HostExited;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_hoverHost is not null)
        {
            _hoverHost.PointerEntered -= HostEntered;
            _hoverHost.PointerExited -= HostExited;
            _hoverHost = null;
        }
        StopMarquee();
        base.OnDetachedFromVisualTree(e);
    }

    private void HostEntered(object? sender, Avalonia.Input.PointerEventArgs e) => StartMarquee();
    private void HostExited(object? sender, Avalonia.Input.PointerEventArgs e) => StopMarquee();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TextProperty)
        {
            if (_active) StopMarquee();
            if (IsPointerOver || _hoverHost?.IsPointerOver == true)
                Dispatcher.UIThread.Post(StartMarquee, DispatcherPriority.Render);
        }
    }

    private void StartMarquee()
    {
        StopMarquee();
        if (string.IsNullOrEmpty(Text) || TextWrapping != TextWrapping.NoWrap || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var foreground = Foreground ?? Brushes.White;
        var text = new FormattedText(Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(FontFamily, FontStyle, FontWeight), FontSize, foreground);
        var viewport = GetVisibleViewportWidth();
        if (viewport <= 0 || text.Width <= viewport + 4)
            return;

        _scrolling = text;
        _loopWidth = text.Width + 32;
        _viewportWidth = viewport;
        _offset = 0;
        // Hide the normal (trimmed) text while the scrolling copy is painted over the same area.
        _foregroundWasSet = IsSet(ForegroundProperty);
        _realForeground = Foreground;
        _layer = Avalonia.Controls.Primitives.AdornerLayer.GetAdornerLayer(this);
        if (_layer is null) { _scrolling = null; _realForeground = null; return; }   // no layer: leave the normal trimmed label
        Foreground = Brushes.Transparent;
        _adorner = new MarqueeAdorner(this) { IsHitTestVisible = false };
        Avalonia.Controls.Primitives.AdornerLayer.SetAdornedElement(_adorner, this);
        _layer.Children.Add(_adorner);
        _active = true;
        _lastFrameAt = TimeSpan.Zero;
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.RequestAnimationFrame(OnAnimationFrame);
        _adorner.InvalidateVisual();
    }

    private double GetVisibleViewportWidth()
    {
        var width = Bounds.Width;
        for (Control? ancestor = Parent as Control; ancestor is not null; ancestor = ancestor.Parent as Control)
        {
            if (ancestor.Bounds.Width <= 0) continue;
            var origin = this.TranslatePoint(new Point(0, 0), ancestor);
            if (origin is null) continue;
            // A label can keep its natural width inside a clipped row; measure what is left of the row from the
            // label's real left edge so scrolling still starts before the parent clips it.
            var available = ancestor.Bounds.Width - origin.Value.X - Margin.Right;
            if (available > 0) width = Math.Min(width, available);
        }
        return Math.Max(0, width);
    }

    private sealed class MarqueeAdorner(MarqueeTextBlock owner) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (!owner._active || owner._scrolling is null) return;
            using (context.PushClip(new Rect(0, 0, owner._viewportWidth, Bounds.Height)))
            {
                var y = Math.Max(0, (Bounds.Height - owner._scrolling.Height) / 2);
                context.DrawText(owner._scrolling, new Point(-owner._offset, y));
                context.DrawText(owner._scrolling, new Point(owner._loopWidth - owner._offset, y));
            }
        }
    }

    private void OnAnimationFrame(TimeSpan now)
    {
        if (!_active) return;
        if (_lastFrameAt != TimeSpan.Zero)
        {
            var dt = Math.Clamp((now - _lastFrameAt).TotalSeconds, 0.0, 0.1);
            _offset = (_offset + 75.0 * dt) % _loopWidth;
            _adorner?.InvalidateVisual();
        }
        _lastFrameAt = now;
        _topLevel?.RequestAnimationFrame(OnAnimationFrame);
    }

    private void StopMarquee()
    {
        _topLevel = null;
        _lastFrameAt = TimeSpan.Zero;
        if (!_active) return;
        _active = false;
        _scrolling = null;
        if (_adorner is not null) { _layer?.Children.Remove(_adorner); _adorner = null; }
        _layer = null;
        if (_foregroundWasSet) Foreground = _realForeground; else ClearValue(ForegroundProperty);
        _realForeground = null;
    }
}
