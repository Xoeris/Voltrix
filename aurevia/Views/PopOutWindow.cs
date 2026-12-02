using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Aurevia.Views;

/// <summary>
/// Opera GX "Video pop-out": a small always-on-top window. The tab's own web view is reparented into it (no reload, playback
/// continues) and the page script lifts the video out to fill the view; closing the window hands the page back to its tab.
/// </summary>
public sealed class PopOutWindow : Window
{
    public PopOutWindow(string title)
    {
        Title = "Pop-out: " + title;
        Width = 520; Height = 300; MinWidth = 240; MinHeight = 140;
        Topmost = true;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opened += (_, _) =>
        {
            // bottom-right corner of the screen, like GX
            var area = (Screens.ScreenFromWindow(this) ?? Screens.Primary)?.WorkingArea;
            if (area is { } a)
            {
                double s = RenderScaling;
                Position = new PixelPoint(a.Right - (int)(Width * s) - 24, a.Bottom - (int)(Height * s) - 24);
            }
        };
    }
}
