using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>Timing curves and drawing primitives shared by the film scenes.</summary>
internal static class Fx
{
    /// <summary>Decodes up front: a lazy image can be decoded again in the middle of playback.</summary>
    public static SKImage? Load(string path)
    {
        if (!File.Exists(path)) return null;
        using var encoded = SKImage.FromEncodedData(path);
        return encoded?.ToRasterImage(true);
    }

    public static float Clamp(float v) => Math.Clamp(v, 0f, 1f);
    public static float Lerp(float a, float b, float t) => a + (b - a) * t;
    public static float Seg(float t, float a, float b) => Clamp((t - a) / (b - a));
    public static float Out(float t) => 1 - MathF.Pow(1 - Clamp(t), 4);
    public static float In(float t) => MathF.Pow(Clamp(t), 3);
    public static float InOut(float t)
    {
        t = Clamp(t);
        return t < .5f ? 8 * t * t * t * t : 1 - MathF.Pow(-2 * t + 2, 4) / 2;
    }

    /// <summary>Under-damped spring from 0 to 1, started at <paramref name="start"/> seconds.</summary>
    public static float Spring(float t, float start, float response = .55f, float damping = .72f)
    {
        var x = t - start;
        if (x <= 0) return 0;
        var w = MathF.Tau / response;
        var wd = w * MathF.Sqrt(1 - damping * damping);
        return 1 - MathF.Exp(-damping * w * x) * (MathF.Cos(wd * x) + damping * w / wd * MathF.Sin(wd * x));
    }

    public static SKColor Hex(string hex, float alpha = 1) => SKColor.Parse(hex).WithAlpha((byte)(255 * Clamp(alpha)));
    public static readonly SKSamplingOptions Smooth = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private static readonly SKSamplingOptions Crisp = new(SKFilterMode.Linear, SKMipmapMode.Nearest);

    private static readonly SKTypeface Bold = SKTypeface.FromFamilyName("Inter", SKFontStyle.Bold);
    private static readonly SKTypeface Regular = SKTypeface.FromFamilyName("Inter", SKFontStyle.Normal);

    public static float Measure(string text, float size, bool bold = true)
    {
        using var font = new SKFont(bold ? Bold : Regular, size) { Subpixel = true };
        return font.MeasureText(text);
    }

    public static void Text(SKCanvas c, string text, float x, float y, float size, SKColor color,
        bool bold = true, SKTextAlign align = SKTextAlign.Center)
    {
        if (color.Alpha == 0) return;
        using var font = new SKFont(bold ? Bold : Regular, size) { Subpixel = true, Edging = SKFontEdging.Antialias, LinearMetrics = true };
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        c.DrawText(text, x, y, align, font, paint);
    }

    public static void Glow(SKCanvas c, float x, float y, float radius, SKColor color)
    {
        using var shader = SKShader.CreateRadialGradient(new SKPoint(x, y), radius,
            new[] { color, color.WithAlpha((byte)(color.Alpha * .45f)), color.WithAlpha(0) },
            new[] { 0f, .45f, 1f }, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsAntialias = true, IsDither = true };
        c.DrawCircle(x, y, radius, paint);
    }

    /// <summary>Maps a w×h plane, centred on (cx,cy) and rotated in 3D (degrees), onto the screen.</summary>
    public static SKMatrix Tilt(float cx, float cy, float w, float h, float rx, float ry, float rz, float scale = 1, float focal = 2200)
    {
        const float D = MathF.PI / 180;
        float sx = MathF.Sin(rx * D), kx = MathF.Cos(rx * D), sy = MathF.Sin(ry * D), ky = MathF.Cos(ry * D);
        float sz = MathF.Sin(rz * D), kz = MathF.Cos(rz * D);
        // R = Rz * Ry * Rx, first two columns.
        float r00 = kz * ky, r01 = kz * sy * sx - sz * kx;
        float r10 = sz * ky, r11 = sz * sy * sx + kz * kx;
        float r20 = -sy, r21 = ky * sx;
        var m = new SKMatrix
        {
            ScaleX = scale * (focal * r00 + cx * r20) / focal, SkewX = scale * (focal * r01 + cx * r21) / focal, TransX = cx,
            SkewY = scale * (focal * r10 + cy * r20) / focal, ScaleY = scale * (focal * r11 + cy * r21) / focal, TransY = cy,
            Persp0 = scale * r20 / focal, Persp1 = scale * r21 / focal, Persp2 = 1,
        };
        return m.PreConcat(SKMatrix.CreateTranslation(-w / 2, -h / 2));
    }

    public static void Image(SKCanvas c, SKImage? image, SKRect dest, float alpha = 1)
    {
        if (image is null || alpha <= 0) return;
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * Clamp(alpha))), IsAntialias = true };
        var shrink = dest.Width * c.TotalMatrix.ScaleX / image.Width;
        c.DrawImage(image, dest, shrink is > .3f and < .75f ? Crisp : Smooth, paint);
    }

    /// <summary>Draws the image so that it covers the destination without stretching.</summary>
    public static void Cover(SKCanvas c, SKImage? image, SKRect dest, float alpha = 1)
    {
        if (image is null) return;
        var s = Math.Max(dest.Width / image.Width, dest.Height / image.Height);
        c.Save();
        c.ClipRect(dest, antialias: true);
        Image(c, image, SKRect.Create(dest.MidX - image.Width * s / 2, dest.MidY - image.Height * s / 2, image.Width * s, image.Height * s), alpha);
        c.Restore();
    }

    private static readonly SKImage ShadowSprite = BakeShadow();

    private static SKImage BakeShadow()
    {
        using var surface = SKSurface.Create(new SKImageInfo(256, 256));
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 24) };
        surface.Canvas.DrawRoundRect(new SKRect(64, 64, 192, 192), 32, 32, paint);
        return surface.Snapshot();
    }

    public static void Shadow(SKCanvas c, SKRect r, float spread, float alpha, float drop = 30)
    {
        var outer = r;
        outer.Inflate(spread, spread);
        outer.Offset(0, drop);
        using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * Clamp(alpha))) };
        c.DrawImageNinePatch(ShadowSprite, new SKRectI(112, 112, 144, 144), outer, SKFilterMode.Linear, paint);
    }

    public static void Rim(SKCanvas c, SKRect r, float radius, float alpha, float width = 2)
    {
        using var shader = SKShader.CreateLinearGradient(new SKPoint(r.Left, r.Top), new SKPoint(r.Right, r.Bottom),
            new[] { Hex("#FFFFFF", .85f * alpha), Hex("#FFFFFF", .08f * alpha), Hex("#FFFFFF", .05f * alpha), Hex("#FFE55C", .7f * alpha) },
            new[] { 0f, .35f, .68f, 1f }, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, Style = SKPaintStyle.Stroke, StrokeWidth = width, IsAntialias = true };
        c.DrawRoundRect(r, radius, radius, paint);
    }

    public static void Cursor(SKCanvas c, float x, float y, float size, float click, float alpha = 1)
    {
        if (alpha <= 0) return;
        if (click is > 0 and < 1)
        {
            using var ring = new SKPaint { Color = Hex("#FFDE00", (1 - click) * alpha), Style = SKPaintStyle.Stroke, StrokeWidth = 5 * (1 - click) + 1, IsAntialias = true };
            c.DrawCircle(x, y, 12 + 90 * Out(click), ring);
        }
        var s = size * (1 - .18f * MathF.Sin(MathF.PI * Clamp(click * 2.5f)));
        using var path = new SKPath();
        path.MoveTo(x, y);
        path.LineTo(x + s, y + s * .42f);
        path.LineTo(x + s * .56f, y + s * .56f);
        path.LineTo(x + s * .42f, y + s);
        path.Close();
        Glow(c, x + s * .4f, y + s * .4f, s * 1.5f, Hex("#FFDE00", .35f * alpha));
        using var fill = new SKPaint { Color = Hex("#FFF4A8", alpha), IsAntialias = true };
        c.DrawPath(path, fill);
    }
}
