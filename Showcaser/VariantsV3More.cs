using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

/// <summary>V3 variants D (31-40) and E (41-50), one of each per topic.</summary>
internal sealed partial class Film
{
    private Variant[] MoreVariants()
    {
        Action<SKCanvas, float> Dark(Action<SKCanvas, float> draw) => (c, t) =>
        {
            Flat(c, Ink);
            draw(c, t);
        };
        Variant V(string topic, string letter, string name, float length, Action<SKCanvas, float> draw) =>
            new(topic, letter, name, length, World.Night, Dark(draw));
        return new[]
        {
            V("OPENING", "D", "Light beam scan", 3.6f, BeamOpening),
            V("TITLE", "D", "Split halves", 3.8f, SplitTitle),
            V("STATEMENT", "D", "Rolling words", 4.4f, RollingWords),
            V("DESKTOP", "D", "Iris reveal", 4.2f, IrisDesktop),
            V("SHELL", "D", "Dock wave", 4.2f, DockWave),
            V("INTERACTION", "D", "Type a command", 4.8f, CommandType),
            V("MODES", "D", "Rotating dial", 5.0f, ModeDial),
            V("APPS", "D", "Card deal", 5.4f, CardDeal),
            V("VARIETY", "D", "Icon galaxy", 4.6f, IconGalaxy),
            V("ENDING", "D", "Light sweep", 4.6f, SweepEnd),

            V("OPENING", "E", "Dots form the grid", 3.8f, DotOpening),
            V("TITLE", "E", "Fill rising", 4.0f, FillTitle),
            V("STATEMENT", "E", "Diagonal rows", 4.0f, DiagonalRows),
            V("DESKTOP", "E", "Blinds flip", 4.4f, BlindsDesktop),
            V("SHELL", "E", "Panels cascade", 4.4f, Cascade),
            V("INTERACTION", "E", "Drag a slider", 4.6f, SliderDrag),
            V("MODES", "E", "Split-flap names", 4.8f, FlapModes),
            V("APPS", "E", "Isometric flight", 5.2f, IsoFlight),
            V("VARIETY", "E", "Opposing film strips", 4.4f, FilmStrips),
            V("ENDING", "E", "Terminal sign-off", 5.0f, TerminalEnd),
        };
    }

    private void Card(SKCanvas c, SKImage? image, SKRect r, float radius, float alpha = 1)
    {
        if (alpha <= 0) return;
        c.Save();
        using (var round = new SKRoundRect(r, radius)) c.ClipRoundRect(round, antialias: true);
        Image(c, image, r, alpha);
        c.Restore();
        Rim(c, r, radius, .6f * alpha, 2);
    }

    private void Tinted(SKCanvas c, string key, SKRect r, SKColor colour)
    {
        if (_tex.Get(key) is not { } icon) return;
        using var tint = SKColorFilter.CreateBlendMode(colour, SKBlendMode.SrcIn);
        using var paint = new SKPaint { ColorFilter = tint, IsAntialias = true };
        c.DrawImage(icon, r, Smooth, paint);
    }

    // ----- openings -----

    private void BeamOpening(SKCanvas c, float t)
    {
        var x = Lerp(-300, W + 300, InOut(Seg(t, .2f, 1.8f)));
        c.Save();
        c.ClipRect(new SKRect(0, 0, x, H));
        Glow(c, Cx, Cy, 800, Deep);
        Mark(c, Cx, Cy - 60, 340, 1);
        Text(c, "VOLTRIX", Cx, Cy + 280, 130, Cream);
        c.Restore();
        if (x < W + 250)
        {
            Glow(c, x, Cy, 420, Gold2.WithAlpha(170));
            Fill(c, SKRect.Create(x - 5, 0, 10, H), 5, Cream);
        }
        Burst(c, Cx, Cy - 60, t - 1.9f, 700, Gold2);
    }

    private void DotOpening(SKCanvas c, float t)
    {
        var random = new Random(3);
        var gather = InOut(Seg(t, .1f, 1.9f));
        for (var row = 0; row < 12; row++)
        for (var col = 0; col < 22; col++)
        {
            float homeX = 120 + col * 80, homeY = 100 + row * 80;
            var x = Lerp((float)random.NextDouble() * W, homeX, gather);
            var y = Lerp((float)random.NextDouble() * H, homeY, gather);
            var wave = MathF.Max(0, MathF.Sin(t * 7 - MathF.Sqrt((homeX - Cx) * (homeX - Cx) + (homeY - Cy) * (homeY - Cy)) / 130));
            Disc(c, x, y, 3 + 9 * wave * Seg(t, 1.9f, 2.2f), Gold2.WithAlpha((byte)(90 + 140 * wave)));
        }
        var pop = Math.Max(0, Hit(t, 2.1f, 12, .62f));
        Disc(c, Cx, Cy, 260 * pop, Ink);
        Mark(c, Cx, Cy, 280 * pop, 1);
    }

    // ----- titles -----

    private void SplitTitle(SKCanvas c, float t)
    {
        var p = Hit(t, .2f, 10, .74f);
        Glow(c, Cx, Cy, 1000, Deep.WithAlpha(200));
        for (var half = 0; half < 2; half++)
        {
            var side = half == 0 ? -1 : 1;
            c.Save();
            c.ClipRect(new SKRect(0, half == 0 ? 0 : Cy, W, half == 0 ? Cy : H));
            Text(c, "VOLTRIX", Cx + side * (1 - p) * 1700, Cy + 105, 300, half == 0 ? Cream : Gold2);
            c.Restore();
        }
        var line = Hit(t, 1.0f);
        Fill(c, SKRect.Create(Cx - 640 * line, Cy - 3, 1280 * line, 6), 3, Gold2);
        Text(c, "a desktop of your own", Cx, Cy + 260, 54, Cream.WithAlpha((byte)(255 * Seg(t, 1.5f, 2f))), bold: false);
    }

    private void FillTitle(SKCanvas c, float t)
    {
        const float size = 320;
        Hollow(c, "VOLTRIX", Cx, Cy + 110, size, Cream.WithAlpha((byte)(255 * Seg(t, 0, .4f))));
        var level = Lerp(Cy + 170, Cy - 200, InOut(Seg(t, .5f, 2.8f)));
        using var wave = new SKPath();
        wave.MoveTo(0, H);
        for (var x = 0f; x <= W; x += 40) wave.LineTo(x, level + 22 * MathF.Sin(x / 150 + t * 5) * (1 - Seg(t, 2.4f, 2.9f)));
        wave.LineTo(W, H);
        wave.Close();
        c.Save();
        c.ClipPath(wave, antialias: true);
        Text(c, "VOLTRIX", Cx, Cy + 110, size, Gold2);
        c.Restore();
        Burst(c, Cx, Cy, t - 2.9f, 1100, Gold2);
    }

    // ----- statements -----

    private void RollingWords(SKCanvas c, float t)
    {
        string[] words = { "SPACE", "RULES", "SPEED", "STYLE", "WORLD" };
        var step = Math.Max(0, t - .3f) / .75f;
        var whole = MathF.Floor(step);
        var at = Math.Min(words.Length - 1, whole + InOut(Seg(step - whole, .35f, 1)));
        Glow(c, 1300, Cy, 800, Deep.WithAlpha(220));
        Text(c, "YOUR", 700, Cy + 80, 230, Cream, align: SKTextAlign.Right);
        for (var i = 0; i < words.Length; i++)
        {
            var d = i - at;
            if (Math.Abs(d) > 2.2f) continue;
            Text(c, words[i], 790, Cy + 80 + d * 270, 230 * (1 - Math.Min(1, Math.Abs(d)) * .3f),
                Gold2.WithAlpha((byte)(255 * Clamp(1 - Math.Abs(d) * .75f))), align: SKTextAlign.Left);
        }
    }

    private void DiagonalRows(SKCanvas c, float t)
    {
        c.Save();
        c.RotateDegrees(-12, Cx, Cy);
        for (var row = -3; row <= 3; row++)
        {
            var y = Cy + row * 210;
            var slide = (row % 2 == 0 ? 1 : -1) * (t * 260 - 400);
            if (row == 0)
            {
                Fill(c, SKRect.Create(-400, y - 150, W + 800, 220), 0, Gold2);
                Text(c, "MAKE IT YOURS   MAKE IT YOURS", Cx + slide, y + 20, 170, Ink);
            }
            else Hollow(c, "VOLTRIX  VOLTRIX  VOLTRIX", Cx + slide, y + 20, 170, Cream.WithAlpha((byte)(150 - Math.Abs(row) * 25)));
        }
        c.Restore();
    }

    // ----- desktop -----

    private void IrisDesktop(SKCanvas c, float t)
    {
        var open = InOut(Seg(t, .3f, 2.0f));
        using var iris = new SKPath();
        iris.AddCircle(Cx, Cy, 20 + 1140 * open);
        c.Save();
        c.ClipPath(iris, antialias: true);
        var zoom = Lerp(1.7f, 1, InOut(Seg(t, .3f, 3.6f)));
        c.Scale(zoom, zoom, Cx, Cy);
        Image(c, Desk(), new SKRect(0, 0, W, H));
        c.Restore();
        if (open < 1)
        {
            Ring(c, Cx, Cy, 20 + 1140 * open, 14, Gold2);
            Ring(c, Cx, Cy, 90 + 1240 * open, 4, Gold2.WithAlpha(120));
        }
    }

    private void BlindsDesktop(SKCanvas c, float t)
    {
        const int count = 12;
        var desk = Desk();
        var width = W / count;
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < count; i++)
        {
            var p = Hit(t, .2f + i * .12f, 9, .72f);
            var squeeze = Math.Abs(MathF.Cos((1 - p) * MathF.PI * 1.5f));
            var x = i * width + width / 2;
            var dest = SKRect.Create(x - width * squeeze / 2, 0, width * squeeze + 1, H);
            if (p <= 0) continue;
            var source = SKRect.Create(i * desk.Width / (float)count, 0, desk.Width / (float)count, desk.Height);
            c.DrawImage(desk, source, dest, Smooth, paint);
            if (p < .98f) Fill(c, dest, 0, Gold2.WithAlpha((byte)(200 * (1 - Clamp(p)))));
        }
    }

    // ----- shell -----

    private void DockWave(SKCanvas c, float t)
    {
        string[] icons = { "musify", "filewave", "aurevia", "medialux", "ariasphere", "hide", "arx" };
        Glow(c, Cx, 900, 1100, Deep);
        var tray = SKRect.Create(Cx - 770, 640, 1540, 260);
        var rise = Hit(t, .1f, 10, .72f);
        c.Save();
        c.Translate(0, (1 - rise) * 500);
        Glass(c, tray, 70, 1, .45f);
        for (var i = 0; i < icons.Length; i++)
        {
            var arrive = Math.Max(0, Hit(t, .4f + i * .1f, 13, .55f));
            var wave = MathF.Max(0, MathF.Sin((t - 1.6f) * 5 - i * .7f)) * Seg(t, 1.6f, 1.9f);
            var size = (150 + 90 * wave) * arrive;
            Image(c, Icon(icons[i]), SKRect.Create(tray.Left + 120 + i * 217 - size / 2, 840 - size - 140 * wave, size, size));
        }
        c.Restore();
        Masked(c, "Your dock, alive", Cx, 330, 120, t, .6f, Cream);
    }

    private void Cascade(SKCanvas c, float t)
    {
        (string Key, float X, float Y, float H)[] parts =
        {
            ("SidebarShell", 60, 40, 1000), ("SystemQuickPanel", 200, 130, 820), ("PerformanceQuickPanel", 790, 130, 820),
            ("NotificationPanel", 1380, 130, 740),
        };
        Glow(c, Cx, Cy, 1200, Deep.WithAlpha(210));
        for (var i = 0; i < parts.Length; i++)
        {
            if (_tex.Get(parts[i].Key) is not { } image) continue;
            var p = Hit(t, .25f + i * .35f, 11, .68f);
            if (p <= 0) continue;
            var width = parts[i].H * image.Width / image.Height;
            var r = SKRect.Create(parts[i].X, parts[i].Y - (1 - p) * 1300, width, parts[i].H);
            c.Save();
            c.RotateDegrees((1 - p) * (i % 2 == 0 ? 14 : -14), r.MidX, r.MidY);
            Shadow(c, r, 60, .55f, 36);
            Fill(c, r, 30, Hex("#16141B", .95f));
            Image(c, image, r);
            if (i == 1) WifiRows(c, r, t, 1.4f, t > 3 ? 1 : -1);
            if (i == 2) Meters(c, r, t, 1.8f);
            Rim(c, r, 30, .6f, 2);
            c.Restore();
            Burst(c, r.MidX, r.Bottom, t - .25f - i * .35f - .25f, 220, Gold2);
        }
    }

    // ----- interaction -----

    private void CommandType(SKCanvas c, float t)
    {
        const string command = "vlt set blur-style crystal";
        var typed = command[..(int)(command.Length * Seg(t, .5f, 2.7f))];
        var run = t - 3.0f;
        Glow(c, Cx, Cy, 1100, Deep.WithAlpha((byte)(160 + 90 * Seg(run, 0, .4f))));
        var box = SKRect.Create(260, Cy - 200, 1400, 400);
        var open = Math.Max(.01f, Hit(t, .1f, 12, .68f));
        c.Save();
        c.Scale(open, open, Cx, Cy);
        Glass(c, box, 40, 1, .6f);
        Text(c, "XCU", box.Left + 60, box.Top + 80, 40, Gold2, align: SKTextAlign.Left);
        Text(c, "$ " + typed, box.Left + 60, box.Top + 210, 68, Cream, align: SKTextAlign.Left);
        if ((int)(t * 3) % 2 == 0 || run < 0)
            Fill(c, SKRect.Create(box.Left + 68 + Measure("$ " + typed, 68), box.Top + 152, 10, 72), 3, Gold2);
        if (run > .2f) Text(c, "✓  Panel material: Crystal", box.Left + 60, box.Top + 320, 46, Gold2.WithAlpha((byte)(255 * Seg(run, .2f, .5f))), bold: false, align: SKTextAlign.Left);
        c.Restore();
        Burst(c, Cx, Cy, run, 1000, Gold2);
    }

    private void SliderDrag(SKCanvas c, float t)
    {
        var value = Lerp(.18f, .86f, InOut(Seg(t, 1.0f, 3.0f)));
        Glow(c, Cx, Cy, 500 + 700 * value, Gold2.WithAlpha((byte)(40 + 120 * value)));
        var card = SKRect.Create(Cx - 560, Cy - 250, 1120, 500);
        var open = Math.Max(.01f, Hit(t, .1f, 11, .68f));
        c.Save();
        c.Scale(open, open, Cx, Cy);
        Shadow(c, card, 80, .6f, 50);
        Fill(c, card, 44, Hex("#16141B"));
        Text(c, "Brightness", card.Left + 70, card.Top + 120, 60, Cream, align: SKTextAlign.Left);
        Text(c, $"{value * 100:0}%", card.Right - 70, card.Top + 120, 60, Gold2, align: SKTextAlign.Right);
        var track = SKRect.Create(card.Left + 70, card.Top + 260, card.Width - 140, 90);
        Fill(c, track, 45, Cream.WithAlpha(35));
        Fill(c, SKRect.Create(track.Left, track.Top, Math.Max(90, track.Width * value), 90), 45, Gold2);
        var knob = new SKPoint(track.Left + Math.Max(90, track.Width * value) - 45, track.MidY);
        Disc(c, knob.X, knob.Y, 36, Cream);
        c.Restore();
        if (t < 1.0f) Pointer(c, t, .3f, .95f, new SKPoint(1700, 1000), new SKPoint(card.Left + 230, card.Top + 305), 1.0f, 90);
        else Disc(c, knob.X, knob.Y, 60, Cream.WithAlpha(90));
    }

    // ----- modes -----

    private void ModeDial(SKCanvas c, float t)
    {
        var step = Math.Max(0, t - .4f) / 1.5f;
        var whole = Math.Min(2, MathF.Floor(step));
        var at = whole + (whole < 2 ? InOut(Seg(step - whole, .6f, 1)) : 0);
        var index = Math.Min(2, (int)MathF.Round(at));
        var colour = Hex(ModeWords[index].Colour);
        Glow(c, 560, Cy, 1000, colour.WithAlpha(150));
        Ring(c, 560, Cy, 390, 8, Cream.WithAlpha(90));
        for (var i = 0; i < 48; i++)
        {
            var a = i * MathF.Tau / 48 - at * MathF.Tau / 3;
            Disc(c, 560 + MathF.Cos(a) * 440, Cy + MathF.Sin(a) * 440, i % 4 == 0 ? 8 : 4, Cream.WithAlpha(120));
        }
        for (var i = 0; i < 3; i++)
        {
            var a = (i - at) * MathF.Tau / 3;
            float x = 560 + MathF.Cos(a) * 390, y = Cy + MathF.Sin(a) * 390;
            Disc(c, x, y, i == index ? 125 : 90, Hex(ModeWords[i].Colour));
            var s = i == index ? 130f : 90;
            Tinted(c, ModeWords[i].Key, SKRect.Create(x - s / 2, y - s / 2, s, s), i == 0 ? Ink : Cream);
        }
        Text(c, ModeWords[index].Word, 1200, Cy + 60, 220, colour, align: SKTextAlign.Left);
        Text(c, "mode", 1210, Cy + 170, 80, Cream, bold: false, align: SKTextAlign.Left);
    }

    private void FlapModes(SKCanvas c, float t)
    {
        const string letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var index = Math.Min(2, (int)(t / 1.6f));
        var u = t - index * 1.6f;
        var word = ModeWords[index].Word;
        var colour = Hex(ModeWords[index].Colour);
        Glow(c, Cx, Cy, 1100, colour.WithAlpha(110));
        Tinted(c, ModeWords[index].Key, SKRect.Create(Cx - 110, 130, 220, 220), colour);
        for (var i = 0; i < word.Length; i++)
        {
            var settle = .25f + i * .14f;
            var shown = u < settle ? letters[((int)(u * 22) + i * 7) % letters.Length].ToString() : word[i].ToString();
            var r = SKRect.Create(Cx - 540 + i * 275, Cy - 80, 255, 360);
            Fill(c, r, 26, Hex("#1A181F"));
            Text(c, shown, r.MidX, r.MidY + 90, 250, u < settle ? Cream.WithAlpha(160) : colour);
            Fill(c, SKRect.Create(r.Left, r.MidY - 3, r.Width, 6), 0, Ink);
        }
        Text(c, "mode", Cx, 970, 80, Cream, bold: false);
    }

    // ----- apps -----

    private static readonly (string Shot, string Name)[] Dealt =
    {
        ("ms1", "Musify"), ("fw1", "Filewave"), ("hd3", "HIDE"), ("xc3", "XCU"), ("st2", "Settings"),
    };

    private void CardDeal(SKCanvas c, float t)
    {
        Glow(c, Cx, Cy, 1100, Deep.WithAlpha(210));
        var shown = 0;
        for (var i = 0; i < Dealt.Length; i++)
        {
            var p = Hit(t, .2f + i * .85f, 10, .72f);
            if (p <= 0) continue;
            shown = i;
            var lean = (i - 2) * 4.5f;
            var r = SKRect.Create(Cx - 590 + (i - 2) * 55, Cy - 330 + (i - 2) * 14, 1180, 737);
            c.Save();
            c.Translate((1 - p) * 1900, (1 - p) * 500);
            c.RotateDegrees(lean + (1 - p) * 40, r.MidX, r.MidY);
            Shadow(c, r, 80, .6f, 40);
            Card(c, AppShot(Dealt[i].Shot), r, 24);
            c.Restore();
        }
        Masked(c, Dealt[shown].Name, Cx, 130, 84, t, .2f + shown * .85f, Cream);
    }

    private void IsoFlight(SKCanvas c, float t)
    {
        c.Save();
        var m = Tilt(Cx, Cy, W, H, 48, 0, -32, 1.15f, 2600);
        c.Concat(in m);
        for (var row = -3; row <= 3; row++)
        for (var col = -3; col <= 3; col++)
        {
            var drift = (col % 2 == 0 ? 1 : -1) * t * 130;
            var y = Cy - 175 + row * 390 + drift % 390;
            var r = SKRect.Create(Cx - 280 + col * 600, y, 560, 350);
            Shadow(c, r, 50, .6f, 40);
            Card(c, AppShot(DrumShots[Math.Abs(row * 5 + col * 3) % DrumShots.Length]), r, 18);
        }
        c.Restore();
        Glow(c, Cx, Cy, 760, Ink.WithAlpha(230));
        Masked(c, "Every app at home", Cx, Cy + 34, 108, t, .9f, Cream);
    }

    // ----- variety -----

    private void IconGalaxy(SKCanvas c, float t)
    {
        string[] icons = { "musify", "filewave", "aurevia", "medialux", "ariasphere", "hide", "arx" };
        Glow(c, Cx, Cy, 800, Deep);
        var items = Enumerable.Range(0, 28).Select(i =>
        {
            var ring = i % 3;
            var a = i * 2.39996f + t * (.9f - ring * .22f);
            var reach = (330 + ring * 250) * Hit(t, i * .03f, 8, .75f);
            return (Index: i, X: MathF.Cos(a) * reach * 1.3f, Y: MathF.Sin(a) * reach * .34f + (ring - 1) * 90, Z: MathF.Sin(a) * reach);
        }).OrderByDescending(v => v.Z).ToArray();
        void Draw(bool behind)
        {
            foreach (var item in items.Where(v => v.Z > 0 == behind))
            {
                var f = 1400 / (1400 + item.Z);
                var s = 120 * f;
                Image(c, Icon(icons[item.Index % icons.Length]), SKRect.Create(Cx + item.X * f - s / 2, Cy + item.Y * f - s / 2, s, s), behind ? .55f : 1);
            }
        }
        Draw(true);
        Mark(c, Cx, Cy, 250 * Math.Max(0, Hit(t, .2f)), 1);
        Draw(false);
    }

    private void FilmStrips(SKCanvas c, float t)
    {
        c.Save();
        c.RotateDegrees(-6, Cx, Cy);
        for (var row = 0; row < 3; row++)
        {
            var direction = row % 2 == 0 ? -1 : 1;
            var offset = (direction * t * 420 % 600 + 600) % 600;
            for (var i = -2; i < 6; i++)
            {
                var r = SKRect.Create(i * 600 + offset - 200, 20 + row * 360, 560, 350 - 10);
                var index = ((i - (int)MathF.Floor(direction * t * 420 / 600) + row * 3) % DrumShots.Length + DrumShots.Length) % DrumShots.Length;
                Card(c, AppShot(DrumShots[index]), r, 18);
            }
        }
        c.Restore();
        var p = Hit(t, 1.4f, 11, .68f);
        var band = SKRect.Create(0, Cy - 110 * p, W, 220 * p);
        Fill(c, band, 0, Gold2);
        if (p > .5f) Text(c, "ONE DESKTOP", Cx, Cy + 55, 150, Ink);
    }

    // ----- endings -----

    private void SweepEnd(SKCanvas c, float t)
    {
        const float size = 190;
        var name = Measure("VOLTRIX", size);
        var left = Cx - (230 + name) / 2;
        var arrive = Out(Seg(t, .1f, 1.0f));
        Glow(c, Cx, Cy, 900, Deep.WithAlpha((byte)(220 * arrive)));
        c.Save();
        c.Scale(Lerp(1.25f, 1, arrive), Lerp(1.25f, 1, arrive), Cx, Cy);
        Mark(c, left + 90, Cy - 15, 200, arrive);
        Text(c, "VOLTRIX", left + 230, Cy + 55, size, Cream.WithAlpha((byte)(255 * arrive)), align: SKTextAlign.Left);
        c.Restore();
        var x = Lerp(100, W - 100, InOut(Seg(t, 1.3f, 2.8f)));
        using (var shader = SKShader.CreateLinearGradient(new SKPoint(x - 190, 0), new SKPoint(x + 190, 200),
                   new[] { Gold2.WithAlpha(0), Gold2.WithAlpha(150), Gold2.WithAlpha(0) }, null, SKShaderTileMode.Clamp))
        using (var light = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Screen })
            if (t is > 1.3f and < 2.8f) c.DrawRect(x - 260, Cy - 190, 520, 380, light);
        Text(c, "your space, your world", Cx, Cy + 230, 56, Gold2.WithAlpha((byte)(255 * Seg(t, 2.4f, 3.0f))), bold: false);
    }

    private void TerminalEnd(SKCanvas c, float t)
    {
        const string command = "vlt start";
        var typed = command[..(int)(command.Length * Seg(t, .3f, 1.4f))];
        var run = t - 1.8f;
        if (run < 0)
        {
            Text(c, "$ " + typed + ((int)(t * 3) % 2 == 0 ? "_" : ""), Cx - 280, Cy + 30, 100, Gold2, align: SKTextAlign.Left);
            return;
        }
        Burst(c, Cx, Cy, run, 1100, Gold2);
        Glow(c, Cx, Cy, 900, Deep);
        Mark(c, Cx, Cy - 110, 280 * Math.Max(0, Hit(run, 0, 12, .62f)), 1);
        Masked(c, "VOLTRIX", Cx, Cy + 220, 160, run, .3f, Cream);
        Text(c, "your space, your world", Cx, Cy + 330, 54, Gold2.WithAlpha((byte)(255 * Seg(run, 1.2f, 1.7f))), bold: false);
    }
}
