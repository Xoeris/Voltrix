using System.Linq;
using Avalonia;
using Avalonia.Controls;
using VoltDsk;
using XIME.Animation;

namespace VoltLck;

public partial class MainWindow
{
    /// <summary>The desktop's motion: the screen's blocks flow in when it opens, and cards flow their content when shown.</summary>
    private void WireCinematicMotion()
    {
        Cinematic.UseWelcomerSpring();
        Cinematic.Cascade(PasswordCard);
        Cinematic.Cascade(MediaCard);
        MediaCard.PropertyChanged += (_, e) =>
        {
            if (e.Property == Visual.IsVisibleProperty && e.NewValue is true) MorphAnimator.MorphOpen(null, MediaCard, DesktopRoot);
        };
        Opened += (_, _) =>
        {
            // Each column or row of blocks on the screen, apart from the wallpaper, shade and splash.
            foreach (var layer in DesktopRoot.Children.Where(child => child is Viewbox or Grid))
                Cinematic.FlowRowsSoon(layer);
        };
    }
}
