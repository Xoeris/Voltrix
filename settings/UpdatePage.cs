using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using VoltDsk;
using Voltrix.Shared;

namespace Voltrix.Settings;

internal sealed class UpdatePage : SettingsPage
{
    public override string Key => "Update";
    public override string Title => "Update";
    public override string Description => "Check and install updates across Pacman, APT, DNF, Zypper, XBPS, APK, yay, paru, Flatpak, Snap, GitHub Releases, Firmware, Rustup, npm, and more.";
    public override string Icon => "Assets/icons/xoeris_refresh.svg";

    private sealed record PackageUpdate(string SourceId, string Source, string Name, string CurrentVersion, string NewVersion);

    private sealed record SourceCheckResult(
        string Id,
        string Label,
        string Description,
        bool Installed,
        bool Ok,
        string? Error,
        List<PackageUpdate> Updates);

    private sealed record UpdateSource(
        string Id,
        string Label,
        string Description,
        string Binary,
        bool NeedsSudo,
        Func<Task<SourceCheckResult>> CheckAsync,
        Func<Action<string>, string?, Task<int>> UpgradeAsync);

    private sealed class UpdateRowUi
    {
        public required PackageUpdate Update { get; init; }
        public required VoltrixProgressBar Progress { get; init; }
        public required TextBlock StateText { get; init; }
        public required TextBlock SpeedText { get; init; }
    }

    private static readonly Color GoodColor = Color.Parse("#7EE787");
    private static readonly Color BadColor = Color.Parse("#FF7B72");
    private static readonly Color TrackBg = Color.Parse("#33FFFFFF");

    private readonly List<UpdateSource> _sources;
    private readonly Dictionary<string, TextBlock> _sourceBadges = [];
    private readonly Dictionary<string, Button> _sourceButtons = [];
    private readonly Dictionary<string, Button> _sourcePauseButtons = [];
    private readonly Dictionary<string, Button> _sourceCancelButtons = [];
    private readonly Dictionary<string, VoltrixProgressBar> _sourceBars = [];
    private readonly Dictionary<string, TextBlock> _sourceStageText = [];
    private string? _activeSourceId;
    private readonly List<PackageUpdate> _allUpdates = [];
    private readonly List<GitHubReleaseUpdater.PendingGitHubUpdate> _pendingGitHubUpdates = [];
    private readonly List<WebReleaseUpdater.PendingWebUpdate> _pendingWebUpdates = [];
    private readonly List<UpdateRowUi> _updateRows = [];
    private readonly HashSet<string> _sourcesWithUpdates = [];

    private Window? _owner;
    private TextBlock _headline = null!;
    private TextBlock _subline = null!;
    private TextBlock _status = null!;
    private Button _checkButton = null!;
    private Button _updateAllButton = null!;
    private Button _pauseButton = null!;
    private Button _cancelButton = null!;
    private StackPanel _updatesListPanel = null!;
    private bool _checkedOnce;
    private bool _busy;
    private volatile bool _updatePaused;
    private volatile bool _cancelAllRequested;
    private CancellationTokenSource? _updateCts;
    private Process? _activeChildProcess;
    private readonly object _procLock = new();

    public UpdatePage()
    {
        _sources =
        [
            new UpdateSource(
                "pacman", "Pacman", "Official Arch Linux repositories", "pacman", true,
                CheckPacmanAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "pacman", "-Syu", "--noconfirm")),

            new UpdateSource(
                "apt", "APT", "Debian / Ubuntu repositories", "apt-get", true,
                CheckAptAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "sh", "-c", "apt-get update && DEBIAN_FRONTEND=noninteractive apt-get upgrade -y")),

            new UpdateSource(
                "dnf", "DNF", "Fedora / RHEL repositories", "dnf", true,
                CheckDnfAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "dnf", "upgrade", "-y")),

            new UpdateSource(
                "zypper", "Zypper", "openSUSE repositories", "zypper", true,
                CheckZypperAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "zypper", "--non-interactive", "update")),

            new UpdateSource(
                "xbps", "XBPS", "Void Linux repositories", "xbps-install", true,
                CheckXbpsAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "xbps-install", "-Suy")),

            new UpdateSource(
                "apk", "APK", "Alpine Linux repositories", "apk", true,
                CheckApkAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "apk", "upgrade", "--update-cache")),

            new UpdateSource(
                "yay", "yay (AUR)", "Arch User Repository packages via yay", "yay", true,
                () => CheckAurHelperAsync("yay", "yay (AUR)", "Arch User Repository packages via yay"),
                (log, pw) => RunAurUpgradeStreamingAsync(log, pw, "yay", "-Sua", "--noconfirm")),

            new UpdateSource(
                "paru", "paru (AUR)", "Arch User Repository packages via paru", "paru", true,
                () => CheckAurHelperAsync("paru", "paru (AUR)", "Arch User Repository packages via paru"),
                (log, pw) => RunAurUpgradeStreamingAsync(log, pw, "paru", "-Sua", "--noconfirm")),

            new UpdateSource(
                "flatpak", "Flatpak", "Sandboxed Flatpak applications and runtimes", "flatpak", false,
                CheckFlatpakAsync,
                (log, _) => RunStreamingAsync(log, "flatpak", "update", "-y")),

            new UpdateSource(
                "snap", "Snap", "Snapcraft packages", "snap", true,
                CheckSnapAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "snap", "refresh")),

            new UpdateSource(
                "github", "GitHub Releases", "Smart-Auto release assets for installed GitHub applications", "curl", true,
                CheckGitHubAsync,
                (log, pw) => RunGitHubUpgradeAsync(log, pw)),

            new UpdateSource(
                "web", "Website Releases", "Smart-Auto version & asset checks for vendor website applications", "pacman", true,
                CheckWebReleasesAsync,
                (log, pw) => RunWebUpgradeAsync(log, pw)),

            new UpdateSource(
                "fwupd", "Firmware (fwupd)", "UEFI, BIOS, and peripheral firmware updates via LVFS", "fwupdmgr", true,
                CheckFwupdAsync,
                (log, pw) => RunElevatedStreamingAsync(log, pw, "fwupdmgr", "update", "-y")),

            new UpdateSource(
                "rustup", "Rustup", "Rust toolchains and rustup itself", "rustup", false,
                CheckRustupAsync,
                (log, _) => RunStreamingAsync(log, "rustup", "update")),

            new UpdateSource(
                "npm", "npm (Global)", "Globally installed Node.js packages", "npm", true,
                CheckNpmAsync,
                (log, pw) => RunNpmGlobalUpgradeAsync(log, pw)),

            new UpdateSource(
                "pipx", "pipx", "Isolated Python CLI applications", "pipx", false,
                CheckPipxAsync,
                (log, _) => RunStreamingAsync(log, "pipx", "upgrade-all")),

            new UpdateSource(
                "cargo", "Cargo", "Installed Rust binaries (requires cargo-update)", "cargo-install-update", false,
                CheckCargoAsync,
                (log, _) => RunStreamingAsync(log, "cargo", "install-update", "-a")),
        ];
    }

    private static VoltrixProgressBar CreateProgressBar(double barHeight = 6) => new()
    {
        Maximum = 100,
        Value = 0,
        IsSeekable = false,
        ProgressStyle = VoltrixProgressStyle.Classic,
        ShowIndicator = true,
        BarHeight = barHeight,
        ProgressColor = AccentTheme.Accent,
        IndicatorColor = AccentTheme.Accent,
        TrackColor = TrackBg,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        IsVisible = false,
    };

    public override Control Build(Window owner)
    {
        _owner = owner;
        _sourceBadges.Clear();
        _sourceButtons.Clear();
        _sourceBars.Clear();
        _sourceStageText.Clear();
        _updateRows.Clear();

        _headline = Ui.Label("Ready to check for updates", 16, Ui.Text, FontWeight.SemiBold);
        _subline = Ui.Label("Checks Pacman, APT, DNF, Zypper, XBPS, APK, yay, paru, Flatpak, Snap, GitHub Releases (Smart-Auto), Firmware, Rustup, npm, pipx, and Cargo.", 12, Ui.Muted);
        _status = Ui.Status();

        _checkButton = Ui.Action("Check for updates", CheckAllAsync, primary: true);
        _updateAllButton = Ui.Action("Update all", UpdateAllAsync);
        _updateAllButton.IsEnabled = false;
        _pauseButton = Ui.Action("Pause", () => { TogglePauseUpdate(); return Task.CompletedTask; });
        _pauseButton.IsVisible = false;
        _cancelButton = Ui.Action("Cancel", () => { CancelActiveUpdate(cancelAll: true); return Task.CompletedTask; });
        _cancelButton.IsVisible = false;

        var summaryHeader = new StackPanel { Spacing = 4 };
        summaryHeader.Children.Add(_headline);
        summaryHeader.Children.Add(_subline);

        var summaryGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 16,
        };
        Grid.SetColumn(summaryHeader, 0);
        summaryGrid.Children.Add(summaryHeader);
        var actions = Ui.Buttons(_checkButton, _updateAllButton, _pauseButton, _cancelButton);
        actions.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(actions, 1);
        summaryGrid.Children.Add(actions);

        var summaryCard = Ui.Card("System Updates", summaryGrid, _status);

        // Package sources card — installed sources first, followed by all other supported sources
        var installedRows = new List<Control>();
        var notInstalledSources = new List<UpdateSource>();
        foreach (var src in _sources)
        {
            if (!Shell.Exists(src.Binary))
            {
                notInstalledSources.Add(src);
                continue;
            }
            var badge = Ui.Label("Not checked", 12, Ui.Muted, FontWeight.Medium);
            badge.VerticalAlignment = VerticalAlignment.Center;
            var btn = Ui.Action("Update", () => UpdateSingleAsync(src));
            btn.IsEnabled = false;
            var pauseBtn = Ui.Action("Pause", () => { TogglePauseUpdate(); return Task.CompletedTask; });
            pauseBtn.IsVisible = false;
            var cancelBtn = Ui.Action("Cancel", () => { CancelActiveUpdate(cancelAll: false); return Task.CompletedTask; });
            cancelBtn.IsVisible = false;
            var bar = CreateProgressBar(barHeight: 6);
            var stage = Ui.Label("", 11.5, Ui.Muted);
            stage.IsVisible = false;

            _sourceBadges[src.Id] = badge;
            _sourceButtons[src.Id] = btn;
            _sourcePauseButtons[src.Id] = pauseBtn;
            _sourceCancelButtons[src.Id] = cancelBtn;
            _sourceBars[src.Id] = bar;
            _sourceStageText[src.Id] = stage;

            var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            trailing.Children.Add(badge);
            trailing.Children.Add(btn);
            trailing.Children.Add(pauseBtn);
            trailing.Children.Add(cancelBtn);

            var block = new StackPanel { Spacing = 6 };
            block.Children.Add(Ui.Row(src.Label, src.Description, trailing));
            block.Children.Add(bar);
            block.Children.Add(stage);
            installedRows.Add(block);
        }

        foreach (var src in notInstalledSources)
        {
            var badge = Ui.Label("Not installed", 12, Ui.Muted, FontWeight.Medium);
            badge.VerticalAlignment = VerticalAlignment.Center;
            var btn = Ui.Action("Update", () => Task.CompletedTask);
            btn.IsEnabled = false;
            var trailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            trailing.Children.Add(badge);
            trailing.Children.Add(btn);
            var row = Ui.Row(src.Label, src.Description, trailing);
            row.Opacity = 0.65;
            installedRows.Add(row);
        }

        // Quick-add custom GitHub repository or vendor website URL for Smart-Auto release tracking
        var repoBox = new TextBox
        {
            PlaceholderText = "owner/repo or https://vendor.example/download",
            Width = 320,
        };
        var addRepoBtn = Ui.Action("Track source", async () =>
        {
            var raw = repoBox.Text?.Trim() ?? "";
            var normGh = GitHubReleaseUpdater.NormalizeRepoSpec(raw);
            if (normGh is not null)
            {
                GitHubReleaseUpdater.AddCustomRepo(normGh);
                repoBox.Text = "";
                _status.Text = $"Added github.com/{normGh} to GitHub Releases.";
                if (!_busy) await CheckAllAsync();
                return;
            }
            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https"))
            {
                WebReleaseUpdater.AddCustomWebsite(uri.AbsoluteUri);
                repoBox.Text = "";
                _status.Text = $"Added {uri.Host} to Website Releases.";
                if (!_busy) await CheckAllAsync();
                return;
            }
            _status.Text = "Enter a valid GitHub repo (owner/repo) or https:// website URL.";
        });
        var addRepoTrailing = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        addRepoTrailing.Children.Add(repoBox);
        addRepoTrailing.Children.Add(addRepoBtn);
        installedRows.Add(Ui.Row("Add Custom Source", "Track additional GitHub repositories or vendor download websites", addRepoTrailing));

        var sourcesCard = Ui.Card("Package Sources", installedRows.ToArray());

        // Available updates list card — each package update gets its own XIME/VoltrixProgressBar
        _updatesListPanel = new StackPanel { Spacing = 8 };
        _updatesListPanel.Children.Add(Ui.Label("Click \"Check for updates\" to scan all sources.", 12.5, Ui.Muted));
        var updatesScroll = new ScrollViewer
        {
            MaxHeight = 360,
            Content = _updatesListPanel,
        };
        var updatesCard = Ui.Card("Available Updates", updatesScroll);

        return Ui.Page(summaryCard, sourcesCard, updatesCard);
    }

    public override async Task OnShownAsync()
    {
        if (_checkedOnce || _busy) return;
        _checkedOnce = true;
        await CheckAllAsync();
    }

    private async Task CheckAllAsync()
    {
        if (_busy) return;
        _busy = true;
        SetControlsEnabled(false);
        _allUpdates.Clear();
        _sourcesWithUpdates.Clear();

        _headline.Text = "Checking for updates…";
        _headline.Foreground = Ui.Text;
        _subline.Text = "Scanning all detected package managers in parallel.";
        _status.Text = "";
        _updatesListPanel.Children.Clear();
        _updatesListPanel.Children.Add(Ui.Label("Checking sources…", 12.5, Ui.Muted));

        var activeSources = _sources.Where(s => Shell.Exists(s.Binary)).ToList();
        foreach (var src in activeSources)
        {
            if (_sourceBadges.TryGetValue(src.Id, out var badge))
            {
                badge.Text = "Checking…";
                badge.Foreground = Ui.Muted;
            }
            if (_sourceBars.TryGetValue(src.Id, out var bar))
            {
                bar.IsVisible = false;
                bar.Value = 0;
            }
            if (_sourceStageText.TryGetValue(src.Id, out var st))
                st.IsVisible = false;
        }

        try
        {
            var tasks = activeSources.Select(async src =>
            {
                var result = await src.CheckAsync();
                Dispatcher.UIThread.Post(() => ApplySourceResult(result));
                return result;
            }).ToArray();

            var results = await Task.WhenAll(tasks);

            _allUpdates.Clear();
            _sourcesWithUpdates.Clear();
            foreach (var r in results)
            {
                if (r.Updates.Count > 0)
                {
                    _allUpdates.AddRange(r.Updates);
                    _sourcesWithUpdates.Add(r.Id);
                }
            }

            RenderUpdatesList();
            var checkedAt = DateTime.Now.ToString("HH:mm:ss");
            if (_allUpdates.Count == 0)
            {
                _headline.Text = "System is up to date";
                _headline.Foreground = Ui.Good;
                _subline.Text = $"Checked {activeSources.Count} sources at {checkedAt}. No pending updates.";
                Ui.Report(_status, true, "All detected package managers are up to date.");
            }
            else
            {
                var noun = _allUpdates.Count == 1 ? "update" : "updates";
                var srcNoun = _sourcesWithUpdates.Count == 1 ? "source" : "sources";
                _headline.Text = $"{_allUpdates.Count} {noun} available";
                _headline.Foreground = Ui.Accent;
                _subline.Text = $"Found across {_sourcesWithUpdates.Count} {srcNoun} (checked at {checkedAt}).";
                Ui.Report(_status, true, $"Ready to install {_allUpdates.Count} {noun}.");
            }
        }
        finally
        {
            _busy = false;
            SetControlsEnabled(true);
        }
    }

    private void ApplySourceResult(SourceCheckResult r)
    {
        if (!_sourceBadges.TryGetValue(r.Id, out var badge)) return;
        if (!r.Ok)
        {
            badge.Text = string.IsNullOrWhiteSpace(r.Error) ? "Check failed" : r.Error;
            badge.Foreground = Ui.Bad;
        }
        else if (r.Updates.Count == 0)
        {
            badge.Text = "Up to date";
            badge.Foreground = Ui.Good;
        }
        else
        {
            badge.Text = r.Updates.Count == 1 ? "1 update" : $"{r.Updates.Count} updates";
            badge.Foreground = Ui.Accent;
        }
    }

    private void RenderUpdatesList()
    {
        _updatesListPanel.Children.Clear();
        _updateRows.Clear();
        if (_allUpdates.Count == 0)
        {
            _updatesListPanel.Children.Add(Ui.Label("Everything is up to date.", 12.5, Ui.Good));
            return;
        }

        foreach (var upd in _allUpdates)
        {
            var header = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("110,*,Auto,Auto"),
                ColumnSpacing = 12,
            };
            var sourceTag = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#22FFFFFF")),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Child = Ui.Line(upd.Source, 11, Ui.Accent, FontWeight.SemiBold),
            };
            var pkgName = Ui.Line(upd.Name, 12.5, Ui.Text, FontWeight.Medium);
            pkgName.VerticalAlignment = VerticalAlignment.Center;
            var verText = string.IsNullOrEmpty(upd.CurrentVersion)
                ? upd.NewVersion
                : $"{upd.CurrentVersion} → {upd.NewVersion}";
            var versions = Ui.Line(verText, 11.5, Ui.Muted);
            versions.VerticalAlignment = VerticalAlignment.Center;
            var stateText = Ui.Line("", 11.5, Ui.Muted, FontWeight.Medium);
            stateText.VerticalAlignment = VerticalAlignment.Center;
            stateText.IsVisible = false;

            Grid.SetColumn(sourceTag, 0);
            Grid.SetColumn(pkgName, 1);
            Grid.SetColumn(versions, 2);
            Grid.SetColumn(stateText, 3);
            header.Children.Add(sourceTag);
            header.Children.Add(pkgName);
            header.Children.Add(versions);
            header.Children.Add(stateText);

            var bar = CreateProgressBar(barHeight: 5);
            var speedText = Ui.Label("", 11, Ui.Muted);
            speedText.IsVisible = false;

            var container = new StackPanel { Spacing = 4, Margin = new Thickness(0, 2) };
            container.Children.Add(header);
            container.Children.Add(bar);
            container.Children.Add(speedText);

            _updatesListPanel.Children.Add(container);
            _updateRows.Add(new UpdateRowUi { Update = upd, Progress = bar, StateText = stateText, SpeedText = speedText });
        }
    }

    private void SetControlsEnabled(bool enabled)
    {
        _checkButton.IsEnabled = enabled;
        _updateAllButton.IsEnabled = enabled && _allUpdates.Count > 0;
        foreach (var (id, btn) in _sourceButtons)
            btn.IsEnabled = enabled && _sourcesWithUpdates.Contains(id);
    }

    private void SetSourceProgress(string sourceId, double percent, string stage, Color? color = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var barColor = color ?? AccentTheme.Accent;
            if (_sourceBars.TryGetValue(sourceId, out var bar))
            {
                bar.IsVisible = true;
                bar.ProgressColor = barColor;
                bar.IndicatorColor = barColor;
                bar.Value = Math.Clamp(percent, 0, 100);
            }
            if (_sourceStageText.TryGetValue(sourceId, out var st))
            {
                st.IsVisible = !string.IsNullOrWhiteSpace(stage);
                st.Text = stage;
                st.Foreground = color == GoodColor ? Ui.Good : color == BadColor ? Ui.Bad : Ui.Muted;
            }
            if (_sourceBadges.TryGetValue(sourceId, out var badge))
            {
                badge.Text = color == GoodColor ? "Updated" : color == BadColor ? "Failed" : $"{Math.Clamp((int)Math.Round(percent), 0, 100)}%";
                badge.Foreground = color == GoodColor ? Ui.Good : color == BadColor ? Ui.Bad : Ui.Accent;
            }
        });
    }

    private void SetPackageProgress(string sourceId, string? activePackage, double percent, string state, Color? color = null, string? speed = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var barColor = color ?? AccentTheme.Accent;
            foreach (var row in _updateRows)
            {
                if (row.Update.SourceId != sourceId) continue;
                bool targeted = activePackage is null
                    || row.Update.Name.Equals(activePackage, StringComparison.OrdinalIgnoreCase)
                    || row.Update.Name.Contains(activePackage, StringComparison.OrdinalIgnoreCase);
                if (!targeted) continue;

                row.Progress.IsVisible = true;
                row.Progress.ProgressColor = barColor;
                row.Progress.IndicatorColor = barColor;
                row.Progress.Value = Math.Clamp(percent, 0, 100);
                row.StateText.IsVisible = !string.IsNullOrWhiteSpace(state);
                row.StateText.Text = state;
                row.StateText.Foreground = color == GoodColor ? Ui.Good : color == BadColor ? Ui.Bad : Ui.Accent;

                if (color == GoodColor || color == BadColor)
                {
                    row.SpeedText.IsVisible = false;
                    row.SpeedText.Text = "";
                }
                else if (!string.IsNullOrWhiteSpace(speed))
                {
                    row.SpeedText.IsVisible = true;
                    row.SpeedText.Text = speed;
                }
            }
        });
    }

    private void TogglePauseUpdate()
    {
        if (!_busy) return;
        _updatePaused = !_updatePaused;
        var label = _updatePaused ? "Resume" : "Pause";
        _pauseButton.Content = label;
        if (_activeSourceId is { } activeId && _sourcePauseButtons.TryGetValue(activeId, out var srcPause))
            srcPause.Content = label;
        _status.Text = _updatePaused ? "Update paused." : "Resuming update…";
        Process? proc;
        lock (_procLock) proc = _activeChildProcess;
        if (proc is not null && !proc.HasExited)
        {
            try
            {
                var sig = _updatePaused ? "-STOP" : "-CONT";
                Process.Start(new ProcessStartInfo("kill", $"{sig} {proc.Id}") { UseShellExecute = false, CreateNoWindow = true });
            }
            catch { }
        }
    }

    private void CancelActiveUpdate(bool cancelAll = false)
    {
        if (!_busy) return;
        _updatePaused = false;
        if (cancelAll) _cancelAllRequested = true;
        _status.Text = cancelAll ? "Cancelling all updates…" : "Cancelling update…";
        try { _updateCts?.Cancel(); } catch { }
        Process? proc;
        lock (_procLock) proc = _activeChildProcess;
        if (proc is not null && !proc.HasExited)
        {
            try
            {
                Process.Start(new ProcessStartInfo("kill", $"-CONT {proc.Id}") { UseShellExecute = false, CreateNoWindow = true });
                proc.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }

    private async Task<int> RunSourceUpgradeWithProgressAsync(UpdateSource src, string? sudoPassword)
    {
        double currentPct = 2;
        int lineCount = 0;
        var sourcePkgNames = _updateRows
            .Where(r => r.Update.SourceId == src.Id)
            .Select(r => r.Update.Name)
            .ToList();

        _activeSourceId = src.Id;
        _updatePaused = false;
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        Dispatcher.UIThread.Post(() =>
        {
            _pauseButton.Content = "Pause";
            _pauseButton.IsVisible = true;
            _cancelButton.IsVisible = true;
            if (_sourcePauseButtons.TryGetValue(src.Id, out var sp))
            {
                sp.Content = "Pause";
                sp.IsVisible = true;
            }
            if (_sourceCancelButtons.TryGetValue(src.Id, out var sc))
                sc.IsVisible = true;
        });

        SetSourceProgress(src.Id, currentPct, $"Starting {src.Label} update…");
        SetPackageProgress(src.Id, null, 2, "Queued");

        void OnLine(string raw)
        {
            var line = raw.Trim();
            if (line.Length == 0) return;
            lineCount++;

            // 1. Parse explicit percentage (e.g. "4%" or "64%") — use exact download % directly
            var pctMatch = Regex.Match(line, @"\b(\d{1,3})%");
            int parsedPct = 0;
            bool hasExplicitPct = pctMatch.Success && int.TryParse(pctMatch.Groups[1].Value, out parsedPct);
            if (hasExplicitPct)
            {
                currentPct = Math.Clamp(parsedPct, 1, 96);
            }
            else
            {
                // 2. Parse step ratio (e.g. "(3/12)")
                var stepMatch = Regex.Match(line, @"\((\d+)/(\d+)\)");
                if (stepMatch.Success
                    && int.TryParse(stepMatch.Groups[1].Value, out var step)
                    && int.TryParse(stepMatch.Groups[2].Value, out var total)
                    && total > 0)
                {
                    currentPct = Math.Max(currentPct, Math.Min(95, 15 + (step * 80.0 / total)));
                }
                else if (line.Contains("Synchronizing", StringComparison.OrdinalIgnoreCase))
                    currentPct = Math.Max(currentPct, 12);
                else if (line.Contains("Starting full system upgrade", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("Resolving dependencies", StringComparison.OrdinalIgnoreCase))
                    currentPct = Math.Max(currentPct, 22);
                else if (line.Contains("checking keys", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("checking package integrity", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("loading package files", StringComparison.OrdinalIgnoreCase))
                    currentPct = Math.Max(currentPct, 65);
                else if (line.Contains("upgrading", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("installing", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("extracting", StringComparison.OrdinalIgnoreCase)
                         || line.Contains("building", StringComparison.OrdinalIgnoreCase))
                    currentPct = Math.Max(currentPct, Math.Min(92, currentPct + 4));
                else if (line.Contains("post-transaction hooks", StringComparison.OrdinalIgnoreCase))
                    currentPct = Math.Max(currentPct, 95);
                else
                    currentPct = Math.Min(92, Math.Max(currentPct, 4 + Math.Min(75, lineCount * 1.5)));
            }

            // 4. Match individual package name & realtime download speed + ETA
            string? matchedPkg = sourcePkgNames.FirstOrDefault(
                name => line.Contains(name, StringComparison.OrdinalIgnoreCase)
                     || (name.IndexOf('(') is int pIdx && pIdx > 0 && line.Contains(name[(pIdx + 1)..].TrimEnd(')'), StringComparison.OrdinalIgnoreCase)));
            var speedMatch = Regex.Match(line, @"(\d+(?:\.\d+)?\s*(?:B|KB|KiB|MB|MiB|GB|GiB)/s(?:\s*\([^)]+\))?(?:\s*·\s*ETA\s+[^\s]+(?:\s+\d+[ms])?)?)", RegexOptions.IgnoreCase);
            string? speedLabel = speedMatch.Success ? $"↓ {speedMatch.Groups[1].Value}" : null;

            SetSourceProgress(src.Id, currentPct, line);
            if (matchedPkg is not null)
                SetPackageProgress(src.Id, matchedPkg, currentPct, speedLabel is not null ? "Downloading…" : "Updating…", speed: speedLabel);
            else
                SetPackageProgress(src.Id, null, currentPct, speedLabel is not null ? "Downloading…" : "Updating…", speed: speedLabel);
        }

        int code;
        try
        {
            code = await src.UpgradeAsync(OnLine, sudoPassword);
        }
        catch (OperationCanceledException)
        {
            code = -2;
        }
        finally
        {
            _updatePaused = false;
            _activeSourceId = null;
            Dispatcher.UIThread.Post(() =>
            {
                _pauseButton.IsVisible = false;
                _cancelButton.IsVisible = false;
                if (_sourcePauseButtons.TryGetValue(src.Id, out var sp)) sp.IsVisible = false;
                if (_sourceCancelButtons.TryGetValue(src.Id, out var sc)) sc.IsVisible = false;
            });
        }

        if (code == 0)
        {
            SetSourceProgress(src.Id, 100, "Up to date", GoodColor);
            SetPackageProgress(src.Id, null, 100, "Done", GoodColor);
        }
        else if (code == -2 || _updateCts.IsCancellationRequested)
        {
            SetSourceProgress(src.Id, currentPct, "Cancelled", BadColor);
            SetPackageProgress(src.Id, null, currentPct, "Cancelled", BadColor);
        }
        else
        {
            SetSourceProgress(src.Id, currentPct, $"Failed (exit code {code})", BadColor);
            SetPackageProgress(src.Id, null, currentPct, "Failed", BadColor);
        }
        return code;
    }

    private async Task<(bool Ok, string? Password)> EnsureSudoAsync(bool needed)
    {
        if (!needed) return (true, null);
        // Passwordless sudo works immediately with zero prompts.
        var check = await Shell.RunAsync(TimeSpan.FromSeconds(5), "sudo", "-n", "true");
        if (check.Ok) return (true, null);
        if (_owner is null) return (false, null);

        var pw = await PromptSudoPasswordAsync(_owner);
        if (pw is null) return (false, null);

        var verify = await Shell.RunAsync(TimeSpan.FromSeconds(10), "sudo", [], pw + "\n", "-S", "-v");
        if (!verify.Ok)
        {
            Ui.Report(_status, false, "Authentication failed. Incorrect sudo password.");
            return (false, null);
        }
        return (true, pw);
    }

    private static async Task<string?> PromptSudoPasswordAsync(Window owner)
    {
        string? result = null;
        var box = new TextBox
        {
            PasswordChar = '•',
            Watermark = "Enter sudo password",
            MinWidth = 280,
        };
        var okBtn = new Button { Content = "Authenticate", Classes = { "action", "primary" } };
        var cancelBtn = new Button { Content = "Cancel", Classes = { "action" } };
        var body = new StackPanel
        {
            Spacing = 12,
            Margin = new Thickness(20),
            Children =
            {
                Ui.Label("Administrator privileges required", 15, Ui.Text, FontWeight.SemiBold),
                Ui.Label("Enter your password to install system updates.", 12.5, Ui.Muted),
                box,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { cancelBtn, okBtn },
                },
            },
        };
        var dlg = new Window
        {
            Title = "Authentication Required",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.Parse("#18181F")),
            Content = body,
        };
        okBtn.Click += (_, _) => { result = box.Text ?? ""; dlg.Close(); };
        cancelBtn.Click += (_, _) => { result = null; dlg.Close(); };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Enter) { result = box.Text ?? ""; dlg.Close(); e.Handled = true; }
            else if (e.Key == Avalonia.Input.Key.Escape) { result = null; dlg.Close(); e.Handled = true; }
        };
        dlg.Opened += (_, _) => box.Focus();
        await dlg.ShowDialog(owner);
        return result;
    }

    private async Task UpdateSingleAsync(UpdateSource src)
    {
        if (_busy) return;
        var (authOk, sudoPw) = await EnsureSudoAsync(src.NeedsSudo);
        if (!authOk) return;

        _busy = true;
        SetControlsEnabled(false);
        _headline.Text = $"Updating {src.Label}…";
        _headline.Foreground = Ui.Text;
        Ui.Report(_status, true, $"Updating {src.Label}…");

        try
        {
            var code = await RunSourceUpgradeWithProgressAsync(src, sudoPw);
            Ui.Report(_status, code == 0, code == 0 ? $"{src.Label} updated successfully." : $"{src.Label} exited with code {code}.");
        }
        finally
        {
            _busy = false;
            SetControlsEnabled(true);
        }
        await Task.Delay(700);
        await CheckAllAsync();
    }

    private async Task UpdateAllAsync()
    {
        if (_busy || _sourcesWithUpdates.Count == 0) return;
        var targets = _sources.Where(s => _sourcesWithUpdates.Contains(s.Id)).ToList();
        var (authOk, sudoPw) = await EnsureSudoAsync(targets.Any(s => s.NeedsSudo));
        if (!authOk) return;

        _busy = true;
        _cancelAllRequested = false;
        SetControlsEnabled(false);
        _headline.Text = "Installing all updates…";
        _headline.Foreground = Ui.Text;

        var failures = new List<string>();
        try
        {
            foreach (var src in targets)
            {
                if (_cancelAllRequested) break;
                Ui.Report(_status, true, $"Updating {src.Label}…");
                var code = await RunSourceUpgradeWithProgressAsync(src, sudoPw);
                if (_cancelAllRequested) break;
                if (code != 0 && code != -2) failures.Add($"{src.Label} (exit {code})");
            }
            if (_cancelAllRequested)
                Ui.Report(_status, false, "All updates cancelled.");
            else if (failures.Count == 0)
                Ui.Report(_status, true, "All updates installed successfully.");
            else
                Ui.Report(_status, false, "Completed with errors: " + string.Join(", ", failures));
        }
        finally
        {
            _busy = false;
            SetControlsEnabled(true);
        }
        await Task.Delay(700);
        await CheckAllAsync();
    }

    // ---------------------------------------------------------------- source checkers

    private static async Task<SourceCheckResult> CheckPacmanAsync()
    {
        CommandResult res;
        if (Shell.Exists("checkupdates"))
        {
            res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "checkupdates");
            if (res.ExitCode == 2)
                return new SourceCheckResult("pacman", "Pacman", "Official Arch Linux repositories", true, true, null, []);
        }
        else
        {
            res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "pacman", "-Qu");
            if (res.ExitCode == 1 && string.IsNullOrWhiteSpace(res.Error))
                return new SourceCheckResult("pacman", "Pacman", "Official Arch Linux repositories", true, true, null, []);
        }
        if (!res.Ok && string.IsNullOrWhiteSpace(res.Output))
            return new SourceCheckResult("pacman", "Pacman", "Official Arch Linux repositories", true, false, ShortError(res.Message), []);
        return new SourceCheckResult("pacman", "Pacman", "Official Arch Linux repositories", true, true, null, ParseArrowUpdates("pacman", "Pacman", res.Output));
    }

    private static async Task<SourceCheckResult> CheckAurHelperAsync(string cmd, string label, string desc)
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), cmd, "-Qua");
        if (res.ExitCode == 1 && string.IsNullOrWhiteSpace(res.Output))
            return new SourceCheckResult(cmd, label, desc, true, true, null, []);
        if (!res.Ok && string.IsNullOrWhiteSpace(res.Output))
            return new SourceCheckResult(cmd, label, desc, true, false, ShortError(res.Message), []);
        return new SourceCheckResult(cmd, label, desc, true, true, null, ParseArrowUpdates(cmd, label, res.Output));
    }

    private static async Task<SourceCheckResult> CheckAptAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "apt", "list", "--upgradable");
        if (res.ExitCode != 0)
            return new SourceCheckResult("apt", "APT", "Debian / Ubuntu repositories", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("Listing", StringComparison.OrdinalIgnoreCase)) continue;
            var slash = line.IndexOf('/');
            if (slash <= 0) continue;
            var name = line[..slash].Trim();
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var ver = parts.Length > 1 ? parts[1] : "";
            list.Add(new PackageUpdate("apt", "APT", name, "", ver));
        }
        return new SourceCheckResult("apt", "APT", "Debian / Ubuntu repositories", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckDnfAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "dnf", "check-update", "-q");
        if (res.ExitCode != 0 && res.ExitCode != 100)
            return new SourceCheckResult("dnf", "DNF", "Fedora / RHEL repositories", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 2 || cols[0].StartsWith("Last", StringComparison.OrdinalIgnoreCase) || cols[0].StartsWith("Obsoleting", StringComparison.OrdinalIgnoreCase))
                continue;
            list.Add(new PackageUpdate("dnf", "DNF", cols[0], "", cols[1]));
        }
        return new SourceCheckResult("dnf", "DNF", "Fedora / RHEL repositories", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckZypperAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "zypper", "--non-interactive", "list-updates");
        if (res.ExitCode != 0)
            return new SourceCheckResult("zypper", "Zypper", "openSUSE repositories", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains('|') || line.StartsWith("S ", StringComparison.Ordinal) || line.StartsWith("--", StringComparison.Ordinal)) continue;
            var cols = line.Split('|').Select(c => c.Trim()).ToArray();
            if (cols.Length >= 5 && cols[0] == "v")
                list.Add(new PackageUpdate("zypper", "Zypper", cols[2], cols[3], cols[4]));
        }
        return new SourceCheckResult("zypper", "Zypper", "openSUSE repositories", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckXbpsAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "xbps-install", "-Mun");
        if (res.ExitCode != 0)
            return new SourceCheckResult("xbps", "XBPS", "Void Linux repositories", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 2)
                list.Add(new PackageUpdate("xbps", "XBPS", cols[0], "", cols[1]));
        }
        return new SourceCheckResult("xbps", "XBPS", "Void Linux repositories", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckApkAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "apk", "version", "-l", "<");
        if (res.ExitCode != 0)
            return new SourceCheckResult("apk", "APK", "Alpine Linux repositories", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains('<')) continue;
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 3)
                list.Add(new PackageUpdate("apk", "APK", cols[0], "", cols[^1]));
        }
        return new SourceCheckResult("apk", "APK", "Alpine Linux repositories", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckFlatpakAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(45), "flatpak", "remote-ls", "--updates", "--columns=application,version,branch");
        if (!res.Ok)
            return new SourceCheckResult("flatpak", "Flatpak", "Flatpak apps & runtimes", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var raw in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = raw.Split('\t', StringSplitOptions.TrimEntries);
            if (cols.Length == 0 || string.IsNullOrWhiteSpace(cols[0])) continue;
            var ver = cols.Length > 1 && !string.IsNullOrWhiteSpace(cols[1]) ? cols[1] : (cols.Length > 2 ? cols[2] : "update");
            list.Add(new PackageUpdate("flatpak", "Flatpak", cols[0], "", ver));
        }
        return new SourceCheckResult("flatpak", "Flatpak", "Flatpak apps & runtimes", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckSnapAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "snap", "refresh", "--list");
        if (!res.Ok && res.Message.Contains("All snaps up to date", StringComparison.OrdinalIgnoreCase))
            return new SourceCheckResult("snap", "Snap", "Snapcraft packages", true, true, null, []);
        if (!res.Ok)
            return new SourceCheckResult("snap", "Snap", "Snapcraft packages", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var raw in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var cols = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 2) list.Add(new PackageUpdate("snap", "Snap", cols[0], "", cols[1]));
        }
        return new SourceCheckResult("snap", "Snap", "Snapcraft packages", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckFwupdAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "fwupdmgr", "get-updates", "--no-unreported-check");
        if (res.ExitCode == 2 || res.Message.Contains("No updates available", StringComparison.OrdinalIgnoreCase))
            return new SourceCheckResult("fwupd", "Firmware", "Firmware updates", true, true, null, []);
        if (!res.Ok && string.IsNullOrWhiteSpace(res.Output))
            return new SourceCheckResult("fwupd", "Firmware", "Firmware updates", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n'))
        {
            var m = Regex.Match(line, @"New version:\s*(\S+)");
            if (m.Success) list.Add(new PackageUpdate("fwupd", "Firmware", "Device firmware", "", m.Groups[1].Value));
        }
        return new SourceCheckResult("fwupd", "Firmware", "Firmware updates", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckRustupAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "rustup", "check");
        if (!res.Ok)
            return new SourceCheckResult("rustup", "Rustup", "Rust toolchains", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.Contains("update available", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Regex.Match(line, @"^(\S+)\s*-\s*update available\s*:\s*([^\s(]+).*?->\s*([^\s(]+)", RegexOptions.IgnoreCase);
            if (m.Success)
                list.Add(new PackageUpdate("rustup", "Rustup", m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
            else
                list.Add(new PackageUpdate("rustup", "Rustup", line.Split(' ')[0], "", "update available"));
        }
        return new SourceCheckResult("rustup", "Rustup", "Rust toolchains", true, true, null, list);
    }

    private static async Task<SourceCheckResult> CheckNpmAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "npm", "outdated", "-g", "--json");
        var json = res.Output.Trim();
        if (string.IsNullOrWhiteSpace(json) || json == "{}")
            return new SourceCheckResult("npm", "npm (Global)", "Global Node.js packages", true, true, null, []);
        try
        {
            using var doc = JsonDocument.Parse(json);
            var list = new List<PackageUpdate>();
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                    var cur = prop.Value.TryGetProperty("current", out var c) ? c.GetString() ?? "" : "";
                    var latest = prop.Value.TryGetProperty("latest", out var l) ? l.GetString() ?? "" : "";
                    if (!string.IsNullOrEmpty(latest) && cur != latest)
                        list.Add(new PackageUpdate("npm", "npm", prop.Name, cur, latest));
                }
            }
            return new SourceCheckResult("npm", "npm (Global)", "Global Node.js packages", true, true, null, list);
        }
        catch (JsonException)
        {
            return new SourceCheckResult("npm", "npm (Global)", "Global Node.js packages", true, false, ShortError(res.Message), []);
        }
    }

    private static async Task<SourceCheckResult> CheckPipxAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(25), "pipx", "list", "--short");
        if (!res.Ok)
            return new SourceCheckResult("pipx", "pipx", "Python CLI apps", true, false, ShortError(res.Message), []);
        return new SourceCheckResult("pipx", "pipx", "Python CLI apps", true, true, null, []);
    }

    private static async Task<SourceCheckResult> CheckCargoAsync()
    {
        var res = await Shell.RunAsync(TimeSpan.FromSeconds(30), "cargo", "install-update", "-l");
        if (!res.Ok)
            return new SourceCheckResult("cargo", "Cargo", "Cargo binaries", true, false, ShortError(res.Message), []);
        var list = new List<PackageUpdate>();
        foreach (var line in res.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 4 && cols[^1].Equals("Yes", StringComparison.OrdinalIgnoreCase))
                list.Add(new PackageUpdate("cargo", "Cargo", cols[0], cols[1], cols[2]));
        }
        return new SourceCheckResult("cargo", "Cargo", "Cargo binaries", true, true, null, list);
    }

    private static List<PackageUpdate> ParseArrowUpdates(string sourceId, string source, string output)
    {
        var list = new List<PackageUpdate>();
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(raw.Trim(), @"^(\S+)\s+(\S+)\s+->\s+(\S+)");
            if (m.Success)
                list.Add(new PackageUpdate(sourceId, source, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
        }
        return list;
    }

    private static string ShortError(string msg)
    {
        var first = msg.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "Check failed";
        return first.Length > 60 ? first[..57] + "…" : first;
    }

    private async Task<int> RunNpmGlobalUpgradeAsync(Action<string> onLine, string? sudoPassword)
    {
        // On Arch Linux, npm's global prefix is /usr (root-owned /usr/lib/node_modules).
        // Only elevate when the global node_modules directory is not writable by the current user.
        var prefixRes = await Shell.RunAsync(TimeSpan.FromSeconds(10), "npm", "prefix", "-g");
        var prefix = prefixRes.Output.Trim();
        var modulesDir = string.IsNullOrEmpty(prefix) ? "/usr/lib/node_modules" : Path.Combine(prefix, "lib", "node_modules");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        bool userOwned = !string.IsNullOrEmpty(home) && modulesDir.StartsWith(home, StringComparison.Ordinal);
        if (userOwned)
            return await RunStreamingAsync(onLine, "npm", "update", "-g");
        return await RunElevatedStreamingAsync(onLine, sudoPassword, "npm", "update", "-g");
    }

    private Task<int> RunElevatedStreamingAsync(Action<string> onLine, string? sudoPassword, string executable, params string[] arguments)
    {
        var args = new List<string>(arguments.Length + 2);
        if (sudoPassword is null)
            args.Add("-n");
        else
            args.Add("-S");
        args.Add(executable);
        args.AddRange(arguments);
        return RunStreamingAsync(onLine, "sudo", args.ToArray(), stdinText: sudoPassword is null ? null : sudoPassword + "\n");
    }

    private async Task<int> RunAurUpgradeStreamingAsync(Action<string> onLine, string? sudoPassword, string helper, params string[] arguments)
    {
        if (sudoPassword is null)
            return await RunStreamingAsync(onLine, helper, arguments);

        // yay/paru must run as the regular user and invoke sudo internally when installing built packages.
        // Provide a temporary 0700 SUDO_ASKPASS script so sudo never fails with "a terminal is required".
        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") is { Length: > 0 } dir ? dir : Path.GetTempPath();
        var askpassPath = Path.Combine(runtimeDir, $"voltrix-askpass-{Environment.ProcessId}-{Guid.NewGuid():N}.sh");
        try
        {
            var escaped = sudoPassword.Replace("'", "'\"'\"'");
            await File.WriteAllTextAsync(askpassPath, $"#!/bin/sh\nprintf '%s\\n' '{escaped}'\n");
            File.SetUnixFileMode(askpassPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var env = new Dictionary<string, string> { ["SUDO_ASKPASS"] = askpassPath };
            var args = arguments.Concat(["--sudoflags", "-A"]).ToArray();
            return await RunStreamingAsync(onLine, helper, args, extraEnv: env);
        }
        finally
        {
            try { File.Delete(askpassPath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<int> RunStreamingAsync(
        Action<string> onLine,
        string executable,
        string[] arguments,
        string? stdinText = null,
        Dictionary<string, string>? extraEnv = null)
    {
        try
        {
            static string ShellQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";
            // Wrap pacman/yay/paru/flatpak in a pseudo-TTY via `script` so they emit live download progress & speed (MiB/s, KiB/s, %).
            if (Shell.Exists("script"))
            {
                if (executable == "sudo" && arguments.Contains("pacman"))
                {
                    int pacIdx = Array.IndexOf(arguments, "pacman");
                    var sudoPrefix = arguments.Take(pacIdx).ToList();
                    var pacCmd = string.Join(" ", arguments.Skip(pacIdx).Select(ShellQuote));
                    // Clear stale /var/lib/pacman/db.lck if no pacman process is currently running.
                    if (Process.GetProcessesByName("pacman").Length == 0)
                        pacCmd = "rm -f /var/lib/pacman/db.lck && " + pacCmd;
                    sudoPrefix.Add("script");
                    sudoPrefix.Add("-qefc");
                    sudoPrefix.Add(pacCmd);
                    sudoPrefix.Add("/dev/null");
                    arguments = sudoPrefix.ToArray();
                }
                else if (stdinText is null && executable is "pacman" or "yay" or "paru" or "flatpak")
                {
                    var cmdStr = ShellQuote(executable) + " " + string.Join(" ", arguments.Select(ShellQuote));
                    executable = "script";
                    arguments = ["-qefc", cmdStr, "/dev/null"];
                }
            }

            var psi = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                RedirectStandardInput = stdinText is not null,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (var arg in arguments) psi.ArgumentList.Add(arg);
            if (extraEnv is not null)
            {
                foreach (var (k, v) in extraEnv) psi.Environment[k] = v;
            }
            using var proc = Process.Start(psi);
            if (proc is null) { onLine($"Could not start {executable}."); return -1; }
            lock (_procLock) _activeChildProcess = proc;
            try
            {
                if (stdinText is not null)
                {
                    await proc.StandardInput.WriteAsync(stdinText);
                    proc.StandardInput.Close();
                }

                async Task Pump(StreamReader reader)
                {
                    var buf = new char[512];
                    var sb = new System.Text.StringBuilder();
                    int n;
                    while ((n = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
                    {
                        for (int i = 0; i < n; i++)
                        {
                            char c = buf[i];
                            if (c == '\r' || c == '\n')
                            {
                                if (sb.Length > 0)
                                {
                                    var clean = Regex.Replace(sb.ToString(), @"\x1B\[[0-9;?]*[A-Za-z]", "").Trim();
                                    if (clean.Length > 0) onLine(clean);
                                    sb.Clear();
                                }
                            }
                            else
                            {
                                sb.Append(c);
                            }
                        }
                    }
                    if (sb.Length > 0)
                    {
                        var clean = Regex.Replace(sb.ToString(), @"\x1B\[[0-9;?]*[A-Za-z]", "").Trim();
                        if (clean.Length > 0) onLine(clean);
                    }
                }
                var tOut = Pump(proc.StandardOutput);
                var tErr = Pump(proc.StandardError);
                await Task.WhenAll(tOut, tErr, proc.WaitForExitAsync(_updateCts?.Token ?? CancellationToken.None));
                return proc.ExitCode;
            }
            catch (OperationCanceledException)
            {
                try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
                return -2;
            }
            finally
            {
                lock (_procLock) { if (ReferenceEquals(_activeChildProcess, proc)) _activeChildProcess = null; }
            }
        }
        catch (Exception ex)
        {
            onLine($"Error: {ex.Message}");
            return -1;
        }
    }

    private Task<int> RunStreamingAsync(Action<string> onLine, string executable, params string[] arguments) =>
        RunStreamingAsync(onLine, executable, arguments, stdinText: null, extraEnv: null);

    private async Task<SourceCheckResult> CheckGitHubAsync()
    {
        var (updates, checkedCount, err) = await GitHubReleaseUpdater.CheckUpdatesAsync();
        _pendingGitHubUpdates.Clear();
        _pendingGitHubUpdates.AddRange(updates);
        var pkgUpdates = updates
            .Select(u => new PackageUpdate("github", "GitHub Releases", $"{u.PackageName} ({u.AssetName})", u.CurrentVersion, u.NewVersion))
            .ToList();
        return new SourceCheckResult(
            "github",
            "GitHub Releases",
            checkedCount > 0 ? $"Smart-Auto checked {checkedCount} GitHub repos" : "Smart-Auto GitHub release assets",
            Installed: true,
            Ok: err is null,
            Error: err,
            Updates: pkgUpdates);
    }

    private async Task<int> RunGitHubUpgradeAsync(Action<string> onLine, string? sudoPassword)
    {
        if (_pendingGitHubUpdates.Count == 0)
        {
            var (fresh, _, err) = await GitHubReleaseUpdater.CheckUpdatesAsync();
            if (err is not null) { onLine(err); return 1; }
            _pendingGitHubUpdates.Clear();
            _pendingGitHubUpdates.AddRange(fresh);
        }
        if (_pendingGitHubUpdates.Count == 0)
        {
            onLine("All tracked GitHub Releases are already up to date.");
            return 0;
        }

        var pacmanFiles = new List<string>();
        int exitCode = 0;
        try
        {
            foreach (var upd in _pendingGitHubUpdates)
            {
                var ct = _updateCts?.Token ?? CancellationToken.None;
                ct.ThrowIfCancellationRequested();
                var downloaded = await GitHubReleaseUpdater.DownloadAssetAsync(upd, onLine, () => _updatePaused, ct);
                if (downloaded is null) { exitCode = 1; continue; }

                if (upd.AssetKind == "pacman")
                {
                    pacmanFiles.Add(downloaded);
                }
                else if (upd.AssetKind == "appimage")
                {
                    var binDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
                    Directory.CreateDirectory(binDir);
                    var target = Path.Combine(binDir, upd.PackageName + ".AppImage");
                    File.Move(downloaded, target, overwrite: true);
                    File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    onLine($"Installed AppImage to {target}");
                }
                else if (upd.AssetKind == "flatpak")
                {
                    var rc = await RunStreamingAsync(onLine, "flatpak", "install", "-y", "--or-update", downloaded);
                    if (rc != 0) exitCode = rc;
                }
            }

            if (pacmanFiles.Count > 0)
            {
                foreach (var pkgFile in pacmanFiles)
                {
                    onLine($"Installing {Path.GetFileName(pkgFile)} via pacman...");
                    // --ask 4 (ALPM_QUESTION_CONFLICT_PKG) auto-confirms replacing conflicting package variants (e.g. pkg -> pkg-git).
                    var rc = await RunElevatedStreamingAsync(onLine, sudoPassword, "pacman", "-U", "--noconfirm", "--ask", "4", pkgFile);
                    if (rc != 0) exitCode = rc;
                }
            }
        }
        catch (Exception ex)
        {
            onLine($"GitHub update error: {ex.Message}");
            return 1;
        }
        finally
        {
            foreach (var f in pacmanFiles)
                try { File.Delete(f); } catch { }
        }
        return exitCode;
    }

    private async Task<SourceCheckResult> CheckWebReleasesAsync()
    {
        var (updates, checkedCount, err) = await WebReleaseUpdater.CheckUpdatesAsync();
        _pendingWebUpdates.Clear();
        _pendingWebUpdates.AddRange(updates);
        var pkgUpdates = updates
            .Select(u => new PackageUpdate("web", "Website Releases", u.PackageName, u.CurrentVersion, u.NewVersion))
            .ToList();
        return new SourceCheckResult(
            "web",
            "Website Releases",
            checkedCount > 0 ? $"Smart-Auto checked {checkedCount} vendor sites" : "Smart-Auto vendor website releases",
            Installed: true,
            Ok: err is null,
            Error: err,
            Updates: pkgUpdates);
    }

    private async Task<int> RunWebUpgradeAsync(Action<string> onLine, string? sudoPassword)
    {
        if (_pendingWebUpdates.Count == 0)
        {
            var (fresh, _, err) = await WebReleaseUpdater.CheckUpdatesAsync();
            if (err is not null) { onLine(err); return 1; }
            _pendingWebUpdates.Clear();
            _pendingWebUpdates.AddRange(fresh);
        }
        if (_pendingWebUpdates.Count == 0)
        {
            onLine("All tracked Website Releases are already up to date.");
            return 0;
        }

        var pacmanFiles = new List<string>();
        int exitCode = 0;
        try
        {
            var webCt = _updateCts?.Token ?? CancellationToken.None;
            foreach (var upd in _pendingWebUpdates)
            {
                webCt.ThrowIfCancellationRequested();
                if (upd.AssetKind == "aur")
                {
                    var helper = Shell.Exists("yay") ? "yay" : (Shell.Exists("paru") ? "paru" : null);
                    if (helper is not null)
                    {
                        onLine($"Auto-installing {upd.PackageName} {upd.NewVersion} via {helper}...");
                        var rc = await RunAurUpgradeStreamingAsync(onLine, sudoPassword, helper, "-S", "--noconfirm", upd.PackageName);
                        if (rc != 0) exitCode = rc;
                        continue;
                    }
                }
                if (upd.AssetKind == "bmd-zip" && upd.DownloadUrl.StartsWith("bmd://", StringComparison.OrdinalIgnoreCase))
                {
                    var downloadId = upd.DownloadUrl["bmd://".Length..];
                    var directUrl = await WebReleaseUpdater.ResolveBlackmagicDirectUrlAsync(downloadId, onLine);
                    if (directUrl is null) { onLine($"Could not resolve direct download URL for {upd.PackageName}."); exitCode = 1; continue; }
                    var zipPath = await WebReleaseUpdater.DownloadDirectAssetAsync(upd with { DownloadUrl = directUrl }, onLine, () => _updatePaused, webCt);
                    if (zipPath is null) { exitCode = 1; continue; }
                    var extractDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "voltrix", "updates", $"bmd-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(extractDir);
                    bool installedOk = false;
                    try
                    {
                        onLine($"Extracting {Path.GetFileName(zipPath)}...");
                        var uz = await RunStreamingAsync(onLine, "unzip", "-o", zipPath, "-d", extractDir);
                        if (uz != 0)
                        {
                            // Archive may be corrupt from a previous interrupted transfer; remove it so next retry downloads cleanly.
                            onLine($"Archive extraction failed (exit {uz}); removing corrupted archive for clean retry.");
                            try { File.Delete(zipPath); } catch { }
                            exitCode = uz;
                            continue;
                        }
                        var runFile = Directory.GetFiles(extractDir, "*.run", SearchOption.AllDirectories).FirstOrDefault();
                        if (runFile is not null)
                        {
                            File.SetUnixFileMode(runFile, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                            onLine($"Installing {Path.GetFileName(runFile)}...");
                            var rc = await RunElevatedStreamingAsync(onLine, sudoPassword, "env", "SKIP_PACKAGE_CHECK=1", "QT_QPA_PLATFORM=offscreen", runFile, "-i", "-y");
                            if (rc == 0) installedOk = true;
                            else exitCode = rc;
                        }
                        else { onLine("No Linux .run installer found inside archive."); exitCode = 1; }
                    }
                    finally
                    {
                        if (installedOk) try { File.Delete(zipPath); } catch { }
                        try { Directory.Delete(extractDir, true); } catch { }
                    }
                    continue;
                }
                if (upd.AssetKind == "tar-opt")
                {
                    var tarPath = await WebReleaseUpdater.DownloadDirectAssetAsync(upd, onLine, () => _updatePaused, webCt);
                    if (tarPath is null) { exitCode = 1; continue; }
                    try
                    {
                        onLine($"Installing {upd.PackageName} to /opt/{upd.PackageName}...");
                        var rc = await RunElevatedStreamingAsync(onLine, sudoPassword, "sh", "-c",
                            $"mkdir -p '/opt/{upd.PackageName}' && tar -xf '{tarPath}' --strip-components=1 -C '/opt/{upd.PackageName}'");
                        if (rc != 0) exitCode = rc;
                    }
                    finally { try { File.Delete(tarPath); } catch { } }
                    continue;
                }
                if (upd.AssetKind == "web")
                {
                    onLine($"Manual vendor download required for {upd.PackageName}: {upd.DownloadUrl}");
                    continue;
                }
                var downloaded = await WebReleaseUpdater.DownloadDirectAssetAsync(upd, onLine, () => _updatePaused, webCt);
                if (downloaded is null) { exitCode = 1; continue; }

                if (upd.AssetKind == "pacman")
                {
                    pacmanFiles.Add(downloaded);
                }
                else if (upd.AssetKind == "appimage")
                {
                    var binDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin");
                    Directory.CreateDirectory(binDir);
                    var target = Path.Combine(binDir, upd.PackageName + ".AppImage");
                    File.Move(downloaded, target, overwrite: true);
                    File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    onLine($"Installed AppImage to {target}");
                }
            }

            if (pacmanFiles.Count > 0)
            {
                foreach (var pkgFile in pacmanFiles)
                {
                    onLine($"Installing {Path.GetFileName(pkgFile)} via pacman...");
                    // --ask 4 (ALPM_QUESTION_CONFLICT_PKG) auto-confirms replacing conflicting package variants (e.g. pkg -> pkg-git).
                    var rc = await RunElevatedStreamingAsync(onLine, sudoPassword, "pacman", "-U", "--noconfirm", "--ask", "4", pkgFile);
                    if (rc != 0) exitCode = rc;
                }
            }
        }
        catch (Exception ex)
        {
            onLine($"Website update error: {ex.Message}");
            return 1;
        }
        finally
        {
            foreach (var f in pacmanFiles)
                try { File.Delete(f); } catch { }
        }
        return exitCode;
    }
}
