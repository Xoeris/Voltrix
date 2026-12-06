using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace VoltDsk;

// Paints a blurred crop of the desktop scene across the panel's own bounds.
public sealed class GlassPanel : Decorator
{
    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<GlassPanel, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<GlassPanel, IBrush?>(nameof(Background));

    public static readonly StyledProperty<IBrush?> BorderBrushProperty =
        AvaloniaProperty.Register<GlassPanel, IBrush?>(nameof(BorderBrush));

    /// <summary>Blur level "off": no backdrop, panels are filled with a solid tint instead.</summary>
    public static bool SolidMode { get; set; }

    /// <summary>Real-time blur: the compositor draws the blurred desktop under the panel, so the panel paints only its tint.</summary>
    public static bool RealtimeMode { get; set; }

    /// <summary>Crystal adds a refractive dark rim and fine inner/outer bevels to the backdrop glass.</summary>
    public static bool CrystalMode { get; set; } = true;
    public static bool RoundedTheme { get; set; } = true;
    private bool EffectiveChamfered => Chamfered && !RoundedTheme;
    private const double SidebarCornerR = 18;
    private bool IsSidebarShell => Name == "SidebarShell";

    // Panels that keep their special shape in Rounded theme. EVERYTHING else is a fully rounded 18px panel.
    private static readonly HashSet<string> DockLike = new(StringComparer.OrdinalIgnoreCase)
        { "DockPanel", "MiniDock", "FavDock", "FavDockPanel", "FavDockShell" };

    private CornerRadius EffectiveCornerRadius
    {
        get
        {
            if (!RoundedTheme) return CornerRadius;
            if (IsSidebarShell) return new CornerRadius(0);
            if (ChamferBottomCorners) return new CornerRadius(0, 0, 18, 18);          // Island / Notiland
            if (ChamferTopCorners || (Name is not null && DockLike.Contains(Name)))   // Dock / MiniDock / FavDock
                return new CornerRadius(18, 18, 0, 0);
            return new CornerRadius(18);                                               // every other panel: all 4 corners
        }
    }

    static GlassPanel()
    {
        AffectsRender<GlassPanel>(CornerRadiusProperty, BackgroundProperty, BorderBrushProperty);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Voltrix.Shared.AccentTheme.Changed += OnAccentChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Voltrix.Shared.AccentTheme.Changed -= OnAccentChanged;
    }

    private void OnAccentChanged()
    {
        _goldOutlineBrush = null;
        _goldRightEdgeBrush = null;
        InvalidateVisual();
    }

    public GlassPanel()
    {
        // The captured backdrop is small on purpose; high-quality sampling keeps it smooth when drawn full size.
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    private Bitmap? _wallpaper;
    private Control? _desktop;
    private Matrix? _sampledBackdropTransform;
    private Size _sampledBackdropViewport;
    private Size _sampledBackdropBounds;
    private LinearGradientBrush? _goldOutlineBrush;
    private LinearGradientBrush? _goldRightEdgeBrush;

    public IBrush? Background { get => GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public IBrush? BorderBrush { get => GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    public Thickness BorderThickness { get; set; }
    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }
    public bool Chamfered { get; set; }
    public bool ChamferTopCorners { get; set; }
    public bool ChamferBottomCorners { get; set; }
    public bool GoldGradientBorder { get; set; }
    public bool GoldGradientBorderVerticalMirror { get; set; }
    public bool GoldGradientBorderRightOnly { get; set; }
    public byte BackdropTintOpacity { get; set; } = 120;

    public Bitmap? Wallpaper
    {
        get => _wallpaper;
        set { _wallpaper = value; InvalidateVisual(); }
    }

    public Control? Desktop
    {
        get => _desktop;
        set { _desktop = value; InvalidateVisual(); }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var left = BorderThickness.Left + Padding.Left;
        var right = BorderThickness.Right + Padding.Right;
        var top = BorderThickness.Top + Padding.Top;
        var bottom = BorderThickness.Bottom + Padding.Bottom;
        Child?.Measure(new Size(Math.Max(0, availableSize.Width - left - right),
            Math.Max(0, availableSize.Height - top - bottom)));
        var desired = Child?.DesiredSize ?? default;
        return new Size(desired.Width + left + right, desired.Height + top + bottom);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = BorderThickness.Left + Padding.Left;
        var right = BorderThickness.Right + Padding.Right;
        var top = BorderThickness.Top + Padding.Top;
        var bottom = BorderThickness.Bottom + Padding.Bottom;
        Child?.Arrange(new Rect(left, top, Math.Max(0, finalSize.Width - left - right),
            Math.Max(0, finalSize.Height - top - bottom)));
        Clip = EffectiveChamfered ? CreateChamferGeometry(new Rect(finalSize), 48) : null;
        return finalSize;
    }

    private Size BackdropViewportSize => Desktop is Window window
        ? window.ClientSize : Desktop?.Bounds.Size ?? default;

    public void RefreshBackdropPosition()
    {
        if (!IsEffectivelyVisible || Wallpaper is null || Desktop is null) return;
        var transform = this.TransformToVisual(Desktop);
        if (!Nullable.Equals(_sampledBackdropTransform, transform) ||
            _sampledBackdropViewport != BackdropViewportSize || _sampledBackdropBounds != Bounds.Size)
            InvalidateVisual();
    }

    // Fills stop at the middle of the outline so their anti-aliased edge never sits under the stroke's own
    // anti-aliased outer edge (that blend showed as a thin dark line outside the yellow).
    private double FillInset => (GoldGradientBorder || BorderBrush is not null) && BorderThickness.Top > 0 ? BorderThickness.Top / 2 : 0;

    private RoundedRect FillShape(Rect r) => FillInset > 0
        ? new RoundedRect(r.Deflate(FillInset), InsetCorners(EffectiveCornerRadius, FillInset))
        : new RoundedRect(r, EffectiveCornerRadius);

    private static CornerRadius InsetCorners(CornerRadius r, double d) => new(
        Math.Max(0, r.TopLeft - d), Math.Max(0, r.TopRight - d),
        Math.Max(0, r.BottomRight - d), Math.Max(0, r.BottomLeft - d));

    public override void Render(DrawingContext context)
    {
        if (RealtimeMode && Bounds.Width > 0 && Bounds.Height > 0)
        {
            var area = new Rect(Bounds.Size);
            var tint = new SolidColorBrush(Color.FromArgb(BackdropTintOpacity, 18, 17, 24));
            if (EffectiveChamfered) context.DrawGeometry(tint, null, CreateChamferGeometry(area, 48));
            else context.DrawRectangle(tint, null, FillShape(area));
        }
        if (SolidMode && Bounds.Width > 0 && Bounds.Height > 0)
        {
            var solid = new Rect(Bounds.Size);
            var fill = new SolidColorBrush(Color.FromArgb(0xF0, 24, 23, 32));
            if (EffectiveChamfered) context.DrawGeometry(fill, null, CreateChamferGeometry(solid, 48));
            else context.DrawRectangle(fill, null, FillShape(solid));
        }
        if (!RealtimeMode && Wallpaper is not null && Desktop is not null && Bounds.Width > 0 && Bounds.Height > 0)
        {
            // The compositor backdrop covers the complete output/client area.
            // DesktopRoot can have a top margin or render translation, so it
            // is not the correct coordinate origin for sampling that image.
            var rootSize = BackdropViewportSize;
            var transform = this.TransformToVisual(Desktop);
            if (transform is not null && rootSize.Width > 0 && rootSize.Height > 0)
            {
                var imageSize = Wallpaper.Size;
                // The image is a capture of this output's logical desktop.
                // Map both axes directly instead of aspect-fill cropping it;
                // the latter shifts the backdrop beneath each glass surface.
                var scaleX = imageSize.Width / rootSize.Width;
                var scaleY = imageSize.Height / rootSize.Height;
                // Island and the sliding panels use RenderTransforms. Their
                // visual origin moves with the transform, so use the complete
                // transformed bounds for the source crop as well as its origin.
                var matrix = transform.Value;
                _sampledBackdropTransform = transform;
                _sampledBackdropViewport = rootSize;
                _sampledBackdropBounds = Bounds.Size;
                var corners = new[]
                {
                    matrix.Transform(new Point(0, 0)),
                    matrix.Transform(new Point(Bounds.Width, 0)),
                    matrix.Transform(new Point(0, Bounds.Height)),
                    matrix.Transform(new Point(Bounds.Width, Bounds.Height)),
                };
                var left = corners.Min(point => point.X);
                var top = corners.Min(point => point.Y);
                var right = corners.Max(point => point.X);
                var bottom = corners.Max(point => point.Y);
                var source = new Rect(
                    left * scaleX,
                    top * scaleY,
                    (right - left) * scaleX,
                    (bottom - top) * scaleY);
                var destination = new Rect(Bounds.Size);
                // A sliding panel can sample beyond the output edge. Clip both
                // rectangles proportionally so the visible crop cannot stretch.
                var clippedSource = source.Intersect(new Rect(imageSize));
                void PaintBackdrop()
                {
                    if (source.Width > 0 && source.Height > 0 && clippedSource.Width > 0 && clippedSource.Height > 0)
                    {
                        var clippedDestination = new Rect(
                            (clippedSource.X - source.X) / source.Width * destination.Width,
                            (clippedSource.Y - source.Y) / source.Height * destination.Height,
                            clippedSource.Width / source.Width * destination.Width,
                            clippedSource.Height / source.Height * destination.Height);
                        context.DrawImage(Wallpaper, clippedSource, clippedDestination);
                    }
                    context.FillRectangle(new SolidColorBrush(Color.FromArgb(BackdropTintOpacity, 18, 17, 24)), destination);
                }
                if (EffectiveChamfered)
                {
                    using (context.PushGeometryClip(CreateChamferGeometry(destination, 48)))
                    {
                        PaintBackdrop();
                    }
                }
                else using (context.PushClip(FillShape(destination)))
                {
                    PaintBackdrop();
                }
            }
        }

        var bounds = new Rect(Bounds.Size);
        var outlineBrush = GoldGradientBorder && bounds.Width > 0 && bounds.Height > 0
            ? GetGoldOutlineBrush(bounds, GoldGradientBorderVerticalMirror)
            : BorderBrush;
        if (EffectiveChamfered)
        {
            context.DrawGeometry(Background, null, CreateChamferGeometry(bounds, 48));
            if (outlineBrush is not null && BorderThickness.Top > 0)
                context.DrawGeometry(null, new Pen(outlineBrush, BorderThickness.Top),
                    CreateChamferGeometry(bounds.Deflate(BorderThickness.Top / 2), Math.Max(0, 48 - BorderThickness.Top / 2)));
        }
        else
        {
            context.DrawRectangle(Background, null, FillShape(bounds));
            if (outlineBrush is not null && BorderThickness.Top > 0)
                context.DrawRectangle(null, new Pen(outlineBrush, BorderThickness.Top),
                    // Concentric with the fill: the stroke sits half a width inside, so its radius shrinks by the
                    // same amount; otherwise the dark fill shows outside the yellow at every rounded corner.
                    new RoundedRect(bounds.Deflate(BorderThickness.Top / 2), InsetCorners(EffectiveCornerRadius, BorderThickness.Top / 2)));
            if (GoldGradientBorderRightOnly && BorderThickness.Right > 0 && bounds.Width > 0 && bounds.Height > 0)
            {
                var pen = new Pen(GetGoldRightEdgeBrush(bounds.Height), BorderThickness.Right);
                var x = bounds.Right - BorderThickness.Right / 2;
                // Rounded theme: the inverted-corner arcs own the first/last R+1 px, so the straight
                // line must stop there or it shows through as a straight stub.
                // 1px overlap into the arc (which is vertical at its end) hides any anti-alias seam.
                var inset = RoundedTheme && IsSidebarShell ? SidebarCornerR + BorderThickness.Right / 2 - 1 : 0;
                context.DrawLine(pen, new Point(x, bounds.Top + inset), new Point(x, bounds.Bottom - inset));
            }
        }
        if (CrystalMode && !SolidMode && bounds.Width > 8 && bounds.Height > 8 && !(RoundedTheme && IsSidebarShell))
            DrawCrystalRim(context, bounds);
    }

    private void DrawCrystalRim(DrawingContext context, Rect bounds)
    {
        var outer = CrystalGeometry(bounds.Deflate(0.8), 0.8);
        var inner = CrystalGeometry(bounds.Deflate(2.1), 2.1);
        var glint = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(new Point(0, 0), RelativeUnit.Absolute),
            EndPoint = new RelativePoint(new Point(bounds.Width, bounds.Height), RelativeUnit.Absolute),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(205, 245, 250, 255), 0.0),
                new GradientStop(Color.FromArgb(80, 190, 215, 245), 0.24),
                new GradientStop(Color.FromArgb(18, 225, 235, 255), 0.55),
                new GradientStop(Color.FromArgb(95, 135, 160, 205), 1.0),
            }
        };
        var darkRim = new Pen(new SolidColorBrush(Color.FromArgb(155, 3, 5, 12)), 3.2);
        var bevel = new Pen(glint, 1.15);
        var innerEdge = new Pen(new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), 0.8);
        if (EffectiveChamfered)
        {
            context.DrawGeometry(null, darkRim, outer);
            context.DrawGeometry(null, bevel, outer);
            context.DrawGeometry(null, innerEdge, inner);
        }
        else
        {
            context.DrawRectangle(null, darkRim, new RoundedRect(bounds.Deflate(0.8), ReducedRadius(0.8)));
            context.DrawRectangle(null, bevel, new RoundedRect(bounds.Deflate(0.8), ReducedRadius(0.8)));
            context.DrawRectangle(null, innerEdge, new RoundedRect(bounds.Deflate(2.1), ReducedRadius(2.1)));
        }
    }

    private Geometry CrystalGeometry(Rect bounds, double inset) => CreateChamferGeometry(bounds, Math.Max(0, 48 - inset));

    private CornerRadius ReducedRadius(double inset) => new(
        Math.Max(0, EffectiveCornerRadius.TopLeft - inset), Math.Max(0, EffectiveCornerRadius.TopRight - inset),
        Math.Max(0, EffectiveCornerRadius.BottomRight - inset), Math.Max(0, EffectiveCornerRadius.BottomLeft - inset));

    private Geometry CreateChamferGeometry(Rect bounds, double cut) =>
        ChamferTopCorners ? ChamferGeometry.CreateTopCorners(bounds, cut)
        : ChamferBottomCorners ? ChamferGeometry.CreateBottomCorners(bounds, cut)
        : ChamferGeometry.Create(bounds, cut);

    private LinearGradientBrush GetGoldOutlineBrush(Rect bounds, bool mirrorVertically)
    {
        var a = 1.0 / (2 * bounds.Width);
        var c = 1.0 / (2 * bounds.Height);
        var n = a * a + c * c;
        var end = new Point(a / n, c / n);
        var startPoint = new Point(0, 0);
        if (mirrorVertically)
        {
            startPoint = new Point(0, bounds.Height);
            end = new Point(end.X, bounds.Height - end.Y);
        }

        if (_goldOutlineBrush is not null)
        {
            if (_goldOutlineBrush.StartPoint.Point != startPoint)
                _goldOutlineBrush.StartPoint = new RelativePoint(startPoint, RelativeUnit.Absolute);
            if (_goldOutlineBrush.EndPoint.Point != end)
                _goldOutlineBrush.EndPoint = new RelativePoint(end, RelativeUnit.Absolute);
            return _goldOutlineBrush;
        }

        _goldOutlineBrush = CreateGoldGradient(new RelativePoint(startPoint, RelativeUnit.Absolute), new RelativePoint(end, RelativeUnit.Absolute));
        return _goldOutlineBrush;
    }

    private LinearGradientBrush GetGoldRightEdgeBrush(double height)
    {
        var end = new RelativePoint(new Point(0, height), RelativeUnit.Absolute);
        if (_goldRightEdgeBrush is not null)
        {
            if (_goldRightEdgeBrush.EndPoint.Point != end.Point)
                _goldRightEdgeBrush.EndPoint = end;
            return _goldRightEdgeBrush;
        }

        _goldRightEdgeBrush = CreateGoldGradient(new RelativePoint(0, 0, RelativeUnit.Absolute), end);
        return _goldRightEdgeBrush;
    }

    /// <summary>Colour of the sidebar's gold edge gradient at fraction f (0 = top, 1 = bottom); used by the inverted-corner arcs.</summary>
    public static Color GoldEdgeColor(double f)
    {
        var a = Voltrix.Shared.AccentTheme.Accent;
        (double At, Color C)[] stops =
        {
            (0.0, a), (0.08, Darken(a, 0.88)), (0.45, Color.Parse("#3A3A4A")),
            (0.8, Color.Parse("#1E1E2A")), (1.0, Color.Parse("#1E1E2A")),
        };
        f = Math.Clamp(f, 0, 1);
        for (var i = 1; i < stops.Length; i++)
        {
            if (f > stops[i].At) continue;
            var k = (f - stops[i - 1].At) / (stops[i].At - stops[i - 1].At);
            byte Mix(byte x, byte y) => (byte)(x + (y - x) * k);
            return Color.FromRgb(Mix(stops[i - 1].C.R, stops[i].C.R), Mix(stops[i - 1].C.G, stops[i].C.G), Mix(stops[i - 1].C.B, stops[i].C.B));
        }
        return stops[^1].C;
    }

    private static Color Darken(Color color, double factor) =>
        Color.FromRgb((byte)(color.R * factor), (byte)(color.G * factor), (byte)(color.B * factor));

    private static LinearGradientBrush CreateGoldGradient(RelativePoint start, RelativePoint end) => new()
    {
        StartPoint = start,
        EndPoint = end,
        GradientStops =
        {
            new GradientStop(Voltrix.Shared.AccentTheme.Accent, 0.0),
            new GradientStop(Darken(Voltrix.Shared.AccentTheme.Accent, 0.88), 0.08),
            new GradientStop(Color.Parse("#3A3A4A"), 0.45),
            new GradientStop(Color.Parse("#1E1E2A"), 0.8),
            new GradientStop(Color.Parse("#1E1E2A"), 1.0),
        }
    };
}
