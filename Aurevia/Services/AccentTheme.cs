using Avalonia;
using Avalonia.Media;

namespace Aurevia.Services;

/// <summary>GX-style accent colour: every accent-coloured resource is derived from one colour and swapped at runtime.</summary>
public static class AccentTheme
{
    public static readonly (string Name, string Hex)[] Presets =
    {
        ("Cyan", "#22D3EE"), ("Horizone Gold", "#FFC94A"), ("GX Classic", "#FA1E4E"), ("Ultra Violet", "#9B59FF"),
        ("Hackerman", "#32F18A"), ("Sub Zero", "#00D2D3"), ("Frutti", "#FF7A45"), ("Rose Quartz", "#FF6FAE"),
    };

    private static readonly Color Base = Color.Parse("#141418");
    public static Color Accent { get; private set; } = Color.Parse("#22D3EE");
    public static event Action? Changed;

    public static void ApplyAccent(string hex)
    {
        Accent = Color.TryParse(hex, out var c) ? c : Color.Parse(Presets[0].Hex);
        var r = Application.Current!.Resources;
        r["Accent"] = new SolidColorBrush(Accent);
        r["AccentHover"] = new SolidColorBrush(Mix(Accent, Colors.White, 0.25));
        r["AccentPressed"] = new SolidColorBrush(Mix(Accent, Colors.Black, 0.12));
        r["AccentDim"] = new SolidColorBrush(Mix(Base, Accent, 0.13));
        r["AccentDimHover"] = new SolidColorBrush(Mix(Base, Accent, 0.21));
        r["OnAccent"] = new SolidColorBrush(Luma(Accent) > 0.55 ? Color.Parse("#1E1E1E") : Colors.White);
        // Fluent derives focus underlines, checked toggles, sliders and selection from these
        r["SystemAccentColor"] = Accent;
        r["SystemAccentColorLight1"] = Mix(Accent, Colors.White, 0.15);
        r["SystemAccentColorLight2"] = Mix(Accent, Colors.White, 0.30);
        r["SystemAccentColorLight3"] = Mix(Accent, Colors.White, 0.45);
        r["SystemAccentColorDark1"] = Mix(Accent, Colors.Black, 0.15);
        r["SystemAccentColorDark2"] = Mix(Accent, Colors.Black, 0.30);
        r["SystemAccentColorDark3"] = Mix(Accent, Colors.Black, 0.45);
        Changed?.Invoke();
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    private static double Luma(Color c) => (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
}
