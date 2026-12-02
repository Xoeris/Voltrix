using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace VoltArx.Views;

public enum OverwriteChoice { Overwrite, Skip, Cancel }

public static class Dialogs
{
    /// <summary>Asks for an archive's password; null when the user cancels.</summary>
    public static async Task<string?> AskPasswordAsync(Window owner, string archiveName, bool wrong)
    {
        string? result = null;
        var window = new Window
        {
            Title = "Password required", Width = 440, SizeToContent = SizeToContent.Height, CanResize = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = VoltArx.Services.Theme.Brush("#202024"),
        };
        var box = new TextBox { PasswordChar = '•', PlaceholderText = "Password" };
        void Confirm() { if (!string.IsNullOrEmpty(box.Text)) { result = box.Text; window.Close(); } }
        var ok = new Button { Content = "Unlock", MinWidth = 96, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) => Confirm();
        var cancel = new Button { Content = "Cancel", MinWidth = 84, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => window.Close();
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Confirm(); e.Handled = true; }
            else if (e.Key == Key.Escape) { window.Close(); e.Handled = true; }
        };
        window.Opened += (_, _) => box.Focus();
        window.Content = new StackPanel
        {
            // The top margin keeps the text clear of the window buttons drawn over the top-right corner.
            Margin = new Thickness(18, 44, 18, 18), Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = wrong ? $"Wrong password. Try again for \"{archiveName}\"." : $"\"{archiveName}\" is protected by a password.",
                    Foreground = VoltArx.Services.Theme.Brush(wrong ? "#FF7474" : "#E6E6EE"), TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
                box,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
            },
        };
        await window.ShowDialog(owner);
        return result;
    }

    /// <summary>Asks what to do when extraction would replace files that already exist. Closing the window cancels.</summary>
    public static async Task<OverwriteChoice> AskOverwriteAsync(Window owner, int existing)
    {
        var choice = OverwriteChoice.Cancel;
        var window = new Window
        {
            Title = "Files already exist",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = VoltArx.Services.Theme.Brush("#202024"),
        };

        Button Choice(string text, OverwriteChoice value)
        {
            var button = new Button { Content = text, MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
            button.Click += (_, _) => { choice = value; window.Close(); };
            return button;
        }

        window.Content = new StackPanel
        {
            Margin = new Thickness(18),
            Spacing = 16,
            Children =
            {
                new TextBlock
                {
                    Text = existing == 1 ? "1 file in the destination already exists." : $"{existing} files in the destination already exist.",
                    Foreground = VoltArx.Services.Theme.Brush("#E6E6EE"),
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { Choice("Overwrite", OverwriteChoice.Overwrite), Choice("Skip existing", OverwriteChoice.Skip), Choice("Cancel", OverwriteChoice.Cancel) },
                },
            },
        };
        await window.ShowDialog(owner);
        return choice;
    }

}
