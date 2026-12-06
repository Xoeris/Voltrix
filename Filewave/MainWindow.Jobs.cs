using Avalonia.Controls;
using Avalonia.Threading;
using System.Threading;

namespace Voltrix.Filewave;

/// <summary>
/// File jobs: copy, move, trash and permanent delete run one at a time with a progress card (bytes, current file, speed,
/// time left, Cancel). A name that already exists asks Replace / Keep both / Skip, optionally for every remaining item.
/// </summary>
public partial class MainWindow
{
    private enum JobKind { Copy, Move, Trash, Delete }

    private enum ConflictChoice { Replace, KeepBoth, Skip }

    private CancellationTokenSource? _jobCts;
    private bool _jobBusy;
    private long _jobBytesDone;
    private long _jobBytesTotal;
    private int _jobItemsDone;
    private int _jobItemsTotal;
    private string _jobCurrent = "";
    private DateTime _jobStarted;
    private ConflictChoice? _conflictForAll;
    private TaskCompletionSource<ConflictChoice>? _conflictAnswer;
    private readonly DispatcherTimer _jobTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };

    private void InitializeJobs()
    {
        _jobTimer.Tick += (_, _) => RefreshProgressCard();
    }

    private void ShowProgressCard(string title)
    {
        _jobStarted = DateTime.UtcNow;
        ProgressTitle.Text = title;
        ProgressCurrent.Text = "Preparing…";
        ProgressBarOp.Value = 0;
        ProgressDetail.Text = "";
        ProgressCancel.IsEnabled = true;
        ProgressLayer.IsVisible = true;
        _jobTimer.Start();
    }

    private void HideProgressCard()
    {
        _jobTimer.Stop();
        ProgressLayer.IsVisible = false;
    }

    private void RefreshProgressCard()
    {
        var done = Interlocked.Read(ref _jobBytesDone);
        var total = _jobBytesTotal;
        var items = $"{_jobItemsDone} of {_jobItemsTotal} item{(_jobItemsTotal == 1 ? "" : "s")}";
        ProgressCurrent.Text = _jobCurrent;
        if (total > 0)
        {
            ProgressBarOp.Value = Math.Min(100, done * 100.0 / total);
            var seconds = Math.Max(0.5, (DateTime.UtcNow - _jobStarted).TotalSeconds);
            var speed = done / seconds;
            var left = speed > 1 ? TimeSpan.FromSeconds((total - done) / speed) : TimeSpan.Zero;
            ProgressDetail.Text = $"{items} · {FileEntry.FormatSize(done)} of {FileEntry.FormatSize(total)} · {FileEntry.FormatSize((long)speed)}/s · {FormatTimeLeft(left)} left";
        }
        else
        {
            ProgressBarOp.Value = _jobItemsTotal == 0 ? 0 : _jobItemsDone * 100.0 / _jobItemsTotal;
            ProgressDetail.Text = items;
        }
    }

    private static string FormatTimeLeft(TimeSpan left) =>
        left.TotalMinutes >= 1 ? $"{(int)left.TotalMinutes} min {left.Seconds} s" : $"{Math.Max(0, (int)left.TotalSeconds)} s";

    private void ProgressCancel_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ProgressCancel.IsEnabled = false;
        ProgressCurrent.Text = "Cancelling…";
        _jobCts?.Cancel();
    }

    /// <summary>Asks what to do with an existing name. Replace, Keep both or Skip; "Do this for all" remembers the answer.</summary>
    private async Task<ConflictChoice> ResolveConflictAsync(string name)
    {
        if (_conflictForAll is { } remembered) return remembered;
        _conflictAnswer = new TaskCompletionSource<ConflictChoice>();
        DialogTitle.Text = "This name already exists";
        SetDialogBody($"“{name}” is already in the destination folder. Replace it, keep both, or skip this item?", null, null);
        DialogOk.Content = "Replace";
        DialogExtra.IsVisible = true;
        DialogCancel.Content = "Skip";
        DialogApplyAll.IsVisible = true;
        DialogApplyAll.IsChecked = false;
        _dialogAccept = () => { _conflictAnswer?.TrySetResult(ConflictChoice.Replace); return true; };
        _dialogCancelled = () => _conflictAnswer?.TrySetResult(ConflictChoice.Skip);
        DialogLayer.IsVisible = true;
        DialogOk.Focus();
        var choice = await _conflictAnswer.Task;
        _dialogAccept = null;
        _dialogCancelled = null;
        DialogOk.Content = "OK";
        DialogCancel.Content = "Cancel";
        DialogExtra.IsVisible = false;
        DialogApplyAll.IsVisible = false;
        if (DialogApplyAll.IsChecked == true) _conflictForAll = choice;
        return choice;
    }

    private void DialogExtra_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        _conflictAnswer?.TrySetResult(ConflictChoice.KeepBoth);
        CloseDialog();
    }

    /// <summary>Runs one job with the progress card. Items are processed in order; cancel stops before the next one.</summary>
    private async Task RunJobAsync(string title, JobKind kind, List<string> sources, string targetDirectory)
    {
        if (_jobBusy) { SetStatus("Another file operation is still running"); return; }
        _jobBusy = true;
        _jobCts = new CancellationTokenSource();
        var token = _jobCts.Token;
        _conflictForAll = null;
        _jobBytesDone = 0;
        _jobItemsDone = 0;
        _jobCurrent = "";
        var errors = new List<string>();
        var created = new List<string>();
        var trashed = new List<TrashedItem>();
        var bytesMeaningful = kind is JobKind.Copy or JobKind.Move;
        ShowProgressCard(title);
        try
        {
            _jobItemsTotal = sources.Count;
            _jobBytesTotal = bytesMeaningful
                ? await Task.Run(() => sources.Where(FileOperations.Exists).Sum(source => FileOperations.SizeOf(source, token)), token)
                : 0;
            foreach (var source in sources)
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(source.TrimEnd('/'));
                _jobCurrent = name;
                try
                {
                    if (!FileOperations.Exists(source)) { errors.Add($"{name} no longer exists"); _jobItemsDone++; continue; }
                    if (kind is JobKind.Trash)
                    {
                        try
                        {
                            var rec = await Task.Run(() => FileOperations.TrashWithRecord(source), token);
                            trashed.Add(new TrashedItem(rec.OriginalPath, rec.TrashFilePath));
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            var (ok, err, origPath, trashPath) = await ForceBypassTrashElevatedAsync(source, token);
                            if (!ok) throw new UnauthorizedAccessException(err);
                            trashed.Add(new TrashedItem(origPath, trashPath));
                        }
                    }
                    else if (kind is JobKind.Delete)
                    {
                        try { await Task.Run(() => FileOperations.Delete(source), token); }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                        {
                            var (ok, err) = await ForceBypassDeleteElevatedAsync([source], token);
                            if (!ok) throw new UnauthorizedAccessException(err);
                        }
                    }
                    else
                    {
                        // Moving an item into the folder it is already in does nothing.
                        if (kind == JobKind.Move && Path.GetDirectoryName(source.TrimEnd('/')) == targetDirectory) { _jobItemsDone++; continue; }
                        var destination = Path.Combine(targetDirectory, name);
                        if (FileOperations.Exists(destination))
                        {
                            var choice = await ResolveConflictAsync(name);
                            if (choice == ConflictChoice.Skip) { _jobItemsDone++; continue; }
                            if (choice == ConflictChoice.KeepBoth) destination = FileOperations.UniquePath(targetDirectory, name);
                            else await Task.Run(() => FileOperations.Delete(destination), token);
                        }
                        var copyOf = destination;
                        if (kind == JobKind.Copy)
                            await Task.Run(() => FileOperations.CopyWithProgress(source, copyOf, bytes => Interlocked.Add(ref _jobBytesDone, bytes), token), token);
                        else
                            await Task.Run(() => MoveItem(source, copyOf, token), token);
                        created.Add(destination);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
                {
                    errors.Add($"{name}: {ex.Message}");
                }
                _jobItemsDone++;
            }
        }
        catch (OperationCanceledException)
        {
            SetStatus($"{title.TrimEnd('…')} cancelled");
        }
        finally
        {
            HideProgressCard();
            _jobBusy = false;
            _jobCts?.Dispose();
            _jobCts = null;
            _conflictForAll = null;
        }

        if (trashed.Count > 0)
        {
            _deleteUndo.Push(new TrashUndoEntry(trashed));
            _deleteRedo.Clear();
        }
        await LoadEntriesAsync();
        if (created.Count > 0 && targetDirectory == _currentPath)
        {
            FilesList.SelectedItems?.Clear();
            foreach (var entry in (FilesList.ItemsSource as List<FileEntry> ?? []).Where(entry => created.Contains(entry.FullPath)))
                FilesList.SelectedItems?.Add(entry);
        }
        if (errors.Count > 0) ShowMessage($"{title.TrimEnd('…')} failed", string.Join("\n", errors.Distinct()));
        else if (!token.IsCancellationRequested) SetStatus(title.TrimEnd('…') + " finished");
    }

    /// <summary>Renames when both paths are on one disk (instant); otherwise copies with progress and removes the source.</summary>
    private void MoveItem(string source, string destination, CancellationToken token)
    {
        var size = FileOperations.SizeOf(source, token);
        try
        {
            if (Directory.Exists(source) && new FileInfo(source).LinkTarget is null) Directory.Move(source, destination);
            else File.Move(source, destination);
            Interlocked.Add(ref _jobBytesDone, size);
        }
        catch (IOException) when (FileOperations.Exists(source) && !FileOperations.Exists(destination))
        {
            FileOperations.CopyWithProgress(source, destination, bytes => Interlocked.Add(ref _jobBytesDone, bytes), token);
            FileOperations.Delete(source);
        }
    }
}
