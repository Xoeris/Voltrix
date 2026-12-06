using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Voltrix.Filewave;

/// <summary>Picker mode: Filewave as the file/folder chooser for other Voltrix apps (see <see cref="PickerOptions"/>).</summary>
public partial class MainWindow
{
    private void SetupPicker()
    {
        var picker = _picker!;
        Title = picker.Title;
        Environment.ExitCode = 1;                      // cancelled unless something is accepted
        TabBar.IsVisible = false;
        PickerBar.IsVisible = true;
        FilesList.ContextMenu = null;                  // no cut/delete/rename while choosing
        FilesList.SelectionMode = picker.Multiple ? SelectionMode.Multiple : SelectionMode.Single;
        PickerAccept.Content = picker.Save ? "Save" : picker.Folder ? "Select folder" : picker.Multiple ? "Open files" : "Open";
        PickerFilterText.Text = PickerFilterHint(picker);
        if (!picker.Folder && picker.Groups.Length > 1)
        {
            // Several named filters (the portal sends e.g. "Images" and "All files"): let the user switch between them.
            _settingUpPicker = true;
            PickerFilterBox.ItemsSource = picker.Groups.Select(group => group.Name.Length > 0 ? group.Name : string.Join(' ', group.Globs)).ToList();
            PickerFilterBox.SelectedIndex = picker.ActiveFilter;
            PickerFilterBox.IsVisible = true;
            _settingUpPicker = false;
        }
        if (picker.Save)
        {
            PickerSelection.IsVisible = false;
            PickerName.IsVisible = true;
            PickerName.Text = picker.Name ?? "";
            PickerName.Focus();
        }
        UpdatePickerState();
    }

    private bool _settingUpPicker;

    private static string PickerFilterHint(PickerOptions picker) =>
        picker.Save ? "Pick a folder, then type a file name" : picker.Folder ? "Choose a folder"
        : picker.Filters.Length == 0 || picker.Filters.Any(glob => glob is "*" or "*.*") ? "All files" : string.Join("  ", picker.Filters);

    private void PickerFilter_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (_settingUpPicker || _picker is not { } picker || PickerFilterBox.SelectedIndex < 0) return;
        picker.ActiveFilter = PickerFilterBox.SelectedIndex;
        PickerFilterText.Text = PickerFilterHint(picker);
        _ = LoadEntriesAsync();            // the list shows only what the active filter matches
        UpdatePickerState();
    }

    /// <summary>The folder the last accepted choice was in, so the next chooser opens there when the app gave no start folder.</summary>
    private static string PickerLastFolderPath => Path.Combine(Path.GetDirectoryName(PreferencesPath)!, "picker-last-folder");

    private static string? LoadPickerLastFolder()
    {
        try { return File.Exists(PickerLastFolderPath) && File.ReadAllText(PickerLastFolderPath).Trim() is { Length: > 0 } folder && Directory.Exists(folder) ? folder : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void SavePickerLastFolder(string folder)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(PickerLastFolderPath)!); File.WriteAllText(PickerLastFolderPath, folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What Accept would return right now.</summary>
    private List<string> PickerChoice()
    {
        if (_picker is not { } picker) return [];
        var selected = SelectedEntries();
        if (picker.Save)
        {
            var name = (PickerName.Text ?? "").Trim();
            if (name.Length == 0 || name.Contains('/') || name is "." or "..") return [];
            // Like GTK: a name typed without an extension gets the one of the active filter ("report" + Images (*.png) = report.png).
            if (Path.GetExtension(name).Length == 0 && picker.DefaultExtension() is { } extension) name += extension;
            return [Path.Combine(_currentPath, name)];
        }
        if (picker.Folder)
            return selected.Count == 1 && selected[0].IsDirectory ? [selected[0].FullPath] : [_currentPath];
        return selected.Where(entry => !entry.IsDirectory).Select(entry => entry.FullPath).ToList();
    }

    private void UpdatePickerState()
    {
        if (_picker is null) return;
        // Choosing an existing file in "save" mode fills in its name.
        if (_picker.Save && SelectedEntries() is [{ IsDirectory: false } existing] && PickerName.Text != existing.Name)
            PickerName.Text = existing.Name;
        var choice = PickerChoice();
        PickerAccept.IsEnabled = choice.Count > 0;
        PickerSelection.Text = choice.Count switch
        {
            0 => "Nothing selected",
            1 => choice[0],
            _ => $"{choice.Count} files selected"
        };
    }

    private async void AcceptPicker()
    {
        var choice = PickerChoice();
        if (choice.Count == 0) return;
        if (_picker is { Save: true } && FileOperations.Exists(choice[0]) &&
            !await ConfirmAsync("Replace file?", $"“{Path.GetFileName(choice[0])}” already exists in this folder. Replacing it overwrites its contents.", "Replace"))
            return;
        foreach (var path in choice) Console.Out.WriteLine(path);
        if (_picker is { Groups.Length: > 0 } filtered) Console.Out.WriteLine($"#filter {filtered.ActiveFilter}");   // which named filter was active
        if (_picker is { } accepted)
            SavePickerLastFolder(accepted.Save ? _currentPath : accepted.Folder ? choice[0] : Path.GetDirectoryName(choice[0]) ?? _currentPath);
        Console.Out.Flush();
        Environment.ExitCode = 0;
        Close();
    }

    private void PickerAccept_Click(object? sender, RoutedEventArgs e) => AcceptPicker();

    private void PickerCancel_Click(object? sender, RoutedEventArgs e) => Close();

    private void PickerName_Changed(object? sender, TextChangedEventArgs e) => UpdatePickerState();

    private void PickerName_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Enter) { AcceptPicker(); e.Handled = true; }
        else if (e.Key == Avalonia.Input.Key.Escape) { Close(); e.Handled = true; }
    }
}
