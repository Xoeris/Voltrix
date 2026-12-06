using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VoltArx.Services;
using VoltArx.Views.Viewers;

namespace VoltArx;

public partial class MainWindow : Window
{
    private string? _archivePath;
    private ArchiveViewerView? _viewer;
    private bool _busy;
    private bool _exitConfirmed;

    public MainWindow() : this(null) { }

    public MainWindow(string? archivePath)
    {
        InitializeComponent();
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, isLight => ThemeToggleIcon.Source = isLight ? "Assets/icons/xoeris_moon.svg" : "Assets/icons/xoeris_sun.svg");
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, Window_DragOver);
        AddHandler(DragDrop.DropEvent, Window_Drop);
        // The menu gestures are display-only in Avalonia, so every shortcut is bound here (tunnelled, so it also works while the list has focus).
        AddHandler(InputElement.KeyDownEvent, Window_KeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        InitSettings();
        ArchiveReader.PurgeOldTemp();
        Closed += (_, _) => _viewer?.CleanupTemp();
        if (archivePath is not null) OpenArchive(archivePath);
    }

    private static readonly FilePickerFileType ArchiveFilter = new("Archives")
    {
        Patterns = ["*.xoarx", "*.7z", "*.zip", "*.jar", "*.apk", "*.tar", "*.tar.gz", "*.tgz", "*.iso"],
    };

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(this).Properties;
        if (!props.IsLeftButtonPressed && !props.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node is not null && !ReferenceEquals(node, sender); node = Avalonia.VisualTree.VisualExtensions.GetVisualParent(node))
            if (node is Button or MenuItem) return;
        if (props.IsRightButtonPressed)
        {
            if (Voltrix.Shared.TitlebarMenu.Request()) e.Handled = true;
            return;
        }
        BeginMoveDrag(e);
    }

    private Voltrix.Shared.SettingsMorph? _settingsMorph;
    private string _activeSettingsCategory = "General";

    private void InitSettings()
    {
        _settingsMorph = new Voltrix.Shared.SettingsMorph(
            owner: this,
            shellHost: SettingsShellHost,
            fadeOutTargets: [ToolbarPanel, ContentHost],
            headerHideTargets: [MainMenu],
            headerShowTargets: [SettingsHeaderLabel],
            settingsButton: SettingsBtn,
            backButton: ShellBackBtn,
            onOpen: BuildSettingsView);
    }

    private void BuildSettingsView()
    {
        (string Name, Action<Avalonia.Controls.StackPanel> Populate)[] categories =
        [
            ("General", stack =>
            {
                var purgeBtn = new Button { Content = "Purge Cache", Padding = new Avalonia.Thickness(12, 6) };
                purgeBtn.Click += (_, _) =>
                {
                    ArchiveReader.PurgeOldTemp();
                    SetStatus("Temporary archive extraction cache purged.");
                };
                stack.Children.Add(Voltrix.Shared.SettingsMorph.Card("Temporary extraction cache", "Remove leftover temporary files from previous archive previews.", purgeBtn));
            }),
            ("Shortcuts", stack =>
            {
                (string Key, string Desc)[] shortcuts =
                [
                    ("Ctrl + ,", "Open or close VoltArx Settings"),
                    ("Ctrl + O / Ctrl + N", "Open or create archive"),
                    ("Ctrl + E / Ctrl + Shift + E", "Extract / Extract all"),
                    ("Ctrl + T / Ctrl + F", "Test archive / Find"),
                    ("Delete", "Delete selected entries"),
                ];
                foreach (var (key, desc) in shortcuts)
                    stack.Children.Add(Voltrix.Shared.SettingsMorph.Card(desc, null, new TextBlock { Text = key, FontSize = 12, FontWeight = Avalonia.Media.FontWeight.SemiBold }));
            }),
            ("About", stack =>
            {
                stack.Children.Add(Voltrix.Shared.SettingsMorph.Card("Voltrix VoltArx (XoArx)", "Archive manager supporting ZIP, TAR, TAR.GZ, ISO, JAR, and APK.", new TextBlock { Text = "v1.0", FontSize = 12 }));
            }),
        ];

        SettingsShellBody.Child = Voltrix.Shared.SettingsMorph.BuildCategoryPage(
            categories,
            _activeSettingsCategory,
            cat => { _activeSettingsCategory = cat; BuildSettingsView(); });
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private async void OpenArchive(string path)
    {
        if (!File.Exists(path)) { SetStatus($"{path} does not exist"); return; }
        try { if (!await UnlockAsync(path)) { SetStatus($"{Path.GetFileName(path)} stays locked: no password entered"); return; } }
        catch (IOException ex) { SetStatus($"Could not open {Path.GetFileName(path)}: {ex.Message}"); return; }
        ArchiveViewerView viewer;
        try
        {
            viewer = new ArchiveViewerView(path, OpenExtracted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SetStatus($"Could not open {Path.GetFileName(path)}: {ex.Message}");
            return;
        }
        _viewer?.CleanupTemp();
        _viewer = viewer;
        _viewer.DeleteRequested += () => _ = DeleteSelectedAsync();
        _archivePath = path;
        ContentHost.Child = _viewer;
        Title = $"{Path.GetFileName(path)} — VoltArx";
        var kind = SevenZipReader.Handles(path) ? Path.GetExtension(path).TrimStart('.').ToLowerInvariant() : ArchiveOps.IsZip(path) ? "zip" : ArchiveOps.IsTarGz(path) ? "tar.gz" : ArchiveOps.IsTar(path) ? "tar" : "image";
        SetStatus($"{Path.GetFileName(path)} ({kind})");
    }

    /// <summary>Asks for the password until the archive can be read; false when the user gives up.</summary>
    private async Task<bool> UnlockAsync(string path)
    {
        if (await Task.Run(() => SevenZipReader.TryUnlock(path))) return true;
        if (!IsVisible)      // opened from the command line: a dialog needs its window on screen first
        {
            var shown = new TaskCompletionSource();
            Opened += (_, _) => shown.TrySetResult();
            await shown.Task;
        }
        for (var wrong = false; ; wrong = true)
        {
            if (await Views.Dialogs.AskPasswordAsync(this, Path.GetFileName(path), wrong) is not { } password) return false;
            if (await Task.Run(() => SevenZipReader.TryUnlock(path, password))) return true;
        }
    }

    private void OpenExtracted(string path)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open") { UseShellExecute = false, ArgumentList = { path } }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { SetStatus("Could not open " + Path.GetFileName(path)); }
    }

    // ---- keyboard ---------------------------------------------------------------------

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;     // typing in the filter box must not trigger Shift+A and friends
        Action? action = (e.Key, e.KeyModifiers) switch
        {
            (Key.A, KeyModifiers.Shift) => SelectAll,          // select everything, then drag it out or press Ctrl+Shift+E
            (Key.E, KeyModifiers.Control | KeyModifiers.Shift) => ExtractAll,
            (Key.E, KeyModifiers.Shift) => ExtractSelected,
            (Key.E, KeyModifiers.Control) => ExtractSmart,
            (Key.A, KeyModifiers.Control) => SelectAll,
            (Key.A, KeyModifiers.Control | KeyModifiers.Shift) => () => _ = AddFilesAsync(),
            (Key.O, KeyModifiers.Control) => () => _ = OpenDialogAsync(),
            (Key.N, KeyModifiers.Control) => () => _ = NewArchiveAsync(),
            (Key.T, KeyModifiers.Control) => () => _ = TestAsync(),
            (Key.F, KeyModifiers.Control) => () => _viewer?.FocusFilter(),
            (Key.F5, KeyModifiers.None) => () => _viewer?.RefreshNow(),
            (Key.Delete, KeyModifiers.None) => () => _ = DeleteSelectedAsync(),
            (Key.Escape, KeyModifiers.None) => () => { if (_viewer?.CancelNow() == true) SetStatus("Cancelling…"); },
            _ => null,
        };
        if (action is null) return;
        e.Handled = true;
        action();
    }

    // ---- extract ----------------------------------------------------------------------

    private void ExtractAll()
    {
        if (_viewer is null) { SetStatus("Open an archive first"); return; }
        _viewer.ExtractAllNow();
    }

    private void ExtractSelected()
    {
        if (_viewer is null) { SetStatus("Open an archive first"); return; }
        _viewer.ExtractSelectedNow();
    }

    /// <summary>The Extract button: the selection when there is one, otherwise everything.</summary>
    private void ExtractSmart()
    {
        if (_viewer is null) { SetStatus("Open an archive first"); return; }
        if (_viewer.SelectedFullNames().Count > 0) _viewer.ExtractSelectedNow();
        else _viewer.ExtractAllNow();
    }

    private void SelectAll()
    {
        if (_viewer is null) { SetStatus("Open an archive first"); return; }
        _viewer.SelectAllNow();
    }

    private void Extract_Click(object? sender, RoutedEventArgs e) => ExtractSmart();
    private void ExtractAll_Click(object? sender, RoutedEventArgs e) => ExtractAll();
    private void ExtractSelected_Click(object? sender, RoutedEventArgs e) => ExtractSelected();
    private void QuickExtract_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewer is null) { SetStatus("Open an archive first"); return; }
        _viewer.QuickExtractNow();
    }
    private void SelectAll_Click(object? sender, RoutedEventArgs e) => SelectAll();
    private void Refresh_Click(object? sender, RoutedEventArgs e) => _viewer?.RefreshNow();
    private void Find_Click(object? sender, RoutedEventArgs e) => _viewer?.FocusFilter();

    // ---- open / create / modify -------------------------------------------------------

    private async void Open_Click(object? sender, RoutedEventArgs e) => await OpenDialogAsync();

    private async Task OpenDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Open archive", AllowMultiple = false, FileTypeFilter = [ArchiveFilter] });
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) OpenArchive(path);
    }

    private async void New_Click(object? sender, RoutedEventArgs e) => await NewArchiveAsync();

    private async Task NewArchiveAsync()
    {
        var target = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "New archive",
            SuggestedFileName = "Archive.zip",
            FileTypeChoices = [new FilePickerFileType("Zip archive") { Patterns = ["*.zip"] }, new FilePickerFileType("Tar.gz archive") { Patterns = ["*.tar.gz"] }, new FilePickerFileType("Tar archive") { Patterns = ["*.tar"] }],
        });
        if (target?.TryGetLocalPath() is not { } output) return;
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Files to put in the archive", AllowMultiple = true });
        var sources = picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToList();
        if (sources.Count == 0) { SetStatus("Nothing selected; no archive created"); return; }
        var files = ArchiveOps.Expand(sources);
        await RunAsync($"Creating {Path.GetFileName(output)}…", () => ArchiveOps.Create(output, files, _ => { }), output);
    }

    private async void AddFiles_Click(object? sender, RoutedEventArgs e) => await AddFilesAsync();

    private async Task AddFilesAsync()
    {
        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "Add files to archive", AllowMultiple = true });
        await AddSourcesAsync(picked.Select(file => file.TryGetLocalPath()).OfType<string>().ToList());
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Add folder to archive", AllowMultiple = false });
        await AddSourcesAsync(picked.Select(folder => folder.TryGetLocalPath()).OfType<string>().ToList());
    }

    /// <summary>Rewrites the open archive with the new files added into the folder being viewed (an existing entry of the same name is replaced).</summary>
    private async Task AddSourcesAsync(List<string> sources)
    {
        if (sources.Count == 0) return;
        if (_archivePath is null) { SetStatus("Open an archive first"); return; }
        if (!ArchiveOps.CanModify(_archivePath)) { SetStatus("Adding is only supported for zip, jar, apk, tar and tar.gz archives"); return; }
        var prefix = _viewer?.CurrentFolder ?? "";
        var files = ArchiveOps.Expand(sources).Select(file => (file.Path, Name: prefix + file.Name)).ToList();
        var names = new HashSet<string>(files.Select(file => file.Name), StringComparer.Ordinal);
        var archive = _archivePath;
        await RunAsync("Adding files…", () => ArchiveOps.Rewrite(archive, name => !names.Contains(name), files, _ => { }), archive);
    }

    private async void Test_Click(object? sender, RoutedEventArgs e) => await TestAsync();

    private async Task TestAsync()
    {
        if (_archivePath is null) { SetStatus("Open an archive first"); return; }
        if (!ArchiveOps.CanModify(_archivePath)) { SetStatus("Test is only supported for zip, jar, apk, tar and tar.gz archives"); return; }
        var archive = _archivePath;
        SetStatus("Testing…");
        try
        {
            var problems = await Task.Run(() => ArchiveOps.TestAny(archive));
            SetStatus(problems.Count == 0 ? "Test passed: all entries are intact" : $"Test found {problems.Count} problem(s): {problems[0]}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            SetStatus($"Test failed: the archive is damaged ({ex.Message})");
        }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    /// <summary>Deletes the selected entries (a selected folder takes everything inside it).</summary>
    private async Task DeleteSelectedAsync()
    {
        if (_archivePath is null || _viewer is null) { SetStatus("Open an archive first"); return; }
        if (!ArchiveOps.CanModify(_archivePath)) { SetStatus("Delete is only supported for zip, jar, apk, tar and tar.gz archives"); return; }
        var selected = _viewer.SelectedFullNames();
        if (selected.Count == 0) { SetStatus("Select entries to delete"); return; }
        var exact = new HashSet<string>(selected, StringComparer.Ordinal);
        var folders = selected.Where(name => name.EndsWith('/')).ToList();
        var archive = _archivePath;
        await RunAsync($"Deleting {selected.Count} item(s)…", () => ArchiveOps.Rewrite(archive,
            name => !exact.Contains(name) && !folders.Any(folder => name.StartsWith(folder, StringComparison.Ordinal)),
            [], _ => { }), archive);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private void About_Click(object? sender, RoutedEventArgs e) =>
        SetStatus("VoltArx 0.1 — archiver for zip, jar, apk, tar, tar.gz and iso images");

    // ---- drag and drop in ----------------------------------------------------------------

    private void Window_DragOver(object? sender, DragEventArgs e)
    {
        // Ignore the window's own drag-out, otherwise dropping on VoltArx itself would try to add the staged copies back.
        e.DragEffects = _viewer?.DragInProgress != true && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>
    /// Nothing open: opens the dropped archive. Archive open: a dropped archive is opened instead, anything else is added
    /// to the archive (into the folder being viewed).
    /// </summary>
    private async void Window_Drop(object? sender, DragEventArgs e)
    {
        if (_viewer?.DragInProgress == true) return;
        var paths = e.DataTransfer.TryGetFiles()?.Select(file => file.TryGetLocalPath()).OfType<string>().ToList() ?? [];
        if (paths.Count == 0) return;

        var archive = paths.FirstOrDefault(path => File.Exists(path) && ArchiveOps.IsSupported(path));
        if (archive is not null && (_archivePath is null || paths.Count == 1)) { OpenArchive(archive); return; }
        if (_archivePath is null)
        {
            var any = paths.FirstOrDefault(File.Exists);
            if (any is not null) OpenArchive(any); else SetStatus("Drop an archive to open it");
            return;
        }
        await AddSourcesAsync(paths);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_exitConfirmed && e.CloseReason is not (WindowCloseReason.OSShutdown or WindowCloseReason.ApplicationShutdown))
        {
            string? title = null, message = null, confirmLabel = null;
            bool destructive = true;
            if (_busy)
            {
                title = "Archive operation in progress";
                message = "VoltArx is currently creating or modifying an archive. Exiting now may leave the archive incomplete.";
                confirmLabel = "Exit anyway";
            }
            else if (_archivePath is not null)
            {
                title = "Exit VoltArx?";
                message = $"Close “{Path.GetFileName(_archivePath)}” and exit VoltArx?";
                confirmLabel = "Exit";
                destructive = false;
            }
            if (title is not null)
            {
                e.Cancel = true;
                _ = PromptConfirmExitAsync(title, message!, confirmLabel!, destructive);
                return;
            }
        }
        base.OnClosing(e);
    }

    private async Task PromptConfirmExitAsync(string title, string message, string confirmLabel, bool destructive)
    {
        if (Voltrix.Shared.ExitConfirmDialog.IsOpen(this)) return;
        if (!await Voltrix.Shared.ExitConfirmDialog.ConfirmAsync(this, title, message, confirmLabel, "Cancel", destructive)) return;
        _exitConfirmed = true;
        Close();
    }

    /// <summary>Runs a file job off the UI thread, then shows the archive again (so its listing is current).</summary>
    private async Task RunAsync(string text, Action work, string resultPath)
    {
        _busy = true;
        SetStatus(text);
        try
        {
            await Task.Run(work);
            SetStatus($"Done: {Path.GetFileName(resultPath)}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            SetStatus($"Failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
        }
        if (_archivePath is not null && string.Equals(Path.GetFullPath(_archivePath), Path.GetFullPath(resultPath), StringComparison.Ordinal))
        {
            // Same archive: refresh the listing in place so the folder being viewed is kept.
            if (_viewer is not null) _viewer.RefreshNow(); else OpenArchive(_archivePath);
        }
        else if (File.Exists(resultPath) && _archivePath is null) OpenArchive(resultPath);
    }
}
