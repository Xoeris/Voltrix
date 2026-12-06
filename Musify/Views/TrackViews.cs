using System.Collections;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using Musify.ViewModels;
using XIME.Core.Models;

namespace Musify.Views;

/// <summary>Shared track presenters: a list row (double-click plays) and a grid card (click plays). Both queue the rest of their list.</summary>
public static class TrackViews
{
    private static IBrush B(string hex) => new SolidColorBrush(Color.Parse(hex));

    /// <summary>Plays <paramref name="track"/> with the items of the nearest list around <paramref name="source"/> as the queue.</summary>
    public static void Play(Control source, Track track)
    {
        var list = source.FindAncestorOfType<ItemsControl>()?.ItemsSource as IEnumerable;
        var playlist = source.FindAncestorOfType<PlaylistsPage>() is not null
            ? App.Services.GetRequiredService<PlaylistsViewModel>().SelectedPlaylist : null;
        var context = playlist != null ? PlayContexts.ForPlaylist(playlist.Id) : PlayContexts.Library;
        App.Services.GetRequiredService<PlayerViewModel>().Play(track, list?.OfType<Track>().ToList(), context);
    }

    private static Control Art(double size, double radius, double noteSize)
    {
        var img = new Image { Stretch = Stretch.UniformToFill };
        img.Bind(Image.SourceProperty, new Binding(nameof(Track.AlbumArt)) { Converter = AlbumArtConverter.Instance });

        var playIcon = new SvgIcon { Source = "avares://Musify/resources/svg/xoeris_play.svg", Width = size * 0.4, Height = size * 0.4, Foreground = B("#F0F0F5") };
        var playOverlay = new Border { Classes = { "playOverlay" }, Background = B("#60000000"), Child = playIcon, Cursor = new Cursor(StandardCursorType.Hand) };
        
        playOverlay.Tapped += (sender, e) => 
        {
            e.Handled = true; // Prevent bubble up
            if (playOverlay.DataContext is Track t) Play(playOverlay, t);
        };

        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(radius), ClipToBounds = true, Background = B("#16161E"),
            Child = new Grid
            {
                Children =
                {
                    new SvgIcon { Source = "avares://Musify/resources/svg/xoeris_music_note.svg", Width = noteSize, Height = noteSize, Foreground = B("#4A4A5A") },
                    img,
                    playOverlay
                },
            },
        };
    }

    private static Control? MenuIcon(string svg) =>
        new SvgIcon { Source = svg, Width = 16, Height = 16 };

    /// <summary>Right-click on any track row or card opens a Spotify-style context menu
    /// (Add to playlist &gt;, Remove, Liked, queue, artist/album, credits, Share &gt;).</summary>
    private static void AttachContextMenu(Border element)
    {
        element.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(element).Properties.IsRightButtonPressed) return;
            if (element.DataContext is not Track t) return;
            e.Handled = true;
            _ = ShowTrackMenuAsync(element, t);
        };
    }

    private static async Task ShowTrackMenuAsync(Control anchor, Track track)
    {
        const string Svg = "avares://Musify/resources/svg/";
        var playlistsVm = App.Services.GetRequiredService<PlaylistsViewModel>();
        var library = App.Services.GetRequiredService<LibraryService>();
        var player = App.Services.GetRequiredService<PlayerViewModel>();
        await playlistsVm.LoadAsync();

        var inPlaylist = anchor.FindAncestorOfType<PlaylistsPage>() is not null
            ? playlistsVm.SelectedPlaylist : null;
        bool inOpen = inPlaylist?.Tracks.Any(t => t.Id == track.Id) == true;

        var menu = new ContextMenu { MinWidth = 270 };

        // ── Add to playlist > ──
        var addToPlaylist = new MenuItem { Header = "Add to playlist", Icon = MenuIcon(Svg + "xoeris_playlist.svg") };
        if (playlistsVm.Playlists.Count == 0)
        {
            addToPlaylist.Items.Add(new MenuItem { Header = "No playlists yet", IsEnabled = false });
        }
        else
        {
            foreach (var p in playlistsVm.Playlists)
            {
                bool already = p.Tracks.Any(t => t.Id == track.Id);
                var pl = p;
                var item = new MenuItem { Header = already ? $"{p.Name}  ✓" : p.Name, IsEnabled = !already };
                item.Click += async (_, _) =>
                {
                    bool added = await playlistsVm.AddTrackAsync(pl, track);
                    if (added)
                        XoerisToast.Show(MainWindow.Instance, $"Added '{track.Title}' to '{pl.Name}'.", "Added to playlist", XoerisKind.Success);
                    else
                        await XoerisDialog.AlertAsync(MainWindow.Instance, $"'{track.Title}' is already in '{pl.Name}'.", "Add to playlist", XoerisKind.Info);
                };
                addToPlaylist.Items.Add(item);
            }
            addToPlaylist.Items.Add(new Separator());
        }
        var newPlaylist = new MenuItem { Header = "New playlist" };
        newPlaylist.Click += async (_, _) =>
        {
            string? name = await XoerisDialog.InputAsync(MainWindow.Instance, "Name for the new playlist:", "New playlist", okText: "Create");
            if (string.IsNullOrWhiteSpace(name)) return;
            await playlistsVm.CreateWithTrackAsync(name.Trim(), track);
            XoerisToast.Show(MainWindow.Instance, $"Created '{name.Trim()}' with '{track.Title}'.", "Playlist created", XoerisKind.Success);
        };
        addToPlaylist.Items.Add(newPlaylist);
        menu.Items.Add(addToPlaylist);

        // ── Remove from this playlist (only inside its detail view) ──
        if (inOpen && inPlaylist != null)
        {
            var target = inPlaylist;
            var remove = new MenuItem { Header = "Remove from this playlist", Icon = MenuIcon(Svg + "xoeris_window_close.svg") };
            remove.Click += async (_, _) =>
            {
                bool ok = await XoerisDialog.ConfirmAsync(MainWindow.Instance,
                    $"Remove '{track.Title}' from '{target.Name}'?", "Remove from playlist", danger: true);
                if (!ok) return;
                await playlistsVm.RemoveTrackAsync(target, track);
                XoerisToast.Show(MainWindow.Instance, $"Removed from '{target.Name}'.", "Removed", XoerisKind.Info);
            };
            menu.Items.Add(remove);
        }

        // ── Save to / Remove from Liked Songs ──
        bool liked = track.IsLiked;
        var likeItem = new MenuItem
        {
            Header = liked ? "Remove from your Liked Songs" : "Save to your Liked Songs",
            Icon = MenuIcon(Svg + (liked ? "xoeris_heart_filled.svg" : "xoeris_heart.svg")),
        };
        likeItem.Click += async (_, _) =>
        {
            await library.ToggleLikeAsync(track);
            XoerisToast.Show(MainWindow.Instance,
                liked ? $"Removed '{track.Title}' from your Liked Songs." : $"Saved '{track.Title}' to your Liked Songs.",
                liked ? "Removed" : "Liked", XoerisKind.Success);
        };
        menu.Items.Add(likeItem);

        // ── Queue ──
        var addToQueue = new MenuItem { Header = "Add to queue", Icon = MenuIcon(Svg + "xoeris_queue.svg") };
        addToQueue.Click += (_, _) =>
        {
            player.Enqueue(track);
            XoerisToast.Show(MainWindow.Instance, $"Added '{track.Title}' to the queue.", "Queue", XoerisKind.Success);
        };
        menu.Items.Add(addToQueue);

        var playNext = new MenuItem { Header = "Play next", Icon = MenuIcon(Svg + "xoeris_next.svg") };
        playNext.Click += (_, _) =>
        {
            player.PlayNext(track);
            XoerisToast.Show(MainWindow.Instance, $"Playing '{track.Title}' next.", "Queue", XoerisKind.Success);
        };
        menu.Items.Add(playNext);

        // ── Go to artist / album (via Search) ──
        var goArtist = new MenuItem
        {
            Header = "Go to artist",
            Icon = MenuIcon(Svg + "xoeris_search.svg"),
            IsEnabled = !string.IsNullOrWhiteSpace(track.Artist),
        };
        goArtist.Click += (_, _) => GoToSearch(track.Artist);
        menu.Items.Add(goArtist);

        var goAlbum = new MenuItem
        {
            Header = "Go to album",
            Icon = MenuIcon(Svg + "xoeris_music_library.svg"),
            IsEnabled = !string.IsNullOrWhiteSpace(track.Album),
        };
        goAlbum.Click += (_, _) => GoToSearch(track.Album);
        menu.Items.Add(goAlbum);

        // ── View credits (Xoeris dialog with the song's metadata) ──
        var credits = new MenuItem { Header = "View credits", Icon = MenuIcon(Svg + "xoeris_music_note.svg") };
        credits.Click += async (_, _) =>
            await XoerisDialog.AlertAsync(MainWindow.Instance, CreditsText(track), $"Credits — {track.Title}", XoerisKind.Info);
        menu.Items.Add(credits);

        // ── Share > ──
        var share = new MenuItem { Header = "Share" };
        var copyPath = new MenuItem { Header = "Copy file path", IsEnabled = !string.IsNullOrWhiteSpace(track.Path) };
        copyPath.Click += async (_, _) =>
        {
            await CopyTextAsync(track.Path);
            XoerisToast.Show(MainWindow.Instance, "File path copied to the clipboard.", "Share", XoerisKind.Success);
        };
        share.Items.Add(copyPath);
        var showInFolder = new MenuItem { Header = "Show in file explorer", IsEnabled = File.Exists(track.Path) };
        showInFolder.Click += async (_, _) => await ShowInFolderAsync(track.Path);
        share.Items.Add(showInFolder);
        var copyInfo = new MenuItem { Header = "Copy title and artist" };
        copyInfo.Click += async (_, _) =>
        {
            await CopyTextAsync($"{track.Title} — {track.Artist}");
            XoerisToast.Show(MainWindow.Instance, "Title and artist copied to the clipboard.", "Share", XoerisKind.Success);
        };
        share.Items.Add(copyInfo);
        menu.Items.Add(share);

        anchor.ContextMenu = menu;
        menu.Open(anchor);
    }

    private static void GoToSearch(string query)
    {
        var searchVm = App.Services.GetRequiredService<SearchViewModel>();
        MainWindow.Instance.SetActivePage("Search");
        searchVm.SearchQuery = query;
    }

    private static string CreditsText(Track t)
    {
        var lines = new List<string>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) lines.Add($"{label}: {value}");
        }
        Add("Title", t.Title);
        Add("Artist", t.Artist);
        Add("Album", t.Album);
        Add("Genre", t.Genre);
        if (t.Year is > 0) lines.Add($"Year: {t.Year}");
        if (t.TrackNumber is > 0) lines.Add($"Track number: {t.TrackNumber}");
        Add("Composer", t.Composer);
        lines.Add($"Length: {t.FormattedDuration}");
        if (t.Bitrate is > 0) lines.Add($"Bitrate: {t.Bitrate} kbps");
        if (t.Size > 0) lines.Add($"Size: {t.Size / 1048576.0:0.0} MB");
        lines.Add($"Plays: {t.PlayCount}");
        if (t.LastPlayedAt != null) lines.Add($"Last played: {t.LastPlayedAt:g}");
        lines.Add(t.IsLiked ? "Liked: Yes" : "Liked: No");
        if (!string.IsNullOrWhiteSpace(t.Path)) lines.Add($"File: {t.Path}");
        return string.Join("\n", lines);
    }

    private static async Task CopyTextAsync(string text)
    {
        var clipboard = TopLevel.GetTopLevel(MainWindow.Instance)?.Clipboard;
        if (clipboard == null)
        {
            await XoerisDialog.AlertAsync(MainWindow.Instance, "The clipboard is not available.", "Share", XoerisKind.Warning);
            return;
        }
        await clipboard.SetTextAsync(text);
    }

    private static async Task ShowInFolderAsync(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                Process.Start("open", $"-R \"{path}\"");
            else
                Process.Start("xdg-open", $"\"{Directory.GetParent(path)?.FullName}\"");
        }
        catch (Exception ex)
        {
            await XoerisDialog.AlertAsync(MainWindow.Instance, "Could not open the file location.\n\n" + ex.Message, "Share", XoerisKind.Error);
        }
    }

    private static TextBlock Text(string path, double size, IBrush brush, bool bold = false)
    {
        var t = new TextBlock { FontSize = size, Foreground = brush, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (bold) t.FontWeight = FontWeight.SemiBold;
        t.Bind(TextBlock.TextProperty, new Binding(path));
        return t;
    }

    /// <summary>Row: art, title/artist, album, duration. Column widths match <see cref="HeaderRow"/>.</summary>
    public static readonly IDataTemplate Row = new FuncDataTemplate<Track>((_, _) =>
    {
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
        info.Children.Add(Text(nameof(Track.Title), 14, Voltrix.Shared.AccentTheme.TextBrush, bold: true));
        var artist = Text(nameof(Track.Artist), 12, Voltrix.Shared.AccentTheme.SubtextBrush);
        artist.Margin = new Thickness(0, 2, 0, 0);
        info.Children.Add(artist);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,2*,*,64") };
        var art = Art(40, 6, 16);
        Grid.SetColumn(info, 1);
        var album = Text(nameof(Track.Album), 13, Voltrix.Shared.AccentTheme.SubtextBrush);
        Grid.SetColumn(album, 2);
        var duration = Text(nameof(Track.FormattedDuration), 13, Voltrix.Shared.AccentTheme.SubtextBrush);
        duration.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(duration, 3);
        grid.Children.Add(art);
        grid.Children.Add(info);
        grid.Children.Add(album);
        grid.Children.Add(duration);

        var row = new Border { Classes = { "trackRow" }, Child = grid };
        row.DoubleTapped += (_, _) => { if (row.DataContext is Track t) Play(row, t); };
        AttachContextMenu(row);
        return row;
    }, supportsRecycling: true);

    /// <summary>Column headers matching <see cref="Row"/> (TITLE / ALBUM / TIME), in the Hub table-header style.</summary>
    public static Control HeaderRow()
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("52,2*,*,64"), Margin = new Thickness(12, 0, 12, 10) };
        void Add(string text, int col, bool right = false)
        {
            var t = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.Bold, Foreground = Voltrix.Shared.AccentTheme.MutedBrush };
            if (right) t.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(t, col);
            grid.Children.Add(t);
        }
        Add("TITLE", 1); Add("ALBUM", 2); Add("TIME", 3, right: true);
        return new Border { BorderBrush = Voltrix.Shared.AccentTheme.BorderBrush, BorderThickness = new Thickness(0, 0, 0, 1), Child = grid, Margin = new Thickness(0, 0, 0, 6) };
    }

    /// <summary>Card: square art with title and artist below.</summary>
    public static readonly IDataTemplate Card = new FuncDataTemplate<Track>((_, _) =>
    {
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Art(156, 8, 40));
        var title = Text(nameof(Track.Title), 14, Voltrix.Shared.AccentTheme.TextBrush, bold: true);
        title.Margin = new Thickness(0, 10, 0, 0);
        panel.Children.Add(title);
        var artist = Text(nameof(Track.Artist), 12, Voltrix.Shared.AccentTheme.SubtextBrush);
        artist.Margin = new Thickness(0, 2, 0, 0);
        panel.Children.Add(artist);

        var card = new Border { Classes = { "mCard" }, Width = 182, Margin = new Thickness(0, 0, 16, 16), Child = panel };
        card.Tapped += (_, _) => { if (card.DataContext is Track t) Play(card, t); };
        AttachContextMenu(card);
        return card;
    }, supportsRecycling: true);
}
