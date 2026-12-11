using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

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

    private static int _keepAwakeStarted;

    /// <summary>
    /// An idle audio output goes to sleep, and HDMI screens then swallow or delay the next sound by up to a second.
    /// While <paramref name="wanted"/> holds, a silent stream keeps the output awake so effects start on time.
    /// </summary>
    public static void KeepOutputAwake(Func<bool> wanted)
    {
        if (Interlocked.Exchange(ref _keepAwakeStarted, 1) != 0) return;
        new Thread(() =>
        {
            var silence = new byte[19200]; // 100 ms of 48 kHz stereo s16
            while (true)
            {
                try
                {
                    if (wanted() && Percent > 0)
                    {
                        var start = new ProcessStartInfo("pacat") { UseShellExecute = false, RedirectStandardInput = true };
                        foreach (var argument in new[] { "--raw", "--rate=48000", "--channels=2", "--format=s16le",
                                     "--latency-msec=500", $"--property=application.name={StreamName}" })
                            start.ArgumentList.Add(argument);
                        using var silent = Process.Start(start)!;
                        // Writing blocks at playback speed. If this process dies the pipe closes and pacat exits with it.
                        for (var block = 0; block % 30 != 0 || (wanted() && Percent > 0); block++) // re-check every 3 s
                            silent.StandardInput.BaseStream.Write(silence);
                        silent.StandardInput.Close();
                    }
                }
                catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Could not keep the audio output awake: {error.Message}");
                }
                Thread.Sleep(3000);
            }
        }) { IsBackground = true, Name = "ui-audio-keep-awake" }.Start();
    }

    /// <summary>Plays a shell sound file through PipeWire at the System UI volume.</summary>
    public static void Play(string soundPath)
    {
        var percent = Percent;
        if (percent == 0) return;
        // Cubic, like the other volume sliders. restore-props off so PipeWire does not override it with an old level.
        var volume = Math.Pow(percent / 100.0, 3);
        var play = new ProcessStartInfo("pw-play") { UseShellExecute = false };
        play.ArgumentList.Add("--latency=20ms");
        play.ArgumentList.Add($"--volume={volume.ToString("0.####", CultureInfo.InvariantCulture)}");
        play.ArgumentList.Add($"--properties={{ application.name = \"{StreamName}\" state.restore-props = false }}");
        play.ArgumentList.Add(soundPath);
        using var process = Process.Start(play);
    }
}
