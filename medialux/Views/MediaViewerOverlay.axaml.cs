using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;

namespace Medialux.Views;

public partial class MediaViewerOverlay : UserControl
{
    private readonly MediaGalleryService _gallery;
    private IReadOnlyList<MediaItemModel> _list = Array.Empty<MediaItemModel>();
    private int _index = -1;
    private double _zoom = 1.0;
    private double _angle = 0.0;
    private DispatcherTimer? _slideshowTimer;
    private Bitmap? _loadedBitmap;

    public bool IsOpen => IsVisible;

    public MediaViewerOverlay()
    {
        InitializeComponent();
        _gallery = App.Services.GetRequiredService<MediaGalleryService>();
    }

    public void Open(IReadOnlyList<MediaItemModel> list, MediaItemModel item)
    {
        if (list.Count == 0) return;
        _list = list;
        _index = -1;
        for (int i = 0; i < _list.Count; i++)
        {
            if (string.Equals(_list[i].FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _index = i;
                break;
            }
        }
        if (_index < 0) _index = 0;

        IsVisible = true;
        ShowCurrent();
        Focus();
    }

    public void Close()
    {
        StopSlideshow();
        IsVisible = false;
        MainImage.Source = null;
        _loadedBitmap?.Dispose();
        _loadedBitmap = null;
    }

    public bool HandleKeyDown(KeyEventArgs e)
    {
        if (!IsVisible) return false;
        switch (e.Key)
        {
            case Key.Escape: Close(); return true;
            case Key.Left: Prev(); return true;
            case Key.Right: Next(); return true;
            case Key.OemPlus:
            case Key.Add: SetZoom(_zoom + 0.25); return true;
            case Key.OemMinus:
            case Key.Subtract: SetZoom(_zoom - 0.25); return true;
            case Key.D0: SetZoom(1.0); return true;
            case Key.R: Rotate90(); return true;
            case Key.F: ToggleFavorite(); return true;
            case Key.I: InfoDrawer.IsVisible = !InfoDrawer.IsVisible; return true;
            case Key.Space: ToggleSlideshow(); return true;
            default: return false;
        }
    }

    private void ShowCurrent()
    {
        if (_index < 0 || _index >= _list.Count) return;
        var item = _list[_index];

        _zoom = 1.0;
        _angle = 0.0;
        ApplyTransform();

        TitleText.Text = item.FileName;
        SubtitleText.Text = $"{item.AlbumName} · {item.FormattedDate} · {item.FormattedSize}";
        CounterText.Text = $"{_index + 1} / {_list.Count}";
        PrevBtn.IsVisible = _index > 0;
        NextBtn.IsVisible = _index < _list.Count - 1;
        UpdateFavoriteButton(item);

        InfoName.Text = item.FileName;
        InfoAlbum.Text = item.AlbumName;
        InfoSize.Text = item.FormattedSize;
        InfoDate.Text = item.FormattedDate;
        InfoPath.Text = item.FilePath;

        VideoOverlayCard.IsVisible = item.IsVideo;
        VideoTitleText.Text = item.FileName;
        RotateBtn.IsVisible = !item.IsVideo;
        ZoomInBtn.IsVisible = !item.IsVideo;
        ZoomOutBtn.IsVisible = !item.IsVideo;
        ZoomResetBtn.IsVisible = !item.IsVideo;

        _loadedBitmap?.Dispose();
        _loadedBitmap = null;
        MainImage.Source = null;
        DimensionsFooter.Text = item.IsVideo ? $"{item.Extension} Video" : "";
        InfoType.Text = item.IsVideo ? $"{item.Extension} Video" : $"{item.Extension} Image";

        var targetPath = item.FilePath;
        _ = Task.Run(async () =>
        {
            Bitmap? bmp = null;
            if (!item.IsVideo)
            {
                try
                {
                    using var fs = File.OpenRead(targetPath);
                    bmp = new Bitmap(fs);
                }
                catch { }
            }
            else
            {
                bmp = await _gallery.LoadThumbnailAsync(item, 960);
            }

            Dispatcher.UIThread.Post(() =>
            {
                if (!IsVisible || _index < 0 || _index >= _list.Count || _list[_index].FilePath != targetPath)
                {
                    if (!item.IsVideo) bmp?.Dispose();
                    return;
                }
                if (!item.IsVideo) _loadedBitmap = bmp;
                MainImage.Source = bmp;
                if (bmp != null && !item.IsVideo)
                {
                    var dims = $"{bmp.PixelSize.Width} × {bmp.PixelSize.Height}";
                    DimensionsFooter.Text = $"{dims} · {item.Extension}";
                    InfoType.Text = $"{item.Extension} Image · {dims}";
                }
            });
        });
    }

    private void UpdateFavoriteButton(MediaItemModel item)
    {
        FavBtn.Content = item.IsFavorite ? "♥ Favorited" : "♡ Favorite";
        FavBtn.Classes.Set("accent", item.IsFavorite);
    }

    private void ApplyTransform()
    {
        ZoomResetBtn.Content = $"{(int)Math.Round(_zoom * 100)}%";
        var group = new TransformGroup();
        group.Children.Add(new RotateTransform(_angle));
        group.Children.Add(new ScaleTransform(_zoom, _zoom));
        MainImage.RenderTransform = group;
    }

    private void SetZoom(double z)
    {
        _zoom = Math.Clamp(z, 0.25, 5.0);
        ApplyTransform();
    }

    private void Rotate90()
    {
        _angle = (_angle + 90) % 360;
        ApplyTransform();
    }

    private void Prev()
    {
        if (_index > 0) { _index--; ShowCurrent(); }
    }

    private void Next()
    {
        if (_index < _list.Count - 1) { _index++; ShowCurrent(); }
        else if (_slideshowTimer?.IsEnabled == true) { _index = 0; ShowCurrent(); }
    }

    private void ToggleFavorite()
    {
        if (_index < 0 || _index >= _list.Count) return;
        var item = _list[_index];
        _gallery.ToggleFavorite(item);
        UpdateFavoriteButton(item);
    }

    private void ToggleSlideshow()
    {
        if (_slideshowTimer?.IsEnabled == true)
        {
            StopSlideshow();
            return;
        }
        _slideshowTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _slideshowTimer.Tick -= SlideshowTick;
        _slideshowTimer.Tick += SlideshowTick;
        _slideshowTimer.Start();
        SlideshowBtn.Content = "❚❚ Slideshow";
        SlideshowBtn.Classes.Set("accent", true);
    }

    private void SlideshowTick(object? sender, EventArgs e) => Next();

    private void StopSlideshow()
    {
        _slideshowTimer?.Stop();
        SlideshowBtn.Content = "▶ Slideshow";
        SlideshowBtn.Classes.Set("accent", false);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();
    private void Prev_Click(object? sender, RoutedEventArgs e) => Prev();
    private void Next_Click(object? sender, RoutedEventArgs e) => Next();
    private void Fav_Click(object? sender, RoutedEventArgs e) => ToggleFavorite();
    private void Rotate_Click(object? sender, RoutedEventArgs e) => Rotate90();
    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom + 0.25);
    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => SetZoom(_zoom - 0.25);
    private void ZoomReset_Click(object? sender, RoutedEventArgs e) => SetZoom(1.0);
    private void Slideshow_Click(object? sender, RoutedEventArgs e) => ToggleSlideshow();
    private void ToggleInfo_Click(object? sender, RoutedEventArgs e) => InfoDrawer.IsVisible = !InfoDrawer.IsVisible;

    private void RevealFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (_index >= 0 && _index < _list.Count)
            MediaGalleryService.RevealInFolder(_list[_index].FilePath);
    }

    private void OpenExternal_Click(object? sender, RoutedEventArgs e)
    {
        if (_index >= 0 && _index < _list.Count)
            MediaGalleryService.OpenExternally(_list[_index].FilePath);
    }

    private void PlayVideo_Click(object? sender, RoutedEventArgs e)
    {
        if (_index < 0 || _index >= _list.Count) return;
        double speed = 1.0;
        if (SpeedCombo.SelectedItem is ComboBoxItem { Tag: string s } &&
            double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            speed = parsed;
        MediaGalleryService.PlayVideoWithSpeed(_list[_index].FilePath, speed);
    }

    private void Stage_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_index >= 0 && _index < _list.Count && !_list[_index].IsVideo)
        {
            SetZoom(_zoom + (e.Delta.Y > 0 ? 0.15 : -0.15));
            e.Handled = true;
        }
    }

    private void Stage_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_index >= 0 && _index < _list.Count && !_list[_index].IsVideo)
            SetZoom(Math.Abs(_zoom - 1.0) < 0.05 ? 2.0 : 1.0);
    }
}
