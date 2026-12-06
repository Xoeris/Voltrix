using System.Text.Json;
using System.Text.Json.Serialization;
using XIME.Media;

namespace Medialux.Core;

/// <summary>User preferences, stored as JSON next to the library database (%LOCALAPPDATA%/Medialux on Windows).</summary>
public sealed class AppSettings
{
    public List<string> MusicFolders { get; set; } = new();
    public List<string> MediaFolders { get; set; } = new();
    /// <summary>Gallery thumbnail tile size in pixels (120-280).</summary>
    public int TileSize { get; set; } = 180;
    /// <summary>Turn off animated background blobs / blur rendering for lower GPU/CPU usage (matches Medialux Android).</summary>
    public bool DisableGlassBlur { get; set; } = false;
    public int CrossfadeSeconds { get; set; } = 3;
    public bool NormalizationEnabled { get; set; } = true;
    /// <summary>Normalization volume in percent (0-200), used while volume normalization is on, like Medialux Android.</summary>
    public int Volume { get; set; } = 100;
    /// <summary>Separated in-app volume adjustment in percent (0-100), independent of volume normalization and Volume.</summary>
    public int InAppVolume { get; set; } = 100;

    /// <summary>The normalization volume actually applied: Volume with normalization on, otherwise 100 %.</summary>
    public int EffectiveVolume => NormalizationEnabled ? Math.Clamp(Volume, 0, 200) : 100;
    /// <summary>The clamped independent in-app volume (0-100 %).</summary>
    public int EffectiveInAppVolume => Math.Clamp(InAppVolume, 0, 100);
    /// <summary>Show the startup splash (Horizone Engine style). Takes effect next launch.</summary>
    public bool ShowSplash { get; set; } = true;
    /// <summary>The window's close button hides Medialux to the tray; music keeps playing. Exit in the tray menu quits.</summary>
    public bool CloseToTray { get; set; } = false;
    /// <summary>Start Medialux when the user signs in.</summary>
    public bool RunAtStartup { get; set; }
    /// <summary>When started at sign-in, stay in the tray instead of opening the window.</summary>
    public bool StartMinimizedToTray { get; set; } = true;
    /// <summary>Shuffle and repeat from before they were kept per playlist; now the Library's starting values.</summary>
    public bool ShuffleEnabled { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RepeatMode Repeat { get; set; } = RepeatMode.Off;

    /// <summary>
    /// Shuffle and repeat kept separately for each place music is played from, like Medialux Android: one entry per playlist
    /// (<c>playlist:{id}</c>) and one for the Library and everything else (<c>library</c>).
    /// </summary>
    public Dictionary<string, PlayModes> PlayModesByContext { get; set; } = new();
    /// <summary>The context music was last played from; its shuffle and repeat are shown at launch.</summary>
    public string PlayContext { get; set; } = PlayContexts.Library;

    /// <summary>The saved shuffle/repeat of <paramref name="context"/>. A playlist never played before starts with both off.</summary>
    public PlayModes ModesFor(string context) =>
        PlayModesByContext.TryGetValue(context, out var modes) ? modes
        : context == PlayContexts.Library ? new PlayModes { Shuffle = ShuffleEnabled, Repeat = Repeat }
        : new PlayModes();

    /// <summary>Removes a deleted playlist's saved shuffle/repeat.</summary>
    public void ForgetContext(string context)
    {
        if (PlayModesByContext.Remove(context)) Save();
    }

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Medialux", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
}

/// <summary>Shuffle and repeat of one play context.</summary>
public sealed class PlayModes
{
    public bool Shuffle { get; set; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RepeatMode Repeat { get; set; } = RepeatMode.Off;
}

/// <summary>Keys of <see cref="AppSettings.PlayModesByContext"/>.</summary>
public static class PlayContexts
{
    public const string Library = "library";
    public static string ForPlaylist(string playlistId) => "playlist:" + playlistId;
}
