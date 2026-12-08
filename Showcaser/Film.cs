using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

/// <summary>
/// The Voltrix product film, one continuous camera through flowing-light worlds, UI close-ups,
/// kinetic type and device shots. A pure function of time on a 1920×1080 stage.
/// Stage, backdrop and primitives here; the shots live in Shots.cs.
/// </summary>
internal sealed partial class Film
{
    public const float W = 1920, H = 1080;
    private const float Cx = W / 2, Cy = H / 2;

    private enum World { Night, Day, Hex, Mode, Void }

    private sealed record Palette(string Void, string Deep, string Mid, string Light, string Accent, string DayBase, string Ink);

    private static readonly Palette Gold = new("#040302", "#2A1600", "#8A4B00", "#FFC21A", "#FFDE00", "#FFF8E6", "#241700");

    private readonly Palette _p = Gold;
    private readonly Textures _tex;
    private readonly Crystal _crystal = new();
    private readonly SKImage? _mark;
    private readonly List<SKImage> _icons = new();
    private readonly SKImage? _musify;
    private readonly (float Length, World World, Action<SKCanvas, float> Draw)[] _shots;
    private World _world;
    private SKSurface? _full;
    private GRContext? _gpu;
    private readonly SKSurface _back = SKSurface.Create(new SKImageInfo(480, 270));

    public float Duration { get; }

    /// <summary>
    /// Pixels per stage unit for an offline render, which draws every layer at the output size.
    /// Zero means live playback, which keeps its cheaper reduced-size layers.
    /// </summary>
    public float Detail { get; set; }

    private float Full1 => Detail > 0 ? Detail : 1;

    /// <summary>An off-screen layer covering w×h stage units, drawn in stage coordinates.</summary>
    private SKSurface Layer(float w, float h, float pixels)
    {
        var info = new SKImageInfo((int)MathF.Round(w * pixels), (int)MathF.Round(h * pixels));
        var surface = (_gpu is null ? null : SKSurface.Create(_gpu, false, info)) ?? SKSurface.Create(info);
        surface.Canvas.Scale(pixels);
        return surface;
    }

    private static SKMatrix ToStage(SKImage image) => SKMatrix.CreateScale(W / image.Width, H / image.Height);

    public Film(Textures textures, string repoRoot)
    {
        _tex = textures;
        // The bare mark: the logo file carries a tile behind it.
        _mark = Fx.Load(Path.Combine(repoRoot, "Locker/Assets/voltrix-mark.png"));
        const string icons = "/usr/share/icons/hicolor/256x256/apps";
        if (Directory.Exists(icons))
            foreach (var path in Directory.EnumerateFiles(icons, "voltrix-*.png").Order())
                if (Fx.Load(path) is { } icon) _icons.Add(icon);
        _musify = Fx.Load(Path.Combine(icons, "voltrix-musify.png")) ?? Fx.Load(Path.Combine(icons, "voltrix-msc.png")) ?? _icons.FirstOrDefault();
        _soft = textures.Get("wallpaper") is { } wall ? Soften(wall) : null;
        _shots = (Program.V3 ? TimelineV3() : Program.V2 ? TimelineV2() : Timeline()).Select(s => (s.Item1 + (Program.V2 || Program.V3 ? 0 : Breathe), s.Item2, s.Item3)).ToArray();
        Duration = _shots.Sum(s => s.Length);
    }

    private readonly SKImage? _soft;
    private SKImage? _sharp;

    /// <summary>A small, lightly blurred copy: what Crystal on the wallpaper refracts.</summary>
    private static SKImage Soften(SKImage wallpaper, int width = 640, float blur = 3)
    {
        var height = width * 9 / 16;
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        using var filter = SKImageFilter.CreateBlur(blur, blur, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { ImageFilter = filter };
        surface.Canvas.DrawImage(wallpaper, new SKRect(0, 0, width, height), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        using var dim = new SKPaint { Color = new SKColor(7, 6, 10, 56) };
        surface.Canvas.DrawRect(0, 0, width, height, dim);
        return surface.Snapshot();
    }

    private static float Change => 1.35f;
    /// <summary>Extra time on every shot, so nothing feels rushed around the longer transitions.</summary>
    private const float Breathe = .6f;
    private const float OldDetail = .65f;
    private SKSurface? _freeze;
    private SKSurface? _next;

    /// <summary>Draws every shot once so textures, glyphs and shaders are ready before playback.</summary>
    public void Warm(GRContext? gpu)
    {
        _gpu = gpu;
        var scratch = Full();
        // Separate surface: the mode shot uses the full-size one itself.
        var info = new SKImageInfo((int)W, (int)H);
        using var target = (gpu is null ? null : SKSurface.Create(gpu, false, info)) ?? SKSurface.Create(info);
        if (Program.V2)
        {
            for (var sample = 0; sample < 10; sample++)
            {
                Draw(target.Canvas, Duration * (sample + .5f) / 10f, gpu);
                target.Canvas.Flush();
            }
            gpu?.Flush();
            return;
        }
        var start = 0f;
        for (var i = 0; i < _shots.Length; i++)
        {
            // Mid-change (both shots and the effect between them), then settled.
            foreach (var at in new[] { .6f, _shots[i].Length * .75f })
            {
                Draw(target.Canvas, start + at, gpu);
                target.Canvas.Flush();
            }
            gpu?.Flush();
            start += _shots[i].Length;
        }
        gpu?.Flush();
    }

    public void Draw(SKCanvas c, float time, GRContext? gpu = null)
    {
        if (!Program.V2)
        {
            Frame(c, time, gpu);
            return;
        }
        _gpu = gpu;
        DrawContinuousV2(c, time);
    }

    private void Frame(SKCanvas c, float time, GRContext? gpu)
    {
        _gpu = gpu;
        time = Math.Clamp(time, 0, Duration - .001f);
        var index = 0;
        var t = time;
        while (t >= _shots[index].Length) t -= _shots[index++].Length;

        if (index > 0 && t < Change && !Program.Cuts)
        {
            // The old shot keeps living (at reduced detail, to stay cheap) while it leaves.
            using var old = Leaving(index - 1, _shots[index - 1].Length + t, time);
            // Sine easing: the gentlest start and stop.
            var p = .5f - .5f * MathF.Cos(MathF.PI * t / Change);
            if (index % 2 == 1)
            {
                // Zoom glow: both shots zoom at the same exponential rate, so the camera
                // seems to fly straight out of one and into the next.
                Scene(c, index, t, time, MathF.Pow(Reach, p - 1));
                Through(c, old, p);
            }
            else
            {
                // Zenith wave: one distortion ring leaves the new shot behind it.
                _next ??= Layer(W, H, Full1);
                Scene(_next.Canvas, index, t, time, 1);
                _next.Canvas.Flush();
                using (var next = _next.Snapshot())
                    Compositor.Zenith(c, old, next, p);
            }
        }
        else Scene(c, index, t, time, 1);
        if (Program.V3) VariantLabel(c, index);

        var black = Program.Cuts ? 0 : Math.Max(1 - Seg(time, 0, .35f), Seg(time, Duration - .7f, Duration));
        if (black > 0)
        {
            using var fade = new SKPaint { Color = Hex(_p.Void, black) };
            c.DrawRect(0, 0, W, H, fade);
        }
    }

    /// <summary>One shot with its light world.</summary>
    private void Scene(SKCanvas c, int index, float t, float time, float scale)
    {
        _world = _shots[index].World;
        // The light field is soft, so a quarter-size render is enough, and doubles as the glass backdrop.
        _back.Canvas.Save();
        _back.Canvas.Scale(.25f);
        Backdrop(_back.Canvas, _world, time, t, _soft);
        _back.Canvas.Restore();
        using var back = _back.Snapshot();
        if (Detail > 0)
        {
            if (_sharp is null && _tex.Get("wallpaper") is { } wall)
                _sharp = Soften(wall, (int)(W * Detail), 0.6f * Detail);
            c.Save();
            c.ClipRect(new SKRect(0, 0, W, H));
            Backdrop(c, _world, time, t, _sharp);
            c.Restore();
        }
        else Image(c, back, new SKRect(0, 0, W, H));
        _crystal.Backdrop(back, SKMatrix.CreateScale(4, 4));

        c.Save();
        c.Translate(Cx, Cy);
        // The camera pushes in at a constant rate and sways, so no frame is ever standing still.
        c.RotateDegrees(MathF.Sin((t + index) * .7f) * .45f);
        c.Scale(scale * (1 + .022f * t));
        c.Translate((index % 2 == 0 ? 1 : -1) * (t - 2) * 7, 0);
        c.Translate(-Cx, -Cy);
        _shots[index].Draw(c, t);
        c.Restore();
    }

    private SKImage Leaving(int index, float t, float time)
    {
        _freeze ??= Layer(W, H, Detail > 0 ? Detail : OldDetail);
        Scene(_freeze.Canvas, index, t, time, 1);
        _freeze.Canvas.Flush();
        return _freeze.Snapshot();
    }

    private const float Reach = 2.8f;

    /// <summary>The old shot rushes past the lens and dissolves into light.</summary>
    private void Through(SKCanvas c, SKImage old, float p)
    {
        var zoom = MathF.Pow(Reach, p);
        var alpha = 1 - InOut(Seg(p, .12f, .78f));
        var swell = MathF.Sin(MathF.PI * p);
        var all = new SKRect(0, 0, W, H);
        if (alpha > 0)
        {
            // A few faint, larger copies make a radial zoom blur without any blur filter.
            for (var i = 0; i < 4; i++)
            {
                var scale = zoom * (1 + i * .055f * swell);
                using var paint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(255 * Clamp(i == 0 ? alpha : alpha * swell * (.34f - i * .07f)))) };
                c.Save();
                c.Translate(Cx, Cy);
                c.Scale(scale);
                c.Translate(-Cx, -Cy);
                c.DrawImage(old, all, Smooth, paint);
                c.Restore();
            }
        }
        // The glow peaks mid-flight and hides the hand-over.
        var light = swell * swell;
        Bloom(c, 1250, Hex(_p.Light, .78f * light));
        Bloom(c, 620, Hex(_p.Accent, .62f * light));
        Bloom(c, 300, Hex("#FFF6D0", .70f * light));
    }

    private static void Bloom(SKCanvas c, float radius, SKColor colour)
    {
        if (colour.Alpha == 0) return;
        using var shader = SKShader.CreateRadialGradient(new SKPoint(Cx, Cy), radius,
            new[] { colour, colour.WithAlpha((byte)(colour.Alpha * .4f)), colour.WithAlpha(0) },
            new[] { 0f, .45f, 1f }, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Screen, IsDither = true };
        c.DrawRect(0, 0, W, H, paint);
    }

    private SKSurface Full()
    {
        return _full ??= Layer(W, H, Full1);
    }

    // ----- light worlds -----

    private static void Streak(SKCanvas c, float x, float y, float length, float width, float angle, SKColor colour)
    {
        c.Save();
        c.Translate(x, y);
        c.RotateDegrees(angle);
        c.Scale(1, width / length);
        Glow(c, 0, 0, length, colour);
        c.Restore();
    }

    private void Backdrop(SKCanvas c, World world, float time, float local, SKImage? wallpaper)
    {
        var s = MathF.Sin(time * .9f);
        var k = MathF.Cos(time * .7f);
        switch (world)
        {
            case World.Void:
                // Black, with two soft bands of the accent drifting slowly.
                c.Clear(Hex(_p.Void));
                Streak(c, 1560 + s * 160, 120 + k * 80, 900, 190, -32 + k * 8, Hex(_p.Mid, .38f));
                Streak(c, 260 + k * 140, 1000 + s * 60, 760, 170, -24 + s * 8, Hex(_p.Mid, .28f));
                break;
            case World.Day when wallpaper is not null:
                // The bright scenes stand on the wallpaper, so the clear glass has something to bend.
                c.Clear(Hex(_p.Void));
                Cover(c, wallpaper, SKRect.Create(-60 + s * 40, -34 + k * 24, W + 120, H + 68));
                Fill(c, new SKRect(-100, -100, W + 100, H + 100), 0, Hex("#0B0910", .12f));
                break;
            case World.Day:
                c.Clear(Hex(_p.DayBase));
                Glow(c, 300 + s * 260, 1200, 1100, Hex(_p.Light, .85f));
                Glow(c, 1750 - k * 200, 1150, 900, Hex(_p.Accent, .75f));
                Glow(c, Cx + k * 300, -380, 700, Hex("#FFFFFF", .9f));
                break;
            case World.Mode:
                var colours = new[] { _p.Light, "#2F7BFF", "#FF3D55" };
                var at = Math.Max(0, local - .25f) / .85f;
                var from = Hex(colours[(int)at % 3]);
                var to = Hex(colours[((int)at + 1) % 3]);
                var f = InOut(Seg(at % 1, .65f, 1));
                var mix = new SKColor((byte)Lerp(from.Red, to.Red, f), (byte)Lerp(from.Green, to.Green, f), (byte)Lerp(from.Blue, to.Blue, f));
                c.Clear(Hex(_p.Void));
                Glow(c, Cx + s * 400, Cy + 200, 1500, mix.WithAlpha(235));
                Glow(c, 200 + k * 200, 100, 900, mix.WithAlpha(150));
                break;
            case World.Hex:
                c.Clear(Hex(_p.Void));
                Glow(c, Cx, Cy, 1100, Hex(_p.Mid, .55f));
                using (var line = new SKPaint { Style = SKPaintStyle.Stroke, IsAntialias = true })
                    for (var i = 0; i < 6; i++)
                    {
                        var ring = (time * .16f + i / 6f) % 1;
                        using var hex = Polygon(Cx, Cy, 120 + ring * 1300, 6, time * 9 + i * 7);
                        line.Color = Hex(_p.Light, .5f * (1 - ring) * Clamp(ring * 5));
                        line.StrokeWidth = 4 + ring * 26;
                        c.DrawPath(hex, line);
                    }
                break;
            default:
                c.Clear(Hex(_p.Void));
                Glow(c, Cx + k * 500, 1330, 1150, Hex(_p.Deep, 1));
                Streak(c, 520 + s * 520, 820 + k * 160, 1150, 270, -32, Hex(_p.Mid, .85f));
                Streak(c, 1500 - s * 420, 330 + s * 170, 860, 170, -36, Hex(_p.Light, .34f));
                Glow(c, 1900, -60, 800, Hex(_p.Deep, .9f));
                break;
        }
    }

    // ----- primitives -----

    private static void Zoom(SKCanvas c, float scale, float x, float y)
    {
        c.Translate(Cx, Cy);
        c.Scale(scale);
        c.Translate(-x, -y);
    }

    /// <summary>A camera that eases between two framings over the shot.</summary>
    private static void Camera(SKCanvas c, float p, (float Zoom, float X, float Y) from, (float Zoom, float X, float Y) to)
    {
        p = InOut(p) * .7f + Math.Clamp(p, 0, 1.6f) * .3f;
        Zoom(c, Lerp(from.Zoom, to.Zoom, p), Lerp(from.X, to.X, p), Lerp(from.Y, to.Y, p));
    }

    private void Mark(SKCanvas c, float x, float y, float height, float alpha = 1)
    {
        if (_mark is null || height <= 0) return;
        var w = height * _mark.Width / _mark.Height;
        Image(c, _mark, SKRect.Create(x - w / 2, y - height / 2, w, height), alpha);
    }

    /// <summary>A real panel on Crystal glass. Returns the rectangle it occupies.</summary>
    private SKRect Panel(SKCanvas c, string key, float x, float y, float scale, float radius, float alpha = 1, bool shadow = true)
    {
        if (_tex.Get(key) is not { } image) return SKRect.Create(x, y, 1, 1);
        var r = SKRect.Create(x, y, image.Width / (float)Textures.PartScale * scale, image.Height / (float)Textures.PartScale * scale);
        if (shadow) Shadow(c, r, 60, .5f * alpha, 30);
        if (!_docked && EdgeCorners(key) is not null) radius = ShellRadius;
        if (!_docked && key == "SidebarShell") radius = ShellRadius;
        if (_docked && EdgeCorners(key) is { } corners)
        {
            using var shape = Shaped(r, corners.Top * scale, corners.Bottom * scale);
            c.Save();
            c.ClipRoundRect(shape, antialias: true);
            Attached(c, r, corners.Top * scale, corners.Bottom * scale, alpha);
            Image(c, Halo(key, image), r, alpha);
            c.Restore();
            return r;
        }
        Material(c, r, alpha, radius * scale);
        Image(c, Halo(key, image), r, alpha);
        if (_docked && key == "SidebarShell") SidebarEdge(c, r, scale, alpha);
        return r;
    }

    private float Wide(string key, float scale) => (_tex.Get(key)?.Width ?? 0) / (float)Textures.PartScale * scale;

    private void Glass(SKCanvas c, SKRect r, float radius, float alpha = 1, float tint = .34f)
    {
        if (alpha <= 0) return;
        Shadow(c, r, 60, .5f * alpha, 30);
        _crystal.Draw(c, r, radius, alpha);
        // The callers' tint is scaled the way the shell scales it for Crystal.
        using var paint = new SKPaint { Color = Hex("#121118", tint * .25f * alpha), IsAntialias = true };
        c.DrawRoundRect(r, radius, radius, paint);
    }

    private static void Fill(SKCanvas c, SKRect r, float radius, SKColor colour)
    {
        using var paint = new SKPaint { Color = colour, IsAntialias = true };
        c.DrawRoundRect(r, radius, radius, paint);
    }


    /// <summary>Corner brackets that close in on the thing being used.</summary>
    private void Selection(SKCanvas c, SKRect r, float alpha, string? tag = null)
    {
        if (alpha <= 0) return;
        var box = r;
        box.Inflate(14 + (1 - alpha) * 60, 14 + (1 - alpha) * 60);
        using var line = new SKPaint { Color = Hex(_p.Accent, alpha), Style = SKPaintStyle.Stroke, StrokeWidth = 7, IsAntialias = true, StrokeCap = SKStrokeCap.Square };
        const float arm = 38;
        foreach (var (x, sx) in new[] { (box.Left, 1f), (box.Right, -1f) })
            foreach (var (y, sy) in new[] { (box.Top, 1f), (box.Bottom, -1f) })
            {
                c.DrawLine(x, y, x + sx * arm, y, line);
                c.DrawLine(x, y, x, y + sy * arm, line);
            }
        if (tag is not null) Text(c, tag.ToUpperInvariant(), box.Right, box.Bottom + 38, 24, Hex(_p.Accent, alpha), align: SKTextAlign.Right);
    }



    /// <summary>A crystal touch point gliding along a curve, pressing when it clicks.</summary>
    private void Pointer(SKCanvas c, float t, float start, float end, SKPoint from, SKPoint to, float clickAt, float size = 96)
    {
        var p = InOut(Seg(t, start, end));
        var x = Lerp(from.X, to.X, p);
        var y = Lerp(from.Y, to.Y, p) - MathF.Sin(p * MathF.PI) * 110;
        var click = Seg(t, clickAt, clickAt + .6f);
        var alpha = Seg(t, start, start + .15f);
        if (alpha <= 0) return;
        var radius = size * .42f * (1 - .3f * MathF.Sin(MathF.PI * Clamp(click * 3)));
        if (click is > 0 and < 1)
        {
            using var burst = Polygon(x, y, 30 + 140 * Out(click), 6, 30);
            using var ring = new SKPaint { Color = Hex(_p.Accent, 1 - click), Style = SKPaintStyle.Stroke, StrokeWidth = 9 * (1 - click) + 1, IsAntialias = true };
            c.DrawPath(burst, ring);
        }
        Glow(c, x, y, radius * 2.6f, Hex(_p.Light, .45f * alpha));
        _crystal.Draw(c, SKRect.Create(x - radius, y - radius, radius * 2, radius * 2), radius, alpha);
        using var rim = new SKPaint { Color = Hex("#FFFFFF", .95f * alpha), Style = SKPaintStyle.Stroke, StrokeWidth = 5, IsAntialias = true };
        c.DrawCircle(x, y, radius, rim);
        using var core = new SKPaint { Color = Hex(_p.Accent, alpha), IsAntialias = true };
        c.DrawCircle(x, y, radius * .26f, core);
    }


    /// <summary>Words sliding together out of a blur, the way the title cards build.</summary>
    private static void Words(SKCanvas c, string text, float cx, float y, float size, float t, float start, SKColor colour, float stagger = .13f)
    {
        var words = text.Split(' ');
        var space = size * .28f;
        var x = cx - (words.Sum(w => Measure(w, size)) + space * (words.Length - 1)) / 2;
        for (var i = 0; i < words.Length; i++)
        {
            var p = Out(Seg(t, start + i * stagger, start + i * stagger + .45f));
            var width = Measure(words[i], size);
            // Motion smear: two faint copies trailing while the word is still travelling.
            if (p is > 0 and < .95f)
                for (var g = 1; g <= 3; g++)
                    Text(c, words[i], x + (1 - p) * (120 + g * 34), y, size, colour.WithAlpha((byte)(colour.Alpha * p * .16f)), align: SKTextAlign.Left);
            Text(c, words[i], x + (1 - p) * 120, y, size, colour.WithAlpha((byte)(colour.Alpha * p)), align: SKTextAlign.Left);
            x += width + space;
        }
    }

    private static SKPath Polygon(float x, float y, float radius, int sides, float degrees)
    {
        var path = new SKPath();
        for (var i = 0; i < sides; i++)
        {
            var a = i * MathF.Tau / sides + degrees * MathF.PI / 180;
            var point = new SKPoint(x + MathF.Cos(a) * radius, y + MathF.Sin(a) * radius);
            if (i == 0) path.MoveTo(point);
            else path.LineTo(point);
        }
        path.Close();
        return path;
    }

    private static readonly SKTypeface Heavy = SKTypeface.FromFamilyName("Inter", SKFontStyle.Bold);

    /// <summary>Hollow lettering, as on the lock screen clock.</summary>
    private static void Hollow(SKCanvas c, string text, float x, float y, float size, SKColor colour, SKTextAlign align = SKTextAlign.Center)
    {
        using var font = new SKFont(Heavy, size) { Subpixel = true, Edging = SKFontEdging.Antialias };
        using var paint = new SKPaint { Color = colour, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(2, size * .018f), IsAntialias = true };
        c.DrawText(text, x, y, align, font, paint);
    }
}
