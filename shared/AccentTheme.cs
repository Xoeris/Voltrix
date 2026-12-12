using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Voltrix.Shared;

/// <summary>
/// The global accent colour. <c>vlt set color accent "#RRGGBB"</c> writes <c>~/.config/voltrix/accent.json</c>; every
/// Voltrix app watches that file, so a change repaints running apps without a restart. Without an override each app uses
/// its own default accent.
///
/// XAML uses <c>{DynamicResource AccentBrush}</c> for the accent and <c>{DynamicResource AccentA55}</c> for the accent at
/// alpha 0x55 (any alpha <c>AccentA00</c>..<c>AccentAFF</c>), <c>{DynamicResource AccentColorA20}</c> for a Color (gradient
/// stops); code uses <see cref="Solid"/>. The brushes are shared and
/// mutated in place, so everything holding one follows the colour.
/// </summary>
public static class AccentTheme
{
    private static readonly Dictionary<byte, SolidColorBrush> Brushes = [];
    private static readonly SolidColorBrush HoverBrush = new();
    private static readonly SolidColorBrush OnBrush = new();
    private static readonly SolidColorBrush VoltBgBrush = new();
    private static readonly SolidColorBrush VoltPanelBrush = new();
    private static readonly SolidColorBrush VoltCardBrush = new();
    private static readonly SolidColorBrush VoltSubtleBrush = new();
    private static readonly SolidColorBrush VoltBorderBrush = new();
    private static readonly SolidColorBrush VoltTextBrush = new();
    private static readonly SolidColorBrush VoltSubtextBrush = new();
    private static readonly SolidColorBrush VoltMutedBrush = new();
    private static readonly SolidColorBrush VoltHoverBrush = new();
    private static Color _default = Color.Parse("#FFC94A");
    private static Color _accent = _default;
    private static bool _isLight;
    private static Application? _app;
    private static FileSystemWatcher? _watcher;
    private static readonly DispatcherTimer Debounce = new() { Interval = TimeSpan.FromMilliseconds(120) };

    public static Color Accent => _accent;
    public static Color Default => _default;
    public static bool IsLight => _isLight;
    public static SolidColorBrush BgBrush => VoltBgBrush;
    public static SolidColorBrush PanelBrush => VoltPanelBrush;
    public static SolidColorBrush CardBrush => VoltCardBrush;
    public static SolidColorBrush SubtleBrush => VoltSubtleBrush;
    public static SolidColorBrush BorderBrush => VoltBorderBrush;
    public static SolidColorBrush TextBrush => VoltTextBrush;
    public static SolidColorBrush SubtextBrush => VoltSubtextBrush;
    public static SolidColorBrush MutedBrush => VoltMutedBrush;
    public static bool IsOverridden => ReadOverride() is not null;
    public static event Action? Changed;
    public static event Action? ThemeModeChanged;

    public static string ConfigPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "accent.json");

    public static string ThemeConfigPath => Path.Combine(Path.GetDirectoryName(ConfigPath)!, "theme.json");

    /// <summary>The accent at the given alpha as a shared, live-updating brush.</summary>
    public static SolidColorBrush Solid(byte alpha = 255)
    {
        if (!Brushes.TryGetValue(alpha, out var brush))
        {
            brush = new SolidColorBrush(WithAlpha(_accent, alpha));
            Brushes[alpha] = brush;
        }
        return brush;
    }

    public static Color WithAlpha(byte alpha) => WithAlpha(_accent, alpha);
    private static Color WithAlpha(Color color, byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);

    public static bool TryParse(string? text, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var hex = text.Trim().TrimStart('#');
        if (hex.Length == 3) hex = string.Concat(hex.Select(c => new string(c, 2)));
        if (hex.Length != 6 || !hex.All(Uri.IsHexDigit)) return false;
        color = Color.FromRgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
        return true;
    }

    public static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>Set by apps with a colour of their own, which the system accent must not replace.</summary>
    private static bool _ownColor;

    private static Color? ReadOverride()
    {
        if (_ownColor) return null;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
            if (document.RootElement.TryGetProperty("Accent", out var value) && TryParse(value.GetString(), out var color)) return color;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return null;
    }

    private const string SunSvg = "M12,7A5,5 0 0,1 17,12A5,5 0 0,1 12,17A5,5 0 0,1 7,12A5,5 0 0,1 12,7M12,9A3,3 0 0,0 9,12A3,3 0 0,0 12,15A3,3 0 0,0 15,12A3,3 0 0,0 12,9M12,2L14.39,5.42C13.65,5.15 12.84,5 12,5C11.16,5 10.35,5.15 9.61,5.42L12,2M3.34,7L7.5,6.65C6.9,7.16 6.36,7.78 5.94,8.5C5.5,9.24 5.25,10 5.11,10.79L3.34,7M3.36,17L5.12,13.23C5.26,14 5.53,14.78 5.95,15.5C6.37,16.24 6.91,16.86 7.5,17.37L3.36,17M20.65,7L18.88,10.79C18.74,10 18.47,9.23 18.05,8.5C17.63,7.78 17.1,7.15 16.5,6.64L20.65,7M20.64,17L16.5,17.36C17.09,16.85 17.62,16.22 18.04,15.5C18.46,14.77 18.73,14 18.87,13.21L20.64,17M12,22L9.59,18.56C10.33,18.83 11.14,19 12,19C12.82,19 13.63,18.83 14.37,18.56L12,22Z";
    private const string MoonSvg = "M17.75,4.09L15.22,6.03L16.13,9.09L13.5,7.28L10.87,9.09L11.78,6.03L9.25,4.09L12.44,4L13.5,1L14.56,4L17.75,4.09M21.25,11L19.61,12.25L20.2,14.23L18.5,13.06L16.8,14.23L17.39,12.25L15.75,11L17.81,10.95L18.5,9L19.19,10.95L21.25,11M18.97,15.95C19.8,15.87 20.69,17.05 20.16,17.8C19.84,18.25 19.5,18.67 19.08,19.07C15.17,23 8.84,23 4.94,19.07C1.03,15.17 1.03,8.83 4.94,4.93C5.34,4.53 5.76,4.17 6.21,3.85C6.96,3.32 8.14,4.21 8.06,5.04C7.79,7.9 8.75,10.87 10.95,13.06C13.14,15.26 16.1,16.22 18.97,15.95Z";

    private static string AppThemeConfigPath
    {
        get
        {
            var appName = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "voltrix-app";
            return Path.Combine(Path.GetDirectoryName(ConfigPath)!, "app-themes", $"{appName}.json");
        }
    }

    public static void SetThemeMode(bool light)
    {
        try
        {
            var path = AppThemeConfigPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, $"{{\"theme\": \"{(light ? "light" : "dark")}\"}}\n");
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (_isLight == light) return;
        _isLight = light;
        ApplyThemeMode(raise: true);
    }

    public static void BindThemeToggle(Button button, PathIcon icon)
    {
        if (ReadAppThemeIsLight() && !_isLight)
        {
            _isLight = true;
            ApplyThemeMode(raise: true);
        }
        void Sync() => icon.Data = Geometry.Parse(_isLight ? MoonSvg : SunSvg);
        Sync();
        ToolTip.SetTip(button, "Switch Light / Dark mode");
        ThemeModeChanged += Sync;
        button.Click += (_, _) => SetThemeMode(!_isLight);
    }

    /// <summary>Same as the PathIcon overload, for apps that draw the toggle with their own SVG icon: <paramref name="setIcon"/> gets true in light mode.</summary>
    public static void BindThemeToggle(Button button, Action<bool> setIcon)
    {
        if (ReadAppThemeIsLight() && !_isLight)
        {
            _isLight = true;
            ApplyThemeMode(raise: true);
        }
        void Sync() => setIcon(_isLight);
        Sync();
        ToolTip.SetTip(button, "Switch Light / Dark mode");
        ThemeModeChanged += Sync;
        button.Click += (_, _) => SetThemeMode(!_isLight);
    }

    private static bool ReadAppThemeIsLight()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(AppThemeConfigPath));
            if (document.RootElement.TryGetProperty("theme", out var value))
                return string.Equals(value.GetString(), "light", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return false;
    }

    /// <summary>Call from <c>App.Initialize()</c> after the XAML is loaded.</summary>
    public static void Initialize(Application app, Color defaultAccent, bool ownColor = false)
    {
        _app = app;
        _default = defaultAccent;
        _ownColor = ownColor;
        _accent = ReadOverride() ?? defaultAccent;
        _isLight = false;
        Apply(raise: false);
        ApplyThemeMode(raise: false);
        SmoothScroll.Register();

        Debounce.Tick += (_, _) => { Debounce.Stop(); Reload(); };
        try
        {
            var directory = Path.GetDirectoryName(ConfigPath)!;
            Directory.CreateDirectory(directory);
            _watcher = new FileSystemWatcher(directory, "*.json*") { EnableRaisingEvents = true };
            void Poke(object? _, FileSystemEventArgs e)
            {
                if (e.Name is not null && !e.Name.StartsWith("accent.json", StringComparison.Ordinal)) return;
                Dispatcher.UIThread.Post(() => { Debounce.Stop(); Debounce.Start(); });
            }
            _watcher.Changed += Poke; _watcher.Created += Poke; _watcher.Deleted += Poke;
            _watcher.Renamed += (_, e) => Poke(null, e);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>Immediately reloads accent and theme overrides from disk (used on Mode-System switches).</summary>
    public static void ForceReload()
    {
        Debounce.Stop();
        Reload();
        var nextLight = ReadAppThemeIsLight();
        if (nextLight != _isLight)
        {
            _isLight = nextLight;
            ApplyThemeMode(raise: true);
        }
    }

    private static void Reload()
    {
        var nextAccent = ReadOverride() ?? _default;
        if (nextAccent != _accent)
        {
            _accent = nextAccent;
            Apply(raise: true);
        }
    }

    private static void ApplyThemeMode(bool raise)
    {
        VoltBgBrush.Color = Color.Parse(_isLight ? "#F4F5F8" : "#121218");
        VoltPanelBrush.Color = Color.Parse(_isLight ? "#FFFFFF" : "#1A1A22");
        VoltCardBrush.Color = Color.Parse(_isLight ? "#FFFFFF" : "#1E1E26");
        VoltSubtleBrush.Color = Color.Parse(_isLight ? "#EAECEF" : "#242430");
        VoltBorderBrush.Color = Color.Parse(_isLight ? "#D4D7E2" : "#2E2E3A");
        VoltTextBrush.Color = Color.Parse(_isLight ? "#181920" : "#F0F0F6");
        VoltSubtextBrush.Color = Color.Parse(_isLight ? "#525666" : "#A9A9B8");
        VoltMutedBrush.Color = Color.Parse(_isLight ? "#7A7F92" : "#7E8292");
        VoltHoverBrush.Color = Color.Parse(_isLight ? "#E2E5EE" : "#282834");

        if (_app is { } app)
        {
            app.RequestedThemeVariant = _isLight ? ThemeVariant.Light : ThemeVariant.Dark;
            app.Resources["VoltBgBrush"] = VoltBgBrush;
            app.Resources["VoltPanelBrush"] = VoltPanelBrush;
            app.Resources["VoltCardBrush"] = VoltCardBrush;
            app.Resources["VoltSubtleBrush"] = VoltSubtleBrush;
            app.Resources["VoltBorderBrush"] = VoltBorderBrush;
            app.Resources["VoltTextBrush"] = VoltTextBrush;
            app.Resources["VoltSubtextBrush"] = VoltSubtextBrush;
            app.Resources["VoltMutedBrush"] = VoltMutedBrush;
            app.Resources["VoltHoverBrush"] = VoltHoverBrush;
            app.Resources["CaptionButtonForeground"] = VoltTextBrush;
            app.Resources["TextPrimaryBrush"] = VoltTextBrush;
            app.Resources["TextSecondaryBrush"] = VoltSubtextBrush;
            if (app.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent)
            {
                if (!fluent.Palettes.ContainsKey(ThemeVariant.Light))
                    fluent.Palettes[ThemeVariant.Light] = new ColorPaletteResources { Accent = _accent };
                else
                    fluent.Palettes[ThemeVariant.Light].Accent = _accent;
            }
        }
        if (raise) ThemeModeChanged?.Invoke();
    }

    private static Color Lighten(Color color, double amount) => Color.FromRgb(
        (byte)Math.Round(color.R + (255 - color.R) * amount),
        (byte)Math.Round(color.G + (255 - color.G) * amount),
        (byte)Math.Round(color.B + (255 - color.B) * amount));

    private static void Apply(bool raise)
    {
        for (var alpha = 0; alpha < 256; alpha++) Solid((byte)alpha).Color = WithAlpha(_accent, (byte)alpha);
        HoverBrush.Color = Lighten(_accent, 0.28);
        // Text on a filled accent: dark on light accents, white on dark ones.
        var luminance = (0.299 * _accent.R + 0.587 * _accent.G + 0.114 * _accent.B) / 255;
        OnBrush.Color = luminance > 0.55 ? Color.Parse("#14110A") : Colors.White;

        if (_app is { } app)
        {
            for (var alpha = 0; alpha < 256; alpha++)
            {
                app.Resources[$"AccentA{alpha:X2}"] = Solid((byte)alpha);
                app.Resources[$"AccentColorA{alpha:X2}"] = WithAlpha(_accent, (byte)alpha);
            }
            app.Resources["AccentBrush"] = Solid(255);
            app.Resources["AccentSoftBrush"] = Solid(0x26);
            app.Resources["AccentSofterBrush"] = Solid(0x33);
            app.Resources["AccentHoverBrush"] = HoverBrush;
            app.Resources["AccentOnBrush"] = OnBrush;
            app.Resources["AccentColor"] = _accent;
            if (app.Styles.OfType<FluentTheme>().FirstOrDefault() is { } fluent)
                foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
                    if (fluent.Palettes.TryGetValue(variant, out var palette)) palette.Accent = _accent;
        }
        if (raise) Changed?.Invoke();
    }
}

/// <summary>
/// Global smooth-scroll handler for all Avalonia ScrollViewers across Voltrix apps.
/// Interpolates discrete mouse-wheel impulses with frame-synced exponential damping.
/// </summary>
internal static class SmoothScroll
{
    private static bool _registered;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollViewer, State> States = new();

    private sealed class State
    {
        public double StartX;
        public double StartY;
        public double CurrentX;
        public double CurrentY;
        public double TargetX;
        public double TargetY;
        public long StartTicks;
        public bool Animating;
    }

    private const double StepPx = 60.0;
    private const double DurationMs = 180.0;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        Avalonia.Input.InputElement.PointerWheelChangedEvent.AddClassHandler<ScrollViewer>(OnWheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private static void OnWheel(ScrollViewer sv, Avalonia.Input.PointerWheelEventArgs e)
    {
        if (e.Handled || e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)) return;
        var max = sv.ScrollBarMaximum;
        double maxX = Math.Max(max.X, Math.Max(0, sv.Extent.Width - sv.Viewport.Width));
        double maxY = Math.Max(max.Y, Math.Max(0, sv.Extent.Height - sv.Viewport.Height));
        if (maxX <= 0.5 && maxY <= 0.5) return;

        var st = States.GetOrCreateValue(sv);
        var current = sv.Offset;
        double baseX = st.Animating ? st.TargetX : current.X;
        double baseY = st.Animating ? st.TargetY : current.Y;

        double dx = e.Delta.X;
        double dy = e.Delta.Y;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift) && Math.Abs(dx) < 0.001)
        {
            dx = dy;
            dy = 0;
        }

        double nextX = Math.Clamp(baseX - dx * StepPx, 0, maxX);
        double nextY = Math.Clamp(baseY - dy * StepPx, 0, maxY);
        if (Math.Abs(nextX - current.X) < 0.5 && Math.Abs(nextY - current.Y) < 0.5 && !st.Animating) return;

        st.StartX = current.X;
        st.StartY = current.Y;
        st.CurrentX = current.X;
        st.CurrentY = current.Y;
        st.TargetX = nextX;
        st.TargetY = nextY;
        st.StartTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        e.Handled = true;

        if (!st.Animating)
        {
            st.Animating = true;
            ((sv.Presenter as Visual) ?? sv).InvalidateVisual();
            ScheduleFrame(sv, st);
        }
    }

    private static void ScheduleFrame(ScrollViewer sv, State st)
    {
        var top = TopLevel.GetTopLevel(sv);
        if (top == null || !sv.IsEffectivelyVisible)
        {
            sv.Offset = new Vector(st.TargetX, st.TargetY);
            st.Animating = false;
            return;
        }
        top.RequestAnimationFrame(_ =>
        {
            if (!st.Animating) return;
            double elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - st.StartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            double t = elapsedMs / DurationMs;

            if (t >= 1.0)
            {
                st.CurrentX = st.TargetX;
                st.CurrentY = st.TargetY;
                sv.Offset = new Vector(st.TargetX, st.TargetY);
                ((sv.Presenter as Visual) ?? sv).InvalidateVisual();
                st.Animating = false;
                return;
            }

            if (t < 0.0) t = 0.0;
            double inv = 1.0 - t;
            double eased = 1.0 - inv * inv * inv; // EaseOutCubic (HIDE EditorView model)

            st.CurrentX = st.StartX + (st.TargetX - st.StartX) * eased;
            st.CurrentY = st.StartY + (st.TargetY - st.StartY) * eased;

            sv.Offset = new Vector(st.CurrentX, st.CurrentY);
            ((sv.Presenter as Visual) ?? sv).InvalidateVisual();
            ScheduleFrame(sv, st);
        });
    }
}
