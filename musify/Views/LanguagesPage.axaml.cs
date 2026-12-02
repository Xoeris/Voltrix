using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using XIME.Core.Models;

namespace Musify.Views;

public sealed record LanguageGroup(string Name, List<Track> Tracks)
{
    public string CountText => $"{Tracks.Count} TRACK{(Tracks.Count == 1 ? "" : "S")}";
}

public partial class LanguagesPage : UserControl, IActivatablePage
{
    public LanguagesPage()
    {
        InitializeComponent();
        LanguageTracks.ItemTemplate = TrackViews.Row;
        Header.Content = TrackViews.HeaderRow();
        App.Services.GetRequiredService<LibraryService>().LibraryChanged += () =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (IsVisible) OnActivated(); });
    }

    public async void OnActivated()
    {
        var tracks = await App.Services.GetRequiredService<LibraryService>().GetAllTracksAsync();
        LanguageList.ItemsSource = tracks
            .GroupBy(t => string.IsNullOrWhiteSpace(t.Language) ? "Unspecified" : t.Language.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new LanguageGroup(g.Key, g.ToList()))
            .OrderByDescending(g => g.Tracks.Count)
            .ToList();
        ShowCards();
    }

    private void LanguageCard_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: LanguageGroup group }) return;
        LanguageTracks.ItemsSource = group.Tracks;
        Title.Text = group.Name.ToUpperInvariant();
        Subtitle.Text = $"{group.Tracks.Count} tracks";
        CardsView.IsVisible = false;
        TracksView.IsVisible = true;
    }

    private void Back_Click(object? sender, RoutedEventArgs e) => ShowCards();

    private void ShowCards()
    {
        Title.Text = "LANGUAGES";
        Subtitle.Text = "Your music, grouped by the language tag of each track.";
        TracksView.IsVisible = false;
        CardsView.IsVisible = true;
    }
}
