using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace VoltDsk;

/// <summary>Sounds the desktop shell makes itself, such as the Mode-System transition.</summary>
internal static class ShellAudio
{
    /// <summary>Name of the silent keep-awake stream, hidden from the per-app mixer.</summary>
    public const string IdleStreamName = "System UI Idle";

    /// <summary>Plays a sound at the System UI volume (the second slider of the volume side dialog).</summary>
    public static void Play(string soundPath)
    {
        var play = new ProcessStartInfo("vlt.audio") { UseShellExecute = false };
        play.ArgumentList.Add("play-file");
        play.ArgumentList.Add(soundPath);
        using var process = Process.Start(play);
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
                    if (wanted())
                    {
                        var start = new ProcessStartInfo("pacat") { UseShellExecute = false, RedirectStandardInput = true };
                        foreach (var argument in new[] { "--raw", "--rate=48000", "--channels=2", "--format=s16le",
                                     "--latency-msec=500", $"--property=application.name={IdleStreamName}" })
                            start.ArgumentList.Add(argument);
                        using var silent = Process.Start(start)!;
                        // Writing blocks at playback speed. If this process dies the pipe closes and pacat exits with it.
                        for (var block = 0; block % 30 != 0 || wanted(); block++) // re-check every 3 s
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
}
