namespace Voltrix.Shared;

/// <summary>
/// Voltrix's own Avalonia apps run natively on Wayland, so the launcher starts them without DISPLAY. Everything they spawn
/// (terminal shells, "Open with", xdg-open) then has no X11 display, and X11-only programs such as VLC's Qt interface
/// fail with "no suitable interface module". Call <see cref="EnsureForChildren"/> once the UI backend has initialised: it
/// restores DISPLAY for child processes only, so the app itself stays on Wayland.
/// </summary>
public static class X11Display
{
    public static void EnsureForChildren()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))) return;
        var display = Environment.GetEnvironmentVariable("VOLTRIX_XDISPLAY");
        if (string.IsNullOrWhiteSpace(display)) display = FindSocket();
        if (!string.IsNullOrWhiteSpace(display)) Environment.SetEnvironmentVariable("DISPLAY", display);
    }

    /// <summary>Falls back to the lowest X socket owned by this user, e.g. /tmp/.X11-unix/X0 gives ":0".</summary>
    private static string? FindSocket()
    {
        try
        {
            var found = Directory.EnumerateFiles("/tmp/.X11-unix", "X*")
                .Select(path => Path.GetFileName(path)[1..])
                .Where(number => number.Length > 0 && number.All(char.IsAsciiDigit))
                .Select(int.Parse)
                .OrderBy(number => number)
                .Cast<int?>()
                .FirstOrDefault();
            return found is { } number ? ":" + number : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
