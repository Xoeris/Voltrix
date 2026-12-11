using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace VoltDsk;

/// <summary>
/// Volume of the sounds the desktop shell makes itself (the Mode-System transition). Those sounds are too short to
/// adjust while they play, so the level is saved and the Audio panel always shows it as "System UI".
/// </summary>
internal static class SystemUiVolume
{
    public const string StreamName = "System UI";

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "ui-volume");

    /// <summary>0..100, 100 until the user changes it.</summary>
    public static int Percent
    {
        get
        {
            try { return int.TryParse(File.ReadAllText(FilePath).Trim(), out var value) ? Math.Clamp(value, 0, 100) : 100; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 100; }
        }
        set
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, Math.Clamp(value, 0, 100).ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save the System UI volume: {error.Message}");
            }
        }
    }

    /// <summary>Plays a shell sound file through PipeWire at the System UI volume.</summary>
    public static void Play(string soundPath)
    {
        var percent = Percent;
        if (percent == 0) return;
        // Cubic, like the other volume sliders. restore-props off so PipeWire does not override it with an old level.
        var volume = Math.Pow(percent / 100.0, 3);
        var play = new ProcessStartInfo("pw-play") { UseShellExecute = false };
        play.ArgumentList.Add($"--volume={volume.ToString("0.####", CultureInfo.InvariantCulture)}");
        play.ArgumentList.Add($"--properties={{ application.name = \"{StreamName}\" state.restore-props = false }}");
        play.ArgumentList.Add(soundPath);
        using var process = Process.Start(play);
    }
}
