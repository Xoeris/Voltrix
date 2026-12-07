using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using SkiaSharp;

namespace Voltrix.Showcaser;

/// <summary>Plays the film at display refresh rate. Space pauses, ←/→ seek, R restarts, F fullscreen, Esc quits.</summary>
internal sealed class ShowcaseWindow : Window
{
    private readonly FilmView _view;

    public ShowcaseWindow(Film film)
    {
        Title = "Voltrix Showcaser";
        Width = 1280;
        Height = 720;
        Background = Brushes.Black;
        Content = _view = new FilmView(film, Program.Render is { } job ? new Recorder(job, film) : null, Close);
        if (Program.Render is not null) Title = "Voltrix Showcaser: rendering (close to cancel)";
        Closed += (_, _) => _view.Silence();
        if (Program.StartFullscreen) WindowState = WindowState.FullScreen;
        DoubleTapped += (_, _) => ToggleFullscreen();
    }

    private void ToggleFullscreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.Space: _view.TogglePause(); break;
            case Key.Left: _view.Seek(-3); break;
            case Key.Right: _view.Seek(3); break;
            case Key.R: _view.Seek(-1e6f); break;
            case Key.F or Key.F11: ToggleFullscreen(); break;
            case Key.Escape: Close(); break;
        }
    }

    private sealed class FilmView : Control
    {
        private readonly Film _film;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private float _offset;
        private volatile bool _warm;
        private readonly Music _music = new();
        private bool _silenced;

        private readonly Recorder? _recorder;
        private readonly Action _done;

        public FilmView(Film film, Recorder? recorder, Action done) => (_film, _recorder, _done) = (film, recorder, done);

        private float Time
        {
            get
            {
                var t = _offset + (float)_clock.Elapsed.TotalSeconds;
                return Program.LoopPlayback ? t % _film.Duration : Math.Min(t, _film.Duration);
            }
        }

        public void TogglePause()
        {
            if (_clock.IsRunning) _clock.Stop();
            else _clock.Start();
        }

        public void Seek(float seconds)
        {
            var target = Math.Clamp(Time + seconds, 0, _film.Duration);
            _offset = target - (float)_clock.Elapsed.TotalSeconds;
            InvalidateVisual();
        }

        protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
        {
            base.OnAttachedToVisualTree(e);
            Tick(default);
        }

        public void Silence()
        {
            _silenced = true;
            _music.Dispose();
            if (_recorder is not null)
                lock (_recorder) _recorder.Dispose();
        }

        private void Tick(TimeSpan _)
        {
            if (_silenced) return;
            if (_recorder is { Finished: true })
            {
                _done();
                return;
            }
            var now = Time;
            if (_warm && _recorder is null) _music.Follow(now, _clock.IsRunning && now < _film.Duration);
            InvalidateVisual();
            TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Tick);
        }

        public override void Render(DrawingContext context) =>
            context.Custom(new Frame(_film, _warm ? Time : 0, new Rect(Bounds.Size), Warm, _recorder));

        /// <summary>Runs once on the render thread before playback; the clock starts afterwards.</summary>
        private void Warm(GRContext? gpu)
        {
            if (_warm) return;
            _film.Warm(gpu);
            _clock.Restart();
            _warm = true;
        }

        /// <summary>Frame pacing report, enabled with SHOWCASER_FPS=1.</summary>
        private static class Meter
        {
            private static readonly bool Enabled = Environment.GetEnvironmentVariable("SHOWCASER_FPS") == "1";
            private static readonly Stopwatch Watch = new();
            private static int _frames;
            private static double _last, _worst;

            private static bool _said;

            public static void Alive(bool gpu)
            {
                if (!Enabled || _said) return;
                _said = true;
                Console.WriteLine($"alive gpu {gpu}");
            }

            public static void Frame(bool gpu, float film)
            {
                if (!Enabled) return;
                if (!Watch.IsRunning) Watch.Start();
                var now = Watch.Elapsed.TotalSeconds;
                if (_frames > 0) _worst = Math.Max(_worst, now - _last);
                if (_frames > 0 && film > .1f && now - _last > .028) Console.WriteLine($"slow {(now - _last) * 1000:0} ms at {film:0.00}");
                _last = now;
                _frames++;
                if (now < 4) return;
                Console.WriteLine($"fps {_frames / now:0} worst {_worst * 1000:0} ms gpu {gpu}");
                Watch.Restart();
                _frames = 0;
                _worst = 0;
            }
        }

        private sealed class Frame(Film film, float time, Rect bounds, Action<GRContext?> warm, Recorder? recorder) : ICustomDrawOperation
        {
            public Rect Bounds => bounds;
            public bool HitTest(Point p) => false;
            public bool Equals(ICustomDrawOperation? other) => false;
            public void Dispose() { }

            public void Render(ImmediateDrawingContext context)
            {
                if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
                using var lease = feature.Lease();
                var c = lease.SkCanvas;
                try { warm(lease.GrContext); }
                catch (Exception ex) { Console.WriteLine("error warm: " + ex); throw; }
                Meter.Alive(lease.GrContext is not null);
                var shown = time;
                if (recorder is not null)
                {
                    // The window previews the frame the file has just reached.
                    lock (recorder)
                    {
                        try { recorder.Step(lease.GrContext); }
                        catch (Exception ex)
                        {
                            Console.WriteLine("error: render failed: " + ex.Message);
                            recorder.Dispose();
                            Environment.Exit(1);
                        }
                        shown = recorder.Time;
                    }
                }
                var scale = (float)Math.Min(bounds.Width / Film.W, bounds.Height / Film.H);
                c.Save();
                c.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
                c.Clear(SKColors.Black);
                c.Translate((float)(bounds.Width - Film.W * scale) / 2, (float)(bounds.Height - Film.H * scale) / 2);
                c.Scale(scale);
                c.ClipRect(new SKRect(0, 0, Film.W, Film.H));
                film.Draw(c, shown, lease.GrContext);
                Meter.Frame(lease.GrContext is not null, time);
                c.Restore();
            }
        }
    }
}
