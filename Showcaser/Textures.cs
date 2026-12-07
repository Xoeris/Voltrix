extern alias LauncherAsm;
extern alias LockerAsm;
extern alias ManagerAsm;

using Avalonia;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>Renders the real Voltrix Launcher / Locker / Manager visual trees into Skia images.</summary>
internal sealed class Textures
{
    public readonly Dictionary<string, SKImage> Images = new();
    public SKImage? Get(string key) => Images.GetValueOrDefault(key);

    /// <summary>Panel parts are rendered at this multiple of their logical size so close-ups stay sharp.</summary>
    public const int PartScale = 3;

    public static Textures Load(string dir)
    {
        var t = new Textures();
        foreach (var path in Directory.EnumerateFiles(dir, "*.raw"))
        {
            using var file = new BinaryReader(File.OpenRead(path));
            var info = new SKImageInfo(file.ReadInt32(), file.ReadInt32(), SKColorType.Bgra8888, SKAlphaType.Premul);
            var data = SKData.CreateCopy(file.ReadBytes(info.BytesSize));
            t.Images[Path.GetFileNameWithoutExtension(path)] = SKImage.FromPixels(info, data, info.RowBytes);
        }
        return t;
    }

    private static readonly string[] Parts =
    {
        "SidebarShell", "DynamicIslandShell", "NotificationPanel", "DockPanel", "SystemQuickPanel",
        "PerformanceQuickPanel", "PowerPanel", "DrawerPanel", "AdvancedDrawerPanel", "RecentAppsPanel",
        "HardwarePopup", "BrightnessPopup", "MiniDock", "FavDock",
    };

    public static Textures Capture()
    {
        var t = new Textures();
        Environment.SetEnvironmentVariable("VOLTRIX_SESSION_MANAGER", "1");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        void Mark(string stage) => Console.WriteLine($"time {stage} {watch.ElapsedMilliseconds}");
        t.LoadWallpaper();
        Mark("wallpaper");
        t.TryWindow("locker", () => new LockerAsm::VoltLck.MainWindow(0), null);
        t.TryWindow("manager", () => new ManagerAsm::VoltMgr.MainWindow(0), null);
        Mark("screens");
        // Realtime Crystal: the panels draw only their content, the film supplies the material
        // exactly as the compositor does on the real desktop.
        LauncherAsm::VoltDsk.GlassPanel.RealtimeMode = true;
        LauncherAsm::VoltDsk.GlassPanel.CrystalMode = true;
        LauncherAsm::VoltDsk.GlassPanel.SolidMode = false;
        t.TryWindow("shell", () => new LauncherAsm::VoltDsk.MainWindow(0), (win, root) =>
        {
            // No tray apps run in the sandbox: hide the empty tray frame.
            if (win.FindControl<Control>("SidebarTrayBorder") is { } tray) tray.IsVisible = false;
            foreach (var name in new[] { "HardwarePopup", "BrightnessPopup" })
                if (win.FindControl<Control>(name) is { } popup) Demo(popup, 64);
            foreach (var name in Parts)
                if (win.FindControl<Control>(name) is { } c)
                    t.Try(name, () => t.CapturePart(name, c, root));
            t.Try("ModeConfig", () => t.CaptureModeConfig(win, root));
            // The real Mode-System icons, white so the film can tint them.
            foreach (var (key, asset) in new[] { ("mode-code", "coding"), ("mode-work", "work"), ("mode-play", "gaming") })
                t.Try(key, () => t.CaptureIcon(key, $"Assets/mode-system/xoeris_{asset}.svg"));
        });
        Mark("shell");
        return t;
    }

    private static Bitmap? _screenWallpaper;

    private static Bitmap Decode(string file)
    {
        using var stream = File.OpenRead(file);
        return Bitmap.DecodeToWidth(stream, 1920);
    }

    private void LoadWallpaper()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var path in new[]
        {
            // The run script passes the chosen wallpaper; the sandbox has a different home.
            Environment.GetEnvironmentVariable("SHOWCASER_WALLPAPER") ?? "",
            Path.Combine(home, ".config/voltrix/desktop-static.png"),
            Path.Combine(home, ".config/voltrix/desktop-static.jpg"),
            "/usr/share/voltrix/wallpapers/wallpaper01.png",
        })
        {
            if (!File.Exists(path) || SKImage.FromEncodedData(path) is not { } image) continue;
            Images["wallpaper"] = Fitted(image);
            return;
        }
    }

    /// <summary>Wallpapers can be huge; the film never needs more than 2560 px across.</summary>
    private static SKImage Fitted(SKImage image)
    {
        if (image.Width <= 2560) return image;
        var info = new SKImageInfo(2560, (int)(image.Height * 2560L / image.Width));
        using var bitmap = new SKBitmap(info);
        using var pixels = bitmap.PeekPixels();
        if (!image.ScalePixels(pixels, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))) return image;
        image.Dispose();
        return SKImage.FromBitmap(bitmap);
    }

    private void Try(string label, Action action)
    {
        try { action(); }
        catch (Exception ex) { Console.Error.WriteLine($"showcaser: {label}: {ex.Message}"); }
    }

    private void TryWindow(string key, Func<Window> make, Action<Window, Control>? parts) => Try(key, () =>
    {
        var win = make();
        if (win.Content is not Control root) return;
        win.Content = null;
        var host = new Border { Width = 1920, Height = 1080, Child = root };
        // Window-level resources and styles must follow the detached tree.
        foreach (var kv in win.Resources) host.Resources[kv.Key] = kv.Value;
        foreach (var style in win.Styles.ToList()) { win.Styles.Remove(style); host.Styles.Add(style); }
        // Lock and session screens keep their own darkening layer over this.
        if (Environment.GetEnvironmentVariable("SHOWCASER_WALLPAPER") is { } file && File.Exists(file)
            && root.GetLogicalDescendants().OfType<Image>().FirstOrDefault(i => i.Name == "Wallpaper") is { } slot)
        {
            slot.Source = _screenWallpaper ??= Decode(file);
            slot.IsVisible = true;
            slot.Opacity = 1;
        }
        var stage = new Window { Content = host, Width = 1920, Height = 1080 };
        stage.ApplyStyling();
        host.ApplyStyling();
        Layout(host, new Size(1920, 1080));
        // Full screens at 2x so the camera can push into them.
        Images[key] = Render(host, new Size(1920, 1080), 2);
        parts?.Invoke(win, root);
    });

    /// <summary>Removes the resting tiles behind icon buttons. The film draws the hover shape itself.</summary>
    private static void Bare(Control part)
    {
        foreach (var button in part.GetVisualDescendants().OfType<Button>())
        {
            if (button.Name?.Contains("Mode") == true) continue;
            if (button.Classes.Contains("sidebar-nav-button"))
            {
                // Detached from its window the lower group lands off centre; the real bar centres every icon.
                button.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
                button.Margin = new Thickness(0, button.Margin.Top, 0, button.Margin.Bottom);
            }
            button.Background = Brushes.Transparent;
            button.BorderBrush = Brushes.Transparent;
            foreach (var presenter in button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                         .Where(p => p.Name == "PART_ContentPresenter"))
            {
                presenter.Background = Brushes.Transparent;
                presenter.BorderBrush = Brushes.Transparent;
            }
        }
    }

    /// <summary>Opens the shell's own "Configure mode" panel and captures it.</summary>
    private void CaptureModeConfig(Window win, Control root)
    {
        const System.Reflection.BindingFlags Hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var type = win.GetType();
        var mode = LauncherAsm::VoltDsk.ModeSystemManager.CurrentMode;
        try { type.GetMethod("ShowModeConfigPanel", Hidden)!.Invoke(win, new object[] { mode, root }); }
        catch (Exception ex) { Console.Error.WriteLine($"showcaser: ModeConfig open: {ex.InnerException?.Message ?? ex.Message}"); }
        if (type.GetField("_modeConfigPanel", Hidden)?.GetValue(win) is Control panel)
        {
            // Off screen the name box neither sizes nor fills itself; the film writes the name.
            foreach (var box in panel.GetLogicalDescendants().OfType<TextBox>())
            {
                box.Text = "";
                box.MinHeight = box.Height = 32;
            }
            // The film moves the selection outline itself.
            var icons = panel.GetLogicalDescendants().OfType<Button>().Where(b => b.Content is Control and not TextBlock).ToList();
            if (icons.Count > 1)
                (icons[0].BorderBrush, icons[0].BorderThickness) = (icons[1].BorderBrush, icons[1].BorderThickness);
            CapturePart("ModeConfig", panel, root);
        }
    }

    private void CaptureIcon(string key, string source)
    {
        var icon = new LauncherAsm::VoltDsk.SvgIcon
        {
            Width = 26, Height = 26, Source = source, Foreground = Brushes.White, StrokeThicknessOverride = 1.8,
        };
        if (icon.GetType().GetProperty("StretchMode") is { } stretch)
            stretch.SetValue(icon, Enum.Parse(stretch.PropertyType, "RawViewBox"));
        Layout(icon, new Size(26, 26));
        Images[key] = Render(icon, new Size(26, 26), 16);
    }

    private void CapturePart(string name, Control part, Control root)
    {
        // Reveal the part and its parents, undo any entrance state.
        for (Visual? v = part; v is not null && v != root; v = v.GetVisualParent())
        {
            if (v is not Control c) continue;
            c.IsVisible = true;
            c.Opacity = 1;
            c.RenderTransform = null;
        }
        Layout((Control)root.Parent!, new Size(1920, 1080));
        if (name is "SidebarShell" or "MiniDock" or "FavDock" or "DockPanel" or "PowerPanel") Bare(part);
        Layout((Control)root.Parent!, new Size(1920, 1080));
        var size = part.Bounds.Size;
        if (size.Width < 8 || size.Height < 8) { Console.Error.WriteLine($"showcaser: {name}: empty {size}"); return; }
        Images[name] = Render(part, size, PartScale);
    }

    /// <summary>The sandbox has no audio or backlight, so show a representative level.</summary>
    private static void Demo(Control popup, int level)
    {
        var all = popup.GetLogicalDescendants().ToList();
        foreach (var slider in all.OfType<Avalonia.Controls.Primitives.RangeBase>())
            slider.Value = slider.Minimum + (slider.Maximum - slider.Minimum) * level / 100;
        // The film draws the level itself.
        foreach (var bar in all.OfType<Control>().Where(b => b.Name?.EndsWith("LevelFill") == true))
            bar.Opacity = 0;
        foreach (var text in all.OfType<TextBlock>())
            if (text.Text == "0%") text.Text = "";
    }

    private static void Layout(Control control, Size size)
    {
        // Detached trees have no layout manager to propagate invalidation.
        foreach (var child in control.GetVisualDescendants().OfType<Control>())
        {
            child.InvalidateMeasure();
            child.InvalidateArrange();
        }
        control.InvalidateMeasure();
        control.Measure(size);
        control.Arrange(new Rect(size));
        control.UpdateLayout();
    }

    private static SKImage Render(Visual visual, Size size, int scale = 1)
    {
        using var bitmap = new RenderTargetBitmap(
            new PixelSize((int)Math.Ceiling(size.Width) * scale, (int)Math.Ceiling(size.Height) * scale),
            new Vector(96 * scale, 96 * scale));
        // No shadows behind text or icons, including the shell's own content halo.
        foreach (var child in visual.GetVisualDescendants().Prepend(visual))
            child.Effect = null;
        // Dim grey captions vanish on clear glass over a bright wallpaper: lift them to near white.
        foreach (var text in visual.GetVisualDescendants().OfType<TextBlock>())
            if (text.Foreground is ISolidColorBrush { Color: var ink } && Math.Max(ink.R, Math.Max(ink.G, ink.B)) is > 90 and var high
                && high - Math.Min(ink.R, Math.Min(ink.G, ink.B)) < 40)
            {
                text.Foreground = new SolidColorBrush(Color.FromRgb(248, 246, 252));
                text.Opacity = 1;
            }
        // Subpixel smoothing on a transparent target leaves black blocks and coloured edges behind glyphs.
        foreach (var child in visual.GetVisualDescendants().Prepend(visual))
            TextOptions.SetTextRenderingMode(child, TextRenderingMode.Antialias);
        bitmap.Render(visual);
        var info = new SKImageInfo(bitmap.PixelSize.Width, bitmap.PixelSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var pixels = new SKBitmap(info);
        bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        pixels.SetImmutable();
        return SKImage.FromBitmap(pixels);
    }

    public void Dump(string dir)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Directory.CreateDirectory(dir);
        foreach (var (name, image) in Images)
        {
            var info = new SKImageInfo(image.Width, image.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var bitmap = new SKBitmap(info);
            image.ReadPixels(info, bitmap.GetPixels(), info.RowBytes, 0, 0);
            using var file = new BinaryWriter(File.Create(Path.Combine(dir, name + ".raw")));
            file.Write(image.Width);
            file.Write(image.Height);
            file.Write(bitmap.Bytes);
            Console.WriteLine($"{name} {image.Width}x{image.Height}");
        }
        Console.WriteLine($"time dump {watch.ElapsedMilliseconds}");
    }
}
