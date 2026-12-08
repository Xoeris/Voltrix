using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

/// <summary>
/// V3: a contact sheet in motion. Ten topics, five variants each (A from V1, B from V2, C, D, E new), numbered
/// on screen so the owner can choose. Scenes meet on hard cuts. --pick-2,5,9 plays just those, in that order.
/// </summary>
internal sealed partial class Film
{
    private sealed record Variant(string Topic, string Letter, string Name, float Length, World World, Action<SKCanvas, float> Draw);

    private Variant[] Variants()
    {
        // V2's scenes paint on their own dark ground.
        Action<SKCanvas, float> Dark(Action<SKCanvas, float> draw) => (c, t) =>
        {
            Flat(c, Ink);
            draw(c, t);
        };
        var bar = BarLength;
        return new Variant[]
        {
            new("OPENING", "A", "Line draws the mark", 3.0f, World.Night, Intro),
            new("OPENING", "B", "Spark and line", 3.9f * bar, World.Night, Dark(Spark)),
            new("OPENING", "C", "Hexagon shockwaves", 3.6f, World.Night, Dark(HexOpening)),

            new("TITLE", "A", "Flip roller", 3.0f, World.Hex, Roller),
            new("TITLE", "B", "Letters slam on gold", 4 * bar, World.Night, Brand),
            new("TITLE", "C", "Letters from depth", 4.0f, World.Night, Dark(DepthTitle)),

            new("STATEMENT", "A", "Marquee banner", 2.4f, World.Night, (c, t) => Marquee(c, t, "CRYSTAL", false)),
            new("STATEMENT", "B", "Three word swaps", 4 * bar, World.Night, Triplet),
            new("STATEMENT", "C", "Stacked bars", 4.0f, World.Night, Dark(StackedWords)),

            new("DESKTOP", "A", "Device swings in", 3.4f, World.Day, SwingIn),
            new("DESKTOP", "B", "Tiles assemble", 4 * bar, World.Night, Dark(Assemble)),
            new("DESKTOP", "C", "Layers in depth", 4.8f, World.Night, Dark(DepthLayers)),

            new("SHELL", "A", "Island close-up", 2.8f, World.Hex, IslandCloseUp),
            new("SHELL", "B", "One shape morphs", 6 * bar, World.Night, Dark(ShellMorph)),
            new("SHELL", "C", "Panel carousel", 5.0f, World.Night, Dark(PanelCarousel)),

            new("INTERACTION", "A", "Configure a mode", 3.8f, World.Day, ModeConfig),
            new("INTERACTION", "B", "Apply Crystal", 6 * bar, World.Night, Interaction),
            new("INTERACTION", "C", "Pick a network", 4.6f, World.Night, Dark(NetworkPick)),

            new("MODES", "A", "Black hole swallow", 4.8f, World.Night, Modes),
            new("MODES", "B", "Circle openings", 4 * bar, World.Night, ModeBeats),
            new("MODES", "C", "Three columns", 4.6f, World.Night, Dark(ModeColumns)),

            new("APPS", "A", "Dock magnification", 3.2f, World.Hex, FanMenu),
            new("APPS", "B", "App by app", 8 * bar, World.Night, Apps),
            new("APPS", "C", "Window drum", 6.0f, World.Night, Dark(AppDrum)),

            new("VARIETY", "A", "Wall of panels", 3.2f, World.Night, Wall),
            new("VARIETY", "B", "Particle ring", 5 * bar, World.Night, Dark(Particles)),
            new("VARIETY", "C", "Pull back to mosaic", 4.6f, World.Night, Dark(MosaicPull)),

            new("ENDING", "A", "Voltrix outro", 5.0f, World.Night, Outro),
            new("ENDING", "B", "Dot to logo", 5 * bar, World.Night, Dark(Finale)),
            new("ENDING", "C", "Everything converges", 5.0f, World.Night, Dark(ConvergeEnd)),
        };
    }

    private Variant[] _chosen = Array.Empty<Variant>();
    private int[] _numbers = Array.Empty<int>();

    private (float, World, Action<SKCanvas, float>)[] TimelineV3()
    {
        var all = Variants().Concat(MoreVariants()).ToArray();
        var wanted = Program.Pick.Where(n => n >= 1 && n <= all.Length).ToArray();
        _numbers = wanted.Length > 0 ? wanted : Enumerable.Range(1, all.Length).ToArray();
        _chosen = _numbers.Select(n => all[n - 1]).ToArray();
        return _chosen.Select(v => (v.Length, v.World, v.Draw)).ToArray();
    }

    /// <summary>The number to quote when choosing.</summary>
    private void VariantLabel(SKCanvas c, int index)
    {
        // A guide for choosing while previewing; rendered videos are always clean.
        if (Program.NoLabel || Program.Render is not null) return;
        var v = _chosen[index];
        var text = $"{_numbers[index]:00}  {v.Topic} {v.Letter}  ·  {v.Name}";
        var width = Measure(text, 30) + 56;
        Fill(c, SKRect.Create(40, 36, width, 62), 14, Hex("#000000", .72f));
        Text(c, text, 68, 78, 30, Hex(_p.Accent), align: SKTextAlign.Left);
    }

    // ----- the new "C" variants -----

    private void HexOpening(SKCanvas c, float t)
    {
        Glow(c, Cx, Cy, 900, Deep.WithAlpha((byte)(220 * Seg(t, 0, 1))));
        for (var i = 0; i < 6; i++)
        {
            var p = (t * .55f + i / 6f) % 1;
            using var hex = Polygon(Cx, Cy, 90 + p * 1300, 6, 30 + t * 22 + i * 9);
            using var line = new SKPaint { Color = Gold2.WithAlpha((byte)(210 * (1 - p) * Seg(t, 0, .5f))), Style = SKPaintStyle.Stroke, StrokeWidth = 16 * (1 - p) + 2, IsAntialias = true };
            c.DrawPath(hex, line);
        }
        Burst(c, Cx, Cy, t - .8f, 620, Cream);
        Mark(c, Cx, Cy, 300 * Math.Max(0, Hit(t, .8f, 13, .55f)), 1);
        Masked(c, "VOLTRIX", Cx, Cy + 300, 110, t, 1.7f, Cream);
    }

    private void DepthTitle(SKCanvas c, float t)
    {
        const string name = "VOLTRIX";
        const float size = 250;
        Glow(c, Cx, Cy, 1100, Deep.WithAlpha(200));
        var x = -Measure(name, size) / 2;
        c.Save();
        Zoom(c, 1 + .03f * t, Cx, Cy);
        for (var i = 0; i < name.Length; i++)
        {
            var letter = name[i].ToString();
            var width = Measure(letter, size);
            var p = Hit(t, .12f * i, 8, .72f);
            var z = (1 - p) * 4200;
            var f = 2000 / (2000 + z);
            var turn = Tilt(Cx + (x + width / 2) * f, Cy + (i % 2 == 0 ? -1 : 1) * 500 * (1 - p) * f, width + 40, size, 0, (1 - p) * 110, 0, f, 2000);
            c.Save();
            c.Concat(in turn);
            for (var depth = 7; depth >= 1; depth--)
                Text(c, letter, width / 2 + 20 + depth * 2, size * .86f + depth * 3, size, Deep);
            Text(c, letter, width / 2 + 20, size * .86f, size, Gold2.WithAlpha((byte)(255 * Clamp(p * 2))));
            c.Restore();
            x += width;
        }
        c.Restore();
        Text(c, "your space, your world", Cx, Cy + 260, 60, Cream.WithAlpha((byte)(255 * Seg(t, 1.6f, 2.1f))), bold: false);
    }

    private void StackedWords(SKCanvas c, float t)
    {
        string[] words = { "YOUR SPACE", "YOUR RULES", "YOUR WORLD" };
        for (var i = 0; i < words.Length; i++)
        {
            var p = Hit(t, .25f + i * .55f, 14, .72f);
            if (p <= 0) continue;
            var y = 210 + i * 330;
            var side = i % 2 == 0 ? -1 : 1;
            var band = SKRect.Create((1 - p) * side * W, y - 135, W, 270);
            Fill(c, band, 0, i == 1 ? Cream : Gold2);
            c.Save();
            c.ClipRect(band);
            Text(c, words[i], Cx - side * (t - 2) * 60, y + 72, 210, Ink);
            c.Restore();
        }
    }

    private void DepthLayers(SKCanvas c, float t)
    {
        var flat = InOut(Seg(t, 3.0f, 4.2f));
        var open = Hit(t, .2f, 6, .8f) * (1 - flat);
        var yaw = Lerp(38 - 52 * InOut(Seg(t, 0, 3)), 0, flat);
        Glow(c, Cx, Cy, 1200, Deep.WithAlpha(180));
        var desk = Desk();

        void Layer(float w, float h, float x, float y, float z, Action<SKRect> draw)
        {
            var a = yaw * MathF.PI / 180;
            var px = x * MathF.Cos(a) - z * MathF.Sin(a);
            var pz = x * MathF.Sin(a) + z * MathF.Cos(a);
            var f = 2000 / (2000 + pz);
            var m = Tilt(Cx + px * f, Cy + y * f, w, h, 8 * (1 - flat), -yaw, 0, f, 2000);
            c.Save();
            c.Concat(in m);
            draw(SKRect.Create(0, 0, w, h));
            c.Restore();
        }

        Layer(1360, 765, 0, 0, 180 * open, r =>
        {
            Shadow(c, r, 80, .6f, 50);
            if (_tex.Get("wallpaper") is { } wall) Cover(c, wall, r);
            Rim(c, r, 20, .8f, 3);
        });
        if (flat > 0) Layer(1360, 765, 0, 0, 0, r => Image(c, desk, r, flat));
        (string Key, float X, float Y, float Z, float Width)[] parts =
        {
            ("SystemQuickPanel", -430, 10, -380, 330), ("PerformanceQuickPanel", 430, 10, -520, 330),
            ("DynamicIslandShell", 0, -330, -260, 470), ("MiniDock", -200, 330, -620, 360), ("FavDock", 250, 330, -440, 360),
            ("PowerPanel", 0, 40, -700, 520),
        };
        foreach (var part in parts)
        {
            if (_tex.Get(part.Key) is not { } image) continue;
            var h = part.Width * image.Height / image.Width;
            Layer(part.Width, h, part.X, part.Y, part.Z * open, r =>
            {
                Fill(c, r, 22, Hex("#17151C", .9f * (1 - flat)));
                Image(c, image, r, 1 - flat);
                Rim(c, r, 22, .7f * (1 - flat), 2);
            });
        }
    }

    private void PanelCarousel(SKCanvas c, float t)
    {
        string[] keys = { "SystemQuickPanel", "PerformanceQuickPanel", "ModeConfig", "PowerPanel", "NotificationPanel" };
        string[] names = { "Wireless", "Performance", "Modes", "Power", "Notifications" };
        var step = Math.Max(0, t - .3f) / .9f;
        var whole = MathF.Floor(step);
        var at = whole + InOut(Seg(step - whole, .45f, 1));
        Glow(c, Cx, Cy + 100, 1100, Deep.WithAlpha(210));
        foreach (var i in Enumerable.Range(0, keys.Length).OrderByDescending(i => Math.Abs(Offset(i))))
        {
            if (_tex.Get(keys[i]) is not { } image) continue;
            var d = Offset(i);
            var height = 720f;
            var width = Math.Min(760, height * image.Width / image.Height);
            height = width * image.Height / image.Width;
            var z = Math.Abs(d) * 520;
            var f = 2000 / (2000 + z);
            var m = Tilt(Cx + d * 620 * f, Cy - 20, width, height, 0, -d * 34, 0, f * Math.Max(.01f, Hit(t, .08f * i)), 2000);
            c.Save();
            c.Concat(in m);
            var r = SKRect.Create(0, 0, width, height);
            Shadow(c, r, 70, .6f, 40);
            Fill(c, r, 30, Hex("#16141B", .95f));
            Image(c, image, r);
            Rim(c, r, 30, Math.Abs(d) < .5f ? .9f : .3f, 3);
            c.Restore();
        }
        var near = ((int)MathF.Round(at) % keys.Length + keys.Length) % keys.Length;
        Text(c, names[near], Cx, 1000, 58, Gold2);

        float Offset(int i)
        {
            var d = (i - at) % keys.Length;
            if (d > keys.Length / 2f) d -= keys.Length;
            if (d < -keys.Length / 2f) d += keys.Length;
            return d;
        }
    }

    private void NetworkPick(SKCanvas c, float t)
    {
        Glow(c, 560, Cy, 900, Deep.WithAlpha(200));
        var open = Math.Max(.01f, Hit(t, .15f, 12, .66f));
        var picked = t > 2.4f;
        var card = SKRect.Create(960 - 380, Cy - 440, 760, 880);
        c.Save();
        Zoom(c, Lerp(1, 1.22f, InOut(Seg(t, .9f, 2.4f))) - .12f * InOut(Seg(t, 3.0f, 4.0f)), Cx, Cy);
        c.Save();
        c.Scale(open, open, card.MidX, card.MidY);
        Shadow(c, card, 80, .6f, 50);
        Fill(c, card, 44, Hex("#16141B"));
        Rim(c, card, 44, .6f, 2);
        Text(c, "Wireless", card.Left + 52, card.Top + 104, 60, Gold2, align: SKTextAlign.Left);
        WifiRows(c, card, t, .4f, picked ? 1 : -1);
        c.Restore();
        var target = new SKPoint(card.Right - 150, card.Top + 400);
        Pointer(c, t, 1.3f, 2.35f, new SKPoint(1750, 1000), target, 2.4f, 90);
        Burst(c, target.X, target.Y, t - 2.4f, 420, Gold2);
        c.Restore();
        var toast = Hit(t, 2.75f);
        var note = SKRect.Create(W - 600 * toast, 150, 540, 120);
        Fill(c, note, 28, Cream);
        Text(c, "Studio 5 GHz connected", note.Left + 36, note.MidY + 13, 36, Ink, align: SKTextAlign.Left);
    }

    private void ModeColumns(SKCanvas c, float t)
    {
        var focus = Math.Min(2, (int)(Math.Max(0, t - .9f) / 1.1f));
        float x = 0;
        var shares = new float[3];
        var step = InOut(Seg((t - .9f) % 1.1f, 0, .35f));
        for (var i = 0; i < 3; i++)
        {
            var now = t < .9f ? 1f : i == focus ? 2.2f : 1;
            var before = t < 2.0f ? 1f : i == focus - 1 ? 2.2f : 1;
            shares[i] = Lerp(before, now, step);
        }
        var total = shares.Sum();
        for (var i = 0; i < 3; i++)
        {
            var width = W * shares[i] / total;
            var rise = (1 - Hit(t, i * .12f, 11, .75f)) * H;
            var column = SKRect.Create(x, rise, width + 1, H);
            Fill(c, column, 0, Hex(ModeWords[i].Colour));
            var ink = i == 0 ? Ink : Cream;
            var grow = Clamp((shares[i] - 1) / 1.2f);
            if (_tex.Get(ModeWords[i].Key) is { } icon)
            {
                using var tint = SKColorFilter.CreateBlendMode(ink, SKBlendMode.SrcIn);
                using var paint = new SKPaint { ColorFilter = tint, IsAntialias = true };
                var s = 220 + 150 * grow;
                c.DrawImage(icon, SKRect.Create(column.MidX - s / 2, rise + 400 - s / 2, s, s), Smooth, paint);
            }
            Text(c, ModeWords[i].Word, column.MidX, rise + 760, 110 + 70 * grow, ink);
            x += width;
        }
    }

    private static readonly string[] DrumShots = { "ms1", "fw1", "hd3", "xc3", "st2", "ms3", "fw3", "hd1" };

    private void AppDrum(SKCanvas c, float t)
    {
        const float radius = 1500;
        var step = Math.Max(0, t - .3f) / .7f;
        var whole = MathF.Floor(step);
        var turn = (whole + InOut(Seg(step - whole, .35f, 1))) * MathF.Tau / DrumShots.Length;
        Glow(c, Cx, Cy, 1000, Deep.WithAlpha(220));
        var faces = Enumerable.Range(0, DrumShots.Length)
            .Select(i => (Index: i, A: i * MathF.Tau / DrumShots.Length - turn))
            .OrderByDescending(v => radius - MathF.Cos(v.A) * radius);
        foreach (var face in faces)
        {
            var z = radius - MathF.Cos(face.A) * radius + 260;
            var f = 2000 / (2000 + z);
            var m = Tilt(Cx + MathF.Sin(face.A) * radius * f, Cy, 1180, 737, 0, -face.A * 180 / MathF.PI, 0, f * Math.Max(.01f, Hit(t, 0)), 2000);
            c.Save();
            c.Concat(in m);
            var r = SKRect.Create(0, 0, 1180, 737);
            c.Save();
            using (var round = new SKRoundRect(r, 24)) c.ClipRoundRect(round, antialias: true);
            Image(c, AppShot(DrumShots[face.Index]), r);
            c.Restore();
            Fill(c, r, 24, Hex("#000000", .65f * Clamp((1 - MathF.Cos(face.A)) / 1.4f)));
            Rim(c, r, 24, .7f, 2);
            c.Restore();
        }
        Masked(c, "Built in, ready to go", Cx, 150, 70, t, .5f, Cream);
    }

    private void MosaicPull(SKCanvas c, float t)
    {
        var pull = InOut(Seg(t, .2f, 3.8f));
        c.Save();
        Zoom(c, Lerp(3.4f, .8f, pull), Cx, Cy);
        c.RotateDegrees(Lerp(14, -8, pull), Cx, Cy);
        for (var row = -2; row <= 2; row++)
        for (var col = -3; col <= 3; col++)
        {
            var r = SKRect.Create(Cx - 280 + col * 596 + (row % 2 == 0 ? 1 : -1) * (t - 2) * 30 * Math.Abs(row), Cy - 175 + row * 384, 560, 350);
            var shot = row == 0 && col == 0 ? "ms1" : DrumShots[Math.Abs(row * 7 + col * 3) % DrumShots.Length];
            c.Save();
            using (var round = new SKRoundRect(r, 18)) c.ClipRoundRect(round, antialias: true);
            Image(c, AppShot(shot), r);
            c.Restore();
            Rim(c, r, 18, .5f, 2);
        }
        c.Restore();
        var dim = Seg(t, 2.6f, 3.3f);
        Fill(c, new SKRect(0, 0, W, H), 0, Ink.WithAlpha((byte)(150 * dim)));
        if (t > 2.7f) Masked(c, "Endless ways to work", Cx, Cy + 36, 108, t, 2.7f, Cream);
    }

    private void ConvergeEnd(SKCanvas c, float t)
    {
        var pull = InOut(Seg(t, .2f, 2.2f));
        for (var i = 0; i < 24; i++)
        {
            var a = i * 2.39996f + t * (1.2f + pull * 2);
            var far = (650 + i % 5 * 150) * (1 - pull);
            var size = (190 + i % 3 * 70) * (1 - pull * .85f);
            if (pull >= .999f) continue;
            var r = SKRect.Create(Cx + MathF.Cos(a) * far * 1.4f - size / 2, Cy + MathF.Sin(a) * far * .8f - size * .31f, size, size * .625f);
            Image(c, AppShot(DrumShots[i % DrumShots.Length]), r, 1 - Seg(pull, .8f, 1));
        }
        Glow(c, Cx, Cy - 80, 700, Gold2.WithAlpha((byte)(150 * Seg(t, 1.8f, 2.4f))));
        Burst(c, Cx, Cy - 80, t - 2.2f, 900, Gold2);
        Mark(c, Cx, Cy - 80, 300 * Math.Max(0, Hit(t, 2.2f, 12, .6f)), 1);
        Masked(c, "VOLTRIX", Cx, Cy + 240, 150, t, 2.6f, Cream);
        Text(c, "your space, your world", Cx, Cy + 340, 52, Gold2.WithAlpha((byte)(255 * Seg(t, 3.4f, 3.9f))), bold: false);
    }
}
