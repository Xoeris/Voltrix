using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Medialux.Core.Downloader;

namespace Medialux.Views;

/// <summary>
/// Seal-style Downloader Settings panel for Medialux Desktop &amp; Voltrix
/// (General, Download directory, Format, Network, Custom command — Image &amp; Video ONLY, audio-only excluded).
/// </summary>
public sealed class DownloaderSettingsPanel : UserControl
{
    private readonly MediaDownloadSettings _s;
    private readonly StackPanel _root;
    private readonly TextBlock _ytDlpVer;

    public DownloaderSettingsPanel()
    {
        _s = MediaDownloadSettings.Load();
        _root = new StackPanel { Spacing = 14, Margin = new Thickness(0, 24, 0, 28) };

        _root.Children.Add(new TextBlock
        {
            Text = "Downloader (Video & Image)",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#F0F0F5")),
        });

        _ytDlpVer = new TextBlock { Text = "Checking version...", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#888899")) };
        _ = LoadVersionAsync();

        _root.Children.Add(BuildGeneralCard());
        _root.Children.Add(BuildDirectoryCard());
        _root.Children.Add(BuildFormatCard());
        _root.Children.Add(BuildNetworkCard());
        _root.Children.Add(BuildCustomCard());

        Content = _root;
    }

    private async Task LoadVersionAsync()
    {
        string v = await MediaDownloadSettings.GetYtDlpVersionAsync();
        Dispatcher.UIThread.Post(() => _ytDlpVer.Text = v);
    }

    private Border MakeCard(string title, string subtitle, out StackPanel body)
    {
        body = new StackPanel { Spacing = 12 };
        body.Children.Add(new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(Color.Parse("#0A84C6")) },
                new TextBlock { Text = subtitle, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#888899")) },
            }
        });
        var card = new Border { Padding = new Thickness(20), Child = body };
        card.Classes.Add("dashCard");
        return card;
    }

    private Border BuildGeneralCard()
    {
        var card = MakeCard("General", "yt-dlp version, notification, playlist", out var body);

        var updBtn = new Button { Content = "Update yt-dlp" };
        updBtn.Classes.Add("squareButton");
        updBtn.Click += async (_, _) =>
        {
            updBtn.IsEnabled = false;
            _ytDlpVer.Text = "Updating...";
            _ytDlpVer.Text = await MediaDownloadSettings.UpdateYtDlpAsync();
            updBtn.IsEnabled = true;
        };
        body.Children.Add(ActionRow("Update yt-dlp", _ytDlpVer, updBtn));
        body.Children.Add(SwitchRow("Download notification", "Notify on download progress and completion", _s.DownloadNotification, v => { _s.DownloadNotification = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Configure before download", "Open options before downloading URLs", _s.ConfigureBeforeDownload, v => { _s.ConfigureBeforeDownload = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Save thumbnail", "Save video thumbnail as image file", _s.SaveThumbnail, v => { _s.SaveThumbnail = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Detailed output", "Print verbose yt-dlp output", _s.DetailedOutput, v => { _s.DetailedOutput = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Incognito", "Disable download history persistence", _s.Incognito, v => { _s.Incognito = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Disable preview", "Hide thumbnails during downloads", _s.DisablePreview, v => { _s.DisablePreview = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Download playlist", "Download multiple videos from a playlist", _s.DownloadPlaylist, v => { _s.DownloadPlaylist = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Download archive", "Record downloaded IDs to skip duplicates", _s.DownloadArchive, v => { _s.DownloadArchive = v; _s.Save(); }));
        body.Children.Add(SwitchRow("SponsorBlock", "Remove sponsor segments from videos", _s.SponsorBlock, v => { _s.SponsorBlock = v; _s.Save(); }));
        return card;
    }

    private Border BuildDirectoryCard()
    {
        var card = MakeCard("Download directory", "Select where to store videos and images", out var body);
        body.Children.Add(TextRow("Video folder", _s.VideoFolder, v => { _s.VideoFolder = v; _s.Save(); }));
        body.Children.Add(TextRow("Image folder", _s.ImageFolder, v => { _s.ImageFolder = v; _s.Save(); }));
        body.Children.Add(TextRow("Custom command directory", _s.CustomCommandDirectory, v => { _s.CustomCommandDirectory = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Save to subdirectory", "Group downloads into creator/site subfolders", _s.SaveToSubdirectory, v => { _s.SaveToSubdirectory = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Private directory", "Hide downloaded media from external scanners", _s.PrivateDirectory, v => { _s.PrivateDirectory = v; _s.Save(); }));
        body.Children.Add(TextRow("Output template", _s.OutputTemplate, v => { _s.OutputTemplate = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Restrict filenames", "Limit filenames to ASCII characters", _s.RestrictFilenames, v => { _s.RestrictFilenames = v; _s.Save(); }));

        var clearStatus = new TextBlock { Text = "Delete .part and temporary files", FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#888899")) };
        var clearBtn = new Button { Content = "Clear temp" };
        clearBtn.Classes.Add("squareButton");
        clearBtn.Click += (_, _) => clearStatus.Text = $"Removed {_s.ClearTemporaryFiles()} temporary file(s)";
        body.Children.Add(ActionRow("Clear temporary files", clearStatus, clearBtn));
        return card;
    }

    private Border BuildFormatCard()
    {
        var card = MakeCard("Format (Video & Image)", "Video container, quality, codec, image format, subtitles", out var body);
        body.Children.Add(ComboRow("Video container", new[] { "mp4", "mkv", "webm", "original" }, _s.VideoFormat, v => { _s.VideoFormat = v; _s.Save(); }));
        body.Children.Add(ComboRow("Video quality", new[] { "best", "2160", "1440", "1080", "720", "480" }, _s.VideoQuality, v => { _s.VideoQuality = v; _s.Save(); }));
        body.Children.Add(ComboRow("Video codec", new[] { "auto", "avc1", "hevc", "vp9", "av01" }, _s.VideoCodec, v => { _s.VideoCodec = v; _s.Save(); }));
        body.Children.Add(ComboRow("Image format", new[] { "original", "jpg", "png", "webp" }, _s.ImageFormat, v => { _s.ImageFormat = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Embed thumbnail", "Embed cover thumbnail into video container", _s.EmbedThumbnail, v => { _s.EmbedThumbnail = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Embed metadata", "Write title, uploader, and date tags", _s.EmbedMetadata, v => { _s.EmbedMetadata = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Embed subtitles", "Embed available subtitles into video file", _s.EmbedSubtitles, v => { _s.EmbedSubtitles = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Save subtitle file", "Write .srt/.vtt subtitle sidecar", _s.SaveSubtitles, v => { _s.SaveSubtitles = v; _s.Save(); }));
        body.Children.Add(TextRow("Subtitle languages", _s.SubtitleLangs, v => { _s.SubtitleLangs = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Format sorting (-S)", "Use custom yt-dlp format sorting", _s.FormatSortingEnabled, v => { _s.FormatSortingEnabled = v; _s.Save(); }));
        body.Children.Add(TextRow("Sort expression", _s.FormatSorting, v => { _s.FormatSorting = v; _s.Save(); }));
        return card;
    }

    private Border BuildNetworkCard()
    {
        var card = MakeCard("Network", "Rate limit, downloader, proxy, cookies", out var body);
        body.Children.Add(SwitchRow("Rate limit", "Limit download bandwidth", _s.RateLimitEnabled, v => { _s.RateLimitEnabled = v; _s.Save(); }));
        body.Children.Add(TextRow("Max rate (KB/s)", _s.RateLimitKbps.ToString(), v => { if (int.TryParse(v, out int n)) { _s.RateLimitKbps = Math.Max(50, n); _s.Save(); } }));
        body.Children.Add(SwitchRow("aria2c", "Use aria2c external downloader when available", _s.UseAria2c, v => { _s.UseAria2c = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Multi-threaded download", "Download video fragments concurrently", _s.MultiThreadedDownload, v => { _s.MultiThreadedDownload = v; _s.Save(); }));
        body.Children.Add(TextRow("Concurrent fragments", _s.ConcurrentFragments.ToString(), v => { if (int.TryParse(v, out int n)) { _s.ConcurrentFragments = Math.Clamp(n, 1, 16); _s.Save(); } }));
        body.Children.Add(SwitchRow("Force IPv4", "Pass -4 to yt-dlp", _s.ForceIpv4, v => { _s.ForceIpv4 = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Proxy", "Route downloads through proxy URL", _s.ProxyEnabled, v => { _s.ProxyEnabled = v; _s.Save(); }));
        body.Children.Add(TextRow("Proxy URL", _s.ProxyUrl, v => { _s.ProxyUrl = v; _s.Save(); }));
        body.Children.Add(SwitchRow("Cookies", "Use Netscape cookies.txt file", _s.CookiesEnabled, v => { _s.CookiesEnabled = v; _s.Save(); }));
        body.Children.Add(TextRow("Cookies file path", _s.CookiesPath, v => { _s.CookiesPath = v; _s.Save(); }));
        return card;
    }

    private Border BuildCustomCard()
    {
        var card = MakeCard("Custom command", "Run yt-dlp with extra custom flags", out var body);
        body.Children.Add(SwitchRow("Enable custom command", "Append custom yt-dlp flags to every video download", _s.CustomCommandEnabled, v => { _s.CustomCommandEnabled = v; _s.Save(); }));
        body.Children.Add(TextRow("Custom arguments", _s.CustomCommandArgs, v => { _s.CustomCommandArgs = v; _s.Save(); }));
        return card;
    }

    private static Grid SwitchRow(string title, string desc, bool initial, Action<bool> onChanged)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold });
        sp.Children.Add(new TextBlock { Text = desc, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#888899")), TextWrapping = TextWrapping.Wrap });
        var sw = new ToggleSwitch { IsChecked = initial, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
        sw.IsCheckedChanged += (_, _) => onChanged(sw.IsChecked == true);
        Grid.SetColumn(sp, 0);
        Grid.SetColumn(sw, 1);
        g.Children.Add(sp);
        g.Children.Add(sw);
        return g;
    }

    private static Grid ActionRow(string title, TextBlock sub, Button btn)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        sp.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeight.SemiBold });
        sp.Children.Add(sub);
        Grid.SetColumn(sp, 0);
        Grid.SetColumn(btn, 1);
        g.Children.Add(sp);
        g.Children.Add(btn);
        return g;
    }

    private static Grid TextRow(string title, string initial, Action<string> onChanged)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,*") };
        var lbl = new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var tb = new TextBox { Text = initial ?? "", Height = 34 };
        tb.Classes.Add("mInput");
        tb.LostFocus += (_, _) => onChanged(tb.Text?.Trim() ?? "");
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(tb, 1);
        g.Children.Add(lbl);
        g.Children.Add(tb);
        return g;
    }

    private static Grid ComboRow(string title, string[] options, string current, Action<string> onChanged)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("220,200") };
        var lbl = new TextBlock { Text = title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        var cb = new ComboBox { ItemsSource = options, SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Equals(current, StringComparison.OrdinalIgnoreCase))), Width = 180 };
        cb.SelectionChanged += (_, _) => { if (cb.SelectedItem is string s) onChanged(s); };
        Grid.SetColumn(lbl, 0);
        Grid.SetColumn(cb, 1);
        g.Children.Add(lbl);
        g.Children.Add(cb);
        return g;
    }
}
