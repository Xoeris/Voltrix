namespace VoltAfx.Models;

public sealed class EqBandState
{
    public int Index { get; init; }
    public double FrequencyHz { get; set; }
    public double DefaultFrequencyHz { get; set; }
    public double GainDb { get; set; }
    public double MinFrequencyHz { get; set; }
    public double MaxFrequencyHz { get; set; }
}

public sealed class PresetItem
{
    public string Name { get; init; } = "";
    public bool IsCustom { get; init; }

    public override string ToString() => IsCustom ? $"{Name} (Custom)" : Name;
}

public sealed class OutputDeviceItem
{
    public uint Id { get; init; }
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";

    public override string ToString() => Description;
}

public sealed class AriasphereStatus
{
    public bool Connected { get; init; }
    public string Preset { get; init; } = "General";
    public bool Custom { get; init; }
    public bool Modified { get; init; }
    public bool Power { get; init; } = true;
    public bool PeakGuard { get; init; }
    public string OutputNode { get; init; } = "";

    public double Clarity { get; init; } = 5.0;
    public double Ambience { get; init; } = 2.0;
    public double Surround { get; init; }
    public double DynamicBoost { get; init; } = 6.0;
    public double Bass { get; init; } = 6.0;

    public double VolumeLeveling { get; init; }
    public double MasterGain { get; init; }
    public double Balance { get; init; }
    public double FilterQ { get; init; } = 1.0;

    public int Bands { get; init; } = 10;
    public int SampleRate { get; init; } = 48000;
    public int Channels { get; init; } = 2;
    public int LatencyMs { get; init; } = 40;
    public ulong InputFrames { get; init; }
    public ulong OutputFrames { get; init; }
    public double InputPeak { get; init; }
    public double OutputPeak { get; init; }

    public List<EqBandState> Eq { get; init; } = CreateDefault10BandEq();

    public static List<EqBandState> CreateDefault10BandEq()
    {
        double[] freqs = [62.5, 115, 250, 450, 630, 1250, 2700, 5300, 7500, 13000];
        double[] gains = [0, 0, 1, 2, 0, -1, 0, -1, -2, 0];
        var list = new List<EqBandState>(freqs.Length);
        for (int i = 0; i < freqs.Length; i++)
        {
            list.Add(new EqBandState
            {
                Index = i,
                FrequencyHz = freqs[i],
                DefaultFrequencyHz = freqs[i],
                GainDb = gains[i],
            });
        }
        RecomputeFrequencyRanges(list);
        return list;
    }

    public static void RecomputeFrequencyRanges(IList<EqBandState> bands)
    {
        for (int i = 0; i < bands.Count; i++)
        {
            double cur = bands[i].FrequencyHz;
            bands[i].MinFrequencyHz = i == 0
                ? Math.Max(10.0, cur * 0.7)
                : Math.Sqrt(bands[i - 1].FrequencyHz * cur);
            bands[i].MaxFrequencyHz = i + 1 >= bands.Count
                ? Math.Min(24000.0, cur * 1.3)
                : Math.Sqrt(cur * bands[i + 1].FrequencyHz);
        }
    }
}

public sealed class UiPreferences
{
    public bool Compact { get; set; }
    public bool AlwaysOnTop { get; set; }
    public string Theme { get; set; } = "dark";
    public bool AutoRouteDefault { get; set; } = true;
}
