using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using VoltDsk;

namespace Voltrix.Settings;

internal sealed class DisplayPage : SettingsPage
{
    public override string Key => "Display";
    public override string Title => "Display";
    public override string Description => "Scale, orientation, multiple displays and brightness.";
    public override string Icon => "Assets/icons/xoeris_monitor.svg";

    private VoltrixProgressBar? _brightness;
    private TextBlock? _brightnessValue;
    private ComboBox? _scale;
    private ComboBox? _rotation;
    private ComboBox? _projection;
    private ComboBox? _fps;
    private ComboBox? _screenTimeout;
    private ComboBox? _renderingMode;
    private TextBlock? _gpuDetectedLabel;
    private bool _loading;

    public override Control Build(Window owner)
    {
        var status = Ui.Status();

        ComboBox Picker(params (string Label, string Value)[] items)
        {
            var box = new ComboBox();
            foreach (var (label, value) in items) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            box.SelectedIndex = 0;
            return box;
        }
        static string? Chosen(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag as string;

        var scale = Picker(("Keep current", ""), ("100%", "1"), ("125%", "1.25"), ("150%", "1.5"), ("175%", "1.75"), ("200%", "2"));
        var rotation = Picker(("Keep current", ""), ("Landscape", "0"), ("Portrait", "90"), ("Landscape (flipped)", "180"), ("Portrait (flipped)", "270"));
        var projection = Picker(("Keep current", ""), ("Extend displays", "extend"), ("Duplicate displays", "duplicate"), ("First display only", "first"), ("Second display only", "second"));
        var fps = Picker(("Auto (Monitor Native)", "auto"), ("30 FPS", "30"), ("60 FPS", "60"), ("90 FPS", "90"), ("120 FPS", "120"), ("144 FPS", "144"), ("165 FPS", "165"), ("240 FPS", "240"));
        var screenTimeout = Picker(("Never", "0"), ("1 minute", "1"), ("2 minutes", "2"), ("5 minutes", "5"), ("10 minutes", "10"), ("15 minutes", "15"), ("30 minutes", "30"), ("60 minutes", "60"));
        _scale = scale;
        _rotation = rotation;
        _projection = projection;
        _fps = fps;
        _screenTimeout = screenTimeout;
        screenTimeout.SelectionChanged += async (_, _) =>
        {
            if (_loading) return;
            var value = Chosen(screenTimeout);
            if (string.IsNullOrWhiteSpace(value)) return;
            var result = await Shell.Vlt("set", "display", "timeout", value);
            Ui.Report(status, result.Ok, result.Ok
                ? (value == "0" ? "Screen timeout disabled." : $"Screen will lock after {value} min of inactivity.")
                : result.Message);
        };

        RefreshSavedLayout();

        _brightness = new VoltrixProgressBar
        {
            Maximum = 100, Value = 70, Width = 240, Height = 26,
            IsSeekable = true, Step = 1, ProgressStyle = VoltrixProgressStyle.Segments,
            ShowIndicator = false, BarHeight = 8,
            ProgressColor = Voltrix.Shared.AccentTheme.Accent, TrackColor = Color.Parse("#33FFFFFF"),
        };
        _brightnessValue = Ui.Label("70%", 13, Ui.Accent, Avalonia.Media.FontWeight.SemiBold);
        var applyBrightness = Ui.Debounced<int>(350, async value =>
        {
            var result = await Shell.Vlt("set", "display", "brightness", value.ToString(CultureInfo.InvariantCulture));
            Ui.Report(status, result.Ok, result.Ok ? $"Brightness set to {value}%." : result.Message);
        });
        _brightness.PropertyChanged += (_, e) =>
        {
            if (e.Property != VoltrixProgressBar.ValueProperty) return;
            var value = (int)Math.Round(_brightness.Value);
            _brightnessValue.Text = $"{value}%";
            if (!_loading) applyBrightness(value);
        };

        var renderingMode = Picker(
            ("Auto — both (apps choose)", "both"),
            ("NVIDIA GPU (Discrete)", "gpu"),
            ("Intel CPU graphics (Power saving)", "cpu"));
        _renderingMode = renderingMode;
        _gpuDetectedLabel = Ui.Label("Detecting GPUs...", 12.5, Ui.Text, Avalonia.Media.FontWeight.SemiBold);
        renderingMode.SelectionChanged += async (_, _) =>
        {
            if (_loading) return;
            var mode = Chosen(renderingMode);
            if (string.IsNullOrWhiteSpace(mode)) return;
            var result = await Shell.Vlt("set", "rendering-mode", mode);
            Ui.Report(status, result.Ok, result.Ok ? $"Rendering mode set to {mode}. Applies to newly launched apps." : result.Message);
        };

        return Ui.Page(
            Ui.Card("Graphics & GPU",
                Ui.Row("Detected GPUs", "Discrete NVIDIA and integrated GPUs detected by Voltrix.", _gpuDetectedLabel),
                Ui.Row("Default rendering GPU", "Choose which GPU apps launched from Voltrix use by default.", renderingMode)),
            Ui.Card("Layout",
                Ui.Row("Display scale", "Make everything larger or smaller.", scale),
                Ui.Row("Orientation", "Rotate the picture on the selected display.", rotation),
                Ui.Row("Multiple displays", "How additional displays are used.", projection),
                Ui.Row("Display FPS", "Cap or match the compositor frame rate (Auto uses your monitor's native refresh rate).", fps),
                Ui.Row("Apply layout", "Only the settings you changed are sent.",
                    Ui.Action("Apply", async () =>
                    {
                        var failures = new List<string>();
                        var any = false;
                        foreach (var (name, picker) in new[] { ("size", scale), ("rotation", rotation), ("project", projection), ("fps", fps) })
                        {
                            // A picker still showing the saved value was not changed: sending it would apply it to the selected display.
                            if (Chosen(picker) is not { Length: > 0 } value || value == picker.Tag as string) continue;
                            any = true;
                            var result = await Shell.Vlt("set", "display", name, value);
                            if (result.Ok) picker.Tag = value;
                            else failures.Add(result.Message);
                        }
                        if (!any) Ui.Report(status, false, "Pick a value to change first.");
                        else Ui.Report(status, failures.Count == 0, failures.Count == 0 ? "Display settings applied." : string.Join(" ", failures));
                    }, primary: true))),
            Ui.Card("Brightness",
                Ui.Row("Screen brightness", "Changes apply as you adjust the slider.", Ui.Buttons(_brightness, _brightnessValue))),
            Ui.Card("Display actions",
                Ui.Row("Invert colours", "Toggle a colour inversion effect on the display.",
                    Ui.Action("Toggle", async () =>
                    {
                        var result = await Shell.Vlt("set", "display", "effect", "invert");
                        Ui.Report(status, result.Ok, result.Ok ? "Invert effect toggled." : result.Message);
                    })),
                Ui.Row("Screen timeout", "Automatically lock to the Lockscreen after inactivity.", screenTimeout),
                Ui.Row("Turn the display off", $"Uses motherboard-aware backlight/DPMS power-off ({DetectMotherboardVendor()}).",
                    Ui.Action("Turn off", async () =>
                    {
                        var result = await Shell.Vlt("set", "display", "off");
                        Ui.Report(status, result.Ok, result.Ok ? "Display turned off." : result.Message);
                    })),
                status));
    }

    public override async Task OnShownAsync()
    {
        RefreshSavedLayout();
        await RefreshGpuAsync();
        if (_brightness is null || !Shell.Exists("brightnessctl")) return;
        var current = await Shell.RunAsync("brightnessctl", "--class=backlight", "get");
        var max = await Shell.RunAsync("brightnessctl", "--class=backlight", "max");
        if (current.Ok && max.Ok && double.TryParse(current.Output.Trim(), CultureInfo.InvariantCulture, out var now) &&
            double.TryParse(max.Output.Trim(), CultureInfo.InvariantCulture, out var top) && top > 0)
        {
            _loading = true;
            _brightness.Value = Math.Round(now * 100 / top);
            _brightnessValue!.Text = $"{(int)_brightness.Value}%";
            _loading = false;
        }
    }

    private async Task RefreshGpuAsync()
    {
        if (_gpuDetectedLabel is null || _renderingMode is null) return;
        var gpuResult = await Shell.Vlt("get", "gpu");
        if (gpuResult.Ok && !string.IsNullOrWhiteSpace(gpuResult.Output))
        {
            var lines = gpuResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _gpuDetectedLabel.Text = string.Join("\n", lines);
        }
        else
        {
            _gpuDetectedLabel.Text = "Unable to query GPU";
        }
        var modeResult = await Shell.Vlt("get", "rendering-mode");
        var mode = "both";
        if (modeResult.Ok)
        {
            var first = modeResult.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            if (first.Contains("GPU (NVIDIA)", StringComparison.OrdinalIgnoreCase)) mode = "gpu";
            else if (first.Contains("CPU graphics", StringComparison.OrdinalIgnoreCase)) mode = "cpu";
        }
        _loading = true;
        try
        {
            var match = _renderingMode.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == mode);
            if (match is not null) _renderingMode.SelectedItem = match;
        }
        finally { _loading = false; }
    }

    private void RefreshSavedLayout()
    {
        static string? SavedScale()
        {
            try
            {
                var line = File.ReadLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "display-scales.tsv")).FirstOrDefault();
                var value = line?.Split('\t').ElementAtOrDefault(1)?.Trim();
                return double.TryParse(value, CultureInfo.InvariantCulture, out var number) ? number.ToString("0.##", CultureInfo.InvariantCulture) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        static string? SavedRotation()
        {
            try
            {
                var line = File.ReadLines(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "display-rotations.tsv")).FirstOrDefault();
                var value = line?.Split('\t').ElementAtOrDefault(1)?.Trim();
                if (!int.TryParse(value, CultureInfo.InvariantCulture, out var degrees)) return null;
                if (degrees == 360) degrees = 0;
                return degrees is 0 or 90 or 180 or 270 ? degrees.ToString(CultureInfo.InvariantCulture) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        static string? SavedProjection()
        {
            try { return File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "display-projection.conf")).Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        static string? SavedFps()
        {
            try { return File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "display-fps.conf")).Trim().ToLowerInvariant(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "auto"; }
        }
        static string? SavedTimeout()
        {
            try { return File.ReadAllText(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "screen-timeout.conf")).Trim(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "0"; }
        }
        static void Select(ComboBox? box, string? value)
        {
            if (box is null) return;
            if (!string.IsNullOrEmpty(value))
            {
                var match = box.Items.OfType<ComboBoxItem>().FirstOrDefault(item => item.Tag as string == value);
                if (match is not null) { box.SelectedItem = match; box.Tag = value; return; }
            }
            box.SelectedIndex = 0;
            box.Tag = null;
        }

        _loading = true;
        try
        {
            Select(_scale, SavedScale());
            Select(_rotation, SavedRotation());
            Select(_projection, SavedProjection());
            Select(_fps, SavedFps());
            Select(_screenTimeout, SavedTimeout());
        }
        finally { _loading = false; }
    }

    private static string DetectMotherboardVendor()
    {
        foreach (var file in new[] { "/sys/class/dmi/id/board_vendor", "/sys/class/dmi/id/sys_vendor" })
        {
            try
            {
                if (File.Exists(file))
                {
                    var text = File.ReadAllText(file).Trim();
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return "Generic";
    }
}
