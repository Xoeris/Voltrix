using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using SkiaSharp;

namespace VoltDsk;

/// <summary>
/// Inactive rail icons are a dark white, and turn dark only where the wallpaper behind them is too bright for that.
/// The compositor reports how bright the rail's backdrop is, windows included; without a report the wallpaper is used.
/// </summary>
public partial class MainWindow
{
    private static readonly IBrush InactiveOnDark = new SolidColorBrush(Color.Parse("#E4E6EC"));
    private static readonly IBrush InactiveOnBright = new SolidColorBrush(Color.Parse("#3C404B"));

    /// <summary>A small, softened copy of the current wallpaper.</summary>
    private static volatile SKBitmap? _wallpaperSample;

    private static readonly string RailReportPath = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/tmp", "voltrix-rail-brightness");

    /// <summary>The compositor's last report: the rail's top and height, then brightness (0..255) from top to bottom.</summary>
    private static double[]? _railReport;

    private DispatcherTimer? _railReportTimer;
    private DateTime _railReportWritten;

    private void WatchRailBackdrop()
    {
        if (_railReportTimer is not null) return;
        _railReportTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) =>
        {
            try
            {
                var written = File.GetLastWriteTimeUtc(RailReportPath);
                if (written == _railReportWritten || !File.Exists(RailReportPath)) return;
                var values = File.ReadAllText(RailReportPath).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                if (values.Length < 3 || values[1] <= 0) return;   // caught mid-write: read it again next tick
                _railReportWritten = written;
                _railReport = values;
                RefreshAllSidebarIconTints();
                ApplyZenithVisualState();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { }
        });
        _railReportTimer.Start();
    }

    private static void KeepWallpaperSample(SKImage blurred)
    {
        var sample = new SKBitmap(96, 54);
        using (var canvas = new SKCanvas(sample))
            canvas.DrawImage(blurred, new SKRect(0, 0, sample.Width, sample.Height));
        _wallpaperSample = sample;
    }

    private static IBrush InactiveTintFor(Control icon)
    {
        var sample = _wallpaperSample;
        if (_railReport is { } report && TopLevel.GetTopLevel(icon) is { } top &&
            icon.TranslatePoint(new Point(0, icon.Bounds.Height / 2), top) is { } centre)
        {
            var band = Math.Clamp((int)((centre.Y - report[0]) / report[1] * (report.Length - 2)), 0, report.Length - 3);
            return report[band + 2] / 255.0 > 0.70 ? InactiveOnBright : InactiveOnDark;
        }
        if (sample is null || TopLevel.GetTopLevel(icon) is not { } window ||
            icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), window) is not { } at ||
            window.ClientSize.Width < 1 || window.ClientSize.Height < 1)
            return InactiveOnDark;

        // The wallpaper fills the screen and is cropped around its centre.
        var view = window.ClientSize;
        var scale = Math.Max(view.Width / sample.Width, view.Height / sample.Height);
        var x = (int)((at.X + (sample.Width * scale - view.Width) / 2) / scale);
        var y = (int)((at.Y + (sample.Height * scale - view.Height) / 2) / scale);
        var colour = sample.GetPixel(Math.Clamp(x, 0, sample.Width - 1), Math.Clamp(y, 0, sample.Height - 1));

        // Perceived brightness, so a saturated yellow or cyan counts as bright and a deep blue as dark.
        var brightness = (0.299 * colour.Red + 0.587 * colour.Green + 0.114 * colour.Blue) / 255.0;
        return brightness > 0.70 ? InactiveOnBright : InactiveOnDark;
    }

    private void RefreshInactiveTintsSoon() => Dispatcher.UIThread.Post(() =>
    {
        WatchRailBackdrop();
        RefreshAllSidebarIconTints();
        ApplyZenithVisualState();
    }, DispatcherPriority.Background);
}
