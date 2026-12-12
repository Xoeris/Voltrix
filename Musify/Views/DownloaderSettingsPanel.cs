using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Musify.Core.Downloader;

namespace Musify.Views;

/// <summary>
/// Builds the audio-only Downloader Settings section (General, Download directory, Format, Network, Custom command)
/// inside Musify's SettingsPage in matching dark + yellow card design.
/// </summary>
public static class DownloaderSettingsPanel
{
    public static void Populate(Panel host)
    {
        host.Children.Clear();
        var s = DownloadSettings.Load();

        host.Children.Add(MakeCategoryHeader("DOWNLOADER"));

        // 1. General
        host.Children.Add(MakeExpanderCard("General", "yt-dlp version, notifications, privacy, playlist, archive, SponsorBlock", body =>
        {
            var verText = new TextBlock { Text = "Checking yt-dlp version...", Foreground = Brush("#9A9AA8"), FontSize = 12 };
            var btnUpdate = new Button { Content = "UPDATE YT-DLP" };
            btnUpdate.Classes.Add("squareButton");
            btnUpdate.Classes.Add("accent");
            btnUpdate.Click += async (_, _) =>
            {
                btnUpdate.IsEnabled = false;
                verText.Text = "Updating yt-dlp...";
                verText.Text = await DownloadSettings.UpdateYtDlpAsync();
                btnUpdate.IsEnabled = true;
            };
            _ = Task.Run(async () =>
            {
                var v = await DownloadSettings.GetYtDlpVersionAsync();
                Avalonia.Threading.Dispatcher.UIThread.Post(() => verText.Text = $"Installed version: {v}");
            });
            var verRow = new DockPanel();
            DockPanel.SetDock(btnUpdate, Dock.Right);
            verRow.Children.Add(btnUpdate);
            var verStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            verStack.Children.Add(new TextBlock { Text = "Update yt-dlp", Foreground = Brush("#F0F0F5"), FontSize = 14, FontWeight = FontWeight.Bold });
            verStack.Children.Add(verText);
            verRow.Children.Add(verStack);
            body.Children.Add(verRow);

            AddToggle(body, "Download notification", "Show notifications when downloads finish", s.DownloadNotification, v => { s.DownloadNotification = v; s.Save(); });
            AddToggle(body, "Configure before download", "Adjust options before starting each download", s.ConfigureBeforeDownload, v => { s.ConfigureBeforeDownload = v; s.Save(); });
            AddToggle(body, "Save thumbnail", "Embed and save album artwork", s.SaveThumbnail, v => { s.SaveThumbnail = v; s.Save(); });
            AddToggle(body, "Detailed output", "Print detailed yt-dlp messages while downloading", s.DetailedOutput, v => { s.DetailedOutput = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Privacy"));
            AddToggle(body, "Incognito", "Disable saving download history", s.Incognito, v => { s.Incognito = v; s.Save(); });
            AddToggle(body, "Disable preview", "No display of thumbnails during download", s.DisablePreview, v => { s.DisablePreview = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Advanced"));
            AddToggle(body, "Download playlist", "Download multiple tracks from a playlist URL", s.DownloadPlaylist, v => { s.DownloadPlaylist = v; s.Save(); });
            AddToggle(body, "Download archive", "Record downloaded IDs in an archive to avoid duplicates", s.DownloadArchive, v => { s.DownloadArchive = v; s.Save(); });
            AddToggle(body, "SponsorBlock", "Remove non-music segments via SponsorBlock API", s.SponsorBlock, v => { s.SponsorBlock = v; s.Save(); });
        }));

        // 2. Download directory
        host.Children.Add(MakeExpanderCard("Download directory", "Audio folder, subdirectories, private directory, output template, temp files", body =>
        {
            AddTextBox(body, "Audio folder", "Where downloaded audio files are stored", s.AudioFolder, v => { if (!string.IsNullOrWhiteSpace(v)) { s.AudioFolder = v.Trim(); s.Save(); } });
            AddTextBox(body, "Custom command directory", "Working directory for custom yt-dlp commands", s.CustomCommandDirectory, v => { if (!string.IsNullOrWhiteSpace(v)) { s.CustomCommandDirectory = v.Trim(); s.Save(); } });
            AddToggle(body, "Save to subdirectory", "Save files in folders named by artist/playlist", s.SaveToSubdirectory, v => { s.SaveToSubdirectory = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Privacy"));
            AddToggle(body, "Private directory", "Store downloads in a hidden (.nomedia) directory", s.PrivateDirectory, v => { s.PrivateDirectory = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Advanced"));
            AddTextBox(body, "Output template", "Specify the yt-dlp template for output file names", s.OutputTemplate, v => { if (!string.IsNullOrWhiteSpace(v)) { s.OutputTemplate = v.Trim(); s.Save(); } });
            AddToggle(body, "Restrict filenames", "Limit filenames to ASCII characters for compatibility", s.RestrictFilenames, v => { s.RestrictFilenames = v; s.Save(); });

            var tmpStatus = new TextBlock { Text = "Delete all temporary (.part, .ytdl) files", Foreground = Brush("#9A9AA8"), FontSize = 12 };
            var btnClear = new Button { Content = "CLEAR TEMP FILES" };
            btnClear.Classes.Add("squareButton");
            btnClear.Click += (_, _) =>
            {
                int n = s.ClearTemporaryFiles();
                tmpStatus.Text = $"Cleared {n} temporary file(s).";
            };
            var clearRow = new DockPanel();
            DockPanel.SetDock(btnClear, Dock.Right);
            clearRow.Children.Add(btnClear);
            var clearStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            clearStack.Children.Add(new TextBlock { Text = "Clear temporary files", Foreground = Brush("#F0F0F5"), FontSize = 14, FontWeight = FontWeight.Bold });
            clearStack.Children.Add(tmpStatus);
            clearRow.Children.Add(clearStack);
            body.Children.Add(clearRow);
        }));

        // 3. Format (audio-only)
        host.Children.Add(MakeExpanderCard("Format", "Audio format, quality, lyrics, merge audio streams, format sorting", body =>
        {
            AddCombo(body, "Convert audio format", "Target container/codec for extracted audio",
                new[] { "original", "mp3", "m4a", "flac", "opus", "wav" }, s.ConvertFormat,
                v => { s.ConvertFormat = v; s.Save(); });
            AddCombo(body, "Audio bitrate", "Target bitrate for lossy formats",
                new[] { "0 (Best)", "320K", "256K", "192K", "128K" }, s.AudioBitrate,
                v => { s.AudioBitrate = v.StartsWith("0") ? "0" : v; s.Save(); });
            AddToggle(body, "Embed lyrics", "Embed synced/plain lyrics into audio file metadata", s.EmbedLyrics, v => { s.EmbedLyrics = v; s.Save(); });
            AddToggle(body, ".lrc sidecar file", "Save synchronized .lrc lyrics next to audio files", s.SaveLrcSidecar, v => { s.SaveLrcSidecar = v; s.Save(); });
            AddToggle(body, "Merge multiple audio streams", "Allow multiple audio streams to be merged into a single file", s.MergeMultipleAudioStreams, v => { s.MergeMultipleAudioStreams = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Advanced"));
            AddToggle(body, "Format sorting", "Sort audio formats with the -S option of yt-dlp", s.FormatSortingEnabled, v => { s.FormatSortingEnabled = v; s.Save(); });
            AddTextBox(body, "Format sort expression (-S)", "e.g. abr,acodec:opus", s.FormatSorting, v => { s.FormatSorting = v.Trim(); s.Save(); });
            AddToggle(body, "Format selection", "Select the audio format before starting the download", s.FormatSelection, v => { s.FormatSelection = v; s.Save(); });
        }));

        // 4. Network
        host.Children.Add(MakeExpanderCard("Network", "Rate limit, aria2c, proxy, multi-threaded download, IPv4, cookies", body =>
        {
            AddToggle(body, "Rate limit", "Limit the maximum download speed", s.RateLimitEnabled, v => { s.RateLimitEnabled = v; s.Save(); });
            AddTextBox(body, "Max speed (KB/s)", "Applies when rate limit is enabled", s.RateLimitKbps.ToString(), v =>
            {
                if (int.TryParse(v.Trim(), out int k) && k >= 50) { s.RateLimitKbps = k; s.Save(); }
            });
            AddToggle(body, "Download using cellular / metered networks", "Allow downloading media on metered connections", s.DownloadUsingCellular, v => { s.DownloadUsingCellular = v; s.Save(); });

            body.Children.Add(MakeSubHeader("Advanced"));
            AddToggle(body, "Aria2", "Use aria2c as the external parallel downloader", s.UseAria2c, v => { s.UseAria2c = v; s.Save(); });
            AddToggle(body, "Proxy", "Use proxy for internet connections", s.ProxyEnabled, v => { s.ProxyEnabled = v; s.Save(); });
            AddTextBox(body, "Proxy URL", "e.g. http://127.0.0.1:7890 or socks5://127.0.0.1:1080", s.ProxyUrl, v => { s.ProxyUrl = v.Trim(); s.Save(); });
            AddToggle(body, "Multi-threaded download", "Download audio fragments in parallel (-N)", s.MultiThreadedDownload, v => { s.MultiThreadedDownload = v; s.Save(); });
            AddTextBox(body, "Concurrent fragments", "Number of parallel fragment downloads (1-16)", s.ConcurrentFragments.ToString(), v =>
            {
                if (int.TryParse(v.Trim(), out int n)) { s.ConcurrentFragments = Math.Clamp(n, 1, 16); s.Save(); }
            });
            AddToggle(body, "Force IPv4", "Make all connections via IPv4 (-4)", s.ForceIpv4, v => { s.ForceIpv4 = v; s.Save(); });
            AddToggle(body, "Cookies", "Use Netscape formatted cookies.txt for downloads", s.CookiesEnabled, v => { s.CookiesEnabled = v; s.Save(); });
            AddTextBox(body, "Cookies file path", "Path to Netscape cookies.txt file", s.CookiesPath, v => { s.CookiesPath = v.Trim(); s.Save(); });
        }));

        // 5. Custom command
        host.Children.Add(MakeExpanderCard("Custom command", "Run yt-dlp command with custom template", body =>
        {
            AddToggle(body, "Enable custom command template", "Append custom yt-dlp flags to audio downloads", s.CustomCommandEnabled, v => { s.CustomCommandEnabled = v; s.Save(); });
            AddTextBox(body, "Custom yt-dlp arguments", "e.g. --audio-format flac --embed-metadata", s.CustomCommandArgs, v => { s.CustomCommandArgs = v.Trim(); s.Save(); });
        }));
    }

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));

    private static TextBlock MakeCategoryHeader(string text) => new()
    {
        Text = text,
        Foreground = Brush("#5A5A68"),
        FontSize = 11,
        FontWeight = FontWeight.Bold,
        Margin = new Thickness(0, 0, 0, 10),
    };

    private static TextBlock MakeSubHeader(string text) => new()
    {
        Text = text,
        Foreground = Brush("#2F7BFF"),
        FontSize = 12,
        FontWeight = FontWeight.Bold,
        Margin = new Thickness(0, 10, 0, 2),
    };

    private static Border MakeExpanderCard(string title, string subtitle, Action<StackPanel> buildBody)
    {
        var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 14, 0, 0) };
        buildBody(body);

        var headerStack = new StackPanel();
        headerStack.Children.Add(new TextBlock { Text = title, Foreground = Brush("#F0F0F5"), FontSize = 15, FontWeight = FontWeight.Bold });
        headerStack.Children.Add(new TextBlock { Text = subtitle, Foreground = Brush("#9A9AA8"), FontSize = 12, TextWrapping = TextWrapping.Wrap });

        var exp = new Expander
        {
            Header = headerStack,
            Content = body,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };

        var card = new Border
        {
            Padding = new Thickness(18, 12),
            Margin = new Thickness(0, 0, 0, 14),
            Child = exp,
        };
        card.Classes.Add("dashCard");
        return card;
    }

    private static void AddToggle(StackPanel parent, string title, string desc, bool initial, Action<bool> onChanged)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        stack.Children.Add(new TextBlock { Text = title, Foreground = Brush("#F0F0F5"), FontSize = 14, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = desc, Foreground = Brush("#9A9AA8"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
        var sw = new ToggleSwitch { IsChecked = initial, OnContent = "", OffContent = "", VerticalAlignment = VerticalAlignment.Center };
        sw.IsCheckedChanged += (_, _) => onChanged(sw.IsChecked == true);
        Grid.SetColumn(sw, 1);
        grid.Children.Add(stack);
        grid.Children.Add(sw);
        parent.Children.Add(grid);
    }

    private static void AddTextBox(StackPanel parent, string title, string desc, string initial, Action<string> onChanged)
    {
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(new TextBlock { Text = title, Foreground = Brush("#F0F0F5"), FontSize = 13.5, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = desc, Foreground = Brush("#9A9AA8"), FontSize = 11.5 });
        var tb = new TextBox { Text = initial ?? "", Foreground = Brush("#F0F0F5"), Background = Brush("#14141C"), Padding = new Thickness(10, 7) };
        tb.LostFocus += (_, _) => onChanged(tb.Text ?? "");
        stack.Children.Add(tb);
        parent.Children.Add(stack);
    }

    private static void AddCombo(StackPanel parent, string title, string desc, string[] items, string current, Action<string> onChanged)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,180") };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        stack.Children.Add(new TextBlock { Text = title, Foreground = Brush("#F0F0F5"), FontSize = 14, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock { Text = desc, Foreground = Brush("#9A9AA8"), FontSize = 12 });
        var cb = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        int sel = 0;
        for (int i = 0; i < items.Length; i++)
        {
            cb.Items.Add(items[i]);
            if (items[i].Equals(current, StringComparison.OrdinalIgnoreCase) || (items[i].StartsWith("0") && current == "0"))
                sel = i;
        }
        cb.SelectedIndex = sel;
        cb.SelectionChanged += (_, _) =>
        {
            if (cb.SelectedItem is string val) onChanged(val);
        };
        Grid.SetColumn(cb, 1);
        grid.Children.Add(stack);
        grid.Children.Add(cb);
        parent.Children.Add(grid);
    }
}
