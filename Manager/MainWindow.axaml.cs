using Avalonia.Styling;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Globalization;
using VoltLck;

namespace VoltMgr;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly bool _directManager;
    private bool _busy;
    private Bitmap? _wallpaper;
    private Process? _wallpaperDecoder;
    private volatile bool _wallpaperAnimationPaused;
    private Bitmap? _profileArtwork;
    private Voltrix.Shared.ProfileArtworkPlayer? _profileArtworkPlayer;
    private CancellationTokenSource? _profileArtworkLoad;
    private Voltrix.Shared.MediaPlaybackCardController? _mediaPlayback;

    public int DisplayIndex { get; }

    // The selector is one window per monitor in one process. Signing in on any of them starts the desktop once for the
    // whole session, and every other selector window must follow (fade out and close) instead of staying on "Session".
    private static int _sessionStartRequested;
    private static event Action<MainWindow>? SessionStarted;

    private void OnSessionStartedElsewhere(MainWindow origin)
    {
        if (ReferenceEquals(origin, this)) return;
        Dispatcher.UIThread.Post(async () =>
        {
            try { await FadeOutAndCloseAsync(); }
            catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException) { }
        });
    }

    private async Task FadeOutAndCloseAsync()
    {
        // Wait for Desktop to publish its first shell state before fading.
        var frameDirectory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (!string.IsNullOrWhiteSpace(frameDirectory))
        {
            var readyDeadline = DateTime.UtcNow.AddSeconds(10);
            while (!File.Exists(Path.Combine(frameDirectory, "desktop-ready")) && DateTime.UtcNow < readyDeadline)
                await Task.Delay(30);
        }
        await Task.Delay(250);
        // Animate actual client pixels; native Window opacity can be ignored on Wayland and an opaque Window
        // background hides Desktop.
        TransparencyLevelHint = new[] { Avalonia.Controls.WindowTransparencyLevel.Transparent };
        Background = Avalonia.Media.Brushes.Transparent;
        DesktopRoot.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(500), Easing = new CubicEaseOut() }
        };
        DesktopRoot.Opacity = 0;
        await Task.Delay(520);
        Close();
    }

    public MainWindow(int displayIndex = 0)
    {
        InitializeComponent();
        WireCinematicMotion();
        if (Environment.GetCommandLineArgs().Contains("--preview"))
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        SessionStarted += OnSessionStartedElsewhere;
        Closed += (_, _) => SessionStarted -= OnSessionStartedElsewhere;
        _mediaPlayback = new Voltrix.Shared.MediaPlaybackCardController(MediaCard, MediaArtwork, MediaFallback,
            MediaTitle, MediaArtist, MediaStatus, MediaPlayPause, MediaPrevious, MediaNext,
            isPlaying => MediaPlayPauseIcon.Source = $"avares://VoltMgr/Assets/media-controls/{(isPlaying ? "xoeris_pause.svg" : "xoeris_play.svg")}");
        CurrentUserLabel.Text = Environment.UserName;
        LoadUserPreviewCards();
        // Keep the selector's window chrome disabled even if the initial
        // xdg-decoration configure arrives before the compositor recognizes
        // this surface by its Voltrix Session title.
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        DisplayIndex = displayIndex;
        _directManager = Environment.GetEnvironmentVariable("VOLTRIX_SESSION_MANAGER") == "1";
        Title = $"Voltrix Session [{displayIndex}]";
        SessionPicker.ItemsSource = _directManager
            ? new[] { new DesktopSession("voltrix", "Voltrix", "", "Voltrix") }
            : Array.Empty<DesktopSession>();
        if (SessionPicker.ItemCount > 0) SessionPicker.SelectedIndex = 0;
        _clock.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clock.Start();
        // Match the Desktop shell: the compositor positions this undecorated
        // surface to the output bounds instead of making the client enter its
        // fullscreen state (which can expose fullscreen chrome on hover).
        WindowState = WindowState.Normal;
        if (_directManager)
        {
            UsernameInput.Text = Environment.UserName;
            UsernameInput.IsEnabled = true;
            SignInButton.Content = "Unlock and continue  →";
            StatusLabel.Text = "Enter your password to start Voltrix.";
        }
        else
        {
            StatusLabel.Text = "Preview mode · Start through the Voltrix session service to sign in.";
            SignInButton.IsEnabled = false;
        }
        Opened += (_, _) =>
        {
            try { if (_directManager) PasswordInput.Focus(); else UsernameInput.Focus(); }
            catch (InvalidOperationException) { }
            _ = LoadWallpaperSafelyAsync();
            _ = FadeStartupSplashSafelyAsync();
            _mediaPlayback.Start();
        };
        Closed += (_, _) => { _clock.Stop(); _lifetime.Cancel(); _profileArtworkLoad?.Cancel(); StopWallpaperDecoder(); _wallpaper?.Dispose(); _profileArtwork?.Dispose(); _profileArtworkPlayer?.Dispose(); _mediaPlayback?.Dispose(); };
    }

    private void UpdateClock()
    {
        var now = Voltrix.Shared.SystemTime.Now;
        var is24 = Voltrix.Shared.SystemTime.Is24Hour;
        HourText.Text = now.ToString(is24 ? "HH" : "hh");
        MinuteText.Text = now.ToString("mm");
        AmPmText.Text = now.ToString("tt");
        AmPmText.IsVisible = !is24;
        DateLabel.Text = now.ToString("dddd • d MMM").ToUpperInvariant();
    }

    private void UsernameInput_TextChanged(object? sender, TextChangedEventArgs e)
    {
        _profileArtworkLoad?.Cancel();
        _profileArtworkLoad?.Dispose();
        var load = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _profileArtworkLoad = load;
        _ = LoadSessionProfileArtworkAsync(UsernameInput.Text?.Trim() ?? "", load.Token);
    }

    private async Task LoadSessionProfileArtworkAsync(string username, CancellationToken cancellationToken)
    {
        try
        {
            // Wait for typing to pause so each character does not launch a
            // separate account lookup or image decode on the selector thread.
            await Task.Delay(250, cancellationToken);
            if (string.IsNullOrWhiteSpace(username) || username.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))) return;
            using var lookup = Process.Start(new ProcessStartInfo("id")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "-u", username }
            });
            if (lookup is null) return;
            var uidOutput = lookup.StandardOutput.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try { await lookup.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                try { if (!lookup.HasExited) lookup.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                throw;
            }
            var uidText = (await uidOutput).Trim();
            if (lookup.ExitCode != 0 || !uint.TryParse(uidText, out var uid)) return;
            var config = Path.Combine(Path.GetTempPath(), $"voltrix-profile-{uid}", "profile.json");
            if (!File.Exists(config)) return;
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(config, cancellationToken));
            var mode = document.RootElement.TryGetProperty("mode", out var modeValue) ? modeValue.GetString() : "drawable";
            var path = document.RootElement.TryGetProperty("value", out var value) ? value.GetString() : null;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            if (mode == "animation")
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (cancellationToken.IsCancellationRequested) return;
                    _profileArtwork?.Dispose();
                    _profileArtwork = null;
                    _profileArtworkPlayer?.Dispose();
                    _profileArtworkPlayer = new Voltrix.Shared.ProfileArtworkPlayer(SessionProfileArtwork, path);
                    SessionProfileArtwork.IsVisible = true;
                    SessionProfileFallback.IsVisible = false;
                });
                return;
            }
            var bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, 128);
            }, cancellationToken);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested) { bitmap.Dispose(); return; }
                _profileArtworkPlayer?.Dispose();
                _profileArtworkPlayer = null;
                _profileArtwork?.Dispose();
                _profileArtwork = bitmap;
                SessionProfileArtwork.Source = bitmap;
                SessionProfileArtwork.IsVisible = true;
                SessionProfileFallback.IsVisible = false;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException) { }
    }

    private void Restart_Click(object? sender, RoutedEventArgs e) => _ = RequestPowerActionAsync("reboot");

    private void Shutdown_Click(object? sender, RoutedEventArgs e) => _ = RequestPowerActionAsync("poweroff");

    private async Task RequestPowerActionAsync(string action)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("systemctl")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                ArgumentList = { action }
            });
            if (process is null) throw new InvalidOperationException("Could not start the system power action.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0)
            {
                var details = (await error).Trim();
                StatusLabel.Text = string.IsNullOrEmpty(details) ? $"Could not {action} the system. Check power permissions." : details;
            }
            else _ = await output;
        }
        catch (Exception ex)
        {
            StatusLabel.Text = ex is OperationCanceledException ? "Power action timed out." : ex.Message;
        }
    }

    private async Task LoadWallpaperAsync()
    {
        var configPath = Environment.GetEnvironmentVariable("VOLTRIX_SESSION_WALLPAPER_CONFIG");
        if (string.IsNullOrWhiteSpace(configPath))
        {
            var durable = Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "voltrix", "session-wallpaper", "config.json");
            if (File.Exists(durable)) configPath = durable;
        }
        if (string.IsNullOrWhiteSpace(configPath))
            configPath = Directory.EnumerateDirectories(Path.GetTempPath(), "voltrix-session-wallpaper-*")
                .Select(directory => Path.Combine(directory, "config.json"))
                .Where(File.Exists)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
        {
            var runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(runtimeDirectory))
            {
                var runtimeConfig = Path.Combine(runtimeDirectory, "voltrix-session-wallpaper.json");
                if (File.Exists(runtimeConfig)) configPath = runtimeConfig;
            }
        }
        string? mode = null;
        string? value = null;
        try
        {
            if (File.Exists(configPath))
            {
                using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath, _lifetime.Token));
                mode = config.RootElement.TryGetProperty("mode", out var m) ? m.GetString() : null;
                value = config.RootElement.TryGetProperty("value", out var v) ? v.GetString() : null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException) { }

        if (mode == "color" && value is not null && Color.TryParse(value, out var color))
        {
            Background = new SolidColorBrush(color);
            return;
        }
        if (mode == "animation" && value is { Length: > 0 } video && File.Exists(video))
        {
            await PlayWallpaperVideoAsync(video, configPath);
            return;
        }

        var path = mode == "drawable" ? value : null;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            path = Environment.GetEnvironmentVariable("VOLTRIX_SESSION_WALLPAPER_IMAGE");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            var bitmap = await Task.Run(() => { using var stream = File.OpenRead(path); return Bitmap.DecodeToWidth(stream, 1920); }, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) { bitmap.Dispose(); return; }
            _wallpaper = bitmap;
            Wallpaper.Source = bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException) { }
    }

    private async Task LoadWallpaperSafelyAsync()
    {
        try { await LoadWallpaperAsync(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!_lifetime.IsCancellationRequested)
                StatusLabel.Text = $"Wallpaper unavailable: {ex.Message}";
        }
    }

    private async Task FadeStartupSplashSafelyAsync()
    {
        try { await FadeStartupSplashAsync(); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private async Task PlayWallpaperVideoAsync(string path, string? pauseConfigPath)
    {
        using var pauseMonitor = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var pauseMonitorTask = MonitorWallpaperPauseAsync(pauseConfigPath, pauseMonitor.Token);
        try
        {
            var (width, height) = await ProbeWallpaperVideoSizeAsync(path);
            var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2", "-re", "-stream_loop", "-1", "-i", path, "-an", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }) start.ArgumentList.Add(arg);
            _wallpaperDecoder = Process.Start(start);
            if (_wallpaperDecoder is null) return;
            // Keep ffmpeg's pipe from filling up if a video decoder emits
            // warnings while the wallpaper loops for the lifetime of the selector.
            _ = _wallpaperDecoder.StandardError.ReadToEndAsync();
            var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
            _wallpaper = bitmap;
            Wallpaper.Source = bitmap;
            var frame = new byte[width * height * 4];
            var output = _wallpaperDecoder.StandardOutput.BaseStream;
            while (!_lifetime.IsCancellationRequested)
            {
                // Stop consuming FFmpeg's pipe while paused. Backpressure then
                // stalls decoding at the current frame without spending CPU.
                if (_wallpaperAnimationPaused)
                {
                    await Task.Delay(80, _lifetime.Token);
                    continue;
                }
                await output.ReadExactlyAsync(frame, _lifetime.Token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    using (var locked = bitmap.Lock())
                    {
                        var stride = locked.RowBytes;
                        if (stride == width * 4) Marshal.Copy(frame, 0, locked.Address, frame.Length);
                        else for (var y = 0; y < height; y++) Marshal.Copy(frame, y * width * 4, locked.Address + y * stride, width * 4);
                    }
                    Wallpaper.InvalidateVisual();
                });
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException) { }
        finally
        {
            pauseMonitor.Cancel();
            try { await pauseMonitorTask; }
            catch (OperationCanceledException) { }
            StopWallpaperDecoder();
        }
    }

    private async Task MonitorWallpaperPauseAsync(string? configPath, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(configPath))
                {
                    using var config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath, cancellationToken));
                    _wallpaperAnimationPaused = config.RootElement.TryGetProperty("paused", out var paused) && paused.GetBoolean();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or OperationCanceledException) { }
            await Task.Delay(180, cancellationToken);
        }
    }

    private async Task<(int Width, int Height)> ProbeWallpaperVideoSizeAsync(string path)
    {
        var start = new ProcessStartInfo("ffprobe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var arg in new[] { "-v", "error", "-select_streams", "v:0", "-show_entries", "stream=width,height", "-of", "csv=s=x:p=0", path })
            start.ArgumentList.Add(arg);

        using var probe = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffprobe");
        var stdout = probe.StandardOutput.ReadToEndAsync();
        _ = probe.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        await probe.WaitForExitAsync(timeout.Token);
        var dimensions = (await stdout).Trim().Split('x');
        if (probe.ExitCode != 0 || dimensions.Length != 2 ||
            !int.TryParse(dimensions[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width) ||
            !int.TryParse(dimensions[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height) ||
            width <= 0 || height <= 0)
            throw new InvalidOperationException("Could not read live wallpaper video dimensions");
        _ = checked(width * height * 4);
        return (width, height);
    }

    private void StopWallpaperDecoder()
    {
        try { if (_wallpaperDecoder is { HasExited: false } decoder) decoder.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        _wallpaperDecoder?.Dispose();
        _wallpaperDecoder = null;
    }

    private void Session_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!LoginCard.IsVisible && (e.Key == Key.Enter || e.Key == Key.Space))
        {
            e.Handled = true;
            ContinueCurrent_Click(sender, new RoutedEventArgs());
        }
    }

    private void Input_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SignInButton.IsEnabled) { e.Handled = true; _ = SignInAsync(); }
    }

    private async void ContinueCurrent_Click(object? sender, RoutedEventArgs e)
    {
        if (LoginCard.IsVisible) { PasswordInput.Focus(); return; }
        UsernameInput.Text = Environment.UserName;
        var scale = new Avalonia.Media.ScaleTransform(0.92, 0.92);
        var translate = new Avalonia.Media.TranslateTransform(0, 20);
        var group = new Avalonia.Media.TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        LoginCard.RenderTransformOrigin = RelativePoint.Center;
        LoginCard.RenderTransform = group;
        LoginCard.Transitions = null;
        LoginCard.Opacity = 0;
        LoginCard.IsVisible = true;
        PasswordInput.Focus();
        await Task.Delay(16);
        var dur = TimeSpan.FromMilliseconds(260);
        var ease = new CubicEaseOut();
        scale.Transitions = new Transitions
        {
            new DoubleTransition { Property = Avalonia.Media.ScaleTransform.ScaleXProperty, Duration = dur, Easing = ease },
            new DoubleTransition { Property = Avalonia.Media.ScaleTransform.ScaleYProperty, Duration = dur, Easing = ease }
        };
        translate.Transitions = new Transitions
        {
            new DoubleTransition { Property = Avalonia.Media.TranslateTransform.YProperty, Duration = dur, Easing = ease }
        };
        LoginCard.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = dur, Easing = ease }
        };
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
        translate.Y = 0;
        LoginCard.Opacity = 1;
    }

    private async void OtherUser_Click(object? sender, RoutedEventArgs e)
    {
        if (LoginCard.IsVisible)
        {
            var dur = TimeSpan.FromMilliseconds(200);
            var ease = new CubicEaseOut();
            LoginCard.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = dur, Easing = ease }
            };
            if (LoginCard.RenderTransform is Avalonia.Media.TransformGroup grp)
            {
                foreach (var child in grp.Children)
                {
                    if (child is Avalonia.Media.ScaleTransform s) { s.ScaleX = 0.94; s.ScaleY = 0.94; }
                    else if (child is Avalonia.Media.TranslateTransform t) { t.Y = 14; }
                }
            }
            LoginCard.Opacity = 0;
            await Task.Delay(210);
            LoginCard.IsVisible = false;
        }
        StatusLabel.Text = "Choose a user or enter an account name. Current session: " + Environment.UserName + ".";
        UserPreviewCards.Focus();
    }

    private async Task LoadVideoPreviewAsync(Grid preview, string path)
    {
        try
        {
            var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var arg in new[] { "-nostdin", "-loglevel", "error", "-i", path, "-frames:v", "1", "-vf", "scale=440:-1", "-f", "image2pipe", "-vcodec", "png", "pipe:1" }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process is null) return;
            _ = process.StandardError.ReadToEndAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            using var buffer = new MemoryStream();
            try
            {
                await process.StandardOutput.BaseStream.CopyToAsync(buffer, timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                if (process.ExitCode != 0 || buffer.Length == 0 || _lifetime.IsCancellationRequested) return;
                buffer.Position = 0;
                var bitmap = new Bitmap(buffer);
                preview.Children.Insert(0, new Image { Source = bitmap, Stretch = Stretch.UniformToFill });
                Closed += (_, _) => bitmap.Dispose();
            }
            finally { if (!process.HasExited) process.Kill(true); }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private void LoadUserPreviewCards()
    {
        try
        {
            var users = File.ReadAllLines("/etc/passwd")
                .Select(line => line.Split(':'))
                .Where(fields => fields.Length >= 7 && int.TryParse(fields[2], out var uid) && uid >= 1000 && uid < 65534 && fields[5].StartsWith("/home/"))
                .OrderBy(fields => fields[0] == Environment.UserName ? 0 : 1);
            foreach (var fields in users)
            {
                var username = fields[0];
                var preview = new Grid { Height = 130, Background = new SolidColorBrush(Color.Parse("#000000")) };
                try
                {
                    var configDirectory = username == Environment.UserName
                        ? Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ?? Path.Combine(fields[5], ".config")
                        : Path.Combine(fields[5], ".config");
                    using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(configDirectory, "voltrix", "lockscreen-wallpaper.json")));
                    var mode = config.RootElement.GetProperty("mode").GetString();
                    var value = config.RootElement.GetProperty("value").GetString();
                    if (mode == "drawable" && value is not null && File.Exists(value))
                    {
                        using var stream = File.OpenRead(value);
                        var bitmap = Bitmap.DecodeToWidth(stream, 440);
                        preview.Children.Add(new Image { Source = bitmap, Stretch = Stretch.UniformToFill });
                        Closed += (_, _) => bitmap.Dispose();
                    }
                    else if (mode == "animation" && value is not null && File.Exists(value))
                        _ = LoadVideoPreviewAsync(preview, value);
                    else if (mode == "color" && Color.TryParse(value, out var color)) preview.Background = new SolidColorBrush(color);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
                preview.Children.Add(new Border { Background = new SolidColorBrush(Color.Parse("#60000000")) });
                preview.Children.Add(new TextBlock { Text = username.ToUpperInvariant(), Foreground = Voltrix.Shared.AccentTheme.Solid(), FontWeight = FontWeight.Bold, FontSize = 18, Margin = new Thickness(16), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom });
                var button = new Button { Content = preview, Padding = new Thickness(0), HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
                button.Click += (_, _) =>
                {
                    UsernameInput.Text = username;
                    CurrentUserLabel.Text = username;
                    LoginCard.IsVisible = true;
                    StatusLabel.Text = username == Environment.UserName
                        ? "Enter your password to continue this Voltrix session."
                        : $"Authenticate as {username} to switch the Voltrix session to that account.";
                    PasswordInput.Text = "";
                    PasswordInput.Focus();
                };
                UserPreviewCards.Children.Add(button);
            }
        }
        catch (IOException) { }
    }

    private async void SignIn_Click(object? sender, RoutedEventArgs e) => await SignInAsync();

    private async Task SignInAsync()
    {
        if (Environment.GetCommandLineArgs().Contains("--preview"))
        {
            StatusLabel.Text = "Preview mode · Unlock disabled (press ESC to close).";
            return;
        }
        if (!_directManager || _busy || Volatile.Read(ref _sessionStartRequested) != 0) return;
        var username = UsernameInput.Text?.Trim() ?? "";
        _busy = true;
        _ = ResumeDesktopWallpaperAsync();
        SignInButton.IsEnabled = false;
        var response = PasswordInput.Text ?? "";
        PasswordInput.Text = "";
        try
        {
            if (username.Length == 0 || username.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
                throw new ArgumentException("Enter a valid local account name.");
            var wasEmpty = response.Length == 0;
            if (!string.Equals(username, Environment.UserName, StringComparison.Ordinal))
            {
                await SwitchAccountAsync(username, response);
                response = "";
                return;
            }
            StatusLabel.Text = wasEmpty ? "Checking Security USB…" : "Checking password…";
            if (LoginCard.RenderTransform is Avalonia.Media.TranslateTransform submittingMotion) submittingMotion.Y = -5;
            await Task.Delay(200, _lifetime.Token);
            var authenticated = await Task.Run(() => PamPasswordAuthenticator.Verify(username, response), _lifetime.Token);
            response = "";
            if (!authenticated)
                throw new UnauthorizedAccessException(wasEmpty
                    ? "Enter your password or insert your Security USB."
                    : "Incorrect password. Try again.");
            StatusLabel.Text = "Starting Voltrix…";
            await ShowDesktopSplashAsync();
            var socketPath = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET")
                ?? throw new IOException("The Voltrix session manager is unavailable.");
            using var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix,
                System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint(socketPath), _lifetime.Token);
            await socket.SendAsync("start-desktop"u8.ToArray(), System.Net.Sockets.SocketFlags.None, _lifetime.Token);
            var reply = new byte[1];
            var count = await socket.ReceiveAsync(reply, System.Net.Sockets.SocketFlags.None, _lifetime.Token);
            if (count != 1 || reply[0] != (byte)'1') throw new IOException("Voltrix could not start the desktop session.");
            Interlocked.Exchange(ref _sessionStartRequested, 1);
            SessionStarted?.Invoke(this);       // the selector windows on the other monitors follow
            await FadeOutAndCloseAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Opacity = 1;
            HideDesktopSplash();
            StatusLabel.Text = ex.Message;
            if (LoginCard.RenderTransform is Avalonia.Media.TranslateTransform failedMotion) failedMotion.Y = 0;
            PasswordInput.PasswordChar = '●';
            PasswordInput.Text = "";
            PasswordInput.Focus();
        }
        finally
        {
            response = "";
            _busy = false;
            SignInButton.IsEnabled = true;
        }
    }

    private async Task SwitchAccountAsync(string username, string password)
    {
        StatusLabel.Text = $"Authenticating {username}…";
        var start = new ProcessStartInfo("/usr/local/libexec/voltrix-session-switch")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(username);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the Voltrix account switcher.");
        await process.StandardInput.WriteLineAsync(password.AsMemory(), _lifetime.Token);
        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync(_lifetime.Token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        if (process.ExitCode != 0)
        {
            var detail = (await error).Trim();
            throw new UnauthorizedAccessException(process.ExitCode switch
            {
                3 => "That account is not eligible for a Voltrix desktop session.",
                5 => "Incorrect password or account access denied.",
                _ => string.IsNullOrWhiteSpace(detail) ? "Voltrix could not switch to that account." : detail
            });
        }
        StatusLabel.Text = $"Switching Voltrix to {username}…";
    }

    private static async Task ResumeDesktopWallpaperAsync()
    {
        try
        {
            var start = new ProcessStartInfo("vlt.hardware") { UseShellExecute = false };
            start.ArgumentList.Add("wallpaper-animation-control");
            start.ArgumentList.Add("desktop");
            start.ArgumentList.Add("resume");
            using var process = Process.Start(start);
            if (process is not null) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException) { }
    }

    private bool _authenticationSplashActive;
    private async Task ShowDesktopSplashAsync()
    {
        _authenticationSplashActive = true;
        SplashScreen.Transitions = null;
        if (SplashScreen.Child is Avalonia.Controls.Control splashContent) splashContent.Opacity = 1;
        SplashScreen.IsVisible = true;
        SplashScreen.Opacity = 0;
        await Task.Delay(30, _lifetime.Token);
        SplashScreen.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new CubicEaseOut() }
        };
        SplashScreen.Opacity = 1;
        await Task.Delay(1400, _lifetime.Token);
    }

    private async Task FadeStartupSplashAsync()
    {
        SplashScreen.IsVisible = true;
        SplashScreen.Opacity = 1;
        await Task.Delay(650, _lifetime.Token);
        if (_authenticationSplashActive) return;
        SplashScreen.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(500), Easing = new CubicEaseOut() }
        };
        SplashScreen.Opacity = 0;
        await Task.Delay(520, _lifetime.Token);
        if (_authenticationSplashActive) return;
        SplashScreen.IsVisible = false;
        SplashScreen.Transitions = null;
    }

    private void HideDesktopSplash()
    {
        SplashScreen.IsVisible = false;
        SplashScreen.Transitions = null;
        SplashScreen.Opacity = 0;
    }
}
