using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Voltrix.Shared;

/// <summary>Small, looped video avatar rendered into an Avalonia image.</summary>
public sealed class ProfileArtworkPlayer : IDisposable
{
    private const int FrameWidth = 128;
    private const int FrameHeight = 128;
    private readonly Image _target;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Process _decoder;
    private readonly WriteableBitmap _frame;

    public ProfileArtworkPlayer(Image target, string path)
    {
        _target = target;
        _frame = new WriteableBitmap(new PixelSize(FrameWidth, FrameHeight), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        _target.Source = _frame;
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2", "-re", "-stream_loop", "-1", "-i", path, "-an", "-vf", "fps=15,scale=128:128:force_original_aspect_ratio=decrease,pad=128:128:(ow-iw)/2:(oh-ih)/2", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" })
            start.ArgumentList.Add(argument);
        _decoder = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffmpeg for profile animation.");
        _ = _decoder.StandardError.ReadToEndAsync();
        _ = ReadFramesAsync();
    }

    private async Task ReadFramesAsync()
    {
        var bytes = new byte[FrameWidth * FrameHeight * 4];
        try
        {
            var output = _decoder.StandardOutput.BaseStream;
            while (!_lifetime.IsCancellationRequested)
            {
                await output.ReadExactlyAsync(bytes, _lifetime.Token);
                using (var locked = _frame.Lock())
                    for (var row = 0; row < FrameHeight; row++)
                        Marshal.Copy(bytes, row * FrameWidth * 4, IntPtr.Add(locked.Address, row * locked.RowBytes), FrameWidth * 4);
                Dispatcher.UIThread.Post(_target.InvalidateVisual, DispatcherPriority.Render);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException) { }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        try { if (!_decoder.HasExited) _decoder.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        _decoder.Dispose();
        _frame.Dispose();
        _lifetime.Dispose();
    }
}
