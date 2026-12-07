using Avalonia.Styling;

using System.Net.Sockets;
using System.Diagnostics;
using System.Text;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltLck;

public partial class MainWindow : Window
{
    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _systemMetrics = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _checking;
    private TranslateTransform _cardMotion = null!;
    private long _previousCpuTotal;
    private long _previousCpuIdle;
    private readonly List<Process> _wallpaperPlayers = [];
    private readonly CancellationTokenSource _wallpaperLifetime = new();
    private Bitmap? _videoWallpaper;
    private Bitmap? _profileArtwork;
    private Voltrix.Shared.ProfileArtworkPlayer? _profileArtworkPlayer;
    private Voltrix.Shared.MediaPlaybackCardController? _mediaPlayback;

    public int DisplayIndex { get; }

    public MainWindow(int displayIndex = 0)
    {
        InitializeComponent();
        WireCinematicMotion();
        if (Environment.GetCommandLineArgs().Contains("--preview"))
            KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
        _mediaPlayback = new Voltrix.Shared.MediaPlaybackCardController(MediaCard, MediaArtwork, MediaFallback,
            MediaTitle, MediaArtist, MediaStatus, MediaPlayPause, MediaPrevious, MediaNext,
            isPlaying => MediaPlayPauseIcon.Source = $"avares://VoltLck/Assets/media-controls/{(isPlaying ? "xoeris_pause.svg" : "xoeris_play.svg")}");
        WindowDecorations = Avalonia.Controls.WindowDecorations.None;
        DisplayIndex = displayIndex;
        Title = $"Voltrix Lock Screen [{displayIndex}]";
        LoadProfileArtwork();
        var user = Environment.UserName;
        InitialText.Text = user.Length > 0 ? user[..1].ToUpperInvariant() : "?";
        // Match the Desktop shell: the compositor positions this undecorated
        // surface to the output bounds instead of making the client enter its
        // fullscreen state (which can expose fullscreen chrome on hover).
        WindowState = WindowState.Normal;
        UserText.Text = $"USER: {Environment.UserName}";
        var weatherCondition = Environment.GetEnvironmentVariable("VOLTRIX_WEATHER_CONDITION");
        if (!string.IsNullOrWhiteSpace(weatherCondition)) WeatherCondition.Text = weatherCondition;
        var weatherTemperature = Environment.GetEnvironmentVariable("VOLTRIX_WEATHER_TEMP");
        if (!string.IsNullOrWhiteSpace(weatherTemperature))
            WeatherTemperature.Text = weatherTemperature.Contains('°') ? weatherTemperature : $"{weatherTemperature}°C";
        _ = LoadWallpaperAsync();
        UpdateClock();
        _ = UpdateSystemMetricsAsync();
        _clock.Tick += (_, _) => UpdateClock();
        _clock.Start();
        _systemMetrics.Tick += async (_, _) => await UpdateSystemMetricsAsync();
        _systemMetrics.Start();
        Closed += (_, _) =>
        {
            _wallpaperLifetime.Cancel();
            _clock.Stop();
            _systemMetrics.Stop();
            _profileArtworkPlayer?.Dispose();
            _profileArtwork?.Dispose();
            _mediaPlayback?.Dispose();
            foreach (var player in _wallpaperPlayers)
            {
                try { if (!player.HasExited) player.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                player.Dispose();
            }
            _wallpaperPlayers.Clear();
            ClearWallpaperPlayerPidFile();
        };
    }

    private void LoadProfileArtwork()
    {
        try
        {
            var path = VoltrixConfigFile("profile.json");
            if (!File.Exists(path)) return;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var mode = document.RootElement.TryGetProperty("mode", out var modeValue) ? modeValue.GetString() : "drawable";
            var value = document.RootElement.TryGetProperty("value", out var item) ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(value) || !File.Exists(value)) return;
            if (mode == "animation")
            {
                _profileArtworkPlayer = new Voltrix.Shared.ProfileArtworkPlayer(LockscreenProfileArtwork, value);
                LockscreenProfileArtwork.IsVisible = true;
                return;
            }
            using var stream = File.OpenRead(value);
            _profileArtwork = Bitmap.DecodeToWidth(stream, 256);
            LockscreenProfileArtwork.Source = _profileArtwork;
            LockscreenProfileArtwork.IsVisible = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    private async Task LoadWallpaperAsync()
    {
        var wallpaperDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Wallpapers");
        try
        {
            var configPath = VoltrixConfigFile("lockscreen-wallpaper.json");
            var configured = await Task.Run(() =>
            {
                string? mode = null;
                string? value = null;
                if (File.Exists(configPath))
                {
                    using var config = JsonDocument.Parse(File.ReadAllText(configPath));
                    mode = config.RootElement.TryGetProperty("mode", out var modeValue) ? modeValue.GetString() : null;
                    value = config.RootElement.TryGetProperty("value", out var pathValue) ? pathValue.GetString() : null;
                }
                if (mode == "color" && value is not null && Color.TryParse(value, out var parsedColor))
                    return (Mode: mode, Value: value, Bitmap: (Bitmap?)null, Color: (Color?)parsedColor);
                if (mode == "animation" && !string.IsNullOrWhiteSpace(value) && File.Exists(value))
                    return (Mode: mode, Value: value, Bitmap: (Bitmap?)null, Color: (Color?)null);
                var path = mode == "drawable" && !string.IsNullOrWhiteSpace(value) && File.Exists(value)
                    ? value
                    : (Directory.Exists(wallpaperDirectory) ? Directory.EnumerateFiles(wallpaperDirectory) : Enumerable.Empty<string>())
                        .Where(file => new[] { ".png", ".jpg", ".jpeg", ".webp" }.Contains(Path.GetExtension(file).ToLowerInvariant()))
                        .OrderBy(file => file, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                if (path is null) return (Mode: mode, Value: value, Bitmap: (Bitmap?)null, Color: (Color?)null);
                using var stream = File.OpenRead(path);
                return (Mode: mode, Value: value, Bitmap: Bitmap.DecodeToWidth(stream, 1920, BitmapInterpolationMode.HighQuality), Color: (Color?)null);
            });
            if (configured.Color is { } color)
            {
                Wallpaper.Source = null;
                Background = new SolidColorBrush(color);
            }
            else if (configured.Mode == "animation" && configured.Value is { } video)
            {
                await PlayEmbeddedWallpaperAsync(video);
            }
            else if (configured.Bitmap is not null)
                Wallpaper.Source = configured.Bitmap;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        catch (ArgumentException) { }
    }

    private async Task PlayEmbeddedWallpaperAsync(string path)
    {
        const int width = 1280, height = 720;
        var start = new ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var arg in new[] { "-hide_banner", "-loglevel", "error", "-nostdin", "-threads", "2", "-re", "-stream_loop", "-1", "-i", path, "-an", "-vf", "scale=1280:720:force_original_aspect_ratio=increase,crop=1280:720,fps=24", "-f", "rawvideo", "-pix_fmt", "bgra", "pipe:1" }) start.ArgumentList.Add(arg);
        using var decoder = Process.Start(start);
        if (decoder is null) return;
        _wallpaperPlayers.Add(decoder);
        _ = decoder.StandardError.ReadToEndAsync();
        using var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        _videoWallpaper = bitmap;
        Wallpaper.Source = bitmap;
        var frame = new byte[width * height * 4];
        try
        {
            while (!_wallpaperLifetime.IsCancellationRequested)
            {
                try
                {
                    using var config = JsonDocument.Parse(await File.ReadAllTextAsync(VoltrixConfigFile("lockscreen-wallpaper.json"), _wallpaperLifetime.Token));
                    if (config.RootElement.TryGetProperty("paused", out var paused) && paused.GetBoolean())
                    {
                        await Task.Delay(100, _wallpaperLifetime.Token);
                        continue;
                    }
                }
                catch (IOException) { }
                catch (JsonException) { }
                await decoder.StandardOutput.BaseStream.ReadExactlyAsync(frame, _wallpaperLifetime.Token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    using (var locked = bitmap.Lock())
                        for (var y = 0; y < height; y++) Marshal.Copy(frame, y * width * 4, locked.Address + y * locked.RowBytes, width * 4);
                    Wallpaper.InvalidateVisual();
                });
            }
        }
        catch (OperationCanceledException) { }
        catch (EndOfStreamException) { }
        finally
        {
            if (!decoder.HasExited) decoder.Kill(true);
            _wallpaperPlayers.Remove(decoder);
            Wallpaper.Source = null;
            _videoWallpaper = null;
        }
    }

    private async Task<bool> StartWallpaperPlayersAsync(string videoPath)
    {
        try
        {
            var queryInfo = new ProcessStartInfo("mpvpaper")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            queryInfo.ArgumentList.Add("--help-output");
            using var query = Process.Start(queryInfo);
            if (query is null) return false;
            var stdoutTask = query.StandardOutput.ReadToEndAsync();
            var stderrTask = query.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await query.WaitForExitAsync(timeout.Token);
            var outputList = (await stdoutTask) + "\n" + (await stderrTask);
            var outputs = Regex.Matches(outputList, @"Output:\s*([^\s]+)")
                .Cast<Match>()
                .Select(match => match.Groups[1].Value)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (query.ExitCode != 0 || outputs.Length == 0) return false;

            var paused = false;
            try
            {
                using var config = JsonDocument.Parse(File.ReadAllText(VoltrixConfigFile("lockscreen-wallpaper.json")));
                paused = config.RootElement.TryGetProperty("paused", out var pausedValue) && pausedValue.GetBoolean();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }

            foreach (var output in outputs)
            {
                var startInfo = new ProcessStartInfo("setsid") { UseShellExecute = false };
                startInfo.ArgumentList.Add("mpvpaper");
                startInfo.ArgumentList.Add("-o");
                startInfo.ArgumentList.Add("no-audio loop --panscan=1.0 --hwdec=auto-safe --framedrop=vo --vd-lavc-threads=2");
                startInfo.ArgumentList.Add(output);
                startInfo.ArgumentList.Add(videoPath);
                var player = Process.Start(startInfo);
                if (player is null) throw new InvalidOperationException("mpvpaper did not start");
                _wallpaperPlayers.Add(player);
                if (paused) _ = kill(-player.Id, 19);
                WriteWallpaperPlayerPidFile();
            }

            await Task.Delay(250);
            return _wallpaperPlayers.Count > 0 && _wallpaperPlayers.All(player => !player.HasExited);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            foreach (var player in _wallpaperPlayers)
            {
                try { if (!player.HasExited) player.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
                player.Dispose();
            }
            _wallpaperPlayers.Clear();
            ClearWallpaperPlayerPidFile();
            return false;
        }
    }

    private static string VoltrixConfigFile(string fileName)
    {
        var configRoot = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(configRoot, "voltrix", fileName);
    }

    private string? WallpaperPlayerPidFile
    {
        get
        {
            var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return string.IsNullOrWhiteSpace(runtime) ? null : Path.Combine(runtime, "voltrix-lockscreen-wallpaper-player-pids");
        }
    }

    private void WriteWallpaperPlayerPidFile()
    {
        var path = WallpaperPlayerPidFile;
        if (path is null) return;
        try
        {
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, string.Join('\n', _wallpaperPlayers.Select(player => player.Id)) + "\n");
            File.Move(temporary, path, true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void ClearWallpaperPlayerPidFile()
    {
        var path = WallpaperPlayerPidFile;
        if (path is null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateClock()
    {
        var now = Voltrix.Shared.SystemTime.Now;
        var is24 = Voltrix.Shared.SystemTime.Is24Hour;
        HourText.Text = now.ToString(is24 ? "HH" : "hh", CultureInfo.InvariantCulture);
        MinuteText.Text = now.ToString("mm", CultureInfo.InvariantCulture);
        AmPmText.Text = now.ToString("tt", CultureInfo.InvariantCulture);
        AmPmText.IsVisible = !is24;
        DateText.Text = now.ToString("dddd • d MMM", CultureInfo.InvariantCulture).ToUpperInvariant();
    }

    private async void Logout_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var path = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET");
            if (string.IsNullOrWhiteSpace(path)) throw new IOException("Logout is available inside a Voltrix session.");
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), timeout.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes("logout"), SocketFlags.None, timeout.Token);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException)
        {
            PowerStatusText.Text = ex.Message;
            PowerStatusText.IsVisible = true;
        }
    }

    private void Restart_Click(object? sender, RoutedEventArgs e) => _ = RequestPowerActionAsync("reboot");

    private void Shutdown_Click(object? sender, RoutedEventArgs e) => _ = RequestPowerActionAsync("poweroff");

    private async Task RequestPowerActionAsync(string action)
    {
        PowerStatusText.IsVisible = false;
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
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode == 0) return;
            var details = (await error).Trim();
            PowerStatusText.Text = string.IsNullOrEmpty(details) ? $"Could not {action} the system. Check power permissions." : details;
            _ = await output;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            PowerStatusText.Text = ex is OperationCanceledException ? "Power action timed out." : ex.Message;
        }
        PowerStatusText.IsVisible = true;
    }

    private async void Window_Opened(object? sender, EventArgs e)
    {
        // Do not cover the authentication UI with a full-screen black splash
        // while the lock client is being configured by the compositor. The
        // compositor already keeps the desktop hidden until this surface is
        // mapped, so showing the lock UI immediately is both secure and avoids
        // a black screen if the first animation frame is delayed.
        _mediaPlayback?.Start();
        _cardMotion = new TranslateTransform();
        PasswordCard.RenderTransform = _cardMotion;
        PasswordCard.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(180), Easing = new CubicEaseOut() }
        };
        _cardMotion.Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(75), Easing = new CubicEaseOut() },
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() }
        };
        await Task.Delay(220);
        if (PasswordCard.IsVisible) return;
        var motion = new TranslateTransform(0, 36);
        CenterContent.RenderTransform = motion;
        motion.Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(680), Easing = new CubicEaseOut() }
        };
        CenterContent.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(600), Easing = new CubicEaseOut() }
        };
        CenterContent.Opacity = 1;
        motion.Y = 0;
    }

    private async void RevealPassword_Click(object? sender, RoutedEventArgs e)
    {
        if (PasswordCard.IsVisible) return;
        var scale = new Avalonia.Media.ScaleTransform(0.92, 0.92);
        var translate = new Avalonia.Media.TranslateTransform(0, 20);
        var group = new Avalonia.Media.TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        PasswordCard.RenderTransformOrigin = RelativePoint.Center;
        PasswordCard.RenderTransform = group;
        PasswordCard.Transitions = null;
        PasswordCard.Opacity = 0;
        RevealPasswordButton.IsVisible = false;
        PasswordCard.IsVisible = true;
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
        PasswordCard.Transitions = new Transitions
        {
            new DoubleTransition { Property = OpacityProperty, Duration = dur, Easing = ease }
        };
        scale.ScaleX = 1.0;
        scale.ScaleY = 1.0;
        translate.Y = 0;
        PasswordCard.Opacity = 1;
    }

    private bool _metricsUpdating;

    private async Task UpdateSystemMetricsAsync()
    {
        if (_metricsUpdating) return;
        _metricsUpdating = true;
        try
        {
            await Task.Run(() =>
            {
                UpdateCpuUsage();
                UpdateMemoryUsage();
                UpdateDiskUsage();
                UpdateCpuTemperature();
                UpdateUptimeAndBattery();
            });
        }
        finally { _metricsUpdating = false; }
    }

    private static void SetText(TextBlock target, string value) => Dispatcher.UIThread.Post(() => target.Text = value);

    private void UpdateCpuUsage()
    {
        try
        {
            var fields = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 5) return;
            var values = fields.Skip(1).Select(value => long.TryParse(value, out var parsed) ? parsed : 0L).ToArray();
            var total = values.Sum();
            var idle = values[3] + (values.Length > 4 ? values[4] : 0);
            if (_previousCpuTotal > 0)
            {
                var totalDelta = total - _previousCpuTotal;
                var idleDelta = idle - _previousCpuIdle;
                var percent = totalDelta > 0 ? Math.Clamp(100 * (totalDelta - idleDelta) / (double)totalDelta, 0, 100) : 0;
                SetText(CpuUsageText, $"{percent:0}%");
            }
            _previousCpuTotal = total;
            _previousCpuIdle = idle;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateMemoryUsage()
    {
        try
        {
            long total = 0, available = 0;
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                var fields = line.Split(':', 2);
                if (fields.Length != 2) continue;
                var value = fields[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (!long.TryParse(value, out var kb)) continue;
                if (fields[0] == "MemTotal") total = kb;
                else if (fields[0] == "MemAvailable") available = kb;
            }
            if (total > 0) SetText(RamUsageText, $"{Math.Clamp(100 * (total - available) / (double)total, 0, 100):0}%");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateDiskUsage()
    {
        try
        {
            var drive = new DriveInfo("/");
            if (drive.TotalSize > 0) SetText(DiskUsageText, $"{100 * (drive.TotalSize - drive.AvailableFreeSpace) / (double)drive.TotalSize:0}%");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateCpuTemperature()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles("/sys/class/thermal", "temp", SearchOption.AllDirectories))
            {
                if (!int.TryParse(File.ReadAllText(file).Trim(), out var milliDegrees) || milliDegrees is < 20000 or > 120000) continue;
                SetText(CpuTempText, $"{milliDegrees / 1000d:0}°C");
                return;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private void UpdateUptimeAndBattery()
    {
        try
        {
            var seconds = double.Parse(File.ReadAllText("/proc/uptime").Split(' ')[0], CultureInfo.InvariantCulture);
            var uptime = TimeSpan.FromSeconds(seconds);
            SetText(UptimeText, uptime.TotalDays >= 1 ? $"UP : {(int)uptime.TotalDays}d {uptime.Hours}h" : $"UP : {(int)uptime.TotalHours}h {uptime.Minutes}m");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (FormatException) { }

        try
        {
            var battery = Directory.Exists("/sys/class/power_supply")
                ? Directory.GetDirectories("/sys/class/power_supply").FirstOrDefault(path =>
                    File.Exists(Path.Combine(path, "capacity")) &&
                    string.Equals(File.ReadAllText(Path.Combine(path, "type")).Trim(), "Battery", StringComparison.OrdinalIgnoreCase))
                : null;
            if (battery is null) return;
            var capacity = File.ReadAllText(Path.Combine(battery, "capacity")).Trim();
            var status = File.Exists(Path.Combine(battery, "status")) ? File.ReadAllText(Path.Combine(battery, "status")).Trim() : "";
            SetText(BatteryText, $"BATT: {(status == "Charging" ? "(+) " : "")}{capacity}%");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Space || e.Key == Key.Enter) && !PasswordCard.IsVisible)
        {
            e.Handled = true;
            RevealPassword_Click(null, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Logout_Click(null, new RoutedEventArgs());
        }
    }

    private void Lockscreen_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!PasswordCard.IsVisible && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            RevealPassword_Click(null, new RoutedEventArgs());
    }
    private void Password_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Environment.GetCommandLineArgs().Contains("--preview")) { e.Handled = true; Close(); return; }
        if (e.Key == Key.Enter) { e.Handled = true; _ = TryUnlockAsync(); }
    }
    private void Unlock_Click(object? sender, RoutedEventArgs e) => _ = TryUnlockAsync();

    private async Task TryUnlockAsync()
    {
        if (_checking) return;
        var password = PasswordInput.Text ?? string.Empty;
        var wasEmpty = password.Length == 0;
        _checking = true;
        _ = PrepareDesktopWallpaperAsync();
        UnlockButton.IsEnabled = false;
        UnlockButton.Content = "…";
        StatusText.Text = wasEmpty ? "Checking Security USB…" : "Checking password…";
        StatusText.IsVisible = true;
        _cardMotion.Y = -5;
        await Task.Delay(200);
        var authenticated = await Task.Run(() => PamPasswordAuthenticator.Verify(Environment.UserName, password));
        PasswordInput.Text = string.Empty;
        _checking = false;
        UnlockButton.IsEnabled = true;
        UnlockButton.Content = "→";
        if (authenticated)
        {
            StatusText.Text = "Unlocking…";
            if (SplashScreen.Child is Avalonia.Controls.Control initialSplashContent) initialSplashContent.Opacity = 1;
            SplashScreen.IsVisible = true;
            SplashScreen.Opacity = 0;
            await Task.Delay(30);
            SplashScreen.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(320), Easing = new CubicEaseOut() }
            };
            PasswordCard.Opacity = 0;
            _cardMotion.Y = -18;
            SplashScreen.Opacity = 1;
            await PrepareDesktopWallpaperAsync();
            await Task.Delay(1400);
            if (SendUnlock())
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
                // Animate actual client pixels; native Window opacity can be
                // ignored on Wayland and an opaque Window background hides Desktop.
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
            else
            {
                Opacity = 1;
                SplashScreen.IsVisible = false;
                SplashScreen.Transitions = null;
                PasswordCard.Opacity = 1;
                _cardMotion.Y = 0;
                StatusText.Text = "Could not unlock this session";
                PasswordInput.Focus();
            }
        }
        else
        {
            _cardMotion.Y = 0;
            StatusText.Text = wasEmpty
                ? "Enter your password or insert your Security USB."
                : "Password not accepted. Try again.";
            await ShakePasswordCardAsync();
            PasswordInput.Focus();
        }
    }

    private static async Task PrepareDesktopWallpaperAsync()
    {
        try
        {
            var start = new ProcessStartInfo("vlt.hardware") { UseShellExecute = false };
            start.ArgumentList.Add("wallpaper-animation-control");
            start.ArgumentList.Add("desktop");
            start.ArgumentList.Add("resume");
            foreach (var variable in new[] { "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "XDG_CONFIG_HOME", "XDG_SESSION_TYPE" })
            {
                var value = Environment.GetEnvironmentVariable(variable);
                if (!string.IsNullOrWhiteSpace(value)) start.Environment[variable] = value;
            }
            using var process = Process.Start(start);
            if (process is not null)
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromMilliseconds(700));
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            // A static wallpaper has no animation player to resume.
        }
    }

    private async Task ShakePasswordCardAsync()
    {
        foreach (var offset in new[] { 11d, -9d, 6d, -3d, 0d })
        {
            _cardMotion.X = offset;
            await Task.Delay(55);
        }
    }

    private static bool SendUnlock()
    {
        if (Environment.GetCommandLineArgs().Contains("--preview"))
            return false;
        var path = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET");
        if (string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.ReceiveTimeout = 2000;
            socket.Connect(new UnixDomainSocketEndPoint(path));
            socket.Send(Encoding.ASCII.GetBytes("unlock"));
            var reply = new byte[1];
            return socket.Receive(reply) == 1 && reply[0] == (byte)'1';
        }
        catch (SocketException) { return false; }
    }
}
