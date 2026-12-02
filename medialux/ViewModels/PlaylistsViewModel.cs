using XIME.Media;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using CommunityToolkit.Mvvm.ComponentModel;
using Medialux.Core;
using XIME.Core.Models;

namespace Medialux.ViewModels;

public partial class PlaylistsViewModel : ViewModelBase
{
    private readonly LibraryService _library;

    public ObservableCollection<Playlist> Playlists { get; } = new();

    [ObservableProperty] private Playlist? _selectedPlaylist;

    public PlaylistsViewModel(LibraryService library)
    {
        _library = library;
        // After a scan or File -> Refresh the songs have new tags and covers: reload, and keep the open playlist open.
        _library.LibraryChanged += () => Dispatcher.UIThread.Post(async () =>
        {
            var openId = SelectedPlaylist?.Id;
            await LoadAsync();
            if (openId != null) SelectedPlaylist = Playlists.FirstOrDefault(p => p.Id == openId);
        });
    }

    public bool IsDetailOpen => SelectedPlaylist != null;
    partial void OnSelectedPlaylistChanged(Playlist? value) => OnPropertyChanged(nameof(IsDetailOpen));

    public async Task LoadAsync() => HomeViewModel.Replace(Playlists, await _library.GetPlaylistsAsync());

    /// <summary>Imports an .xmpx (or legacy .json) file like the Android app: every named playlist is saved, and its tracks are
    /// matched by path first, then by title + artist. Returns a message for the user.</summary>
    public async Task<string> ImportAsync(string path)
    {
        var parsed = Xmpx.Parse(await File.ReadAllTextAsync(path));
        if (parsed.Count == 0) return "The file has no playlists (a playlist needs a name).";

        var matcher = new Xmpx.Matcher(await _library.GetAllTracksAsync());
        int matched = 0, total = 0;
        foreach (var p in parsed)
        {
            var tracks = new List<Track>();
            foreach (var r in p.Tracks)
            {
                var match = matcher.Find(r);
                if (match != null)
                {
                    tracks.Add(match);
                    matched++;
                }
                else
                {
                    // Ghost track
                    tracks.Add(new Track
                    {
                        Id = Guid.NewGuid().ToString(),
                        Title = r.Title ?? "Unknown Title",
                        Artist = r.Artist ?? "Unknown Artist",
                        Album = r.Album ?? "Unknown Album",
                        Path = r.Path ?? string.Empty,
                        Duration = r.Duration,
                        DateAdded = DateTimeOffset.Now.ToUnixTimeMilliseconds()
                    });
                }
            }
            total += p.Tracks.Count;
            await _library.AddPlaylistAsync(p.Name, string.IsNullOrWhiteSpace(p.Description) ? "Imported from .xmpx" : p.Description, tracks);
        }
        await LoadAsync();

        var what = parsed.Count == 1 ? $"'{parsed[0].Name}'" : $"{parsed.Count} playlists";
        var missing = total - matched;
        return missing == 0
            ? $"Imported {what} with all {matched} tracks."
            : $"Imported {what}. {matched} of {total} tracks were found in your library; {missing} are not on this computer (add their folder in Settings, then import again).";
    }

    public async Task ExportPlaylistAsync(Playlist playlist, string path) => await File.WriteAllTextAsync(path, Xmpx.WritePlaylist(playlist));

    public async Task<string> ExportAllAsync(string path)
    {
        if (Playlists.Count == 0) await LoadAsync();
        if (Playlists.Count == 0) return "There are no playlists to export yet.";
        await File.WriteAllTextAsync(path, Xmpx.WriteLibrary(Playlists));
        return $"Exported {Playlists.Count} playlist{(Playlists.Count == 1 ? "" : "s")}.";
    }

    public async Task DeleteAsync(Playlist playlist)
    {
        await _library.DeletePlaylistAsync(playlist.Id);
        App.Services.GetRequiredService<AppSettings>().ForgetContext(PlayContexts.ForPlaylist(playlist.Id));
        if (ReferenceEquals(SelectedPlaylist, playlist)) SelectedPlaylist = null;
        Playlists.Remove(playlist);
    }

    public async Task<bool> RenameAsync(Playlist playlist, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == playlist.Name) return false;
        string trimmed = newName.Trim();
        bool ok = await _library.RenamePlaylistAsync(playlist.Id, trimmed);
        if (ok)
        {
            playlist.Name = trimmed;
            await ReloadPreservingSelectionAsync();
        }
        return ok;
    }

    /// <summary>Adds a song to a playlist (right-click menu). Reloads counts and refreshes the
    /// open detail view. Returns false when the song is already in the playlist.</summary>
    public async Task<bool> AddTrackAsync(Playlist playlist, Track track)
    {
        bool added = await _library.AddTrackToPlaylistAsync(playlist.Id, track);
        if (added) await ReloadPreservingSelectionAsync();
        return added;
    }

    /// <summary>Removes a song from a playlist (right-click menu in the detail view).</summary>
    public async Task<bool> RemoveTrackAsync(Playlist playlist, Track track)
    {
        bool removed = await _library.RemoveTrackFromPlaylistAsync(playlist.Id, track.Id);
        if (removed) await ReloadPreservingSelectionAsync();
        return removed;
    }

    /// <summary>Creates a new playlist containing one song (right-click -&gt; New playlist).</summary>
    public async Task<Playlist> CreateWithTrackAsync(string name, Track track)
    {
        var created = await _library.AddPlaylistAsync(name, null, new[] { track });
        await ReloadPreservingSelectionAsync();
        return created;
    }

    private async Task ReloadPreservingSelectionAsync()
    {
        var openId = SelectedPlaylist?.Id;
        await LoadAsync();
        if (openId != null) SelectedPlaylist = Playlists.FirstOrDefault(p => p.Id == openId);
    }
}
