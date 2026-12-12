using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Medialux;

/// <summary>
/// A thin lane drawn under a seek bar, on the same time scale:
/// • a faint segment at the end of the song marks where it starts fading out (the first half of the crossfade);
/// • after a song change, a bright segment at the start fills as the new song fades in (the second half).
/// It never takes clicks, so seeking works as before.
/// </summary>
public sealed class CrossfadeLane : Control
{
    public static readonly StyledProperty<double> DurationProperty = AvaloniaProperty.Register<CrossfadeLane, double>(nameof(Duration));
    public static readonly StyledProperty<double> ZoneMsProperty = AvaloniaProperty.Register<CrossfadeLane, double>(nameof(ZoneMs));
    public static readonly StyledProperty<double> FadeMsProperty = AvaloniaProperty.Register<CrossfadeLane, double>(nameof(FadeMs));
    public static readonly StyledProperty<double> ProgressProperty = AvaloniaProperty.Register<CrossfadeLane, double>(nameof(Progress), -1);

    /// <summary>Song length in ms.</summary>
    public double Duration { get => GetValue(DurationProperty); set => SetValue(DurationProperty, value); }
    /// <summary>Crossfade setting in ms: the length of the end-of-song zone.</summary>
    public double ZoneMs { get => GetValue(ZoneMsProperty); set => SetValue(ZoneMsProperty, value); }
    /// <summary>Length of the running crossfade in ms.</summary>
    public double FadeMs { get => GetValue(FadeMsProperty); set => SetValue(FadeMsProperty, value); }
    /// <summary>0..1 while a crossfade runs, -1 otherwise.</summary>
    public double Progress { get => GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    private static readonly IBrush Zone = new SolidColorBrush(Color.Parse("#0A84C6"), 0.28);
    private static readonly IBrush FadeTrack = new SolidColorBrush(Color.Parse("#0A84C6"), 0.22);
    private static readonly IBrush FadeFill = new SolidColorBrush(Color.Parse("#0A84C6"));

    static CrossfadeLane()
    {
        AffectsRender<CrossfadeLane>(DurationProperty, ZoneMsProperty, FadeMsProperty, ProgressProperty);
        IsHitTestVisibleProperty.OverrideDefaultValue<CrossfadeLane>(false);
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 3);

    public override void Render(DrawingContext context)
    {
        double total = Duration, width = Bounds.Width, height = Bounds.Height;
        if (total <= 0 || width <= 0) return;
        double radius = height / 2;

        // Where the automatic crossfade into the next song will start.
        if (ZoneMs > 0 && ZoneMs < total)
        {
            double w = width * ZoneMs / total;
            context.DrawRectangle(Zone, null, new RoundedRect(new Rect(width - w, 0, w, height), radius));
        }

        // The crossfade that is running now: the new song fading in over its first seconds.
        if (Progress >= 0 && FadeMs > 0)
        {
            double w = width * Math.Min(1, FadeMs / total);
            context.DrawRectangle(FadeTrack, null, new RoundedRect(new Rect(0, 0, w, height), radius));
            context.DrawRectangle(FadeFill, null, new RoundedRect(new Rect(0, 0, Math.Max(height, w * Math.Clamp(Progress, 0, 1)), height), radius));
        }
    }
}
