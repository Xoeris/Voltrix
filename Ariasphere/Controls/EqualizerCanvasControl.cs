using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VoltAfx.Models;
using Voltrix.Shared;

namespace VoltAfx.Controls;

/// <summary>
/// Multi-band FxSound equalizer graph + dashed vertical rails + value labels + rotary center-frequency
/// sweep knobs (shown for <= 10 bands, matching FxEqualizerLinux.cpp) in VoltMsc design style.
/// </summary>
public sealed class EqualizerCanvasControl : Control
{
    public const double MaxGainDb = 12.0;

    private List<EqBandState> _bands = AriasphereStatus.CreateDefault10BandEq();
    private int? _dragGainBand;
    private int? _dragFreqBand;
    private double _dragStartY;
    private double _dragStartFreq;
    private bool _highlightMode;

    public event Action<int, double>? BandGainChanged;
    public event Action<int, double>? BandFrequencyChanged;

    static EqualizerCanvasControl()
    {
        AffectsRender<EqualizerCanvasControl>(IsEnabledProperty);
    }

    public EqualizerCanvasControl()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        AccentTheme.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
        AccentTheme.ThemeModeChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    public void SetBands(List<EqBandState> bands)
    {
        _bands = bands.Count > 0 ? bands : AriasphereStatus.CreateDefault10BandEq();
        AriasphereStatus.RecomputeFrequencyRanges(_bands);
        InvalidateVisual();
    }

    private (double topY, double bottomY, double labelY, double knobCenterY, double knobRadius, bool showKnobs) LayoutMetrics()
    {
        double h = Math.Max(140, Bounds.Height);
        bool showKnobs = _bands.Count <= 10;
        double topY = 26;
        if (showKnobs)
        {
            double knobRadius = Math.Clamp((Bounds.Width / Math.Max(1, _bands.Count)) * 0.20, 11.0, 15.0);
            double knobCenterY = h - knobRadius - 12;
            double labelY = knobCenterY - knobRadius - 20;
            double bottomY = labelY - 12;
            return (topY, Math.Max(topY + 40, bottomY), labelY, knobCenterY, knobRadius, true);
        }
        else
        {
            double labelY = h - 26;
            double bottomY = labelY - 12;
            return (topY, Math.Max(topY + 40, bottomY), labelY, 0, 0, false);
        }
    }

    private double BandCenterX(int index)
    {
        double padX = _bands.Count > 20 ? 12 : 24;
        double usable = Math.Max(20, Bounds.Width - padX * 2);
        double colW = usable / Math.Max(1, _bands.Count);
        return padX + (index + 0.5) * colW;
    }

    private int HitTestBandColumn(double x)
    {
        double padX = _bands.Count > 20 ? 12 : 24;
        double usable = Math.Max(20, Bounds.Width - padX * 2);
        double colW = usable / Math.Max(1, _bands.Count);
        int idx = (int)Math.Floor((x - padX) / colW);
        return Math.Clamp(idx, 0, Math.Max(0, _bands.Count - 1));
    }

    private static double GainToY(double gain, double topY, double bottomY)
    {
        double t = (MaxGainDb - Math.Clamp(gain, -MaxGainDb, MaxGainDb)) / (MaxGainDb * 2.0);
        return topY + t * (bottomY - topY);
    }

    private static double YToGain(double y, double topY, double bottomY)
    {
        double t = Math.Clamp((y - topY) / Math.Max(1.0, bottomY - topY), 0.0, 1.0);
        double raw = MaxGainDb - t * (MaxGainDb * 2.0);
        return Math.Round(Math.Clamp(raw, -MaxGainDb, MaxGainDb));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsEnabled || _bands.Count == 0) return;

        var pt = e.GetCurrentPoint(this);
        int band = HitTestBandColumn(pt.Position.X);
        var (topY, bottomY, _, knobCenterY, knobRadius, showKnobs) = LayoutMetrics();
        bool inKnob = showKnobs && pt.Position.Y >= knobCenterY - knobRadius - 10;

        if (pt.Properties.IsRightButtonPressed)
        {
            if (inKnob)
            {
                double defF = _bands[band].DefaultFrequencyHz;
                _bands[band].FrequencyHz = defF;
                BandFrequencyChanged?.Invoke(band, defF);
            }
            else
            {
                _bands[band].GainDb = 0.0;
                BandGainChanged?.Invoke(band, 0.0);
            }
            InvalidateVisual();
            e.Handled = true;
            return;
        }

        if (pt.Properties.IsLeftButtonPressed)
        {
            e.Pointer.Capture(this);
            if (inKnob)
            {
                _dragFreqBand = band;
                _dragStartY = pt.Position.Y;
                _dragStartFreq = _bands[band].FrequencyHz;
            }
            else
            {
                _dragGainBand = band;
                _highlightMode = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
                double g = YToGain(pt.Position.Y, topY, bottomY);
                if (Math.Abs(_bands[band].GainDb - g) > 0.01)
                {
                    _bands[band].GainDb = g;
                    BandGainChanged?.Invoke(band, g);
                }
            }
            InvalidateVisual();
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!IsEnabled) return;
        var pos = e.GetPosition(this);
        var (topY, bottomY, _, _, _, _) = LayoutMetrics();

        if (_dragGainBand is int gb && gb >= 0 && gb < _bands.Count)
        {
            double g = YToGain(pos.Y, topY, bottomY);
            if (Math.Abs(_bands[gb].GainDb - g) > 0.01)
            {
                _bands[gb].GainDb = g;
                BandGainChanged?.Invoke(gb, g);
                InvalidateVisual();
            }
        }
        else if (_dragFreqBand is int fb && fb >= 0 && fb < _bands.Count)
        {
            var b = _bands[fb];
            double deltaRatio = (_dragStartY - pos.Y) / 90.0;
            double next = Math.Clamp(_dragStartFreq + deltaRatio * (b.MaxFrequencyHz - b.MinFrequencyHz),
                b.MinFrequencyHz, b.MaxFrequencyHz);
            next = Math.Round(next, 1);
            if (Math.Abs(b.FrequencyHz - next) > 0.2)
            {
                b.FrequencyHz = next;
                AriasphereStatus.RecomputeFrequencyRanges(_bands);
                BandFrequencyChanged?.Invoke(fb, next);
                InvalidateVisual();
            }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragGainBand != null || _dragFreqBand != null)
        {
            _dragGainBand = null;
            _dragFreqBand = null;
            _highlightMode = false;
            e.Pointer.Capture(null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!IsEnabled || _bands.Count == 0) return;

        var pos = e.GetPosition(this);
        int band = HitTestBandColumn(pos.X);
        double dir = Math.Sign(e.Delta.Y);
        if (dir == 0) return;

        var (_, _, _, knobCenterY, knobRadius, showKnobs) = LayoutMetrics();
        bool inKnob = showKnobs && pos.Y >= knobCenterY - knobRadius - 10;
        if (inKnob)
        {
            var b = _bands[band];
            double step = Math.Max(1.0, (b.MaxFrequencyHz - b.MinFrequencyHz) / 30.0);
            double next = Math.Clamp(Math.Round(b.FrequencyHz + dir * step, 1), b.MinFrequencyHz, b.MaxFrequencyHz);
            b.FrequencyHz = next;
            AriasphereStatus.RecomputeFrequencyRanges(_bands);
            BandFrequencyChanged?.Invoke(band, next);
        }
        else
        {
            double next = Math.Clamp(Math.Round(_bands[band].GainDb + dir), -MaxGainDb, MaxGainDb);
            _bands[band].GainDb = next;
            BandGainChanged?.Invoke(band, next);
        }
        InvalidateVisual();
        e.Handled = true;
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 20 || h <= 40 || _bands.Count == 0) return;

        bool on = IsEnabled;
        bool isLight = AccentTheme.IsLight;
        Color rawAccent = AccentTheme.Accent;
        double lum = (0.299 * rawAccent.R + 0.587 * rawAccent.G + 0.114 * rawAccent.B) / 255.0;
        Color accent = !on
            ? Color.FromRgb(108, 108, 122)
            : (isLight && lum > 0.60 ? Color.FromRgb(184, 125, 7) : rawAccent);
        var (topY, bottomY, labelY, knobCenterY, knobRadius, showKnobs) = LayoutMetrics();

        // Fill gradient under EQ curve (matches FxEqualizerLinux.cpp EqStart 0.34 -> EqEnd 0.0)
        var areaGeo = new StreamGeometry();
        var curvePts = new List<Point>(_bands.Count);
        for (int i = 0; i < _bands.Count; i++)
        {
            curvePts.Add(new Point(BandCenterX(i), GainToY(_bands[i].GainDb, topY, bottomY)));
        }

        using (var ctx = areaGeo.Open())
        {
            ctx.BeginFigure(new Point(curvePts[0].X, bottomY), true);
            foreach (var p in curvePts) ctx.LineTo(p);
            ctx.LineTo(new Point(curvePts[^1].X, bottomY));
            ctx.EndFigure(true);
        }

        var areaBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(on ? (byte)86 : (byte)36, accent.R, accent.G, accent.B), 0.0),
                new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0),
            ]
        };
        context.DrawGeometry(areaBrush, null, areaGeo);

        // Dashed vertical guide rails + zero-dB subtle line
        double zeroY = GainToY(0, topY, bottomY);
        var zeroPen = new Pen(new SolidColorBrush(isLight ? Color.FromArgb(36, 0, 0, 0) : Color.FromArgb(24, 255, 255, 255)), 1.0);
        context.DrawLine(zeroPen, new Point(curvePts[0].X, zeroY), new Point(curvePts[^1].X, zeroY));

        var dashBrush = new SolidColorBrush(Color.FromArgb(
            isLight ? (on ? (byte)120 : (byte)64) : (on ? (byte)92 : (byte)52),
            accent.R, accent.G, accent.B));
        var dashPen = new Pen(dashBrush, 1.1, new DashStyle([4.0, 3.0], 0));
        for (int i = 0; i < curvePts.Count; i++)
        {
            double x = curvePts[i].X;
            context.DrawLine(dashPen, new Point(x, topY), new Point(x, bottomY));
        }

        // Connected curve line across thumbs
        var linePen = new Pen(new SolidColorBrush(accent), 2.0);
        for (int i = 0; i < curvePts.Count - 1; i++)
        {
            bool dimSegment = _highlightMode && _dragGainBand != i && _dragGainBand != i + 1;
            var segPen = dimSegment ? new Pen(new SolidColorBrush(Color.FromArgb(80, accent.R, accent.G, accent.B)), 1.4) : linePen;
            context.DrawLine(segPen, curvePts[i], curvePts[i + 1]);
        }

        var textPrimary = new SolidColorBrush(on
            ? Color.Parse(isLight ? "#181920" : "#E4E4EE")
            : Color.Parse(isLight ? "#7A7F92" : "#666678"));
        var textSecondary = new SolidColorBrush(on
            ? Color.Parse(isLight ? "#454959" : "#B4B4C6")
            : Color.Parse(isLight ? "#8A8FA3" : "#555568"));
        var thumbCore = new SolidColorBrush(Color.Parse(isLight ? "#FFFFFF" : "#111116"));
        var typeface = Typeface.Default;

        for (int i = 0; i < _bands.Count; i++)
        {
            bool dimBand = _highlightMode && _dragGainBand != i;
            Color bandColor = dimBand ? Color.FromArgb(100, accent.R, accent.G, accent.B) : accent;
            var bandBrush = new SolidColorBrush(bandColor);
            var pt = curvePts[i];

            // Fader hollow circular ring thumb
            double r = _bands.Count > 20 ? 4.4 : 5.8;
            if (_dragGainBand == i)
            {
                context.DrawEllipse(new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)), null, pt, r + 5, r + 5);
            }
            context.DrawEllipse(thumbCore, new Pen(bandBrush, 2.8), pt, r, r);

            // Gain readout directly above thumb (e.g. +2, -1, 0)
            if (on && !dimBand && (_bands.Count <= 20 || _dragGainBand == i))
            {
                double g = _bands[i].GainDb;
                string txt = Math.Abs(g) < 0.05 ? "0" : (g > 0 ? $"+{g:0}" : $"{g:0}");
                var valFt = new FormattedText(txt, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, _bands.Count > 15 ? 9.5 : 11.0, textPrimary);
                context.DrawText(valFt, new Point(pt.X - valFt.Width / 2.0, pt.Y - r - valFt.Height - 2));
            }

            // Frequency label under fader
            string freqStr = FormatFreq(_bands[i].FrequencyHz, _bands.Count >= 15);
            double fontSize = _bands.Count >= 20 ? 8.8 : 11.0;
            var freqFt = new FormattedText(freqStr, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, fontSize, textSecondary);
            context.DrawText(freqFt, new Point(pt.X - freqFt.Width / 2.0, labelY));

            // Rotary center-frequency knob (exact match for FxSound 10-band view!)
            if (showKnobs)
            {
                DrawRotaryFreqKnob(context, new Point(pt.X, knobCenterY), knobRadius, _bands[i], accent, on && !dimBand);
            }
        }
    }

    private static void DrawRotaryFreqKnob(DrawingContext context, Point center, double r, EqBandState band, Color accent, bool active)
    {
        // Rotary sweep matching FxEqualizer::FxBandCenterFreqSlider (210 deg -> 510 deg = 300 deg sweep around bottom)
        const double startDeg = 135.0; // bottom-left
        const double sweepTotalDeg = 270.0;
        double span = Math.Max(1.0, band.MaxFrequencyHz - band.MinFrequencyHz);
        double norm = Math.Clamp((band.FrequencyHz - band.MinFrequencyHz) / span, 0.0, 1.0);
        double activeSweepDeg = norm * sweepTotalDeg;

        var bgArcBrush = new SolidColorBrush(Color.FromArgb(
            AccentTheme.IsLight ? (active ? (byte)84 : (byte)48) : (active ? (byte)55 : (byte)32),
            accent.R, accent.G, accent.B));
        var fgArcBrush = new SolidColorBrush(accent);

        DrawArc(context, center, r, startDeg, sweepTotalDeg, bgArcBrush, 3.8);
        if (activeSweepDeg > 1.0)
            DrawArc(context, center, r, startDeg, activeSweepDeg, fgArcBrush, 3.8);

        // Rotary indicator thumb
        double angleRad = (startDeg + activeSweepDeg) * Math.PI / 180.0;
        var thumbPt = new Point(center.X + r * Math.Cos(angleRad), center.Y + r * Math.Sin(angleRad));
        context.DrawEllipse(new SolidColorBrush(Color.Parse(AccentTheme.IsLight ? "#FFFFFF" : "#111116")), new Pen(fgArcBrush, 2.2), thumbPt, 3.5, 3.5);
    }

    private static void DrawArc(DrawingContext context, Point center, double radius, double startDeg, double sweepDeg, IBrush brush, double thickness)
    {
        if (sweepDeg <= 0.1) return;
        double endDeg = startDeg + sweepDeg;
        double a0 = startDeg * Math.PI / 180.0;
        double a1 = endDeg * Math.PI / 180.0;
        var p0 = new Point(center.X + radius * Math.Cos(a0), center.Y + radius * Math.Sin(a0));
        var p1 = new Point(center.X + radius * Math.Cos(a1), center.Y + radius * Math.Sin(a1));

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false);
            ctx.ArcTo(p1, new Size(radius, radius), 0, sweepDeg > 180.0, SweepDirection.Clockwise);
            ctx.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(brush, thickness, lineCap: PenLineCap.Round), geo);
    }

    private static string FormatFreq(double hz, bool compactLabels)
    {
        if (hz >= 1000.0)
        {
            double khz = hz / 1000.0;
            return compactLabels
                ? $"{khz:0.#}k"
                : string.Create(CultureInfo.InvariantCulture, $"{khz:0.00} kHz");
        }
        return compactLabels
            ? $"{hz:0}"
            : string.Create(CultureInfo.InvariantCulture, $"{hz:0} Hz");
    }
}
