using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;

namespace Medialux.Views;

public partial class CollectionsPage : UserControl, IActivatablePage
{
    private readonly MediaGalleryService _gallery;
    private readonly AppSettings _settings;
    private MediaAlbumModel? _openAlbum;
    private CancellationTokenSource? _cts;

    public CollectionsPage()
    {
        InitializeComponent();
        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        _gallery.LibraryChanged += () => Dispatcher.UIThread.Post(Rebuild);
    }

    public void OnActivated() => Rebuild();

    private void BackToCollections_Click(object? sender, RoutedEventArgs e)
    {
        _openAlbum = null;
        Rebuild();
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
        => await MainWindow.Instance.PickMediaFolderAsync();

    public void Rebuild()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var (pinned, folders) = _gallery.GetCollections();

        if (_openAlbum != null)
        {
            // Refresh open album reference from latest scan
            _openAlbum = pinned.Concat(folders).FirstOrDefault(a => a.Key == _openAlbum.Key);
        }

        if (_openAlbum != null)
        {
            BackToCollectionsBtn.IsVisible = true;
            HeaderTitle.Text = _openAlbum.Name;
            HeaderSubtitle.Text = _openAlbum.Subtitle;
            OverviewHost.IsVisible = false;
            AlbumDetailWrap.IsVisible = true;
            AlbumDetailWrap.Children.Clear();

            double tile = Math.Clamp(_settings.TileSize, 120, 280);
            var list = _openAlbum.Items;
            foreach (var item in list.Take(250))
            {
                var captured = item;
                AlbumDetailWrap.Children.Add(MediaTileBuilder.CreateMediaTile(
                    captured,
                    _gallery,
                    tile,
                    tile,
                    openItem => MainWindow.Instance.OpenMediaViewer(list, openItem),
                    ct: ct));
            }
            return;
        }

        BackToCollectionsBtn.IsVisible = false;
        HeaderTitle.Text = "Collections";
        HeaderSubtitle.Text = $"{folders.Count} album{(folders.Count == 1 ? "" : "s")} · {_gallery.TotalCount:N0} items";
        OverviewHost.IsVisible = true;
        AlbumDetailWrap.IsVisible = false;

        PinnedWrap.Children.Clear();
        AlbumsWrap.Children.Clear();

        foreach (var smart in pinned)
            PinnedWrap.Children.Add(CreateAlbumCard(smart, isSmart: true, ct));

        foreach (var folder in folders)
            AlbumsWrap.Children.Add(CreateAlbumCard(folder, isSmart: false, ct));
    }

    private Border CreateAlbumCard(MediaAlbumModel album, bool isSmart, CancellationToken ct)
    {
        double w = isSmart ? 210 : 200;
        double h = isSmart ? 120 : 180;

        var img = new Image { Stretch = Stretch.UniformToFill };
        var fallback = new PathIcon
        {
            Width = 30,
            Height = 30,
            Foreground = new SolidColorBrush(Color.Parse(isSmart ? "#FFC94A" : "#5A5A6A")),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Data = Geometry.Parse(album.Key switch
            {
                "__smart_favorites" => "M12,21.35L10.55,20.03C5.4,15.36 2,12.27 2,8.5C2,5.41 4.42,3 7.5,3C9.24,3 10.91,3.81 12,5.08C13.09,3.81 14.76,3 16.5,3C19.58,3 22,5.41 22,8.5C22,12.27 18.6,15.36 13.45,20.03L12,21.35Z",
                "__smart_videos" => "M17,10.5V7A1,1 0 0,0 16,6H4A1,1 0 0,0 3,7V17A1,1 0 0,0 4,18H16A1,1 0 0,0 17,17V13.5L21,17.5V6.5L17,10.5Z",
                _ => "M20,6H12L10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6Z"
            })
        };

        var grid = new Grid();
        grid.Children.Add(fallback);
        grid.Children.Add(img);
        grid.Children.Add(new Border
        {
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0.25, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new GradientStop(Color.Parse("#18000000"), 0),
                    new GradientStop(Color.Parse("#D80A0A10"), 1)
                }
            }
        });

        var info = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 12, 10),
            Spacing = 2,
            Children =
            {
                new TextBlock
                {
                    Text = album.Name,
                    FontSize = 14,
                    FontWeight = FontWeight.Bold,
                    Foreground = Brushes.White,
                    TextTrimming = TextTrimming.CharacterEllipsis
                },
                new TextBlock
                {
                    Text = album.Subtitle,
                    FontSize = 11.5,
                    Foreground = new SolidColorBrush(Color.Parse("#C0C0D0"))
                }
            }
        };
        grid.Children.Add(info);

        var card = new Border
        {
            Width = w,
            Height = h,
            CornerRadius = new CornerRadius(14),
            ClipToBounds = true,
            Background = new SolidColorBrush(Color.Parse(isSmart ? "#1F1D18" : "#1D1D24")),
            BorderBrush = new SolidColorBrush(Color.Parse(isSmart ? "#44FFC94A" : "#2D2D38")),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 12),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid
        };

        card.PointerEntered += (_, _) => card.BorderBrush = new SolidColorBrush(Color.Parse("#FFC94A"));
        card.PointerExited += (_, _) => card.BorderBrush = new SolidColorBrush(Color.Parse(isSmart ? "#44FFC94A" : "#2D2D38"));
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
            {
                _openAlbum = album;
                Rebuild();
            }
        };

        if (album.CoverItem != null)
        {
            var cover = album.CoverItem;
            _ = Task.Run(async () =>
            {
                var bmp = await _gallery.LoadThumbnailAsync(cover, 360, ct);
                if (bmp != null && !ct.IsCancellationRequested)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        img.Source = bmp;
                        fallback.IsVisible = false;
                    }, DispatcherPriority.Background);
                }
            }, ct);
        }

        return card;
    }
}
