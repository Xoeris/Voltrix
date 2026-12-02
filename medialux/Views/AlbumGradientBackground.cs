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

namespace Medialux.Views;

/// <summary>Slowly drifting color fields sampled from the current cover, rendered into a tiny double-buffered bitmap for near-zero fill cost.</summary>
public sealed class AlbumGradientBackground : Control
{
    private const int BufW = 64;
    private const int BufH = 36;

    public static readonly StyledProperty<string?> ArtworkProperty =
        AvaloniaProperty.Register<AlbumGradientBackground, string?>(nameof(Artwork));
    public string? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    private static readonly Color[] Fallback = { Color.Parse("#414875"), Color.Parse("#663B62"), Color.Parse("#245965") };
    private Color[] _colors = (Color[])Fallback.Clone();
    private Color[] _target = (Color[])Fallback.Clone();
    private readonly DispatcherTimer _timer;
    private readonly WriteableBitmap?[] _buffers = new WriteableBitmap?[2];
    private int _frontBuffer;
    private int _generation;
    private const double _phase = 0.65;
    private bool _dirty = true;

    public AlbumGradientBackground()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        // LowQuality in Skia is pure Bilinear filtering without regenerating mipmaps on every WriteableBitmap lock.
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.LowQuality);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        _timer.Tick += (_, _) =>
        {
            if (!IsEffectivelyVisible)
            {
                _timer.Stop();
                return;
            }
            bool converged = true;
            for (int i = 0; i < 3; i++)
            {
                var next = Mix(_colors[i], _target[i], 0.14);
                if (Math.Abs(next.R - _target[i].R) > 1 ||
                    Math.Abs(next.G - _target[i].G) > 1 ||
                    Math.Abs(next.B - _target[i].B) > 1)
                {
                    converged = false;
                }
                else
                {
                    next = _target[i];
                }
                _colors[i] = next;
            }
            RenderToBackBuffer();
            InvalidateVisual();
            if (converged) _timer.Stop();
        };
    }
    public void SetAnimating(bool active)
    {
        if (active)
        {
            RenderToBackBuffer();
            InvalidateVisual();
            if (!ColorsConverged()) _timer.Start();
        }
        else
        {
            _timer.Stop();
        }
    }
    private bool ColorsConverged()
    {
        for (int i = 0; i < 3; i++)
        {
            if (Math.Abs(_colors[i].R - _target[i].R) > 1 ||
                Math.Abs(_colors[i].G - _target[i].G) > 1 ||
                Math.Abs(_colors[i].B - _target[i].B) > 1)
                return false;
        }
        return true;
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
            if (!ColorsConverged()) _timer.Start();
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
            var ranked = bins.Values.OrderByDescending(b => b.Count).Select(b => Color.FromRgb((byte)(b.R / b.Count), (byte)(b.G / b.Count), (byte)(b.B / b.Count))).ToList();
            if (ranked.Count == 0) return (Color[])Fallback.Clone();
            var selected = new System.Collections.Generic.List<Color> { ranked[0] };
            foreach (var c in ranked.Skip(1))
            {
                if (selected.All(s => Math.Abs(s.R - c.R) + Math.Abs(s.G - c.G) + Math.Abs(s.B - c.B) > 110)) selected.Add(c);
                if (selected.Count == 3) break;
            }
            while (selected.Count < 3) selected.Add(ranked[Math.Min(selected.Count, ranked.Count - 1)]);
            return selected.ToArray();
        }
        catch { return (Color[])Fallback.Clone(); }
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
                canvas.Clear(new SKColor(baseCol.R, baseCol.G, baseCol.B, 255));
                using var paint = new SKPaint { IsAntialias = false, IsDither = true };
                float rx = BufW * 0.85f;
                float ry = BufH * 0.95f;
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
                paint.Shader = null;
                paint.Color = new SKColor(0, 0, 0, 90);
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
