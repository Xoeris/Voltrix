using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;

namespace Medialux.Views;

public partial class VideosPage : UserControl, IActivatablePage
{
    private readonly MediaGalleryService _gallery;
    private CancellationTokenSource? _cts;

    public VideosPage()
    {
        InitializeComponent();
        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
        _gallery.LibraryChanged += () => Dispatcher.UIThread.Post(Rebuild);
    }

    public void OnActivated() => Rebuild();

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
        => await _gallery.ScanAsync();

    public void Rebuild()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var videos = _gallery.GetFiltered("Videos");
        SubtitleText.Text = $"{videos.Count:N0} video{(videos.Count == 1 ? "" : "s")}";
        VideosWrap.Children.Clear();
        EmptyState.IsVisible = videos.Count == 0;

        foreach (var item in videos.Take(200))
        {
            var captured = item;
            VideosWrap.Children.Add(MediaTileBuilder.CreateMediaTile(
                captured,
                _gallery,
                width: 248,
                height: 152,
                openItem => MainWindow.Instance.OpenMediaViewer(videos, openItem),
                ct: ct));
        }
    }
}
