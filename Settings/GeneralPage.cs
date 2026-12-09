using System.Text.Json;
using Avalonia.Controls;

namespace Voltrix.Settings;

internal sealed class GeneralPage : SettingsPage
{
    public override string Key => "General";
    public override string Title => "General";
    public override string Description => "Desktop behaviour and maintenance for this Voltrix session.";
    public override string Icon => "Assets/icons/xoeris_home.svg";

    private static string ConfigPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "settings.json");

    private static bool IslandEnabled()
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(ConfigPath));
            return !document.RootElement.TryGetProperty("IslandEnabled", out var value) || value.GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return true; }
    }

    private static decimal SavedWindowGap()
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(ConfigPath)!, "display.json");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            if (document.RootElement.TryGetProperty("window_maximized", out var value) && value.TryGetInt32(out var gap)) return Math.Clamp(gap, 0, 200);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
        return 25;
    }

    private static (bool Is24h, bool UseSeconds, string CustomFormat) LoadTimePrefs()
    {
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(ConfigPath)!, "time.json");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            var is24h = !root.TryGetProperty("format", out var f) || !string.Equals(f.GetString(), "12h", StringComparison.OrdinalIgnoreCase);
            var useSeconds = !root.TryGetProperty("use_seconds", out var s) || s.GetBoolean();
            var custom = root.TryGetProperty("custom_format", out var c) && c.ValueKind == JsonValueKind.String ? (c.GetString() ?? "") : "";
            return (is24h, useSeconds, custom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (true, true, "");
        }
    }

    private static (int KeyboardIndex, int TouchpadIndex) LoadBuiltinInputPrefs()
    {
        static int ModeIndex(JsonElement root, string key)
        {
            if (!root.TryGetProperty(key, out var prop) || prop.ValueKind != JsonValueKind.String) return 0;
            return (prop.GetString() ?? "").Trim().ToLowerInvariant() switch
            {
                "disabled" or "disable" or "off" => 1,
                "force_disabled" or "force-disabled" or "force_disable" or "force-disable" or "force" => 2,
                _ => 0,
            };
        }
        try
        {
            var path = Path.Combine(Path.GetDirectoryName(ConfigPath)!, "input-devices.json");
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            return (ModeIndex(root, "builtin_keyboard"), ModeIndex(root, "builtin_touchpad"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (0, 0);
        }
    }

    private static async Task LoadBrowsers(ComboBox picker, TextBlock status)
    {
        var browsers = new Dictionary<string, string>();   // desktop id -> name; the user's entry shadows the system one
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var dir in new[] { Path.Combine(home, ".local/share/applications"), "/usr/local/share/applications", "/usr/share/applications",
                     Path.Combine(home, ".local/share/flatpak/exports/share/applications"), "/var/lib/flatpak/exports/share/applications" })
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var file in Directory.EnumerateFiles(dir, "*.desktop"))
            {
                try
                {
                    var entry = File.ReadLines(file).SkipWhile(l => l != "[Desktop Entry]").Skip(1).TakeWhile(l => !l.StartsWith('[')).ToList();
                    string Value(string key) => entry.FirstOrDefault(l => l.StartsWith(key + "="))?[(key.Length + 1)..] ?? "";
                    if (Value("MimeType").Split(';').Contains("x-scheme-handler/https") && Value("NoDisplay") != "true")
                        browsers.TryAdd(Path.GetFileName(file), Value("Name"));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        var ids = browsers.Keys.OrderBy(id => browsers[id], StringComparer.OrdinalIgnoreCase).ToList();
        picker.ItemsSource = ids.Select(id => browsers[id]).ToList();
        var current = await Shell.RunAsync("xdg-mime", "query", "default", "x-scheme-handler/https");
        picker.SelectedIndex = ids.IndexOf(current.Message.Trim());
        picker.SelectionChanged += async (_, _) =>
        {
            if (picker.SelectedIndex < 0) return;
            var id = ids[picker.SelectedIndex];
            var result = await Shell.RunAsync("xdg-mime", "default", id, "x-scheme-handler/http", "x-scheme-handler/https", "text/html", "application/xhtml+xml");
            Ui.Report(status, result.Ok, result.Ok ? $"{browsers[id]} is now the default browser." : result.Message);
        };
    }

    public override Control Build(Window owner)
    {
        var islandStatus = Ui.Status();
        var island = Ui.Toggle(IslandEnabled(), async on =>
        {
            var result = await Shell.Vlt("set", "island", on ? "enable" : "disable");
            Ui.Report(islandStatus, result.Ok, result.Ok ? (on ? "Island enabled." : "Island disabled.") : result.Message);
        });

        var maintenanceStatus = Ui.Status();
        var browserStatus = Ui.Status();
        var browserPicker = new ComboBox { MinWidth = 200 };
        _ = LoadBrowsers(browserPicker, browserStatus);
        var memoryStatus = Ui.Status();
        var memoryUsage = Ui.Line("", 12, Ui.Muted);
        // zram = compressed RAM swap (Windows' memory compression), swap file = Windows' page file. Without either a full
        // RAM made the kernel kill the biggest app (EffectCraft, 2026-11-24) instead of slowing down.
        string[] zramOptions = ["Off", "25%", "50%", "100%"];
        string[] swapOptions = ["Off", "8G", "16G", "32G"];
        var zramPicker = new ComboBox { MinWidth = 140, ItemsSource = zramOptions.Select(o => o == "Off" ? o : o + " of RAM").ToList() };
        var swapPicker = new ComboBox { MinWidth = 140, ItemsSource = swapOptions.Select(o => o == "Off" ? o : o.Replace("G", " GB")).ToList() };
        var memoryLoading = true;
        async Task RefreshMemory()
        {
            memoryLoading = true;
            var conf = "";
            try { conf = File.ReadAllText("/etc/systemd/zram-generator.conf"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            var size = System.Text.RegularExpressions.Regex.Match(conf, @"zram-size\s*=\s*(.+)").Groups[1].Value.Trim();
            zramPicker.SelectedIndex = size switch
            {
                "" => 0,
                "ram" => 3,
                _ when size.Contains("* 25 /") => 1,
                _ => 2,
            };
            long swapKib = 0;
            try
            {
                foreach (var line in File.ReadLines("/proc/swaps").Skip(1))
                {
                    var f = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length >= 3 && f[0] == "/swapfile") swapKib = long.Parse(f[2]);
                }
            }
            catch (Exception e) when (e is IOException or FormatException) { }
            var swapGib = (int)Math.Round(swapKib / 1048576.0);
            swapPicker.SelectedIndex = swapGib switch { 0 => 0, <= 8 => 1, <= 16 => 2, _ => 3 };
            var usage = await Shell.Vlt("get", "memory");
            memoryUsage.Text = usage.Ok ? usage.Output.Trim() : "";
            memoryLoading = false;
        }
        async Task ApplyMemory(string kind, string value, string label)
        {
            if (memoryLoading) return;
            Ui.Report(memoryStatus, true, $"Applying {label}...");
            var result = await Shell.RunAsync(TimeSpan.FromSeconds(120), "vlt", "set", "memory", kind, value.ToLowerInvariant());
            Ui.Report(memoryStatus, result.Ok, result.Ok ? $"{label} applied." : result.Message);
            await RefreshMemory();
        }
        zramPicker.SelectionChanged += async (_, _) =>
        {
            if (zramPicker.SelectedIndex >= 0) await ApplyMemory("zram", zramOptions[zramPicker.SelectedIndex], "Memory compression");
        };
        swapPicker.SelectionChanged += async (_, _) =>
        {
            if (swapPicker.SelectedIndex >= 0) await ApplyMemory("swapfile", swapOptions[swapPicker.SelectedIndex], "Swap file");
        };
        _ = RefreshMemory();
        var spacing = new NumericUpDown { Minimum = 0, Maximum = 200, Value = SavedWindowGap(), Increment = 1, FormatString = "0", Width = 120 };
        var spacingStatus = Ui.Status();

        var timeStatus = Ui.Status();
        var gmtOffsets = new ComboBox { MinWidth = 140 };
        for (var offset = -12; offset <= 14; offset++)
            gmtOffsets.Items.Add(offset >= 0 ? $"GMT+{offset}" : $"GMT{offset}");
        gmtOffsets.SelectedIndex = 19; // GMT+7 default selection

        var (saved24h, savedSeconds, savedCustomFormat) = LoadTimePrefs();
        var formatPicker = new ComboBox { MinWidth = 140 };
        formatPicker.Items.Add("24h");
        formatPicker.Items.Add("12h");
        formatPicker.SelectedIndex = saved24h ? 0 : 1;
        formatPicker.SelectionChanged += async (_, _) =>
        {
            var mode = formatPicker.SelectedItem?.ToString() ?? "24h";
            var result = await Shell.Vlt("set", "time", "format", mode);
            Ui.Report(timeStatus, result.Ok, result.Ok ? $"Time format set to {mode}." : result.Message);
        };
        var secondsToggle = Ui.Toggle(savedSeconds, async on =>
        {
            var result = await Shell.Vlt("set", "time", "use-seconds", on ? "enable" : "disable");
            Ui.Report(timeStatus, result.Ok, result.Ok ? (on ? "Clock seconds enabled." : "Clock seconds disabled.") : result.Message);
        });
        var customFormatBox = new TextBox { Text = savedCustomFormat, PlaceholderText = "e.g. HH:mm:ss", MinWidth = 170 };
        var applyCustomFormat = Ui.Action("Apply", async () =>
        {
            var fmt = customFormatBox.Text?.Trim() ?? "";
            if (fmt.Length == 0) { Ui.Report(timeStatus, false, "Enter a time format such as HH:mm:ss."); return; }
            var result = await Shell.Vlt("set", "time", "format", fmt);
            Ui.Report(timeStatus, result.Ok, result.Ok ? $"Time format set to \"{fmt}\"." : result.Message);
        }, primary: true);
        var resetCustomFormat = Ui.Action("Reset", async () =>
        {
            var result = await Shell.Vlt("set", "time", "format", "reset");
            if (result.Ok)
            {
                customFormatBox.Text = "";
                formatPicker.SelectedIndex = 0;
                secondsToggle.IsChecked = true;
            }
            Ui.Report(timeStatus, result.Ok, result.Ok ? "Time format reset to default." : result.Message);
        });

        var shortcutStatus = Ui.Status();
        Control ShortcutRow(string label, string desc, string target, string placeholder)
        {
            var box = new TextBox { Watermark = placeholder, MinWidth = 170 };
            var apply = Ui.Action("Apply", async () =>
            {
                var keys = box.Text?.Trim() ?? "";
                if (keys.Length == 0) { Ui.Report(shortcutStatus, false, "Enter a key combo such as Ctrl+Shift+P."); return; }
                var result = await Shell.Vlt("set", "shortcut", target, keys);
                Ui.Report(shortcutStatus, result.Ok, result.Ok ? $"{label} shortcut updated." : result.Message);
            }, primary: true);
            var reset = Ui.Action("Reset", async () =>
            {
                var result = await Shell.Vlt("set", "shortcut", target, "reset");
                if (result.Ok) box.Text = "";
                Ui.Report(shortcutStatus, result.Ok, result.Ok ? $"{label} shortcut reset." : result.Message);
            });
            return Ui.Row(label, desc, Ui.Buttons(box, apply, reset));
        }

        var inputStatus = Ui.Status();
        var (savedKbIdx, savedTpIdx) = LoadBuiltinInputPrefs();
        string[] kbActions = ["enable", "disable", "force-disable"];
        string[] tpActions = ["enable", "disable", "force-disable"];
        var kbPicker = new ComboBox
        {
            MinWidth = 220,
            ItemsSource = new[] { "Enabled", "Disabled (external keyboard)", "Force Disabled" },
            SelectedIndex = savedKbIdx,
        };
        var tpPicker = new ComboBox
        {
            MinWidth = 220,
            ItemsSource = new[] { "Enabled", "Disabled", "Force Disabled" },
            SelectedIndex = savedTpIdx,
        };
        kbPicker.SelectionChanged += async (_, _) =>
        {
            if (kbPicker.SelectedIndex < 0 || kbPicker.SelectedIndex >= kbActions.Length) return;
            var result = await Shell.Vlt("set", "keyboard", kbActions[kbPicker.SelectedIndex]);
            Ui.Report(inputStatus, result.Ok, result.Ok ? result.Output.Trim() : result.Message);
        };
        tpPicker.SelectionChanged += async (_, _) =>
        {
            if (tpPicker.SelectedIndex < 0 || tpPicker.SelectedIndex >= tpActions.Length) return;
            var result = await Shell.Vlt("set", "touchpad", tpActions[tpPicker.SelectedIndex]);
            Ui.Report(inputStatus, result.Ok, result.Ok ? result.Output.Trim() : result.Message);
        };

        return Ui.Page(
            Ui.Card("Desktop",
                Ui.Row("Island", "Keep the top Island available for quick controls, media and notifications.", island),
                islandStatus),
            Ui.Card("Built-in input",
                Ui.Row("Built-in keyboard", "Disable the laptop keyboard when an external keyboard is connected, or force-disable it unconditionally.", kbPicker),
                Ui.Row("Built-in touchpad", "Disable or force-disable the laptop touchpad without affecting external mice.", tpPicker),
                inputStatus),
            Ui.Card("Date & time",
                Ui.Row("Automatic time & timezone", "Enable NTP network time sync and auto-detect timezone.",
                    Ui.Action("Auto (NTP)", async () =>
                    {
                        var result = await Shell.Vlt("set", "time", "auto");
                        Ui.Report(timeStatus, result.Ok, result.Ok ? "Automatic NTP time & timezone enabled." : result.Message);
                    })),
                Ui.Row("Manual GMT offset", "Set system timezone by GMT/UTC offset (GMT-12 to GMT+14).",
                    Ui.Buttons(gmtOffsets, Ui.Action("Apply", async () =>
                    {
                        var val = gmtOffsets.SelectedItem?.ToString()?.ToLowerInvariant() ?? "gmt+0";
                        var result = await Shell.Vlt("set", "time", val);
                        Ui.Report(timeStatus, result.Ok, result.Ok ? $"Timezone set to {val.ToUpperInvariant()}." : result.Message);
                    }, primary: true))),
                Ui.Row("Clock format", "Choose 24-hour (24h) or 12-hour (12h) clock display.", formatPicker),
                Ui.Row("Show seconds", "Display seconds on the desktop and status clocks.", secondsToggle),
                Ui.Row("Custom time format", "Override clock format string (e.g. HH:mm:ss or hh:mm:ss tt).",
                    Ui.Buttons(customFormatBox, applyCustomFormat, resetCustomFormat)),
                timeStatus),
            Ui.Card("Shortcuts",
                ShortcutRow("Screenshot", "Capture immediately.", "screenshot", "e.g. Print"),
                ShortcutRow("Screenshot menu", "Open the screenshot options menu.", "screenshot-menu", "e.g. Ctrl+Shift+P"),
                ShortcutRow("Screen record", "Start or stop screen recording.", "screenrecord", "e.g. Ctrl+Alt+R"),
                ShortcutRow("Screen record menu", "Open the screen recording menu.", "screenrecord-menu", "e.g. Ctrl+Shift+R"),
                shortcutStatus),
            Ui.Card("Windows",
                Ui.Row("Maximized window gap", "Space in pixels left around maximized windows.",
                    Ui.Buttons(spacing, Ui.Action("Apply", async () =>
                    {
                        var result = await Shell.Vlt("set", "spacing", "window", "maximized", ((int)(spacing.Value ?? 25)).ToString());
                        Ui.Report(spacingStatus, result.Ok, result.Ok ? "Window gap applied." : result.Message);
                    }, primary: true))),
                spacingStatus),
            Ui.Card("Default apps",
                Ui.Row("Default browser", "Opens web links, including login links clicked in the terminal.", browserPicker),
                browserStatus),
            Ui.Card("Memory",
                Ui.Row("Memory compression (zram)", "Compresses memory that isn't in use so more fits in RAM, like Windows. When RAM fills up the system slows down instead of closing the biggest app.", zramPicker),
                Ui.Row("Swap file", "Space on the disk used after compressed memory runs out, like the Windows page file.", swapPicker),
                memoryUsage,
                memoryStatus),
            Ui.Card("Maintenance",
                Ui.Row("Rescan applications", "Refresh the application list used by the Dock and drawer.",
                    Ui.Action("Rescan", async () =>
                    {
                        var result = await Shell.Vlt("scan", "applications", "refresh");
                        Ui.Report(maintenanceStatus, result.Ok, result.Ok ? "Applications rescanned." : result.Message);
                    })),
                Ui.Row("Reload the system UI", "Starts a fresh Desktop next to the running one and swaps without a gap. Also reloads the keymap.",
                    Ui.Action("Reload", async () =>
                    {
                        var result = await Shell.Vlt("reload");
                        Ui.Report(maintenanceStatus, result.Ok, result.Ok ? "System UI reloaded." : result.Message);
                    })),
                Ui.Row("Restart Voltrix", "Restarts the Voltrix session (vlt restart). Unsaved work in open apps may be lost.", RestartSystemButton(maintenanceStatus)),
                maintenanceStatus));
    }

    /// <summary>Restarts the Voltrix session (`vlt restart`) on a second click within five seconds, so a stray click can't restart it.</summary>
    private static Button RestartSystemButton(TextBlock status)
    {
        var armed = false;
        Button? button = null;
        var disarm = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        disarm.Tick += (_, _) => { disarm.Stop(); armed = false; button!.Content = "Restart"; };
        button = Ui.Action("Restart", async () =>
        {
            if (!armed)
            {
                armed = true;
                button!.Content = "Click again to restart";
                disarm.Start();
                return;
            }
            disarm.Stop();
            armed = false;
            button!.Content = "Restart";
            var result = await Shell.Vlt("restart");
            if (!result.Ok) Ui.Report(status, false, result.Message);
        });
        return button;
    }
}
