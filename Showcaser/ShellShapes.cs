using SkiaSharp;
using static Voltrix.Showcaser.Fx;

namespace Voltrix.Showcaser;

/// <summary>
/// The shell's rounded-theme shapes: docks attach to the bottom edge, the island to the top edge,
/// and the sidebar curves into the screen (Launcher/GlassPanel.cs, MainWindow.ModeSystem.cs).
/// </summary>
internal sealed partial class Film
{
    private const float ShellRadius = 18;
    /// <summary>Set only while painting the desktop: there panels touch a screen edge. Anywhere else they float, rounded all round.</summary>
    private bool _docked;

    private void Hover(SKCanvas c, SKRect r, float radius, float alpha)
    {
        if (alpha > 0) Fill(c, r, radius, Hex("#FFFFFF", .18f * alpha));
    }

    /// <summary>(top, bottom) corner radii in the panel's own units, or null for an ordinary panel.</summary>
    private static (float Top, float Bottom)? EdgeCorners(string key) => key switch
    {
        "DockPanel" or "MiniDock" or "FavDock" => (ShellRadius, 0),
        "DynamicIslandShell" => (0, ShellRadius),
        _ => null,
    };

    private static SKRoundRect Shaped(SKRect r, float top, float bottom)
    {
        var shape = new SKRoundRect();
        shape.SetRectRadii(r, new[] { new SKPoint(top, top), new SKPoint(top, top), new SKPoint(bottom, bottom), new SKPoint(bottom, bottom) });
        return shape;
    }

    // GlassPanel.EffectiveRealtimeTintOpacity in Crystal mode: 20% of the usual 120/255.
    private const float CrystalTint = 24 / 255f;
    /// <summary>Panels on the full desktop are small on screen and sit over bright sky, so they get more tint.</summary>
    private const float DeskTint = 92 / 255f;

    private void Material(SKCanvas c, SKRect r, float alpha, float radius = 0)
    {
        _crystal.Draw(c, r, radius, alpha);
        using var tint = new SKPaint { Color = Hex("#121118", (_docked ? DeskTint : CrystalTint) * alpha), IsAntialias = true };
        c.DrawRoundRect(r, radius, radius, tint);
    }

    /// <summary>
    /// Crystal on an edge-attached shape. The glass is drawn taller than the clip on the attached
    /// side, so only the free edges get the lens and its highlight.
    /// </summary>
    private void Attached(SKCanvas c, SKRect r, float top, float bottom, float alpha)
    {
        var radius = Math.Max(top, bottom);
        var glass = r;
        if (bottom < top) glass.Bottom += 40;
        else if (top < bottom) glass.Top -= 40;
        Material(c, glass, alpha, radius);
    }


    private readonly Dictionary<string, SKImage> _halo = new();

    /// <summary>A feathered 50% shadow behind panel content, so text stays readable on clear glass.</summary>
    private SKImage Halo(string key, SKImage image)
    {
        if (_halo.TryGetValue(key, out var made)) return made;
        using var surface = SKSurface.Create(new SKImageInfo(image.Width, image.Height));
        var blur = 5f * Textures.PartScale;
        using var filter = SKImageFilter.CreateDropShadow(0, Textures.PartScale, blur, blur, new SKColor(0, 0, 0, 128));
        using var paint = new SKPaint { ImageFilter = filter };
        surface.Canvas.Clear(SKColors.Transparent);
        surface.Canvas.DrawImage(image, 0, 0, paint);
        return _halo[key] = surface.Snapshot();
    }

    /// <summary>
    /// The two inverted corners that curve the sidebar into the screen. In Crystal mode the
    /// compositor shapes them as glass; there is no gold edge or arc.
    /// </summary>
    private void SidebarEdge(SKCanvas c, SKRect r, float scale, float alpha)
    {
        var radius = ShellRadius * scale;
        var x = r.Right;
        foreach (var (y, down) in new[] { (r.Top, 1f), (r.Bottom, -1f) })
        {
            // The filled wedge lies outside the sidebar, between the screen edge and a quarter circle.
            using var wedge = new SKPath();
            wedge.MoveTo(x, y);
            wedge.LineTo(x + radius, y);
            wedge.ArcTo(new SKPoint(x, y), new SKPoint(x, y + down * radius), radius);
            wedge.Close();
            c.Save();
            c.ClipPath(wedge, antialias: true);
            Material(c, SKRect.Create(x, down > 0 ? y : y - radius, radius, radius), alpha);
            c.Restore();
        }
    }
}
