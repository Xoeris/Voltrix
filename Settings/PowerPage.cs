using System.Globalization;
using Avalonia.Controls;

namespace Voltrix.Settings;

internal sealed class PowerPage : SettingsPage
{
    public override string Key => "Power";
    public override string Title => "Power & thermal";
    public override string Description => "Battery, performance profile and temperatures.";
    public override string Icon => "Assets/icons/xoeris_power.svg";

    private readonly Dictionary<string, Button> _profileButtons = [];
    private TextBlock? _battery, _temperature, _fans, _status;
    private Control? _lidCard, _openLidRow;
    private ComboBox? _lidChoice, _openLidChoice, _powerButtonChoice;
    private bool _loadingPowerChoices;
    private static readonly (string Label, string Value)[] PowerActions = [("Shut down", "shutdown"), ("Sleep", "sleep"), ("Do nothing", "none")];
    private static readonly (string Label, string Value)[] OpenLidActions = [("Turn on (autostart)", "autostart"), ("Do nothing", "none")];

    public override Control Build(Window owner)
    {
        _status = Ui.Status();
        _battery = Ui.Label("—", 13, Ui.Text, Avalonia.Media.FontWeight.SemiBold);
        _temperature = Ui.Label("—", 13, Ui.Text, Avalonia.Media.FontWeight.SemiBold);
        _fans = Ui.Label("—", 13, Ui.Text, Avalonia.Media.FontWeight.SemiBold);

        var profileDefs = new List<(string Id, string Label)>
        {
            ("power-saver", "Quiet"),
            ("balanced", "Balanced"),
            ("performance", "Performance"),
        };
        if (HasExtremePowerProfile())
            profileDefs.Add(("extreme", "Extreme"));

        var profiles = new List<Control>();
        foreach (var (id, label) in profileDefs)
        {
            var button = Ui.Action(label, async () =>
            {
                var result = id == "extreme"
                    ? await Shell.RunAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "on")
                    : (ReadRawPlatformProfile() == "max-power" || File.Exists("/run/voltrix-zenith-active"))
                        ? await Shell.RunAsync("sudo", "-n", "/usr/local/bin/vlt.power", "zenith", "off", id)
                        : await Shell.RunAsync("powerprofilesctl", "set", id);
                if (id != "extreme" && result.Ok && ReadRawPlatformProfile() != "max-power")
                    await Shell.RunAsync("powerprofilesctl", "set", id);
                Ui.Report(_status, result.Ok, result.Ok ? $"{label} profile active." : result.Message);
                await OnShownAsync();
            });
            _profileButtons[id] = button;
            profiles.Add(button);
        }

        ComboBox ActionChoice(string command)
        {
            var box = new ComboBox { MinWidth = 160 };
            foreach (var (label, _) in PowerActions) box.Items.Add(label);
            box.SelectionChanged += async (_, _) =>
            {
                if (_loadingPowerChoices || box.SelectedIndex < 0) return;
                var value = PowerActions[box.SelectedIndex].Value;
                var result = await Shell.Vlt("set", command, value);
                Ui.Report(_status, result.Ok, result.Ok ? $"{(command == "close-lid" ? "Closing the lid" : "Pressing the power button")} will now: {PowerActions[box.SelectedIndex].Label.ToLowerInvariant()}." : result.Message);
            };
            return box;
        }
        _lidChoice = ActionChoice("close-lid");
        _openLidChoice = new ComboBox { MinWidth = 160 };
        foreach (var (label, _) in OpenLidActions) _openLidChoice.Items.Add(label);
        _openLidChoice.SelectionChanged += async (_, _) =>
        {
            if (_loadingPowerChoices || _openLidChoice.SelectedIndex < 0) return;
            var (label, value) = OpenLidActions[_openLidChoice.SelectedIndex];
            var result = await Shell.Vlt("set", "open-lid", value);
            Ui.Report(_status, result.Ok, result.Ok ? $"Opening the lid will now: {label.ToLowerInvariant()}." : result.Message);
            if (!result.Ok) await LoadLidSettingsAsync();
        };
        _powerButtonChoice = ActionChoice("power-button");
        _openLidRow = Ui.Row("Opening the lid will", "Powers on the laptop automatically when opened (Flip to Boot).", _openLidChoice);
        _openLidRow.IsVisible = false;
        // Laptops only (a battery and a lid switch); OnShownAsync reveals it.
        _lidCard = Ui.Card("Lid and power button",
            Ui.Row("Closing the lid will", "Applies on battery and while charging.", _lidChoice),
            _openLidRow,
            Ui.Row("Pressing the power button will", "Applies on battery and while charging.", _powerButtonChoice));
        _lidCard.IsVisible = false;

        return Ui.Page(
            Ui.Card("Performance profile",
                Ui.Row("Profile", "The firmware uses this to choose the fan curve and power limits.", Ui.Buttons([.. profiles])),
                _status),
            Ui.Card("USB power & speed",
                Ui.Row("USB mode", "Max enables USB 3.0+, fast charging, Thunderbolt transfer and MTP; Balance saves power.",
                    Ui.Buttons(
                        Ui.Action("Max", async () =>
                        {
                            var result = await Shell.Vlt("set", "usb", "max");
                            Ui.Report(_status, result.Ok, result.Ok ? "USB set to Max performance & fast charging." : result.Message);
                        }, primary: true),
                        Ui.Action("Balance", async () =>
                        {
                            var result = await Shell.Vlt("set", "usb", "balance");
                            Ui.Report(_status, result.Ok, result.Ok ? "USB set to Balanced power." : result.Message);
                        })))),
            _lidCard,
            Ui.Card("Status",
                Ui.Row("Battery", null, _battery),
                Ui.Row("CPU temperature", null, _temperature),
                Ui.Row("Fans", "Shown when the kernel exposes a fan sensor for this laptop.", _fans)));
    }

    public override async Task OnShownAsync()
    {
        if (_battery is null) return;
        if (Shell.Exists("powerprofilesctl"))
        {
            var raw = ReadRawPlatformProfile();
            var current = string.Equals(raw, "max-power", StringComparison.OrdinalIgnoreCase)
                ? "extreme"
                : (await Shell.RunAsync("powerprofilesctl", "get")).Output.Trim();
            foreach (var (id, button) in _profileButtons) button.Classes.Set("selected", id == current);
        }
        else Ui.Report(_status!, false, "power-profiles-daemon is not installed.");

        await LoadLidSettingsAsync();
        _battery.Text = ReadBattery();
        (_temperature.Text, _fans!.Text) = ReadHwmon();
    }

    private static string? ReadRawPlatformProfile()
    {
        try { return File.Exists("/sys/firmware/acpi/platform_profile") ? File.ReadAllText("/sys/firmware/acpi/platform_profile").Trim() : null; }
        catch { return null; }
    }

    private static bool HasExtremePowerProfile()
    {
        try
        {
            if (!File.Exists("/sys/firmware/acpi/platform_profile_choices")) return false;
            return File.ReadAllText("/sys/firmware/acpi/platform_profile_choices")
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Contains("max-power");
        }
        catch { return false; }
    }

    private async Task LoadLidSettingsAsync()
    {
        if (_lidCard is null || _lidChoice is null || _openLidChoice is null || _openLidRow is null || _powerButtonChoice is null) return;
        var status = await Shell.RunAsync("vlt.power", "status");
        var lines = status.Ok ? status.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];
        _lidCard.IsVisible = lines.Contains("laptop yes");
        if (!_lidCard.IsVisible) return;
        string Value(string key) => lines.FirstOrDefault(line => line.StartsWith(key + " "))?[(key.Length + 1)..].Trim() ?? "";
        var openLid = Value("open-lid");
        var openLidIndex = Array.FindIndex(OpenLidActions, item => item.Value == openLid);
        _loadingPowerChoices = true;
        _lidChoice.SelectedIndex = Array.FindIndex(PowerActions, item => item.Value == Value("close-lid"));
        _openLidRow.IsVisible = openLidIndex >= 0;
        if (openLidIndex >= 0) _openLidChoice.SelectedIndex = openLidIndex;
        _powerButtonChoice.SelectedIndex = Array.FindIndex(PowerActions, item => item.Value == Value("power-button"));
        _loadingPowerChoices = false;
    }

    private static string ReadBattery()
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories("/sys/class/power_supply"))
            {
                if (!File.Exists(Path.Combine(directory, "capacity"))) continue;
                var capacity = File.ReadAllText(Path.Combine(directory, "capacity")).Trim();
                var state = File.Exists(Path.Combine(directory, "status")) ? File.ReadAllText(Path.Combine(directory, "status")).Trim() : "";
                return $"{capacity}%" + (state.Length > 0 ? $" · {state}" : "");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return "No battery detected";
    }

    private static (string Temperature, string Fans) ReadHwmon()
    {
        string temperature = "Not available", fans = "No fan sensor";
        var fanReadings = new List<string>();
        try
        {
            foreach (var hwmon in Directory.EnumerateDirectories("/sys/class/hwmon"))
            {
                var name = File.Exists(Path.Combine(hwmon, "name")) ? File.ReadAllText(Path.Combine(hwmon, "name")).Trim() : "";
                if (name is "coretemp" or "k10temp" && File.Exists(Path.Combine(hwmon, "temp1_input")) &&
                    int.TryParse(File.ReadAllText(Path.Combine(hwmon, "temp1_input")).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var milli))
                    temperature = $"{milli / 1000.0:0} °C";
                foreach (var input in Directory.EnumerateFiles(hwmon, "fan*_input").OrderBy(path => path))
                    if (int.TryParse(File.ReadAllText(input).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rpm))
                        fanReadings.Add($"{rpm} RPM");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (fanReadings.Count > 0) fans = string.Join(" · ", fanReadings);
        return (temperature, fans);
    }
}
