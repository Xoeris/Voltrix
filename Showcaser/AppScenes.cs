using static Voltrix.Showcaser.Fx;
using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>
/// One scene per Voltrix app. The pictures are screenshots of the installed apps, taken in a throwaway
/// home (Assets/apps); the film adds the touch point, the clicks and the typing.
/// </summary>
internal sealed partial class Film
{
    private readonly Dictionary<string, SKImage?> _shotsOfApps = new();

    private SKImage? AppShot(string name) => _shotsOfApps.TryGetValue(name, out var image)
        ? image
        : _shotsOfApps[name] = Fx.Load(Path.Combine(Program.RepoRoot, "Showcaser/Assets/apps", name + ".png"));

    /// <summary>A click at (X, Y) in screenshot pixels that brings up the next picture.</summary>
    private readonly record struct Tap(float At, float X, float Y, string Next);

    /// <summary>Text appearing left to right: that strip of a later picture is uncovered over time.</summary>
    private readonly record struct Typed(float From, float To, string Source, SKRect Strip);

    private void AppScene(SKCanvas c, float t, string title, string first, Tap[] taps, Typed[] typed,
        float zoom = 1, float focusX = 640, float focusY = 400)
    {
        const float scale = 1.05f, width = 1280 * scale, height = 800 * scale;
        var push = InOut(Seg(t, .3f, 1.4f));
        Camera(c, t / 4f, (1.04f, 930, 540), (1.0f, 975, 540));
        var window = SKRect.Create(Cx - width / 2, 175 + (1 - Spring(t, 0, .55f, .72f)) * 900, width, height);
        Text(c, title, Cx, 140, 56, White(Seg(t, .1f, .4f)));
        Shadow(c, window, 70, .55f, 34);
        c.Save();
        using (var corners = new SKRoundRect(window, 18)) c.ClipRoundRect(corners, antialias: true);
        // Push in towards where the action is (small text, like a terminal, needs it).
        var s = Lerp(1, zoom, push);
        var pivot = new SKPoint(window.Left + focusX * scale, window.Top + focusY * scale);
        c.Translate(pivot.X, pivot.Y);
        c.Scale(s);
        c.Translate(-pivot.X, -pivot.Y);

        var now = first;
        var since = 0f;
        var before = first;
        foreach (var tap in taps)
            if (t >= tap.At) (before, now, since) = (now, tap.Next, tap.At);
        Image(c, AppShot(before), window);
        Image(c, AppShot(now), window, since > 0 ? Seg(t, since, since + .22f) : 1);
        foreach (var type in typed)
        {
            // The strip belongs to the picture that follows; once that is up there is nothing left to type.
            if (t < type.From || t >= type.To || AppShot(type.Source) is not { } source) continue;
            var done = type.Strip.Left + type.Strip.Width * Seg(t, type.From, type.To - .15f);
            c.Save();
            c.ClipRect(new SKRect(window.Left + type.Strip.Left * scale, window.Top + type.Strip.Top * scale,
                window.Left + done * scale, window.Top + type.Strip.Bottom * scale));
            Image(c, source, window);
            c.Restore();
        }
        c.Restore();
        Rim(c, window, 18, .5f, 2);

        var from = new SKPoint(1800, 1050);
        for (var i = 0; i < taps.Length; i++)
        {
            if (taps[i].X < 0) continue;
            var to = new SKPoint(window.Left + taps[i].X * scale, window.Top + taps[i].Y * scale);
            to = new SKPoint(pivot.X + (to.X - pivot.X) * s, pivot.Y + (to.Y - pivot.Y) * s);
            var start = i == 0 ? .3f : taps[i - 1].At + .25f;
            if (t >= start && (i == taps.Length - 1 || t < taps[i].At + .25f))
                Pointer(c, t, start, taps[i].At - .05f, from, to, taps[i].At, 70);
            from = to;
        }
    }

    private void FilewaveScene(SKCanvas c, float t) => AppScene(c, t, "Filewave", "fw1",
        new[] { new Tap(1.2f, 1008, 172, "fw2"), new Tap(2.4f, 286, 172, "fw3") }, Array.Empty<Typed>(), 1.05f, 0, 0);

    private void MusifyScene(SKCanvas c, float t) => AppScene(c, t, "Musify", "ms1",
        new[] { new Tap(1.2f, 568, 444, "ms2"), new Tap(2.6f, 72, 232, "ms3") }, Array.Empty<Typed>());

    private void HideScene(SKCanvas c, float t) => AppScene(c, t, "HIDE", "hd1",
        new[] { new Tap(1.1f, 113, 117, "hd2"), new Tap(1.8f, -1, -1, "hd2b"), new Tap(3.2f, -1, -1, "hd3") },
        new[] { new Typed(1.9f, 3.2f, "hd3", new SKRect(306, 127, 584, 147)) });

    private void XcuScene(SKCanvas c, float t) => AppScene(c, t, "XCU", "xc1",
        new[] { new Tap(1.4f, -1, -1, "xc2"), new Tap(3.0f, -1, -1, "xc3") },
        new[]
        {
            new Typed(.8f, 1.4f, "xc2", new SKRect(210, 46, 240, 66)),
            new Typed(2.0f, 3.0f, "xc3", new SKRect(210, 84, 330, 103)),
        }, 2.1f, 0, 0);

    private void SettingsScene(SKCanvas c, float t) => AppScene(c, t, "Settings", "st1",
        new[] { new Tap(1.3f, 96, 108, "st2"), new Tap(2.8f, 548, 601, "st2") }, Array.Empty<Typed>());
}
