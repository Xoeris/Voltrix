using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Voltrix.Terminal;

internal static class TerminalTheme
{
    private static readonly string VoltrixConfigDir = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix");

    // Same per-app file as the other Voltrix apps, so the compositor tints this window's caption buttons too.
    private static readonly string ConfigPath = Path.Combine(VoltrixConfigDir, "app-themes",
        (System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "Voltrix.Terminal") + ".json");

    // Where the theme was saved before; read only when ConfigPath does not exist yet.
    private static readonly string LegacyConfigPath = Path.Combine(VoltrixConfigDir, "xcu-theme.json");

    private static bool _isLight = LoadSavedIsLight();

    public static event Action? Changed;

    private static Color? _hostBackground;

    /// <summary>For an app that embeds the terminal: follow its light/dark theme and panel colour, without saving XCU's own setting.</summary>
    public static void Embed(bool light, Color background)
    {
        _isLight = light;
        _hostBackground = background;
        Changed?.Invoke();
    }

    public static bool IsLight
    {
        get => _isLight;
        set
        {
            if (_isLight == value) return;
            _isLight = value;
            SaveIsLight(value);
            ApplyApplicationResources();
            Changed?.Invoke();
        }
    }

    public static Color Background => _hostBackground ?? (Color.Parse(_isLight ? "#F8F8FB" : "#0C0C11"));
    public static Color Foreground => Color.Parse(_isLight ? "#1A1B26" : "#E4E4EC");
    public static Color TabBarBackground => Color.Parse(_isLight ? "#ECEEF4" : "#101016");
    public static Color TabBarBorder => Color.Parse(_isLight ? "#D5D8E2" : "#22222A");
    public static Color TabHover => Color.Parse(_isLight ? "#E1E4EE" : "#1A1A22");
    public static Color TabActive => Color.Parse(_isLight ? "#FFFFFF" : "#23232C");
    public static Color TabForeground => Color.Parse(_isLight ? "#1A1B26" : "#D8D8E2");
    public static Color ChromeForeground => Color.Parse(_isLight ? "#4B5060" : "#A9A9B7");
    public static Color ChromeHover => Color.Parse(_isLight ? "#DCE0EC" : "#33333D");
    public static Color ToastBackground => Color.Parse(_isLight ? "#F2FFFFFF" : "#EE23232C");
    public static Color ToastBorder => Color.Parse(_isLight ? "#C4C8D6" : "#44445A");
    public static Color ToastForeground => Color.Parse(_isLight ? "#1A1B26" : "#E6E6EE");
    public static Color Cursor => Voltrix.Shared.AccentTheme.Accent;
    public static Color Selection => Voltrix.Shared.AccentTheme.WithAlpha(0x55);

    private static readonly uint[] DarkAnsi =
    [
        0x1A1A22, 0xE5534B, 0x57C26B, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xCDD0D8,
        0x5C6370, 0xFF7B72, 0x7EE787, 0xFFD97D, 0x79C0FF, 0xD2A8FF, 0x7FDBCA, 0xFFFFFF
    ];

    private static readonly uint[] LightAnsi =
    [
        0x24292E, 0xCF222E, 0x1A7F37, 0x9A6700, 0x0969DA, 0x8250DF, 0x1B7C83, 0x57606A,
        0x6E7781, 0xFA4549, 0x2DA44E, 0xBF8700, 0x218BFF, 0xA475F9, 0x3192AA, 0x1A1B26
    ];

    public static void ApplyApplicationResources()
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = _isLight ? ThemeVariant.Light : ThemeVariant.Dark;
        app.Resources["XcuWindowBgBrush"] = new SolidColorBrush(Background);
        app.Resources["XcuTabBarBgBrush"] = new SolidColorBrush(TabBarBackground);
        app.Resources["XcuTabBarBorderBrush"] = new SolidColorBrush(TabBarBorder);
        app.Resources["XcuTabHoverBrush"] = new SolidColorBrush(TabHover);
        app.Resources["XcuTabActiveBrush"] = new SolidColorBrush(TabActive);
        app.Resources["XcuTabFgBrush"] = new SolidColorBrush(TabForeground);
        app.Resources["XcuChromeFgBrush"] = new SolidColorBrush(ChromeForeground);
        app.Resources["XcuChromeHoverBrush"] = new SolidColorBrush(ChromeHover);
        app.Resources["XcuToastBgBrush"] = new SolidColorBrush(ToastBackground);
        app.Resources["XcuToastBorderBrush"] = new SolidColorBrush(ToastBorder);
        app.Resources["XcuToastFgBrush"] = new SolidColorBrush(ToastForeground);
    }

    private static bool LoadSavedIsLight()
    {
        try
        {
            var path = File.Exists(ConfigPath) ? ConfigPath : LegacyConfigPath;
            if (!File.Exists(path)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.TryGetProperty("theme", out var t) &&
                   string.Equals(t.GetString(), "light", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static void SaveIsLight(bool isLight)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            var tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new { theme = isLight ? "light" : "dark" }) + "\n");
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch { }
    }

    public static uint Rgb(int r, int g, int b) =>
        0xFF000000u | ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255);

    public static uint Indexed(int index)
    {
        if (index < 16) return 0xFF000000u | (_isLight ? LightAnsi[index] : DarkAnsi[index]);
        if (index < 232)
        {
            index -= 16;
            static int Level(int v) => v == 0 ? 0 : 55 + v * 40;
            return Rgb(Level(index / 36), Level(index / 6 % 6), Level(index % 6));
        }
        var gray = 8 + (index - 232) * 10;
        return Rgb(gray, gray, gray);
    }

    public static Color ToColor(uint packed) =>
        Color.FromRgb((byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
}
