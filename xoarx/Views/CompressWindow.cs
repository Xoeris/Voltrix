using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VoltArx.Services;

namespace VoltArx.Views;

/// <summary>The stand-alone "compress files" window the file manager opens: archive name, format and options.</summary>
public sealed class CompressWindow : Window
{
    private static readonly (string Name, int Level)[] Levels =
        [("Store", 0), ("Fastest", 1), ("Fast", 3), ("Normal", 5), ("Good", 7), ("Best", 9)];

    private readonly IReadOnlyList<string> _sources;
    private readonly TextBox _name = new() { PlaceholderText = "Archive path" };
    private readonly ComboBox _format = new() { ItemsSource = Compressor.Formats, SelectedIndex = 0, MinWidth = 150 };
    private readonly ComboBox _level = new() { ItemsSource = Levels.Select(l => l.Name).ToArray(), SelectedIndex = 3, MinWidth = 150 };
    private readonly ComboBox _existing = new() { ItemsSource = new[] { "Replace it", "Add and update files" }, SelectedIndex = 0, MinWidth = 190 };
    private readonly TextBox _volume = new() { PlaceholderText = "Off (e.g. 700m, 4g)" };
    private readonly TextBox _password = new() { PasswordChar = '•', PlaceholderText = "No password" };
    private readonly TextBox _repeat = new() { PasswordChar = '•', PlaceholderText = "Repeat password" };
    private readonly CheckBox _encryptNames = new() { Content = "Encrypt file names" };
    private readonly CheckBox _solid = new() { Content = "Solid archive", IsChecked = true };
    private readonly CheckBox _test = new() { Content = "Test the archive afterwards" };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = VoltArx.Services.Theme.Brush("#FFC94A") };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private readonly Button _ok = new() { Content = "Compress", MinWidth = 110, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly Button _cancel = new() { Content = "Cancel", MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _options = new() { Spacing = 10 };
    private CancellationTokenSource? _running;

    public CompressWindow(IReadOnlyList<string> sources)
    {
        _sources = sources;
        var first = Path.TrimEndingDirectorySeparator(Path.GetFullPath(sources[0]));
        var folder = Path.GetDirectoryName(first) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var baseName = sources.Count > 1 ? Path.GetFileName(folder)
            : Directory.Exists(first) ? Path.GetFileName(first) : Path.GetFileNameWithoutExtension(first);
        if (string.IsNullOrWhiteSpace(baseName)) baseName = "Archive";
        _name.Text = Path.Combine(folder, baseName + ".xoarx");

        Title = "Compress files";
        Width = 540;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = VoltArx.Services.Theme.Brush("#202024");

        var browse = new Button { Content = "Browse…" };
        browse.Click += async (_, _) =>
        {
            var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Archive name", SuggestedFileName = Path.GetFileName(_name.Text),
            });
            if (target?.TryGetLocalPath() is { } path) { _name.Text = path; ApplyFormat(); }
        };
        var nameRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        nameRow.Children.Add(_name);
        Grid.SetColumn(browse, 1);
        nameRow.Children.Add(browse);

        var names = string.Join(", ", sources.Take(4).Select(s => Path.GetFileName(Path.TrimEndingDirectorySeparator(s))));
        _options.Children.Add(Label(sources.Count == 1 ? names : $"{sources.Count} items: {names}{(sources.Count > 4 ? "…" : "")}"));
        _options.Children.Add(Row("Archive name", nameRow));
        _options.Children.Add(Row("Format", _format));
        _options.Children.Add(Row("Compression", _level));
        _options.Children.Add(Row("If it exists", _existing));
        _options.Children.Add(Row("Split into volumes", _volume));
        _options.Children.Add(Row("Password", _password));
        _options.Children.Add(Row("", _repeat));
        _options.Children.Add(Row("", new WrapPanel { ItemSpacing = 16, Children = { _encryptNames, _solid, _test } }));

        _format.SelectionChanged += (_, _) => ApplyFormat();
        _name.TextChanged += (_, _) => WarnIfExists();
        _existing.SelectionChanged += (_, _) => WarnIfExists();
        _ok.Click += async (_, _) => await CompressAsync();
        _cancel.Click += (_, _) => { if (_running is null) Close(); else _running.Cancel(); };
        KeyDown += async (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape) { if (_running is null) Close(); else _running.Cancel(); }
            else if (e.Key == Avalonia.Input.Key.Enter && _ok.IsEnabled) await CompressAsync();
        };
        // Closing mid-way cancels; the window goes once the half-written archive has been cleaned up.
        Closing += (_, e) => { if (_running is not null) { e.Cancel = true; _running.Cancel(); } };

        // The desktop draws the window buttons over the top-right corner, so the content starts below a title row.
        var titleRow = new Border
        {
            Height = 40, Background = Brushes.Transparent, Padding = new Thickness(18, 0, 140, 0),
            Child = new TextBlock { Text = "Compress files", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = VoltArx.Services.Theme.Brush("#E6E6EE") },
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
        ApplyFormat();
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

    private string Format => _format.SelectedItem as string ?? "xoarx";

    /// <summary>Matches the file extension to the format and greys out options that format does not have.</summary>
    private void ApplyFormat()
    {
        var path = (_name.Text ?? "").Trim();
        var old = Compressor.Formats.OrderByDescending(f => f.Length)
            .FirstOrDefault(f => path.EndsWith("." + f, StringComparison.OrdinalIgnoreCase));
        if (path.Length > 0) _name.Text = (old is null ? path : path[..^(old.Length + 1)]) + "." + Format;
        var sevenZip = Compressor.UsesSevenZip(Format);
        _password.IsEnabled = _repeat.IsEnabled = _volume.IsEnabled = _existing.IsEnabled = sevenZip;
        _encryptNames.IsEnabled = _solid.IsEnabled = Compressor.IsSevenZipData(Format);
        _level.IsEnabled = Format != "tar";
        WarnIfExists();
    }

    private void WarnIfExists() => _status.Text = !File.Exists((_name.Text ?? "").Trim()) ? ""
        : _existing.IsEnabled && _existing.SelectedIndex == 1 ? "This archive exists: the files will be added to it."
        : "This archive exists and will be replaced.";

    private async Task CompressAsync()
    {
        if (_running is not null) return;
        var output = (_name.Text ?? "").Trim();
        var sevenZip = Compressor.UsesSevenZip(Format);
        var password = sevenZip ? _password.Text ?? "" : "";
        if (output.Length == 0 || !Path.IsPathFullyQualified(output)) { _status.Text = "Enter a full path for the archive."; return; }
        if (sevenZip && password != (_repeat.Text ?? "")) { _status.Text = "The passwords do not match."; return; }
        var request = new CompressRequest(_sources, output, Format, Levels[_level.SelectedIndex].Level, password,
            _encryptNames.IsEnabled && _encryptNames.IsChecked == true, sevenZip ? (_volume.Text ?? "").Trim().ToLowerInvariant() : "",
            _solid.IsChecked == true, sevenZip && _existing.SelectedIndex == 1, _test.IsChecked == true);

        _running = new CancellationTokenSource();
        _options.IsEnabled = _ok.IsEnabled = false;
        _progress.IsVisible = true;
        _progress.IsIndeterminate = !sevenZip;
        _status.Text = "Compressing…";
        var done = false;
        try
        {
            await Compressor.RunAsync(request, new Progress<int>(p => _progress.Value = p), _running.Token);
            done = true;
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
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
        if (done) Close();
    }
}
