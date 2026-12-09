using System.Diagnostics;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using VoltArx.Services;
using VoltArx.Views;
using VoltArx.Views.Viewers;

namespace Voltrix.Filewave;

/// <summary>
/// Hosts the exact 1:1 XoArx (VoltArx) views and services directly inside Filewave:
/// - ArchiveViewerView (6 sortable columns, breadcrumbs, filter, context menu, drag-out, preview, extract)
/// - CompressWindow (exact XoArx compress dialog in-process)
/// - ExtractWindow (exact XoArx extract dialog in-process for Extract to / Here / Here &amp; Delete)
/// - Add / Delete / Test archive actions
/// </summary>
public partial class MainWindow
{
    private string _archivePath = "";
    private ArchiveViewerView? _archiveViewer;

    private static bool IsExternalTarCompressed(string path)
    {
        var lower = path.ToLowerInvariant();
        return lower.EndsWith(".tar.xz", StringComparison.Ordinal)
            || lower.EndsWith(".tar.zst", StringComparison.Ordinal)
            || lower.EndsWith(".tar.bz2", StringComparison.Ordinal);
    }

    private async Task<bool> UnlockArchiveAsync(string path)
    {
        if (IsExternalTarCompressed(path) || ArchiveReader.IsIso(path) || ArchiveOps.IsTar(path))
            return true;
        if (await Task.Run(() => SevenZipReader.TryUnlock(path))) return true;
        for (var wrong = false; ; wrong = true)
        {
            var password = await Dialogs.AskPasswordAsync(this, Path.GetFileName(path), wrong);
            if (password is null) return false;
            if (await Task.Run(() => SevenZipReader.TryUnlock(path, password))) return true;
        }
    }

    // ------------------------------------------------------------------ 1:1 XoArx Compress & Extract

    private async Task ShowCompressWindowAsync(List<string> sources)
    {
        if (sources.Count == 0) return;
        var win = new CompressWindow(sources);
        await win.ShowDialog(this);
        await LoadEntriesAsync();
    }

    private async Task ShowExtractWindowAsync(List<string> archives, ExtractMode mode)
    {
        if (archives.Count == 0) return;
        var win = new ExtractWindow(archives, mode);
        await win.ShowDialog(this);
        await LoadEntriesAsync();
    }

    // ------------------------------------------------------------------ 1:1 XoArx Archive Viewer

    private async Task OpenArchiveViewerAsync(string archivePath)
    {
        if (!File.Exists(archivePath)) { SetStatus("Archive no longer exists"); return; }
        if (IsExternalTarCompressed(archivePath))
        {
            await ShowExtractWindowAsync([archivePath], ExtractMode.ExtractTo);
            return;
        }

        try
        {
            if (!await UnlockArchiveAsync(archivePath))
            {
                SetStatus($"{Path.GetFileName(archivePath)} stays locked: no password entered");
                return;
            }
        }
        catch (IOException ex)
        {
            ShowMessage("Could not open archive", $"{Path.GetFileName(archivePath)}: {ex.Message}");
            return;
        }

        ArchiveViewerView viewer;
        try
        {
            viewer = new ArchiveViewerView(archivePath, OpenExtractedArchiveFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowMessage("Could not open archive", $"{Path.GetFileName(archivePath)}: {ex.Message}");
            return;
        }

        _archiveViewer?.CleanupTemp();
        _archiveViewer = viewer;
        _archiveViewer.DeleteRequested += () => _ = ArchiveDeleteSelectedAsync();
        _archivePath = archivePath;

        var ext = Path.GetExtension(archivePath).TrimStart('.').ToUpperInvariant();
        ArchiveBadgeText.Text = string.IsNullOrEmpty(ext) ? "ARCHIVE" : ext;
        ArchiveTitleText.Text = Path.GetFileName(archivePath);
        var canModify = ArchiveOps.CanModify(archivePath) && !SevenZipReader.Handles(archivePath);
        ArchiveAddBtn.IsVisible = canModify;
        ArchiveDeleteBtn.IsVisible = canModify;

        ArchiveViewerHost.Child = _archiveViewer;
        ArchiveLayer.IsVisible = true;
        SetStatus($"Opened {Path.GetFileName(archivePath)}");
    }

    private void OpenExtractedArchiveFile(string path)
    {
        try
        {
            if (VoltrixApps.IsArchive(path))
            {
                _ = OpenArchiveViewerAsync(path);
                return;
            }
            FileOperations.Open(path);
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowMessage("Could not open file", $"{Path.GetFileName(path)}: {ex.Message}");
        }
    }

    private void ArchiveClose_Click(object? sender, RoutedEventArgs e)
    {
        ArchiveLayer.IsVisible = false;
        ArchiveViewerHost.Child = null;
        _archiveViewer?.CleanupTemp();
        _archiveViewer = null;
        _archivePath = "";
    }

    private async void ArchiveAddFiles_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_archivePath) || _archiveViewer is null || _jobBusy) return;
        if (!ArchiveOps.CanModify(_archivePath)) return;

        var picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Add files to archive",
            AllowMultiple = true,
        });
        var paths = picked.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p)).Cast<string>().ToList();
        if (paths.Count == 0) return;

        try
        {
            var folder = _archiveViewer.CurrentFolder;
            var additions = paths.Select(p => (p, folder + Path.GetFileName(p))).ToList();
            var addingNames = new HashSet<string>(additions.Select(a => a.Item2), StringComparer.OrdinalIgnoreCase);
            SetStatus($"Adding {additions.Count} file(s) to {Path.GetFileName(_archivePath)}…");
            await Task.Run(() => ArchiveOps.Rewrite(_archivePath, existing => !addingNames.Contains(existing), additions));
            _archiveViewer.RefreshNow();
            await LoadEntriesAsync();
            SetStatus($"Added {additions.Count} file(s)");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowMessage("Could not add files", ex.Message);
        }
    }

    private void ArchiveDeleteEntries_Click(object? sender, RoutedEventArgs e) => _ = ArchiveDeleteSelectedAsync();

    private async Task ArchiveDeleteSelectedAsync()
    {
        if (string.IsNullOrWhiteSpace(_archivePath) || _archiveViewer is null || _jobBusy) return;
        if (!ArchiveOps.CanModify(_archivePath)) return;

        var selected = _archiveViewer.SelectedFullNames();
        if (selected.Count == 0) return;

        try
        {
            SetStatus($"Deleting {selected.Count} item(s) from {Path.GetFileName(_archivePath)}…");
            await Task.Run(() => ArchiveOps.Rewrite(_archivePath, existing => !selected.Any(s =>
                s.EndsWith('/')
                    ? existing.StartsWith(s, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(existing, s, StringComparison.OrdinalIgnoreCase)), []));
            _archiveViewer.RefreshNow();
            await LoadEntriesAsync();
            SetStatus($"Removed {selected.Count} item(s) from archive");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ShowMessage("Could not delete entries", ex.Message);
        }
    }

    private void ArchiveTest_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_archivePath))
            _ = TestArchiveAsync(_archivePath);
    }

    private async Task TestArchiveAsync(string archive)
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        if (!await UnlockArchiveAsync(archive)) return;

        var name = Path.GetFileName(archive);
        SetStatus($"Testing {name}…");
        try
        {
            List<string> problems;
            if (IsExternalTarCompressed(archive))
            {
                problems = await Task.Run(() =>
                {
                    var start = new ProcessStartInfo("tar") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    start.ArgumentList.Add("-tf");
                    start.ArgumentList.Add(archive);
                    using var p = Process.Start(start) ?? throw new IOException("Could not start tar.");
                    var err = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0 ? new List<string>() : new List<string> { string.IsNullOrWhiteSpace(err) ? $"tar failed ({p.ExitCode})" : err.Trim() };
                });
            }
            else if (SevenZipReader.Handles(archive))
            {
                problems = await Task.Run(() =>
                {
                    var start = new ProcessStartInfo("7z") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    start.ArgumentList.Add("t");
                    start.ArgumentList.Add("-spd");
                    start.ArgumentList.Add("--");
                    start.ArgumentList.Add(archive);
                    using var p = Process.Start(start) ?? throw new IOException("Could not start 7z.");
                    var err = p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0 ? new List<string>() : new List<string> { string.IsNullOrWhiteSpace(err) ? $"7z test failed ({p.ExitCode})" : err.Trim() };
                });
            }
            else if (ArchiveReader.IsIso(archive))
            {
                problems = await Task.Run(() => ArchiveReader.ReadEntries(archive).Count > 0 ? new List<string>() : new List<string> { "ISO image contains no readable entries." });
            }
            else
            {
                problems = await Task.Run(() => ArchiveOps.TestAny(archive));
            }

            if (problems.Count == 0)
            {
                SetStatus($"{name} is intact");
                ShowMessage("Archive test passed", $"“{name}” passed integrity verification with 0 errors.");
            }
            else
            {
                SetStatus($"{name} has errors");
                ShowMessage("Archive test found errors", string.Join("\n", problems.Take(20)));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowMessage("Archive test failed", $"{name}: {ex.Message}");
        }
    }
}
