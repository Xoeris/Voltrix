using System.Diagnostics;

namespace Musify.Core;

/// <summary>
/// Times each startup step from process start and writes them to startup.log next to the settings
/// (%LOCALAPPDATA%/Musify on Windows), replaced every launch, so slow starts can be measured instead of guessed.
/// </summary>
public static class StartupLog
{
    private static readonly List<string> Lines = new();
    private static bool _written;

    public static void Mark(string step)
    {
        double ms = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        lock (Lines) Lines.Add($"{ms,7:0} ms  {step}");
    }

    /// <summary>Marks the last step and saves the log (once per launch).</summary>
    public static void Finish(string step)
    {
        Mark(step);
        lock (Lines)
        {
            if (_written) return;
            _written = true;
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Musify");
                Directory.CreateDirectory(dir);
                File.WriteAllLines(Path.Combine(dir, "startup.log"), Lines);
            }
            catch { }
        }
    }
}
