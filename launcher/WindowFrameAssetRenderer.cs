using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using System.Collections.Concurrent;

namespace VoltDsk;

internal static class WindowFrameAssetRenderer
{
    private const int Width = 138;
    private const int Height = 40;
    private const int RasterScale = 4;
    private static readonly ConcurrentDictionary<ulong, string> RenderedTitles = new();
    private static readonly ConcurrentDictionary<ulong, DateTime> IconRetryAfter = new();
    private static readonly ConcurrentDictionary<ulong, byte> IconsResolved = new();
    private static readonly ConcurrentDictionary<ulong, DateTime> LastRenderedAt = new();

    public static void WriteControls(
        Canvas host,
        WindowFrameControlStrip controls)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;

        try
        {
            Directory.CreateDirectory(directory);
            var oldOpacity = host.Opacity;
            host.Opacity = 1;
            host.UpdateLayout();

            controls.Measure(new Size(Width, Height));
            controls.Arrange(new Rect(0, 0, Width, Height));
            using var bitmap = new RenderTargetBitmap(
                new PixelSize(Width * RasterScale, Height * RasterScale),
                new Vector(96 * RasterScale, 96 * RasterScale));
            bitmap.Render(controls);
            var path = Path.Combine(directory, "controls.png");
            var temporaryPath = path + ".tmp";
            bitmap.Save(temporaryPath, PngBitmapEncoderOptions.Default);
            File.Move(temporaryPath, path, overwrite: true);

            host.Opacity = oldOpacity;
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"Could not render Avalonia window controls: {error.Message}");
        }
        finally
        {
            host.Opacity = 0;
        }
    }

    public static void RefreshWindowTitles(Canvas host, WindowFrameBrand brandControl)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;

        var oldOpacity = host.Opacity;
        try
        {
            host.Opacity = 1;
            foreach (var titlePath in Directory.EnumerateFiles(directory, "window-*.title"))
            {
                var idText = Path.GetFileName(titlePath)[7..^6];
                if (!ulong.TryParse(idText, out var id)) continue;
                string[] metadata;
                try { metadata = File.ReadAllLines(titlePath); }
                catch (IOException) { continue; }
                if (metadata.Length == 0) continue;
                var appId = metadata[0].Trim();
                var title = metadata.Length > 1 ? metadata[1].Trim() : appId;
                var renderKey = $"{appId}\0{title}";
                var sameTitle = RenderedTitles.TryGetValue(id, out var previous) && previous == renderKey;
                if (!sameTitle)
                {
                    IconsResolved.TryRemove(id, out _);
                    IconRetryAfter.TryRemove(id, out _);
                }
                if (title.Length == 0 || sameTitle && IconsResolved.ContainsKey(id)) continue;
                // A title that changes several times a second (terminal spinners) is re-rendered at most twice a second;
                // the next timer tick picks up the latest one.
                if (!sameTitle && LastRenderedAt.TryGetValue(id, out var lastRender) && DateTime.UtcNow - lastRender < TimeSpan.FromMilliseconds(500)) continue;
                if (sameTitle && IconRetryAfter.TryGetValue(id, out var retryAt) && DateTime.UtcNow < retryAt) continue;

                // Rasterize an independent visual tree for each window. Reusing
                // one tree in a tight batch can snapshot the previous title.
                var windowBrand = new WindowFrameBrand { Title = title };
                host.Children.Add(windowBrand);
                var applicationIcon = DesktopIconResolver.LoadForAppId(appId);
                if (applicationIcon is not null)
                {
                    windowBrand.ApplicationIcon = applicationIcon;
                    IconsResolved[id] = 1;
                    IconRetryAfter.TryRemove(id, out _);
                }
                else
                {
                    // Keep the title visible, but retry the icon periodically
                    // so transient desktop-file or icon-theme lookup failures
                    // do not leave the fallback logo for the whole session.
                    IconRetryAfter[id] = DateTime.UtcNow.AddSeconds(2);
                }
                windowBrand.Measure(new Size(176, Height));
                windowBrand.Arrange(new Rect(0, 0, 176, Height));
                host.UpdateLayout();
                using var bitmap = new RenderTargetBitmap(
                    new PixelSize(176 * RasterScale, Height * RasterScale),
                    new Vector(96 * RasterScale, 96 * RasterScale));
                bitmap.Render(windowBrand);
                var path = Path.Combine(directory, $"brand-{id}.png");
                var temporaryPath = path + ".tmp";
                bitmap.Save(temporaryPath, PngBitmapEncoderOptions.Default);
                File.Move(temporaryPath, path, overwrite: true);
                host.Children.Remove(windowBrand);
                RenderedTitles[id] = renderKey;
                LastRenderedAt[id] = DateTime.UtcNow;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine($"Could not render Avalonia window title: {error.Message}");
        }
        finally
        {
            host.Opacity = oldOpacity;
        }
    }
}
