using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Medialux.Core;

namespace Medialux.Views;

/// <summary>Builds consistent rounded photo/video tile cards with async thumbnail loading.</summary>
public static class MediaTileBuilder
{
    public static Border CreateMediaTile(
        MediaItemModel item,
        MediaGalleryService gallery,
        double width,
        double height,
        Action<MediaItemModel> onOpen,
        Action<MediaItemModel>? onToggleFavorite = null,
        CancellationToken ct = default)
    {
        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        var placeholderIcon = new PathIcon
        {
            Width = 28,
            Height = 28,
            Foreground = new SolidColorBrush(Color.Parse("#4A4A5A")),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Data = Geometry.Parse(item.IsVideo
                ? "M8,5.14V19.14L19,12.14L8,5.14Z"
                : "M21,19V5C21,3.89 20.1,3 19,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19M8.5,13.5L11,16.5L14.5,12L19,18H5L8.5,13.5Z")
        };

        var grid = new Grid();
        grid.Children.Add(placeholderIcon);
        grid.Children.Add(image);

        // Subtle bottom gradient scrim for readability
        grid.Children.Add(new Border
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Height = 44,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops = new GradientStops
                {
                    new GradientStop(Color.Parse("#00000000"), 0),
                    new GradientStop(Color.Parse("#B8000000"), 1)
                }
            }
        });

        // Video badge pill (top-left)
        if (item.IsVideo)
        {
            var pill = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                Padding = new Thickness(7, 3),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.Parse("#CC111116")),
                BorderBrush = new SolidColorBrush(Color.Parse("#44FFC94A")),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    Children =
                    {
                        new PathIcon
                        {
                            Width = 9,
                            Height = 9,
                            Foreground = new SolidColorBrush(Color.Parse("#FFC94A")),
                            Data = Geometry.Parse("M8,5.14V19.14L19,12.14L8,5.14Z")
                        },
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(item.DurationText) ? "VIDEO" : item.DurationText,
                            FontSize = 10,
                            FontWeight = FontWeight.Bold,
                            Foreground = Brushes.White
                        }
                    }
                }
            };
            grid.Children.Add(pill);
        }

        // Favorite toggle button (top-right)
        var favIcon = new PathIcon
        {
            Width = 13,
            Height = 13,
            Foreground = item.IsFavorite
                ? new SolidColorBrush(Color.Parse("#FFC94A"))
                : new SolidColorBrush(Color.Parse("#CCFFFFFF")),
            Data = Geometry.Parse("M12,21.35L10.55,20.03C5.4,15.36 2,12.27 2,8.5C2,5.41 4.42,3 7.5,3C9.24,3 10.91,3.81 12,5.08C13.09,3.81 14.76,3 16.5,3C19.58,3 22,5.41 22,8.5C22,12.27 18.6,15.36 13.45,20.03L12,21.35Z")
        };
        var favBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(6),
            Width = 26,
            Height = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(13),
            Background = new SolidColorBrush(Color.Parse("#88000000")),
            BorderThickness = new Thickness(0),
            Cursor = new Cursor(StandardCursorType.Hand),
            Opacity = item.IsFavorite ? 1.0 : 0.0,
            Content = favIcon
        };
        favBtn.Click += (_, e) =>
        {
            e.Handled = true;
            if (onToggleFavorite != null)
            {
                onToggleFavorite(item);
            }
            else
            {
                gallery.ToggleFavorite(item);
            }
            favIcon.Foreground = item.IsFavorite
                ? new SolidColorBrush(Color.Parse("#FFC94A"))
                : new SolidColorBrush(Color.Parse("#CCFFFFFF"));
            favBtn.Opacity = item.IsFavorite ? 1.0 : 0.85;
        };
        grid.Children.Add(favBtn);

        // Filename footer
        grid.Children.Add(new TextBlock
        {
            Text = item.FileName,
            FontSize = 11,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidColorBrush(Color.Parse("#EAEAF2")),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(9, 0, 9, 7),
            IsHitTestVisible = false
        });

        var card = new Border
        {
            Width = width,
            Height = height,
            CornerRadius = new CornerRadius(12),
            ClipToBounds = true,
            Background = new SolidColorBrush(Color.Parse("#1D1D24")),
            BorderBrush = new SolidColorBrush(Color.Parse("#2B2B36")),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 10),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid
        };

        card.PointerEntered += (_, _) =>
        {
            card.BorderBrush = new SolidColorBrush(Color.Parse("#FFC94A"));
            favBtn.Opacity = 1.0;
        };
        card.PointerExited += (_, _) =>
        {
            card.BorderBrush = new SolidColorBrush(Color.Parse("#2B2B36"));
            favBtn.Opacity = item.IsFavorite ? 1.0 : 0.0;
        };
        card.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                onOpen(item);
        };

        // Load thumbnail lazily in background
        _ = Task.Run(async () =>
        {
            var bmp = await gallery.LoadThumbnailAsync(item, (int)Math.Max(320, width * 1.6), ct);
            if (bmp != null && !ct.IsCancellationRequested)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    image.Source = bmp;
                    placeholderIcon.IsVisible = false;
                }, DispatcherPriority.Background);
            }
        }, ct);

        return card;
    }
}
