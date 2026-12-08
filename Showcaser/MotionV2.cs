using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

/// <summary>
/// V2: a motion-graphics film. No cuts for their own sake: every scene hands over to the next through a
/// shape (flood, growing dot, bar wipe, ring), morphs run on springs and everything lands on the bar grid
/// of "Camellia - crystallized" from 47.33 s (173.9 BPM).
///
/// bars   scene        carried out by
///  0- 4  spark        a line floods the frame gold
///  4- 8  brand        the full stop grows into the dark
///  8-12  triplet      the last word flies through the camera
/// 12-18  morph        the desktop closes into a bar that wipes
/// 18-24  interaction  the card collapses to a dot
/// 24-28  assembly     the desktop bursts into gold
/// 28-36  apps         a bar wipes each window in
/// 36-40  modes        a circle opens on each mode
/// 40-45  particles    ring condenses, bursts
/// 45-50  end card
/// </summary>
internal sealed partial class Film
{
    private const float BeatLength = 60f / 173.905f, BarLength = BeatLength * 4, FirstBeat = .25f;

    private static float BarTime(float bar) => bar <= 0 ? 0 : FirstBeat + bar * BarLength;

    private static readonly SKColor Ink = new(0x0B, 0x0A, 0x08), Gold2 = new(0xFF, 0xC2, 0x1A), Cream = new(0xED, 0xEB, 0xE4), Deep = new(0x6B, 0x3A, 0x00);

    private static readonly (float Bar, string Label, Action<Film, SKCanvas, float> Draw)[] Scenes =
    {
        (0, "OPEN", (f, c, t) => f.Spark(c, t)),
        (4, "BRAND", (f, c, t) => f.Brand(c, t)),
        (8, "KINETIC TYPE", (f, c, t) => f.Triplet(c, t)),
        (12, "SHELL", (f, c, t) => f.ShellMorph(c, t)),
        (18, "INTERACTION", (f, c, t) => f.Interaction(c, t)),
        (24, "ASSEMBLY", (f, c, t) => f.Assemble(c, t)),
        (28, "APPS", (f, c, t) => f.Apps(c, t)),
        (36, "MODES", (f, c, t) => f.ModeBeats(c, t)),
        (40, "BUILT IN", (f, c, t) => f.Particles(c, t)),
        (45, "VOLTRIX", (f, c, t) => f.Finale(c, t)),
    };

    public const float V2Duration = FirstBeat + 50 * BarLength;

    /// <summary>The film opens this far into the timeline, just before the line floods gold.</summary>
    public const float V2Skip = 5f;

    private (float, World, Action<SKCanvas, float>)[] TimelineV2() =>
        new (float, World, Action<SKCanvas, float>)[] { (V2Duration - V2Skip, World.Void, (_, _) => { }) };

    private void DrawContinuousV2(SKCanvas c, float time)
    {
        time = Math.Clamp(time + V2Skip, V2Skip, V2Duration - .001f);
        var index = Scenes.Length - 1;
        while (index > 0 && time < BarTime(Scenes[index].Bar)) index--;
        var local = time - BarTime(Scenes[index].Bar);

        // The glass refracts a soft, quarter-size field.
        _back.Canvas.Clear(Ink);
        _back.Canvas.Save();
        _back.Canvas.Scale(.25f);
        Glow(_back.Canvas, 500 + 200 * MathF.Sin(time * .6f), 300, 900, Deep);
        Glow(_back.Canvas, 1500, 800 + 160 * MathF.Cos(time * .5f), 800, Gold2.WithAlpha(90));
        _back.Canvas.Restore();
        using var back = _back.Snapshot();
        _crystal.Backdrop(back, SKMatrix.CreateScale(4, 4));

        c.Save();
        c.ClipRect(new SKRect(0, 0, W, H));
        c.Clear(Ink);
        Scenes[index].Draw(this, c, local);
        Vignette(c);
        c.Restore();

        var black = Program.Cuts ? 0 : Seg(time, V2Duration - .6f, V2Duration);
        if (black > 0) Fill(c, new SKRect(0, 0, W, H), 0, Ink.WithAlpha((byte)(255 * black)));
    }

    // ----- shared pieces -----

    private static readonly SKRect Frame16 = new(0, 0, W, H);

    private static void Flat(SKCanvas c, SKColor colour) => Fill(c, new SKRect(-200, -200, W + 200, H + 200), 0, colour);

    private static float Hit(float t, float at, float speed = 16, float damping = .66f)
    {
        var x = t - at;
        if (x <= 0) return 0;
        var wd = speed * MathF.Sqrt(1 - damping * damping);
        return 1 - MathF.Exp(-damping * speed * x) * (MathF.Cos(wd * x) + damping * speed / wd * MathF.Sin(wd * x));
    }

    private static void Disc(SKCanvas c, float x, float y, float radius, SKColor colour)
    {
        if (radius <= 0) return;
        using var paint = new SKPaint { Color = colour, IsAntialias = true };
        c.DrawCircle(x, y, radius, paint);
    }

    private static void Ring(SKCanvas c, float x, float y, float radius, float width, SKColor colour)
    {
        if (radius <= 0 || width <= 0 || colour.Alpha == 0) return;
        using var paint = new SKPaint { Color = colour, Style = SKPaintStyle.Stroke, StrokeWidth = width, IsAntialias = true };
        c.DrawCircle(x, y, radius, paint);
    }

    /// <summary>A burst: two rings and a spray of short strokes, all easing out.</summary>
    private static void Burst(SKCanvas c, float x, float y, float since, float reach, SKColor colour)
    {
        if (since is < 0 or > .7f) return;
        var p = 1 - MathF.Pow(1 - since / .7f, 3);
        var alpha = (byte)(255 * (1 - since / .7f));
        Ring(c, x, y, reach * p, 14 * (1 - p) + 1, colour.WithAlpha(alpha));
        Ring(c, x, y, reach * .62f * p, 6 * (1 - p) + 1, colour.WithAlpha((byte)(alpha / 2)));
        using var ray = new SKPaint { Color = colour.WithAlpha(alpha), StrokeWidth = 7, StrokeCap = SKStrokeCap.Round, IsAntialias = true };
        for (var i = 0; i < 14; i++)
        {
            var a = i * MathF.Tau / 14 + .2f;
            float inner = reach * (.7f + .5f * p), outer = inner + reach * .22f * (1 - p);
            c.DrawLine(x + MathF.Cos(a) * inner, y + MathF.Sin(a) * inner, x + MathF.Cos(a) * outer, y + MathF.Sin(a) * outer, ray);
        }
    }

    private static readonly SKTypeface Mono = SKTypeface.FromFamilyName("JetBrains Mono") ?? SKTypeface.FromFamilyName("monospace");

    private static void Set(SKCanvas c, string text, float x, float y, float size, SKColor colour, SKTypeface face, SKTextAlign align = SKTextAlign.Center)
    {
        if (colour.Alpha == 0) return;
        using var font = new SKFont(face, size) { Subpixel = true };
        using var paint = new SKPaint { Color = colour, IsAntialias = true };
        c.DrawText(text, x, y, align, font, paint);
    }

    /// <summary>Letters rise out of a mask, one sixteenth note apart.</summary>
    private static void Masked(SKCanvas c, string text, float cx, float baseline, float size, float t, float start, SKColor colour)
    {
        var x = cx - Measure(text, size) / 2;
        for (var i = 0; i < text.Length; i++)
        {
            var letter = text[i].ToString();
            var width = Measure(letter, size);
            var p = Hit(t, start + i * BeatLength / 4);
            c.Save();
            c.ClipRect(new SKRect(x - size * .2f, baseline - size, x + width + size * .2f, baseline + size * .24f));
            if (p > 0) Text(c, letter, x, baseline + (1 - p) * size * 1.1f, size, colour, align: SKTextAlign.Left);
            c.Restore();
            x += width;
        }
    }

    private static void Vignette(SKCanvas c)
    {
        using var shader = SKShader.CreateRadialGradient(new SKPoint(Cx, Cy), 1150,
            new[] { SKColors.Transparent, SKColors.Black.WithAlpha(120) }, new[] { .55f, 1f }, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, IsDither = true };
        c.DrawRect(Frame16, paint);
    }

    // ----- scenes -----

    // A mark appears, pulses, stretches into a line, wobbles and floods the frame.
    private void Spark(SKCanvas c, float t)
    {
        var length = BarTime(4);
        using (var grid = new SKPaint { Color = Cream.WithAlpha((byte)(20 * Seg(t, 0, 1))), StrokeWidth = 1 })
        {
            for (var x = 0f; x <= W; x += 120) c.DrawLine(x, 0, x, H, grid);
            for (var y = 60f; y <= H; y += 120) c.DrawLine(0, y, W, y, grid);
        }
        var beat = (t - FirstBeat) / BeatLength;
        var pulse = beat > 0 ? MathF.Exp(-(beat % 2) * 3) : 0;
        var stretch = Hit(t, BarTime(2), 9, .75f);
        var flood = Program.Cuts ? 0 : InOut(Seg(t, length - 2 * BeatLength, length));
        var wobble = 22 * MathF.Sin((t - BarTime(3)) * 26) * (t > BarTime(3) ? MathF.Exp(-(t - BarTime(3)) * 5) : 0);
        var width = Lerp(46 * Hit(t, FirstBeat) * (1 + .35f * pulse), W, stretch);
        var height = Lerp(Lerp(46 * Hit(t, FirstBeat) * (1 + .35f * pulse), 6, Clamp(stretch)), H + 40, flood);
        Burst(c, Cx, Cy, t - FirstBeat, 260, Gold2);
        Fill(c, SKRect.Create(Cx - width / 2, Cy - height / 2 + wobble * (1 - flood), width, height), Math.Min(width, height) / 2 * (1 - flood), Gold2);
        Set(c, "voltrix / showcase — 2026", Cx, Cy - 60, 30, Cream.WithAlpha((byte)(220 * Seg(t, BarTime(2) + .3f, BarTime(2) + .7f) * (1 - Seg(flood, 0, .3f)))), Mono);
    }

    // The name slams in; its full stop grows until it is the next background.
    private void Brand(SKCanvas c, float t)
    {
        var length = BarTime(8) - BarTime(4);
        Flat(c, Gold2);
        c.Save();
        Zoom(c, 1 + .012f * t, Cx, Cy);
        Set(c, "INTRODUCING", Cx, Cy - 190, 32, Ink.WithAlpha((byte)(255 * Seg(t, .1f, .4f))), Mono);
        const float size = 270;
        Masked(c, "VOLTRIX", Cx - 20, Cy + 80, size, t, BeatLength, Ink);
        Text(c, "your space, your world", Cx, Cy + 210, 70, Ink.WithAlpha((byte)(255 * Seg(t, BarLength * 1.5f, BarLength * 2))), bold: false);
        var dot = new SKPoint(Cx - 20 + Measure("VOLTRIX", size) / 2 + 40, Cy + 62);
        var land = Hit(t, BeatLength * 4);
        var grow = Program.Cuts ? 0 : In(Seg(t, length - 2 * BeatLength, length));
        Burst(c, dot.X, dot.Y, t - BeatLength * 4, 120, Ink);
        Disc(c, dot.X, Lerp(dot.Y - 500, dot.Y, land), Lerp(22 * Clamp(land * 3), 2300, grow), Ink);
        c.Restore();
    }

    // Three words, three treatments, swapped on the beat.
    private void Triplet(SKCanvas c, float t)
    {
        var each = 4f / 3 * BarLength;
        var part = Math.Min(2, (int)(t / each));
        var u = t - part * each;
        var p = Hit(u, 0);
        c.Save();
        Zoom(c, 1 + .03f * u, Cx, Cy);
        if (part == 0)
        {
            Flat(c, Cream);
            Text(c, "YOUR", Cx - (1 - p) * 700, Cy + 130, 380, Ink);
            Fill(c, SKRect.Create(Cx - 420, Cy + 180, 840 * Hit(u, BeatLength), 16), 8, Gold2);
        }
        else if (part == 1)
        {
            Flat(c, Ink);
            for (var row = -2; row <= 2; row++)
                if (row != 0) Hollow(c, "SPACE  SPACE  SPACE", Cx + row * (60 + u * 110), Cy + 115 + row * 270, 300, Gold2.WithAlpha(80));
            Text(c, "SPACE", Cx, Cy + 125 + (1 - p) * 500, 360, Gold2);
        }
        else
        {
            Flat(c, Deep);
            var box = SKRect.Inflate(SKRect.Create(Cx - 610, Cy - 190, 1220, 380), 300 * (1 - p), 160 * (1 - p));
            using (var corner = new SKPaint { Color = Cream, Style = SKPaintStyle.Stroke, StrokeWidth = 6, IsAntialias = true })
                foreach (var (x, y, dx, dy) in new[] { (box.Left, box.Top, 1, 1), (box.Right, box.Top, -1, 1), (box.Left, box.Bottom, 1, -1), (box.Right, box.Bottom, -1, -1) })
                {
                    c.DrawLine(x, y, x + 70 * dx, y, corner);
                    c.DrawLine(x, y, x, y + 70 * dy, corner);
                }
            Set(c, "1920 × 1080", box.Right, box.Bottom + 48, 26, Cream, Mono, SKTextAlign.Right);
            // On the way out the word flies through the camera.
            var through = Program.Cuts ? 0 : In(Seg(u, each - 1.5f * BeatLength, each));
            c.Save();
            Zoom(c, 1 + 14 * through, Cx, Cy);
            Text(c, "WORLD", Cx, Cy + 100, 290 * Math.Max(.01f, p), Cream.WithAlpha((byte)(255 * (1 - Seg(through, .75f, 1)))));
            c.Restore();
            if (through > .6f) Flat(c, Ink.WithAlpha((byte)(255 * Seg(through, .6f, 1))));
        }
        c.Restore();
    }

    private static readonly (float W, float H, float Radius, float Y, string Name, string Part)[] ShellForms =
    {
        (40, 40, 20, 0, "", ""),
        (780, 150, 75, -330, "Dynamic Island", "DynamicIslandShell"),
        (1000, 230, 60, 330, "Dock", "MiniDock"),
        (560, 760, 36, 0, "Quick Panels", "SystemQuickPanel"),
        (640, 860, 30, 0, "Modes", "ModeConfig"),
        (1500, 844, 28, 0, "One desktop", ""),
    };

    private SKImage? _desk;

    private SKImage Desk()
    {
        if (_desk is not null) return _desk;
        using var surface = Layer(W, H, Full1);
        surface.Canvas.Clear(SKColors.Black);
        PaintDesktop(surface.Canvas, 8, 0);
        return _desk = surface.Snapshot();
    }

    // One piece of glass becomes each part of the shell, and finally the whole desktop.
    private void ShellMorph(SKCanvas c, float t)
    {
        var step = 4 * BeatLength;
        var to = Math.Min(ShellForms.Length - 1, (int)(t / step) + 1);
        var u = t - (to - 1) * step;
        SKRect Of(int i) => SKRect.Create(Cx - ShellForms[i].W / 2, Cy + ShellForms[i].Y - ShellForms[i].H / 2, ShellForms[i].W, ShellForms[i].H);
        var s = Hit(u, 0, 15, .68f);
        var a = Of(to - 1);
        var b = Of(to);
        var r = new SKRect(Lerp(a.Left, b.Left, s), Lerp(a.Top, b.Top, s), Lerp(a.Right, b.Right, s), Lerp(a.Bottom, b.Bottom, s));
        var radius = Lerp(ShellForms[to - 1].Radius, ShellForms[to].Radius, Clamp(s));

        Glow(c, r.MidX, r.MidY, Math.Max(r.Width, r.Height), Gold2.WithAlpha(60));
        Burst(c, r.MidX, r.MidY, u, Math.Max(b.Width, b.Height) * .75f, Gold2);

        // The finished desktop closes into a bar that wipes into the next scene.
        var close = Program.Cuts ? 0 : InOut(Seg(t, BarTime(18) - BarTime(12) - 2 * BeatLength, BarTime(18) - BarTime(12)));
        c.Save();
        Zoom(c, 1 + .006f * t, Cx, Cy);
        r = new SKRect(r.Left - 260 * close, Lerp(r.Top, Cy - 14, close), r.Right + 260 * close, Lerp(r.Bottom, Cy + 14, close));
        radius = Math.Min(radius, r.Height / 2);
        Shadow(c, r, 70, .6f, 40);
        Glass(c, r, radius, 1, .4f);
        c.Save();
        using (var round = new SKRoundRect(r, radius)) c.ClipRoundRect(round, antialias: true);
        Content(to - 1, 1 - Clamp(s));
        Content(to, Clamp(s) * (1 - Seg(close, 0, .5f)));
        c.Restore();
        Rim(c, r, radius, .9f, 3);
        if (close > 0) Fill(c, r, radius, Gold2.WithAlpha((byte)(255 * close)));
        c.Restore();
        if (ShellForms[to].Name.Length > 0)
            Masked(c, ShellForms[to].Name, Cx, to == 2 ? 170 : 1010, 56, u, 0, Cream.WithAlpha((byte)(255 * (1 - close))));

        void Content(int form, float alpha)
        {
            if (alpha <= .02f) return;
            var (_, _, _, _, name, part) = ShellForms[form];
            if (part.Length > 0 && _tex.Get(part) is { } image)
            {
                var scale = Math.Min(r.Width / image.Width, r.Height / image.Height);
                var fit = SKRect.Create(r.MidX - image.Width * scale / 2, r.MidY - image.Height * scale / 2, image.Width * scale, image.Height * scale);
                Image(c, image, fit, alpha);
                if (form == 3) WifiRows(c, fit, u, .1f, 1);
            }
            else if (name.Length > 0) Image(c, Desk(), r, alpha);
            else Disc(c, r.MidX, r.MidY, r.Width / 2, Gold2.WithAlpha((byte)(255 * alpha)));
        }
    }

    // A real setting, used: pick Crystal, press Apply, watch it finish.
    private void Interaction(SKCanvas c, float t)
    {
        var length = BarTime(24) - BarTime(18);
        // The bar from the last scene opens to uncover this one.
        var open = Program.Cuts ? 1 : Hit(t, 0, 9, .85f);
        var collapse = Program.Cuts ? 0 : InOut(Seg(t, length - 2 * BeatLength, length));
        Flat(c, Ink);
        Glow(c, Cx, Cy + 200, 1100, Deep.WithAlpha(200));
        var card = SKRect.Create(Cx - 560, Cy - 260, 1120, 520);
        var press = 2 * BarLength;
        var done = press + 2 * BarLength;

        c.Save();
        var tilt = Tilt(Cx, Cy, card.Width, card.Height, 10 - 6 * Clamp(t / length), -14 + 20 * InOut(Seg(t, 0, length)), 0,
            Math.Max(.02f, Hit(t, BeatLength) * (1 - collapse)), 2200);
        c.Concat(in tilt);
        var local = SKRect.Create(0, 0, card.Width, card.Height);
        for (var ghost = 2; ghost >= 1; ghost--)
            Fill(c, SKRect.Create(ghost * 34, -ghost * 40, local.Width - ghost * 68, local.Height), 34, Cream.WithAlpha((byte)(40 / ghost)));
        Shadow(c, local, 70, .6f, 50);
        Fill(c, local, 34, new SKColor(26, 24, 20));
        Rim(c, local, 34, .6f, 2);
        Text(c, "Panel material", 70, 120, 62, Cream, align: SKTextAlign.Left);
        Text(c, "Switch between Crystal and Glass panel styling.", 70, 180, 30, Cream.WithAlpha(140), bold: false, align: SKTextAlign.Left);

        var picked = Hit(t, BarLength, 18, .7f);
        Fill(c, SKRect.Create(70, 230, 560, 96), 48, Cream.WithAlpha(24));
        Fill(c, SKRect.Create(Lerp(78, 350, picked), 238, 272, 80), 40, Gold2);
        Text(c, "Glass", 214, 290, 34, picked < .5f ? Ink : Cream.WithAlpha(150));
        Text(c, "Crystal", 486, 290, 34, picked < .5f ? Cream.WithAlpha(150) : Ink);

        var fill = InOut(Seg(t, press, done));
        var squash = t > press ? .08f * MathF.Exp(-(t - press) * 9) : 0;
        var button = SKRect.Inflate(SKRect.Create(760, 232, 290, 92), -290 * squash / 2, -92 * squash / 2);
        Fill(c, button, 46, t > done ? Cream : Gold2);
        Text(c, t > done ? "Done ✓" : "Apply", button.MidX, button.MidY + 13, 38, Ink);
        Fill(c, SKRect.Create(70, 410, 980, 18), 9, Cream.WithAlpha(30));
        Fill(c, SKRect.Create(70, 410, Math.Max(18, 980 * fill), 18), 9, Gold2);
        Text(c, $"{fill * 100:0}%", 1050, 470, 30, Cream.WithAlpha(170), align: SKTextAlign.Right);
        Pointer(c, t, .5f, BarLength - .05f, new SKPoint(1000, 640), new SKPoint(486, 280), BarLength, 64);
        Pointer(c, t, BarLength + .5f, press - .05f, new SKPoint(486, 280), new SKPoint(905, 280), press, 64);
        c.Restore();

        Burst(c, Cx + 340, Cy - 20, t - press, 240, Gold2);
        Burst(c, Cx, Cy, t - done, 760, Cream);
        var toast = Hit(t, done) * (1 - collapse);
        var note = SKRect.Create(W - 560 * toast, 120, 500, 110);
        Fill(c, note, 26, Cream);
        Text(c, "Crystal applied", note.Left + 40, note.MidY + 13, 36, Ink, align: SKTextAlign.Left);
        if (collapse > 0) Disc(c, Cx, Cy, 26 * Seg(collapse, .5f, 1), Gold2);
        if (open < 1) Fill(c, SKRect.Create(-200, Cy - 14 - 700 * open, W + 400, 28 * (1 - Clamp(open))), 0, Gold2);
    }

    // The real desktop arrives in pieces from every depth, slams together, ripples and bursts into gold.
    private void Assemble(SKCanvas c, float t)
    {
        var length = BarTime(28) - BarTime(24);
        const int columns = 10, rows = 6;
        const float boardW = 1560, boardH = 877.5f, tileW = boardW / columns, tileH = boardH / rows, focal = 2000;
        var desk = Desk();
        var slam = 2 * BarLength;
        var since = t - slam;
        var leave = Program.Cuts ? 0 : In(Seg(t, length - 2 * BeatLength, length));

        // The camera swings round while the pieces arrive, faces front for the hit, then leans away again.
        var yaw = (Lerp(-62, 0, InOut(Seg(t, 0, slam))) + 22 * InOut(Seg(t, slam + BeatLength, length))) * MathF.PI / 180;
        var pitch = Lerp(26, 0, InOut(Seg(t, 0, slam)));
        var shake = since > 0 ? 26 * MathF.Exp(-since * 7) * MathF.Sin(since * 55) : 0;
        var push = (1 + .1f * InOut(Seg(t, slam, length))) * (1 + 2.2f * leave);

        Glow(c, Cx, Cy, 1300, Deep.WithAlpha((byte)(120 + 135 * Seg(t, 0, slam))));

        // Streaks of light rushing past give the flight its speed.
        var random = new Random(11);
        using (var streak = new SKPaint { StrokeWidth = 3, StrokeCap = SKStrokeCap.Round, IsAntialias = true, BlendMode = SKBlendMode.Plus })
            for (var i = 0; i < 90; i++)
            {
                float a = (float)random.NextDouble() * MathF.Tau, offset = (float)random.NextDouble();
                var travel = (offset + t * (.55f + offset * .5f)) % 1;
                var far = 120 + travel * travel * 1500;
                var tail = far + 30 + 260 * travel;
                streak.Color = Gold2.WithAlpha((byte)(150 * travel * (1 - leave)));
                c.DrawLine(Cx + MathF.Cos(a) * far, Cy + MathF.Sin(a) * far, Cx + MathF.Cos(a) * tail, Cy + MathF.Sin(a) * tail, streak);
            }

        var tiles = new List<(int Col, int Row, float X, float Y, float Z, float Rx, float Ry, float Rz, float Land)>();
        var scatter = new Random(5);
        for (var row = 0; row < rows; row++)
        for (var col = 0; col < columns; col++)
        {
            float homeX = (col + .5f) * tileW - boardW / 2, homeY = (row + .5f) * tileH - boardH / 2;
            var distance = MathF.Sqrt(homeX * homeX + homeY * homeY) / 900;
            float N() => (float)scatter.NextDouble() * 2 - 1;
            float sx = N() * 1700, sy = N() * 1100, sz = 700 + N() * 1500, srx = N() * 200, sry = N() * 200, srz = N() * 120;
            // Centre pieces land first; the last one lands on the downbeat.
            var arrives = slam - .75f + distance * .75f;
            var p = In(Seg(t, arrives - 1.5f, arrives));
            var away = 1 - p;
            // After the hit, a ripple runs outwards from the middle.
            var wave = since > distance * .45f ? MathF.Exp(-(since - distance * .45f) * 4.5f) * MathF.Sin((since - distance * .45f) * 17) : 0;
            var x = homeX * (1 + .012f * away) + sx * away;
            var y = homeY + sy * away;
            var z = sz * away - 230 * wave;
            // Turn the whole board about its upright axis.
            var turnedX = x * MathF.Cos(yaw) - z * MathF.Sin(yaw);
            var turnedZ = x * MathF.Sin(yaw) + z * MathF.Cos(yaw);
            tiles.Add((col, row, turnedX, y, turnedZ, pitch + srx * away + 16 * wave, -yaw * 180 / MathF.PI + sry * away, srz * away, arrives));
        }

        c.Save();
        Zoom(c, push, Cx - shake, Cy + shake * .5f);
        using var paint = new SKPaint { IsAntialias = true };
        float sourceW = desk.Width / (float)columns, sourceH = desk.Height / (float)rows;
        foreach (var tile in tiles.OrderByDescending(v => v.Z))
        {
            if (tile.Z < -focal * .6f) continue;
            var f = focal / (focal + tile.Z);
            c.Save();
            var m = Tilt(Cx + tile.X * f, Cy + tile.Y * f, tileW, tileH, tile.Rx, tile.Ry, tile.Rz, f, focal);
            c.Concat(in m);
            // A hair of overlap once seated, so no seams show.
            var seat = Seg(t, tile.Land - .1f, tile.Land);
            var r = SKRect.Inflate(SKRect.Create(0, 0, tileW, tileH), seat - 3 * (1 - seat), seat - 3 * (1 - seat));
            c.DrawImage(desk, SKRect.Create(tile.Col * sourceW, tile.Row * sourceH, sourceW, sourceH), r, Smooth, paint);
            var flash = t < tile.Land ? 1 - seat : MathF.Exp(-(t - tile.Land) * 6);
            if (flash > .03f)
            {
                using var edge = new SKPaint { Color = Gold2.WithAlpha((byte)(255 * Clamp(flash))), Style = SKPaintStyle.Stroke, StrokeWidth = 5, IsAntialias = true };
                c.DrawRect(r, edge);
            }
            c.Restore();
        }
        c.Restore();

        Burst(c, Cx, Cy, since, 1100, Cream);
        Burst(c, Cx, Cy, since - BeatLength, 800, Gold2);
        if (since is > 0 and < .35f) Flat(c, Cream.WithAlpha((byte)(170 * (1 - since / .35f))));

        // The line slams over it, one part every two beats.
        string[] words = { "BUILT", "TO BE", "YOURS" };
        var step = (int)((t - slam - BeatLength) / (2 * BeatLength));
        if (t > slam + BeatLength && leave < .5f)
        {
            var which = Math.Min(words.Length - 1, step);
            var u = t - slam - BeatLength - which * 2 * BeatLength;
            var p = Hit(u, 0, 22, .6f);
            Flat(c, Ink.WithAlpha((byte)(120 * Clamp(p))));
            c.Save();
            Zoom(c, Math.Max(.01f, 1 + 1.6f * (1 - p)), Cx, Cy);
            c.RotateDegrees((which - 1) * -4 * p, Cx, Cy);
            Hollow(c, words[which], Cx, Cy + 130 - 90 * Clamp(u * 3), 380, Gold2.WithAlpha(150));
            Text(c, words[which], Cx, Cy + 130, 380, which == 2 ? Gold2 : Cream);
            c.Restore();
        }
        if (leave > .4f) Flat(c, Gold2.WithAlpha((byte)(255 * Seg(leave, .4f, 1))));
    }

    private static readonly (string Shot, string Icon, string Name, string Line)[] Showcased =
    {
        ("ms1", "musify", "Musify", "your library, your sound"),
        ("fw1", "filewave", "Filewave", "every file in reach"),
        ("hd3", "hide", "HIDE", "write it here"),
        ("st2", "", "Settings", "shape it your way"),
        ("xc3", "", "XCU", "the terminal, built in"),
    };

    // Each app is wiped in by a growing bar, then floats.
    private void Apps(SKCanvas c, float t)
    {
        var each = (BarTime(36) - BarTime(28)) / Showcased.Length;
        var index = Math.Min(Showcased.Length - 1, (int)(t / each));
        var u = t - index * each;
        var dark = index % 2 == 0;
        var wipe = Program.Cuts ? 1 : InOut(Seg(u, 0, 1.5f * BeatLength));

        if (wipe < 1) AppCard(index - 1, u + each);
        c.Save();
        c.ClipRect(new SKRect(0, 0, W * wipe, H));
        AppCard(index, u);
        c.Restore();
        if (wipe > 0 && wipe < 1) Fill(c, SKRect.Create(W * wipe - 60, -20, 90, H + 40), 0, dark ? Gold2 : Ink);
        Burst(c, 330, 250, u - 2 * BeatLength, 170, dark ? Gold2 : Ink);

        void AppCard(int i, float time)
        {
            if (i < 0) { Flat(c, Gold2); return; }
            var (shot, icon, name, line) = Showcased[i];
            var night = i % 2 == 0;
            Flat(c, night ? Ink : Cream);
            var colour = night ? Cream : Ink;
            var arrive = Hit(time, BeatLength * .5f, 11, .72f);
            c.Save();
            var tilt = Tilt(Cx + 230 + (1 - arrive) * 900, Cy + 40 + 10 * MathF.Sin(time * 1.6f), 1180, 737,
                4, -17 + 7 * Clamp(time / each), 0, 1, 2400);
            c.Concat(in tilt);
            var r = SKRect.Create(0, 0, 1180, 737);
            Shadow(c, r, 80, night ? .6f : .3f, 50);
            c.Save();
            using (var round = new SKRoundRect(r, 22)) c.ClipRoundRect(round, antialias: true);
            Image(c, AppShot(shot), r);
            c.Restore();
            Rim(c, r, 22, .6f, 2);
            c.Restore();
            var pop = Math.Max(0, Hit(time, BeatLength));
            if (icon.Length > 0) Image(c, Icon(icon), SKRect.Create(230 - 75 * pop, 250 - 75 * pop, 150 * pop, 150 * pop));
            else Mark(c, 230, 250, 140 * pop);
            var wide = Math.Min(104, 104 * 470 / Measure(name, 104));
            Masked(c, name, 110 + Measure(name, wide) / 2, 480, wide, time, BeatLength, colour);
            Text(c, line, 112, 560, 42, colour.WithAlpha((byte)(255 * Seg(time, 3 * BeatLength, 4 * BeatLength))), bold: false, align: SKTextAlign.Left);
        }
    }

    private static readonly (string Word, string Key, string Colour)[] ModeWords =
    {
        ("CODE", "mode-code", "#FFC21A"), ("WORK", "mode-work", "#2F47FF"), ("PLAY", "mode-play", "#E0314B"),
    };

    // A circle opens from the centre onto each mode in turn.
    private void ModeBeats(SKCanvas c, float t)
    {
        var each = (BarTime(40) - BarTime(36)) / ModeWords.Length;
        var index = Math.Min(ModeWords.Length - 1, (int)(t / each));
        var u = t - index * each;
        Flat(c, index == 0 ? Ink : Hex(ModeWords[index - 1].Colour));
        var open = Program.Cuts ? 1 : InOut(Seg(u, 0, 1.5f * BeatLength));
        Disc(c, Cx, Cy, 1150 * open, Hex(ModeWords[index].Colour));
        var p = Math.Max(.01f, Hit(u, BeatLength * .5f));
        var ink = index == 0 ? Ink : Cream;
        if (_tex.Get(ModeWords[index].Key) is { } icon)
        {
            using var tint = SKColorFilter.CreateBlendMode(ink, SKBlendMode.SrcIn);
            using var paint = new SKPaint { ColorFilter = tint, IsAntialias = true };
            c.DrawImage(icon, SKRect.Create(Cx - 190 * p, 320 - 190 * p, 380 * p, 380 * p), Smooth, paint);
        }
        Masked(c, ModeWords[index].Word, Cx, 760, 220, u, BeatLength * .5f, ink);
        Text(c, "mode", Cx, 870, 72, ink, bold: false);
        Burst(c, Cx, 320, u - BeatLength, 330, ink);
    }

    private static readonly string[] Orbiting = { "musify", "filewave", "aurevia", "medialux", "ariasphere", "hide", "arx" };

    // Particles condense into a ring, the ring bursts and leaves the apps circling.
    private void Particles(SKCanvas c, float t)
    {
        var length = BarTime(45) - BarTime(40);
        var burstAt = 2 * BarLength;
        var gather = InOut(Seg(t, 0, burstAt));
        var since = t - burstAt;
        var fly = since > 0 ? 1 - MathF.Exp(-since * 2.6f) : 0;
        var collapse = Program.Cuts ? 0 : InOut(Seg(t, length - 2 * BeatLength, length));
        var random = new Random(7);
        using var dot = new SKPaint { IsAntialias = true, BlendMode = SKBlendMode.Plus };
        for (var i = 0; i < 700; i++)
        {
            float a = (float)random.NextDouble() * MathF.Tau, far = 300 + (float)random.NextDouble() * 1100;
            float size = 2 + (float)random.NextDouble() * 5, drift = (float)random.NextDouble();
            var spin = a + t * (.35f + drift * .3f);
            var radius = Lerp(far, 300 + (drift - .5f) * 40, gather) + fly * (260 + drift * 900);
            radius *= 1 - collapse;
            dot.Color = (i % 4 == 0 ? Cream : Gold2).WithAlpha((byte)(230 * (1 - fly * drift * .8f)));
            c.DrawCircle(Cx + MathF.Cos(spin) * radius, Cy + MathF.Sin(spin) * radius, size * (1 + gather * .4f), dot);
        }
        Burst(c, Cx, Cy, since, 700, Cream);
        if (since > 0)
        {
            var spread = Hit(t, burstAt, 8, .7f) * (1 - collapse);
            for (var i = 0; i < Orbiting.Length; i++)
            {
                var a = i * MathF.Tau / Orbiting.Length + since * .5f;
                var s = 160 * Clamp(spread);
                Image(c, Icon(Orbiting[i]), SKRect.Create(Cx + MathF.Cos(a) * 700 * spread - s / 2, Cy + MathF.Sin(a) * 380 * spread - s / 2, s, s));
            }
            Masked(c, "All built in", Cx, Cy + 40, 118, t, burstAt + BeatLength, Cream.WithAlpha((byte)(255 * (1 - collapse))));
        }
        // The cloud collapses to a dot, which becomes the dot of the end card.
        Disc(c, Cx, Cy, 24 * Seg(collapse, .6f, 1), Gold2);
    }

    private void Finale(SKCanvas c, float t)
    {
        const float size = 170;
        var name = Measure("VOLTRIX", size);
        var left = Cx - (200 + 50 + name) / 2;
        var settle = Program.Cuts ? 1 : InOut(Seg(t, 0, 2 * BeatLength));
        var dot = new SKPoint(Lerp(Cx, left + 250 + name + 38, settle), Lerp(Cy, Cy + 28, settle));
        if (!Program.Cuts) Ring(c, Cx, Cy, 900 * Out(Seg(t, 0, .8f)), 10 * (1 - Seg(t, 0, .8f)), Gold2.WithAlpha((byte)(255 * (1 - Seg(t, 0, .8f)))));
        Disc(c, dot.X, dot.Y, Lerp(24, 18, settle), Gold2);
        Mark(c, left + 100, Cy - 30, 200 * Math.Max(0, Hit(t, BeatLength)), 1);
        Masked(c, "VOLTRIX", left + 250 + name / 2, Cy + 45, size, t, BeatLength * 2, Cream);
        Text(c, "your space, your world", Cx, Cy + 190, 62, Cream.WithAlpha((byte)(255 * Seg(t, BarLength, BarLength * 1.5f))), bold: false);
        const string call = "YOUR  SPACE.  YOUR  WORLD.";
        var typed = call[..(int)(call.Length * Seg(t, BarLength * 1.5f, BarLength * 3))];
        Set(c, typed, Cx, Cy + 300, 30, Gold2, Mono);
        Fill(c, SKRect.Create(Cx - 330 * Hit(t, BarLength), Cy + 244, 660 * Hit(t, BarLength), 2), 1, Cream.WithAlpha(120));
    }
}
