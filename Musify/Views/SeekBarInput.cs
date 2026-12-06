using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Musify.ViewModels;

namespace Musify.Views;

/// <summary>
/// Makes a seek slider seek only when the user moves it (click, drag, arrow keys). The slider also changes value on
/// its own: it follows playback, and when a new song is shorter than the old position, it clamps to the new maximum.
/// Treating those programmatic changes as a seek jumped new songs straight to their end, so they stopped at once.
/// </summary>
public static class SeekBarInput
{
    public static void Attach(XimeProgressBar slider, PlayerViewModel player)
    {
        bool dragging = false;
        // handledEventsToo: the slider's thumb and track mark these events handled before they reach us.
        slider.AddHandler(InputElement.PointerPressedEvent, (_, _) => dragging = true, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        slider.AddHandler(InputElement.PointerReleasedEvent, (_, _) =>
        {
            if (!dragging) return;
            dragging = false;
            player.SeekTo((long)slider.Value);
        }, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);
        // While held, follow the thumb live (as before) so playback updates can't pull it back under the pointer.
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property == XimeProgressBar.ValueProperty && dragging)
            {
                double newValue = (double)e.NewValue!;
                if (Math.Abs(newValue - player.Position) > 1500) player.SeekTo((long)newValue);
            }
        };
        slider.AddHandler(InputElement.PointerCaptureLostEvent, (_, _) => dragging = false, RoutingStrategies.Bubble, handledEventsToo: true);
        // Keyboard: arrow keys / Home / End on a focused slider.
        slider.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                player.SeekTo((long)slider.Value);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }
}
