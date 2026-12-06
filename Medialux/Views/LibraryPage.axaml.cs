using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using Medialux.ViewModels;

namespace Medialux.Views;

public partial class LibraryPage : UserControl, IActivatablePage
{
    private readonly LibraryViewModel _vm;

    public LibraryPage()
    {
        InitializeComponent();
        _vm = App.Services.GetRequiredService<LibraryViewModel>();
        DataContext = _vm;
        TracksList.ItemTemplate = TrackViews.Row;
        Header.Content = TrackViews.HeaderRow();
    }

    public void OnActivated() => _ = _vm.LoadDataAsync();

    private void AllFilter_Click(object? sender, RoutedEventArgs e) => SetFilter(false);
    private void LikedFilter_Click(object? sender, RoutedEventArgs e) => SetFilter(true);

    private void SetFilter(bool liked)
    {
        AllFilter.IsChecked = !liked;
        LikedFilter.IsChecked = liked;
        _vm.LikedOnly = liked;
    }
}
