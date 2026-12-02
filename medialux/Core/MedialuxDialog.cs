using Avalonia.Controls;

namespace Medialux.Core;

/// <summary>Medialux's message boxes, drawn by the shared Xoeris dialog (Horizone IDE design, XoerisDialog.cs).</summary>
public static class MedialuxDialog
{
    public static Task ShowAsync(Window owner, string message, string title = "Medialux") =>
        XoerisDialog.AlertAsync(owner, message, title, XoerisKind.Info);

    public static Task<bool> ShowConfirmAsync(Window owner, string message, string title = "Confirm") =>
        XoerisDialog.ConfirmAsync(owner, message, title, okText: "Yes", cancelText: "No");
}
