using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aurevia.Controls;

/// <summary>The look of an <see cref="XimeProgressBar"/>. 1-9 match XIME.UI's Android LinearProgressBar (xoerisProgressStyle).</summary>
public enum XimeProgressStyle
{
    /// <summary>Rounded bar with a percentage bubble riding above the head.</summary>
    Classic = 1,
    /// <summary>Row of thin segments; the current one stands taller; percentage on the right.</summary>
    Segments = 2,
    /// <summary>Outlined capsule, fading gradient fill, vertical thumb with the percentage beside it.</summary>
    Outline = 3,
    /// <summary>Thin bar with a darker-to-bright gradient and a hollow ring thumb.</summary>
    Ring = 4,
    /// <summary>Square frame with a chevron-tipped fill.</summary>
    Chevron = 5,
    /// <summary>Thick pill with a white knob at the head.</summary>
    Pill = 6,
    /// <summary>Outlined gradient pill with the percentage inside, a line and an icon badge at the end.</summary>
    Badge = 7,
    /// <summary>Outlined capsule with the percentage inside and triangle pointers above and below the head.</summary>
    Pointers = 8,
    /// <summary>Faded pill with "value / max" in the middle and an icon at the end.</summary>
    Counter = 9,
    /// <summary>Audio waveform whose bars light up as it fills.</summary>
    Waveform = 10,
}

/// <summary>
/// Avalonia port of XIME.UI's LinearProgressBar, horizontal mode, with its nine styles plus Waveform
/// and optional indeterminate sweep support for unknown-size downloads.
/// </summary>
public class XimeProgressBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<XimeProgressBar, double>(nameof(Value), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<double> MaximumProperty = AvaloniaProperty.Register<XimeProgressBar, double>(nameof(Maximum), 100);
    public static readonly StyledProperty<XimeProgressStyle> ProgressStyleProperty =
        AvaloniaProperty.Register<XimeProgressBar, XimeProgressStyle>(nameof(ProgressStyle), XimeProgressStyle.Classic);
    public static readonly StyledProperty<Color> ProgressColorProperty = AvaloniaProperty.Register<XimeProgressBar, Color>(nameof(ProgressColor), Color.Parse("#22D3EE"));
    public static readonly StyledProperty<Color> TrackColorProperty = AvaloniaProperty.Register<XimeProgressBar, Color>(nameof(TrackColor), Color.Parse("#2E2E38"));
    public static readonly StyledProperty<Color> IndicatorColorProperty = AvaloniaProperty.Register<XimeProgressBar, Color>(nameof(IndicatorColor), Color.Parse("#22D3EE"));
    public static readonly StyledProperty<Color> IndicatorTextColorProperty = AvaloniaProperty.Register<XimeProgressBar, Color>(nameof(IndicatorTextColor), Color.Parse("#0A0A0F"));
    public static readonly StyledProperty<string> LabelProperty = AvaloniaProperty.Register<XimeProgressBar, string>(nameof(Label), "");
    public static readonly StyledProperty<Color> LabelColorProperty = AvaloniaProperty.Register<XimeProgressBar, Color>(nameof(LabelColor), Colors.Transparent);
    public static readonly StyledProperty<double> BarHeightProperty = AvaloniaProperty.Register<XimeProgressBar, double>(nameof(BarHeight), 6);
    public static readonly StyledProperty<double> ProgressHeightProperty = AvaloniaProperty.Register<XimeProgressBar, double>(nameof(ProgressHeight), -1);
    public static readonly StyledProperty<bool> ShowIndicatorProperty = AvaloniaProperty.Register<XimeProgressBar, bool>(nameof(ShowIndicator), true);
    public static readonly StyledProperty<bool> LabelAlignWithIndicatorProperty = AvaloniaProperty.Register<XimeProgressBar, bool>(nameof(LabelAlignWithIndicator));
    public static readonly StyledProperty<string> ValueFormatProperty = AvaloniaProperty.Register<XimeProgressBar, string>(nameof(ValueFormat), "");
    public static readonly StyledProperty<double> StepProperty = AvaloniaProperty.Register<XimeProgressBar, double>(nameof(Step));
    public static readonly StyledProperty<bool> IsSeekableProperty = AvaloniaProperty.Register<XimeProgressBar, bool>(nameof(IsSeekable));
    public static readonly StyledProperty<bool> IsIndeterminateProperty = AvaloniaProperty.Register<XimeProgressBar, bool>(nameof(IsIndeterminate));
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<XimeProgressBar, Geometry?>(nameof(Icon));

    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public XimeProgressStyle ProgressStyle { get => GetValue(ProgressStyleProperty); set => SetValue(ProgressStyleProperty, value); }
    public Color ProgressColor { get => GetValue(ProgressColorProperty); set => SetValue(ProgressColorProperty, value); }
    public Color TrackColor { get => GetValue(TrackColorProperty); set => SetValue(TrackColorProperty, value); }
    public Color IndicatorColor { get => GetValue(IndicatorColorProperty); set => SetValue(IndicatorColorProperty, value); }
    public Color IndicatorTextColor { get => GetValue(IndicatorTextColorProperty); set => SetValue(IndicatorTextColorProperty, value); }
    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public Color LabelColor { get => GetValue(LabelColorProperty); set => SetValue(LabelColorProperty, value); }
    public double BarHeight { get => GetValue(BarHeightProperty); set => SetValue(BarHeightProperty, value); }
    public double ProgressHeight { get => GetValue(ProgressHeightProperty); set => SetValue(ProgressHeightProperty, value); }
    public bool ShowIndicator { get => GetValue(ShowIndicatorProperty); set => SetValue(ShowIndicatorProperty, value); }
    public bool LabelAlignWithIndicator { get => GetValue(LabelAlignWithIndicatorProperty); set => SetValue(LabelAlignWithIndicatorProperty, value); }
    public bool IsSeekable { get => GetValue(IsSeekableProperty); set => SetValue(IsSeekableProperty, value); }
    public bool IsIndeterminate { get => GetValue(IsIndeterminateProperty); set => SetValue(IsIndeterminateProperty, value); }
    public string ValueFormat { get => GetValue(ValueFormatProperty); set => SetValue(ValueFormatProperty, value); }
    public double Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    private const double LabelArea = 22;
    private const double PercentSize = 10;

    private int _lastRenderedHead = -1;
    private string _lastRenderedPct = "";
    private DispatcherTimer? _indeterminateTimer;
    private double _indeterminatePhase;

    static XimeProgressBar()
    {
        AffectsRender<XimeProgressBar>(MaximumProperty, ProgressStyleProperty, ProgressColorProperty, TrackColorProperty,
            IndicatorColorProperty, IndicatorTextColorProperty, LabelProperty, LabelColorProperty, BarHeightProperty, ProgressHeightProperty,
            ShowIndicatorProperty, LabelAlignWithIndicatorProperty, IconProperty, ValueFormatProperty, IsIndeterminateProperty);
        AffectsMeasure<XimeProgressBar>(ProgressStyleProperty, LabelProperty, BarHeightProperty, ProgressHeightProperty, ShowIndicatorProperty);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        SyncIndeterminateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopIndeterminateTimer();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsIndeterminateProperty)
        {
            SyncIndeterminateTimer();
            return;
        }
        if (change.Property == ValueProperty)
        {
            if (!IsIndeterminate && ProgressStyle == XimeProgressStyle.Segments && Bounds.Width > 0)
            {
                double r = Ratio;
                string pct = Percent(r);
                double pctArea = WidestTextWidth + 12;
                int count = Math.Max(1, (int)((Bounds.Width - pctArea) / 6.0));
                int head = (int)(r * (count - 1));
                if (head == _lastRenderedHead && pct == _lastRenderedPct) return;
                _lastRenderedHead = head;
                _lastRenderedPct = pct;
            }
            InvalidateVisual();
        }
    }

    private void SyncIndeterminateTimer()
    {
        if (IsIndeterminate && VisualRoot != null)
        {
            if (_indeterminateTimer == null)
            {
                _indeterminateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
                _indeterminateTimer.Tick += (_, _) =>
                {
                    _indeterminatePhase = (_indeterminatePhase + 0.028) % 1.0;
                    InvalidateVisual();
                };
            }
            _indeterminateTimer.Start();
        }
        else
        {
            StopIndeterminateTimer();
        }
    }

    private void StopIndeterminateTimer()
    {
        if (_indeterminateTimer != null)
        {
            _indeterminateTimer.Stop();
            _indeterminateTimer = null;
        }
    }

    private double Ratio => Maximum > 0 ? Math.Clamp(Value / Maximum, 0, 1) : 0;
    private bool HasLabel => !string.IsNullOrEmpty(Label);
    private double Thick(double factor) => ProgressHeight > 0 ? ProgressHeight : BarHeight * factor;

    protected override Size MeasureOverride(Size availableSize)
    {
        double body = ProgressStyle switch
        {
            XimeProgressStyle.Classic => (ProgressHeight > 0 ? ProgressHeight : BarHeight) + (ShowIndicator ? 34 : 12),
            XimeProgressStyle.Segments => (ProgressHeight > 0 ? ProgressHeight : BarHeight * 3) + 6,
            XimeProgressStyle.Outline => (ProgressHeight > 0 ? ProgressHeight : BarHeight + 4) + 12,
            XimeProgressStyle.Ring => Thick(1.1) * 2 + 8,
            XimeProgressStyle.Chevron => Thick(2.5) + 8,
            XimeProgressStyle.Pill => Thick(5) + 4,
            XimeProgressStyle.Badge => Math.Max(Thick(2.5), 28) + 6,
            XimeProgressStyle.Pointers => Thick(2.5) + 18,
            XimeProgressStyle.Counter => Math.Max(Thick(3.5), 20) + 6,
            _ => Thick(5) + 6,
        };
        double w = double.IsInfinity(availableSize.Width) ? 200 : availableSize.Width;
        return new Size(w, body + (HasLabel ? LabelArea : 0));
    }

    private double BodyCenter => (HasLabel ? LabelArea : 0) + (Bounds.Height - (HasLabel ? LabelArea : 0)) / 2;

    public override void Render(DrawingContext dc)
    {
        double r = Ratio, w = Bounds.Width;
        if (w <= 0) return;
        switch (ProgressStyle)
        {
            case XimeProgressStyle.Segments: DrawSegments(dc, w, r); break;
            case XimeProgressStyle.Outline: DrawOutline(dc, w, r); break;
            case XimeProgressStyle.Ring: DrawRing(dc, w, r); break;
            case XimeProgressStyle.Chevron: DrawChevron(dc, w, r); break;
            case XimeProgressStyle.Pill: DrawPill(dc, w, r); break;
            case XimeProgressStyle.Badge: DrawBadge(dc, w, r); break;
            case XimeProgressStyle.Pointers: DrawPointers(dc, w, r); break;
            case XimeProgressStyle.Counter: DrawCounter(dc, w, r); break;
            case XimeProgressStyle.Waveform: DrawWaveform(dc, w, r); break;
            default: DrawClassic(dc, w, r); break;
        }
    }

    private void DrawClassic(DrawingContext dc, double w, double r)
    {
        double barH = ProgressHeight > 0 ? ProgressHeight : BarHeight;
        double barY = Bounds.Height - barH - 6;
        double headX = r * w;

        string pct = IsIndeterminate ? "..." : Percent(r);
        var pctText = Text(pct, PercentSize, IndicatorTextColor, FontWeight.Bold);
        double bubbleW = pctText.Width + 14, bubbleH = pctText.Height + 4, half = bubbleW / 2;
        double boxX = Math.Clamp(headX, half, w - half);

        if (HasLabel)
        {
            var label = Text(Label, 13, LabelOrProgress);
            double x = 0;
            if (LabelAlignWithIndicator && ShowIndicator && !IsIndeterminate)
            {
                double start = boxX - half, end = boxX + half - label.Width;
                x = Math.Clamp(start + (end - start) * r, 0, Math.Max(0, w - label.Width));
            }
            dc.DrawText(label, new Point(x, 2));
        }

        dc.DrawRectangle(Brush(TrackColor), null, new Rect(0, barY, w, barH), barH / 2, barH / 2);
        if (IsIndeterminate)
        {
            double segW = Math.Max(24, w * 0.28);
            double sx = (_indeterminatePhase * (w + segW)) - segW;
            double x1 = Math.Clamp(sx, 0, w);
            double x2 = Math.Clamp(sx + segW, 0, w);
            if (x2 > x1) dc.DrawRectangle(Brush(ProgressColor), null, new Rect(x1, barY, x2 - x1, barH), barH / 2, barH / 2);
            return;
        }

        if (headX > 0) dc.DrawRectangle(Brush(ProgressColor), null, new Rect(0, barY, headX, barH), barH / 2, barH / 2);
        if (!ShowIndicator) return;
        const double tri = 5;
        double tipY = barY - 3;
        double tipX = Math.Clamp(headX, boxX - half + tri, boxX + half - tri);
        var bubble = new Rect(boxX - half, tipY - tri - bubbleH, bubbleW, bubbleH);
        dc.DrawRectangle(Brush(IndicatorColor), null, bubble, 6, 6);
        dc.DrawGeometry(Brush(IndicatorColor), null, Polygon(new(tipX - tri, bubble.Bottom - 6), new(tipX, tipY), new(tipX + tri, bubble.Bottom - 6)));
        dc.DrawText(pctText, new Point(boxX - pctText.Width / 2, bubble.Y + (bubbleH - pctText.Height) / 2));
    }

    private void DrawSegments(DrawingContext dc, double w, double r)
    {
        const double segW = 3, gap = 3;
        double segH = ProgressHeight > 0 ? ProgressHeight / 2 : BarHeight;
        double activeH = ProgressHeight > 0 ? ProgressHeight : BarHeight * 3;
        DrawLabel(dc);

        string pctStr = IsIndeterminate ? "..." : Percent(r);
        var pct = Text(pctStr, PercentSize, ProgressColor, FontWeight.Bold);
        double pctArea = WidestTextWidth + 12;
        int count = Math.Max(1, (int)((w - pctArea) / (segW + gap)));
        double barW = count * (segW + gap) - gap;
        double cy = BodyCenter;

        var progBrush = Brush(ProgressColor);
        var trackBrush = Brush(TrackColor);

        if (IsIndeterminate)
        {
            int head = (int)(_indeterminatePhase * count) % count;
            int tail = Math.Max(3, count / 4);
            for (int i = 0; i < count; i++)
            {
                int dist = (head - i + count) % count;
                bool lit = dist < tail;
                double h = i == head ? activeH : segH;
                var rect = new Rect(i * (segW + gap), cy - h / 2, segW, h);
                dc.DrawRectangle(lit ? progBrush : trackBrush, null, rect, 1, 1);
            }
        }
        else
        {
            int head = (int)(r * (count - 1));
            for (int i = 0; i < count; i++)
            {
                double h = i == head ? activeH : segH;
                var rect = new Rect(i * (segW + gap), cy - h / 2, segW, h);
                dc.DrawRectangle(i <= head ? progBrush : trackBrush, null, rect, 1, 1);
            }
        }
        dc.DrawText(pct, new Point(barW + pctArea - pct.Width, cy - pct.Height / 2));
    }

    private void DrawOutline(DrawingContext dc, double w, double r)
    {
        double h = ProgressHeight > 0 ? ProgressHeight : BarHeight + 4;
        DrawLabel(dc);
        double y = BodyCenter - h / 2, fillW = (IsIndeterminate ? _indeterminatePhase : r) * w;

        dc.DrawRectangle(null, new Pen(Brush(WithAlpha(ProgressColor, 100)), 1.2), new Rect(0, y, w, h), h / 2, h / 2);
        if (fillW > 1.5)
        {
            var fill = new Rect(1.5, y + 1.5, fillW - 1.5, h - 3);
            dc.DrawRectangle(Horizontal(ProgressColor, WithAlpha(ProgressColor, 80)), null, fill, (h - 3) / 2, (h - 3) / 2);
        }

        const double thumbW = 3;
        double thumbX = Math.Clamp(fillW, thumbW / 2 + 1.5, w - thumbW / 2 - 1.5);
        dc.DrawRectangle(Brush(ProgressColor), null, new Rect(thumbX - thumbW / 2, y + 1.5, thumbW, h - 3), 1, 1);

        var pct = Text(IsIndeterminate ? "..." : Percent(r), PercentSize, WithAlpha(ProgressColor, 180), FontWeight.Bold);
        double textX = thumbX + thumbW + 4;
        if (textX + pct.Width > w) textX = thumbX - thumbW - 4 - pct.Width;
        dc.DrawText(pct, new Point(textX, y + h / 2 - pct.Height / 2));
    }

    private void DrawRing(DrawingContext dc, double w, double r)
    {
        double thumbR = ProgressHeight > 0 ? ProgressHeight / 2 : BarHeight * 1.1;
        DrawLabel(dc);
        double cy = BodyCenter, barH = BarHeight;
        double left = thumbR + 1, right = w - thumbR - 1, headX = left + r * (right - left);

        dc.DrawRectangle(Brush(TrackColor), null, new Rect(left, cy - barH / 2, right - left, barH), barH / 2, barH / 2);
        if (headX > left)
            dc.DrawRectangle(Horizontal(Shade(ProgressColor, 0.7), ProgressColor), null, new Rect(left, cy - barH / 2, headX - left, barH), barH / 2, barH / 2);

        dc.DrawEllipse(Brushes.White, new Pen(Brush(ProgressColor), 2), new Point(headX, cy), thumbR, thumbR);
    }

    private void DrawChevron(DrawingContext dc, double w, double r)
    {
        double h = Thick(2.5);
        DrawLabel(dc);
        double y = BodyCenter - h / 2;
        dc.DrawRectangle(null, new Pen(Brush(WithAlpha(ProgressColor, 150)), 1), new Rect(0.5, y, w - 1, h));

        const double pad = 2;
        double left = pad, top = y + pad, bottom = y + h - pad;
        double right = Math.Min(r * w, w - pad);
        if (right <= left) return;
        double chev = (bottom - top) / 2;
        var pts = right > left + chev
            ? new[] { new Point(left, top), new Point(right - chev, top), new Point(right, top + chev), new Point(right - chev, bottom), new Point(left, bottom) }
            : new[] { new Point(left, top), new Point(right, top + chev), new Point(left, bottom) };
        dc.DrawGeometry(Horizontal(ProgressColor, WithAlpha(ProgressColor, 120)), null, Polygon(pts));
    }

    private void DrawPill(DrawingContext dc, double w, double r)
    {
        double h = Thick(5), rad = h / 2;
        DrawLabel(dc);
        double y = BodyCenter - rad;
        dc.DrawRectangle(Brush(WithAlpha(ProgressColor, 30)), null, new Rect(0, y, w, h), rad, rad);

        double knobX = rad + r * (w - 2 * rad);
        dc.DrawRectangle(Brush(ProgressColor), null, new Rect(0, y, knobX + rad, h), rad, rad);
        dc.DrawEllipse(Brushes.White, null, new Point(knobX, y + rad), rad * 0.65, rad * 0.65);
    }

    private void DrawBadge(DrawingContext dc, double w, double r)
    {
        const double iconR = 14;
        double h = Thick(2.5);
        DrawLabel(dc);
        double cy = BodyCenter;
        double barArea = w - (iconR * 2 + 12);
        double pillW = Math.Max(h, r * barArea);
        var pill = new Rect(0.6, cy - h / 2, pillW, h);
        var outline = new Pen(Brush(ProgressColor), 1.2);

        dc.DrawRectangle(Horizontal(WithAlpha(ProgressColor, 100), ProgressColor), outline, pill, h / 2, h / 2);
        var pct = Text(Percent(r), PercentSize, Colors.White, FontWeight.Bold);
        if (pillW > pct.Width + 12) dc.DrawText(pct, new Point(pillW - 8 - pct.Width, cy - pct.Height / 2));

        double lineEnd = w - iconR * 2;
        if (lineEnd > pillW) dc.DrawLine(new Pen(Brush(WithAlpha(ProgressColor, 150)), 1.2), new Point(pillW, cy), new Point(lineEnd, cy));

        var iconCenter = new Point(w - iconR - 0.6, cy);
        dc.DrawEllipse(null, outline, iconCenter, iconR, iconR);
        DrawIcon(dc, iconCenter, iconR * 0.6, ProgressColor);
    }

    private void DrawPointers(DrawingContext dc, double w, double r)
    {
        double h = Thick(2.5);
        DrawLabel(dc);
        double cy = BodyCenter;
        const double ptr = 5, inset = 2;
        double headX = Math.Clamp(r * w, ptr, w - ptr);

        dc.DrawRectangle(null, new Pen(Brush(ProgressColor), 1.2), new Rect(0.6, cy - h / 2, w - 1.2, h), h / 2, h / 2);
        double fillW = r * w;
        if (fillW > 2 * inset)
        {
            var fill = new Rect(inset, cy - h / 2 + inset, fillW - 2 * inset, h - 2 * inset);
            dc.DrawRectangle(Horizontal(Shade(ProgressColor, 0.8), ProgressColor), null, fill, (h - 4) / 2, (h - 4) / 2);
            var pct = Text(Percent(r), 9, IndicatorTextColor, FontWeight.Bold);
            if (fillW > pct.Width + 12) dc.DrawText(pct, new Point(fillW - 8 - pct.Width, cy - pct.Height / 2));
        }

        double top = cy - h / 2 - 2, bottom = cy + h / 2 + 2;
        var brush = Brush(ProgressColor);
        dc.DrawGeometry(brush, null, Polygon(new(headX - ptr, top - ptr), new(headX + ptr, top - ptr), new(headX, top)));
        dc.DrawGeometry(brush, null, Polygon(new(headX - ptr, bottom + ptr), new(headX + ptr, bottom + ptr), new(headX, bottom)));
    }

    private void DrawCounter(DrawingContext dc, double w, double r)
    {
        const double iconSize = 20;
        double h = Thick(3.5);
        DrawLabel(dc);
        double cy = BodyCenter;
        double barArea = w - (iconSize + 8);

        dc.DrawRectangle(Brush(WithAlpha(ProgressColor, 30)), null, new Rect(0, cy - h / 2, barArea, h), h / 2, h / 2);
        double fillW = r * barArea;
        if (fillW > 0) dc.DrawRectangle(Brush(ProgressColor), null, new Rect(0, cy - h / 2, Math.Max(fillW, Math.Min(h, barArea)), h), h / 2, h / 2);

        var text = $"{(int)Math.Round(Value)} / {(int)Math.Round(Maximum)}";
        var probe = Text(text, 11, ProgressColor, FontWeight.Bold);
        var color = fillW > barArea / 2 ? IndicatorTextColor : ProgressColor;
        dc.DrawText(Text(text, 11, color, FontWeight.Bold), new Point(barArea / 2 - probe.Width / 2, cy - probe.Height / 2));

        var iconCenter = new Point(w - iconSize / 2, cy);
        dc.DrawEllipse(Brush(WithAlpha(ProgressColor, 30)), null, iconCenter, iconSize / 2, iconSize / 2);
        DrawIcon(dc, iconCenter, iconSize * 0.35, ProgressColor);
    }

    private void DrawWaveform(DrawingContext dc, double w, double r)
    {
        const double barW = 3, gap = 2;
        double maxH = Thick(5);
        DrawLabel(dc);
        double cy = BodyCenter, headX = r * w;
        int count = Math.Max(1, (int)((w + gap) / (barW + gap)));

        for (int i = 0; i < count; i++)
        {
            double x = i * (barW + gap);
            double t = i / (double)count;
            double amp = 0.55 + 0.25 * Math.Sin(i * 0.9) * Math.Cos(i * 0.37) + 0.2 * Math.Sin(t * Math.PI * 3.2 + 1);
            double h = Math.Max(3, Math.Clamp(amp, 0.18, 1) * maxH);
            bool played = x + barW <= headX;
            bool atHead = !played && x <= headX;
            var color = played ? ProgressColor : atHead ? WithAlpha(ProgressColor, 170) : TrackColor;
            dc.DrawRectangle(Brush(color), null, new Rect(x, cy - h / 2, barW, h), 1.5, 1.5);
        }

        double px = Math.Clamp(headX, 1, w - 1);
        dc.DrawLine(new Pen(Brush(WithAlpha(ProgressColor, 60)), 5), new Point(px, cy - maxH / 2 - 2), new Point(px, cy + maxH / 2 + 2));
        dc.DrawLine(new Pen(Brush(Colors.White), 1.5), new Point(px, cy - maxH / 2 - 2), new Point(px, cy + maxH / 2 + 2));
    }

    private bool _dragging;

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsSeekable || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _dragging = true;
        e.Pointer.Capture(this);
        SeekTo(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) SeekTo(e.GetPosition(this).X);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_dragging) return;
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void SeekTo(double x)
    {
        double w = Bounds.Width;
        (double left, double right) = ProgressStyle switch
        {
            XimeProgressStyle.Segments => (0, w - Text(WidestText, PercentSize, ProgressColor, FontWeight.Bold).Width - 12),
            XimeProgressStyle.Badge => (0, w - 40),
            XimeProgressStyle.Counter => (0, w - 28),
            XimeProgressStyle.Ring => (BarHeight * 1.1 + 1, w - BarHeight * 1.1 - 1),
            _ => (0, w),
        };
        if (right <= left) return;
        double v = Math.Clamp((x - left) / (right - left), 0, 1) * Maximum;
        if (Step > 0) v = Math.Round(v / Step) * Step;
        SetCurrentValue(ValueProperty, v);
    }

    private Color LabelOrProgress => LabelColor.A == 0 ? ProgressColor : LabelColor;

    private void DrawLabel(DrawingContext dc)
    {
        if (HasLabel) dc.DrawText(Text(Label, 13, LabelOrProgress), new Point(0, 2));
    }

    private void DrawIcon(DrawingContext dc, Point center, double radius, Color color)
    {
        if (Icon is { } icon)
        {
            var b = icon.Bounds;
            if (b.Width <= 0 || b.Height <= 0) return;
            double scale = radius * 2 / Math.Max(b.Width, b.Height);
            var m = Matrix.CreateTranslation(-b.Center.X, -b.Center.Y) * Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(center.X, center.Y);
            using (dc.PushTransform(m)) dc.DrawGeometry(Brush(color), null, icon);
            return;
        }
        double wingW = radius * 0.7, wingH = radius * 0.6, bodyW = radius * 0.15, bodyH = radius * 0.8;
        var brush = Brush(color);
        double cx = center.X, cy = center.Y;
        dc.DrawEllipse(brush, null, new Rect(cx - wingW, cy - wingH, wingW, wingH));
        dc.DrawEllipse(brush, null, new Rect(cx - wingW * 0.8, cy, wingW * 0.8, wingH * 0.8));
        dc.DrawEllipse(brush, null, new Rect(cx, cy - wingH, wingW, wingH));
        dc.DrawEllipse(brush, null, new Rect(cx, cy, wingW * 0.8, wingH * 0.8));
        dc.DrawRectangle(brush, null, new Rect(cx - bodyW / 2, cy - bodyH / 2, bodyW, bodyH), bodyW / 2, bodyW / 2);
    }

    private string Percent(double r) => ValueText(Value, r);

    private string ValueText(double value, double r) =>
        string.IsNullOrEmpty(ValueFormat) ? (int)(r * 100) + "%" : string.Format(CultureInfo.CurrentCulture, ValueFormat, (int)Math.Round(value));

    private string? _cachedWidestKey;
    private double _cachedWidestWidth;

    private string WidestText => ValueText(Maximum, 1);

    private double WidestTextWidth
    {
        get
        {
            var text = WidestText;
            if (!string.Equals(_cachedWidestKey, text, StringComparison.Ordinal))
            {
                _cachedWidestKey = text;
                _cachedWidestWidth = Text(text, PercentSize, ProgressColor, FontWeight.Bold).Width;
            }
            return _cachedWidestWidth;
        }
    }

    private static readonly Dictionary<Color, IBrush> BrushCache = new();

    private static FormattedText Text(string s, double size, Color color, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, weight), size, Brush(color));

    private static IBrush Brush(Color c)
    {
        if (!BrushCache.TryGetValue(c, out var brush))
        {
            if (BrushCache.Count > 64) BrushCache.Clear();
            brush = new SolidColorBrush(c);
            BrushCache[c] = brush;
        }
        return brush;
    }

    private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    private static Color Shade(Color c, double f) => Color.FromArgb(255, (byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    private static IBrush Horizontal(Color from, Color to) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops = { new GradientStop(from, 0), new GradientStop(to, 1) },
    };

    private static Geometry Polygon(params Point[] points)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(points[0], true);
            foreach (var p in points.Skip(1)) ctx.LineTo(p);
            ctx.EndFigure(true);
        }
        return g;
    }
}
