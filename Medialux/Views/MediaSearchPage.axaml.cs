using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;

namespace Medialux.Views;

public partial class MediaSearchPage : UserControl, IActivatablePage
{
    private readonly MediaGalleryService _gallery;
    private readonly AppSettings _settings;
    private string _filter = "All";
    private CancellationTokenSource? _cts;

    public MediaSearchPage()
    {
        InitializeComponent();
        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        QueryBox.TextChanged += (_, _) => Rebuild();
        _gallery.LibraryChanged += () => Dispatcher.UIThread.Post(Rebuild);
    }

    public void OnActivated()
    {
        Rebuild();
        QueryBox.Focus();
    }

    private void Filter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _filter = tag;
        foreach (var b in new[] { ChipAll, ChipPhotos, ChipVideos, ChipFavs })
            b.Classes.Set("accent", Equals(b.Tag, tag));
        Rebuild();
    }

    private void Rebuild()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var items = _gallery.GetFiltered(_filter, QueryBox.Text);
        ResultSummary.Text = $"{items.Count:N0} matching item{(items.Count == 1 ? "" : "s")}";
        ResultsWrap.Children.Clear();

        double tile = Math.Clamp(_settings.TileSize, 120, 280);
        foreach (var item in items.Take(160))
        {
            var captured = item;
            ResultsWrap.Children.Add(MediaTileBuilder.CreateMediaTile(
                captured,
                _gallery,
                tile,
                tile,
                openItem => MainWindow.Instance.OpenMediaViewer(items, openItem),
                ct: ct));
        }
    }
}
