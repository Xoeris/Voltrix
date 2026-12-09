using Medialux.Core;
using Medialux.Views;

namespace Voltrix.Filewave;

/// <summary>Hosts Medialux's own photo and video viewer inside Filewave, the same way the XoArx viewer is hosted.</summary>
public partial class MainWindow
{
    private MediaViewerOverlay? _mediaViewer;

    private bool IsMediaViewerOpen => _mediaViewer?.IsOpen == true;

    /// <summary>Opens a photo or video, with the others in its folder to step through. False when it is not one.</summary>
    private bool TryOpenMediaViewer(string path)
    {
        var (list, item) = MediaGalleryService.ForFile(path);
        if (item is null) return false;
        if (_mediaViewer is null)
        {
            _mediaViewer = new MediaViewerOverlay { IsVisible = false };
            _mediaViewer.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty && !_mediaViewer.IsVisible) FilesList.Focus();
            };
            MediaViewerHost.Children.Add(_mediaViewer);
        }
        _mediaViewer.Open(list, item);
        SetStatus($"Opened {item.FileName} with Medialux");
        return true;
    }
}
