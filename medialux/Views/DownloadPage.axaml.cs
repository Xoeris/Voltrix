using System.Net.Http;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Medialux.Core;
using Medialux.ViewModels;

namespace Medialux.Views;

public partial class DownloadPage : UserControl, IActivatablePage
{
    private static readonly HttpClient ArtHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly DownloadViewModel _vm;

    public DownloadPage()
    {
        InitializeComponent();
        _vm = App.Services.GetRequiredService<DownloadViewModel>();
        DataContext = _vm;

        VideoFormatBox.ItemsSource = _vm.VideoFormatLabels;
        VideoQualityBox.ItemsSource = _vm.VideoQualityLabels;
        VideoCodecBox.ItemsSource = _vm.VideoCodecLabels;
        ImageFormatBox.ItemsSource = _vm.ImageFormatLabels;

        QueryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                _vm.SearchCommand.Execute(null);
                e.Handled = true;
            }
        };

        ChipAll.Click += (_, _) => SetFilter(DownloadFilterTab.All);
        ChipDownloading.Click += (_, _) => SetFilter(DownloadFilterTab.Downloading);
        ChipFinished.Click += (_, _) => SetFilter(DownloadFilterTab.Finished);
        ChipFailed.Click += (_, _) => SetFilter(DownloadFilterTab.Failed);
        ChipCanceled.Click += (_, _) => SetFilter(DownloadFilterTab.Canceled);

        Results.ItemTemplate = new FuncDataTemplate<OnlineMediaResult>((item, _) => BuildResultRow(item), true);
        Queue.ItemTemplate = new FuncDataTemplate<MediaDownloadJobViewModel>((job, _) => BuildJobCard(job), true);

        UpdateChipStyles();
    }

    public void OnActivated() => _vm.RefreshEngineStatus();

    private void SetFilter(DownloadFilterTab tab)
    {
        _vm.SetFilterTab(tab);
        UpdateChipStyles();
    }

    private void UpdateChipStyles()
    {
        void StyleChip(Button btn, bool active)
        {
            btn.Classes.Set("pillYellow", active);
            btn.Classes.Set("pillOutline", !active);
        }
        StyleChip(ChipAll, _vm.ActiveFilter == DownloadFilterTab.All);
        StyleChip(ChipDownloading, _vm.ActiveFilter == DownloadFilterTab.Downloading);
        StyleChip(ChipFinished, _vm.ActiveFilter == DownloadFilterTab.Finished);
        StyleChip(ChipFailed, _vm.ActiveFilter == DownloadFilterTab.Failed);
        StyleChip(ChipCanceled, _vm.ActiveFilter == DownloadFilterTab.Canceled);

        if (_vm.ShowSearchPanel)
        {
            Grid.SetColumn(TasksPane, 2);
            Grid.SetColumnSpan(TasksPane, 1);
        }
        else
        {
            Grid.SetColumn(TasksPane, 0);
            Grid.SetColumnSpan(TasksPane, 3);
        }
    }

    private Control BuildResultRow(OnlineMediaResult? item)
    {
        if (item == null) return new Border();
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 12 };

        var thumb = new Image { Width = 64, Height = 44, Stretch = Stretch.UniformToFill };
        var thumbWrap = new Border
        {
            Width = 64, Height = 44, CornerRadius = new CornerRadius(8),
            ClipToBounds = true, Background = new SolidColorBrush(Color.Parse("#2B2B36")),
            Child = thumb,
        };
        if (!string.IsNullOrWhiteSpace(item.ThumbnailUrl))
            _ = LoadThumbAsync(item.ThumbnailUrl, thumb);
        Grid.SetColumn(thumbWrap, 0);

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        meta.Children.Add(new TextBlock
        {
            Text = item.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        meta.Children.Add(new TextBlock
        {
            Text = item.Subtitle, FontSize = 11.5, Opacity = 0.65,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(meta, 1);

        var dur = new TextBlock
        {
            Text = item.DurationText, FontSize = 11.5, Opacity = 0.6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(dur, 2);

        var dlBtn = new Button { Content = "Download", Padding = new Thickness(14, 6), VerticalAlignment = VerticalAlignment.Center };
        dlBtn.Classes.Add("pillYellow");
        dlBtn.Click += (_, _) => _vm.DownloadItem(item);
        Grid.SetColumn(dlBtn, 3);

        grid.Children.Add(thumbWrap);
        grid.Children.Add(meta);
        grid.Children.Add(dur);
        grid.Children.Add(dlBtn);

        return new Border
        {
            Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 0, 0, 6),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255)),
            Child = grid,
        };
    }

    private Control BuildJobCard(MediaDownloadJobViewModel? job)
    {
        if (job == null) return new Border();
        var root = new StackPanel { Spacing = 6 };

        var title = new TextBlock
        {
            Text = job.Title, FontSize = 13, FontWeight = FontWeight.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        root.Children.Add(title);

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var badge = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        badge.Bind(TextBlock.TextProperty, new Binding(nameof(MediaDownloadJobViewModel.StatusBadge)) { Source = job });
        void UpdateBadgeColor()
        {
            badge.Foreground = job.IsFailed ? new SolidColorBrush(Color.Parse("#FF6B6B"))
                : job.IsCompleted ? new SolidColorBrush(Color.Parse("#6DBE47"))
                : job.IsCanceled ? new SolidColorBrush(Color.Parse("#F5A623"))
                : new SolidColorBrush(Color.Parse("#FFC94A"));
        }
        UpdateBadgeColor();
        job.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(UpdateBadgeColor);
        statusRow.Children.Add(badge);

        var stage = new TextBlock { FontSize = 11.5, Opacity = 0.78, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        stage.Bind(TextBlock.TextProperty, new Binding(nameof(MediaDownloadJobViewModel.Stage)) { Source = job });
        statusRow.Children.Add(stage);
        root.Children.Add(statusRow);

        var bar = new XimeProgressBar { ProgressStyle = XimeProgressStyle.Segments, Maximum = 100 };
        bar.Bind(XimeProgressBar.ValueProperty, new Binding(nameof(MediaDownloadJobViewModel.Progress)) { Source = job });
        bar.Bind(IsVisibleProperty, new Binding(nameof(MediaDownloadJobViewModel.IsActive)) { Source = job });
        root.Children.Add(bar);

        var summary = new TextBlock { FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#FFC94A")) };
        summary.Bind(TextBlock.TextProperty, new Binding(nameof(MediaDownloadJobViewModel.Summary)) { Source = job });
        summary.Bind(IsVisibleProperty, new Binding(nameof(MediaDownloadJobViewModel.IsCompleted)) { Source = job });
        root.Children.Add(summary);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };

        var cancelBtn = new Button { Content = "Cancel", Padding = new Thickness(10, 3), FontSize = 11 };
        cancelBtn.Classes.Add("pillOutline");
        cancelBtn.Bind(IsVisibleProperty, new Binding(nameof(MediaDownloadJobViewModel.IsActive)) { Source = job });
        cancelBtn.Click += (_, _) => _vm.CancelJob(job);
        actions.Children.Add(cancelBtn);

        var retryBtn = new Button { Content = "Retry", Padding = new Thickness(12, 3), FontSize = 11 };
        retryBtn.Classes.Add("pillYellow");
        retryBtn.Bind(IsVisibleProperty, new Binding(nameof(MediaDownloadJobViewModel.IsRetryable)) { Source = job });
        retryBtn.Click += (_, _) => _vm.RetryJob(job);
        actions.Children.Add(retryBtn);

        var openBtn = new Button { Content = "Show in folder", Padding = new Thickness(10, 3), FontSize = 11 };
        openBtn.Classes.Add("pillOutline");
        openBtn.Bind(IsVisibleProperty, new Binding(nameof(MediaDownloadJobViewModel.IsCompleted)) { Source = job });
        openBtn.Click += (_, _) => _vm.OpenJobFolder(job);
        actions.Children.Add(openBtn);

        var removeBtn = new Button { Content = "Remove", Padding = new Thickness(10, 3), FontSize = 11 };
        removeBtn.Classes.Add("pillOutline");
        removeBtn.Click += (_, _) => _vm.RemoveJob(job);
        actions.Children.Add(removeBtn);

        root.Children.Add(actions);

        return new Border
        {
            Padding = new Thickness(12, 10),
            Margin = new Thickness(0, 0, 0, 8),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(30, 255, 255, 255)),
            Child = root,
        };
    }

    private static async Task LoadThumbAsync(string url, Image target)
    {
        try
        {
            var bytes = await ArtHttp.GetByteArrayAsync(url);
            using var ms = new MemoryStream(bytes);
            var bmp = new Bitmap(ms);
            Dispatcher.UIThread.Post(() => target.Source = bmp);
        }
        catch { }
    }
}
