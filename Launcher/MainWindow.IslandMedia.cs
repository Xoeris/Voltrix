using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using XIME.Media;

namespace VoltDsk;

/// <summary>
/// Island Expand for media, laid out like the iOS Dynamic Island, in Voltrix's own look. Three pages slide sideways: the Playlist (Musify's queue),
/// Now Playing (clock, artwork, artist and title, progress, like / previous / play / next / shuffle) and the Lyrics. Swipe with the mouse, scroll
/// sideways on the touchpad, or click a dot. Lyrics are found the way Musify for Android finds them (the song's own tags, an .lrc or .txt beside
/// it) and parsed by the same code (<see cref="LyricsData"/>, shared with VoltMsc), then followed line by line while the song plays.
/// </summary>
public partial class MainWindow
{
    private double _mediaPositionSeconds, _mediaLengthSeconds;
    private string? _mediaUrl, _lyricsFor;
    private LyricsData? _lyricsData;
    private TextBlock[]? _lyricBlocks;

    private int _islandPage = 1;                              // 0 Playlist, 1 Now Playing, 2 Lyrics
    private bool _islandPagerWired, _islandPressTracking, _islandDragging;
    private Point _islandPressAt;
    private long _islandWheelAt;
    private long _islandSwipeGuardUntil;   // the island must not collapse or toggle during a swipe, nor just after it
    private long _islandPressTick;
    private bool IslandSwipeBusy => _islandDragging || Environment.TickCount64 < _islandSwipeGuardUntil
        || (_islandPressTracking && Environment.TickCount64 - _islandPressTick < 4000);   // a press whose release was lost must not block collapsing for ever
    private TranslateTransform[]? _pageMotion;

    private Grid[] IslandPages => [IslandMediaPlaylist, IslandMediaMain, IslandMediaLyrics];

    private void WireIslandPager()
    {
        if (_islandPagerWired) return;
        _islandPagerWired = true;
        _pageMotion = IslandPages.Select(_ => new TranslateTransform()).ToArray();
        for (var i = 0; i < IslandPages.Length; i++) IslandPages[i].RenderTransform = _pageMotion[i];
        DynamicIslandMediaContent.AddHandler(InputElement.PointerPressedEvent, (object? _, PointerPressedEventArgs e) =>
        {
            if (!e.GetCurrentPoint(DynamicIslandMediaContent).Properties.IsLeftButtonPressed) return;
            _islandPressTracking = true;
            _islandPressTick = Environment.TickCount64;
            _islandDragging = false;
            _islandPressAt = e.GetPosition(DynamicIslandMediaContent);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DynamicIslandMediaContent.AddHandler(InputElement.PointerMovedEvent, (object? _, PointerEventArgs e) =>
        {
            if (!_islandPressTracking) return;
            var now = e.GetPosition(DynamicIslandMediaContent);
            var dx = now.X - _islandPressAt.X;
            if (!_islandDragging)
            {
                // a sideways move beats the first 14 px and is clearly more horizontal than vertical: this is a swipe, not a click
                if (Math.Abs(dx) < 14 || Math.Abs(dx) < Math.Abs(now.Y - _islandPressAt.Y) * 1.5) return;
                _islandDragging = true;
                e.Pointer.Capture(DynamicIslandMediaContent);   // the button under the finger does not get its click
            }
            var atEdge = (_islandPage == 0 && dx > 0) || (_islandPage == IslandPages.Length - 1 && dx < 0);
            LayoutIslandPages(atEdge ? dx * 0.3 : dx, animate: false);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DynamicIslandMediaContent.AddHandler(InputElement.PointerReleasedEvent, (object? _, PointerReleasedEventArgs e) =>
        {
            var wasDragging = _islandDragging;
            _islandPressTracking = false;
            _islandDragging = false;
            if (!wasDragging) return;
            _islandSwipeGuardUntil = Environment.TickCount64 + 700;
            _notificationDragActive = false;          // the island's own press state belongs to a click, not to this swipe
            _notificationDragOpened = false;
            var dx = e.GetPosition(DynamicIslandMediaContent).X - _islandPressAt.X;
            e.Pointer.Capture(null);
            var step = Math.Abs(dx) > Math.Max(60, DynamicIslandMediaContent.Bounds.Width * 0.2) ? (dx < 0 ? 1 : -1) : 0;
            SetIslandPage(_islandPage + step);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DynamicIslandMediaContent.AddHandler(InputElement.PointerCaptureLostEvent, (object? _, PointerCaptureLostEventArgs e) =>
        {
            if (!_islandDragging) return;
            _islandPressTracking = false;
            _islandDragging = false;
            _islandSwipeGuardUntil = Environment.TickCount64 + 700;
            _notificationDragActive = false;
            LayoutIslandPages(0, animate: true);
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        DynamicIslandMediaContent.AddHandler(InputElement.PointerWheelChangedEvent, (object? _, PointerWheelEventArgs e) =>
        {
            // two-finger sideways scroll on a touchpad (or a mouse's tilt wheel)
            if (Math.Abs(e.Delta.X) < 0.2 || Math.Abs(e.Delta.X) < Math.Abs(e.Delta.Y)) return;
            e.Handled = true;
            var now = Environment.TickCount64;
            if (now - _islandWheelAt < 350) return;
            _islandWheelAt = now;
            SetIslandPage(_islandPage + (e.Delta.X < 0 ? 1 : -1));
        }, RoutingStrategies.Tunnel);
        DynamicIslandMediaContent.SizeChanged += (_, _) => LayoutIslandPages(0, animate: false);
    }

    /// <summary>Slides to a page (0 Playlist, 1 Now Playing, 2 Lyrics); a request past either end stays where it is.</summary>
    private void SetIslandPage(int page, bool animate = true)
    {
        WireIslandPager();
        _islandPage = Math.Clamp(page, 0, IslandPages.Length - 1);
        LayoutIslandPages(0, animate);
        if (_islandPage == 0) _ = LoadIslandPlaylistAsync();
        if (_islandPage == 2) UpdateLyricsView();
    }

    private void ShowIslandMediaView(string view) => SetIslandPage(view switch { "playlist" => 0, "lyrics" => 2, _ => 1 }, animate: false);

    private void LayoutIslandPages(double dragOffset, bool animate)
    {
        if (_pageMotion is null) return;
        var width = Math.Max(1, DynamicIslandMediaContent.Bounds.Width);
        for (var i = 0; i < _pageMotion.Length; i++)
        {
            var motion = _pageMotion[i];
            motion.Transitions = animate
                ? new Transitions { new DoubleTransition { Property = TranslateTransform.XProperty, Duration = TimeSpan.FromMilliseconds(240), Easing = new CubicEaseOut() } }
                : null;
            motion.X = (i - _islandPage) * width + dragOffset;
        }
        var dots = new[] { IslandDot0, IslandDot1, IslandDot2 };
        for (var i = 0; i < dots.Length; i++)
        {
            dots[i].Opacity = i == _islandPage ? 1 : 0.3;
            dots[i].Width = i == _islandPage ? 14 : 6;
        }
    }

    private void IslandDot_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { Tag: string tag } && int.TryParse(tag, out var page)) SetIslandPage(page);
        e.Handled = true;
    }

    private async void IslandLike_Click(object? sender, RoutedEventArgs e) => await RunMscAsync("like");
    private async void IslandShuffle_Click(object? sender, RoutedEventArgs e) => await RunMscAsync("shuffle", "toggle");

    private bool _updatingIslandProgress;

    private async void IslandProgressBar_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != VoltrixProgressBar.ValueProperty || _updatingIslandProgress || _mediaLengthSeconds <= 0) return;
        var seconds = (int)Math.Round(Math.Clamp(IslandProgressBar.Value, 0, _mediaLengthSeconds));
        _mediaPositionSeconds = seconds;
        IslandElapsed.Text = FormatTrackTime(seconds);
        await RunMscAsync("seek", seconds.ToString(CultureInfo.InvariantCulture));   // Musify's command; other players keep playing as before
    }

    /// <summary>Runs one `vlt.msf` command and returns what it printed (empty when it is not installed or fails).</summary>
    private static async Task<string> RunMscAsync(params string[] arguments)
    {
        var start = new ProcessStartInfo("vlt.msf") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return "";
            var output = await process.StandardOutput.ReadToEndAsync();
            await process.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(6)).Token);
            return output;
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException or OperationCanceledException) { return ""; }
    }

    private async Task LoadIslandPlaylistAsync()
    {
        var output = await RunMscAsync("queue");
        IslandPlaylistRows.Children.Clear();
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Contains('—')).Take(40).ToList();
        if (lines.Count == 0)
        {
            IslandPlaylistRows.Children.Add(new TextBlock { Text = "The queue is empty. Play something in Musify.", FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#9AA1AD")), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0) });
            return;
        }
        foreach (var line in lines)
        {
            var match = Regex.Match(line, @"^(?<artist>.+?)\s+—\s+(?<title>.+?)(?:\s+\[(?<time>[^\]]+)\])?$");
            if (!match.Success) continue;
            var artist = match.Groups["artist"].Value;
            var title = match.Groups["title"].Value;
            var playing = title.Equals(_mediaTitle, StringComparison.OrdinalIgnoreCase);
            var text = new StackPanel { Spacing = 1, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = artist, FontSize = 9.5, Foreground = new SolidColorBrush(Color.Parse("#D8D6E2")), TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = playing ? Voltrix.Shared.AccentTheme.Solid() : new SolidColorBrush(Color.Parse("#F3F0F7")) });
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            row.Children.Add(text);
            var time = new TextBlock { Text = match.Groups["time"].Value, FontSize = 9.5, Foreground = new SolidColorBrush(Color.Parse("#D8D6E2")), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
            Grid.SetColumn(time, 1);
            row.Children.Add(time);
            var button = new Button { Content = row, Classes = { "media-control" }, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Padding = new Thickness(8, 4) };
            var query = $"{artist},{title}";
            button.Click += async (_, _) =>
            {
                SetIslandPage(1);
                await RunMscAsync("play", query);
            };
            IslandPlaylistRows.Children.Add(button);
        }
    }

    private void UpdateIslandProgress()
    {
        var length = Math.Max(0, _mediaLengthSeconds);
        var position = Math.Clamp(_mediaPositionSeconds, 0, length > 0 ? length : double.MaxValue);
        IslandElapsed.Text = FormatTrackTime(position);
        IslandTotal.Text = length > 0 ? FormatTrackTime(length) : "-:--";
        _updatingIslandProgress = true;
        try
        {
            IslandProgressBar.Maximum = Math.Max(1, length);
            IslandProgressBar.Value = length > 0 ? Math.Clamp(position, 0, length) : 0;
        }
        finally
        {
            _updatingIslandProgress = false;
        }
        if (_islandPage == 2) UpdateLyricsView();
    }

    /// <summary>Finds the lyrics once per track, in Musify Android's order: an .lrc or .txt beside the song, then the lyrics inside its tags.</summary>
    private async Task LoadLyricsForAsync(string? url)
    {
        if (url == _lyricsFor) return;
        _lyricsFor = url;
        _lyricsData = null;
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.IsFile) return;
        var path = Uri.UnescapeDataString(uri.LocalPath);
        var raw = await Task.Run(() =>
        {
            var found = LyricsData.TryFindLrcFile(path);
            if (!string.IsNullOrWhiteSpace(found)) return found;
            try
            {
                using var tags = TagLib.File.Create(path);
                return tags.Tag?.Lyrics;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or TagLib.CorruptFileException or TagLib.UnsupportedFormatException) { return null; }
        });
        if (url != _lyricsFor) return;   // the track changed while this was being read
        _lyricsData = string.IsNullOrWhiteSpace(raw) ? null : LyricsData.Parse(raw);
    }

    private void UpdateLyricsView()
    {
        _lyricBlocks ??= [IslandLyric0, IslandLyric1, IslandLyric2, IslandLyric3, IslandLyric4];
        IslandLyricsTitle.Text = string.IsNullOrEmpty(_mediaArtist) ? _mediaTitle : $"{_mediaTitle} — {_mediaArtist}";
        var lines = _lyricsData?.Lines;
        if (lines is null || lines.Count == 0)
        {
            foreach (var block in _lyricBlocks) block.Text = "";
            IslandLyric2.Text = "No lyrics for this track";
            IslandLyric3.Text = "Embed them in the song, or put a .lrc beside it";
            return;
        }
        // a synced song follows the position; plain text shows from its first line
        var current = _lyricsData!.IsSynced ? _lyricsData.GetLineIndexForTime((long)(_mediaPositionSeconds * 1000 + 200)) : 0;
        for (var i = 0; i < _lyricBlocks.Length; i++)
        {
            var index = current - 2 + i;
            _lyricBlocks[i].Text = index >= 0 && index < lines.Count ? lines[index].Text : "";
        }
    }
}
