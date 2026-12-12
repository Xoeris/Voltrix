using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using XIME.Media.Spectrum;

namespace Musify;

/// <summary>
/// Avalonia port of Android's SpectrumLayout.
/// Renders smooth, musical-weighted animated vertical spectrum bars behind child content or as a visualizer background.
/// </summary>
public class SpectrumLayout : ContentControl, IOnSpectrumChangeListener
{
    public static readonly StyledProperty<Color> BarColorProperty =
        AvaloniaProperty.Register<SpectrumLayout, Color>(nameof(BarColor), Color.FromArgb(0x40, 0x2F, 0x7B, 0xFF));

    public static readonly StyledProperty<bool> SpectrumEnabledProperty =
        AvaloniaProperty.Register<SpectrumLayout, bool>(nameof(SpectrumEnabled), true);

    public static readonly StyledProperty<bool> IsMirroredProperty =
        AvaloniaProperty.Register<SpectrumLayout, bool>(nameof(IsMirrored), true);

    public static readonly StyledProperty<double> TargetUnitWidthProperty =
        AvaloniaProperty.Register<SpectrumLayout, double>(nameof(TargetUnitWidth), 6.0);

    public static readonly StyledProperty<double> MaxBarHeightRatioProperty =
        AvaloniaProperty.Register<SpectrumLayout, double>(nameof(MaxBarHeightRatio), 0.85);

    public static readonly StyledProperty<double> MinBarHeightProperty =
        AvaloniaProperty.Register<SpectrumLayout, double>(nameof(MinBarHeight), 2.0);

    public Color BarColor
    {
        get => GetValue(BarColorProperty);
        set => SetValue(BarColorProperty, value);
    }

    public bool SpectrumEnabled
    {
        get => GetValue(SpectrumEnabledProperty);
        set => SetValue(SpectrumEnabledProperty, value);
    }

    public bool IsMirrored
    {
        get => GetValue(IsMirroredProperty);
        set => SetValue(IsMirroredProperty, value);
    }

    public double TargetUnitWidth
    {
        get => GetValue(TargetUnitWidthProperty);
        set => SetValue(TargetUnitWidthProperty, value);
    }

    public double MaxBarHeightRatio
    {
        get => GetValue(MaxBarHeightRatioProperty);
        set => SetValue(MaxBarHeightRatioProperty, value);
    }

    public double MinBarHeight
    {
        get => GetValue(MinBarHeightProperty);
        set => SetValue(MinBarHeightProperty, value);
    }

    private const int MaxBars = 96;

    private SolidColorBrush? _cachedBrush;
    private Color _lastBrushColor;
    private long _lastRenderedRevision = -1;
    private readonly float[] _barMagnitudes = new float[MaxBars];
    private bool _attached;
    private bool _frameLoopActive;
    private long _lastPlayingMs;

    static SpectrumLayout()
    {
        AffectsRender<SpectrumLayout>(BarColorProperty, SpectrumEnabledProperty, IsMirroredProperty,
            TargetUnitWidthProperty, MaxBarHeightRatioProperty, MinBarHeightProperty);
    }

    public SpectrumLayout()
    {
        ClipToBounds = true;
    }

    public void OnSpectrumUpdate()
    {
        // Driven cleanly by VSync RequestAnimationFrame loop to stay synchronized with compositor frames.
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SpectrumEnabledProperty || change.Property == IsVisibleProperty)
        {
            SyncTimerState();
        }
    }

    private void SyncTimerState()
    {
        if (_attached && SpectrumEnabled && IsVisible)
        {
            _lastRenderedRevision = -1;
            InvalidateVisual();
            if (!_frameLoopActive)
            {
                _frameLoopActive = true;
                TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
            }
        }
        else
        {
            _frameLoopActive = false;
        }
    }

    private void OnAnimationFrame(TimeSpan timestamp)
    {
        if (!_frameLoopActive || !_attached || !SpectrumEnabled || !IsVisible)
        {
            _frameLoopActive = false;
            return;
        }

        if (XIME.Media.Spectrum.Spectrum.Instance.IsPlaybackActive) _lastPlayingMs = Environment.TickCount64;
        else if (Environment.TickCount64 - _lastPlayingMs > 1500)
        {
            // Paused and the bars have settled: look again shortly instead of redrawing at every screen refresh.
            DispatcherTimer.RunOnce(() => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame), TimeSpan.FromMilliseconds(250));
            return;
        }

        if (IsEffectivelyVisible)
        {
            // Avalonia 12.1.2's Wayland backend stalls ~90-111 ms whenever a RequestAnimationFrame
            // callback produces no visual invalidation. Always invalidate while visible so the
            // compositor stays locked to full display refresh rate.
            InvalidateVisual();
        }

        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(OnAnimationFrame);
    }

    public override void Render(DrawingContext context)
    {
        if (SpectrumEnabled)
        {
            DrawSpectrum(context);
        }

        base.Render(context);
    }

    private void DrawSpectrum(DrawingContext context)
    {
        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        double targetUnitWidth = Math.Max(2.0, TargetUnitWidth);
        int barCount = Math.Clamp((int)(w / targetUnitWidth), 1, MaxBars);
        double unitWidth = w / barCount;
        double barWidthPx = Math.Max(1.0, unitWidth * 0.7);
        double barInset = (unitWidth - barWidthPx) / 2.0;

        var brush = GetOrCreateBrush();
        var spectrum = Spectrum.Instance;
        _lastRenderedRevision = spectrum.FrameRevision;

        var magnitudes = _barMagnitudes.AsSpan(0, barCount);
        spectrum.SampleBars(magnitudes, IsMirrored);

        double maxBarH = MaxBarHeightRatio * h;
        double minBarH = MinBarHeight;
        double halfBarW = barWidthPx * 0.5;

        for (int i = 0; i < barCount; i++)
        {
            double barHeight = Math.Max(minBarH, maxBarH * magnitudes[i]);
            double left = i * unitWidth + barInset;
            double top = h - barHeight;
            double radius = Math.Min(halfBarW, barHeight * 0.5);

            // Extend bottom by radius (clipped cleanly at h by ClipToBounds) so uniform corner radius hits Skia's fast RRect path.
            context.DrawRectangle(brush, null, new Rect(left, top, barWidthPx, barHeight + radius), radius, radius);
        }
    }

    private IBrush GetOrCreateBrush()
    {
        var color = BarColor;
        if (_cachedBrush == null || color != _lastBrushColor)
        {
            _lastBrushColor = color;
            // SolidColorBrush avoids allocating & disposing 100+ native SKShader linear gradient instances per frame in Avalonia.Skia.
            _cachedBrush = new SolidColorBrush(Color.FromArgb((byte)(color.A * 0.55), color.R, color.G, color.B));
        }
        return _cachedBrush;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        SyncTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _frameLoopActive = false;
        base.OnDetachedFromVisualTree(e);
    }
}
