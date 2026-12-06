using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// Uninstall from the App Drawer and the Advanced App Drawer. The dialog first shows exactly what will be removed
/// (pacman's own dry run, which needs no privileges), then asks for the administrator password in the shell and hands it
/// to <c>sudo -S</c> on stdin only. The password is never written to disk, a command line or a log, and the field is
/// cleared as soon as it has been used. Flatpak user installs and user-local launchers need no password.
/// </summary>
public partial class MainWindow
{
    private sealed record UninstallPlan(string Detail, bool NeedsPassword, string? Blocked, Func<string, Task<(bool Ok, string Message)>> Run);

    private Grid? _uninstallLayer;
    private TextBlock? _uninstallTitle, _uninstallDetail, _uninstallStatus;
    private TextBox? _uninstallPassword;
    private Button? _uninstallConfirm, _uninstallCancel;
    private bool _uninstallDialogOpen, _uninstallBusy;
    private UninstallPlan? _uninstallPlan;

    /// <summary>Only third-party apps with a real desktop entry can be uninstalled; Voltrix's own built-in apps stay protected.</summary>
    private static bool CanUninstall(DesktopApp app)
    {
        if (string.IsNullOrWhiteSpace(app.DesktopFilePath) || !File.Exists(app.DesktopFilePath)) return false;
        var file = Path.GetFileName(app.DesktopFilePath);
        return !file.StartsWith("voltrix-", StringComparison.OrdinalIgnoreCase)
            && !file.Equals("voltide.desktop", StringComparison.OrdinalIgnoreCase);
    }

    private async void UninstallApp(DesktopApp app)
    {
        if (!CanUninstall(app) || _uninstallDialogOpen) return;
        SetAppsDrawerVisible(false);
        SetAdvancedDrawerVisible(false);
        EnsureUninstallDialog();
        _uninstallTitle!.Text = $"Uninstall {app.Name}?";
        _uninstallDetail!.Text = "Checking what will be removed…";
        _uninstallStatus!.Text = "";
        _uninstallPassword!.Text = "";
        _uninstallPassword.IsVisible = false;
        _uninstallConfirm!.IsEnabled = false;
        _uninstallBusy = false;
        _uninstallPlan = null;
        _uninstallDialogOpen = true;
        _uninstallLayer!.IsVisible = true;
        _overlayRegionSignature = "";
        PublishOverlayRegions();

        var plan = await BuildUninstallPlanAsync(app);
        if (!_uninstallDialogOpen) return;   // cancelled while the dry run was running
        _uninstallPlan = plan;
        _uninstallDetail.Text = plan.Blocked ?? plan.Detail;
        _uninstallPassword.IsVisible = plan.Blocked is null && plan.NeedsPassword;
        _uninstallConfirm.IsEnabled = plan.Blocked is null;
        Dispatcher.UIThread.Post(() => { if (_uninstallDialogOpen) (_uninstallPassword.IsVisible ? _uninstallPassword : (Control)_uninstallCancel!).Focus(); }, DispatcherPriority.Loaded);
    }

    private void EnsureUninstallDialog()
    {
        if (_uninstallLayer is not null) return;
        var accent = new SolidColorBrush(Voltrix.Shared.AccentTheme.Accent);
        _uninstallTitle = new TextBlock { FontSize = 20, FontWeight = FontWeight.SemiBold, Foreground = accent, TextWrapping = TextWrapping.Wrap };
        _uninstallDetail = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#CFCBDA")), TextWrapping = TextWrapping.Wrap };
        _uninstallPassword = new TextBox { PasswordChar = '●', Watermark = "Administrator password", IsVisible = false };
        _uninstallPassword.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _ = ConfirmUninstallAsync();
        };
        _uninstallStatus = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#FF8A8A")), TextWrapping = TextWrapping.Wrap };
        _uninstallCancel = new Button { Content = "Cancel", Padding = new Thickness(16, 7), Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#332A2B31")) };
        _uninstallCancel.Click += (_, _) => CloseUninstallDialog();
        _uninstallConfirm = new Button { Content = "Uninstall", Padding = new Thickness(16, 7), Foreground = Brushes.White, Background = new SolidColorBrush(Color.Parse("#B03A3A")), IsEnabled = false };
        _uninstallConfirm.Click += (_, _) => _ = ConfirmUninstallAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _uninstallCancel, _uninstallConfirm } };
        var card = new Border
        {
            Width = 440,
            MaxHeight = 520,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.Parse("#F01A1A20")),
            BorderBrush = accent,
            BorderThickness = new Thickness(2),
            Padding = new Thickness(24),
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    _uninstallTitle,
                    new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = _uninstallDetail },
                    _uninstallPassword,
                    _uninstallStatus,
                    buttons,
                },
            },
        };
        // The dim layer swallows clicks so nothing behind the dialog reacts while it is open.
        _uninstallLayer = new Grid { Background = new SolidColorBrush(Color.Parse("#99000000")), IsVisible = false, ZIndex = 1_000_001, Children = { card } };
        Grid.SetColumnSpan(_uninstallLayer, Math.Max(1, DesktopRoot.ColumnDefinitions.Count));
        Grid.SetRowSpan(_uninstallLayer, Math.Max(1, DesktopRoot.RowDefinitions.Count));
        DesktopRoot.Children.Add(_uninstallLayer);
    }

    private void CloseUninstallDialog()
    {
        if (_uninstallBusy) return;   // a removal is running; wait for its result
        _uninstallDialogOpen = false;
        _uninstallPlan = null;
        if (_uninstallPassword is not null) _uninstallPassword.Text = "";
        if (_uninstallLayer is not null) _uninstallLayer.IsVisible = false;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
    }

    private async Task ConfirmUninstallAsync()
    {
        if (_uninstallPlan is not { Blocked: null } plan || _uninstallBusy) return;
        var password = _uninstallPassword!.Text ?? "";
        if (plan.NeedsPassword && password.Length == 0) { _uninstallStatus!.Text = "Enter the administrator password."; return; }
        _uninstallBusy = true;
        _uninstallConfirm!.IsEnabled = false;
        _uninstallCancel!.IsEnabled = false;
        _uninstallStatus!.Foreground = new SolidColorBrush(Color.Parse("#CFCBDA"));
        _uninstallStatus.Text = "Removing…";
        (bool Ok, string Message) result;
        try { result = await plan.Run(password); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        { result = (false, error.Message); }
        finally { _uninstallPassword.Text = ""; }
        _uninstallBusy = false;
        _uninstallCancel.IsEnabled = true;
        if (result.Ok)
        {
            CloseUninstallDialog();
            LoadApps();
            if (_advancedDrawerVisible) RebuildAdvancedDrawer();
            return;
        }
        _uninstallStatus.Foreground = new SolidColorBrush(Color.Parse("#FF8A8A"));
        _uninstallStatus.Text = result.Message;
        _uninstallConfirm.IsEnabled = true;
        if (_uninstallPassword.IsVisible) _uninstallPassword.Focus();
    }

    /// <summary>Works out how the app was installed and what removing it involves, without changing anything.</summary>
    private static async Task<UninstallPlan> BuildUninstallPlanAsync(DesktopApp app)
    {
        var path = app.DesktopFilePath;
        var owner = await RunToolAsync("pacman", ["-Qoq", "--", path], null, 5000);
        var package = owner.Code == 0 ? owner.Output.Trim().Split('\n')[0].Trim() : "";
        if (package.Length > 0)
        {
            // Dry run: lists every package pacman would remove (including dependencies nothing else needs). -n cannot be combined
            // with -p, but it only decides whether .pacsave backups are kept, so the list is the same as for the real -Rns.
            var dry = await RunToolAsync("pacman", ["-Rs", "-p", "--print-format", "%n %v", "--", package], null, 15000);
            if (dry.Code != 0)
            {
                var reason = dry.Error.Trim().Split('\n').LastOrDefault(line => line.Length > 0) ?? "pacman refused to remove it.";
                return new UninstallPlan("", false, $"{package} cannot be removed: {reason}", _ => Task.FromResult((false, "")));
            }
            var targets = dry.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(line => "•  " + line).ToList();
            var detail = $"These packages will be removed:\n\n{string.Join('\n', targets)}";
            var needsPassword = await NeedsSudoPasswordAsync();
            return new UninstallPlan(detail, needsPassword, null, password => RunPrivilegedAsync(needsPassword, password, "pacman", ["-Rns", "--noconfirm", "--", package]));
        }
        if (path.Contains("/flatpak/exports/share/applications/", StringComparison.Ordinal))
        {
            var id = System.IO.Path.GetFileNameWithoutExtension(path);
            var system = path.StartsWith("/var/lib/flatpak/", StringComparison.Ordinal);
            var needsPassword = system && await NeedsSudoPasswordAsync();
            return new UninstallPlan($"The Flatpak app {id} will be removed ({(system ? "system-wide" : "for your user")}).", needsPassword, null,
                password => system
                    ? RunPrivilegedAsync(needsPassword, password, "flatpak", ["uninstall", "-y", id])
                    : RunToolAsync("flatpak", ["uninstall", "-y", "--user", id], null, 120000).ContinueWith(task => (task.Result.Code == 0, task.Result.Error.Trim())));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (path.StartsWith(System.IO.Path.Combine(home, ".local/share/applications") + "/", StringComparison.Ordinal))
        {
            var files = new List<string> { path };
            var command = ParseDesktopExecArguments(app.Exec).FirstOrDefault() ?? "";
            if (command.StartsWith(home + "/", StringComparison.Ordinal) && command.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase) && File.Exists(command))
                files.Insert(0, command);
            return new UninstallPlan("These files will be deleted:\n\n" + string.Join('\n', files.Select(file => "•  " + file)), false, null, _ =>
            {
                foreach (var file in files) File.Delete(file);
                return Task.FromResult((true, ""));
            });
        }
        return new UninstallPlan("", false, "This entry is not owned by a package, so it cannot be removed automatically.", _ => Task.FromResult((false, "")));
    }

    /// <summary>True when sudo would ask for a password. Root and NOPASSWD accounts (-k ignores any cached ticket) need none.</summary>
    private static async Task<bool> NeedsSudoPasswordAsync()
    {
        if (Environment.UserName == "root") return false;
        var probe = await RunToolAsync("sudo", ["-n", "-k", "true"], null, 5000);
        return probe.Code != 0;
    }

    /// <summary>
    /// With a password, sudo reads it from stdin (-S) and ignores cached credentials (-k), so a wrong password is always
    /// reported. Without one, -n makes sudo fail at once instead of waiting for input that will never come.
    /// </summary>
    private static async Task<(bool Ok, string Message)> RunPrivilegedAsync(bool usePassword, string password, string program, string[] arguments)
    {
        var result = Environment.UserName == "root"
            ? await RunToolAsync(program, arguments, null, 600000)
            : usePassword
                ? await RunToolAsync("sudo", ["-k", "-S", "-p", "", "--", program, .. arguments], password + "\n", 600000)
                : await RunToolAsync("sudo", ["-n", "--", program, .. arguments], null, 600000);
        if (result.Code == 0) return (true, "");
        var error = result.Error.Trim();
        if (error.Contains("incorrect password", StringComparison.OrdinalIgnoreCase) || error.Contains("no password was provided", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Sorry, try again", StringComparison.OrdinalIgnoreCase) || error.Contains("a password is required", StringComparison.OrdinalIgnoreCase))
            return (false, "Wrong password. Try again.");
        if (error.Contains("not in the sudoers", StringComparison.OrdinalIgnoreCase) || error.Contains("may not run sudo", StringComparison.OrdinalIgnoreCase))
            return (false, "This account is not allowed to use sudo.");
        return (false, error.Split('\n').LastOrDefault(line => line.Length > 0) ?? $"{program} failed (exit code {result.Code}).");
    }

    private static async Task<(int Code, string Output, string Error)> RunToolAsync(string program, IEnumerable<string> arguments, string? stdin, int timeoutMs)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
        };
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return (-1, "", $"Could not start {program}.");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (stdin is not null)
            {
                try { await process.StandardInput.WriteAsync(stdin); process.StandardInput.Close(); }
                catch (IOException) { }   // the program exited before reading its input
            }
            using var timeout = new CancellationTokenSource(timeoutMs);
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { try { process.Kill(true); } catch (InvalidOperationException) { } return (-1, "", $"{program} timed out."); }
            return (process.ExitCode, await output, await error);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, "", $"{program} is not installed."); }
    }
}
