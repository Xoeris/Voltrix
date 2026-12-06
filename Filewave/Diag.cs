using System.Text;

namespace Voltrix.Filewave;

/// <summary>Tiny diagnostic log (~/.local/state/voltrix/filewave.log) for things that cannot be seen from the UI, such as drag and drop.</summary>
internal static class Diag
{
    private static readonly object Gate = new();

    private static string Path_ => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } xdg ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/state"), "voltrix", "explorer.log");

    public static void Log(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path_)!);
                var info = new FileInfo(Path_);
                if (info.Exists && info.Length > 200_000) File.Delete(Path_);
                File.AppendAllText(Path_, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}\n", Encoding.UTF8);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
