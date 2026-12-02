using System;
using System.IO;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Voltrix.Shared;

/// <summary>
/// Asks the Voltrix compositor to open the App Window Titlebar Right-Click Context Menu
/// at the current pointer position when the user right-clicks empty titlebar space
/// (keeping in-app tab right-click context menus completely separate).
/// </summary>
public static class TitlebarMenu
{
    /// <summary>Opens the menu on a right-click anywhere on <paramref name="bar"/> except its buttons, menus and text boxes.</summary>
    public static void Attach(Control bar) => bar.PointerPressed += (_, e) =>
    {
        if (!e.GetCurrentPoint(bar).Properties.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node is not null && node != bar; node = node.GetVisualParent())
            if (node is Button or Menu or MenuItem or TextBox) return;
        if (Request()) e.Handled = true;
    };

    public static bool Request()
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return false;
        try
        {
            var path = Path.Combine(directory, "dock-action");
            var tmp = path + $".menu-{Environment.ProcessId}.tmp";
            File.WriteAllText(tmp, "window-menu\n");
            File.Move(tmp, path, true);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }
}
