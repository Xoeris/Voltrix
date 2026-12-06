using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using Medialux.ViewModels;

namespace Medialux.Views;

public partial class HomePage : UserControl, IActivatablePage
{
    private readonly HomeViewModel _vm;

    public HomePage()
    {
        InitializeComponent();
        _vm = App.Services.GetRequiredService<HomeViewModel>();
        DataContext = _vm;
        foreach (var list in new[] { RecentlyPlayedList, LikedList, RecentlyAddedList }) list.ItemTemplate = TrackViews.Card;

        // Hide a section when it has nothing to show.
        _vm.RecentlyPlayed.CollectionChanged += (_, _) => RecentlyPlayedSection.IsVisible = _vm.RecentlyPlayed.Count > 0;
        _vm.Liked.CollectionChanged += (_, _) => LikedSection.IsVisible = _vm.Liked.Count > 0;
        _vm.RecentlyAdded.CollectionChanged += (_, _) => RecentlyAddedSection.IsVisible = _vm.RecentlyAdded.Count > 0;
        RecentlyPlayedSection.IsVisible = LikedSection.IsVisible = RecentlyAddedSection.IsVisible = false;
    }

    public void OnActivated() => _ = _vm.LoadDataAsync();

    private void SearchBox_PointerPressed(object? sender, PointerPressedEventArgs e) => MainWindow.Instance.SetActivePage("Search");

    private async void AddFolder_Click(object? sender, RoutedEventArgs e) => await MainWindow.Instance.PickMusicFolderAsync();
}
