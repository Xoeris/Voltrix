using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;

namespace Medialux.Views;

public partial class PhotosPage : UserControl, IActivatablePage
{
    private readonly MediaGalleryService _gallery;
    private readonly AppSettings _settings;
    private string _activeFilter = "All";
    private CancellationTokenSource? _renderCts;
    private IReadOnlyList<MediaItemModel> _currentList = Array.Empty<MediaItemModel>();

    public PhotosPage()
    {
        InitializeComponent();
        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        _gallery.LibraryChanged += () => Dispatcher.UIThread.Post(RebuildGrid);
    }

    public void OnActivated() => RebuildGrid();

    public void RefreshTileSize() => RebuildGrid();

    private void Filter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        _activeFilter = tag;
        foreach (var btn in new[] { FilterAllBtn, FilterPhotosBtn, FilterVideosBtn, FilterFavBtn })
            btn.Classes.Set("accent", Equals(btn.Tag, tag));
        RebuildGrid();
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
        => await MainWindow.Instance.PickMediaFolderAsync();

    private async void Refresh_Click(object? sender, RoutedEventArgs e)
        => await _gallery.ScanAsync();

    public void RebuildGrid()
    {
        _renderCts?.Cancel();
        _renderCts = new CancellationTokenSource();
        var ct = _renderCts.Token;

        _currentList = _gallery.GetFiltered(_activeFilter);
        int photos = _currentList.Count(i => !i.IsVideo);
        int videos = _currentList.Count(i => i.IsVideo);
        SubtitleText.Text = _currentList.Count == 0
            ? "0 items"
            : $"{_currentList.Count:N0} items · {photos:N0} photos · {videos:N0} videos";

        GroupsHost.Children.Clear();
        EmptyState.IsVisible = _currentList.Count == 0;
        if (_currentList.Count == 0) return;

        double tile = Math.Clamp(_settings.TileSize, 120, 280);
        // Group chronologically by DateGroupKey (Today, Yesterday, August 19, 2026, etc.)
        var groups = _currentList
            .GroupBy(i => i.DateGroupKey)
            .Take(60)
            .ToList();

        foreach (var group in groups)
        {
            var headerRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Margin = new Thickness(0, 0, 0, 10)
            };
            headerRow.Children.Add(new TextBlock
            {
                Text = group.Key,
                FontSize = 15,
                FontWeight = FontWeight.Bold,
                Foreground = this.TryFindResource("TextPrimaryBrush", out var p) && p is IBrush pb ? pb : Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
            headerRow.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#220A84C6")),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = group.Count().ToString(),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = new SolidColorBrush(Color.Parse("#0A84C6"))
                }
            });

            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var item in group.Take(120))
            {
                var captured = item;
                wrap.Children.Add(MediaTileBuilder.CreateMediaTile(
                    captured,
                    _gallery,
                    tile,
                    tile,
                    openItem => MainWindow.Instance.OpenMediaViewer(_currentList, openItem),
                    ct: ct));
            }

            var section = new StackPanel();
            section.Children.Add(headerRow);
            section.Children.Add(wrap);
            GroupsHost.Children.Add(section);
        }
    }
}
