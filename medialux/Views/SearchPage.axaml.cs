using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.ViewModels;

namespace Medialux.Views;

public partial class SearchPage : UserControl, IActivatablePage
{
    public SearchPage()
    {
        InitializeComponent();
        var vm = App.Services.GetRequiredService<SearchViewModel>();
        DataContext = vm;
        Results.ItemTemplate = TrackViews.Row;
        Header.Content = TrackViews.HeaderRow();
        Header.IsVisible = false;
        vm.SearchResults.CollectionChanged += (_, _) => Header.IsVisible = vm.SearchResults.Count > 0;
    }

    public void OnActivated() => Dispatcher.UIThread.Post(() => QueryBox.Focus(), DispatcherPriority.Input);
}
