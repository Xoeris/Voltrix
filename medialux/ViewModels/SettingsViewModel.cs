using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Medialux.Core;

namespace Medialux.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly AppSettings _settings;
    private readonly LibraryService _library;
    private readonly MediaGalleryService _gallery;
    private readonly PlayerViewModel _player;

    [ObservableProperty] private int _tileSize;
    [ObservableProperty] private bool _disableGlassBlur;
    [ObservableProperty] private int _crossfadeSeconds;
    [ObservableProperty] private bool _normalizationEnabled;
    [ObservableProperty] private int _volume;
    [ObservableProperty] private int _inAppVolume;
    [ObservableProperty] private bool _showSplash;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _runAtStartup;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanStatus = "Your Pictures, Videos, and Downloads folders are scanned automatically.";

    public ObservableCollection<string> MediaFolders { get; }
    public ObservableCollection<string> MusicFolders { get; }

    public SettingsViewModel(AppSettings settings, LibraryService library, MediaGalleryService gallery, PlayerViewModel player)
    {
        _settings = settings;
        _library = library;
        _gallery = gallery;
        _player = player;
        _tileSize = Math.Clamp(settings.TileSize, 120, 280);
        _disableGlassBlur = settings.DisableGlassBlur;
        _crossfadeSeconds = settings.CrossfadeSeconds;
        _normalizationEnabled = settings.NormalizationEnabled;
        _volume = settings.Volume;
        _inAppVolume = settings.EffectiveInAppVolume;
        _showSplash = settings.ShowSplash;
        _closeToTray = settings.CloseToTray;
        _runAtStartup = settings.RunAtStartup;
        _startMinimizedToTray = settings.StartMinimizedToTray;
        MediaFolders = new ObservableCollection<string>(settings.MediaFolders);
        MusicFolders = new ObservableCollection<string>(settings.MusicFolders);
    }

    partial void OnTileSizeChanged(int value)
    {
        _settings.TileSize = Math.Clamp(value, 120, 280);
        _settings.Save();
        Views.MainWindow.Instance?.ApplyVisualSettings();
    }

    partial void OnDisableGlassBlurChanged(bool value)
    {
        _settings.DisableGlassBlur = value;
        _settings.Save();
        Views.MainWindow.Instance?.ApplyVisualSettings();
    }

    partial void OnCrossfadeSecondsChanged(int value)
    {
        _settings.CrossfadeSeconds = value;
        _player.WithMedia(m => m.CrossfadeDuration = value);
        _player.CrossfadeSettingMs = value * 500L;
        _settings.Save();
    }

    partial void OnShowSplashChanged(bool value)
    {
        _settings.ShowSplash = value;
        _settings.Save();
    }

    partial void OnCloseToTrayChanged(bool value)
    {
        _settings.CloseToTray = value;
        _settings.Save();
    }

    partial void OnRunAtStartupChanged(bool value)
    {
        _settings.RunAtStartup = value;
        _settings.Save();
        AutoStart.Apply(value);
    }

    partial void OnStartMinimizedToTrayChanged(bool value)
    {
        _settings.StartMinimizedToTray = value;
        _settings.Save();
    }

    partial void OnNormalizationEnabledChanged(bool value)
    {
        _settings.NormalizationEnabled = value;
        _player.WithMedia(m => m.NormalizationEnabled = value);
        ApplyVolume();
        _settings.Save();
    }

    partial void OnVolumeChanged(int value)
    {
        _settings.Volume = Math.Clamp(value, 0, 200);
        ApplyVolume();
        _settings.Save();
    }

    partial void OnInAppVolumeChanged(int value)
    {
        _settings.InAppVolume = Math.Clamp(value, 0, 100);
        ApplyInAppVolume();
        _settings.Save();
    }

    private void ApplyVolume() => _player.WithMedia(m => m.MasterVolume = _settings.EffectiveVolume);
    private void ApplyInAppVolume() => _player.WithMedia(m => m.InAppVolume = _settings.EffectiveInAppVolume);

    public void AddMediaFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || MediaFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        MediaFolders.Add(path);
        _settings.MediaFolders = MediaFolders.ToList();
        _settings.Save();
        _ = ScanNow();
    }

    public void AddFolder(string path) => AddMediaFolder(path);

    [RelayCommand]
    private void RemoveFolder(string path)
    {
        MediaFolders.Remove(path);
        _settings.MediaFolders = MediaFolders.ToList();
        _settings.Save();
        _ = ScanNow();
    }

    [RelayCommand]
    private async Task ScanNow()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanStatus = "Scanning media folders…";
        try
        {
            int count = await _gallery.ScanAsync();
            ScanStatus = $"Scan complete. Found {count:N0} media item{(count == 1 ? "" : "s")} ({_gallery.PhotoCount:N0} photos, {_gallery.VideoCount:N0} videos).";
        }
        catch (Exception ex) { ScanStatus = "Scan failed: " + ex.Message; }
        finally { IsScanning = false; }
    }

    [RelayCommand]
    private async Task RefreshLibrary() => await ScanNow();
}
