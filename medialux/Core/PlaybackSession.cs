using System.Text.Json;

namespace Medialux.Core;

/// <summary>
/// The song, queue and position when Medialux was last used, so reopening picks up where it left off (paused), like
/// Medialux Android's MediaPrefs. Kept apart from settings.json because it is rewritten while music plays.
/// </summary>
public sealed class PlaybackSession
{
    /// <summary>File paths of the queue, in order.</summary>
    public List<string> Queue { get; set; } = new();
    public string? CurrentPath { get; set; }
    public long PositionMs { get; set; }

    private static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Medialux", "playback.json");
    private static readonly object FileLock = new();

    public static PlaybackSession? Load()
    {
        try
        {
            lock (FileLock)
                if (File.Exists(FilePath)) return JsonSerializer.Deserialize<PlaybackSession>(File.ReadAllText(FilePath));
        }
        catch { }
        return null;
    }

    public void Save()
    {
        try
        {
            lock (FileLock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // Write then swap, so being closed mid-write never leaves a half file that loses the session.
                var temp = FilePath + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(this));
                File.Move(temp, FilePath, overwrite: true);
            }
        }
        catch { }
    }
}
