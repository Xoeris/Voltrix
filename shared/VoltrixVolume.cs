using System;

namespace Voltrix.Shared;

/// <summary>Voltrix volume scale: 50 = 0 dB, 100 = +12 dB, 200 = +24 dB, below 50 follows PulseAudio. Mirrors Manager/vlt.hardware.</summary>
public static class VoltrixVolume
{
    /// <summary>Slider level to a pactl percentage. basePercent is the device's 0 dB point (10 for the laptop mic).</summary>
    public static double ToPaPercent(int level, double basePercent = 100)
    {
        double v = Math.Clamp(level, 0, 200);
        var db = v <= 100 ? 12 * (v - 50) / 50 : 12 + 12 * (v - 100) / 100;
        return (v <= 50 ? 2 * v : 100 * Math.Pow(10, db / 60)) * basePercent / 100;
    }

    public static int FromPaPercent(double percent, double basePercent = 100)
    {
        var relative = percent * 100 / (basePercent > 0 ? basePercent : 100);
        var db = 60 * Math.Log10(Math.Max(relative, 1) / 100);
        var level = relative <= 100 ? relative / 2 : db <= 12 ? 50 + db * 50 / 12 : 100 + (db - 12) * 100 / 12;
        return (int)Math.Round(Math.Clamp(level, 0, 200));
    }
}
