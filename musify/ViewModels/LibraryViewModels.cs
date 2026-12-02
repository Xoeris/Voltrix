using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Musify.Core;
using XIME.Core.Models;

namespace Musify.ViewModels;

public partial class HomeViewModel : ViewModelBase
{
    private readonly LibraryService _library;

    public ObservableCollection<Track> RecentlyAdded { get; } = new();
    public ObservableCollection<Track> RecentlyPlayed { get; } = new();
    public ObservableCollection<Track> Liked { get; } = new();

    [ObservableProperty] private string _greeting = "Recently Added";
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private int _totalTracks;
    [ObservableProperty] private int _likedCount;
    [ObservableProperty] private int _playedCount;

    public HomeViewModel(LibraryService library)
    {
        _library = library;
        _library.LibraryChanged += () => Dispatcher.UIThread.Post(() => _ = LoadDataAsync());
    }

    public async Task LoadDataAsync()
    {
        var all = await _library.GetAllTracksAsync();
        var played = await _library.GetRecentlyPlayedAsync(12);
        var liked = await _library.GetLikedTracksAsync();

        Replace(RecentlyAdded, all.OrderByDescending(t => t.DateAdded).Take(24));
        Replace(RecentlyPlayed, played);
        Replace(Liked, liked.Take(24));
        IsEmpty = all.Count == 0;
        TotalTracks = all.Count;
        LikedCount = liked.Count;
        PlayedCount = played.Count;
        var hour = DateTime.Now.Hour;
        Greeting = hour < 12 ? "Good morning" : hour < 18 ? "Good afternoon" : "Good evening";
    }

    internal static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var i in items) target.Add(i);
    }
}

public partial class LibraryViewModel : ViewModelBase
{
    private readonly LibraryService _library;
    private List<Track> _all = new();

    public ObservableCollection<Track> Tracks { get; } = new();

    [ObservableProperty] private bool _likedOnly;
    [ObservableProperty] private string _summary = "0 tracks";

    public LibraryViewModel(LibraryService library)
    {
        _library = library;
        _library.LibraryChanged += () => Dispatcher.UIThread.Post(() => _ = LoadDataAsync());
    }

    public IReadOnlyList<Track> AllTracks => _all;

    public async Task LoadDataAsync()
    {
        _all = await _library.GetAllTracksAsync();
        Apply();
    }

    partial void OnLikedOnlyChanged(bool value) => Apply();

    private void Apply()
    {
        var shown = LikedOnly ? _all.Where(t => t.IsLiked).ToList() : _all;
        HomeViewModel.Replace(Tracks, shown);
        var total = TimeSpan.FromMilliseconds(shown.Sum(t => t.Duration));
        var length = total.TotalHours >= 1 ? $"{(int)total.TotalHours} h {total.Minutes} min" : $"{total.Minutes} min";
        Summary = $"{shown.Count} track{(shown.Count == 1 ? "" : "s")} · {length}";
    }
}

public partial class SearchViewModel : ViewModelBase
{
    private readonly LibraryService _library;
    private CancellationTokenSource? _debounce;

    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _status = "Search by song title, artist or album.";

    public ObservableCollection<Track> SearchResults { get; } = new();

    public SearchViewModel(LibraryService library)
    {
        _library = library;
        _library.LibraryChanged += () => Dispatcher.UIThread.Post(() => OnSearchQueryChanged(SearchQuery)); // re-read results
    }

    partial void OnSearchQueryChanged(string value)
    {
        _debounce?.Cancel();
        _debounce = new CancellationTokenSource();
        var token = _debounce.Token;
        _ = RunAsync(value, token);
    }

    private async Task RunAsync(string query, CancellationToken token)
    {
        try
        {
            await Task.Delay(250, token);
            var all = await _library.GetAllTracksAsync();
            if (token.IsCancellationRequested) return;
            var q = query.Trim();
            var results = q.Length == 0
                ? new List<Track>()
                : all.Where(t => Has(t.Title, q) || Has(t.Artist, q) || Has(t.Album, q)).ToList();
            HomeViewModel.Replace(SearchResults, results);
            Status = q.Length == 0 ? "Search by song title, artist or album." : $"{results.Count} result{(results.Count == 1 ? "" : "s")} for \"{q}\"";
        }
        catch (TaskCanceledException) { }
    }

    private static bool Has(string? field, string q) => field?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false;
}
