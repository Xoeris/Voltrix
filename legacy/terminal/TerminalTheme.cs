using Avalonia.Media;

namespace Voltrix.Terminal;

internal static class TerminalTheme
{
    public static readonly Color Background = Color.Parse("#0C0C11");
    public static readonly Color Foreground = Color.Parse("#E4E4EC");
    public static Color Cursor => Voltrix.Shared.AccentTheme.Accent;
    public static Color Selection => Voltrix.Shared.AccentTheme.WithAlpha(0x55);

    private static readonly uint[] Ansi =
    [
        0x1A1A22, 0xE5534B, 0x57C26B, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xCDD0D8,
        0x5C6370, 0xFF7B72, 0x7EE787, 0xFFD97D, 0x79C0FF, 0xD2A8FF, 0x7FDBCA, 0xFFFFFF
    ];

    public static uint Rgb(int r, int g, int b) =>
        0xFF000000u | ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255);

    public static uint Indexed(int index)
    {
        if (index < 16) return 0xFF000000u | Ansi[index];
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
