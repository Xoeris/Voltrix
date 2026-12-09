using XIME.Media;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using Musify.ViewModels;
using XIME.Core.Models;

namespace Musify.Views;

public partial class PlaylistsPage : UserControl, IActivatablePage
{
    private readonly PlaylistsViewModel _vm;

    public PlaylistsPage()
    {
        InitializeComponent();
        _vm = App.Services.GetRequiredService<PlaylistsViewModel>();
        DataContext = _vm;
        PlaylistTracks.ItemTemplate = TrackViews.Row;
        Header.Content = TrackViews.HeaderRow();
        EmptyState.IsVisible = true;
        _vm.Playlists.CollectionChanged += (_, _) => EmptyState.IsVisible = _vm.Playlists.Count == 0;
        // Like Musify Android: opening a playlist while nothing plays shows its own shuffle / repeat, and going back to
        // the list shows the Library's. While music plays, browsing leaves the playing context alone.
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(PlaylistsViewModel.SelectedPlaylist)) return;
            var player = App.Services.GetRequiredService<PlayerViewModel>();
            if (player.IsPlaying) return;
            player.SwitchContext(_vm.SelectedPlaylist is { } p ? PlayContexts.ForPlaylist(p.Id) : PlayContexts.Library);
        };
    }

    public void OnActivated() => _ = _vm.LoadAsync();

    private void Import_Click(object? sender, RoutedEventArgs e) => _ = ImportAsync();
    private void ExportAll_Click(object? sender, RoutedEventArgs e) => _ = ExportAllAsync();

    public async Task ImportAsync()
    {
        var window = MainWindow.Instance;
        var path = await FilePicker.OpenFileAsync(window, "Import playlist", "Musify Playlist (.xmpx)", "*.xmpx", "*.json");
        if (string.IsNullOrEmpty(path)) return;
        string message;
        try { message = await _vm.ImportAsync(path); }
        catch (Exception ex) { message = "Failed to import the playlist.\n\n" + ex.Message; }
        await MusifyDialog.ShowAsync(window, message, "Import playlist");
    }

    private async Task<string?> PickSavePathAsync(string title, string suggestedName)
    {
        return await FilePicker.SaveFileAsync(MainWindow.Instance, title, suggestedName, "xmpx", "Musify Playlist (.xmpx)");
    }

    public async Task ExportAllAsync()
    {
        var path = await PickSavePathAsync("Export all playlists", Xmpx.FileName("AllPlaylists"));
        if (string.IsNullOrEmpty(path)) return;
        string message;
        try { message = await _vm.ExportAllAsync(path); }
        catch (Exception ex) { message = "Failed to export.\n\n" + ex.Message; }
        await MusifyDialog.ShowAsync(MainWindow.Instance, message, "Export playlists");
    }

    private async void ExportOne_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedPlaylist is not { } p) return;
        var path = await PickSavePathAsync("Export playlist", Xmpx.FileName(p.Name));
        if (string.IsNullOrEmpty(path)) return;
        try { await _vm.ExportPlaylistAsync(p, path); }
        catch (Exception ex) { await MusifyDialog.ShowAsync(MainWindow.Instance, "Failed to export.\n\n" + ex.Message, "Export playlist"); }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.SelectedPlaylist is { } p)
        {
            bool confirm = await MusifyDialog.ShowConfirmAsync(
                MainWindow.Instance, 
                $"Are you sure you want to delete '{p.Name}'? This action cannot be undone.", 
                "Delete Playlist");
                
            if (confirm) await _vm.DeleteAsync(p);
        }
    }

    private async void DeleteAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm.Playlists.Count == 0) return;
        
        bool confirm = await MusifyDialog.ShowConfirmAsync(
            MainWindow.Instance, 
            "Are you sure you want to delete all playlists? This action cannot be undone.", 
            "Delete All Playlists");
            
        if (!confirm) return;

        var allPlaylists = _vm.Playlists.ToList();
        foreach (var p in allPlaylists)
        {
            await _vm.DeleteAsync(p);
        }
        await MusifyDialog.ShowAsync(MainWindow.Instance, "All playlists have been deleted.", "Delete All Playlists");
    }

    private void PlaylistCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: Playlist p } card) return;
        _lastCard = card;
        _vm.SelectedPlaylist = p;
        // The playlist springs out of the card that was clicked, as on Android.
        if (TopLevel.GetTopLevel(this) is { } top) Motion.MorphFrom(card, DetailView, top);
    }

    private void PlaylistCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(sender as Control).Properties.IsRightButtonPressed) return;
        if (sender is not Control { DataContext: Playlist p } anchor) return;
        e.Handled = true;
        _ = ShowPlaylistContextMenuAsync(anchor, p);
    }

    private async Task ShowPlaylistContextMenuAsync(Control anchor, Playlist playlist)
    {
        const string Svg = "avares://Musify/resources/svg/";
        var player = App.Services.GetRequiredService<PlayerViewModel>();

        var menu = new ContextMenu { MinWidth = 240 };

        // ── Play ──
        var playItem = new MenuItem
        {
            Header = "Play",
            Icon = new SvgIcon { Source = Svg + "xoeris_play.svg", Width = 16, Height = 16 },
            IsEnabled = playlist.Tracks.Count > 0,
        };
        playItem.Click += (_, _) =>
        {
            _vm.SelectedPlaylist = playlist;
            PlaySelected(shuffle: false);
        };
        menu.Items.Add(playItem);

        // ── Shuffle ──
        var shuffleItem = new MenuItem
        {
            Header = "Shuffle",
            Icon = new SvgIcon { Source = Svg + "xoeris_shuffle.svg", Width = 16, Height = 16 },
            IsEnabled = playlist.Tracks.Count > 0,
        };
        shuffleItem.Click += (_, _) =>
        {
            _vm.SelectedPlaylist = playlist;
            PlaySelected(shuffle: true);
        };
        menu.Items.Add(shuffleItem);

        // ── Add to queue ──
        var addToQueue = new MenuItem
        {
            Header = "Add to queue",
            Icon = new SvgIcon { Source = Svg + "xoeris_queue.svg", Width = 16, Height = 16 },
            IsEnabled = playlist.Tracks.Count > 0,
        };
        addToQueue.Click += (_, _) =>
        {
            foreach (var track in playlist.Tracks)
            {
                player.Enqueue(track);
            }
            XoerisToast.Show(MainWindow.Instance, $"Added {playlist.Tracks.Count} tracks to the queue.", "Queue", XoerisKind.Success);
        };
        menu.Items.Add(addToQueue);

        menu.Items.Add(new Separator());

        // ── Rename playlist ──
        var renameItem = new MenuItem
        {
            Header = "Rename playlist...",
            Icon = new SvgIcon { Source = Svg + "xoeris_settings.svg", Width = 16, Height = 16 },
        };
        renameItem.Click += async (_, _) =>
        {
            string? newName = await XoerisDialog.InputAsync(
                MainWindow.Instance,
                $"Enter a new name for '{playlist.Name}':",
                "Rename Playlist",
                playlist.Name,
                okText: "Rename");

            if (string.IsNullOrWhiteSpace(newName) || newName.Trim() == playlist.Name) return;

            string trimmed = newName.Trim();
            bool ok = await _vm.RenameAsync(playlist, trimmed);
            if (ok)
            {
                XoerisToast.Show(MainWindow.Instance, $"Renamed playlist to '{trimmed}'.", "Playlist Renamed", XoerisKind.Success);
            }
        };
        menu.Items.Add(renameItem);

        // ── Export playlist ──
        var exportItem = new MenuItem
        {
            Header = "Export playlist...",
            Icon = new SvgIcon { Source = Svg + "xoeris_folder.svg", Width = 16, Height = 16 },
        };
        exportItem.Click += async (_, _) =>
        {
            var path = await PickSavePathAsync("Export playlist", Xmpx.FileName(playlist.Name));
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                await _vm.ExportPlaylistAsync(playlist, path);
                XoerisToast.Show(MainWindow.Instance, $"Exported '{playlist.Name}'.", "Export playlist", XoerisKind.Success);
            }
            catch (Exception ex)
            {
                await MusifyDialog.ShowAsync(MainWindow.Instance, "Failed to export.\n\n" + ex.Message, "Export playlist");
            }
        };
        menu.Items.Add(exportItem);

        menu.Items.Add(new Separator());

        // ── Delete playlist ──
        var deleteItem = new MenuItem
        {
            Header = "Delete playlist",
            Icon = new SvgIcon { Source = Svg + "xoeris_window_close.svg", Width = 16, Height = 16 },
            Foreground = Avalonia.Media.Brushes.IndianRed,
        };
        deleteItem.Click += async (_, _) =>
        {
            bool confirm = await MusifyDialog.ShowConfirmAsync(
                MainWindow.Instance,
                $"Are you sure you want to delete '{playlist.Name}'? This action cannot be undone.",
                "Delete Playlist");

            if (confirm)
            {
                await _vm.DeleteAsync(playlist);
                XoerisToast.Show(MainWindow.Instance, $"Deleted '{playlist.Name}'.", "Playlist Deleted", XoerisKind.Info);
            }
        };
        menu.Items.Add(deleteItem);

        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    private Control? _lastCard;

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } top) Motion.MorphTo(DetailView, _lastCard, top, () => _vm.SelectedPlaylist = null);
        else _vm.SelectedPlaylist = null;
    }

    private void PlayAll_Click(object? sender, RoutedEventArgs e) => PlaySelected(shuffle: false);
    private void Shuffle_Click(object? sender, RoutedEventArgs e) => PlaySelected(shuffle: true);

    private void PlaySelected(bool shuffle)
    {
        var tracks = _vm.SelectedPlaylist?.Tracks;
        if (tracks == null || tracks.Count == 0) return;
        var player = App.Services.GetRequiredService<PlayerViewModel>();
        var context = PlayContexts.ForPlaylist(_vm.SelectedPlaylist!.Id);
        player.SwitchContext(context); // Shuffle / Play set this playlist's own shuffle, not another's
        if (player.IsShuffleEnabled != shuffle) player.ToggleShuffleCommand.Execute(null);
        var first = shuffle ? tracks[Random.Shared.Next(tracks.Count)] : tracks[0];
        player.Play(first, tracks, context);
    }
}
