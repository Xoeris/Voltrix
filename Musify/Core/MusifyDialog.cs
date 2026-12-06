using Avalonia.Controls;

namespace Musify.Core;

/// <summary>Musify's message boxes, drawn by the shared Xoeris dialog (Horizone IDE design, XoerisDialog.cs).</summary>
public static class MusifyDialog
{
    public static Task ShowAsync(Window owner, string message, string title = "Musify") =>
        XoerisDialog.AlertAsync(owner, message, title, XoerisKind.Info);

    public static Task<bool> ShowConfirmAsync(Window owner, string message, string title = "Confirm") =>
        XoerisDialog.ConfirmAsync(owner, message, title, okText: "Yes", cancelText: "No");
}
