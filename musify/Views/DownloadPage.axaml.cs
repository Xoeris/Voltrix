using XIME.Media;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using Musify.ViewModels;

namespace Musify.Views;

public partial class DownloadPage : UserControl, IActivatablePage
{
    private static readonly HttpClient ArtHttp = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly DownloadViewModel _vm;

    public DownloadPage()
    {
        InitializeComponent();
        _vm = App.Services.GetRequiredService<DownloadViewModel>();
        DataContext = _vm;
        FormatBox.ItemsSource = _vm.FormatLabels;
        QualityBox.ItemsSource = _vm.QualityLabels;
        FormatBox.SelectedIndex = _vm.SelectedFormatIndex;
        QualityBox.SelectedIndex = _vm.SelectedQualityIndex;
        Results.ItemTemplate = new FuncDataTemplate<OnlineTrackResult>((t, _) => t == null ? null : BuildResultRow(t));
        Queue.ItemTemplate = new FuncDataTemplate<DownloadJobViewModel>((j, _) => j == null ? null : BuildJobRow(j));

        ChipAll.Click += (_, _) => SelectChip(DownloadFilterTab.All);
        ChipDownloading.Click += (_, _) => SelectChip(DownloadFilterTab.Downloading);
        ChipFinished.Click += (_, _) => SelectChip(DownloadFilterTab.Finished);
        ChipFailed.Click += (_, _) => SelectChip(DownloadFilterTab.Failed);
        ChipCanceled.Click += (_, _) => SelectChip(DownloadFilterTab.Canceled);
        UpdateChipStyles();

        QueryBox.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { _ = _vm.SearchAsync(); e.Handled = true; }
        };
        QueryBox.TextChanged += (_, _) =>
        {
            var txt = QueryBox.Text?.Trim();
            if (!string.IsNullOrEmpty(txt) && SpotifyYouTubeMatcher.IsSpotifyUrl(txt))
            {
                _ = _vm.SearchAsync();
            }
        };
    }

    public void OnActivated()
    {
        _vm.RefreshEngineStatus();
        _vm.RefreshFilteredQueue();
        UpdateChipStyles();
        Dispatcher.UIThread.Post(() => QueryBox.Focus(), DispatcherPriority.Input);
    }

    private void SelectChip(DownloadFilterTab tab)
    {
        _vm.SetFilter(tab);
        UpdateChipStyles();
    }

    private void UpdateChipStyles()
    {
        SetChipActive(ChipAll, _vm.ActiveFilter == DownloadFilterTab.All);
        SetChipActive(ChipDownloading, _vm.ActiveFilter == DownloadFilterTab.Downloading);
        SetChipActive(ChipFinished, _vm.ActiveFilter == DownloadFilterTab.Finished);
        SetChipActive(ChipFailed, _vm.ActiveFilter == DownloadFilterTab.Failed);
        SetChipActive(ChipCanceled, _vm.ActiveFilter == DownloadFilterTab.Canceled);

        // Expand Tasks pane across full width on dedicated status tabs (Downloading/Finished/Failed/Canceled)
        bool fullTasks = _vm.ActiveFilter != DownloadFilterTab.All;
        Grid.SetColumn(TasksPane, fullTasks ? 0 : 2);
        Grid.SetColumnSpan(TasksPane, fullTasks ? 3 : 1);
    }

    private static void SetChipActive(Button btn, bool active)
    {
        btn.Classes.Remove("pillYellow");
        btn.Classes.Remove("pillOutline");
        btn.Classes.Add(active ? "pillYellow" : "pillOutline");
    }

    private Control BuildResultRow(OnlineTrackResult t)
    {
        var art = new Border { Width = 48, Height = 48, CornerRadius = new CornerRadius(6), ClipToBounds = true, Background = new SolidColorBrush(Color.Parse("#2E2E38")) };
        var img = new Image { Stretch = Stretch.UniformToFill };
        art.Child = img;
        _ = LoadArtAsync(img, t.ArtworkUrl);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) };
        info.Children.Add(new TextBlock { Text = t.Title, FontSize = 13.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        info.Children.Add(new TextBlock { Text = $"{t.Subtitle}  ·  {t.Provider}", FontSize = 11.5, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis });

        var dur = new TextBlock { Text = t.DurationText, FontSize = 12, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        var btn = new Button { Content = "Download", Classes = { "pillYellow" }, Padding = new Thickness(16, 6), VerticalAlignment = VerticalAlignment.Center };
        btn.Click += (_, _) => _vm.EnqueueDownload(t);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), Margin = new Thickness(0, 4) };
        grid.Children.Add(art);
        Grid.SetColumn(info, 1); grid.Children.Add(info);
        Grid.SetColumn(dur, 2); grid.Children.Add(dur);
        Grid.SetColumn(btn, 3); grid.Children.Add(btn);
        return new Border { Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(8), Child = grid, Margin = new Thickness(0, 0, 10, 2) };
    }

    private Control BuildJobRow(DownloadJobViewModel j)
    {
        var title = new TextBlock { Text = $"{j.Track.Artist} - {j.Track.Title}", FontSize = 12.5, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };

        var badge = new TextBlock { FontSize = 10.5, FontWeight = FontWeight.Bold, Margin = new Thickness(0, 0, 8, 0) };
        badge.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.StatusBadge)));
        badge.Foreground = new SolidColorBrush(Color.Parse(j.IsFailed ? "#FF3B30" : j.IsCanceled ? "#FF9800" : "#FFD600"));

        var stage = new TextBlock { FontSize = 11, Opacity = 0.72, TextTrimming = TextTrimming.CharacterEllipsis };
        stage.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.Stage)));

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 2, 0, 0) };
        statusRow.Children.Add(badge);
        statusRow.Children.Add(stage);

        var summary = new TextBlock { FontSize = 11, Opacity = 0.55 };
        summary.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.Summary)));

        var bar = new XimeProgressBar { ProgressStyle = XimeProgressStyle.Segments, BarHeight = 4, Maximum = 100, Margin = new Thickness(0, 6, 0, 0) };
        bar.Bind(XimeProgressBar.ValueProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.Progress)));
        bar.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.IsActive)));

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 0) };

        var cancel = new Button { Content = "Cancel", Classes = { "pillOutline" }, Padding = new Thickness(10, 2), Command = j.CancelCommand };
        cancel.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.IsActive)));

        var retry = new Button { Content = "Retry", Classes = { "pillYellow" }, Padding = new Thickness(12, 2) };
        retry.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.IsRetryable)));
        retry.Click += (_, _) => _vm.RetryJob(j);

        var open = new Button { Content = "Show in folder", Classes = { "pillOutline" }, Padding = new Thickness(10, 2) };
        open.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(DownloadJobViewModel.IsCompleted)));
        open.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(j.OutputPath) && Path.GetDirectoryName(j.OutputPath) is { } dir)
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(OperatingSystem.IsWindows() ? "explorer" : OperatingSystem.IsMacOS() ? "open" : "xdg-open") { ArgumentList = { dir }, UseShellExecute = false }); } catch { }
        };

        var remove = new Button { Content = "Remove", Classes = { "pillOutline" }, Padding = new Thickness(10, 2) };
        remove.Click += (_, _) => _vm.RemoveJob(j);

        actionRow.Children.Add(cancel);
        actionRow.Children.Add(retry);
        actionRow.Children.Add(open);
        actionRow.Children.Add(remove);

        var panel = new StackPanel { DataContext = j };
        panel.Children.Add(title);
        panel.Children.Add(statusRow);
        panel.Children.Add(summary);
        panel.Children.Add(bar);
        panel.Children.Add(actionRow);
        return new Border { Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8), Child = panel, Background = new SolidColorBrush(Color.Parse("#14FFFFFF")) };
    }

    private static async Task LoadArtAsync(Image target, string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        try
        {
            var bytes = await ArtHttp.GetByteArrayAsync(url);
            using var ms = new MemoryStream(bytes);
            var bmp = Bitmap.DecodeToWidth(ms, 96);
            Dispatcher.UIThread.Post(() => target.Source = bmp);
        }
        catch { }
    }
}
