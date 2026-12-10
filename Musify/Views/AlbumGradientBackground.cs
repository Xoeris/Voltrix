using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using SkiaSharp;

namespace Musify.Views;

/// <summary>Crystal blur of the app layer underneath, with color fields sampled from the current cover blended on top. Rendered into a small double-buffered bitmap for near-zero fill cost.</summary>
public sealed class AlbumGradientBackground : Control
{
    private const int BufW = 320;
    private const int BufH = 180;
    private const byte GradientAlpha = 180; // how strongly the color fields cover the layer below

    public static readonly StyledProperty<string?> ArtworkProperty =
        AvaloniaProperty.Register<AlbumGradientBackground, string?>(nameof(Artwork));
    public string? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    private static readonly Color[] Fallback = { Color.Parse("#414875"), Color.Parse("#663B62"), Color.Parse("#245965") };
    private Color[] _colors = (Color[])Fallback.Clone();
    private Color[] _target = (Color[])Fallback.Clone();
    private SKBitmap? _below; // crystal-blurred snapshot of what the page covers
    private readonly DispatcherTimer _timer;
    private readonly WriteableBitmap?[] _buffers = new WriteableBitmap?[2];
    private int _frontBuffer;
    private int _generation;
    private double _phase = 0.65;
    private bool _dirty = true;

    public AlbumGradientBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        // LowQuality in Skia is pure Bilinear filtering without regenerating mipmaps on every WriteableBitmap lock.
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.LowQuality);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(66) };
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible)
            {
                _timer.Stop();
                return;
            }
            _phase += 0.045; // one full drift roughly every 9 seconds
            for (int i = 0; i < 3; i++)
            {
                var next = Mix(_colors[i], _target[i], 0.14);
                bool close = Math.Abs(next.R - _target[i].R) <= 1 &&
                             Math.Abs(next.G - _target[i].G) <= 1 &&
                             Math.Abs(next.B - _target[i].B) <= 1;
                // Rounding stalls a few steps short of the target, so snap once nothing moves.
                _colors[i] = close || next == _colors[i] ? _target[i] : next;
            }
            RenderToBackBuffer();
            InvalidateVisual();
        };
    }
    public void SetAnimating(bool active)
    {
        if (active)
        {
            RenderToBackBuffer();
            InvalidateVisual();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        for (int i = 0; i < _buffers.Length; i++)
        {
            _buffers[i]?.Dispose();
            _buffers[i] = null;
        }
        _dirty = true;
        base.OnDetachedFromVisualTree(e);
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtworkProperty) LoadPalette(Artwork);
    }
    private async void LoadPalette(string? path)
    {
        int generation = ++_generation;
        var palette = await Task.Run(() => Extract(path));
        if (generation != _generation) return;
        _target = palette;
        _dirty = true;
        if (IsEffectivelyVisible)
        {
            RenderToBackBuffer();
            InvalidateVisual();
            _timer.Start();
        }
    }
    private static Color[] Extract(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return (Color[])Fallback.Clone();
            using var codec = SKCodec.Create(path);
            if (codec == null) return (Color[])Fallback.Clone();
            var size = codec.GetScaledDimensions(64f / Math.Max(codec.Info.Width, codec.Info.Height));
            using var bitmap = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height));
            if (bitmap == null) return (Color[])Fallback.Clone();
            var bins = new System.Collections.Generic.Dictionary<int, (long R, long G, long B, int Count)>();
            int stride = Math.Max(1, Math.Max(bitmap.Width, bitmap.Height) / 64);
            for (int y = 0; y < bitmap.Height; y += stride)
            for (int x = 0; x < bitmap.Width; x += stride)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Alpha < 128 || Math.Max(c.Red, Math.Max(c.Green, c.Blue)) < 25) continue;
                int key = (c.Red / 32 << 6) | (c.Green / 32 << 3) | c.Blue / 32;
                bins.TryGetValue(key, out var b);
                bins[key] = (b.R + c.Red, b.G + c.Green, b.B + c.Blue, b.Count + 1);
            }
            var ranked = bins.Values.OrderByDescending(b => b.Count * (0.08 + Chroma(b.R / b.Count, b.G / b.Count, b.B / b.Count))).Select(b => Color.FromRgb((byte)(b.R / b.Count), (byte)(b.G / b.Count), (byte)(b.B / b.Count))).ToList();
            if (ranked.Count == 0) return (Color[])Fallback.Clone();
            var selected = new System.Collections.Generic.List<Color> { ranked[0] };
            foreach (var c in ranked.Skip(1))
            {
                if (selected.All(s => Math.Abs(s.R - c.R) + Math.Abs(s.G - c.G) + Math.Abs(s.B - c.B) > 110)) selected.Add(c);
                if (selected.Count == 3) break;
            }
            while (selected.Count < 3) selected.Add(ranked[Math.Min(selected.Count, ranked.Count - 1)]);
            return selected.Select(Vivid).ToArray();
        }
        catch { return (Color[])Fallback.Clone(); }
    }
    /// <summary>Snapshots the sibling layers under <paramref name="page"/> and keeps them, crystal-blurred, as the backdrop.</summary>
    public void CaptureBelow(Control page)
    {
        var area = page.Bounds;
        if (page.Parent is not Panel host || area.Width < 1 || area.Height < 1) return;
        double sx = BufW / area.Width, sy = BufH / area.Height;
        using var target = new RenderTargetBitmap(new PixelSize(BufW, BufH));
        using (var context = target.CreateDrawingContext())
        {
            var layers = host.Children
                .Where(c => c != page && c.IsVisible && c.ZIndex < page.ZIndex && c.Bounds.Intersects(area))
                .OrderBy(c => c.ZIndex);
            foreach (var layer in layers)
            {
                var b = layer.Bounds;
                var size = new PixelSize(Math.Max(1, (int)Math.Ceiling(b.Width * sx)), Math.Max(1, (int)Math.Ceiling(b.Height * sy)));
                using var shot = new RenderTargetBitmap(size, new Vector(96 * sx, 96 * sy));
                shot.Render(layer);
                context.DrawImage(shot, new Rect(0, 0, size.Width, size.Height),
                    new Rect((b.X - area.X) * sx, (b.Y - area.Y) * sy, size.Width, size.Height));
            }
        }
        using var png = new MemoryStream();
        target.Save(png);
        png.Position = 0;
        using var snapshot = SKBitmap.Decode(png);
        if (snapshot == null) return;
        _below?.Dispose();
        _below = Crystallize(snapshot);
        _dirty = true;
        InvalidateVisual();
    }
    /// <summary>The Voltrix compositor's "Crystal" blur material (flat body, no rim): blur, a 1.32 saturation boost,
    /// a faint cool lift with a top-down sheen, and darkening of near-white areas so the lyrics stay readable.</summary>
    private static SKBitmap Crystallize(SKBitmap source)
    {
        var result = new SKBitmap(new SKImageInfo(BufW, BufH, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(result))
        {
            canvas.Clear(new SKColor(18, 17, 24));
            using var blur = SKImageFilter.CreateBlur(2.5f, 2.5f, SKShaderTileMode.Clamp);
            using var paint = new SKPaint { ImageFilter = blur };
            canvas.DrawBitmap(source, SKRect.Create(BufW, BufH), paint);
        }
        for (int y = 0; y < BufH; y++)
        {
            float sheen = 0.032f + (0.006f - 0.032f) * y / BufH;
            for (int x = 0; x < BufW; x++)
            {
                var p = result.GetPixel(x, y);
                float r = p.Red / 255f, g = p.Green / 255f, b = p.Blue / 255f;
                float luma = 0.299f * r + 0.587f * g + 0.114f * b;
                float t = Math.Clamp((luma - 0.55f) / 0.40f, 0f, 1f);
                float dim = 1f - 0.62f * t * t * (3f - 2f * t);
                byte Tone(float c, float sky)
                {
                    c = Math.Clamp(luma + (c - luma) * 1.32f, 0f, 1f);
                    c += (sky - c) * 0.045f + sheen;
                    return (byte)Math.Round(Math.Clamp(c * dim, 0f, 1f) * 255f);
                }
                result.SetPixel(x, y, new SKColor(Tone(r, 0.94f), Tone(g, 0.97f), Tone(b, 1.0f)));
            }
        }
        return result;
    }
    private static double Chroma(long r, long g, long b) => (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) / 255.0;
    private static Color Vivid(Color c)
    {
        double luma = 0.299 * c.R + 0.587 * c.G + 0.114 * c.B;
        byte Boost(byte v) => (byte)Math.Clamp(luma + (v - luma) * 1.45, 0, 255);
        return Color.FromRgb(Boost(c.R), Boost(c.G), Boost(c.B));
    }
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    private void RenderToBackBuffer()
    {
        int back = 1 - _frontBuffer;
        var bmp = _buffers[back] ??= new WriteableBitmap(
            new PixelSize(BufW, BufH),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);

        using (var fb = bmp.Lock())
        {
            var info = new SKImageInfo(BufW, BufH, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create(info, fb.Address, fb.RowBytes);
            if (surface != null)
            {
                var canvas = surface.Canvas;
                var baseCol = Mix(_colors[0], Colors.Black, 0.35);
                var baseColor = new SKColor(baseCol.R, baseCol.G, baseCol.B, 255);
                canvas.Clear(baseColor);
                if (_below != null) canvas.DrawBitmap(_below, 0, 0);
                // With nothing captured the gradient is opaque; otherwise it lets the layer below through.
                using var tint = new SKPaint { Color = SKColors.Black.WithAlpha(_below != null ? GradientAlpha : (byte)255) };
                canvas.SaveLayer(tint);
                canvas.DrawColor(baseColor);
                using var paint = new SKPaint { IsAntialias = false, IsDither = true };
                float rx = BufW * 0.68f;
                float ry = BufH * 0.80f;
                float radius = MathF.Max(rx, ry);
                for (int i = 0; i < 3; i++)
                {
                    float cx = (float)(BufW * (0.5 + 0.42 * Math.Sin(_phase + i * 2.1)));
                    float cy = (float)(BufH * (0.5 + 0.42 * Math.Cos(_phase * 0.73 + i * 2.1)));
                    var c = _colors[i];
                    using var shader = SKShader.CreateRadialGradient(
                        new SKPoint(cx, cy),
                        radius,
                        new[] { new SKColor(c.R, c.G, c.B, 255), new SKColor(c.R, c.G, c.B, 0) },
                        new[] { 0f, 1f },
                        SKShaderTileMode.Clamp);
                    paint.Shader = shader;
                    canvas.DrawRect(0, 0, BufW, BufH, paint);
                }
                canvas.Restore();
                paint.Shader = null;
                paint.Color = new SKColor(0, 0, 0, 60);
                canvas.DrawRect(0, 0, BufW, BufH, paint);
            }
        }

        _frontBuffer = back;
        _dirty = false;
    }

    public override void Render(DrawingContext context)
    {
        if (Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (_dirty || _buffers[_frontBuffer] == null) RenderToBackBuffer();
        var bmp = _buffers[_frontBuffer];
        if (bmp != null)
        {
            context.DrawImage(bmp, new Rect(0, 0, BufW, BufH), new Rect(Bounds.Size));
        }
    }
}
