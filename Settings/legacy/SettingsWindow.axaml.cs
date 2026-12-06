using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Voltrix.Settings;

public partial class SettingsWindow : Window
{
    private readonly Dictionary<string, (string Title, string Description, Control Page, Button Navigation)> _pages;

    public SettingsWindow(string initialPage)
    {
        InitializeComponent();

        _pages = new(StringComparer.OrdinalIgnoreCase)
        {
            ["General"] = ("General", "Manage your Voltrix desktop preferences.", GeneralPage, GeneralNav),
            ["Appearance"] = ("Appearance", "Personalize the colors and overall look.", AppearancePage, AppearanceNav),
            ["Display"] = ("Display", "Adjust interface scale and display behavior.", DisplayPage, DisplayNav),
            ["Connectivity"] = ("Connectivity", "Manage wireless radios and connected devices.", ConnectivityPage, ConnectivityNav),
            ["Dock"] = ("Dock & Island", "Choose how the Dock and Island behave.", DockPage, DockNav),
            ["Shortcuts"] = ("Shortcuts", "Keyboard shortcuts for your Voltrix session.", ShortcutsPage, ShortcutsNav),
            ["About"] = ("About", "Version and information about Voltrix Settings.", AboutPage, AboutNav)
        };

        LoadPreferences();
        Navigate(_pages.ContainsKey(initialPage) ? initialPage : "General");
    }

    private void Navigate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page }) Navigate(page);
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void Navigate(string key)
    {
        foreach (var (name, page) in _pages)
        {
            var selected = name.Equals(key, StringComparison.OrdinalIgnoreCase);
            page.Page.IsVisible = selected;
            page.Navigation.Classes.Set("navButtonActive", selected);
        }
        var selectedPage = _pages[key];
        PageTitle.Text = selectedPage.Title;
        PageDescription.Text = selectedPage.Description;
    }

    private void PreferenceChanged_Click(object? sender, RoutedEventArgs e)
    {
        if (sender == DockEnabledToggle) DockPageToggle.IsChecked = DockEnabledToggle.IsChecked;
        else if (sender == DockPageToggle) DockEnabledToggle.IsChecked = DockPageToggle.IsChecked;
        else if (sender == IslandEnabledToggle) IslandPageToggle.IsChecked = IslandEnabledToggle.IsChecked;
        else if (sender == IslandPageToggle) IslandEnabledToggle.IsChecked = IslandPageToggle.IsChecked;
        SavePreferences();
    }

    private async void ApplyDisplaySettings_Click(object? sender, RoutedEventArgs e)
    {
        var scaleText = (DisplayScalePicker.SelectedItem as ComboBoxItem)?.Content?.ToString()?.TrimEnd('%');
        var scale = double.TryParse(scaleText, System.Globalization.CultureInfo.InvariantCulture, out var parsedScale)
            ? (parsedScale / 100d).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) : "1.5";
        var rotation = (DisplayRotationPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "0";
        var projection = (DisplayProjectionPicker.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "extend";
        DisplaySettingsStatus.Text = "Applying…";
        var results = await Task.WhenAll(
            RunProcessAsync("voltrix", "set", "display", "size", scale),
            RunProcessAsync("voltrix", "set", "display", "rotation", rotation),
            RunProcessAsync("voltrix", "set", "display", "project", projection));
        DisplaySettingsStatus.Text = results.All(result => result.ExitCode == 0)
            ? "Display settings applied."
            : string.Join(" ", results.Where(result => result.ExitCode != 0).Select(result => result.Error.Trim()).Where(error => error.Length > 0).DefaultIfEmpty("Some display settings could not be applied."));
    }

    private async void ApplyBrightness_Click(object? sender, RoutedEventArgs e)
    {
        var value = (int)Math.Round(DisplayBrightnessSlider.Value);
        var result = await RunProcessAsync("voltrix", "set", "display", "brightness", value.ToString());
        DisplayBrightnessValue.Text = $"{value}%";
        DisplaySettingsStatus.Text = result.ExitCode == 0 ? "Brightness applied." : result.Error.Trim();
    }

    private void DisplayBrightnessSlider_ValueChanged(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (DisplayBrightnessValue is not null) DisplayBrightnessValue.Text = $"{(int)Math.Round(e.NewValue)}%";
    }

    private async void RefreshWifi_Click(object? sender, RoutedEventArgs e)
    {
        var result = await RunProcessAsync("nmcli", "-f", "IN-USE,SSID,SIGNAL,SECURITY", "device", "wifi", "list");
        WifiStatus.Text = result.ExitCode == 0 ? result.Output : result.Error.Trim();
    }

    private async void WifiOn_Click(object? sender, RoutedEventArgs e) => await SetRadioAsync(WifiStatus, "nmcli", "radio", "wifi", "on");
    private async void WifiOff_Click(object? sender, RoutedEventArgs e) => await SetRadioAsync(WifiStatus, "nmcli", "radio", "wifi", "off");

    private async void RefreshBluetooth_Click(object? sender, RoutedEventArgs e)
    {
        var result = await RunProcessAsync("bluetoothctl", "devices", "Paired");
        BluetoothStatus.Text = result.ExitCode == 0 ? result.Output : result.Error.Trim();
    }

    private async void BluetoothOn_Click(object? sender, RoutedEventArgs e) => await SetRadioAsync(BluetoothStatus, "bluetoothctl", "power", "on");
    private async void BluetoothOff_Click(object? sender, RoutedEventArgs e) => await SetRadioAsync(BluetoothStatus, "bluetoothctl", "power", "off");

    private static async Task SetRadioAsync(TextBox output, string executable, params string[] arguments)
    {
        var result = await RunProcessAsync(executable, arguments);
        output.Text = result.ExitCode == 0 ? result.Output.Trim() : result.Error.Trim();
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunProcessAsync(string executable, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return (-1, "", $"Could not start {executable}.");
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
            return (process.ExitCode, await stdout, await stderr);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or TimeoutException)
        {
            return (-1, "", ex.Message);
        }
    }

    private void LoadPreferences()
    {
        try
        {
            if (!File.Exists(PreferencesPath)) return;
            var preferences = JsonSerializer.Deserialize<SettingsPreferences>(File.ReadAllText(PreferencesPath));
            if (preferences is null) return;
            DockEnabledToggle.IsChecked = DockPageToggle.IsChecked = preferences.DockEnabled;
            IslandEnabledToggle.IsChecked = IslandPageToggle.IsChecked = preferences.IslandEnabled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private void SavePreferences()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PreferencesPath)!);
            File.WriteAllText(PreferencesPath, JsonSerializer.Serialize(new SettingsPreferences(
                DockEnabledToggle.IsChecked == true, IslandEnabledToggle.IsChecked == true), new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string PreferencesPath
    {
        get
        {
            var root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") ??
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(root, "voltrix", "settings.json");
        }
    }

    private sealed record SettingsPreferences(bool DockEnabled, bool IslandEnabled);
}
