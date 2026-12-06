using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Voltrix.Settings;

internal sealed class NetworkPage : SettingsPage
{
    public override string Key => "Network";
    public override string Title => "Network & Bluetooth";
    public override string Description => "Wi-Fi networks and paired Bluetooth devices.";
    public override string Icon => "Assets/icons/xoeris_wifi.svg";

    private StackPanel? _wifiList;
    private StackPanel? _bluetoothList;
    private ToggleSwitch? _wifiToggle;
    private ToggleSwitch? _bluetoothToggle;
    private TextBlock? _wifiStatus;
    private TextBlock? _bluetoothStatus;
    private bool _loading;

    public override Control Build(Window owner)
    {
        _wifiStatus = Ui.Status();
        _bluetoothStatus = Ui.Status();
        _wifiList = new StackPanel { Spacing = 6 };
        _bluetoothList = new StackPanel { Spacing = 6 };

        _wifiToggle = Ui.Toggle(true, async on =>
        {
            if (on && Shell.Exists("rfkill")) await Shell.RunAsync("rfkill", "unblock", "wifi");
            var result = await Shell.RunAsync("nmcli", "radio", "wifi", on ? "on" : "off");
            var actual = (await Shell.RunAsync("nmcli", "radio", "wifi")).Output.Trim() == "enabled";
            _loading = true; _wifiToggle!.IsChecked = actual; _loading = false;
            Ui.Report(_wifiStatus, result.Ok && actual == on, result.Ok ? (actual == on ? (on ? "Wi-Fi turned on." : "Wi-Fi turned off.") : "Wi-Fi did not change state.") : result.Message);
            if (actual) { await Task.Delay(1500); await RefreshWifiAsync(); }
            else _wifiList.Children.Clear();
        });
        _bluetoothToggle = Ui.Toggle(true, async on =>
        {
            // BlueZ cannot power an adapter that is rfkill soft-blocked, and right after unblocking it may need a moment
            // (the same sequence the sidebar toggle uses).
            var result = new CommandResult(0, "", "");
            var actual = false;
            if (on)
            {
                if (Shell.Exists("rfkill")) await Shell.RunAsync("rfkill", "unblock", "bluetooth");
                for (var attempt = 0; attempt < 4 && !actual; attempt++)
                {
                    await Task.Delay(attempt == 0 ? 200 : 350);
                    result = await Shell.RunAsync("bluetoothctl", "power", "on");
                    await Task.Delay(200);
                    actual = Regex.IsMatch((await Shell.RunAsync("bluetoothctl", "show")).Output, @"Powered:\s*yes");
                }
            }
            else
            {
                result = await Shell.RunAsync("bluetoothctl", "power", "off");
                actual = Regex.IsMatch((await Shell.RunAsync("bluetoothctl", "show")).Output, @"Powered:\s*yes");
            }
            _loading = true; _bluetoothToggle!.IsChecked = actual; _loading = false;
            Ui.Report(_bluetoothStatus, actual == on, actual == on ? (on ? "Bluetooth turned on." : "Bluetooth turned off.") : (result.Message.Length > 0 ? result.Message : "Bluetooth did not change state."));
            if (actual) await RefreshBluetoothAsync(); else _bluetoothList.Children.Clear();
        });

        return Ui.Page(
            Ui.Card("Wi-Fi",
                Ui.Row("Wi-Fi", "Turn the wireless radio on or off.", _wifiToggle),
                _wifiList,
                Ui.Row("Available networks", "Rescan and show nearby networks.", Ui.Action("Refresh", RefreshWifiAsync)),
                _wifiStatus),
            Ui.Card("Bluetooth",
                Ui.Row("Bluetooth", "Turn the Bluetooth adapter on or off.", _bluetoothToggle),
                _bluetoothList,
                Ui.Row("Paired devices", "Show devices you have already paired.", Ui.Action("Refresh", RefreshBluetoothAsync)),
                _bluetoothStatus),
            Ui.Card("Connection & power",
                Ui.Row("Wi-Fi speed mode", "Maximize throughput or cap Wi-Fi to 100 Mbps to save power.",
                    Ui.Buttons(
                        Ui.Action("Max", async () =>
                        {
                            var result = await Shell.Vlt("set", "connection", "wifi", "max");
                            Ui.Report(_wifiStatus, result.Ok, result.Ok ? "Wi-Fi speed set to Max." : result.Message);
                        }, primary: true),
                        Ui.Action("Capped (100 Mbps)", async () =>
                        {
                            var result = await Shell.Vlt("set", "connection", "wifi", "capped", "100mbps");
                            Ui.Report(_wifiStatus, result.Ok, result.Ok ? "Wi-Fi capped to 100 Mbps." : result.Message);
                        }))),
                Ui.Row("Bluetooth audio mode", "Prefer max link quality or balanced power.",
                    Ui.Buttons(
                        Ui.Action("Max", async () =>
                        {
                            var result = await Shell.Vlt("set", "connection", "bluetooth", "max");
                            Ui.Report(_bluetoothStatus, result.Ok, result.Ok ? "Bluetooth mode set to Max." : result.Message);
                        }, primary: true),
                        Ui.Action("Balance", async () =>
                        {
                            var result = await Shell.Vlt("set", "connection", "bluetooth", "balance");
                            Ui.Report(_bluetoothStatus, result.Ok, result.Ok ? "Bluetooth mode set to Balance." : result.Message);
                        }))),
                Ui.Row("Autosuspend", "Toggle USB/PCIe autosuspend for Wi-Fi and Bluetooth adapters.",
                    Ui.Buttons(
                        Ui.Action("Wi-Fi autosuspend off", async () =>
                        {
                            var result = await Shell.Vlt("set", "autosuspend", "wifi", "false");
                            Ui.Report(_wifiStatus, result.Ok, result.Ok ? "Wi-Fi autosuspend disabled." : result.Message);
                        }),
                        Ui.Action("Bluetooth autosuspend off", async () =>
                        {
                            var result = await Shell.Vlt("set", "autosuspend", "bluetooth", "false");
                            Ui.Report(_bluetoothStatus, result.Ok, result.Ok ? "Bluetooth autosuspend disabled." : result.Message);
                        })))));
    }

    public override async Task OnShownAsync()
    {
        await Task.WhenAll(RefreshWifiAsync(), RefreshBluetoothAsync());
    }

    // ------------------------------------------------------------------ Wi-Fi

    private static string[] SplitTerse(string line) =>
        Regex.Split(line, @"(?<!\\):").Select(part => part.Replace("\\:", ":").Replace("\\\\", "\\")).ToArray();

    private async Task RefreshWifiAsync()
    {
        if (_wifiList is null) return;
        if (!Shell.Exists("nmcli")) { Ui.Report(_wifiStatus!, false, "NetworkManager (nmcli) is not installed."); return; }
        var radio = await Shell.RunAsync("nmcli", "radio", "wifi");
        _loading = true;
        _wifiToggle!.IsChecked = radio.Output.Trim() == "enabled";
        _loading = false;
        if (radio.Output.Trim() != "enabled") { _wifiList.Children.Clear(); Ui.Report(_wifiStatus!, true, "Wi-Fi is off."); return; }

        var listing = await Shell.RunAsync(TimeSpan.FromSeconds(25), "nmcli", "-t", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "device", "wifi", "list", "--rescan", "auto");
        var known = await SavedSsidsAsync();
        if (!listing.Ok) { Ui.Report(_wifiStatus!, false, listing.Message); return; }

        _wifiList.Children.Clear();
        var seen = new HashSet<string>();
        var networks = listing.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(SplitTerse)
            .Where(fields => fields.Length >= 4 && fields[1].Length > 0)
            .OrderByDescending(fields => fields[0] == "*").ThenByDescending(fields => int.TryParse(fields[2], out var signal) ? signal : 0);
        foreach (var fields in networks)
        {
            if (!seen.Add(fields[1])) continue;
            _wifiList.Children.Add(BuildNetworkRow(fields[1], fields[0] == "*", int.TryParse(fields[2], out var strength) ? strength : 0,
                fields[3].Length > 0 && fields[3] != "--", known.Contains(fields[1]), fields[3].Contains("802.1X", StringComparison.OrdinalIgnoreCase)));
        }
        Ui.Report(_wifiStatus!, true, seen.Count == 0 ? "No networks found." : $"{seen.Count} network{(seen.Count == 1 ? "" : "s")} found.");
    }

    private Control BuildNetworkRow(string ssid, bool connected, int signal, bool secured, bool saved, bool enterprise)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Ui.Line(ssid, 13.5, connected ? Ui.Accent : Ui.Text, FontWeight.Medium));
        info.Children.Add(Ui.Label($"{(connected ? "Connected · " : saved ? "Saved · " : "")}{(enterprise ? "Campus / enterprise (802.1X)" : secured ? "Secured" : "Open")} · signal {signal}%", 11.5, Ui.Muted));
        grid.Children.Add(info);

        var password = new TextBox { PasswordChar = '•', Watermark = "Password", Width = 170, IsVisible = false };
        var username = new TextBox { Watermark = "Username / e-mail", Width = 200, IsVisible = false };
        var action = Ui.Action(connected ? "Disconnect" : "Connect", async () =>
        {
            if (connected)
            {
                var off = await Shell.RunAsync("nmcli", "connection", "down", "id", ssid);
                Ui.Report(_wifiStatus!, off.Ok, off.Ok ? $"Disconnected from {ssid}." : off.Message);
                await RefreshWifiAsync();
                return;
            }
            if (enterprise)
            {
                // Campus networks need a username and password; they are stored in the profile so no secret agent is needed.
                if (!password.IsVisible)
                {
                    username.IsVisible = password.IsVisible = true;
                    username.Text = await ExistingIdentityAsync(ssid);
                    (string.IsNullOrEmpty(username.Text) ? username : password).Focus();
                    Ui.Report(_wifiStatus!, true, $"Enter your username and password for {ssid}.");
                    return;
                }
                if (string.IsNullOrWhiteSpace(username.Text) || string.IsNullOrEmpty(password.Text))
                { Ui.Report(_wifiStatus!, false, "Enter both your username and password."); return; }
                Ui.Report(_wifiStatus!, true, $"Signing in to {ssid}…");
                var signIn = await ConnectEnterpriseAsync(ssid, username.Text.Trim(), password.Text);
                Ui.Report(_wifiStatus!, signIn.Ok, signIn.Ok ? $"Connected to {ssid}." : signIn.Message);
                password.Text = "";
                await RefreshWifiAsync();
                return;
            }
            if (saved && !password.IsVisible)
            {
                // A network used before reconnects with its saved password; only ask when that is missing or wrong.
                Ui.Report(_wifiStatus!, true, $"Connecting to {ssid}…");
                var uuid = await FindWifiProfileAsync(ssid);
                var saved_ = uuid is null ? null : (CommandResult?)await Shell.RunAsync(TimeSpan.FromSeconds(45), "nmcli", "--wait", "40", "connection", "up", "uuid", uuid);
                if (saved_ is { Ok: true }) { Ui.Report(_wifiStatus!, true, $"Connected to {ssid}."); await RefreshWifiAsync(); return; }
                if (saved_ is { } failed && !NeedsPassword(failed.Message)) { Ui.Report(_wifiStatus!, false, failed.Message); return; }
                if (!secured) { Ui.Report(_wifiStatus!, false, saved_?.Message ?? "Could not connect."); return; }
                password.IsVisible = true;
                password.Focus();
                Ui.Report(_wifiStatus!, true, $"The saved password for {ssid} did not work — enter it again.");
                return;
            }
            if (secured && !password.IsVisible) { password.IsVisible = true; password.Focus(); Ui.Report(_wifiStatus!, true, $"Enter the password for {ssid}."); return; }
            Ui.Report(_wifiStatus!, true, $"Connecting to {ssid}…");
            var result = secured
                ? await ConnectPskAsync(ssid, password.Text ?? "")
                : await Shell.RunAsync(TimeSpan.FromSeconds(40), "nmcli", "device", "wifi", "connect", ssid);
            Ui.Report(_wifiStatus!, result.Ok, result.Ok ? $"Connected to {ssid}." : result.Message);
            await RefreshWifiAsync();
        }, primary: !connected);

        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(username);
        right.Children.Add(password);
        right.Children.Add(action);
        if (saved)
            right.Children.Add(Ui.Action("Forget", async () =>
            {
                var failures = new List<string>();
                foreach (var uuid in await FindWifiProfilesAsync(ssid))
                {
                    var deleted = await Shell.RunAsync("nmcli", "connection", "delete", "uuid", uuid);
                    if (!deleted.Ok) failures.Add(deleted.Message);
                }
                Ui.Report(_wifiStatus!, failures.Count == 0, failures.Count == 0 ? $"Forgot {ssid}." : string.Join(" ", failures));
                await RefreshWifiAsync();
            }));
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return new Border { Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(10), Background = (connected ? (IBrush)Voltrix.Shared.AccentTheme.Solid(0x1A) : new SolidColorBrush(Color.Parse("#101016"))), Child = grid };
    }

    // ------------------------------------------------------------------ campus (802.1X) sign-in

    /// <summary>UUIDs of every saved Wi-Fi profile for the network name (profile names can differ from the SSID).</summary>
    private static async Task<List<string>> FindWifiProfilesAsync(string ssid)
    {
        var list = await Shell.RunAsync("nmcli", "-t", "-f", "UUID,TYPE", "connection", "show");
        var uuids = list.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(':'))
            .Where(fields => fields.Length >= 2 && fields[1] == "802-11-wireless").Select(fields => fields[0]).ToList();
        var ssids = await Task.WhenAll(uuids.Select(uuid => Shell.RunAsync("nmcli", "-g", "802-11-wireless.ssid", "connection", "show", "uuid", uuid)));
        return uuids.Where((_, index) => ssids[index].Ok && ssids[index].Output.Trim() == ssid).ToList();
    }

    private static async Task<string?> FindWifiProfileAsync(string ssid) => (await FindWifiProfilesAsync(ssid)).FirstOrDefault();

    private static async Task<HashSet<string>> SavedSsidsAsync()
    {
        var list = await Shell.RunAsync("nmcli", "-t", "-f", "UUID,TYPE", "connection", "show");
        var uuids = list.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(':'))
            .Where(fields => fields.Length >= 2 && fields[1] == "802-11-wireless").Select(fields => fields[0]).ToList();
        var ssids = await Task.WhenAll(uuids.Select(uuid => Shell.RunAsync("nmcli", "-g", "802-11-wireless.ssid", "connection", "show", "uuid", uuid)));
        return ssids.Where(result => result.Ok).Select(result => result.Output.Trim()).Where(name => name.Length > 0).ToHashSet();
    }

    private static bool NeedsPassword(string message) =>
        message.Contains("secret", StringComparison.OrdinalIgnoreCase) || message.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("802.1X", StringComparison.OrdinalIgnoreCase) || message.Contains("authentication", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Connects to a WPA-PSK network with a typed password. The password is stored in the (reused or new) profile through
    /// nmcli's editor on standard input, so later connections never ask again and nothing appears on a command line.
    /// </summary>
    private static async Task<CommandResult> ConnectPskAsync(string ssid, string password)
    {
        if (password.Length < 8) return new CommandResult(1, "", "A Wi-Fi password needs at least 8 characters.");
        if (password.Contains('\n') || password.Contains('\r')) return new CommandResult(1, "", "The password cannot contain line breaks.");
        var uuid = await FindWifiProfileAsync(ssid);
        var created = false;
        if (uuid is null)
        {
            uuid = Guid.NewGuid().ToString();
            created = true;
            var add = await Shell.RunAsync("nmcli", "connection", "add", "type", "wifi", "ifname", "*", "con-name", ssid, "ssid", ssid,
                "connection.uuid", uuid, "connection.autoconnect", "no");
            if (!add.Ok) return add;
        }
        async Task Cleanup() { if (created) await Shell.RunAsync("nmcli", "connection", "delete", "uuid", uuid); }
        var modify = await Shell.RunAsync("nmcli", "connection", "modify", "uuid", uuid, "wifi-sec.key-mgmt", "wpa-psk", "wifi-sec.psk-flags", "0");
        if (!modify.Ok) { await Cleanup(); return modify; }
        var stored = await Shell.RunAsync(TimeSpan.FromSeconds(20), "nmcli", [], $"set 802-11-wireless-security.psk {password}\nsave\nquit\n", "connection", "edit", "uuid", uuid);
        var check = await Shell.RunAsync("nmcli", "-s", "-g", "802-11-wireless-security.psk", "connection", "show", "uuid", uuid);
        if (!stored.Ok || check.Output.Trim() != password) { await Cleanup(); return new CommandResult(1, "", "The password could not be saved for this network."); }
        var up = await Shell.RunAsync(TimeSpan.FromSeconds(45), "nmcli", "--wait", "40", "connection", "up", "uuid", uuid);
        if (!up.Ok) { await Cleanup(); return up; }
        if (created) await Shell.RunAsync("nmcli", "connection", "modify", "uuid", uuid, "connection.autoconnect", "yes");
        return up;
    }

    private static async Task<string> ExistingIdentityAsync(string ssid)
    {
        var uuid = await FindWifiProfileAsync(ssid);
        if (uuid is null) return "";
        return (await Shell.RunAsync("nmcli", "-g", "802-1x.identity", "connection", "show", "uuid", uuid)).Output.Trim();
    }

    /// <summary>
    /// Signs in to a PEAP/MSCHAPv2 network. The password goes into the profile through nmcli's editor on standard input
    /// (never on the command line); a stored secret means NetworkManager needs no secret agent, which a Voltrix session lacks.
    /// </summary>
    private static async Task<CommandResult> ConnectEnterpriseAsync(string ssid, string username, string password)
    {
        if (password.Contains('\n') || password.Contains('\r')) return new CommandResult(1, "", "The password cannot contain line breaks.");
        var uuid = await FindWifiProfileAsync(ssid);
        var created = false;
        if (uuid is null)
        {
            uuid = Guid.NewGuid().ToString();
            created = true;
            var add = await Shell.RunAsync("nmcli", "connection", "add", "type", "wifi", "ifname", "*", "con-name", ssid, "ssid", ssid,
                "connection.uuid", uuid, "connection.autoconnect", "no");
            if (!add.Ok) return add;
        }
        var modify = await Shell.RunAsync("nmcli", "connection", "modify", "uuid", uuid, "wifi-sec.key-mgmt", "wpa-eap", "802-1x.eap", "peap",
            "802-1x.identity", username, "802-1x.phase2-auth", "mschapv2", "802-1x.password-flags", "0");
        if (!modify.Ok) { if (created) await Shell.RunAsync("nmcli", "connection", "delete", "uuid", uuid); return modify; }

        var stored = await Shell.RunAsync(TimeSpan.FromSeconds(20), "nmcli", [], $"set 802-1x.password {password}\nsave\nquit\n", "connection", "edit", "uuid", uuid);
        var check = await Shell.RunAsync("nmcli", "-s", "-g", "802-1x.password", "connection", "show", "uuid", uuid);
        if (!stored.Ok || check.Output.Trim() != password)
        {
            if (created) await Shell.RunAsync("nmcli", "connection", "delete", "uuid", uuid);
            return new CommandResult(1, "", "The password could not be saved for this network.");
        }
        var up = await Shell.RunAsync(TimeSpan.FromSeconds(45), "nmcli", "--wait", "40", "connection", "up", "uuid", uuid);
        if (!up.Ok)
        {
            if (created) await Shell.RunAsync("nmcli", "connection", "delete", "uuid", uuid);
            return new CommandResult(up.ExitCode, "", "Sign-in failed — check your username and password. " + up.Message);
        }
        if (created) await Shell.RunAsync("nmcli", "connection", "modify", "uuid", uuid, "connection.autoconnect", "yes");
        return up;
    }

    // ------------------------------------------------------------------ Bluetooth

    private async Task RefreshBluetoothAsync()
    {
        if (_bluetoothList is null) return;
        if (!Shell.Exists("bluetoothctl")) { Ui.Report(_bluetoothStatus!, false, "BlueZ (bluetoothctl) is not installed."); return; }
        var show = await Shell.RunAsync("bluetoothctl", "show");
        if (!show.Ok || show.Output.Contains("No default controller", StringComparison.OrdinalIgnoreCase))
        { _bluetoothList.Children.Clear(); Ui.Report(_bluetoothStatus!, false, "No Bluetooth adapter was found."); return; }
        var powered = Regex.IsMatch(show.Output, @"Powered:\s*yes");
        _loading = true; _bluetoothToggle!.IsChecked = powered; _loading = false;
        if (!powered) { _bluetoothList.Children.Clear(); Ui.Report(_bluetoothStatus!, true, "Bluetooth is off."); return; }

        var devices = (await Shell.RunAsync("bluetoothctl", "devices", "Paired")).Output
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => Regex.Match(line, @"^Device\s+([0-9A-Fa-f:]{17})\s+(.*)$"))
            .Where(match => match.Success).Select(match => (Address: match.Groups[1].Value, Name: match.Groups[2].Value.Trim())).ToList();
        var infos = await Task.WhenAll(devices.Select(device => Shell.RunAsync("bluetoothctl", "info", device.Address)));
        _bluetoothList.Children.Clear();
        for (var i = 0; i < devices.Count; i++)
            _bluetoothList.Children.Add(BuildDeviceRow(devices[i].Address, devices[i].Name, Regex.IsMatch(infos[i].Output, @"Connected:\s*yes")));
        Ui.Report(_bluetoothStatus!, true, devices.Count == 0 ? "No paired devices. Pair new devices from the Bluetooth flyout." : $"{devices.Count} paired device{(devices.Count == 1 ? "" : "s")}.");
    }

    private Control BuildDeviceRow(string address, string name, bool connected)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(Ui.Line(name, 13.5, connected ? Ui.Accent : Ui.Text, FontWeight.Medium));
        info.Children.Add(Ui.Label((connected ? "Connected · " : "") + address, 11.5, Ui.Muted));
        grid.Children.Add(info);
        var button = Ui.Action(connected ? "Disconnect" : "Connect", async () =>
        {
            Ui.Report(_bluetoothStatus!, true, connected ? $"Disconnecting {name}…" : $"Connecting to {name}…");
            var result = await Shell.RunAsync(TimeSpan.FromSeconds(30), "bluetoothctl", connected ? "disconnect" : "connect", address);
            Ui.Report(_bluetoothStatus!, result.Ok, result.Ok ? (connected ? $"{name} disconnected." : $"{name} connected.") : result.Message);
            await RefreshBluetoothAsync();
        }, primary: !connected);
        Grid.SetColumn(button, 1);
        grid.Children.Add(button);
        return new Border { Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(10), Background = (connected ? (IBrush)Voltrix.Shared.AccentTheme.Solid(0x1A) : new SolidColorBrush(Color.Parse("#101016"))), Child = grid };
    }
}
