using System.Collections;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Medialux.Core;

namespace Medialux;

/// <summary>
/// Renders a playlist cover mosaic: 1 art = full, 2 = side-by-side, 3 = one left + two stacked right, 4 = 2×2 grid.
/// Falls back to nothing when the list is empty (let the parent show its placeholder icon).
/// </summary>
public class PlaylistMosaicCover : Control
{
    public static readonly StyledProperty<IList?> CoverArtsProperty =
        AvaloniaProperty.Register<PlaylistMosaicCover, IList?>(nameof(CoverArts));

    public IList? CoverArts
    {
        get => GetValue(CoverArtsProperty);
        set => SetValue(CoverArtsProperty, value);
    }

    static PlaylistMosaicCover()
    {
        AffectsRender<PlaylistMosaicCover>(CoverArtsProperty);
        AffectsMeasure<PlaylistMosaicCover>(CoverArtsProperty);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var arts = CoverArts;
        if (arts == null || arts.Count == 0) return;

        var converter = AlbumArtConverter.Instance;
        var bitmaps = new List<Bitmap>();
        foreach (var item in arts)
        {
            if (item is string path &&
                converter.Convert(path, typeof(Bitmap), null, CultureInfo.InvariantCulture) is Bitmap bmp)
            {
                bitmaps.Add(bmp);
            }
            if (bitmaps.Count >= 4) break;
        }

        if (bitmaps.Count == 0) return;

        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        const double gap = 1.5;

        switch (bitmaps.Count)
        {
            case 1:
                DrawCover(context, bitmaps[0], bounds);
                break;

            case 2:
            {
                double halfW = (bounds.Width - gap) / 2;
                DrawCover(context, bitmaps[0], new Rect(0, 0, halfW, bounds.Height));
                DrawCover(context, bitmaps[1], new Rect(halfW + gap, 0, halfW, bounds.Height));
                break;
            }

            case 3:
            {
                double halfW = (bounds.Width - gap) / 2;
                double halfH = (bounds.Height - gap) / 2;
                DrawCover(context, bitmaps[0], new Rect(0, 0, halfW, bounds.Height));
                DrawCover(context, bitmaps[1], new Rect(halfW + gap, 0, halfW, halfH));
                DrawCover(context, bitmaps[2], new Rect(halfW + gap, halfH + gap, halfW, halfH));
                break;
            }

            default: // 4+
            {
                double halfW = (bounds.Width - gap) / 2;
                double halfH = (bounds.Height - gap) / 2;
                DrawCover(context, bitmaps[0], new Rect(0, 0, halfW, halfH));
                DrawCover(context, bitmaps[1], new Rect(halfW + gap, 0, halfW, halfH));
                DrawCover(context, bitmaps[2], new Rect(0, halfH + gap, halfW, halfH));
                DrawCover(context, bitmaps[3], new Rect(halfW + gap, halfH + gap, halfW, halfH));
                break;
            }
        }
    }

    private static void DrawCover(DrawingContext ctx, Bitmap bmp, Rect dest)
    {
        // UniformToFill: scale to fill the dest rect, clipping overflow
        double scaleX = dest.Width / bmp.PixelSize.Width;
        double scaleY = dest.Height / bmp.PixelSize.Height;
        double scale = Math.Max(scaleX, scaleY);

        double srcW = dest.Width / scale;
        double srcH = dest.Height / scale;
        double srcX = (bmp.PixelSize.Width - srcW) / 2;
        double srcY = (bmp.PixelSize.Height - srcH) / 2;

        var srcRect = new Rect(srcX, srcY, srcW, srcH);
        ctx.DrawImage(bmp, srcRect, dest);
    }
}
