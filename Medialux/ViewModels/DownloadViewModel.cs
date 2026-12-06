using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medialux.Core;
using Medialux.Core.Downloader;

namespace Medialux.ViewModels;

public enum DownloadFilterTab
{
    All,
    Downloading,
    Finished,
    Failed,
    Canceled
}

public sealed partial class MediaDownloadJobViewModel : ObservableObject
{
    public OnlineMediaResult Item { get; }
    public CancellationTokenSource Cts { get; private set; } = new();

    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _stage = "Queued";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isActive = true;
    [ObservableProperty] private bool _isCompleted;
    [ObservableProperty] private bool _isFailed;
    [ObservableProperty] private bool _isCanceled;
    [ObservableProperty] private string? _outputPath;

    public string Title => $"{Item.Title} [{Item.Kind}]";
    public bool IsRetryable => IsFailed || IsCanceled;

    public string StatusBadge => IsActive ? "DOWNLOADING"
        : IsCompleted ? "FINISHED"
        : IsCanceled ? "CANCELED"
        : IsFailed ? "ERROR"
        : "QUEUED";

    public MediaDownloadJobViewModel(OnlineMediaResult item) => Item = item;

    partial void OnIsActiveChanged(bool value) { OnPropertyChanged(nameof(StatusBadge)); OnPropertyChanged(nameof(IsRetryable)); }
    partial void OnIsCompletedChanged(bool value) { OnPropertyChanged(nameof(StatusBadge)); OnPropertyChanged(nameof(IsRetryable)); }
    partial void OnIsFailedChanged(bool value) { OnPropertyChanged(nameof(StatusBadge)); OnPropertyChanged(nameof(IsRetryable)); }
    partial void OnIsCanceledChanged(bool value) { OnPropertyChanged(nameof(StatusBadge)); OnPropertyChanged(nameof(IsRetryable)); }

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
        OutputPath = null;
    }
}

public sealed partial class DownloadViewModel : ViewModelBase
{
    private static readonly string TasksPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Medialux", "download_tasks.json");

    private static readonly string[] VideoFormatKeys = ["mp4", "mkv", "webm", "original"];
    private static readonly string[] VideoQualityKeys = ["best", "2160", "1440", "1080", "720", "480"];
    private static readonly string[] VideoCodecKeys = ["auto", "avc1", "hevc", "vp9", "av01"];
    private static readonly string[] ImageFormatKeys = ["original", "jpg", "png", "webp"];

    private readonly MediaDownloadService _downloader;
    private readonly SettingsViewModel _settingsVm;
    private readonly SemaphoreSlim _concurrency = new(2);
    private bool _loadingSettings;

    public ObservableCollection<OnlineMediaResult> SearchResults { get; } = new();
    public ObservableCollection<MediaDownloadJobViewModel> Queue { get; } = new();
    public ObservableCollection<MediaDownloadJobViewModel> FilteredQueue { get; } = new();

    public string[] VideoFormatLabels { get; } = ["MP4", "MKV", "WEBM", "Original"];
    public string[] VideoQualityLabels { get; } = ["Best / 4K", "2160p (4K)", "1440p (2K)", "1080p (FHD)", "720p (HD)", "480p (SD)"];
    public string[] VideoCodecLabels { get; } = ["Auto", "H.264 (AVC)", "HEVC (H.265)", "VP9", "AV1"];
    public string[] ImageFormatLabels { get; } = ["Original", "JPG", "PNG", "WEBP"];

    [ObservableProperty] private string _searchQuery = "";
    [ObservableProperty] private bool _isSearching;
    [ObservableProperty] private string _statusText = "Paste a video, playlist, or image URL, or search videos.";
    [ObservableProperty] private string _engineStatus = "";
    [ObservableProperty] private bool _isInstallingYtDlp;

    [ObservableProperty] private DownloadFilterTab _activeFilter = DownloadFilterTab.All;
    [ObservableProperty] private bool _isOptionsOpen;

    // Persistent Image & Video Options (NO Audio-only options)
    [ObservableProperty] private int _selectedVideoFormatIndex;
    [ObservableProperty] private int _selectedVideoQualityIndex;
    [ObservableProperty] private int _selectedVideoCodecIndex;
    [ObservableProperty] private int _selectedImageFormatIndex;
    [ObservableProperty] private bool _embedThumbnail = true;
    [ObservableProperty] private bool _saveThumbnail;
    [ObservableProperty] private bool _embedMetadata = true;
    [ObservableProperty] private bool _embedSubtitles;
    [ObservableProperty] private bool _saveSubtitles;
    [ObservableProperty] private bool _useAria2c;
    [ObservableProperty] private bool _downloadPlaylist = true;
    [ObservableProperty] private bool _autoAddToGallery = true;
    [ObservableProperty] private string _videoOutputDirectory = "";
    [ObservableProperty] private string _imageOutputDirectory = "";

    public bool ShowSearchPanel => ActiveFilter == DownloadFilterTab.All;
    public bool HasMultipleResults => SearchResults.Count > 1 && ShowSearchPanel;
    public int RetryableCount => Queue.Count(j => j.IsRetryable);
    public bool HasRetryable => RetryableCount > 0;
    public string RetryAllText => RetryableCount > 0 ? $"Retry ({RetryableCount})" : "Retry";
    public string TaskCountText => FilteredQueue.Count == 1 ? "1 task" : $"{FilteredQueue.Count} tasks";
    public bool HasNoVisibleTasks => FilteredQueue.Count == 0;

    public string TasksHeaderText => ActiveFilter switch
    {
        DownloadFilterTab.Downloading => "Downloading",
        DownloadFilterTab.Finished => "Finished",
        DownloadFilterTab.Failed => "Failed",
        DownloadFilterTab.Canceled => "Canceled",
        _ => "Downloads",
    };

    public string EmptyTasksMessage => ActiveFilter switch
    {
        DownloadFilterTab.Downloading => "No active downloads.",
        DownloadFilterTab.Finished => "No finished downloads yet.",
        DownloadFilterTab.Failed => "No failed downloads.",
        DownloadFilterTab.Canceled => "No canceled downloads.",
        _ => "No downloads yet. Search or paste a video/image URL to start.",
    };

    public DownloadViewModel(MediaDownloadService downloader, SettingsViewModel settingsVm)
    {
        _downloader = downloader;
        _settingsVm = settingsVm;

        LoadPersistentOptions();
        LoadPersistedTasks();
        RefreshEngineStatus();
        RebuildFilteredQueue();
    }

    private void LoadPersistentOptions()
    {
        _loadingSettings = true;
        try
        {
            var ds = MediaDownloadSettings.Load();
            VideoOutputDirectory = ds.VideoFolder;
            ImageOutputDirectory = ds.ImageFolder;
            SelectedVideoFormatIndex = Math.Max(0, Array.FindIndex(VideoFormatKeys, k => k.Equals(ds.VideoFormat, StringComparison.OrdinalIgnoreCase)));
            SelectedVideoQualityIndex = Math.Max(0, Array.FindIndex(VideoQualityKeys, k => k.Equals(ds.VideoQuality, StringComparison.OrdinalIgnoreCase)));
            SelectedVideoCodecIndex = Math.Max(0, Array.FindIndex(VideoCodecKeys, k => k.Equals(ds.VideoCodec, StringComparison.OrdinalIgnoreCase)));
            SelectedImageFormatIndex = Math.Max(0, Array.FindIndex(ImageFormatKeys, k => k.Equals(ds.ImageFormat, StringComparison.OrdinalIgnoreCase)));
            EmbedThumbnail = ds.EmbedThumbnail;
            SaveThumbnail = ds.SaveThumbnail;
            EmbedMetadata = ds.EmbedMetadata;
            EmbedSubtitles = ds.EmbedSubtitles;
            SaveSubtitles = ds.SaveSubtitles;
            UseAria2c = ds.UseAria2c;
            DownloadPlaylist = ds.DownloadPlaylist;
        }
        finally { _loadingSettings = false; }
    }

    private void SavePersistentOptions()
    {
        if (_loadingSettings) return;
        try
        {
            var ds = MediaDownloadSettings.Load();
            ds.VideoFormat = VideoFormatKeys[Math.Clamp(SelectedVideoFormatIndex, 0, VideoFormatKeys.Length - 1)];
            ds.VideoQuality = VideoQualityKeys[Math.Clamp(SelectedVideoQualityIndex, 0, VideoQualityKeys.Length - 1)];
            ds.VideoCodec = VideoCodecKeys[Math.Clamp(SelectedVideoCodecIndex, 0, VideoCodecKeys.Length - 1)];
            ds.ImageFormat = ImageFormatKeys[Math.Clamp(SelectedImageFormatIndex, 0, ImageFormatKeys.Length - 1)];
            ds.EmbedThumbnail = EmbedThumbnail;
            ds.SaveThumbnail = SaveThumbnail;
            ds.EmbedMetadata = EmbedMetadata;
            ds.EmbedSubtitles = EmbedSubtitles;
            ds.SaveSubtitles = SaveSubtitles;
            ds.UseAria2c = UseAria2c;
            ds.DownloadPlaylist = DownloadPlaylist;
            if (!string.IsNullOrWhiteSpace(VideoOutputDirectory)) ds.VideoFolder = VideoOutputDirectory.Trim();
            if (!string.IsNullOrWhiteSpace(ImageOutputDirectory)) ds.ImageFolder = ImageOutputDirectory.Trim();
            ds.Save();
        }
        catch { }
    }

    partial void OnSelectedVideoFormatIndexChanged(int value) => SavePersistentOptions();
    partial void OnSelectedVideoQualityIndexChanged(int value) => SavePersistentOptions();
    partial void OnSelectedVideoCodecIndexChanged(int value) => SavePersistentOptions();
    partial void OnSelectedImageFormatIndexChanged(int value) => SavePersistentOptions();
    partial void OnEmbedThumbnailChanged(bool value) => SavePersistentOptions();
    partial void OnSaveThumbnailChanged(bool value) => SavePersistentOptions();
    partial void OnEmbedMetadataChanged(bool value) => SavePersistentOptions();
    partial void OnEmbedSubtitlesChanged(bool value) => SavePersistentOptions();
    partial void OnSaveSubtitlesChanged(bool value) => SavePersistentOptions();
    partial void OnUseAria2cChanged(bool value) => SavePersistentOptions();
    partial void OnDownloadPlaylistChanged(bool value) => SavePersistentOptions();
    partial void OnVideoOutputDirectoryChanged(string value) => SavePersistentOptions();
    partial void OnImageOutputDirectoryChanged(string value) => SavePersistentOptions();

    partial void OnActiveFilterChanged(DownloadFilterTab value)
    {
        OnPropertyChanged(nameof(ShowSearchPanel));
        OnPropertyChanged(nameof(HasMultipleResults));
        OnPropertyChanged(nameof(TasksHeaderText));
        OnPropertyChanged(nameof(EmptyTasksMessage));
        RebuildFilteredQueue();
    }

    public void RefreshEngineStatus()
    {
        string yt = _downloader.HasYtDlp ? "yt-dlp ready" : "yt-dlp will auto-install";
        string ff = _downloader.HasFfmpeg ? "ffmpeg ready" : "ffmpeg optional";
        EngineStatus = $"{yt}  ·  {ff}  ·  Video + Image Downloader";
    }

    [RelayCommand]
    public void ToggleOptions() => IsOptionsOpen = !IsOptionsOpen;

    public void SetFilterTab(DownloadFilterTab tab) => ActiveFilter = tab;

    [RelayCommand]
    public async Task InstallYtDlpAsync()
    {
        if (IsInstallingYtDlp) return;
        IsInstallingYtDlp = true;
        try
        {
            var prog = new Progress<MediaDownloadProgress>(r => Dispatcher.UIThread.Post(() => StatusText = r.Stage));
            await _downloader.EnsureYtDlpAsync(prog);
            RefreshEngineStatus();
            StatusText = "yt-dlp is ready.";
        }
        catch (Exception ex) { StatusText = $"Could not install yt-dlp: {ex.Message}"; }
        finally { IsInstallingYtDlp = false; }
    }

    [RelayCommand]
    public async Task SearchAsync()
    {
        var q = (SearchQuery ?? "").Trim();
        if (string.IsNullOrWhiteSpace(q) || IsSearching) return;
        IsSearching = true;
        StatusText = $"Resolving \"{q}\"...";
        try
        {
            var results = await _downloader.SearchAsync(q);
            SearchResults.Clear();
            foreach (var r in results) SearchResults.Add(r);
            OnPropertyChanged(nameof(HasMultipleResults));

            if (results.Count == 0)
                StatusText = $"No videos or images found for \"{q}\".";
            else if (results.Count == 1 && Uri.TryCreate(q, UriKind.Absolute, out _))
            {
                StatusText = $"Resolved {results[0].Provider} ({results[0].Kind})";
                if (MediaDownloadSettings.Load().ConfigureBeforeDownload)
                    IsOptionsOpen = true;
                else
                    DownloadItem(results[0]);
            }
            else
                StatusText = $"Found {results.Count} item(s)";
        }
        catch (Exception ex) { StatusText = $"Search failed: {ex.Message}"; }
        finally { IsSearching = false; }
    }

    [RelayCommand]
    public void DownloadAllResults()
    {
        if (SearchResults.Count == 0) return;
        int count = 0;
        foreach (var item in SearchResults.ToList())
        {
            DownloadItem(item);
            count++;
        }
        StatusText = $"Queued {count} item(s) for download.";
    }

    [RelayCommand]
    public void RetryAllFailedOrCanceled()
    {
        int count = 0;
        foreach (var job in Queue.Where(j => j.IsRetryable).ToList())
        {
            RetryJob(job);
            count++;
        }
        if (count > 0) StatusText = $"Retrying {count} task(s)...";
    }

    public void DownloadItem(OnlineMediaResult item)
    {
        var job = new MediaDownloadJobViewModel(item);
        Queue.Insert(0, job);
        RebuildFilteredQueue();
        PersistTasks();
        _ = RunJobAsync(job);
    }

    public void RetryJob(MediaDownloadJobViewModel job)
    {
        if (job.IsActive) return;
        job.ResetForRetry();
        RebuildFilteredQueue();
        PersistTasks();
        _ = RunJobAsync(job);
    }

    public void CancelJob(MediaDownloadJobViewModel job)
    {
        if (!job.IsActive) return;
        job.IsCanceled = true;
        job.IsActive = false;
        job.Stage = "Canceled";
        try { job.Cts.Cancel(); } catch { }
        RebuildFilteredQueue();
        PersistTasks();
    }

    public void RemoveJob(MediaDownloadJobViewModel job)
    {
        if (job.IsActive) CancelJob(job);
        Queue.Remove(job);
        RebuildFilteredQueue();
        PersistTasks();
    }

    public void OpenJobFolder(MediaDownloadJobViewModel job)
    {
        var dir = !string.IsNullOrWhiteSpace(job.OutputPath) ? Path.GetDirectoryName(job.OutputPath) : VideoOutputDirectory;
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
        try { Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true }); } catch { }
    }

    [RelayCommand]
    public void ClearFinished()
    {
        foreach (var j in Queue.Where(j => !j.IsActive).ToList()) Queue.Remove(j);
        RebuildFilteredQueue();
        PersistTasks();
    }

    private MediaDownloadOptions BuildOptions()
    {
        var ds = MediaDownloadSettings.Load();
        return new MediaDownloadOptions
        {
            VideoFormat = VideoFormatKeys[Math.Clamp(SelectedVideoFormatIndex, 0, VideoFormatKeys.Length - 1)],
            VideoQuality = VideoQualityKeys[Math.Clamp(SelectedVideoQualityIndex, 0, VideoQualityKeys.Length - 1)],
            VideoCodec = VideoCodecKeys[Math.Clamp(SelectedVideoCodecIndex, 0, VideoCodecKeys.Length - 1)],
            ImageFormat = ImageFormatKeys[Math.Clamp(SelectedImageFormatIndex, 0, ImageFormatKeys.Length - 1)],
            EmbedThumbnail = EmbedThumbnail,
            SaveThumbnail = SaveThumbnail,
            EmbedMetadata = EmbedMetadata,
            EmbedSubtitles = EmbedSubtitles,
            SaveSubtitles = SaveSubtitles,
            SubtitleLangs = ds.SubtitleLangs,
            UseAria2c = UseAria2c,
            DownloadPlaylist = DownloadPlaylist,
            AutoAddToGallery = AutoAddToGallery,
            VideoOutputDirectory = string.IsNullOrWhiteSpace(VideoOutputDirectory) ? ds.VideoFolder : VideoOutputDirectory,
            ImageOutputDirectory = string.IsNullOrWhiteSpace(ImageOutputDirectory) ? ds.ImageFolder : ImageOutputDirectory,
        };
    }

    private async Task RunJobAsync(MediaDownloadJobViewModel job)
    {
        var opts = BuildOptions();
        await _concurrency.WaitAsync(job.Cts.Token).ConfigureAwait(false);
        try
        {
            var prog = new Progress<MediaDownloadProgress>(r => Dispatcher.UIThread.Post(() =>
            {
                if (job.IsCanceled) return;
                job.Progress = r.Percent;
                job.Stage = r.Stage;
            }));
            var outcome = await _downloader.DownloadMediaAsync(job.Item, opts, prog, job.Cts.Token);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                job.IsActive = false;
                if (job.IsCanceled || outcome.Error == "Canceled")
                {
                    job.IsCanceled = true;
                    job.Stage = "Canceled";
                }
                else if (outcome.Success)
                {
                    job.IsCompleted = true;
                    job.Progress = 100;
                    job.OutputPath = outcome.OutputPath;
                    job.Summary = outcome.Summary;
                    job.Stage = "Saved";
                    if (opts.AutoAddToGallery)
                    {
                        var folder = Path.GetDirectoryName(outcome.OutputPath);
                        if (!string.IsNullOrWhiteSpace(folder)) _settingsVm.AddMediaFolder(folder);
                    }
                }
                else
                {
                    job.IsFailed = true;
                    job.Stage = outcome.Error ?? "Download failed";
                }
                RebuildFilteredQueue();
                PersistTasks();
            });
        }
        catch (OperationCanceledException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                job.IsActive = false;
                job.IsCanceled = true;
                job.Stage = "Canceled";
                RebuildFilteredQueue();
                PersistTasks();
            });
        }
        finally { _concurrency.Release(); }
    }

    public void RebuildFilteredQueue()
    {
        FilteredQueue.Clear();
        foreach (var j in Queue)
        {
            bool match = ActiveFilter switch
            {
                DownloadFilterTab.Downloading => j.IsActive,
                DownloadFilterTab.Finished => j.IsCompleted,
                DownloadFilterTab.Failed => j.IsFailed,
                DownloadFilterTab.Canceled => j.IsCanceled,
                _ => true,
            };
            if (match) FilteredQueue.Add(j);
        }
        OnPropertyChanged(nameof(TaskCountText));
        OnPropertyChanged(nameof(HasNoVisibleTasks));
        OnPropertyChanged(nameof(RetryableCount));
        OnPropertyChanged(nameof(HasRetryable));
        OnPropertyChanged(nameof(RetryAllText));
    }

    private sealed class PersistedTask
    {
        public string Id { get; set; } = "";
        public string Provider { get; set; } = "";
        public OnlineMediaKind Kind { get; set; }
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public string ThumbnailUrl { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public double Progress { get; set; }
        public string Stage { get; set; } = "";
        public string Summary { get; set; } = "";
        public bool IsActive { get; set; }
        public bool IsCompleted { get; set; }
        public bool IsFailed { get; set; }
        public bool IsCanceled { get; set; }
        public string? OutputPath { get; set; }
    }

    private void LoadPersistedTasks()
    {
        if (MediaDownloadSettings.Load().Incognito) return;
        try
        {
            if (!File.Exists(TasksPath)) return;
            var list = JsonSerializer.Deserialize<List<PersistedTask>>(File.ReadAllText(TasksPath));
            if (list == null) return;
            foreach (var p in list)
            {
                var job = new MediaDownloadJobViewModel(new OnlineMediaResult
                {
                    Id = p.Id, Provider = p.Provider, Kind = p.Kind, Title = p.Title,
                    Author = p.Author, ThumbnailUrl = p.ThumbnailUrl, SourceUrl = p.SourceUrl,
                })
                {
                    Progress = p.Progress,
                    Stage = p.IsActive ? "Interrupted" : p.Stage,
                    Summary = p.Summary,
                    IsActive = false,
                    IsCompleted = p.IsCompleted,
                    IsFailed = p.IsFailed,
                    IsCanceled = p.IsCanceled || p.IsActive,
                    OutputPath = p.OutputPath,
                };
                Queue.Add(job);
            }
        }
        catch { }
    }

    private void PersistTasks()
    {
        if (MediaDownloadSettings.Load().Incognito) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(TasksPath)!);
            var list = Queue.Select(j => new PersistedTask
            {
                Id = j.Item.Id, Provider = j.Item.Provider, Kind = j.Item.Kind, Title = j.Item.Title,
                Author = j.Item.Author, ThumbnailUrl = j.Item.ThumbnailUrl, SourceUrl = j.Item.SourceUrl,
                Progress = j.Progress, Stage = j.Stage, Summary = j.Summary,
                IsActive = j.IsActive, IsCompleted = j.IsCompleted, IsFailed = j.IsFailed,
                IsCanceled = j.IsCanceled, OutputPath = j.OutputPath,
            }).ToList();
            File.WriteAllText(TasksPath, JsonSerializer.Serialize(list));
        }
        catch { }
    }
}
