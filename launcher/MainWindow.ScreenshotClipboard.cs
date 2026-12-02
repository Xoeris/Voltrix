using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace VoltDsk;

public partial class MainWindow
{
    private FileSystemWatcher? _screenshotWatcher;
    private string _lastScreenshotCopied = "";

    /// <summary>
    /// Screenshots (full screen and region) are written to ~/Pictures/Screenshots by the compositor. Every new capture is also
    /// put on the clipboard as an image, so it can be pasted straight into a chat, browser, editor or terminal.
    /// </summary>
    private void StartScreenshotClipboard()
    {
        try
        {
            var pictures = Environment.GetEnvironmentVariable("XDG_PICTURES_DIR");
            if (string.IsNullOrWhiteSpace(pictures)) pictures = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures");
            var directory = Path.Combine(pictures, "Screenshots");
            Directory.CreateDirectory(directory);
            _screenshotWatcher = new FileSystemWatcher(directory, "VOLTRIX_*.png") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite, EnableRaisingEvents = true };
            FileSystemEventHandler handler = (_, e) => _ = CopyScreenshotAsync(e.FullPath);
            _screenshotWatcher.Created += handler;
            _screenshotWatcher.Renamed += (_, e) => _ = CopyScreenshotAsync(e.FullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    private async Task CopyScreenshotAsync(string path)
    {
        try
        {
            if (path == _lastScreenshotCopied) return;
            // Wait until the compositor has finished writing the file.
            long previous = -1;
            for (var attempt = 0; attempt < 40; attempt++)
            {
                await Task.Delay(150);
                var length = File.Exists(path) ? new FileInfo(path).Length : -1;
                if (length > 0 && length == previous) break;
                previous = length;
            }
            if (!File.Exists(path) || new FileInfo(path).Length == 0) return;
            _lastScreenshotCopied = path;

            // wl-copy (wl-clipboard) is the most reliable owner of the selection; use it when installed.
            if (await TryWlCopyAsync(path)) return;

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
                using var bitmap = new Bitmap(path);
                await clipboard.SetBitmapAsync(bitmap);
                try { await clipboard.FlushAsync(); } catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException) { }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
    }

    private static async Task<bool> TryWlCopyAsync(string path)
    {
        try
        {
            var start = new ProcessStartInfo("wl-copy") { UseShellExecute = false, RedirectStandardInput = true, CreateNoWindow = true };
            start.ArgumentList.Add("--type");
            start.ArgumentList.Add("image/png");
            using var process = Process.Start(start);
            if (process is null) return false;
            await using (var input = process.StandardInput.BaseStream)
            await using (var file = File.OpenRead(path))
                await file.CopyToAsync(input);
            return true;   // wl-copy stays alive in the background serving the clipboard
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return false; }
    }
}
