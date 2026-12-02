using System;
using System.IO;

namespace VoltDsk;

public partial class MainWindow
{
    private static int _cachedCursorDisplayIndex;
    private static long _cursorDisplayCheckedAtMs;

    internal static int ActiveCursorDisplayIndex()
    {
        var now = Environment.TickCount64;
        if (now - _cursorDisplayCheckedAtMs < 16) return _cachedCursorDisplayIndex;
        _cursorDisplayCheckedAtMs = now;
        try
        {
            var dir = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
            if (!string.IsNullOrWhiteSpace(dir))
            {
                var path = System.IO.Path.Combine(dir, "cursor-output");
                if (File.Exists(path) && int.TryParse(File.ReadAllText(path).Trim(), out var idx) && idx >= 0)
                    _cachedCursorDisplayIndex = idx;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return _cachedCursorDisplayIndex;
    }
}
