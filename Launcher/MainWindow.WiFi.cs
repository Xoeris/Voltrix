using System;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using Avalonia;
using Avalonia.Interactivity;

namespace VoltDsk;

public partial class MainWindow
{
    private string? _wifiLoginNetwork;
    private bool _wifiEnterprise;
    private bool _wifiOpen;
    private bool _wifiReturnToWireless;

    private void ShowWiFiLogin(string ssid, string security)
    {
        _wifiLoginNetwork = ssid;
        _wifiEnterprise = security.Contains("802.1X", StringComparison.OrdinalIgnoreCase)
            || security.Contains("EAP", StringComparison.OrdinalIgnoreCase);
        _wifiOpen = string.IsNullOrWhiteSpace(security) || security.Trim() == "--";
        WiFiLoginTitle.Text = _wifiEnterprise ? "Campus Wi-Fi" : "Wi-Fi password";
        WiFiLoginSsid.Text = ssid;
        AdvancedWiFiPanel.IsVisible = _wifiEnterprise;
        NormalWiFiPanel.IsVisible = !_wifiOpen;
        WiFiUsername.Text = "";
        WiFiPassword.Text = "";
        WiFiCaCertificate.Text = "";
        WiFiRadiusDomain.Text = "";
        WiFiLoginStatus.Text = _wifiEnterprise
            ? "Use PEAP/MSCHAPv2 credentials. Enter the CA certificate and server domain supplied by your network administrator."
            : _wifiOpen ? "This network does not require a password." : "Enter the network password.";
        WiFiLoginPanel.Margin = new Thickness(76 + SystemQuickPanel.Width + 16, 16, 0, 0);
        WiFiLoginPanel.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        WiFiLoginPanel.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        if (CustomTheme)
        {
            // The quick panel sits at the right in the other themes, so the sign-in opens on its left, level with it.
            var quick = SystemQuickPanel.Margin;
            WiFiLoginPanel.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
            WiFiLoginPanel.VerticalAlignment = SystemQuickPanel.VerticalAlignment;
            WiFiLoginPanel.Margin = new Thickness(0, quick.Top, quick.Right + SystemQuickPanel.Width + 16, quick.Bottom);
        }
        WiFiLoginPanel.Wallpaper = SystemQuickPanel.Wallpaper;
        WiFiLoginPanel.Desktop = this;
        XIME.Animation.MorphAnimator.MorphOpenFromEdge(WiFiLoginPanel, WiFiLoginEdge);
        PublishOverlayRegions();
    }

    private void WiFiLoginCancel_Click(object? sender, RoutedEventArgs e)
    {
        _wifiReturnToWireless = true;
        _quickPanelHideTimer.Stop();
        WiFiPassword.Text = "";
        XIME.Animation.MorphAnimator.MorphCloseToEdge(WiFiLoginPanel, WiFiLoginEdge, PublishOverlayRegions);
        e.Handled = true;
        PublishOverlayRegions();
    }

    private static async Task<string> RunWiFiCommandAsync(params string[] args)
    {
        var start = new ProcessStartInfo("nmcli") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start NetworkManager client.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var text = await output;
        var details = await error;
        if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(details) ? text.Trim() : details.Trim());
        return text.Trim();
    }

    /// <summary>Runs nmcli feeding <paramref name="input"/> on standard input, so secrets never appear in the process list.</summary>
    private static async Task<string> RunWiFiCommandWithInputAsync(string input, params string[] args)
    {
        var start = new ProcessStartInfo("nmcli") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start NetworkManager client.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.StandardInput.WriteAsync(input);
        process.StandardInput.Close();
        await process.WaitForExitAsync();
        var text = await output;
        var details = await error;
        if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(details) ? text.Trim() : details.Trim());
        return text.Trim();
    }

    /// <summary>
    /// Stores a secret in the connection profile. Handing it over only at activation time (passwd-file) makes
    /// NetworkManager look for a secret agent, and a Voltrix session has none ("No agents were available").
    /// A stored secret needs no agent and also lets the network reconnect on its own later.
    /// </summary>
    private static async Task StoreWiFiSecretAsync(string profileUuid, string property, string secret)
    {
        await RunWiFiCommandWithInputAsync($"set {property} {secret}\nsave\nquit\n", "connection", "edit", "uuid", profileUuid);
        var stored = await RunWiFiCommandAsync("-s", "-g", property, "connection", "show", "uuid", profileUuid);
        if (stored != secret) throw new InvalidOperationException("The password could not be saved for this network.");
    }

    /// <summary>UUIDs of every saved Wi-Fi profile for <paramref name="ssid"/> (profile names can differ from the SSID).</summary>
    private static async Task<List<string>> FindWiFiProfilesAsync(string ssid)
    {
        string list;
        try { list = await RunWiFiCommandAsync("-t", "-f", "UUID,TYPE", "connection", "show"); }
        catch (InvalidOperationException) { return []; }
        var uuids = list.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(':'))
            .Where(fields => fields.Length >= 2 && fields[1] == "802-11-wireless").Select(fields => fields[0]).ToList();
        var matches = await Task.WhenAll(uuids.Select(async uuid =>
        {
            try { return (await RunWiFiCommandAsync("-g", "802-11-wireless.ssid", "connection", "show", "uuid", uuid)).Trim() == ssid ? uuid : null; }
            catch (InvalidOperationException) { return null; }
        }));
        return matches.Where(uuid => uuid is not null).Cast<string>().ToList();
    }

    /// <summary>
    /// Connects with a profile that is already saved, so a network you have used before never asks for its password again.
    /// Returns true when it was handled (connected, or failed for a reason a new password would not fix);
    /// false when there is no usable saved profile or its stored password is missing or wrong, so the login form should show.
    /// </summary>
    private async Task<bool> TryConnectSavedWiFiAsync(string ssid)
    {
        var profiles = await FindWiFiProfilesAsync(ssid);
        if (profiles.Count == 0) return false;
        QuickPanelSummary.Text = $"Connecting to {ssid}…";
        foreach (var uuid in profiles)
        {
            try
            {
                await RunWiFiCommandAsync("--wait", "30", "connection", "up", "uuid", uuid);
                return true;
            }
            catch (InvalidOperationException error)
            {
                var text = error.Message;
                var needsPassword = text.Contains("secret", StringComparison.OrdinalIgnoreCase) || text.Contains("password", StringComparison.OrdinalIgnoreCase)
                    || text.Contains("802.1X", StringComparison.OrdinalIgnoreCase) || text.Contains("authentication", StringComparison.OrdinalIgnoreCase);
                if (!needsPassword) { QuickPanelSummary.Text = $"Could not connect to {ssid}: {text}"; return true; }
            }
        }
        return false;   // every saved profile needs a (new) password
    }

    private async void WiFiConnect_Click(object? sender, RoutedEventArgs e)
    {
        if (_wifiLoginNetwork is not { } ssid || !WiFiConnectButton.IsEnabled) return;
        var password = WiFiPassword.Text ?? "";
        var username = WiFiUsername.Text?.Trim() ?? "";
        if ((!_wifiOpen && password.Length == 0) || (_wifiEnterprise && username.Length == 0))
        {
            WiFiLoginStatus.Text = _wifiEnterprise ? "Enter your username and password." : "Enter the network password.";
            return;
        }
        var ca = WiFiCaCertificate.Text?.Trim() ?? "";
        var domain = WiFiRadiusDomain.Text?.Trim() ?? "";
        if (_wifiEnterprise && ca.Length > 0 && !File.Exists(ca))
        {
            WiFiLoginStatus.Text = "The CA certificate file does not exist.";
            return;
        }
        if (password.Contains('\n') || password.Contains('\r'))
        {
            WiFiLoginStatus.Text = "The password cannot contain line breaks.";
            return;
        }
        WiFiConnectButton.IsEnabled = false;
        WiFiLoginStatus.Text = "Connecting…";
        string? secretPath = null;
        string? profile = null;
        string? createdProfile = null;     // only a profile created by this attempt may be deleted again if it fails
        string? previousUuid = null;
        string? previousDevice = null;
        bool activationAttempted = false;
        try
        {
            var active = await RunWiFiCommandAsync("-t", "-f", "UUID,TYPE,DEVICE", "connection", "show", "--active");
            var previous = active.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => line.Split(':'))
                .FirstOrDefault(fields => fields.Length == 3 && fields[1] == "802-11-wireless");
            previousUuid = previous?.ElementAtOrDefault(0);
            previousDevice = previous?.ElementAtOrDefault(2);
            // Reuse the saved profile for this network if there is one (otherwise every typed password made another copy).
            // A new profile gets an isolated UUID so SSIDs with punctuation cannot collide with existing profile names.
            profile = (await FindWiFiProfilesAsync(ssid)).FirstOrDefault();
            if (profile is null)
            {
                profile = Guid.NewGuid().ToString();
                createdProfile = profile;
                await RunWiFiCommandAsync("connection", "add", "type", "wifi", "ifname", "*", "con-name", ssid,
                    "ssid", ssid, "connection.uuid", profile, "connection.autoconnect", "no");
            }
            if (_wifiEnterprise)
            {
                await RunWiFiCommandAsync("connection", "modify", "uuid", profile,
                    "wifi-sec.key-mgmt", "wpa-eap", "802-1x.eap", "peap", "802-1x.identity", username,
                    "802-1x.phase2-auth", "mschapv2", "802-1x.password-flags", "0",
                    "802-1x.ca-cert", ca, "802-1x.domain-suffix-match", domain);
            }
            else if (!_wifiOpen)
                await RunWiFiCommandAsync("connection", "modify", "uuid", profile, "wifi-sec.key-mgmt", "wpa-psk", "wifi-sec.psk-flags", "0");
            if (_wifiEnterprise)
            {
                // Campus (802.1X) networks: keep the password in the profile and activate it without any agent.
                await StoreWiFiSecretAsync(profile, "802-1x.password", password);
                activationAttempted = true;
                await RunWiFiCommandAsync("--wait", "40", "connection", "up", "uuid", profile);
            }
            else if (!_wifiOpen)
            {
                if (password.Length < 8) throw new InvalidOperationException("A Wi-Fi password needs at least 8 characters.");
                // Keep the password in the profile: it is then reused for every later connection, with no secret agent.
                await StoreWiFiSecretAsync(profile, "802-11-wireless-security.psk", password);
                activationAttempted = true;
                await RunWiFiCommandAsync("--wait", "40", "connection", "up", "uuid", profile);
            }
            else
            {
                activationAttempted = true;
                await RunWiFiCommandAsync("--wait", "40", "connection", "up", "uuid", profile);
            }
            await RunWiFiCommandAsync("connection", "modify", "uuid", profile, "connection.autoconnect", "yes");
            createdProfile = null;
            profile = null;
            WiFiPassword.Text = "";
            XIME.Animation.MorphAnimator.MorphCloseToEdge(WiFiLoginPanel, WiFiLoginEdge, PublishOverlayRegions);
            await RefreshQuickPanelAsync();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            WiFiLoginStatus.Text = error.Message;
            if (createdProfile is not null)
            {
                try { await RunWiFiCommandAsync("connection", "delete", "uuid", createdProfile); }
                catch (Exception cleanup) when (cleanup is IOException or InvalidOperationException) { }
            }
            if (activationAttempted && previousUuid is not null && previousDevice is not null)
            {
                try
                {
                    var current = await RunWiFiCommandAsync("-g", "GENERAL.CON-UUID", "device", "show", previousDevice);
                    if (current.Trim() != previousUuid)
                    {
                        WiFiLoginStatus.Text = "Sign-in failed. Restoring your previous Wi-Fi…";
                        await RunWiFiCommandAsync("--wait", "30", "connection", "up", "uuid", previousUuid, "ifname", previousDevice);
                    }
                    WiFiLoginStatus.Text = "Sign-in failed; your previous Wi-Fi is connected. " + error.Message;
                }
                catch (Exception restore) when (restore is IOException or InvalidOperationException)
                {
                    WiFiLoginStatus.Text = error.Message + " Previous Wi-Fi could not be restored: " + restore.Message;
                }
            }
        }
        finally
        {
            if (secretPath is not null) File.Delete(secretPath);
            WiFiConnectButton.IsEnabled = true;
            PublishOverlayRegions();
        }
    }
}
