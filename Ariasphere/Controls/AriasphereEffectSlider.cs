using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Voltrix.Shared;

namespace VoltAfx.Controls;

/// <summary>
/// FxSound-style horizontal effect/audio slider in VoltMsc design style:
/// label on top, thin filled track, circular hollow-ring thumb, live value badge next to thumb,
/// and right-click reset to default.
/// </summary>
public sealed class AriasphereEffectSlider : Control
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, string>(nameof(Label), "Effect");

    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, double>(nameof(Minimum), 0.0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, double>(nameof(Maximum), 10.0);

    public static readonly StyledProperty<double> StepProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, double>(nameof(Step), 1.0);

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, double>(nameof(Value), 0.0);

    public static readonly StyledProperty<double> DefaultValueProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, double>(nameof(DefaultValue), 0.0);

    public static readonly StyledProperty<string> ValueFormatProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, string>(nameof(ValueFormat), "0");

    public static readonly StyledProperty<bool> CenterZeroProperty =
        AvaloniaProperty.Register<AriasphereEffectSlider, bool>(nameof(CenterZero), false);

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public double Minimum { get => GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public double Value { get => GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double DefaultValue { get => GetValue(DefaultValueProperty); set => SetValue(DefaultValueProperty, value); }
    public string ValueFormat { get => GetValue(ValueFormatProperty); set => SetValue(ValueFormatProperty, value); }
    public bool CenterZero { get => GetValue(CenterZeroProperty); set => SetValue(CenterZeroProperty, value); }

    public event Action<double>? ValueChangedByUser;

    private bool _dragging;
    private bool _hovering;

    static AriasphereEffectSlider()
    {
        AffectsRender<AriasphereEffectSlider>(LabelProperty, MinimumProperty, MaximumProperty, ValueProperty, CenterZeroProperty, IsEnabledProperty);
    }

    public AriasphereEffectSlider()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        Height = 42;
        AccentTheme.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
        AccentTheme.ThemeModeChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        _hovering = true;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hovering = false;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled) return;
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsRightButtonPressed)
        {
            CommitValue(DefaultValue);
            e.Handled = true;
            return;
        }
        if (pt.Properties.IsLeftButtonPressed)
        {
            _dragging = true;
            e.Pointer.Capture(this);
            UpdateFromX(pt.Position.X);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_dragging || !IsEnabled) return;
        UpdateFromX(e.GetPosition(this).X);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging)
        {
            _dragging = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!IsEnabled) return;
        double dir = Math.Sign(e.Delta.Y);
        if (dir != 0)
        {
            CommitValue(Value + dir * Step);
            e.Handled = true;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsEnabled) return;
        if (e.Key is Key.Right or Key.Up)
        {
            CommitValue(Value + Step);
            e.Handled = true;
        }
        else if (e.Key is Key.Left or Key.Down)
        {
            CommitValue(Value - Step);
            e.Handled = true;
        }
    }

    private (double startX, double endX, double trackY) TrackGeometry()
    {
        const double padL = 7;
        const double padR = 26;
        double start = padL;
        double end = Math.Max(start + 20, Bounds.Width - padR);
        double trackY = 29;
        return (start, end, trackY);
    }

    private void UpdateFromX(double x)
    {
        var (startX, endX, _) = TrackGeometry();
        double ratio = Math.Clamp((x - startX) / (endX - startX), 0.0, 1.0);
        double raw = Minimum + ratio * (Maximum - Minimum);
        CommitValue(raw);
    }

    private void CommitValue(double raw)
    {
        double step = Math.Max(0.001, Step);
        double snapped = Math.Round((raw - Minimum) / step) * step + Minimum;
        snapped = Math.Clamp(Math.Round(snapped, 4), Minimum, Maximum);
        if (Math.Abs(snapped - Value) > 0.0001)
        {
            Value = snapped;
            ValueChangedByUser?.Invoke(snapped);
        }
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        bool on = IsEnabled;
        bool isLight = AccentTheme.IsLight;
        Color rawAccent = AccentTheme.Accent;
        double lum = (0.299 * rawAccent.R + 0.587 * rawAccent.G + 0.114 * rawAccent.B) / 255.0;
        Color accent = !on
            ? Color.FromRgb(108, 108, 122)
            : (isLight && lum > 0.60 ? Color.FromRgb(184, 125, 7) : rawAccent);
        var trackBgBrush = new SolidColorBrush(Color.FromArgb(
            isLight ? (on ? (byte)84 : (byte)48) : (on ? (byte)52 : (byte)32),
            accent.R, accent.G, accent.B));
        var activeBrush = new SolidColorBrush(accent);
        var labelBrush = new SolidColorBrush(on
            ? Color.Parse(isLight ? "#181920" : "#F0F0F5")
            : Color.Parse(isLight ? "#7A7F92" : "#666678"));
        var subBrush = new SolidColorBrush(on
            ? Color.Parse(isLight ? "#525666" : "#C4C4D4")
            : Color.Parse(isLight ? "#8A8FA3" : "#555568"));

        var typeface = Typeface.Default;
        var labelFt = new FormattedText(Label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 12.5, labelBrush);
        context.DrawText(labelFt, new Point(6, 2));

        var (startX, endX, trackY) = TrackGeometry();
        double span = Math.Max(1.0, endX - startX);
        double range = Math.Max(0.001, Maximum - Minimum);
        double ratio = Math.Clamp((Value - Minimum) / range, 0.0, 1.0);
        double thumbX = startX + ratio * span;

        // Track background
        context.DrawRectangle(trackBgBrush, null, new RoundedRect(new Rect(startX, trackY - 1.75, span, 3.5), 2));

        // Active fill bar
        if (CenterZero && Minimum < 0 && Maximum > 0)
        {
            double zeroRatio = Math.Clamp((0 - Minimum) / range, 0.0, 1.0);
            double zeroX = startX + zeroRatio * span;
            double left = Math.Min(zeroX, thumbX);
            double fillW = Math.Max(0, Math.Abs(thumbX - zeroX));
            context.DrawRectangle(activeBrush, null, new RoundedRect(new Rect(left, trackY - 1.75, fillW, 3.5), 2));
        }
        else
        {
            context.DrawRectangle(activeBrush, null, new RoundedRect(new Rect(startX, trackY - 1.75, Math.Max(0, thumbX - startX), 3.5), 2));
        }

        // Glow aura when hovering or dragging
        if (_hovering || _dragging)
        {
            var aura = new SolidColorBrush(Color.FromArgb(40, accent.R, accent.G, accent.B));
            context.DrawEllipse(aura, null, new Point(thumbX, trackY), 11, 11);
        }

        // Hollow ring thumb matching screenshot
        var coreBrush = new SolidColorBrush(Color.Parse(isLight ? "#FFFFFF" : "#111116"));
        context.DrawEllipse(coreBrush, new Pen(activeBrush, 2.8), new Point(thumbX, trackY), 5.6, 5.6);

        if (on)
        {
            string formatted = string.IsNullOrWhiteSpace(ValueFormat)
                ? Value.ToString("0", CultureInfo.InvariantCulture)
                : Value.ToString(ValueFormat, CultureInfo.InvariantCulture);
            var valFt = new FormattedText(formatted, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, 11.5, subBrush);
            double vx = Math.Min(w - valFt.Width - 1, thumbX + 9);
            context.DrawText(valFt, new Point(vx, trackY - valFt.Height / 2));
        }
    }
}
