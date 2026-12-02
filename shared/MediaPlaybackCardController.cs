using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Voltrix.Shared;

/// <summary>Connects a media card to the current MPRIS player through playerctl.</summary>
public sealed class MediaPlaybackCardController : IDisposable
{
    private readonly Border _card;
    private readonly Image _artwork;
    private readonly TextBlock _fallback;
    private readonly TextBlock _title;
    private readonly TextBlock _artist;
    private readonly TextBlock _status;
    private readonly Button _playPause;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Action<bool> _setPlayingIcon;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private int _refreshing;
    private int _artGeneration;
    private bool _disposed;
    private string? _artUri;
    private Bitmap? _artBitmap;

    public MediaPlaybackCardController(Border card, Image artwork, TextBlock fallback,
        TextBlock title, TextBlock artist, TextBlock status, Button playPause,
        Button previous, Button next, Action<bool> setPlayingIcon)
    {
        _card = card;
        _artwork = artwork;
        _fallback = fallback;
        _title = title;
        _artist = artist;
        _status = status;
        _playPause = playPause;
        _previous = previous;
        _next = next;
        _setPlayingIcon = setPlayingIcon;

        _timer.Tick += (_, _) => _ = RefreshAsync();
        _playPause.Click += async (_, _) => await RunActionAsync("play-pause");
        _previous.Click += async (_, _) => await RunActionAsync("previous");
        _next.Click += async (_, _) => await RunActionAsync("next");
        SetAvailable(false);
    }

    public void Start()
    {
        if (_disposed) return;
        _timer.Start();
        _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_disposed || Interlocked.Exchange(ref _refreshing, 1) != 0) return;
        try
        {
            var result = await RunPlayerctlAsync("metadata", "--format={{status}}|{{title}}|{{artist}}|{{playerName}}|{{mpris:artUrl}}");
            if (result is null) { Dispatcher.UIThread.Post(() => SetAvailable(false)); return; }
            var fields = result.TrimEnd('\r', '\n').Split('|', 5);
            if (fields.Length < 3 || string.IsNullOrWhiteSpace(fields[1]))
            {
                Dispatcher.UIThread.Post(() => SetAvailable(false));
                return;
            }

            var status = Clean(fields[0]);
            var title = Clean(fields[1]);
            var artist = Clean(fields[2]);
            var player = fields.Length > 3 ? Clean(fields[3]) : "";
            var artUri = fields.Length > 4 ? fields[4].Trim() : "";
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                _title.Text = title;
                _artist.Text = artist;
                _status.Text = string.IsNullOrWhiteSpace(player)
                    ? status.ToUpperInvariant()
                    : $"{status.ToUpperInvariant()}  ·  {player}";
                _setPlayingIcon(status.Equals("Playing", StringComparison.OrdinalIgnoreCase));
                SetAvailable(true);
                if (!string.Equals(_artUri, artUri, StringComparison.Ordinal))
                    _ = LoadArtworkAsync(artUri);
            });
        }
        finally
        {
            Interlocked.Exchange(ref _refreshing, 0);
        }
    }

    private async Task RunActionAsync(string action)
    {
        if (_disposed) return;
        await RunPlayerctlAsync(action);
        await Task.Delay(100);
        await RefreshAsync();
    }

    private static async Task<string?> RunPlayerctlAsync(params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo("playerctl")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task LoadArtworkAsync(string value)
    {
        var generation = Interlocked.Increment(ref _artGeneration);
        _artUri = value;
        Bitmap? bitmap = null;
        try
        {
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.IsFile && File.Exists(uri.LocalPath))
                bitmap = await Task.Run(() =>
                {
                    using var stream = File.OpenRead(uri.LocalPath);
                    return Bitmap.DecodeToWidth(stream, 128);
                });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }

        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || generation != _artGeneration)
            {
                bitmap?.Dispose();
                return;
            }
            _artBitmap?.Dispose();
            _artBitmap = bitmap;
            _artwork.Source = bitmap;
            _artwork.IsVisible = bitmap is not null;
            _fallback.IsVisible = bitmap is null;
        });
    }

    private void SetAvailable(bool available)
    {
        _card.IsVisible = available;
        _playPause.IsEnabled = available;
        _previous.IsEnabled = available;
        _next.IsEnabled = available;
        if (!available)
        {
            _title.Text = "Nothing playing";
            _artist.Text = "Start playback on this device";
            _status.Text = "MEDIA PLAYER IDLE";
        }
    }

    private static string Clean(string value) => value.Replace('\r', ' ').Replace('\n', ' ').Trim();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        Interlocked.Increment(ref _artGeneration);
        _artBitmap?.Dispose();
        _artBitmap = null;
        _artwork.Source = null;
    }
}
