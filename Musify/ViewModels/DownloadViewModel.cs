using XIME.Media;
using System.Collections.ObjectModel;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Musify.Core;
using Musify.Core.Downloader;

namespace Musify.ViewModels;

public enum DownloadFilterTab
{
    All,
    Downloading,
    Finished,
    Failed,
    Canceled
}

public partial class DownloadJobViewModel : ViewModelBase
{
    public OnlineTrackResult Track { get; }
    public CancellationTokenSource Cts { get; private set; } = new();

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stage = "Queued";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isActive = true;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private bool _isFailed;
    [ObservableProperty] private bool _isCanceled;
    [ObservableProperty] private string? _outputPath;

    public bool IsRetryable => IsFailed || IsCanceled;
    public string StatusBadge => IsCompleted ? "DONE" : IsFailed ? "ERROR" : IsCanceled ? "CANCELED" : "ACTIVE";

    public DownloadJobViewModel(OnlineTrackResult track) => Track = track;

    partial void OnIsCompletedChanged(bool value) { OnPropertyChanged(nameof(IsRetryable)); OnPropertyChanged(nameof(StatusBadge)); }
    partial void OnIsFailedChanged(bool value) { OnPropertyChanged(nameof(IsRetryable)); OnPropertyChanged(nameof(StatusBadge)); }
    partial void OnIsCanceledChanged(bool value) { OnPropertyChanged(nameof(IsRetryable)); OnPropertyChanged(nameof(StatusBadge)); }
    partial void OnIsActiveChanged(bool value) { OnPropertyChanged(nameof(StatusBadge)); }

    public void ResetForRetry()
    {
        try { Cts.Dispose(); } catch { }
        Cts = new CancellationTokenSource();
        Progress = 0;
        Stage = "Queued";
        Summary = "";
        IsActive = true;
        IsCompleted = false;
        IsFailed = false;
        IsCanceled = false;
    }

    [RelayCommand]
    private void Cancel()
    {
        try { Cts.Cancel(); } catch { }
    }
}

public partial class DownloadViewModel : ViewModelBase
{
    private readonly MusicDownloadService _downloader;
    private readonly LibraryService _library;
    private readonly AppSettings _settings;
    private readonly SemaphoreSlim _parallelGate = new(3, 3);
    private CancellationTokenSource? _searchCts;
    private bool _loadingSettings;

    private static string TasksFilePath
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Musify");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "download_tasks.json");
        }
    }

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _statusText = "Search for any song, artist, album, or paste a music / playlist URL.";

    // Filter tabs & UI state
    [ObservableProperty] private DownloadFilterTab _activeFilter = DownloadFilterTab.All;
    [ObservableProperty] private bool _isOptionsOpen;
    [ObservableProperty] private string _tasksHeaderText = "Tasks";
    [ObservableProperty] private string _taskCountText = "0 tasks";
    [ObservableProperty] private string _emptyTasksMessage = "No download tasks yet.\nSearch above or paste a song / playlist URL.";
    [ObservableProperty] private bool _hasNoVisibleTasks = true;
    [ObservableProperty] private int _retryableCount;
    [ObservableProperty] private bool _hasRetryable;
    [ObservableProperty] private string _retryAllText = "Retry All";
    [ObservableProperty] private bool _showSearchPanel = true;
    [ObservableProperty] private bool _hasMultipleResults;

    // Persisted Download Options (synced with DownloadSettings)
    [ObservableProperty] private int _selectedFormatIndex = 6;   // 0=MP3, 1=M4A, 2=FLAC, 3=OPUS, 4=OGG, 5=WAV, 6=Original
    [ObservableProperty] private int _selectedQualityIndex = 1;  // 0=Best, 1=320k, 2=256k, 3=192k, 4=128k
    [ObservableProperty] private bool _embedAlbumArt = true;
    [ObservableProperty] private bool _cropAlbumArtSquare = true;
    [ObservableProperty] private bool _saveCoverFile = false;
    [ObservableProperty] private bool _embedMetadata = true;
    [ObservableProperty] private bool _saveLrcSidecar = true;
    [ObservableProperty] private bool _embedLyricsInMetadata = true;
    [ObservableProperty] private bool _autoAddToLibrary = true;
    [ObservableProperty] private bool _useAria2c = true;
    [ObservableProperty] private bool _downloadPlaylist = true;
    [ObservableProperty] private string _outputDirectory = "";
    [ObservableProperty] private string _engineStatus = "";
    [ObservableProperty] private bool _isInstallingYtDlp;

    public string[] FormatLabels { get; } = ["MP3", "M4A (AAC)", "FLAC (Lossless)", "OPUS", "OGG (Vorbis)", "WAV", "Original (best, no re-encode)"];
    public string[] QualityLabels { get; } = ["Best / Lossless", "320 kbps", "256 kbps", "192 kbps", "128 kbps"];

    public ObservableCollection<OnlineTrackResult> SearchResults { get; } = new();
    public ObservableCollection<DownloadJobViewModel> DownloadQueue { get; } = new();
    public ObservableCollection<DownloadJobViewModel> FilteredQueue { get; } = new();

    public DownloadViewModel(MusicDownloadService downloader, LibraryService library, AppSettings settings)
    {
        _downloader = downloader;
        _library = library;
        _settings = settings;
        LoadFromDownloadSettings();
        LoadPersistedTasks();
        RefreshEngineStatus();
        RefreshFilteredQueue();
    }

    private void LoadFromDownloadSettings()
    {
        _loadingSettings = true;
        try
        {
            var ds = DownloadSettings.Load();
            SelectedFormatIndex = ds.ConvertFormat.ToLowerInvariant() switch
            {
                "m4a" => 1,
                "flac" => 2,
                "opus" => 3,
                "ogg" => 4,
                "wav" => 5,
                "mp3" => 0,
                _ => 6,
            };
            SelectedQualityIndex = ds.AudioBitrate.ToUpperInvariant() switch
            {
                "0" => 0,
                "256K" => 2,
                "192K" => 3,
                "128K" => 4,
                _ => 1,
            };
            EmbedAlbumArt = ds.SaveThumbnail;
            SaveLrcSidecar = ds.SaveLrcSidecar;
            EmbedLyricsInMetadata = ds.EmbedLyrics;
            UseAria2c = ds.UseAria2c;
            DownloadPlaylist = ds.DownloadPlaylist;
            OutputDirectory = !string.IsNullOrWhiteSpace(ds.AudioFolder)
                ? ds.AudioFolder
                : MusicDownloadService.DefaultDownloadFolder(_settings);
        }
        finally
        {
            _loadingSettings = false;
        }
    }

    private void SaveToDownloadSettings()
    {
        if (_loadingSettings) return;
        var ds = DownloadSettings.Load();
        ds.ConvertFormat = SelectedFormatIndex switch
        {
            1 => "m4a",
            2 => "flac",
            3 => "opus",
            4 => "ogg",
            5 => "wav",
            0 => "mp3",
            _ => "original",
        };
        ds.AudioBitrate = SelectedQualityIndex switch
        {
            0 => "0",
            2 => "256K",
            3 => "192K",
            4 => "128K",
            _ => "320K",
        };
        ds.SaveThumbnail = EmbedAlbumArt;
        ds.SaveLrcSidecar = SaveLrcSidecar;
        ds.EmbedLyrics = EmbedLyricsInMetadata;
        ds.UseAria2c = UseAria2c;
        ds.DownloadPlaylist = DownloadPlaylist;
        if (!string.IsNullOrWhiteSpace(OutputDirectory))
            ds.AudioFolder = OutputDirectory;
        ds.Save();
    }

    partial void OnSelectedFormatIndexChanged(int value) => SaveToDownloadSettings();
    partial void OnSelectedQualityIndexChanged(int value) => SaveToDownloadSettings();
    partial void OnEmbedAlbumArtChanged(bool value) => SaveToDownloadSettings();
    partial void OnSaveLrcSidecarChanged(bool value) => SaveToDownloadSettings();
    partial void OnEmbedLyricsInMetadataChanged(bool value) => SaveToDownloadSettings();
    partial void OnUseAria2cChanged(bool value) => SaveToDownloadSettings();
    partial void OnDownloadPlaylistChanged(bool value) => SaveToDownloadSettings();
    partial void OnOutputDirectoryChanged(string value) => SaveToDownloadSettings();

    public void RefreshEngineStatus()
    {
        string yt = _downloader.HasYtDlp ? "yt-dlp ready" : "yt-dlp auto-install on download";
        string ff = _downloader.HasFfmpeg ? "ffmpeg ready" : "ffmpeg missing";
        EngineStatus = $"{yt}  ·  {ff}  ·  LRCLIB + Deezer + iTunes + YouTube Playlists";
    }

    public MusicDownloadOptions BuildOptions() => new()
    {
        Format = (DownloadAudioFormat)Math.Clamp(SelectedFormatIndex, 0, 6),
        Quality = (DownloadAudioQuality)Math.Clamp(SelectedQualityIndex, 0, 4),
        EmbedAlbumArt = EmbedAlbumArt,
        CropAlbumArtSquare = CropAlbumArtSquare,
        SaveCoverFile = SaveCoverFile,
        EmbedMetadata = EmbedMetadata,
        FetchLyrics = SaveLrcSidecar || EmbedLyricsInMetadata,
        SaveLrcSidecar = SaveLrcSidecar,
        EmbedLyricsInMetadata = EmbedLyricsInMetadata,
        AutoAddToLibrary = AutoAddToLibrary,
        OutputDirectory = OutputDirectory,
    };

    [RelayCommand]
    public void ToggleOptions() => IsOptionsOpen = !IsOptionsOpen;

    public void SetFilter(DownloadFilterTab tab)
    {
        ActiveFilter = tab;
        RefreshFilteredQueue();
    }

    public void RefreshFilteredQueue()
    {
        ShowSearchPanel = ActiveFilter == DownloadFilterTab.All;
        TasksHeaderText = ActiveFilter switch
        {
            DownloadFilterTab.Downloading => "Downloading",
            DownloadFilterTab.Finished => "Finished",
            DownloadFilterTab.Failed => "Failed",
            DownloadFilterTab.Canceled => "Canceled",
            _ => "Tasks",
        };
        EmptyTasksMessage = ActiveFilter switch
        {
            DownloadFilterTab.Downloading => "No active downloads.",
            DownloadFilterTab.Finished => "No finished downloads yet.",
            DownloadFilterTab.Failed => "No failed downloads.",
            DownloadFilterTab.Canceled => "No canceled downloads.",
            _ => "No download tasks yet.\nSearch above or paste a song / playlist URL.",
        };

        FilteredQueue.Clear();
        int retryable = 0;
        foreach (var j in DownloadQueue)
        {
            if (j.IsFailed || j.IsCanceled) retryable++;
            bool match = ActiveFilter switch
            {
                DownloadFilterTab.Downloading => j.IsActive && !j.IsCompleted && !j.IsFailed && !j.IsCanceled,
                DownloadFilterTab.Finished => j.IsCompleted,
                DownloadFilterTab.Failed => j.IsFailed,
                DownloadFilterTab.Canceled => j.IsCanceled,
                _ => true,
            };
            if (match) FilteredQueue.Add(j);
        }

        HasNoVisibleTasks = FilteredQueue.Count == 0;
        TaskCountText = FilteredQueue.Count == 1 ? "1 task" : $"{FilteredQueue.Count} tasks";
        RetryableCount = retryable;
        HasRetryable = retryable > 0;
        RetryAllText = $"Retry ({retryable})";
        HasMultipleResults = SearchResults.Count > 1 && ShowSearchPanel;
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        var q = SearchQuery.Trim();
        if (string.IsNullOrWhiteSpace(q)) return;

        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        IsSearching = true;
        StatusText = $"Searching \"{q}\"...";
        try
        {
            var results = await _downloader.SearchAsync(q, ct);
            if (ct.IsCancellationRequested) return;
            SearchResults.Clear();
            foreach (var r in results) SearchResults.Add(r);
            ActiveFilter = DownloadFilterTab.All;
            RefreshFilteredQueue();
            StatusText = results.Count > 0
                ? $"Found {results.Count} track{(results.Count == 1 ? "" : "s")}"
                : $"No tracks found for \"{q}\". Try another search or paste a direct URL.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            StatusText = "Search failed: " + ex.Message;
        }
        finally
        {
            IsSearching = false;
        }
    }

    [RelayCommand]
    public void DownloadAllResults()
    {
        if (SearchResults.Count == 0) return;
        var opts = BuildOptions();
        foreach (var t in SearchResults.ToList())
        {
            var job = new DownloadJobViewModel(t);
            DownloadQueue.Insert(0, job);
            _ = RunJobAsync(job, opts);
        }
        PersistTasks();
        RefreshFilteredQueue();
        StatusText = $"Queued {SearchResults.Count} track(s) for download.";
    }

    [RelayCommand]
    public async Task InstallYtDlpAsync()
    {
        if (IsInstallingYtDlp) return;
        IsInstallingYtDlp = true;
        try
        {
            var progress = new Progress<DownloadProgressReport>(r =>
                Dispatcher.UIThread.Post(() => StatusText = r.Stage));
            await _downloader.EnsureYtDlpAsync(progress);
            RefreshEngineStatus();
            StatusText = "yt-dlp installed and ready.";
        }
        catch (Exception ex)
        {
            StatusText = "Could not install yt-dlp: " + ex.Message;
        }
        finally
        {
            IsInstallingYtDlp = false;
        }
    }

    public void EnqueueDownload(OnlineTrackResult track)
    {
        var job = new DownloadJobViewModel(track);
        DownloadQueue.Insert(0, job);
        PersistTasks();
        RefreshFilteredQueue();
        var opts = BuildOptions();
        _ = RunJobAsync(job, opts);
    }

    public void RetryJob(DownloadJobViewModel job)
    {
        job.ResetForRetry();
        PersistTasks();
        RefreshFilteredQueue();
        _ = RunJobAsync(job, BuildOptions());
    }

    public void RemoveJob(DownloadJobViewModel job)
    {
        if (job.IsActive) job.CancelCommand.Execute(null);
        DownloadQueue.Remove(job);
        PersistTasks();
        RefreshFilteredQueue();
    }

    [RelayCommand]
    public void RetryAllFailedOrCanceled()
    {
        var opts = BuildOptions();
        int count = 0;
        foreach (var j in DownloadQueue.Where(x => x.IsFailed || x.IsCanceled).ToList())
        {
            j.ResetForRetry();
            _ = RunJobAsync(j, opts);
            count++;
        }
        if (count > 0)
        {
            PersistTasks();
            RefreshFilteredQueue();
            StatusText = $"Retrying {count} download(s)...";
        }
    }

    private async Task RunJobAsync(DownloadJobViewModel job, MusicDownloadOptions opts)
    {
        bool acquired = false;
        try
        {
            await _parallelGate.WaitAsync(job.Cts.Token);
            acquired = true;

            var progress = new Progress<DownloadProgressReport>(rep =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    if (job.Cts.IsCancellationRequested) return;
                    job.Progress = rep.Percent;
                    job.Stage = rep.Stage;
                });
            });

            var outcome = await _downloader.DownloadTrackAsync(job.Track, opts, progress, job.Cts.Token);
            if (job.Cts.IsCancellationRequested) throw new OperationCanceledException();

            if (outcome.Success && opts.AutoAddToLibrary)
            {
                Dispatcher.UIThread.Post(() => job.Stage = "Adding to Musify library...");
                if (!string.IsNullOrWhiteSpace(opts.OutputDirectory) &&
                    !_settings.MusicFolders.Any(f => string.Equals(f, opts.OutputDirectory, StringComparison.OrdinalIgnoreCase)))
                {
                    _settings.MusicFolders.Add(opts.OutputDirectory);
                    _settings.Save();
                }
                await _library.InitializeAndSyncAsync();
            }

            Dispatcher.UIThread.Post(() =>
            {
                job.IsActive = false;
                job.IsCompleted = outcome.Success;
                job.IsFailed = !outcome.Success;
                job.IsCanceled = false;
                job.OutputPath = outcome.OutputPath;
                job.Progress = outcome.Success ? 100 : job.Progress;
                job.Stage = outcome.Success ? "Completed" : (outcome.Error ?? "Failed");
                job.Summary = outcome.Success ? outcome.Summary : "";
                PersistTasks();
                RefreshFilteredQueue();
                RefreshEngineStatus();
            });
        }
        catch (OperationCanceledException)
        {
            Dispatcher.UIThread.Post(() =>
            {
                job.IsActive = false;
                job.IsCompleted = false;
                job.IsFailed = false;
                job.IsCanceled = true;
                job.Stage = "Canceled";
                PersistTasks();
                RefreshFilteredQueue();
            });
        }
        finally
        {
            if (acquired) _parallelGate.Release();
        }
    }

    [RelayCommand]
    private void ClearFinished()
    {
        foreach (var j in DownloadQueue.Where(x => !x.IsActive).ToList())
            DownloadQueue.Remove(j);
        PersistTasks();
        RefreshFilteredQueue();
    }

    private sealed class PersistedTaskDto
    {
        public string Id { get; set; } = "";
        public string Provider { get; set; } = "";
        public string Title { get; set; } = "";
        public string Artist { get; set; } = "";
        public string Album { get; set; } = "";
        public string ArtworkUrl { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public int DurationSeconds { get; set; }
        public double Progress { get; set; }
        public string Stage { get; set; } = "";
        public string Summary { get; set; } = "";
        public bool IsActive { get; set; }
        public bool IsCompleted { get; set; }
        public bool IsFailed { get; set; }
        public bool IsCanceled { get; set; }
        public string? OutputPath { get; set; }
    }

    private void PersistTasks()
    {
        try
        {
            if (DownloadSettings.Load().Incognito) return;
            var list = DownloadQueue.Take(500).Select(j => new PersistedTaskDto
            {
                Id = j.Track.Id,
                Provider = j.Track.Provider,
                Title = j.Track.Title,
                Artist = j.Track.Artist,
                Album = j.Track.Album,
                ArtworkUrl = j.Track.ArtworkUrl,
                SourceUrl = j.Track.SourceUrl,
                DurationSeconds = j.Track.DurationSeconds,
                Progress = j.Progress,
                Stage = j.Stage,
                Summary = j.Summary,
                IsActive = j.IsActive,
                IsCompleted = j.IsCompleted,
                IsFailed = j.IsFailed,
                IsCanceled = j.IsCanceled,
                OutputPath = j.OutputPath,
            }).ToList();
            File.WriteAllText(TasksFilePath, JsonSerializer.Serialize(list));
        }
        catch { }
    }

    private void LoadPersistedTasks()
    {
        try
        {
            if (!File.Exists(TasksFilePath)) return;
            var list = JsonSerializer.Deserialize<List<PersistedTaskDto>>(File.ReadAllText(TasksFilePath));
            if (list == null) return;
            foreach (var d in list)
            {
                var track = new OnlineTrackResult
                {
                    Id = d.Id,
                    Provider = d.Provider,
                    Title = d.Title,
                    Artist = d.Artist,
                    Album = d.Album,
                    ArtworkUrl = d.ArtworkUrl,
                    SourceUrl = d.SourceUrl,
                    DurationSeconds = d.DurationSeconds,
                };
                var job = new DownloadJobViewModel(track)
                {
                    Progress = d.Progress,
                    Summary = d.Summary,
                    OutputPath = d.OutputPath,
                    IsCompleted = d.IsCompleted,
                    IsFailed = d.IsFailed,
                    IsCanceled = d.IsCanceled,
                };
                if (d.IsActive && !d.IsCompleted && !d.IsFailed && !d.IsCanceled)
                {
                    job.IsActive = false;
                    job.IsCanceled = true;
                    job.Stage = "Interrupted (click Retry)";
                }
                else
                {
                    job.IsActive = false;
                    job.Stage = d.Stage;
                }
                DownloadQueue.Add(job);
            }
        }
        catch { }
    }
}
