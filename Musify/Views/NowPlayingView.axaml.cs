using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using Musify.ViewModels;
using XIME.Core.Models;

namespace Musify.Views;

public partial class NowPlayingView : UserControl
{
    private static readonly IBrush QueueTitleBrush = new SolidColorBrush(Color.Parse("#F0F0F5"));
    private static readonly IBrush QueueArtistBrush = new SolidColorBrush(Color.Parse("#888899"));
    private readonly PlayerViewModel _player;

    public NowPlayingView()
    {
        InitializeComponent();
        _player = App.Services.GetRequiredService<PlayerViewModel>();
        DataContext = _player;

        // Compact queue rows (title / artist); click jumps to that song, keeping the queue.
        QueueList.ItemTemplate = new FuncDataTemplate<Track>((track, _) =>
        {
            var row = new Border { Classes = { "trackRow" }, Padding = new Avalonia.Thickness(8, 6) };
            row.Child = new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = track?.Title, Foreground = QueueTitleBrush, FontSize = 13, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = track?.Artist, Foreground = QueueArtistBrush, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis },
                },
            };
            row.Tapped += (_, _) => { if (row.DataContext is Track t) _player.PlayFromQueue(t); };
            return row;
        });

        QueueEmpty.IsVisible = _player.Queue.Count == 0;
        _player.Queue.CollectionChanged += (_, _) => QueueEmpty.IsVisible = _player.Queue.Count == 0;
        BtnRepeat.Classes.Set("on", _player.RepeatMode != XIME.Media.RepeatMode.Off);
        _player.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlayerViewModel.RepeatMode)) BtnRepeat.Classes.Set("on", _player.RepeatMode != XIME.Media.RepeatMode.Off);
        };
        SeekBarInput.Attach(SeekSlider, _player);
        SizeChanged += (_, _) => { if (IsVisible) AlbumBackdrop.CaptureBelow(this); };
        _player.PropertyChanged += (_, e) =>
        {
            // The covered player bar changes with the track; re-snapshot once its bindings have updated.
            if (e.PropertyName == nameof(PlayerViewModel.CurrentTrack) && IsVisible)
                Avalonia.Threading.Dispatcher.UIThread.Post(() => AlbumBackdrop.CaptureBelow(this), Avalonia.Threading.DispatcherPriority.Background);
        };
        LyricsDisplay.SeekRequested += timeMs => _player.SeekTo(timeMs);
        AttachedToVisualTree += (_, _) =>
        {
            AlbumBackdrop.SetAnimating(IsVisible);
            LyricsDisplay.SetAnimating(IsVisible);
            NowPlayingSpectrum.SpectrumEnabled = IsVisible;
        };
    }

    public event System.Action<bool>? VisibilityToggled;

    /// <summary>Where the player morphs from and back to (the control that opened it).</summary>
    private Control? _morphSource;

    public void Open(Control? source = null)
    {
        _morphSource = source ?? _morphSource;
        XIME.Animation.MorphAnimator.MorphOpen(_morphSource, this, TopLevel.GetTopLevel(this));
        IsVisible = true;
        UpdateLayout();
        AlbumBackdrop.CaptureBelow(this);
        AlbumBackdrop.SetAnimating(true);
        LyricsDisplay.SetAnimating(true);
        NowPlayingSpectrum.SpectrumEnabled = true;
        VisibilityToggled?.Invoke(true);
    }

    public void Close()
    {
        AlbumBackdrop.SetAnimating(false);
        LyricsDisplay.SetAnimating(false);
        NowPlayingSpectrum.SpectrumEnabled = false;
        VisibilityToggled?.Invoke(false);
        XIME.Animation.MorphAnimator.MorphClose(this, _morphSource, TopLevel.GetTopLevel(this), () => IsVisible = false);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
}


