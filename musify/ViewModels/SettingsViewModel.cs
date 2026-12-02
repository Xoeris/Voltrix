using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Musify.Core;

namespace Musify.ViewModels;

public partial class SettingsViewModel : ViewModelBase
{
    private readonly AppSettings _settings;
    private readonly LibraryService _library;
    private readonly PlayerViewModel _player;

    [ObservableProperty] private int _crossfadeSeconds;
    [ObservableProperty] private bool _normalizationEnabled;
    [ObservableProperty] private int _volume;
    [ObservableProperty] private int _inAppVolume;
    [ObservableProperty] private bool _showSplash;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _runAtStartup;
    [ObservableProperty] private bool _startMinimizedToTray;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _scanStatus = "Your Music folder and Downloads are always scanned.";

    public ObservableCollection<string> MusicFolders { get; }

    public SettingsViewModel(AppSettings settings, LibraryService library, PlayerViewModel player)
    {
        _settings = settings;
        _library = library;
        _player = player;
        _crossfadeSeconds = settings.CrossfadeSeconds;
        _normalizationEnabled = settings.NormalizationEnabled;
        _volume = settings.Volume;
        _inAppVolume = settings.EffectiveInAppVolume;
        _showSplash = settings.ShowSplash;
        _closeToTray = settings.CloseToTray;
        _runAtStartup = settings.RunAtStartup;
        _startMinimizedToTray = settings.StartMinimizedToTray;
        MusicFolders = new ObservableCollection<string>(settings.MusicFolders);
    }

    partial void OnCrossfadeSecondsChanged(int value)
    {
        _settings.CrossfadeSeconds = value;
        _player.WithMedia(m => m.CrossfadeDuration = value);
        _player.CrossfadeSettingMs = value * 500L; // fade-out half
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

    private void ApplyVolume()
    {
        int volume = _settings.EffectiveVolume;
        _player.WithMedia(m => m.MasterVolume = volume);
    }

    private void ApplyInAppVolume()
    {
        int inAppVolume = _settings.EffectiveInAppVolume;
        _player.WithMedia(m => m.InAppVolume = inAppVolume);
    }

    public void AddFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || MusicFolders.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        MusicFolders.Add(path);
        _settings.MusicFolders = MusicFolders.ToList();
        _settings.Save();
        _ = ScanNow();
    }

    [RelayCommand]
    private void RemoveFolder(string path)
    {
        MusicFolders.Remove(path);
        _settings.MusicFolders = MusicFolders.ToList();
        _settings.Save();
    }

    [RelayCommand]
    private async Task ScanNow()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanStatus = "Scanning…";
        try
        {
            int added = await _library.InitializeAndSyncAsync();
            ScanStatus = added == 0 ? "Scan complete. No new tracks." : $"Scan complete. Added {added} new track{(added == 1 ? "" : "s")}.";
        }
        catch (Exception ex) { ScanStatus = "Scan failed: " + ex.Message; }
        finally { IsScanning = false; }
    }

    /// <summary>File -> Refresh: re-reads every song (tags, cover, length) as if its file had been replaced, and adds new ones.</summary>
    [RelayCommand]
    private async Task RefreshLibrary()
    {
        if (IsScanning) return;
        IsScanning = true;
        ScanStatus = "Refreshing all music…";
        try
        {
            var r = await _library.RefreshAllAsync();
            await _player.ReloadCurrentTrackAsync();
            ScanStatus = $"Refresh complete. Updated {r.Updated}, added {r.Added}"
                         + (r.Missing > 0 ? $", {r.Missing} not found on this device." : ".");
        }
        catch (Exception ex) { ScanStatus = "Refresh failed: " + ex.Message; }
        finally { IsScanning = false; }
    }
}
