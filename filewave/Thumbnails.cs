using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Voltrix.Filewave;

/// <summary>
/// Builds a small preview picture for every file in a folder: decoded pictures, SVG (rsvg-convert), video frames and
/// audio cover art (ffmpeg), PDF first pages (pdftoppm), a text snippet card for XML / JSON / source / documents, and a
/// labelled type tile for everything else (archives, binaries, unknown types). Results are cached on disk by path +
/// modification time + size, so reopening a folder is instant. Work runs on a few background threads and is cancelled
/// when the folder changes.
/// </summary>
internal static class Thumbnails
{
    private const int Size = 192;                           // longest edge of a stored thumbnail
    private const long MaxPictureBytes = 96L * 1024 * 1024; // larger pictures get a type tile instead of a full decode
    private const int CacheVersion = 3;
    private static readonly SemaphoreSlim Gate = new(3);

    /// <summary>Script files keep their plain file icon instead of a thumbnail.</summary>
    private static readonly HashSet<string> Scripts = [".sh", ".bash", ".zsh", ".fish", ".py", ".js", ".mjs", ".rb", ".php", ".lua", ".pl", ".ps1", ".bat", ".cmd", ".awk"];

    private static readonly HashSet<string> Pictures = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp", ".ico"];
    private static readonly HashSet<string> MagickPictures = [".avif", ".heic", ".heif", ".tif", ".tiff", ".jxl", ".psd", ".xcf"];
    private static readonly HashSet<string> Videos = [".mp4", ".mkv", ".webm", ".mov", ".avi", ".m4v", ".flv", ".wmv", ".mpg", ".mpeg", ".ts", ".3gp", ".ogv"];
    private static readonly HashSet<string> Audio = [".mp3", ".flac", ".m4a", ".ogg", ".opus", ".wav", ".aac", ".wma"];
    private static readonly HashSet<string> TextLike =
    [
        ".xml", ".axaml", ".xaml", ".csproj", ".props", ".targets", ".plist", ".svgz_", ".json", ".yaml", ".yml", ".toml", ".ini", ".conf", ".cfg",
        ".txt", ".md", ".log", ".csv", ".tsv", ".html", ".htm", ".css", ".ts_", ".cs", ".rs", ".c", ".h", ".cpp", ".hpp",
        ".java", ".go", ".sql", ".desktop", ".service", ".rtf", ".tex", ".diff", ".patch", ".gradle", ".kt", ".swift"
    ];

    public static string CacheDirectory { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CACHE_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache"),
        "voltrix", "thumbnails");

    /// <summary>Fills <see cref="FileEntry.Thumbnail"/> for each entry in listing order until <paramref name="cancel"/> fires.</summary>
    public static void Start(IReadOnlyList<FileEntry> entries, CancellationToken cancel)
    {
        var files = entries.Where(entry => !entry.IsDirectory).ToList();
        if (files.Count == 0) return;
        _ = Task.Run(async () =>
        {
            try { Directory.CreateDirectory(CacheDirectory); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var work = files.Select(file => Task.Run(async () =>
            {
                try { await Gate.WaitAsync(cancel); }
                catch (OperationCanceledException) { return; }
                try
                {
                    if (cancel.IsCancellationRequested) return;
                    var bitmap = await CreateAsync(file, cancel);
                    if (bitmap is not null && !cancel.IsCancellationRequested) Dispatcher.UIThread.Post(() => file.Thumbnail = bitmap);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Diag.Log($"thumbnail {file.Name}: {ex.Message}");
                }
                finally { Gate.Release(); }
            }, cancel));
            try { await Task.WhenAll(work); } catch (OperationCanceledException) { }
        }, cancel);
    }

    private static async Task<Bitmap?> CreateAsync(FileEntry file, CancellationToken cancel)
    {
        if (Scripts.Contains(file.Extension)) return null;
        var cachePath = Path.Combine(CacheDirectory, Hash($"{CacheVersion}|{file.FullPath}|{file.Modified.Ticks}|{file.Size}") + ".png");
        if (File.Exists(cachePath))
        {
            try { return new Bitmap(cachePath); }
            catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException) { TryDelete(cachePath); }
        }

        var ext = file.Extension;
        byte[]? png = null;
        if (ext == ".svg" || ext == ".svgz") png = await RunAsync(cancel, "rsvg-convert", "--keep-aspect-ratio", "-w", Size.ToString(), "-h", Size.ToString(), file.FullPath);
        else if (Pictures.Contains(ext) && file.Size <= MaxPictureBytes) return Save(Decode(file.FullPath), cachePath);
        else if (MagickPictures.Contains(ext) && file.Size <= MaxPictureBytes)
            png = await RunAsync(cancel, "magick", file.FullPath + "[0]", "-thumbnail", $"{Size}x{Size}", "png:-");
        else if (Videos.Contains(ext))
        {
            // One second in avoids black intro frames; very short clips fall back to the first frame.
            png = await RunAsync(cancel, "ffmpeg", "-v", "error", "-ss", "1", "-i", file.FullPath, "-frames:v", "1", "-vf", $"scale={Size}:-2", "-f", "image2pipe", "-vcodec", "png", "-");
            png ??= await RunAsync(cancel, "ffmpeg", "-v", "error", "-i", file.FullPath, "-frames:v", "1", "-vf", $"scale={Size}:-2", "-f", "image2pipe", "-vcodec", "png", "-");
        }
        else if (Audio.Contains(ext))
            png = await RunAsync(cancel, "ffmpeg", "-v", "error", "-i", file.FullPath, "-an", "-frames:v", "1", "-vf", $"scale={Size}:-2", "-f", "image2pipe", "-vcodec", "png", "-");
        else if (ext == ".pdf")
        {
            var temp = Path.Combine(CacheDirectory, Guid.NewGuid().ToString("N"));
            // pdftoppm writes a file and nothing to stdout, so success is judged by the file.
            await RunAsync(cancel, "pdftoppm", "-png", "-f", "1", "-l", "1", "-scale-to", Size.ToString(), "-singlefile", file.FullPath, temp);
            if (File.Exists(temp + ".png")) { png = await File.ReadAllBytesAsync(temp + ".png", cancel); TryDelete(temp + ".png"); }
        }

        if (png is { Length: > 0 })
        {
            try { using var stream = new MemoryStream(png); return Save(new Bitmap(stream), cachePath); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { }
        }

        // Text-like files get a snippet card, everything else a labelled type tile. Both are drawn on the UI thread.
        string? snippet = null;
        if (TextLike.Contains(ext) || (ext.Length == 0 && file.Size is > 0 and < 1_000_000)) snippet = await ReadSnippetAsync(file.FullPath);
        var tcs = new TaskCompletionSource<Bitmap?>();
        Dispatcher.UIThread.Post(() =>
        {
            try { tcs.SetResult(Save(DrawCard(file, snippet), cachePath)); }
            catch (Exception ex) { Diag.Log($"card {file.Name}: {ex.Message}"); tcs.SetResult(null); }
        });
        return await tcs.Task;
    }

    private static Bitmap Decode(string path)
    {
        using var stream = File.OpenRead(path);
        return Bitmap.DecodeToWidth(stream, Size);
    }

    private static Bitmap Save(Bitmap bitmap, string cachePath)
    {
        try
        {
            var temporary = cachePath + "." + Environment.CurrentManagedThreadId + ".tmp";
            bitmap.Save(temporary);
            File.Move(temporary, cachePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return bitmap;
    }

    private static async Task<string?> ReadSnippetAsync(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var buffer = new byte[6000];
            var read = await stream.ReadAsync(buffer);
            if (read == 0) return "";
            if (Array.IndexOf(buffer, (byte)0, 0, read) >= 0) return null; // binary
            var lines = Encoding.UTF8.GetString(buffer, 0, read).Replace("\r", "").Replace("\t", "  ").Split('\n').Take(11)
                .Select(line => line.Length > 34 ? line[..34] : line);
            return string.Join('\n', lines);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static (string Label, Color Accent) Describe(FileEntry file) => file.Extension switch
    {
        ".xoarx" or ".zip" or ".tar" or ".gz" or ".xz" or ".bz2" or ".7z" or ".rar" or ".zst" => (Label(file), Color.Parse("#E0A030")),
        ".mp3" or ".wav" or ".flac" or ".ogg" or ".m4a" or ".opus" or ".aac" => (Label(file), Color.Parse("#B07CFF")),
        ".mp4" or ".mkv" or ".webm" or ".mov" or ".avi" => (Label(file), Color.Parse("#FF5A5F")),
        ".xml" or ".axaml" or ".xaml" or ".csproj" or ".html" or ".htm" => (Label(file), Color.Parse("#FF8A3D")),
        ".json" or ".yaml" or ".yml" or ".toml" => (Label(file), Color.Parse("#34D1E8")),
        ".cs" or ".rs" or ".py" or ".js" or ".c" or ".cpp" or ".h" or ".sh" => (Label(file), Color.Parse("#4ADE80")),
        ".pdf" or ".doc" or ".docx" or ".odt" or ".txt" or ".md" or ".rtf" => (Label(file), Color.Parse("#5B8CFF")),
        _ => (Label(file), Color.Parse("#9AA3B8"))
    };

    private static string Label(FileEntry file)
    {
        var text = file.Extension.TrimStart('.').ToUpperInvariant();
        return text.Length == 0 ? "FILE" : text.Length > 5 ? text[..5] : text;
    }

    /// <summary>Draws the fallback card (UI thread): a text snippet when there is one, otherwise a large type label.</summary>
    private static Bitmap DrawCard(FileEntry file, string? snippet)
    {
        var (label, accent) = Describe(file);
        var content = new Grid();
        if (!string.IsNullOrEmpty(snippet))
        {
            content.Children.Add(new TextBlock
            {
                Text = snippet, FontFamily = new FontFamily("monospace"), FontSize = 9.5, Foreground = new SolidColorBrush(Color.Parse("#B8BECE")),
                Margin = new Thickness(12, 14, 8, 8), TextWrapping = TextWrapping.NoWrap, LineHeight = 12.5
            });
        }
        else
        {
            content.Children.Add(new TextBlock
            {
                Text = label, FontSize = label.Length > 3 ? 34 : 44, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(accent),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
        }
        content.Children.Add(new Border
        {
            Background = new SolidColorBrush(accent), CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 8, 8),
            IsVisible = !string.IsNullOrEmpty(snippet),
            Child = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#14110A")) }
        });
        content.Children.Add(new Border { Height = 4, VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(accent) });
        var card = new Border
        {
            Width = Size, Height = Size * 3 / 4, ClipToBounds = true, CornerRadius = new CornerRadius(10),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#20202B"), 0), new GradientStop(Color.Parse("#14141B"), 1) }
            },
            BorderBrush = new SolidColorBrush(Color.Parse("#33333F")), BorderThickness = new Thickness(1), Child = content
        };
        card.Measure(new Size(Size, Size * 3 / 4));
        card.Arrange(new Rect(0, 0, Size, Size * 3 / 4));
        var target = new RenderTargetBitmap(new PixelSize(Size, Size * 3 / 4), new Vector(96, 96));
        target.Render(card);
        return target;
    }

    private static async Task<byte[]?> RunAsync(CancellationToken cancel, string executable, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            var errors = process.StandardError.ReadToEndAsync(cancel);
            using var output = new MemoryStream();
            var copy = process.StandardOutput.BaseStream.CopyToAsync(output, cancel);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(timeout.Token); await copy; await errors; }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
            return process.ExitCode == 0 && output.Length > 0 ? output.ToArray() : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    private static string Hash(string value) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(value)));
    private static void TryDelete(string path) { try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
}
