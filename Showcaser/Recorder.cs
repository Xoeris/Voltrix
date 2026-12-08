using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>What <c>--render-&lt;quality&gt;-&lt;fps&gt;-audio|mute</c> asks for.</summary>
internal sealed record RenderJob(int Width, int Height, int Fps, string? Audio, float AudioStart, string Output, bool Splits)
{
    public const string Usage =
        "Render to a video file:\n" +
        "  --render-<quality>-<fps>-audio \"/path/to/audio\" [--start-<seconds>] --output \"/path/to/folder-or-file.mp4\"\n" +
        "  --render-<quality>-<fps>-mute --output \"/path/to/folder-or-file.mp4\"\n" +
        "  quality: 720p, 1080p, 1440p (or 2k), 4k    fps: 1-240    --start-34 begins the audio 34 s in (default 0)\n" +
        "  --splits    one file per scene, in a new folder";

    /// <summary>Null when no render was asked for; throws <see cref="ArgumentException"/> on a bad request.</summary>
    public static RenderJob? Parse(string[] args)
    {
        var at = Array.FindIndex(args, a => a.StartsWith("--render", StringComparison.Ordinal));
        if (at < 0) return null;
        var match = Regex.Match(args[at], "^--render-(720p|1080p|1440p|2k|4k)-([0-9]{1,3})-(audio|mute)$", RegexOptions.IgnoreCase);
        if (!match.Success) throw new ArgumentException($"Unknown render option '{args[at]}'.");
        var (width, height) = match.Groups[1].Value.ToLowerInvariant() switch
        {
            "720p" => (1280, 720), "1080p" => (1920, 1080), "4k" => (3840, 2160), _ => (2560, 1440),
        };
        var fps = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
        if (fps is < 1 or > 240) throw new ArgumentException("The frame rate must be between 1 and 240.");

        string? audio = null;
        if (match.Groups[3].Value.Equals("audio", StringComparison.OrdinalIgnoreCase))
        {
            if (at + 1 >= args.Length || args[at + 1].StartsWith("--")) throw new ArgumentException("Give the audio file after the render option, or use -mute.");
            audio = Path.GetFullPath(args[at + 1]);
            if (!File.Exists(audio)) throw new ArgumentException($"Audio file not found: {audio}");
        }

        var start = 0f;
        if (args.FirstOrDefault(a => a.StartsWith("--start-", StringComparison.Ordinal)) is { } from &&
            (!float.TryParse(from["--start-".Length..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out start)))
            throw new ArgumentException($"'{from}' is not a start time; use for example --start-34.");

        var o = Array.IndexOf(args, "--output");
        if (o < 0 || o + 1 >= args.Length) throw new ArgumentException("--output \"/path\" is required.");
        var output = Path.GetFullPath(args[o + 1]);
        if (!output.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            output = Path.Combine(output, $"Voltrix-Showcase-{(args.Contains("--v2") ? "V2-" : args.Contains("--v3") ? "V3-" : "")}{match.Groups[1].Value.ToLowerInvariant()}-{fps}-{DateTime.Now:yyyyMMdd-HHmmss}.mp4");
        var splits = args.Contains("--splits");
        if (splits)
        {
            // The name becomes a folder holding one video per scene.
            output = output[..^4];
            if (File.Exists(output) || Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
                throw new ArgumentException($"Output folder already has files: {output}");
        }
        else if (File.Exists(output)) throw new ArgumentException($"Output already exists: {output}");
        return new RenderJob(width, height, fps, audio, start, output, splits);
    }
}

/// <summary>Draws the film frame by frame at the requested size and feeds it to ffmpeg. Runs on the render thread.</summary>
internal sealed class Recorder : IDisposable
{
    private readonly RenderJob _job;
    private readonly Film _film;
    private readonly int _total;
    /// <summary>The files to write and the frames each one holds: the whole film, or one per scene.</summary>
    private readonly (string Path, int First, int End)[] _parts;
    private int _part;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly SKBitmap _pixels;
    private readonly byte[] _buffer;
    private SKSurface? _surface;
    private Process? _ffmpeg;
    private int _frame;
    private double _reported;

    public Recorder(RenderJob job, Film film)
    {
        (_job, _film) = (job, film);
        film.Detail = Math.Max(1, job.Width / Film.W);
        _total = (int)Math.Ceiling(film.Duration * job.Fps);
        int FrameAt(float seconds) => Math.Min(_total, (int)Math.Ceiling(seconds * job.Fps - 1e-3f));
        _parts = job.Splits
            ? film.Segments().Select(s => (Path.Combine(job.Output, s.Name + ".mp4"), FrameAt(s.Start), FrameAt(s.End)))
                .Where(p => p.Item3 > p.Item2).ToArray()
            : new[] { (job.Output, 0, _total) };
        // Rounding must not leave a frame behind at the very end.
        _parts[^1].End = _total;
        _pixels = new SKBitmap(new SKImageInfo(job.Width, job.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        _buffer = new byte[_pixels.ByteCount];
    }

    public bool Finished { get; private set; }
    private string Partial => _parts[_part].Path[..^4] + ".part.mp4";
    public float Time => _frame / (float)_job.Fps;

    /// <summary>Renders frames for a short slice, then returns so the window can show progress.</summary>
    public void Step(GRContext? gpu)
    {
        if (Finished) return;
        var info = _pixels.Info;
        _surface ??= (gpu is null ? null : SKSurface.Create(gpu, true, info)) ?? SKSurface.Create(info);
        var slice = Stopwatch.StartNew();
        do
        {
            _ffmpeg ??= Start();
            var c = _surface.Canvas;
            c.Save();
            c.Clear(SKColors.Black);
            c.Scale(_job.Width / Film.W);
            c.ClipRect(new SKRect(0, 0, Film.W, Film.H));
            _film.Draw(c, Time, gpu);
            c.Restore();
            c.Flush();
            if (!_surface.ReadPixels(info, _pixels.GetPixels(), _pixels.RowBytes, 0, 0))
                throw new InvalidOperationException("Could not read the rendered frame.");
            Marshal.Copy(_pixels.GetPixels(), _buffer, 0, _buffer.Length);
            _ffmpeg.StandardInput.BaseStream.Write(_buffer);
            _frame++;
            if (_frame >= _parts[_part].End) FinishPart();
        } while (_frame < _total && slice.ElapsedMilliseconds < 100);

        if (_watch.Elapsed.TotalSeconds - _reported >= 5 || _frame >= _total)
        {
            _reported = _watch.Elapsed.TotalSeconds;
            var left = _watch.Elapsed.TotalSeconds / _frame * (_total - _frame);
            Console.WriteLine($"rendered {_frame}/{_total} frames ({100 * _frame / _total}%), about {left / 60:0.0} min left");
        }
        if (_frame >= _total)
        {
            Finished = true;
            Console.WriteLine($"saved {_job.Output} ({_watch.Elapsed.TotalMinutes:0.0} min)");
        }
    }

    private Process Start()
    {
        var (path, first, end) = _parts[_part];
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardInput = true, UseShellExecute = false };
        void Add(params string[] values) { foreach (var v in values) start.ArgumentList.Add(v); }
        var seconds = ((end - first) / (double)_job.Fps).ToString("0.###", CultureInfo.InvariantCulture);
        Add("-hide_banner", "-loglevel", "error", "-y",
            "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{_job.Width}x{_job.Height}", "-r", _job.Fps.ToString(), "-i", "-");
        if (_job.Audio is { } audio)
            // A short track is padded with silence so the video is never cut off.
            // Each scene's file carries the stretch of music that plays under it.
            Add("-ss", (_job.AudioStart + first / (double)_job.Fps).ToString("0.###", CultureInfo.InvariantCulture), "-i", audio,
                "-map", "0:v:0", "-map", "1:a:0", "-af", "apad", "-c:a", "aac", "-b:a", "256k");
        Add("-t", seconds, "-c:v", "libx264", "-preset", "medium", "-crf", "18", "-pix_fmt", "yuv420p", "-movflags", "+faststart", Partial);
        Console.WriteLine($"rendering {_job.Width}x{_job.Height} at {_job.Fps} fps to {path}");
        return Process.Start(start) ?? throw new InvalidOperationException("ffmpeg did not start.");
    }

    private void FinishPart()
    {
        _ffmpeg!.StandardInput.Close();
        _ffmpeg.WaitForExit();
        if (_ffmpeg.ExitCode != 0) throw new InvalidOperationException($"ffmpeg failed with code {_ffmpeg.ExitCode}.");
        File.Move(Partial, _parts[_part].Path);
        _ffmpeg.Dispose();
        _ffmpeg = null;
        if (_part < _parts.Length - 1) _part++;
    }

    /// <summary>Stops an unfinished render and removes its partial file.</summary>
    public void Dispose()
    {
        if (!Finished && _ffmpeg is not null)
        {
            try { _ffmpeg.Kill(); _ffmpeg.WaitForExit(); } catch (InvalidOperationException) { }
            if (File.Exists(Partial)) File.Delete(Partial);
            Console.WriteLine("render cancelled");
        }
    }
}
