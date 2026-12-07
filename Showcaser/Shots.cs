using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

internal sealed partial class Film
{
    private SKColor White(float a = 1) => Hex("#FFFFFF", a);

    private (float, World, Action<SKCanvas, float>)[] Timeline() => new (float, World, Action<SKCanvas, float>)[]
    {
        (2.4f, World.Night, Intro),
        (2.8f, World.Day, SwingIn),
        (2.4f, World.Hex, Roller),
        (3.4f, World.Night, SidebarCloseUp),
        (2.0f, World.Night, WholeDesktop),
        (2.2f, World.Hex, IslandCloseUp),
        (2.2f, World.Day, DockCloseUp),
        (1.7f, World.Night, (c, t) => Marquee(c, t, "CRYSTAL", false)),
        (2.4f, World.Night, CrystalDevice),
        (2.6f, World.Night, Wall),
        (4.2f, World.Night, Modes),
        (3.2f, World.Day, ModeConfig),
        (2.6f, World.Hex, FanMenu),
        (3.0f, World.Day, Dialog),
        (3.6f, World.Day, MusifyScene),
        (3.6f, World.Hex, FilewaveScene),
        (3.8f, World.Night, HideScene),
        (3.8f, World.Hex, XcuScene),
        (3.6f, World.Day, SettingsScene),
        (3.0f, World.Night, Typing),
        (2.0f, World.Hex, Tiles),
        (1.9f, World.Day, Tune),
        (2.2f, World.Day, MorphDemo),
        (1.5f, World.Night, (c, t) => Banner(c, t, "LOCKED", "TIGHT")),
        (1.8f, World.Day, (c, t) => ScreenShot(c, t, "locker", (1.9f, 520, 500), (1.0f, 960, 540))),
        (2.2f, World.Day, PowerCloseUp),
        (3.4f, World.Night, Cylinder),
        (2.8f, World.Hex, Converge),
        (4.4f, World.Night, Outro),
    };



    // A hexagon draws itself, the mark lands inside, the name drops in letter by letter.
    private void Intro(SKCanvas c, float t)
    {
        Zoom(c, 1.2f - .2f * Out(Seg(t, 0, 2.4f)), Cx, Cy);
        var up = InOut(Seg(t, 1.0f, 1.6f));
        var y = Lerp(Cy, 420, up);
        using (var hex = Polygon(Cx, y, Lerp(300, 220, up), 6, -90))
        using (var measure = new SKPathMeasure(hex, true))
        using (var part = new SKPath())
        using (var line = new SKPaint { Color = Hex(_p.Accent), Style = SKPaintStyle.Stroke, StrokeWidth = 12, IsAntialias = true, StrokeCap = SKStrokeCap.Round })
        {
            measure.GetSegment(0, measure.Length * InOut(Seg(t, .1f, .9f)), part, true);
            c.DrawPath(part, line);
        }
        Mark(c, Cx, y, Lerp(280, 210, up) * Spring(t, .45f, .6f, .58f));
        var x = Cx - Measure("Voltrix", 150) / 2;
        for (var i = 0; i < 7; i++)
        {
            var ch = "Voltrix"[i].ToString();
            var q = Spring(t, 1.15f + i * .06f, .5f, .55f);
            Text(c, ch, x, 840 - (1 - q) * 160, 150, White(Clamp(q)), align: SKTextAlign.Left);
            x += Measure(ch, 150);
        }
    }



    private static readonly string[] Networks = { "Home", "Studio 5 GHz", "Workshop", "Guest" };

    private void WifiRows(SKCanvas c, SKRect r, float t, float start, int picked = -1)
    {
        var s = r.Width / 345;
        for (var i = 0; i < Networks.Length; i++)
        {
            var p = Spring(t, start + i * .1f, .5f, .75f);
            if (p <= 0) continue;
            var row = SKRect.Create(r.Left + 24 * s + (1 - p) * 40 * s, r.Top + (112 + i * 70) * s, r.Width - 48 * s, 58 * s);
            Fill(c, row, 14 * s, i == picked ? Hex(_p.Accent, .95f) : White(.12f * Clamp(p)));
            Text(c, Networks[i], row.Left + 20 * s, row.MidY + 7 * s, 19 * s, i == picked ? Hex(_p.Ink) : White(Clamp(p)), align: SKTextAlign.Left);
        }
    }

    private void Meters(SKCanvas c, SKRect r, float t, float start)
    {
        var s = r.Width / 345;
        (string Name, float Value)[] meters = { ("Processor", .38f), ("Graphics", .56f), ("Memory", .47f), ("Storage", .29f) };
        for (var i = 0; i < meters.Length; i++)
        {
            var value = Clamp(meters[i].Value * Spring(t, start + i * .08f, .7f, .6f));
            var y = r.Top + (122 + i * 82) * s;
            Text(c, meters[i].Name, r.Left + 30 * s, y, 18 * s, White(), align: SKTextAlign.Left);
            Text(c, $"{value * 100:0}%", r.Right - 30 * s, y, 18 * s, Hex(_p.Accent), align: SKTextAlign.Right);
            Fill(c, SKRect.Create(r.Left + 30 * s, y + 16 * s, r.Width - 60 * s, 12 * s), 6 * s, White(.18f));
            Fill(c, SKRect.Create(r.Left + 30 * s, y + 16 * s, Math.Max(12, value * (r.Width - 60 * s)), 12 * s), 6 * s, Hex(_p.Accent));
        }
    }

    /// <summary>The desktop as it sits on a screen, shell assembling from <paramref name="start"/>.</summary>
    private SKImage? _desktop;

    private void DesktopScreen(SKCanvas c, float t, float start)
    {
        if (t - start < 3)
        {
            PaintDesktop(c, t, start);
            return;
        }
        if (_desktop is null)
        {
            var info = new SKImageInfo((int)W, (int)H);
            using var surface = (_gpu is null ? null : SKSurface.Create(_gpu, false, info)) ?? SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.Transparent);
            PaintDesktop(surface.Canvas, 8, 0);
            _desktop = surface.Snapshot();
        }
        Image(c, _desktop, new SKRect(0, 0, W, H));
    }

    private void PaintDesktop(SKCanvas c, float t, float start)
    {
        _docked = true;
        DesktopContents(c, t, start);
        _docked = false;
    }

    private void DesktopContents(SKCanvas c, float t, float start)
    {
        var r = new SKRect(0, 0, W, H);
        c.Save();
        using var round = new SKRoundRect(r, 8);
        c.ClipRoundRect(round, antialias: true);
        using (var wall = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(W, H),
                   new[] { Hex(_p.Void), Hex(_p.Mid), Hex(_p.Light), Hex(_p.Deep) }, new[] { 0f, .45f, .68f, 1f }, SKShaderTileMode.Clamp))
        using (var paint = new SKPaint { Shader = wall, IsDither = true })
            c.DrawRect(r, paint);
        if (_tex.Get("wallpaper") is { } picture) Cover(c, picture, r);
        // A touch darker, so text on clear glass stays readable over the bright sky.
        Fill(c, r, 0, Hex("#07060A", .24f));
        // Panels on this desktop refract its wallpaper, not the film's backdrop.
        using var behind = _soft is null ? null : _crystal.Over(_soft, SKMatrix.CreateScale(W / _soft.Width, H / _soft.Height));
        Panel(c, "SidebarShell", Lerp(-100, 0, Spring(t, start, .6f, .8f)), 0, 1, 0, shadow: false);
        Panel(c, "DynamicIslandShell", Cx - Wide("DynamicIslandShell", 1.7f) / 2, Lerp(-110, 0, Spring(t, start + .15f, .55f, .66f)), 1.7f, 16);
        Panel(c, "MiniDock", Cx - Wide("MiniDock", 1.7f) - 14, Lerp(H + 40, H - 66 * 1.7f, Spring(t, start + .3f, .55f, .68f)), 1.7f, 16);
        Panel(c, "FavDock", Cx + 14, Lerp(H + 40, H - 66 * 1.7f, Spring(t, start + .4f, .55f, .68f)), 1.7f, 16);
        // Side panels share one size and margin; the power menu sits centred between them with
        // equal gaps (54 px) and lines up with their bottom edge (795).
        var wifi = Panel(c, "SystemQuickPanel", 100, Lerp(H + 60, 170, Spring(t, start + .55f, .65f, .72f)), 1.25f, 18);
        WifiRows(c, wifi, t, start + .7f, 1);
        var meters = Panel(c, "PerformanceQuickPanel", W - 100 - Wide("PerformanceQuickPanel", 1.25f), Lerp(H + 60, 170, Spring(t, start + .8f, .65f, .72f)), 1.25f, 18);
        Meters(c, meters, t, start + .95f);
        Panel(c, "PowerPanel", Cx - Wide("PowerPanel", 1.35f) / 2, Lerp(H + 60, 544, Spring(t, start + .7f, .65f, .72f)), 1.35f, 18);
        c.Restore();
    }

    private void Device(SKCanvas c, float x, float y, float rx, float ry, float rz, float scale, Action screen)
    {
        c.Save();
        var m = Tilt(x, y, W, H, rx, ry, rz, scale, 2000);
        c.Concat(in m);
        Shadow(c, new SKRect(0, 0, W, H), 150, .6f, 90);
        Fill(c, new SKRect(-34, -34, W + 34, H + 34), 70, Hex("#08080B"));
        screen();
        Rim(c, new SKRect(-34, -34, W + 34, H + 34), 70, .8f, 4);
        c.Restore();
    }


    // The desktop swings in like a door and the camera settles square onto it.
    private void SwingIn(SKCanvas c, float t)
    {
        var p = InOut(Seg(t, 0, 1.9f));
        Device(c, Lerp(1750, Cx, p), Cy, Lerp(6, 0, p), Lerp(-74, 0, p) + 5 * Seg(t, 1.6f, 2.8f), Lerp(-5, 0, p),
            Lerp(.9f, .68f, p) + .06f * InOut(Seg(t, 1.8f, 2.8f)), () => DesktopScreen(c, t, .6f));
    }




    // Split-flap board: the second word flips over, letter by letter.
    private void Roller(SKCanvas c, float t)
    {
        Camera(c, t / 2.4f, (1.15f, 960, 540), (1.0f, 960, 540));
        Text(c, "YOUR", Cx, 330, 120, White(Seg(t, 0, .3f)));
        string[] words = { "DESKTOP", " SPACE ", " WORLD " };
        const float wide = 190, tall = 270;
        for (var i = 0; i < 7; i++)
        {
            var box = SKRect.Create(Cx - 3.5f * (wide + 14) + i * (wide + 14), 430, wide, tall);
            var step = (Seg(t, .55f + i * .05f, .85f + i * .05f)) + Seg(t, 1.35f + i * .05f, 1.65f + i * .05f);
            var index = Math.Min(2, (int)step);
            var flip = step - index;
            var shown = flip < .5f ? index : Math.Min(2, index + 1);
            c.Save();
            c.Translate(box.MidX, box.MidY);
            c.Scale(1, Math.Max(.04f, MathF.Abs(MathF.Cos(flip * MathF.PI))) * Spring(t, i * .05f, .5f, .65f));
            Fill(c, SKRect.Create(-wide / 2, -tall / 2, wide, tall), 22, Hex("#15111B"));
            Text(c, words[shown][i].ToString(), 0, 56, 160, Hex(_p.Accent));
            Fill(c, SKRect.Create(-wide / 2, -3, wide, 6), 0, Hex("#000000", .7f));
            c.Restore();
        }
    }



    // 4: huge close-up, the pointer opens the wireless panel.
    private void SidebarCloseUp(SKCanvas c, float t)
    {
        Camera(c, t / 3.4f, (.98f, 880, 580), (.93f, 920, 590));
        Panel(c, "SidebarShell", 330, 40, 2.4f, 14);
        Hover(c, SKRect.Create(355, 67, 90, 90), 18, Seg(t, .7f, .9f));
        var raw = Seg(t, .85f, 1.85f);
        var open = Compositor.Spring(raw).Value;
        if (raw > 0)
        {
            // Opens out of the sidebar's network icon.
            var shape = Compositor.Morph(SKRect.Create(355, 67, 90, 90), SKRect.Create(520, 90, 690, 1000), raw);
            c.Save();
            c.Translate(shape.Left, shape.Top);
            c.Scale(shape.Width / 690, shape.Height / 1000);
            c.Translate(-520, -90);
            var r = Panel(c, "SystemQuickPanel", 520, 90, 2.0f, 20, Clamp(open * 2));
            var s = r.Width / 345;
            WifiRows(c, r, t, 1.15f, t > 2.35f ? 1 : -1);
            if (t > 2.35f)
                Selection(c, SKRect.Create(r.Left + 24 * s, r.Top + 182 * s, r.Width - 48 * s, 58 * s), Seg(t, 2.4f, 2.6f), "Connected");
            c.Restore();
        }
        Pointer(c, t, .15f, .8f, new SKPoint(1500, 900), new SKPoint(400, 112), .8f, 120);
        if (t > 1.5f) Pointer(c, t, 1.5f, 2.3f, new SKPoint(400, 112), new SKPoint(1040, 522), 2.32f, 120);
    }

    private void WholeDesktop(SKCanvas c, float t)
    {
        var p = Out(Seg(t, 0, 1.7f));
        Device(c, Cx, Cy, Lerp(14, 3, p), Lerp(18, -6, p), 0, Lerp(1.15f, .80f, p), () => DesktopScreen(c, t + 3, 0));
    }

    // 6: the island fills the frame and unfolds a toolbar.
    private void IslandCloseUp(SKCanvas c, float t)
    {
        Camera(c, t / 2f, (1.5f, 780, 470), (1.08f, 960, 540));
        var r = Panel(c, "DynamicIslandShell", Cx - Wide("DynamicIslandShell", 3.8f) / 2, 330, 3.8f * Lerp(.8f, 1, Spring(t, 0, .6f, .6f)), 16);
        Selection(c, r, Seg(t, .45f, .65f), "390 × 50");
        var unfold = Seg(t, .8f, 1.7f);
        var bar = Compositor.Spring(unfold).Value;
        if (unfold > 0)
        {
            string[] tools = { "Expand", "Music", "Alerts", "Capture" };
            // The toolbar morphs down out of the island.
            var body = Compositor.Morph(SKRect.Create(Cx - 70, 400, 140, 80), SKRect.Create(Cx - 440, 640, 880, 130), unfold);
            Glass(c, body, 65, Clamp(bar), .55f);
            for (var i = 0; i < tools.Length; i++)
            {
                var x = body.Left + 120 + i * 213;
                if (i == 2 && t > 1.55f) Fill(c, SKRect.Create(x - 95, body.Top + 14, 190, 102), 51, Hex(_p.Accent));
                Text(c, tools[i], x, body.MidY + 13, 36, i == 2 && t > 1.55f ? Hex(_p.Ink) : White(Clamp(bar)));
            }
        }
        Pointer(c, t, .5f, 1.5f, new SKPoint(1650, 1000), new SKPoint(1112, 752), 1.52f, 120);
    }

    private void DockCloseUp(SKCanvas c, float t)
    {
        Camera(c, t / 2f, (1.08f, 900, 540), (1.0f, 980, 540));
        c.Save();
        var m = Tilt(Cx, 480, 312, 66, 18, -12 + t * 8, -4, 4.6f * Lerp(.85f, 1, Spring(t, 0, .6f, .65f)));
        c.Concat(in m);
        var glass = _crystal.Under(m);
        var musify = m.MapPoint(252, 33);
        Panel(c, "MiniDock", 0, 0, 1, 14);
        Hover(c, SKRect.Create(222, 5, 60, 56), 8, Seg(t, .8f, 1f));
        glass.Dispose();
        c.Restore();
        Panel(c, "FavDock", Cx - 380 + (1 - Spring(t, .35f, .6f, .7f)) * 900, 740, 3.2f, 14);
        Pointer(c, t, .3f, .9f, new SKPoint(1750, 900), musify, .9f, 110);
    }



    // Each letter rides in on its own pane of crystal.
    private void Marquee(SKCanvas c, float t, string word, bool bright)
    {
        Camera(c, t / 1.7f, (1.2f, 800, 540), (1.02f, 960, 540));
        const float wide = 210, gap = 22;
        var left = Cx - (word.Length * (wide + gap) - gap) / 2;
        for (var i = 0; i < word.Length; i++)
        {
            var p = Spring(t, i * .06f, .55f, .6f);
            var wave = MathF.Sin(t * 5 - i * .7f) * 18;
            var r = SKRect.Create(left + i * (wide + gap), 360 + wave + (1 - p) * (i % 2 == 0 ? 800 : -800), wide, 360);
            Glass(c, r, 40, 1, .2f);
            Text(c, word[i].ToString(), r.MidX, r.MidY + 68, 190, bright ? Hex(_p.Ink) : White());
        }
    }



    private void CrystalDevice(SKCanvas c, float t)
    {
        var p = Out(Seg(t, 0, 2.2f));
        Device(c, Cx - 60, Cy + 30, Lerp(34, 16, p), Lerp(-30, -14, p), Lerp(-8, -3, p), Lerp(.62f, .78f, p), () =>
        {
            DesktopScreen(c, t + 3, 0);
            var x = Lerp(200, 1420, InOut(Seg(t, .2f, 2.0f)));
            var lens = SKRect.Create(x, 300, 440, 440);
            Shadow(c, lens, 70, .6f, 30);
            c.Save();
            using (var circle = new SKRoundRect(lens, 220))
                c.ClipRoundRect(circle, antialias: true);
            c.Translate(lens.MidX, lens.MidY);
            c.Scale(1.45f);
            c.Translate(-lens.MidX, -lens.MidY);
            DesktopScreen(c, t + 3, 0);
            c.Restore();
            Rim(c, lens, 220, 1, 9);
            Streak(c, lens.MidX - 60, lens.MidY - 90, 130, 36, -35, White(.6f));
            var grip = new SKPoint(lens.MidX, lens.MidY);
            Pointer(c, t, .2f, .21f, grip, grip, 2.05f);
        });
    }



    // The desktop's surfaces orbiting the headline on a ring.
    private void Wall(SKCanvas c, float t)
    {
        string[] keys = { "locker", "PowerPanel", "manager", "MiniDock", "DynamicIslandShell", "FavDock" };
        var turn = Lerp(-1.2f, 1.7f, InOut(Seg(t, 0, 2.6f)));
        var grow = Out(Seg(t, 0, .8f));
        var order = Enumerable.Range(0, keys.Length)
            .Select(i => (Key: keys[i], Angle: i * MathF.Tau / keys.Length + turn))
            .OrderBy(item => MathF.Cos(item.Angle)).ToList();
        void Item((string Key, float Angle) item)
        {
            if (_tex.Get(item.Key) is not { } image) return;
            var depth = (MathF.Cos(item.Angle) + 1) / 2;
            var fit = Math.Min(760f / image.Width, 460f / image.Height) * (.62f + .48f * depth) * grow;
            float width = image.Width * fit, height = image.Height * fit;
            var x = Cx + MathF.Sin(item.Angle) * 820 * grow;
            var r = SKRect.Create(x - width / 2, Cy + (depth - .5f) * 520 - height / 2, width, height);
            Shadow(c, r, 40, .5f, 24);
            if (EdgeCorners(item.Key) is not null)
            {
                var round = 18 * height / (image.Height / (float)Textures.PartScale);
                Material(c, r, 1, round);
                Image(c, image, r, .6f + .4f * depth);
                return;
            }
            Material(c, r, 1, 18);
            c.Save();
            using (var corners = new SKRoundRect(r, 18)) c.ClipRoundRect(corners, antialias: true);
            Image(c, image, r, .6f + .4f * depth);
            c.Restore();
            Rim(c, r, 18, depth * .7f, 2);
        }
        foreach (var item in order.Where(i => MathF.Cos(i.Angle) <= 0)) Item(item);
        Words(c, "All Of It Yours", Cx, Cy + 30, 100, t, .25f, White());
        foreach (var item in order.Where(i => MathF.Cos(i.Angle) > 0)) Item(item);
    }


    // Mode switching, through the compositor's black hole.
    private void Modes(SKCanvas c, float t)
    {
        const float first = .9f, every = 1.95f, swallow = 1.75f;
        var from = t < first ? -1 : Math.Min(1, (int)((t - first) / every));
        var p = from < 0 ? 0 : Clamp((t - first - from * every) / swallow);
        if (from < 0)
        {
            ModeFace(c, 0, t);
            Pointer(c, t, .2f, .8f, new SKPoint(1700, 1000), new SKPoint(Cx, Cy - 200), .82f, 110);
            return;
        }
        ModeFace(c, from + 1, t);
        if (p >= 1) return;
        var full = Full();
        full.Canvas.Clear(Hex(_p.Void));
        ModeFace(full.Canvas, from, t);
        full.Canvas.Flush();
        using var old = full.Snapshot();
        Storm.BlackHole(c, old, new SKPoint(Cx, Cy), p, t, Hex(ModeColours[from + 1]));
    }

    private static readonly string[] ModeKeys = { "mode-code", "mode-work", "mode-play" };

    private void ModeIcon(SKCanvas c, int mode, float x, float y, float size, SKColor colour)
    {
        if (_tex.Get(ModeKeys[mode]) is not { } icon) return;
        using var tint = SKColorFilter.CreateBlendMode(colour, SKBlendMode.SrcIn);
        using var paint = new SKPaint { ColorFilter = tint, IsAntialias = true };
        c.DrawImage(icon, SKRect.Create(x - size / 2, y - size / 2, size, size), Fx.Smooth, paint);
    }

    // Right-click a mode: the shell's own Configure panel, picking an icon then a colour.
    private void ModeConfig(SKCanvas c, float t)
    {
        Camera(c, t / 3f, (1.06f, 900, 540), (1.0f, 960, 540));
        const float scale = 1.7f;
        var height = (_tex.Get("ModeConfig")?.Height ?? 0) / (float)Textures.PartScale * scale;
        var r = Panel(c, "ModeConfig", 960, Cy - height / 2 + (1 - Spring(t, 0, .55f, .7f)) * 900, scale, 18);
        var picked = t < 1.35f ? 0 : 2;
        var colour = Hex(t < 2.35f ? ModeColours[0] : "#EF4444");
        var swell = 1 + .12f * (Spring(t, 1.35f, .35f, .45f) - Seg(t, 1.35f, 1.75f));
        Glow(c, 520, Cy - 40, 520, colour.WithAlpha(120));
        ModeIcon(c, picked, 520, Cy - 40, 360 * swell * Spring(t, .1f, .5f, .65f), colour);
        Text(c, "Programming", 520, Cy + 250, 70, White());
        SKPoint At(float x, float y) => new(r.Left + x * scale, r.Top + y * scale);
        var gamepad = At(128, 172);
        var red = At(108, 287);
        var name = At(37, 106);
        Text(c, "Programming", name.X, name.Y, 14 * scale, White(), align: SKTextAlign.Left);
        var chosen = t < 1.35f ? At(44, 172) : gamepad;
        using (var outline = new SKPaint { Color = Hex(_p.Accent), Style = SKPaintStyle.Stroke, StrokeWidth = 2 * scale, IsAntialias = true })
            c.DrawRoundRect(SKRect.Create(chosen.X - 17 * scale, chosen.Y - 17 * scale, 34 * scale, 34 * scale), 3 * scale, 3 * scale, outline);
        if (t >= 2.35f)
        {
            using var ring = new SKPaint { Color = White(), Style = SKPaintStyle.Stroke, StrokeWidth = 3 * scale, IsAntialias = true };
            c.DrawCircle(red, 14 * scale, ring);
        }
        if (t < 1.8f) Pointer(c, t, .45f, 1.2f, new SKPoint(1750, 980), gamepad, 1.3f, 80);
        else Pointer(c, t, 1.8f, 2.25f, gamepad, red, 2.3f, 80);
    }

    private static readonly string[] ModeColours = { "#FFC61A", "#2F7BFF", "#FF3D55" };

    private void ModeFace(SKCanvas c, int mode, float t)
    {
        var colour = Hex(ModeColours[mode]);
        var screen = new SKRect(-200, -200, W + 200, H + 200);
        Fill(c, screen, 0, Hex("#07050B"));
        Glow(c, Cx, Cy, 1150, colour.WithAlpha(200));
        ModeIcon(c, mode, Cx, Cy - 200, 440, White());
        Text(c, new[] { "CODE", "WORK", "PLAY" }[mode], Cx, 730, 150, White());
        Hollow(c, "MODE", Cx, 860, 110, White(.75f));
    }






    // Dock magnification: icons swell as the touch point sweeps along.
    private void FanMenu(SKCanvas c, float t)
    {
        string[] names = { "Filewave", "Aurevia", "Musify", "Medialux", "Ariasphere", "HIDE" };
        string[] files = { "filewave", "aurevia", "musify", "medialux", "ariasphere", "hide" };
        var finger = Lerp(150, 1220, InOut(Seg(t, .4f, 2.0f)));
        var sizes = new float[names.Length];
        for (var i = 0; i < names.Length; i++)
        {
            var d = (310 + i * 260 - finger) / 260f;
            sizes[i] = (170 + 150 * MathF.Exp(-d * d)) * Spring(t, i * .07f, .5f, .62f);
        }
        Camera(c, t / 2.6f, (1.25f, 760, 560), (1.05f, 1080, 540));
        var total = sizes.Sum() + 40 * (names.Length - 1);
        var x = Cx - total / 2;
        Glass(c, new SKRect(x - 50, 590, x + total + 50, 830), 70, 1, .45f);
        for (var i = 0; i < names.Length; i++)
        {
            var box = SKRect.Create(x, 790 - sizes[i], sizes[i], sizes[i]);
            if (Icon(files[i]) is { } icon) Image(c, icon, box);
            var near = Clamp((sizes[i] - 250) / 60);
            Text(c, names[i], box.MidX, box.Top - 40, 52, Hex(_p.Accent, near));
            x += sizes[i] + 40;
        }
        Pointer(c, t, .15f, .4f, new SKPoint(100, 1050), new SKPoint(finger, 720), 2.05f, 110);
    }

    private SKSurface? _window;

    // A window launching out of its dock icon and being drawn back in, exactly as the compositor does it.
    private void Dialog(SKCanvas c, float t)
    {
        var window = new SKRect(400, 130, 1520, 850);
        var icon = SKRect.Create(Cx - 70, 905, 140, 140);
        var hole = new SKPoint(icon.MidX, icon.MidY);

        var info = new SKImageInfo((int)window.Width, (int)window.Height);
        _window ??= (_gpu is null ? null : SKSurface.Create(_gpu, false, info)) ?? SKSurface.Create(info);
        var w = _window.Canvas;
        w.Clear(SKColors.Transparent);
        var r = SKRect.Create(0, 0, window.Width, window.Height);
        using (_crystal.Under(SKMatrix.CreateTranslation(window.Left, window.Top)))
            Material(w, r, 1, 50);
        Fill(w, r, 50, Hex("#121118", .34f));
        Rim(w, SKRect.Inflate(r, -3, -3), 48, .9f, 4);
        Text(w, "Now Playing", 70, 110, 44, White(.6f), align: SKTextAlign.Left);
        var art = SKRect.Create(70, 170, 300, 300);
        Image(w, _musify, art);
        Text(w, "Musify", art.Right + 60, art.Top + 130, 80, White(), align: SKTextAlign.Left);
        Text(w, "Your library, your sound", art.Right + 60, art.Top + 200, 36, White(.65f), bold: false, align: SKTextAlign.Left);
        var play = SKRect.Create(70, r.Bottom - 160, r.Width - 140, 100);
        Fill(w, play, 50, Hex(_p.Accent));
        Text(w, t > 2.45f ? "Playing" : "Play", play.MidX, play.MidY + 18, 50, Hex(_p.Ink));
        _window.Canvas.Flush();
        using var picture = _window.Snapshot();

        // 1 = swallowed by the icon. Opens over the first second, returns near the end.
        var closing = Seg(t, 3.0f, 3.55f);
        var swallowed = Math.Max(1 - Compositor.Spring(Seg(t, .8f, 1.75f)).Value, closing);
        Glass(c, SKRect.Create(Cx - 120, 885, 240, 180), 50, 1, .4f);
        if (swallowed < .999f)
        {
            Glow(c, hole.X, hole.Y, 240, Hex(_p.Accent, .8f * MathF.Sin(MathF.PI * Clamp(swallowed))));
            Compositor.Funnel(c, picture, window, hole, Clamp(swallowed));
        }
        Image(c, _musify, icon);
        if (t < 1.8f) Pointer(c, t, .3f, .75f, new SKPoint(1500, 1000), hole, .78f, 100);
        else Pointer(c, t, 1.8f, 2.35f, hole, new SKPoint(Cx + 120, window.Bottom - 110), 2.4f, 100);
    }


    // 15: a real command typed into a huge glass prompt.
    private void Typing(SKCanvas c, float t)
    {
        const string command = "vlt set blur-style crystal";
        var typed = command[..(int)(command.Length * Seg(t, .5f, 2.4f))];
        Camera(c, InOut(Seg(t, .3f, 1.2f)), (.92f, 960, 540), (1.22f, 920, 530));
        var open = Spring(t, 0, .55f, .7f);
        var r = SKRect.Create(Cx - Lerp(80, 640, open), Cy - Lerp(80, 190, open), Lerp(160, 1280, open), Lerp(160, 380, open));
        Glass(c, r, Lerp(80, 56, Clamp(open)), 1, .62f);
        var a = Seg(t, .25f, .5f);
        Text(c, "$ " + typed, r.Left + 66, r.Top + 130, 62, White(a), align: SKTextAlign.Left);
        if ((int)(t * 3) % 2 == 0 || t < 2.4f)
            Fill(c, SKRect.Create(r.Left + 74 + Measure("$ " + typed, 62), r.Top + 76, 7, 68), 3, Hex(_p.Accent, a));
        foreach (var (label, x) in new[] { ("Terminal", 66f), ("Crystal", 360f) })
        {
            var chip = SKRect.Create(r.Left + x, r.Bottom - 120, 260, 74);
            Fill(c, chip, 37, White(.10f * a));
            Text(c, label, chip.MidX, chip.MidY + 12, 34, White(.7f * a));
        }
        var send = SKRect.Create(r.Right - 150, r.Bottom - 140, 100, 100);
        Fill(c, send, 50, Hex(_p.Accent, a));
        Text(c, "↑", send.MidX, send.MidY + 22, 62, Hex(_p.Ink, a));
        Pointer(c, t, 2.3f, 2.8f, new SKPoint(1600, 1000), new SKPoint(send.MidX, send.MidY), 2.82f);
    }



    // The command ripples outwards and the panel surfaces from the middle of the rings.
    private void Tiles(SKCanvas c, float t)
    {
        for (var i = 0; i < 5; i++)
        {
            var k = Seg(t, i * .16f, 1.1f + i * .16f);
            if (k is <= 0 or >= 1) continue;
            using var ring = Polygon(Cx, Cy, 60 + Out(k) * 1250, 8, 22.5f + k * 30);
            using var paint = new SKPaint { Color = Hex(_p.Accent, 1 - k), Style = SKPaintStyle.Stroke, StrokeWidth = 40 * (1 - k) + 2, IsAntialias = true };
            c.DrawPath(ring, paint);
        }
        var reveal = Spring(t, .45f, .65f, .66f);
        if (reveal > 0)
            Meters(c, Panel(c, "PerformanceQuickPanel", Cx - 345 * 1.8f * reveal / 2, Cy - 500 * 1.8f * reveal / 2, 1.8f * reveal, 20), t, .65f);
    }




    // The two words slam shut like a bolt, with a padlock snapping closed between them.
    private void Banner(SKCanvas c, float t, string solid, string hollow)
    {
        var p = Spring(t, 0, .45f, .62f);
        Camera(c, t / 1.5f, (1.0f, 960, 540), (1.14f, 960, 540));
        Text(c, solid, Cx, 360 - (1 - p) * 600, 190, White());
        Hollow(c, hollow, Cx, 900 + (1 - p) * 600, 190, Hex(_p.Accent));
        var shut = Spring(t, .35f, .4f, .5f);
        using var shackle = new SKPaint { Color = Hex(_p.Accent), Style = SKPaintStyle.Stroke, StrokeWidth = 24, IsAntialias = true, StrokeCap = SKStrokeCap.Round };
        var lift = (1 - shut) * 60;
        using var arc = new SKPath();
        arc.MoveTo(Cx - 55, 530 - lift);
        arc.ArcTo(new SKRect(Cx - 55, 440 - lift, Cx + 55, 550 - lift), 180, 180, false);
        arc.LineTo(Cx + 55, 530 - lift);
        c.DrawPath(arc, shackle);
        Fill(c, new SKRect(Cx - 90, 520, Cx + 90, 660), 28, Hex(_p.Accent));
        Fill(c, new SKRect(Cx - 11, 560, Cx + 11, 620), 11, Hex(_p.Ink));
    }



    private void Tune(SKCanvas c, float t)
    {
        Camera(c, t / 1.5f, (1.04f, 920, 550), (.97f, 990, 550));
        var volume = Panel(c, "HardwarePopup", 620, 120 + (1 - Spring(t, 0, .55f, .7f)) * 900, 2.2f, 24);
        var light = Panel(c, "BrightnessPopup", 1120, 150 + (1 - Spring(t, .1f, .55f, .7f)) * 900, 2.2f, 24);
        var loud = Lerp(.25f, .82f, InOut(Seg(t, .35f, 1.2f)));
        var bright = Lerp(.8f, .45f, InOut(Seg(t, .55f, 1.35f)));
        // labelY is where each popup puts its percentage, in its own units.
        foreach (var (r, level, labelY) in new[] { (volume, loud, 308f), (light, bright, 316f) })
        {
            // The shell's segmented bar: short dashes, lit up to the level, capped by a wider handle.
            const int Dashes = 33;
            var track = new SKRect(r.MidX - 20, r.Top + 198, r.MidX + 20, r.Top + (labelY - 22) * 2.2f);
            var step = track.Height / Dashes;
            var top = track.Bottom - track.Height * level;
            for (var i = 0; i < Dashes; i++)
            {
                var y = track.Bottom - (i + 1) * step;
                Fill(c, SKRect.Create(r.MidX - 20, y + step * .28f, 40, step * .44f), 2,
                    i < level * Dashes ? Hex(_p.Accent) : White(.14f));
            }
            Fill(c, SKRect.Create(r.MidX - 40, top - 5, 80, 10), 3, Hex(_p.Accent));
            Text(c, $"{MathF.Round(level * 100)}%", r.MidX, r.Top + (labelY + 4.5f) * 2.2f, 28, Hex(_p.Accent));
        }
    }




    // 21: one glass body running through shapes.
    // One pane of glass reshaping through the real shell: dock, island, power menu, lock screen.
    private void MorphDemo(SKCanvas c, float t)
    {
        (string Key, float W, float H, float R)[] shapes =
        {
            ("MiniDock", 1090, 231, 49), ("DynamicIslandShell", 1250, 160, 80),
            ("PowerPanel", 1166, 391, 48), ("locker", 1280, 720, 40),
        };
        var at = Math.Clamp((t - .35f) / .55f, 0, shapes.Length - 1);
        var i = Math.Min((int)at, shapes.Length - 2);
        var raw = Clamp((at - i) / .8f);
        var (a, b) = (shapes[i], shapes[i + 1]);
        var r = Compositor.Morph(SKRect.Create(Cx - a.W / 2, Cy - a.H / 2, a.W, a.H),
            SKRect.Create(Cx - b.W / 2, Cy - b.H / 2, b.W, b.H), raw);
        (float Top, float Bottom) Corners(string key, float width)
        {
            var radius = EdgeCorners(key) is null ? 40 : 18 * width / (_tex.Get(key)!.Width / (float)Textures.PartScale);
            return (radius, radius);
        }

        var (ta, ba) = Corners(a.Key, a.W);
        var (tb, bb) = Corners(b.Key, b.W);
        var top = Lerp(ta, tb, raw);
        var bottom = Lerp(ba, bb, raw);
        Shadow(c, r, 60, .5f, 30);
        using var pane = Shaped(r, top, bottom);
        c.Save();
        c.ClipRoundRect(pane, antialias: true);
        Material(c, r, 1, top);
        var mix = InOut(Seg(raw, .05f, .6f));
        if (mix < 1 && _tex.Get(a.Key) is { } from) Image(c, from, r, 1 - mix);
        if (mix > 0 && _tex.Get(b.Key) is { } to) Image(c, to, r, mix);
        c.Restore();
        Selection(c, r, Seg(t, .2f, .3f), $"{(int)r.Width} × {(int)r.Height}");
    }

    private void ScreenShot(SKCanvas c, float t, string key, (float, float, float) from, (float, float, float) to)
    {
        Camera(c, t / 1.4f, from, to);
        var r = new SKRect(120, 68, W - 120, H - 68);
        Shadow(c, r, 90, .5f, 40);
        Fill(c, r, 40, Hex("#100E14"));
        c.Save();
        using (var corners = new SKRoundRect(r, 40)) c.ClipRoundRect(corners, antialias: true);
        Cover(c, _tex.Get(key), r);
        c.Restore();
        Rim(c, r, 40, .8f, 3);
    }




    // 25: extreme close-up on the power menu, then the camera lets go.
    private void PowerCloseUp(SKCanvas c, float t)
    {
        var pull = InOut(Seg(t, 1.0f, 1.8f));
        Zoom(c, Lerp(2.1f, .95f, pull) + .12f * Seg(t, 0, 1), Lerp(660 + t * 220, 960, pull), Lerp(520, 540, pull));
        c.Save();
        var m = Tilt(Cx, Cy, 555, 186, 10, Lerp(-16, 8, Seg(t, 0, 2)), 0, 2.4f);
        c.Concat(in m);
        var glass = _crystal.Under(m);
        var lockButton = m.MapPoint(86, 136);
        Panel(c, "PowerPanel", 0, 0, 1, 18);
        Hover(c, SKRect.Create(21, 86, 94, 87), 8, Seg(t, .75f, .95f));
        glass.Dispose();
        c.Restore();
        Pointer(c, t, .1f, .8f, new SKPoint(1300, 900), lockButton, .85f);
    }


    // Three streams of features running past each other.
    private void Cylinder(SKCanvas c, float t)
    {
        string[][] rows =
        {
            new[] { "Wayland Compositor", "Liquid Crystal", "Realtime Blur", "Dynamic Island", "Notiland" },
            new[] { "Mode System", "Filewave", "Musify", "Aurevia Browser", "Medialux" },
            new[] { "Ariasphere Audio", "RAVEN Android Runtime", "HIDE Editor", "Recovery", "XCU Terminal" },
        };
        c.Save();
        var m = Tilt(Cx, Cy, W, H, 0, 0, -7, Lerp(1.3f, 1.0f, InOut(Seg(t, 0, 3.4f))));
        c.Concat(in m);
        var glass = _crystal.Under(m);
        for (var row = 0; row < rows.Length; row++)
        {
            var direction = row == 1 ? 1 : -1;
            var x = (row == 1 ? -2200f : 300f) + direction * t * 620;
            for (var i = 0; i < rows[row].Length * 2; i++)
            {
                var text = rows[row][i % rows[row].Length];
                var width = Measure(text, 68) + 110;
                var box = SKRect.Create(x, 250 + row * 220, width, 150);
                var centred = Clamp(1 - Math.Abs(box.MidX - Cx) / 500);
                if (box.Right > -200 && box.Left < W + 200)
                {
                    Material(c, box, 1, 75);
                    Fill(c, box, 75, row == 1 ? Hex(_p.Accent, .25f + .75f * centred) : White(.08f + .1f * centred));
                    Text(c, text, box.MidX, box.MidY + 24, 68, row == 1 && centred > .45f ? Hex(_p.Ink) : White(.55f + .45f * centred));
                }
                x += width + 34;
            }
        }
        glass.Dispose();
        c.Restore();
    }





    // A deck of surfaces fans out in depth, squares up and becomes the mark.
    private void Converge(SKCanvas c, float t)
    {
        string[] keys = { "locker", "manager", "MiniDock", "FavDock", "PowerPanel" };
        var fan = Spring(t, 0, .8f, .7f) * (1 - InOut(Seg(t, 1.3f, 1.9f)));
        var gone = InOut(Seg(t, 1.8f, 2.2f));
        for (var i = 0; i < keys.Length && gone < 1; i++)
        {
            if (_tex.Get(keys[i]) is not { } image) continue;
            c.Save();
            var k = i - (keys.Length - 1) / 2f;
            var m = Tilt(Cx + k * 300 * fan, Cy + Math.Abs(k) * 40 * fan, 640, 400, 8, -24 * fan, k * 7 * fan, 1 - gone);
            c.Concat(in m);
            var glass = _crystal.Under(m);
            var r = new SKRect(0, 0, 640, 400);
            Shadow(c, r, 50, .55f, 30);
            Material(c, r, 1, 30);
            var fit = Math.Min(600f / image.Width, 360f / image.Height);
            c.Save();
            using (var corners = new SKRoundRect(r, 30)) c.ClipRoundRect(corners, antialias: true);
            Image(c, image, SKRect.Create(320 - image.Width * fit / 2, 200 - image.Height * fit / 2, image.Width * fit, image.Height * fit));
            glass.Dispose();
            c.Restore();
            Rim(c, r, 30, .8f, 3);
            c.Restore();
        }
        var born = Spring(t, 1.95f, .55f, .52f);
        Glow(c, Cx, Cy, 560 * Clamp(born), Hex(_p.Accent, .5f));
        Mark(c, Cx, Cy, 340 * born);
    }

    private void Outro(SKCanvas c, float t)
    {
        Zoom(c, 1.15f - .15f * Out(Seg(t, 0, 4.4f)), Cx, Cy);
        var move = InOut(Seg(t, .35f, 1.1f));
        Mark(c, Lerp(Cx, 560, move), Cy, Lerp(340, 300, move));
        var rule = Out(Seg(t, .8f, 1.4f)) * 190;
        Fill(c, new SKRect(776, Cy - rule, 784, Cy + rule), 4, Hex(_p.Accent));
        c.Save();
        c.ClipRect(new SKRect(800, 0, W, H));
        var name = Out(Seg(t, 1.0f, 1.8f));
        Text(c, "VOLTRIX", 840 - (1 - name) * 700, Cy + 20, 170, White(name), align: SKTextAlign.Left);
        var line = Out(Seg(t, 1.6f, 2.4f));
        Text(c, "Your space. Your world.", 846 - (1 - line) * 500, Cy + 120, 52, Hex(_p.Accent, line), bold: false, align: SKTextAlign.Left);
        c.Restore();
    }



    private SKImage? Icon(string name) => _byName.TryGetValue(name, out var image)
        ? image
        : _byName[name] = Fx.Load($"/usr/share/icons/hicolor/256x256/apps/voltrix-{name}.png");

    private readonly Dictionary<string, SKImage?> _byName = new();
}
