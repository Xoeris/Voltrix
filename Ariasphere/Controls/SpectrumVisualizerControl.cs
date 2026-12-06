using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Voltrix.Shared;

namespace VoltAfx.Controls;

/// <summary>
/// Full-width live mirrored capsule spectrum visualizer using FxSound's exact 10x14
/// symmetric sliding-window band algorithm, rendered in VoltMsc's glowing accent gradient.
/// </summary>
public sealed class SpectrumVisualizerControl : Control
{
    public const int BandCount = 10;
    public const int BarsPerBand = 14;
    private const int TotalBars = BandCount * BarsPerBand;

    private readonly double[] _bandValues = new double[BandCount];
    private readonly double[] _graphBars = new double[TotalBars];
    private bool _audioActive;

    public SpectrumVisualizerControl()
    {
        ClipToBounds = true;
        AccentTheme.Changed += () => Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    private const double FloorDb = -60;

    /// <summary>Bar height on a decibel scale: on a linear one, quiet playback stays a flat dotted line.</summary>
    private static double ToHeight(double amplitude) =>
        amplitude <= 0 ? 0 : Math.Clamp(1 - 20 * Math.Log10(amplitude) / FloorDb, 0.0, 1.0);

    public void PushSpectrum(double[] bands, bool audioActive)
    {
        _audioActive = audioActive;
        if (!audioActive)
        {
            Array.Clear(_graphBars);
            InvalidateVisual();
            return;
        }

        for (int i = 0; i < BandCount; i++)
        {
            double v = i < bands.Length && double.IsFinite(bands[i]) ? ToHeight(bands[i]) : 0.0;
            _bandValues[i] = v;

            int half = BarsPerBand / 2;
            for (int j = 0; j < half; j++)
            {
                double next = _graphBars[i * BarsPerBand + j + 1];
                _graphBars[i * BarsPerBand + j] = next;
                _graphBars[i * BarsPerBand + (BarsPerBand - 1) - j] = next;
            }
            _graphBars[i * BarsPerBand + half] = v;
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 8 || h <= 8) return;

        Color accent = AccentTheme.Accent;
        var brush = _audioActive
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(245, 0xFF, 0xE5, 0x85), 0.0),
                    new GradientStop(accent, 0.5),
                    new GradientStop(Color.FromArgb(245, 0xFF, 0xE5, 0x85), 1.0),
                ]
            }
            : new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(140, 0x6A, 0x6A, 0x7E), 0.0),
                    new GradientStop(Color.FromArgb(140, 0x6A, 0x6A, 0x7E), 1.0),
                ]
            };

        double padX = 24.0;
        double usableW = Math.Max(20.0, w - padX * 2.0);
        double dx = usableW / TotalBars;
        double barWidth = Math.Clamp(dx * 0.52, 2.0, 4.5);
        double centerY = h / 2.0;
        double maxBarH = h - 20.0;

        for (int i = 0; i < TotalBars; i++)
        {
            double raw = _graphBars[i];
            double barH = raw <= 0.004 ? 1.8 : Math.Max(2.0, raw * maxBarH);
            double x = padX + i * dx + (dx - barWidth) / 2.0;
            double y = centerY - barH / 2.0;
            context.DrawRectangle(brush, null, new RoundedRect(new Rect(x, y, barWidth, barH), barWidth / 2.0));
        }
    }
}
