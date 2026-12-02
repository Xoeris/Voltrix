using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Voltrix.Filewave;

/// <summary>
/// In-place rename, like Windows 11: the file name turns into a text box. Enter or clicking away saves, Escape cancels.
/// The name text is hidden while editing and restored afterwards; the text box lives in the same panel.
/// </summary>
public partial class MainWindow
{
    private TextBox? _inlineBox;
    private Control? _inlineHidden;
    private FileEntry? _inlineEntry;

    /// <summary>True when the visual is the file-name text of this list item (tagged "name" in the item templates).</summary>
    private static bool IsNameTarget(Visual source, ListBoxItem item) =>
        source.GetSelfAndVisualAncestors().TakeWhile(visual => !ReferenceEquals(visual, item)).OfType<Control>()
            .Any(control => control.Tag as string == "name");

    private void BeginInlineRename(FileEntry entry, ListBoxItem item)
    {
        if (_inlineBox is not null) EndInlineRename(commit: true);
        var name = item.GetVisualDescendants().OfType<Control>().FirstOrDefault(control => control.Tag as string == "name");
        if (name?.Parent is not Panel panel) return;

        var hideExt = !_showExtensions && !entry.IsDirectory && !string.IsNullOrEmpty(entry.Extension)
                      && Path.GetFileNameWithoutExtension(entry.Name).Length > 0;
        var initialText = hideExt ? Path.GetFileNameWithoutExtension(entry.Name) : entry.Name;

        var inDetailsGrid = panel is Grid;
        var box = new TextBox
        {
            Text = initialText,
            FontSize = name is TextBlock block ? block.FontSize : (inDetailsGrid ? 13 : 12),
            MinWidth = inDetailsGrid ? 80 : 96,
            MaxWidth = inDetailsGrid ? double.PositiveInfinity : Math.Max(100, GridTileWidth - 8),
            Padding = new Thickness(4, 1),
            Background = new SolidColorBrush(Color.Parse("#2A2A33")),
            Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")),
            BorderBrush = new SolidColorBrush(Color.Parse("#FFDE00")),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = inDetailsGrid ? HorizontalAlignment.Stretch : HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (inDetailsGrid)
        {
            Grid.SetColumn(box, Grid.GetColumn(name));
            Grid.SetRow(box, Grid.GetRow(name));
            Grid.SetColumnSpan(box, Grid.GetColumnSpan(name));
            Grid.SetRowSpan(box, Grid.GetRowSpan(name));
        }
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; EndInlineRename(commit: true); }
            else if (e.Key == Key.Escape) { e.Handled = true; EndInlineRename(commit: false); }
        };
        box.LostFocus += (_, _) => EndInlineRename(commit: true);

        panel.Children.Insert(panel.Children.IndexOf(name) + 1, box);
        name.IsVisible = false;
        _inlineBox = box;
        _inlineHidden = name;
        _inlineEntry = entry;
        _inlineHiddenExt = hideExt ? Path.GetExtension(entry.Name) : "";
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_inlineBox, box)) return;
            box.Focus();
            // Files select only the part before the extension, as Windows does; folders select the whole name.
            var stem = hideExt || entry.IsDirectory ? initialText.Length : Path.GetFileNameWithoutExtension(entry.Name).Length;
            box.SelectionStart = 0;
            box.SelectionEnd = stem;
        }, DispatcherPriority.Input);
    }

    private string _inlineHiddenExt = "";

    private void EndInlineRename(bool commit)
    {
        if (_inlineBox is null || _inlineEntry is null) return;
        var box = _inlineBox;
        var hidden = _inlineHidden;
        var entry = _inlineEntry;
        var hiddenExt = _inlineHiddenExt;
        var text = box.Text ?? string.Empty;
        _inlineBox = null;
        _inlineHidden = null;
        _inlineEntry = null;
        _inlineHiddenExt = "";
        if (box.Parent is Panel panel) panel.Children.Remove(box);
        if (hidden is not null) hidden.IsVisible = true;
        if (!commit) { SetStatus("Rename cancelled"); return; }
        if (!string.IsNullOrEmpty(hiddenExt) && !string.IsNullOrWhiteSpace(text) && !text.EndsWith(hiddenExt, StringComparison.OrdinalIgnoreCase))
            text += hiddenExt;
        if (ApplyRename(entry, text) is { } error) ShowMessage("Could not rename", error);
    }
}
