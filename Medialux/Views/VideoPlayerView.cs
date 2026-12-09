using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Medialux.Core;

namespace Medialux.Views;

/// <summary>Plays a video inside the viewer, with play/pause, seeking, speed and volume.</summary>
public sealed class VideoPlayerView : UserControl
{
    private readonly Image _screen = new() { Stretch = Stretch.Uniform };
    private readonly Button _play = new() { Content = "❚❚", Width = 40, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Slider _seek = new() { Minimum = 0, Maximum = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _time = new() { Foreground = Brushes.White, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _speed = new() { Width = 92, VerticalAlignment = VerticalAlignment.Center };
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 100, Value = 100, Width = 90, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _error = new()
    {
        Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap, MaxWidth = 420, IsVisible = false,
    };
    private readonly Button _external = new() { Content = "Play in another app", HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Grid _controls;
    private readonly DispatcherTimer _timer;

    private MpvPlayer? _player;
    private WriteableBitmap? _bitmap;
    private string? _path;
    private bool _updating;
    private int _framePosted;

    public VideoPlayerView()
    {
        foreach (var speed in new[] { 0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 2.0 })
            _speed.Items.Add(new ComboBoxItem { Content = speed.ToString("0.00") + "x", Tag = speed });
        _speed.SelectedIndex = 3;
        _play.Classes.Add("squareButton");
        _external.Classes.Add("squareButton");
        _play.Focusable = _seek.Focusable = _volume.Focusable = _speed.Focusable = false; // arrows and Space stay with the viewer

        _play.Click += (_, _) => TogglePause();
        _external.Click += (_, _) =>
        {
            if (_path != null) MediaGalleryService.OpenExternally(_path);
        };
        _seek.ValueChanged += (_, e) => { if (!_updating) _player?.SeekTo(e.NewValue); };
        _volume.ValueChanged += (_, e) => _player?.SetVolume(e.NewValue);
        _speed.SelectionChanged += (_, _) => ApplySpeed();
        _screen.Tapped += (_, _) => TogglePause();

        _controls = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto,Auto"), ColumnSpacing = 10, Margin = new Thickness(12, 6) };
        Control[] row = [_play, _seek, _time, _speed, _volume];
        for (var i = 0; i < row.Length; i++) { Grid.SetColumn(row[i], i); _controls.Children.Add(row[i]); }

        var bar = new Border { Background = new SolidColorBrush(Color.Parse("#CC111116")), Child = _controls };
        var fallback = new StackPanel { Spacing = 12, VerticalAlignment = VerticalAlignment.Center, Children = { _error, _external } };
        _external.IsVisible = false;

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(_screen);
        root.Children.Add(fallback);
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);
        Content = root;

        _screen.PropertyChanged += (_, e) => { if (e.Property == BoundsProperty) ResizeFrames(); };
        SizeChanged += (_, _) => ResizeFrames();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Refresh());
        _timer.Stop();
        DetachedFromVisualTree += (_, _) => Stop();
    }

    public void Play(string path)
    {
        Stop();
        _path = path;
        try
        {
            _player = new MpvPlayer();
        }
        catch (Exception e)
        {
            _error.Text = "Video playback needs libmpv (install the mpv package). " + e.Message;
            _error.IsVisible = _external.IsVisible = true;
            _controls.IsVisible = false;
            return;
        }
        _error.IsVisible = _external.IsVisible = false;
        _controls.IsVisible = true;
        _player.FrameReady += OnFrameReady;
        _player.SetVolume(_volume.Value);
        ApplySpeed();
        ResizeFrames();
        _player.Load(path);
        _timer.Start();
    }

    public void Stop()
    {
        _timer.Stop();
        if (_player != null)
        {
            _player.FrameReady -= OnFrameReady;
            _player.Dispose();
            _player = null;
        }
        _screen.Source = null;
        _bitmap?.Dispose();
        _bitmap = null;
    }

    public void Pause()
    {
        if (_player != null) _player.Paused = true;
        Refresh();
    }

    public void TogglePause()
    {
        if (_player == null) return;
        if (_player.Ended) { _player.SeekTo(0); _player.Paused = false; }
        else _player.Paused = !_player.Paused;
        Refresh();
    }

    private void ApplySpeed()
    {
        if (_speed.SelectedItem is ComboBoxItem { Tag: double speed }) _player?.SetSpeed(speed);
    }

    // Frames are rendered at the on-screen pixel size.
    private void ResizeFrames()
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var width = Bounds.Width;
        var height = Bounds.Height - 44; // the control bar
        if (width > 0 && height > 0) _player?.Resize((int)(width * scale), (int)(height * scale));
    }

    private void OnFrameReady()
    {
        // At most one frame waits for the UI thread; later ones are picked up by it.
        if (Interlocked.Exchange(ref _framePosted, 1) == 0)
            Dispatcher.UIThread.Post(ShowFrame, DispatcherPriority.Render);
    }

    private unsafe void ShowFrame()
    {
        Interlocked.Exchange(ref _framePosted, 0);
        _player?.ReadFrame((source, width, height) =>
        {
            if (_bitmap == null || _bitmap.PixelSize.Width != width || _bitmap.PixelSize.Height != height)
            {
                _screen.Source = null;
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            }
            using (var target = _bitmap.Lock())
                for (var y = 0; y < height; y++)
                    Buffer.MemoryCopy((byte*)source + (long)y * width * 4, (byte*)target.Address + (long)y * target.RowBytes,
                        target.RowBytes, width * 4);
        });
        if (_screen.Source != _bitmap) _screen.Source = _bitmap;
        _screen.InvalidateVisual();
    }

    private void Refresh()
    {
        if (_player == null) return;
        var duration = _player.Duration;
        var position = _player.Position;
        _updating = true;
        _seek.Maximum = Math.Max(duration, 1);
        _seek.Value = Math.Min(position, _seek.Maximum);
        _updating = false;
        _time.Text = $"{Format(position)} / {Format(duration)}";
        _play.Content = _player.Paused || _player.Ended ? "▶" : "❚❚";
    }

    private static string Format(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
