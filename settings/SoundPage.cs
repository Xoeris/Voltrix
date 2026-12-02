using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Media;
using VoltDsk;
using Voltrix.Shared;

namespace Voltrix.Settings;

internal sealed class SoundPage : SettingsPage
{
    public override string Key => "Sound";
    public override string Title => "Sound";
    public override string Description => "Output, microphone input, and Ariasphere audio DSP controls.";
    public override string Icon => "Assets/icons/xoeris_volume.svg";

    private static readonly (string Label, string Value)[] RecordingModes =
    [
        ("System audio", "system"),
        ("Microphone", "mic"),
        ("System + Microphone", "both"),
        ("None", "none"),
    ];

    private VoltrixProgressBar? _volume;
    private TextBlock? _volumeValue;
    private ComboBox? _devices;
    private VoltrixProgressBar? _micVolume;
    private TextBlock? _micVolumeValue;
    private ComboBox? _inputDevices;
    private ComboBox? _recordingBox;
    private ToggleSwitch? _afxPower;
    private ToggleSwitch? _afxRoute;
    private ToggleSwitch? _afxPeakGuard;
    private ComboBox? _afxPreset;
    private Button? _afxEngineButton;
    private TextBlock? _afxEngineState;
    private Button? _afxSaveButton;
    private Button? _afxResetButton;
    private readonly List<(string Key, VoltrixProgressBar Slider, TextBlock Label)> _afxEffects = [];
    private TextBlock? _status;
    private bool _loading;
    private readonly List<string> _sinkNames = [];
    private readonly List<string> _sourceNames = [];
    private readonly List<string> _afxPresetNames = [];
    private string _defaultSink = "";
    private string _afxOutputNode = "";
    private TextBox? _lockSoundBox, _unlockSoundBox, _chargingSoundBox;

    public override Control Build(Window owner)
    {
        _status = Ui.Status();

        (_volume, _volumeValue) = BuildPercentSlider(100, async value =>
        {
            var result = await Shell.Vlt("set", "audio", "volume", value.ToString(CultureInfo.InvariantCulture));
            Ui.Report(_status!, result.Ok, result.Ok ? $"Output volume set to {value}%." : result.Message);
        });

        _devices = new ComboBox { MinWidth = 280 };
        _devices.SelectionChanged += async (_, _) =>
        {
            if (_loading || _devices.SelectedIndex < 0 || _devices.SelectedIndex >= _sinkNames.Count) return;
            var result = await Shell.Vlt("set", "audio", "output", _sinkNames[_devices.SelectedIndex]);
            if (result.Ok && _volume is not null && _volumeValue is not null)
            {
                _loading = true;
                try { await RefreshVolumeNodeAsync("@DEFAULT_AUDIO_SINK@", _volume, _volumeValue); }
                finally { _loading = false; }
            }
            Ui.Report(_status!, result.Ok, result.Ok ? "Output device changed." : result.Message);
        };

        (_micVolume, _micVolumeValue) = BuildPercentSlider(100, async value =>
        {
            var result = await Shell.RunAsync("pactl", "set-source-volume", "@DEFAULT_SOURCE@",
                $"{VoltrixVolume.ToPaPercent(value, (await DefaultSourceAsync()).Base).ToString("0.##", CultureInfo.InvariantCulture)}%");
            if (result.Ok && value > 0)
                await Shell.RunAsync("pactl", "set-source-mute", "@DEFAULT_SOURCE@", "0");
            Ui.Report(_status!, result.Ok, result.Ok ? $"Microphone volume set to {value}%." : result.Message);
        });

        _inputDevices = new ComboBox { MinWidth = 280 };
        _inputDevices.SelectionChanged += async (_, _) =>
        {
            if (_loading || _inputDevices.SelectedIndex < 0 || _inputDevices.SelectedIndex >= _sourceNames.Count) return;
            var result = await Shell.Vlt("set", "audio", "input", _sourceNames[_inputDevices.SelectedIndex]);
            if (result.Ok && _micVolume is not null && _micVolumeValue is not null)
            {
                _loading = true;
                try { await RefreshVolumeNodeAsync("@DEFAULT_AUDIO_SOURCE@", _micVolume, _micVolumeValue); }
                finally { _loading = false; }
            }
            Ui.Report(_status!, result.Ok, result.Ok ? "Input device changed." : result.Message);
        };

        var ariasphereCard = BuildAriasphereCard();

        _lockSoundBox = new TextBox { Watermark = "/path/to/lock.wav", MinWidth = 180 };
        _unlockSoundBox = new TextBox { Watermark = "/path/to/unlock.wav", MinWidth = 180 };
        _chargingSoundBox = new TextBox { Watermark = "/path/to/charging.wav", MinWidth = 180 };

        Control SoundEventRow(string label, string desc, string ev, TextBox box)
        {
            var play = new Button
            {
                Width = 36,
                Height = 34,
                Padding = new Avalonia.Thickness(0),
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
                Content = new VoltrixIcons.SvgIcon
                {
                    Source = "Assets/icons/xoeris_play.svg",
                    Width = 15,
                    Height = 15,
                    Foreground = Ui.Text,
                    StretchMode = VoltrixIcons.SvgStretchMode.RawViewBox,
                },
            };
            ToolTip.SetTip(play, $"Test {label.ToLowerInvariant()}");
            play.Click += async (_, _) =>
            {
                var path = box.Text?.Trim() ?? "";
                if (!File.Exists(path)) { Ui.Report(_status!, false, "Choose an existing audio file to test."); return; }
                play.IsEnabled = false;
                try
                {
                    var result = await Shell.RunAsync("vlt.audio", "play-file", path);
                    Ui.Report(_status!, result.Ok, result.Ok ? $"Playing {Path.GetFileName(path)}…" : (string.IsNullOrWhiteSpace(result.Message) ? "Could not play audio file." : result.Message));
                }
                finally { play.IsEnabled = true; }
            };
            var browse = Ui.Action("Browse…", async () =>
            {
                try
                {
                    var path = await FilePicker.PickAsync($"Choose {label.ToLowerInvariant()}",
                        ["*.wav", "*.ogg", "*.oga", "*.flac", "*.mp3", "*.m4a", "*.opus", "*.aac", "*.aiff", "*.wma"]);
                    if (path is not null) box.Text = path;
                }
                catch (Exception ex) { Ui.Report(_status!, false, ex.Message); }
            });
            var apply = Ui.Action("Apply", async () =>
            {
                var path = box.Text?.Trim() ?? "";
                if (!File.Exists(path)) { Ui.Report(_status!, false, "Choose an existing audio file first."); return; }
                var result = await Shell.Vlt("set", "audio", ev, path);
                Ui.Report(_status!, result.Ok, result.Ok ? $"{label} updated." : result.Message);
            }, primary: true);
            var clear = Ui.Action("Clear", async () =>
            {
                var result = await Shell.Vlt("set", "audio", ev, "none");
                if (result.Ok) box.Text = "";
                Ui.Report(_status!, result.Ok, result.Ok ? $"{label} cleared." : result.Message);
            });
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 8 };
            grid.Children.Add(box);
            Grid.SetColumn(play, 1); grid.Children.Add(play);
            Grid.SetColumn(browse, 2); grid.Children.Add(browse);
            Grid.SetColumn(apply, 3); grid.Children.Add(apply);
            Grid.SetColumn(clear, 4); grid.Children.Add(clear);
            return Ui.Row(label, desc, grid);
        }

        var recordingBox = new ComboBox { MinWidth = 190 };
        foreach (var (label, _) in RecordingModes) recordingBox.Items.Add(label);
        _recordingBox = recordingBox;
        RefreshRecordingAudio();
        var applyRecording = Ui.Action("Apply", async () =>
        {
            if (recordingBox.SelectedIndex < 0) return;
            var (label, value) = RecordingModes[recordingBox.SelectedIndex];
            var result = await Shell.Vlt("set", "recording", "audio", value);
            Ui.Report(_status!, result.Ok, result.Ok ? $"Screen recording audio set to {label}." : result.Message);
        }, primary: true);

        return Ui.Page(
            Ui.Card("Output",
                Ui.Row("Volume", "50% is 0 dB; 100% is +12 dB; 200% is +24 dB.", Ui.Buttons(_volume, _volumeValue)),
                Ui.Row("Mute", "Silence or restore audio output.",
                    Ui.Action("Toggle mute", async () =>
                    {
                        var result = await Shell.Vlt("set", "audio", "mute");
                        Ui.Report(_status!, result.Ok, result.Ok ? "Output mute toggled." : result.Message);
                    })),
                Ui.Row("Output device", "Where sound is played (independent across 3.5mm jack, Bluetooth, and HDMI).", _devices)),
            Ui.Card("Input",
                Ui.Row("Microphone volume", "50% is the microphone's true 0 dB; 100% is +12 dB; 200% is +24 dB.", Ui.Buttons(_micVolume, _micVolumeValue)),
                Ui.Row("Mute microphone", "Silence or restore the default input source.",
                    Ui.Action("Toggle mic mute", async () =>
                    {
                        var result = await Shell.RunAsync("pactl", "set-source-mute", "@DEFAULT_SOURCE@", "toggle");
                        Ui.Report(_status!, result.Ok, result.Ok ? "Microphone mute toggled." : result.Message);
                    })),
                Ui.Row("Input device", "Which microphone is used by default (stays independent across 3.5mm jack, Bluetooth, and HDMI).", _inputDevices)),
            Ui.Card("System & recording sounds",
                SoundEventRow("Lock sound", "Played when locking the desktop or Vaultscreen.", "lock", _lockSoundBox),
                SoundEventRow("Unlock sound", "Played when unlocking into the desktop.", "unlock", _unlockSoundBox),
                SoundEventRow("Charging sound", "Played when the laptop charger is plugged in.", "charging", _chargingSoundBox),
                Ui.Row("Screen recording audio", "Which audio source is captured during screen recordings.", Ui.Buttons(recordingBox, applyRecording))),
            ariasphereCard,
            _status);
    }

    private (VoltrixProgressBar Slider, TextBlock Label) BuildPercentSlider(int initialValue, Func<int, Task> applyValue)
    {
        var slider = new VoltrixProgressBar
        {
            Maximum = 200, Value = initialValue, Width = 220, Height = 26,
            IsSeekable = true, Step = 1, ProgressStyle = VoltrixProgressStyle.Segments,
            ShowIndicator = false, BarHeight = 8,
            ProgressColor = AccentTheme.Accent, TrackColor = Color.Parse("#33FFFFFF"),
        };
        var valueLabel = Ui.Label($"{initialValue}%", 13, Ui.Accent, Avalonia.Media.FontWeight.SemiBold);
        var apply = Ui.Debounced<int>(220, applyValue);
        slider.PropertyChanged += (_, e) =>
        {
            if (e.Property != VoltrixProgressBar.ValueProperty) return;
            var value = (int)Math.Round(slider.Value);
            valueLabel.Text = $"{value}%";
            if (!_loading) apply(value);
        };
        return (slider, valueLabel);
    }

    private Border BuildAriasphereCard()
    {
        _afxEffects.Clear();
        _afxEngineState = Ui.Label("Checking engine...", 12, Ui.Muted);
        _afxEngineButton = Ui.Action("Open Ariasphere", async () =>
        {
            var state = await AriasphereControl.ReadStateAsync();
            if (state is null)
            {
                var start = await Shell.RunAsync("systemctl", "--user", "start", "voltrix-ariasphere.service");
                await Task.Delay(300);
                await RefreshAriasphereAsync();
                Ui.Report(_status!, start.Ok, start.Ok ? "Ariasphere engine started." : start.Message);
                return;
            }
            await Shell.RunAsync("vlt.afx", "open");
        });

        _afxPower = Ui.Toggle(false, async on => await SendAriasphereCommandAsync(on ? "POWER 1" : "POWER 0",
            on ? "DSP processing enabled." : "DSP processing bypassed."));

        _afxRoute = Ui.Toggle(false, async on =>
        {
            var result = await RouteAriasphereAsync(on);
            Ui.Report(_status!, result.Ok, result.Ok ? (on ? "System audio routed through Ariasphere." : "System audio restored to hardware output.") : result.Message);
            await OnShownAsync();
        });

        _afxPeakGuard = Ui.Toggle(true, async on => await SendAriasphereCommandAsync(on ? "PEAKGUARD 1" : "PEAKGUARD 0",
            on ? "Peak Guard enabled." : "Peak Guard disabled."));

        _afxPreset = new ComboBox { MinWidth = 200 };
        _afxPreset.SelectionChanged += async (_, _) =>
        {
            if (_loading || _afxPreset.SelectedIndex < 0 || _afxPreset.SelectedIndex >= _afxPresetNames.Count) return;
            var preset = _afxPresetNames[_afxPreset.SelectedIndex];
            await SendAriasphereCommandAsync($"PRESET {preset}", $"Preset changed to {preset}.");
        };

        _afxSaveButton = Ui.Action("Save Current", async () =>
            await SendAriasphereCommandAsync("SAVECURRENT", "Current preset saved."));
        _afxResetButton = Ui.Action("Reset", async () =>
            await SendAriasphereCommandAsync("RESET", "Preset reset to defaults."));

        var rows = new List<Control>
        {
            Ui.Row("DSP Engine", "PipeWire real-time audio processor.", Ui.Buttons(_afxEngineState, _afxEngineButton)),
            Ui.Row("DSP Processing", "Enable or bypass real-time Ariasphere audio effects.", _afxPower),
            Ui.Row("System FX Routing", "Route all desktop playback through Ariasphere.", _afxRoute),
            Ui.Row("Peak Guard", "Limit output peaks to prevent clipping.", _afxPeakGuard),
            Ui.Row("Preset", "Select or save the active .xafx EQ & effects profile.", Ui.Buttons(_afxPreset, _afxSaveButton, _afxResetButton)),
        };

        foreach (var (label, key, desc) in new (string Label, string Key, string Desc)[]
        {
            ("Clarity", "clarity", "Restore high-frequency vocal and instrument definition."),
            ("Ambience", "ambience", "Expand stereo room width and spatial depth."),
            ("Surround Sound", "surround", "Enhance virtual multichannel separation."),
            ("Dynamic Boost", "dynamic", "Tighten perceived loudness and punch."),
            ("Bass Boost", "bass", "Reinforce low-end sub and mid-bass warmth."),
        })
        {
            var slider = new VoltrixProgressBar
            {
                Maximum = 10, Value = 0, Width = 180, Height = 26,
                IsSeekable = true, Step = 1, ProgressStyle = VoltrixProgressStyle.Segments,
                ShowIndicator = false, BarHeight = 8,
                ProgressColor = AccentTheme.Accent, TrackColor = Color.Parse("#33FFFFFF"),
            };
            var valueLabel = Ui.Label("0/10", 13, Ui.Accent, Avalonia.Media.FontWeight.SemiBold);
            var apply = Ui.Debounced<int>(150, async val =>
                await SendAriasphereCommandAsync($"EFFECT {key} {val}", $"{label} set to {val}/10.", refreshAfter: false));
            slider.PropertyChanged += (_, e) =>
            {
                if (e.Property != VoltrixProgressBar.ValueProperty) return;
                var val = (int)Math.Round(slider.Value);
                valueLabel.Text = $"{val}/10";
                if (!_loading) apply(val);
            };
            _afxEffects.Add((key, slider, valueLabel));
            rows.Add(Ui.Row(label, desc, Ui.Buttons(slider, valueLabel)));
        }

        return Ui.Card("Ariasphere Settings", [.. rows]);
    }

    private async Task SendAriasphereCommandAsync(string command, string successMessage, bool refreshAfter = true)
    {
        var response = await AriasphereControl.QueryAsync(command);
        var ok = !string.IsNullOrWhiteSpace(response) && response.Contains("\"ok\":true", StringComparison.Ordinal);
        Ui.Report(_status!, ok, ok ? successMessage : "Ariasphere engine is unavailable.");
        if (ok && refreshAfter) await RefreshAriasphereAsync();
    }

    private async Task<CommandResult> RouteAriasphereAsync(bool enable)
    {
        if (Shell.Exists("vlt.afx"))
            return await Shell.RunAsync("vlt.afx", "route", enable ? "on" : "off");
        var target = enable ? "ariasphere_sink" : _afxOutputNode;
        if (string.IsNullOrWhiteSpace(target))
            return new CommandResult(1, "", "No hardware output sink available.");
        return await Shell.RunAsync("pactl", "set-default-sink", target);
    }

    public override async Task OnShownAsync()
    {
        if (_volume is null || _devices is null || _micVolume is null || _inputDevices is null) return;
        _loading = true;
        try
        {
            await RefreshVolumeNodeAsync("@DEFAULT_AUDIO_SINK@", _volume, _volumeValue!);
            await RefreshVolumeNodeAsync("@DEFAULT_AUDIO_SOURCE@", _micVolume, _micVolumeValue!);

            await RefreshAriasphereAsync();
            if (Shell.Exists("pactl"))
            {
                _defaultSink = (await Shell.RunAsync("pactl", "get-default-sink")).Output.Trim();
                var defaultSource = (await Shell.RunAsync("pactl", "get-default-source")).Output.Trim();
                var selectedSink = string.Equals(_defaultSink, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(_afxOutputNode)
                    ? _afxOutputNode
                    : _defaultSink;
                await PopulateDevicesAsync("sinks", _sinkNames, _devices, selectedSink, formatSinkDescription: true);
                await PopulateDevicesAsync("sources", _sourceNames, _inputDevices, defaultSource, formatSinkDescription: false);
                if (_sinkNames.Count == 0) Ui.Report(_status!, false, "No audio output devices were found.");
            }
            await RefreshEventSoundsAsync();
            RefreshRecordingAudio();
        }
        finally { _loading = false; }
    }

    private void RefreshRecordingAudio()
    {
        if (_recordingBox is null) return;
        var saved = "system";
        try
        {
            var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "recording.json");
            if (File.Exists(path))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("audio", out var audioProp) && audioProp.ValueKind == System.Text.Json.JsonValueKind.String)
                    saved = audioProp.GetString()?.Trim() ?? "system";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        var idx = Array.FindIndex(RecordingModes, m => string.Equals(m.Value, saved, StringComparison.OrdinalIgnoreCase));
        _recordingBox.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private async Task RefreshEventSoundsAsync()
    {
        var result = await Shell.Vlt("set", "audio", "status");
        if (!result.Ok) return;
        foreach (var line in result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("audio lock:", StringComparison.Ordinal) && _lockSoundBox is not null)
                _lockSoundBox.Text = line["audio lock:".Length..].Trim() is "none" ? "" : line["audio lock:".Length..].Trim();
            else if (line.StartsWith("audio unlock:", StringComparison.Ordinal) && _unlockSoundBox is not null)
                _unlockSoundBox.Text = line["audio unlock:".Length..].Trim() is "none" ? "" : line["audio unlock:".Length..].Trim();
            else if (line.StartsWith("audio charging:", StringComparison.Ordinal) && _chargingSoundBox is not null)
                _chargingSoundBox.Text = line["audio charging:".Length..].Trim() is "none" ? "" : line["audio charging:".Length..].Trim();
        }
    }

    private static async Task RefreshVolumeNodeAsync(string node, VoltrixProgressBar slider, TextBlock label)
    {
        int? level = null;
        if (node.Contains("SOURCE", StringComparison.Ordinal))
        {
            var source = await DefaultSourceAsync();
            if (source.Percent is { } percent) level = VoltrixVolume.FromPaPercent(percent, source.Base);
        }
        else
        {
            var output = await Shell.RunAsync("vlt.hardware", "audio-volume", "get");
            if (int.TryParse(output.Output.Split('\t')[0].Trim(), out var value)) level = value;
        }
        if (level is not { } shown) return;
        slider.Value = shown;
        label.Text = $"{shown}%";
    }

    /// <summary>The default microphone's current and 0 dB levels, as pactl percentages.</summary>
    private static async Task<(double? Percent, double Base)> DefaultSourceAsync()
    {
        var name = (await Shell.RunAsync("pactl", "get-default-source")).Output.Trim();
        var json = (await Shell.RunAsync("pactl", "-f", "json", "list", "sources")).Output;
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.GetProperty("name").GetString() != name) continue;
                var raw = item.GetProperty("volume").EnumerateObject().First().Value.GetProperty("value").GetDouble();
                return (raw * 100 / 65536, item.GetProperty("base_volume").GetProperty("value").GetDouble() * 100 / 65536);
            }
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException) { }
        return (null, 100);
    }

    private static bool IsPortConnected(string portName, string availability, string activePort)
    {
        if (portName is "analog-output-speaker" or "analog-input-internal-mic")
            return true;
        if (string.Equals(portName, activePort, StringComparison.Ordinal))
            return true;
        return !string.Equals(availability, "not available", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatPortLabel(string baseDescription, string portName, string portDescription, string availability, bool isInput)
    {
        var shortBase = baseDescription.Replace(" Analog Stereo", "", StringComparison.OrdinalIgnoreCase).Trim();
        var cleanPort = portName switch
        {
            "analog-output-speaker" => "Speakers",
            "analog-output-headphones" => "Headphones (3.5mm)",
            "analog-input-internal-mic" => "Internal Microphone",
            "analog-input-mic" or "analog-input-headset-mic" or "analog-input-headphone-mic" => "Microphone (3.5mm)",
            _ => string.IsNullOrWhiteSpace(portDescription) ? portName : portDescription
        };
        return string.IsNullOrWhiteSpace(shortBase) ? cleanPort : $"{shortBase} · {cleanPort}";
    }

    private static bool IsAriasphereAudioNode(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (string.Equals(name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
         || name.StartsWith("ariasphere_", StringComparison.OrdinalIgnoreCase));

    private static async Task PopulateDevicesAsync(string kind, List<string> names, ComboBox combo, string selected, bool formatSinkDescription)
    {
        names.Clear();
        combo.Items.Clear();
        var isInput = string.Equals(kind, "sources", StringComparison.OrdinalIgnoreCase);

        var jsonListing = await Shell.RunAsync("pactl", "-f", "json", "list", kind);
        if (jsonListing.Ok && !string.IsNullOrWhiteSpace(jsonListing.Output))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(jsonListing.Output);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        if (!item.TryGetProperty("name", out var nameNode)) continue;
                        var name = nameNode.GetString() ?? "";
                        if (name.Length == 0 || name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase) || IsAriasphereAudioNode(name)) continue;
                        var description = item.TryGetProperty("description", out var descNode) ? descNode.GetString() ?? name : name;
                        var activePort = item.TryGetProperty("active_port", out var activeNode) && activeNode.ValueKind == System.Text.Json.JsonValueKind.String
                            ? activeNode.GetString() ?? ""
                            : "";
                        var allPorts = new List<(string Name, string Desc, string Avail)>();
                        if (item.TryGetProperty("ports", out var portsNode) && portsNode.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach (var port in portsNode.EnumerateArray())
                            {
                                var pName = port.TryGetProperty("name", out var pn) ? pn.GetString() ?? "" : "";
                                if (pName.Length == 0) continue;
                                var pDesc = port.TryGetProperty("description", out var pd) ? pd.GetString() ?? pName : pName;
                                var pAvail = port.TryGetProperty("availability", out var pa) ? pa.GetString() ?? "" : "";
                                allPorts.Add((pName, pDesc, pAvail));
                            }
                        }

                        var visiblePorts = allPorts.Where(p => IsPortConnected(p.Name, p.Avail, activePort)).ToList();
                        if (allPorts.Count > 1 && visiblePorts.Count > 0)
                        {
                            foreach (var (pName, pDesc, pAvail) in visiblePorts)
                            {
                                var key = $"{name}::{pName}";
                                names.Add(key);
                                combo.Items.Add(FormatPortLabel(description, pName, pDesc, pAvail, isInput));
                                if (string.Equals(name, selected, StringComparison.Ordinal) && string.Equals(pName, activePort, StringComparison.Ordinal))
                                    combo.SelectedIndex = names.Count - 1;
                            }
                        }
                        else if (allPorts.Count == 0 || visiblePorts.Count > 0)
                        {
                            var label = formatSinkDescription && string.Equals(name, "ariasphere_sink", StringComparison.OrdinalIgnoreCase)
                                ? "Ariasphere (Virtual DSP)"
                                : description;
                            names.Add(name);
                            combo.Items.Add(label);
                            if (string.Equals(name, selected, StringComparison.Ordinal))
                                combo.SelectedIndex = names.Count - 1;
                        }
                    }
                    if (names.Count > 0) return;
                }
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { }
        }

        var listing = await Shell.RunAsync("pactl", "list", kind);
        string? fallbackName = null;
        foreach (var line in listing.Output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("Name: ", StringComparison.Ordinal))
            {
                fallbackName = trimmed[6..];
            }
            else if (trimmed.StartsWith("Description: ", StringComparison.Ordinal) && fallbackName is not null)
            {
                if (!fallbackName.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase) && !IsAriasphereAudioNode(fallbackName))
                {
                    var label = trimmed[13..];
                    names.Add(fallbackName);
                    combo.Items.Add(label);
                    if (fallbackName == selected) combo.SelectedIndex = names.Count - 1;
                }
                fallbackName = null;
            }
        }
    }

    private async Task RefreshAriasphereAsync()
    {
        if (_afxEngineState is null || _afxEngineButton is null || _afxPower is null || _afxRoute is null ||
            _afxPeakGuard is null || _afxPreset is null || _afxSaveButton is null || _afxResetButton is null) return;

        var wasLoading = _loading;
        _loading = true;
        try
        {
            var afx = await AriasphereControl.ReadStateAsync();
            var online = afx is not null;
            _afxEngineState.Text = online
                ? $"Running · {afx!.Preset}{(afx.Modified ? "*" : "")}"
                : "Offline (start service to control DSP)";
            _afxEngineState.Foreground = online ? Ui.Good : Ui.Muted;
            _afxEngineButton.Content = online ? "Open Ariasphere" : "Start Engine";

            foreach (var control in new Control[] { _afxPower, _afxRoute, _afxPeakGuard, _afxPreset, _afxSaveButton, _afxResetButton })
                control.IsEnabled = online;
            foreach (var (_, slider, _) in _afxEffects) slider.IsEnabled = online;

            if (afx is null) return;
            _afxOutputNode = afx.OutputNode;
            _afxPower.IsChecked = afx.Power;
            _afxRoute.IsChecked = string.Equals(_defaultSink, "ariasphere_sink", StringComparison.OrdinalIgnoreCase);
            _afxPeakGuard.IsChecked = afx.PeakGuard;

            _afxPresetNames.Clear();
            _afxPreset.Items.Clear();
            foreach (var preset in afx.Presets)
            {
                _afxPresetNames.Add(preset);
                _afxPreset.Items.Add(preset);
                if (string.Equals(preset, afx.Preset, StringComparison.OrdinalIgnoreCase))
                    _afxPreset.SelectedIndex = _afxPresetNames.Count - 1;
            }

            var effectMap = new Dictionary<string, double>
            {
                ["clarity"] = afx.Clarity,
                ["ambience"] = afx.Ambience,
                ["surround"] = afx.Surround,
                ["dynamic"] = afx.DynamicBoost,
                ["bass"] = afx.Bass,
            };
            foreach (var (key, slider, label) in _afxEffects)
            {
                var rounded = (int)Math.Round(effectMap.GetValueOrDefault(key));
                slider.Value = rounded;
                label.Text = $"{rounded}/10";
            }
        }
        finally { _loading = wasLoading; }
    }
}
