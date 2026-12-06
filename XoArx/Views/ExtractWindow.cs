using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VoltArx.Services;

namespace VoltArx.Views;

public enum ExtractMode
{
    ExtractTo,
    ExtractHere,
    ExtractHereAndDelete,
}

/// <summary>The stand-alone "extract archives" window the file manager opens: destination, overwrite mode, password and progress.</summary>
public sealed class ExtractWindow : Window
{
    private readonly IReadOnlyList<string> _archives;
    private readonly ExtractMode _mode;
    private readonly TextBox _dest = new() { PlaceholderText = "Destination folder" };
    private readonly ComboBox _overwrite = new() { ItemsSource = new[] { "Overwrite existing", "Skip existing" }, SelectedIndex = 0, MinWidth = 190 };
    private readonly TextBox _password = new() { PasswordChar = '•', PlaceholderText = "Optional (for encrypted archives)" };
    private readonly CheckBox _subfolder = new() { Content = "Create subfolder per archive" };
    private readonly CheckBox _deleteAfter = new() { Content = "Delete archive after extraction" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = VoltArx.Services.Theme.Brush("#FFC94A") };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly Button _ok = new() { Content = "Extract", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _options = new() { Spacing = 10 };
    private CancellationTokenSource? _running;

    public ExtractWindow(IReadOnlyList<string> archives, ExtractMode mode)
    {
        _archives = archives;
        _mode = mode;

        var first = Path.GetFullPath(archives[0]);
        var parent = Path.GetDirectoryName(first) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (mode == ExtractMode.ExtractTo)
        {
            if (archives.Count == 1)
            {
                _dest.Text = Path.Combine(parent, ArchiveStem(first));
                _subfolder.IsChecked = false;
            }
            else
            {
                _dest.Text = parent;
                _subfolder.IsChecked = true;
            }
            _deleteAfter.IsChecked = false;
        }
        else
        {
            _dest.Text = parent;
            _subfolder.IsChecked = false;
            _deleteAfter.IsChecked = mode == ExtractMode.ExtractHereAndDelete;
        }

        var title = mode switch
        {
            ExtractMode.ExtractHere => "Extract here",
            ExtractMode.ExtractHereAndDelete => "Extract here and delete",
            _ => "Extract archives",
        };
        Title = title;
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = VoltArx.Services.Theme.Brush("#202024");

        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            var start = Directory.Exists((_dest.Text ?? "").Trim()) ? (_dest.Text ?? "").Trim() : parent;
            var suggested = await StorageProvider.TryGetFolderFromPathAsync(start);
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Extract to folder",
                AllowMultiple = false,
                SuggestedStartLocation = suggested,
            });
            if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } folder)
                _dest.Text = folder;
        };
        var destRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        destRow.Children.Add(_dest);
        Grid.SetColumn(browse, 1);
        destRow.Children.Add(browse);

        var names = string.Join(", ", archives.Take(4).Select(Path.GetFileName));
        _options.Children.Add(Label(archives.Count == 1 ? names : $"{archives.Count} archives: {names}{(archives.Count > 4 ? "…" : "")}"));
        _options.Children.Add(Row("Extract to", destRow));
        _options.Children.Add(Row("If files exist", _overwrite));
        _options.Children.Add(Row("Password", _password));
        _options.Children.Add(Row("", new WrapPanel { ItemSpacing = 16, Children = { _subfolder, _deleteAfter } }));

        _ok.Click += async (_, _) => await ExtractAsync();
        _cancel.Click += (_, _) => { if (_running is null) Close(); else _running.Cancel(); };
        KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) { if (_running is null) Close(); else _running.Cancel(); }
            else if (e.Key == Avalonia.Input.Key.Enter && _ok.IsEnabled) await ExtractAsync();
        };
        Closing += (_, e) => { if (_running is not null) { e.Cancel = true; _running.Cancel(); } };

        // The desktop draws the window buttons over the top-right corner, so the content starts below a title row.
        var titleRow = new Border
        {
            Height = 40, Background = Brushes.Transparent, Padding = new Thickness(18, 0, 140, 0),
            Child = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = VoltArx.Services.Theme.Brush("#E6E6EE") },
        };
        titleRow.PointerPressed += (_, e) => { if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e); };
        var body = new StackPanel
        {
            Margin = new Thickness(18, 6, 18, 18),
            Spacing = 12,
            Children =
            {
                _options, _progress, _status,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _ok, _cancel } },
            },
        };
        Content = new StackPanel { Children = { titleRow, body } };

        if (mode is ExtractMode.ExtractHere or ExtractMode.ExtractHereAndDelete)
            Opened += async (_, _) => await ExtractAsync();
    }

    private static string ArchiveStem(string path)
    {
        var name = Path.GetFileName(path);
        foreach (var multi in new[] { ".tar.gz", ".tar.xz", ".tar.bz2", ".tar.zst" })
            if (name.EndsWith(multi, StringComparison.OrdinalIgnoreCase))
                return name[..^multi.Length];
        var stem = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(stem) ? "Extracted" : stem;
    }

    private static TextBlock Label(string text) => new() { Text = text, Foreground = VoltArx.Services.Theme.Brush("#E6E6EE"), TextWrapping = TextWrapping.Wrap };

    private static Grid Row(string label, Control control)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("140,*") };
        var text = Label(label);
        text.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(text);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    private async Task ExtractAsync()
    {
        if (_running is not null) return;
        var destination = (_dest.Text ?? "").Trim();
        if (destination.Length == 0 || !Path.IsPathFullyQualified(destination))
        {
            _status.Text = "Enter a full path for the destination folder.";
            return;
        }

        var overwrite = _overwrite.SelectedIndex == 1 ? OverwriteMode.Skip : OverwriteMode.Overwrite;
        var password = string.IsNullOrEmpty(_password.Text) ? null : _password.Text;
        var createSubfolder = _subfolder.IsChecked == true;
        var deleteAfter = _deleteAfter.IsChecked == true;

        _running = new CancellationTokenSource();
        var token = _running.Token;
        _options.IsEnabled = _ok.IsEnabled = false;
        _progress.IsVisible = true;
        _progress.IsIndeterminate = true;
        _progress.Value = 0;
        _status.Text = "Preparing extraction…";

        var done = false;
        var needPassword = false;
        try
        {
            for (var i = 0; i < _archives.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var archive = _archives[i];
                var archiveName = Path.GetFileName(archive);
                var targetDir = createSubfolder ? Path.Combine(destination, ArchiveStem(archive)) : destination;

                _status.Text = _archives.Count > 1
                    ? $"Reading {archiveName} ({i + 1}/{_archives.Count})…"
                    : $"Reading {archiveName}…";

                var unlocked = await Task.Run(() => SevenZipReader.TryUnlock(archive, password), token);
                if (!unlocked)
                {
                    needPassword = true;
                    _status.Text = password is null
                        ? $"{archiveName} is password-protected. Enter the password and click Extract."
                        : $"Incorrect password for {archiveName}. Try again.";
                    break;
                }

                var entries = await Task.Run(() => ArchiveReader.ReadEntries(archive), token);
                var totalFiles = Math.Max(1, entries.Count(e => !e.IsFolder));
                _progress.IsIndeterminate = false;
                _progress.Maximum = totalFiles;
                _progress.Value = 0;
                _status.Text = _archives.Count > 1
                    ? $"Extracting {archiveName} ({i + 1}/{_archives.Count})…"
                    : $"Extracting {archiveName}…";

                var progress = new Progress<int>(count => _progress.Value = Math.Min(totalFiles, count));
                await Task.Run(() => ArchiveReader.Extract(archive, entries, targetDir, overwrite, "", progress, token), token);

                if (deleteAfter && File.Exists(archive))
                {
                    _status.Text = $"Deleting {archiveName}…";
                    await Task.Run(() => File.Delete(archive), token);
                }
            }
            if (!needPassword) done = true;
        }
        catch (OperationCanceledException)
        {
            _status.Text = "Cancelled.";
        }
        catch (ArchivePasswordException)
        {
            needPassword = true;
            _status.Text = "Password required or incorrect. Enter the password and click Extract.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            _status.Text = error.Message;
        }
        finally
        {
            _running.Dispose();
            _running = null;
            _options.IsEnabled = _ok.IsEnabled = true;
            _progress.IsVisible = false;
        }

        if (needPassword) _password.Focus();
        if (done) Close();
    }
}
