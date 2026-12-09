using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Voltrix.Filewave;

/// <summary>
/// MT Manager-style Split and Merge files dialogs and background streaming jobs.
/// </summary>
public partial class MainWindow
{
    private string _splitSourcePath = "";
    private long _splitSourceSize;
    private List<string> _mergeParts = [];

    // ------------------------------------------------------------------ Split File

    private void SplitSelected()
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        var selected = SelectedEntries();
        if (selected is not [{ IsDirectory: false } file]) return;
        if (!File.Exists(file.FullPath)) { SetStatus("Selected file no longer exists"); return; }

        _splitSourcePath = file.FullPath;
        _splitSourceSize = new FileInfo(file.FullPath).Length;
        SplitFileTitle.Text = file.Name;
        SplitFileSubtitle.Text = $"{FileEntry.FormatSize(_splitSourceSize)} ({_splitSourceSize:N0} bytes)";
        SplitOutputDirInput.Text = Path.GetDirectoryName(file.FullPath) ?? _currentPath;
        SplitDeleteSourceCheck.IsChecked = false;
        SplitBySizeRadio.IsChecked = true;
        SplitByPartsRadio.IsChecked = false;
        SplitNamingCombo.SelectedIndex = 0;

        // Smart default chunk size so small files still split into useful parts immediately.
        if (_splitSourceSize >= 512L * 1024 * 1024)
        {
            SplitSizeInput.Text = "100";
            SplitUnitCombo.SelectedIndex = 2; // MB
        }
        else if (_splitSourceSize >= 20L * 1024 * 1024)
        {
            SplitSizeInput.Text = "10";
            SplitUnitCombo.SelectedIndex = 2; // MB
        }
        else if (_splitSourceSize >= 2L * 1024 * 1024)
        {
            SplitSizeInput.Text = "1";
            SplitUnitCombo.SelectedIndex = 2; // MB
        }
        else if (_splitSourceSize >= 4 * 1024)
        {
            var halfKb = Math.Max(1, (int)Math.Ceiling(_splitSourceSize / 2048.0));
            SplitSizeInput.Text = halfKb.ToString(CultureInfo.InvariantCulture);
            SplitUnitCombo.SelectedIndex = 1; // KB
        }
        else
        {
            var halfB = Math.Max(1, (long)Math.Ceiling(_splitSourceSize / 2.0));
            SplitSizeInput.Text = halfB.ToString(CultureInfo.InvariantCulture);
            SplitUnitCombo.SelectedIndex = 0; // B
        }

        SplitPartsInput.Text = "2";
        UpdateSplitPreview();
        SplitLayer.IsVisible = true;
        SplitSizeInput.Focus();
    }

    private void SplitInputs_Changed(object? sender, RoutedEventArgs e)
    {
        if (SplitSizeRow is null || SplitPartsInput is null) return;
        var bySize = SplitBySizeRadio.IsChecked == true;
        SplitSizeRow.IsVisible = bySize;
        SplitPartsInput.IsVisible = !bySize;
        UpdateSplitPreview();
    }

    private void SplitText_Changed(object? sender, TextChangedEventArgs e) => UpdateSplitPreview();
    private void SplitSelection_Changed(object? sender, SelectionChangedEventArgs e) => UpdateSplitPreview();

    private (bool Valid, long ChunkSize, int PartCount, string Message) EvaluateSplitPlan()
    {
        if (string.IsNullOrWhiteSpace(_splitSourcePath)) return (false, 0, 0, "No source file selected.");
        if (_splitSourceSize <= 1) return (false, 0, 0, "File is too small to split (must be at least 2 bytes).");
        var outDir = (SplitOutputDirInput?.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(outDir)) return (false, 0, 0, "Enter an output folder.");

        long chunkSize;
        if (SplitBySizeRadio?.IsChecked == true)
        {
            var raw = (SplitSizeInput?.Text ?? "").Trim();
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || val <= 0 || double.IsNaN(val) || double.IsInfinity(val))
                return (false, 0, 0, "Enter a valid positive chunk size.");
            long mult = (SplitUnitCombo?.SelectedIndex ?? 2) switch
            {
                0 => 1L,
                1 => 1024L,
                2 => 1024L * 1024L,
                _ => 1024L * 1024L * 1024L
            };
            var computed = val * mult;
            if (computed < 1 || computed > long.MaxValue / 2) return (false, 0, 0, "Chunk size is out of range.");
            chunkSize = (long)Math.Round(computed);
            if (chunkSize >= _splitSourceSize)
                return (false, 0, 0, $"Chunk size ({FileEntry.FormatSize(chunkSize)}) must be smaller than the file size ({FileEntry.FormatSize(_splitSourceSize)}).");
        }
        else
        {
            var raw = (SplitPartsInput?.Text ?? "").Trim();
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parts) || parts < 2)
                return (false, 0, 0, "Enter at least 2 parts.");
            if (parts > 2000)
                return (false, 0, 0, "Maximum supported part count is 2000.");
            if (parts > _splitSourceSize)
                return (false, 0, 0, $"Part count cannot exceed file size ({_splitSourceSize} bytes).");
            chunkSize = (_splitSourceSize + parts - 1) / parts;
        }

        var totalPartsLong = (_splitSourceSize + chunkSize - 1) / chunkSize;
        if (totalPartsLong < 2) return (false, 0, 0, "Choose a smaller chunk size to produce at least 2 parts.");
        if (totalPartsLong > 2000) return (false, 0, 0, $"This would create {totalPartsLong:N0} parts (maximum is 2000). Increase chunk size.");

        var totalParts = (int)totalPartsLong;
        var lastPartSize = _splitSourceSize - chunkSize * (totalParts - 1);
        var dotNumeric = (SplitNamingCombo?.SelectedIndex ?? 0) == 0;
        var baseName = Path.GetFileName(_splitSourcePath);
        var first = FileOperations.FormatSplitPartName(baseName, 1, totalParts, dotNumeric);
        var last = FileOperations.FormatSplitPartName(baseName, totalParts, totalParts, dotNumeric);
        var summary = $"Will create {totalParts} parts · {FileEntry.FormatSize(chunkSize)} each" +
                      (lastPartSize != chunkSize ? $" (last: {FileEntry.FormatSize(lastPartSize)})" : "") +
                      $"\n{first}  …  {last}";
        return (true, chunkSize, totalParts, summary);
    }

    private void UpdateSplitPreview()
    {
        if (SplitPreviewText is null || SplitStartBtn is null) return;
        var plan = EvaluateSplitPlan();
        SplitPreviewText.Text = plan.Message;
        SplitPreviewText.Foreground = plan.Valid
            ? new SolidColorBrush(Color.Parse("#B4B4C2"))
            : new SolidColorBrush(Color.Parse("#FF7B72"));
        SplitStartBtn.IsEnabled = plan.Valid;
    }

    private void SplitCancel_Click(object? sender, RoutedEventArgs e) => SplitLayer.IsVisible = false;

    private async void SplitStart_Click(object? sender, RoutedEventArgs e)
    {
        var plan = EvaluateSplitPlan();
        if (!plan.Valid) return;

        var source = _splitSourcePath;
        var outDir = (SplitOutputDirInput.Text ?? "").Trim();
        var dotNumeric = (SplitNamingCombo.SelectedIndex) == 0;
        var deleteSource = SplitDeleteSourceCheck.IsChecked == true;
        SplitLayer.IsVisible = false;

        await RunSplitJobAsync(source, outDir, plan.ChunkSize, plan.PartCount, dotNumeric, deleteSource);
    }

    private async Task RunSplitJobAsync(string source, string outputDir, long chunkSize, int partCount, bool dotNumeric, bool deleteSource)
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }

        // Check if any target part already exists before starting.
        var baseName = Path.GetFileName(source);
        var firstTarget = Path.Combine(outputDir, FileOperations.FormatSplitPartName(baseName, 1, partCount, dotNumeric));
        if (File.Exists(firstTarget))
        {
            var choice = await ResolveConflictAsync(Path.GetFileName(firstTarget));
            if (choice == ConflictChoice.Skip) { SetStatus("Split cancelled"); return; }
            if (choice == ConflictChoice.KeepBoth)
            {
                outputDir = FileOperations.UniquePath(outputDir, Path.GetFileNameWithoutExtension(baseName) + "_parts");
            }
        }

        _jobBusy = true;
        _jobCts = new CancellationTokenSource();
        var token = _jobCts.Token;
        _jobBytesDone = 0;
        _jobBytesTotal = new FileInfo(source).Length;
        _jobItemsDone = 0;
        _jobItemsTotal = partCount;
        _jobCurrent = baseName;

        List<string> created = [];
        string? error = null;
        ShowProgressCard($"Splitting {baseName}…");
        try
        {
            var lastPartName = "";
            created = await Task.Run(() => FileOperations.SplitFileWithProgress(
                source,
                outputDir,
                chunkSize,
                dotNumeric,
                (partName, bytes) =>
                {
                    if (partName != lastPartName)
                    {
                        if (!string.IsNullOrEmpty(lastPartName)) Interlocked.Increment(ref _jobItemsDone);
                        lastPartName = partName;
                        _jobCurrent = partName;
                    }
                    if (bytes > 0) Interlocked.Add(ref _jobBytesDone, bytes);
                },
                token), token);
            _jobItemsDone = created.Count;

            if (deleteSource && !token.IsCancellationRequested && File.Exists(source))
            {
                await Task.Run(() => FileOperations.Delete(source), token);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Split cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
        }
        finally
        {
            HideProgressCard();
            _jobBusy = false;
            _jobCts?.Dispose();
            _jobCts = null;
        }

        await LoadEntriesAsync();
        if (created.Count > 0 && string.Equals(Path.GetFullPath(outputDir).TrimEnd('/'), Path.GetFullPath(_currentPath).TrimEnd('/'), StringComparison.Ordinal))
        {
            var set = new HashSet<string>(created, StringComparer.Ordinal);
            FilesList.SelectedItems?.Clear();
            foreach (var entry in (FilesList.ItemsSource as List<FileEntry> ?? []).Where(e => set.Contains(e.FullPath)))
                FilesList.SelectedItems?.Add(entry);
        }

        if (error is not null) ShowMessage("Split failed", error);
        else if (created.Count > 0) SetStatus($"Split into {created.Count} parts");
    }

    // ------------------------------------------------------------------ Merge Files

    private void MergeSelected()
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        var selected = SelectedEntries().Where(e => !e.IsDirectory).Select(e => e.FullPath).ToList();
        if (selected.Count == 0) return;

        List<string> parts;
        string suggestedName;
        if (selected.Count == 1)
        {
            var detected = FileOperations.DetectSplitSeries(selected[0]);
            if (detected is null)
            {
                SetStatus("Select 2 or more files, or a split part (.001 / .part1) to merge");
                return;
            }
            parts = detected.Value.Parts;
            suggestedName = detected.Value.SuggestedOutputName;
        }
        else
        {
            parts = selected.OrderBy(p => Path.GetFileName(p), Comparer<string>.Create(FileOperations.NaturalCompare)).ToList();
            suggestedName = FileOperations.SuggestMergedName(parts);
        }

        _mergeParts = parts;
        MergeOutputNameInput.Text = suggestedName;
        MergeOutputDirInput.Text = Path.GetDirectoryName(parts[0]) ?? _currentPath;
        MergeDeletePartsCheck.IsChecked = false;
        RefreshMergeList(selectIndex: 0);
        MergeLayer.IsVisible = true;
        MergeOutputNameInput.Focus();
    }

    private void RefreshMergeList(int selectIndex = -1)
    {
        long total = 0;
        var display = new List<string>(_mergeParts.Count);
        for (var i = 0; i < _mergeParts.Count; i++)
        {
            var path = _mergeParts[i];
            long sz = File.Exists(path) ? new FileInfo(path).Length : 0;
            total += sz;
            display.Add($"{i + 1}. {Path.GetFileName(path)}  ({FileEntry.FormatSize(sz)})");
        }
        MergePartsList.ItemsSource = display;
        if (_mergeParts.Count > 0)
            MergePartsList.SelectedIndex = Math.Clamp(selectIndex < 0 ? 0 : selectIndex, 0, _mergeParts.Count - 1);
        MergeSummaryText.Text = $"{_mergeParts.Count} file{(_mergeParts.Count == 1 ? "" : "s")} · Total {FileEntry.FormatSize(total)}";
        UpdateMergeButtons();
    }

    private void UpdateMergeButtons()
    {
        if (MergePartsList is null || MergeStartBtn is null) return;
        var idx = MergePartsList.SelectedIndex;
        MergeMoveUpBtn.IsEnabled = idx > 0;
        MergeMoveDownBtn.IsEnabled = idx >= 0 && idx < _mergeParts.Count - 1;
        MergeRemoveBtn.IsEnabled = idx >= 0 && _mergeParts.Count > 1;

        var outName = (MergeOutputNameInput.Text ?? "").Trim();
        var outDir = (MergeOutputDirInput.Text ?? "").Trim();
        string? err = null;
        if (_mergeParts.Count < 2) err = "At least 2 files are required to merge.";
        else if (string.IsNullOrWhiteSpace(outName) || outName.Contains('/')) err = "Enter a valid output filename (without '/').";
        else if (string.IsNullOrWhiteSpace(outDir)) err = "Enter an output folder.";

        MergeErrorText.Text = err ?? "";
        MergeErrorText.IsVisible = err is not null;
        MergeStartBtn.IsEnabled = err is null;
    }

    private void MergePartsList_SelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateMergeButtons();
    private void MergeInputs_Changed(object? sender, TextChangedEventArgs e) => UpdateMergeButtons();

    private void MergeMoveUp_Click(object? sender, RoutedEventArgs e)
    {
        var idx = MergePartsList.SelectedIndex;
        if (idx <= 0 || idx >= _mergeParts.Count) return;
        (_mergeParts[idx - 1], _mergeParts[idx]) = (_mergeParts[idx], _mergeParts[idx - 1]);
        RefreshMergeList(idx - 1);
    }

    private void MergeMoveDown_Click(object? sender, RoutedEventArgs e)
    {
        var idx = MergePartsList.SelectedIndex;
        if (idx < 0 || idx >= _mergeParts.Count - 1) return;
        (_mergeParts[idx + 1], _mergeParts[idx]) = (_mergeParts[idx], _mergeParts[idx + 1]);
        RefreshMergeList(idx + 1);
    }

    private void MergeRemove_Click(object? sender, RoutedEventArgs e)
    {
        var idx = MergePartsList.SelectedIndex;
        if (idx < 0 || idx >= _mergeParts.Count || _mergeParts.Count <= 1) return;
        _mergeParts.RemoveAt(idx);
        RefreshMergeList(Math.Min(idx, _mergeParts.Count - 1));
    }

    private void MergeCancel_Click(object? sender, RoutedEventArgs e) => MergeLayer.IsVisible = false;

    private async void MergeStart_Click(object? sender, RoutedEventArgs e)
    {
        UpdateMergeButtons();
        if (!MergeStartBtn.IsEnabled) return;

        var parts = new List<string>(_mergeParts);
        var outName = (MergeOutputNameInput.Text ?? "").Trim();
        var outDir = (MergeOutputDirInput.Text ?? "").Trim();
        var deleteParts = MergeDeletePartsCheck.IsChecked == true;
        MergeLayer.IsVisible = false;

        await RunMergeJobAsync(parts, outDir, outName, deleteParts);
    }

    private async Task RunMergeJobAsync(List<string> parts, string outputDir, string outputName, bool deleteParts)
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }

        var destination = Path.Combine(outputDir, outputName);
        if (parts.Any(p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(destination), StringComparison.Ordinal)))
        {
            ShowMessage("Merge failed", "Output file cannot overwrite one of the input parts.");
            return;
        }

        if (FileOperations.Exists(destination))
        {
            var choice = await ResolveConflictAsync(outputName);
            if (choice == ConflictChoice.Skip) { SetStatus("Merge cancelled"); return; }
            if (choice == ConflictChoice.KeepBoth) destination = FileOperations.UniquePath(outputDir, outputName);
            else await Task.Run(() => FileOperations.Delete(destination));
        }

        _jobBusy = true;
        _jobCts = new CancellationTokenSource();
        var token = _jobCts.Token;
        _jobBytesDone = 0;
        _jobBytesTotal = parts.Where(File.Exists).Sum(p => new FileInfo(p).Length);
        _jobItemsDone = 0;
        _jobItemsTotal = parts.Count;
        _jobCurrent = Path.GetFileName(parts[0]);

        string? error = null;
        var succeeded = false;
        ShowProgressCard($"Merging {parts.Count} files…");
        try
        {
            var lastPart = "";
            await Task.Run(() => FileOperations.MergeFilesWithProgress(
                parts,
                destination,
                (partName, bytes) =>
                {
                    if (partName != lastPart)
                    {
                        if (!string.IsNullOrEmpty(lastPart)) Interlocked.Increment(ref _jobItemsDone);
                        lastPart = partName;
                        _jobCurrent = partName;
                    }
                    if (bytes > 0) Interlocked.Add(ref _jobBytesDone, bytes);
                },
                token), token);
            _jobItemsDone = parts.Count;
            succeeded = true;

            if (deleteParts && !token.IsCancellationRequested)
            {
                await Task.Run(() =>
                {
                    foreach (var p in parts)
                    {
                        if (File.Exists(p)) FileOperations.Delete(p);
                    }
                }, token);
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus("Merge cancelled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException)
        {
            error = ex.Message;
        }
        finally
        {
            HideProgressCard();
            _jobBusy = false;
            _jobCts?.Dispose();
            _jobCts = null;
        }

        await LoadEntriesAsync();
        if (succeeded && string.Equals(Path.GetFullPath(outputDir).TrimEnd('/'), Path.GetFullPath(_currentPath).TrimEnd('/'), StringComparison.Ordinal))
        {
            FilesList.SelectedItems?.Clear();
            var match = (FilesList.ItemsSource as List<FileEntry> ?? []).FirstOrDefault(e => string.Equals(e.FullPath, destination, StringComparison.Ordinal));
            if (match is not null) FilesList.SelectedItems?.Add(match);
        }

        if (error is not null) ShowMessage("Merge failed", error);
        else if (succeeded) SetStatus($"Merged into {Path.GetFileName(destination)}");
    }
}
