using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Voltrix.Settings;

internal sealed class AppearancePage : SettingsPage
{
    public override string Key => "Appearance";
    public override string Title => "Appearance";
    public override string Description => "Wallpapers for the desktop, lock screen and session selector.";
    public override string Icon => "Assets/icons/xoeris_paint_board.svg";

    private static readonly (string Name, string Target)[] Targets =
    [
        ("Everywhere", "all"), ("Desktop", "desktop"), ("Lock screen", "lockscreen"), ("Session selector", "session")
    ];

    private static readonly (string Label, string Value)[] BlurModes =
    [
        ("Realtime", "realtime"), ("High", "high"), ("Balanced (default)", "balanced"), ("Wallpaper", "wallpaper"), ("Off", "off")
    ];

    private static readonly (string Label, string Value)[] BlurStyles =
    [
        ("Crystal (default)", "crystal"), ("Glass", "glass")
    ];

    private static readonly string[] Swatches = ["#0A0A0F", "#14141B", "#1E2A3A", "#2D1B3D", "#1F3A2E", "#3A1F24", "#FFC94A", "#E6E6EE"];

    private ComboBox? _target;
    private ComboBox? _blurBox;
    private ComboBox? _blurStyleBox;
    private TextBox? _cursorBox;
    private NumericUpDown? _cursorSize;
    private TextBox? _hex;
    private TextBox? _image;
    private TextBox? _video;
    private bool _loading;

    private static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix");

    public override Control Build(Window owner)
    {
        var target = new ComboBox();
        foreach (var (name, _) in Targets) target.Items.Add(name);
        target.SelectedIndex = 0;
        _target = target;
        target.SelectionChanged += (_, _) =>
        {
            if (_loading || target.SelectedIndex < 0 || target.SelectedIndex >= Targets.Length) return;
            SaveWallpaperTarget(Targets[target.SelectedIndex].Target);
            LoadWallpaperFields(Targets[target.SelectedIndex].Target);
        };
        string[] Prefix() => Targets[Math.Max(0, target.SelectedIndex)].Target switch
        {
            "all" => ["set", "wallpaper"],
            var t => ["set", t, "wallpaper"]
        };

        var status = Ui.Status();
        async Task Run(string success, params string[] tail)
        {
            var result = await Shell.Vlt([.. Prefix(), .. tail]);
            Ui.Report(status, result.Ok, result.Ok ? success : result.Message);
        }

        // Colour
        var hex = new TextBox { Text = "#14141B", Width = 120, MaxLength = 7, Watermark = "#RRGGBB" };
        _hex = hex;
        var swatchPanel = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var color in Swatches)
        {
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Color.Parse(color)), Margin = new Thickness(0, 0, 8, 8) };
            ToolTip.SetTip(swatch, color);
            swatch.Click += (_, _) => hex.Text = color;
            swatchPanel.Children.Add(swatch);
        }

        // Files
        var image = new TextBox { Watermark = "/path/to/image.png", MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch };
        var video = new TextBox { Watermark = "/path/to/video.mp4", MinWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch };
        _image = image;
        _video = video;

        async Task Browse(TextBox box, string title, params string[] patterns)
        {
            try
            {
                var start = File.Exists(box.Text ?? "") ? Path.GetDirectoryName(box.Text) : null;
                var chosen = await FilePicker.PickAsync(title, patterns, start: start);
                if (chosen is not null) box.Text = chosen;
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                Ui.Report(status, false, ex.Message);
            }
        }

        Grid FileRow(TextBox box, string pickerTitle, string[] patterns, string verb, string success)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
            grid.Children.Add(box);
            var browse = Ui.Action("Browse…", () => Browse(box, pickerTitle, patterns));
            Grid.SetColumn(browse, 1);
            grid.Children.Add(browse);
            var apply = Ui.Action("Apply", async () =>
            {
                var path = box.Text?.Trim() ?? "";
                if (!File.Exists(path)) { Ui.Report(status, false, "Choose an existing file first."); return; }
                await Run(success, verb, path);
            }, primary: true);
            Grid.SetColumn(apply, 2);
            grid.Children.Add(apply);
            return grid;
        }

        // Accent colour: written by `vlt set color accent`; every running Voltrix app follows it live.
        var accentStatus = Ui.Status();
        var accentHex = new TextBox { Text = Voltrix.Shared.AccentTheme.ToHex(Voltrix.Shared.AccentTheme.Accent), Width = 120, MaxLength = 7, Watermark = "#RRGGBB" };
        Voltrix.Shared.AccentTheme.Changed += () => accentHex.Text = Voltrix.Shared.AccentTheme.ToHex(Voltrix.Shared.AccentTheme.Accent);
        async Task SetAccent(string value)
        {
            var result = await Shell.Vlt("set", "color", "accent", value);
            Ui.Report(accentStatus, result.Ok, result.Ok ? (value == "reset" ? "Accent colour reset." : $"Accent colour set to {value.ToUpperInvariant()}.") : result.Message);
        }
        var accentSwatches = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var color in new[] { "#FFE600", "#FFC94A", "#FF8A3D", "#FF5A5F", "#FF6EC7", "#B07CFF", "#5B8CFF", "#34D1E8", "#4ADE80", "#E6E6EE" })
        {
            var swatch = new Button { Classes = { "swatch" }, Background = new SolidColorBrush(Color.Parse(color)), Margin = new Thickness(0, 0, 8, 8) };
            ToolTip.SetTip(swatch, color);
            swatch.Click += async (_, _) => await SetAccent(color);
            accentSwatches.Children.Add(swatch);
        }

        var effectsStatus = Ui.Status();
        var blurBox = new ComboBox { MinWidth = 170 };
        foreach (var (label, _) in BlurModes) blurBox.Items.Add(label);
        blurBox.SelectedIndex = 2;
        _blurBox = blurBox;
        var applyBlur = Ui.Action("Apply", async () =>
        {
            if (blurBox.SelectedIndex < 0) return;
            var (label, value) = BlurModes[blurBox.SelectedIndex];
            var result = await Shell.Vlt("set", "blur", value);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? $"Blur quality set to {label}." : result.Message);
        }, primary: true);

        var blurStyleBox = new ComboBox { MinWidth = 170 };
        foreach (var (label, _) in BlurStyles) blurStyleBox.Items.Add(label);
        blurStyleBox.SelectedIndex = 0;
        _blurStyleBox = blurStyleBox;
        var applyBlurStyle = Ui.Action("Apply", async () =>
        {
            if (blurStyleBox.SelectedIndex < 0) return;
            var (label, value) = BlurStyles[blurStyleBox.SelectedIndex];
            var result = await Shell.Vlt("set", "blur-style", value);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? $"Panel material set to {label}." : result.Message);
        }, primary: true);

        var themeBox = new ComboBox { MinWidth = 170 };
        themeBox.Items.Add("Sharped (Sci-Fi)");
        themeBox.Items.Add("Rounded");
        var savedThemePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "theme.json");
        themeBox.SelectedIndex = File.Exists(savedThemePath) && File.ReadAllText(savedThemePath).Contains("\"sharped\"") ? 0 : 1;
        var applyTheme = Ui.Action("Apply", async () =>
        {
            var value = themeBox.SelectedIndex == 1 ? "rounded" : "sharped";
            var label = themeBox.SelectedIndex == 1 ? "Rounded" : "Sharped";
            var result = await Shell.Vlt("set", "theme", value);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? $"Theme set to {label}." : result.Message);
        }, primary: true);

        var transitionBox = new ComboBox { MinWidth = 170 };
        transitionBox.Items.Add("Black Hole (default)");
        transitionBox.Items.Add("Slicer");
        transitionBox.Items.Add("Pixel Scan");
        string[] transitionValues = { "blackhole", "slicer", "pixelscan" };
        string[] transitionNames = { "Black Hole", "Slicer", "Pixel Scan" };
        var transitionPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "mode-transition.json");
        var transitionText = File.Exists(transitionPath) ? File.ReadAllText(transitionPath) : "";
        transitionBox.SelectedIndex = transitionText.Contains("\"slicer\"") ? 1 : transitionText.Contains("\"pixelscan\"") ? 2 : 0;
        var applyTransition = Ui.Action("Apply", async () =>
        {
            var choice = Math.Max(0, transitionBox.SelectedIndex);
            var result = await Shell.Vlt("set", "mode-transition", transitionValues[choice]);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? $"Mode Transition set to {transitionNames[choice]}." : result.Message);
        }, primary: true);

        var desktopBox = new ComboBox { MinWidth = 170 };
        string[] desktopValues = { "voltrix", "windows11", "macos" };
        desktopBox.Items.Add("Voltrix (default)");
        desktopBox.Items.Add("Windows 11 style");
        desktopBox.Items.Add("macOS style");
        var desktopPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix", "desktop-theme.json");
        var desktopText = File.Exists(desktopPath) ? File.ReadAllText(desktopPath) : "";
        desktopBox.SelectedIndex = desktopText.Contains("\"windows11\"") ? 1 : desktopText.Contains("\"macos\"") ? 2 : 0;
        var applyDesktop = Ui.Action("Apply", async () =>
        {
            var result = await Shell.Vlt("set", "desktop-theme", desktopValues[Math.Max(0, desktopBox.SelectedIndex)]);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? "Desktop theme changed." : result.Message);
        }, primary: true);

        var cursorBox = new TextBox { Watermark = "/path/to/cursor.xcurs", MinWidth = 180 };
        var cursorSize = new NumericUpDown { Minimum = 0.5m, Maximum = 4.0m, Increment = 0.25m, Value = 1.0m, FormatString = "0.00", Width = 120 };
        _cursorBox = cursorBox;
        _cursorSize = cursorSize;
        var cursorRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto"), ColumnSpacing = 8 };
        cursorRow.Children.Add(cursorBox);
        var browseCursor = Ui.Action("Browse…", () => Browse(cursorBox, "Choose a cursor theme", ["*.xcurs"]));
        var applyCursor = Ui.Action("Apply", async () =>
        {
            var path = cursorBox.Text?.Trim() ?? "";
            if (!File.Exists(path)) { Ui.Report(effectsStatus, false, "Choose an existing .xcurs file first."); return; }
            var result = await Shell.Vlt("set", "cursor", "theme", path);
            Ui.Report(effectsStatus, result.Ok, result.Ok ? "Cursor theme applied." : result.Message);
            if (result.Ok) LoadSavedState();
        }, primary: true);
        var resetCursor = Ui.Action("Reset", async () =>
        {
            var result = await Shell.Vlt("set", "cursor", "reset");
            Ui.Report(effectsStatus, result.Ok, result.Ok ? "Default cursor restored." : result.Message);
            if (result.Ok) LoadSavedState();
        });
        Grid.SetColumn(browseCursor, 1); cursorRow.Children.Add(browseCursor);
        Grid.SetColumn(applyCursor, 2); cursorRow.Children.Add(applyCursor);
        Grid.SetColumn(resetCursor, 3); cursorRow.Children.Add(resetCursor);

        LoadSavedState();

        return Ui.Page(
            Ui.Card("Effects & cursor",
                Ui.Row("Panel blur quality", "Choose how shell and app panels blur behind windows.", Ui.Buttons(blurBox, applyBlur)),
                Ui.Row("Panel material", "Crystal or Glass, for panels, menus, popups and dialogs.", Ui.Buttons(blurStyleBox, applyBlurStyle)),
                Ui.Row("Desktop theme", "Voltrix, a Windows 11 style taskbar, or a macOS style menu bar and dock.", Ui.Buttons(desktopBox, applyDesktop)),
                Ui.Row("Panel theme", "Switch between Sharped (Sci-Fi) and Rounded panel shapes.", Ui.Buttons(themeBox, applyTheme)),
                Ui.Row("Mode Transition", "The effect played when switching Mode-System.", Ui.Buttons(transitionBox, applyTransition)),
                Ui.Row("Cursor theme", "Apply a custom Xoeris .xcurs cursor theme or restore the default.", cursorRow),
                Ui.Row("Cursor scale", "Scale cursor size (e.g. 1.00 = default, 1.50 = 36px).",
                    Ui.Buttons(cursorSize, Ui.Action("Apply", async () =>
                    {
                        var val = (cursorSize.Value ?? 1.0m).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var result = await Shell.Vlt("set", "cursor", "size", val);
                        Ui.Report(effectsStatus, result.Ok, result.Ok ? $"Cursor scale set to {val}." : result.Message);
                    }, primary: true))),
                effectsStatus),
            Ui.Card("Accent colour",
                accentSwatches,
                Ui.Row("Custom accent", "Replaces the yellow accent in the desktop, lock screen, Settings, Filewave and XCU.",
                    Ui.Buttons(accentHex, Ui.Action("Apply", async () =>
                    {
                        var value = accentHex.Text?.Trim() ?? "";
                        if (!Voltrix.Shared.AccentTheme.TryParse(value, out _)) { Ui.Report(accentStatus, false, "Enter a colour like #FFC94A."); return; }
                        await SetAccent(value);
                    }, primary: true))),
                Ui.Row("Default accent", "Go back to each app's built-in yellow.", Ui.Action("Reset", () => SetAccent("reset"))),
                accentStatus),
            Ui.Card("Apply to",
                Ui.Row("Wallpaper target", "Choose which surface the changes below apply to.", target),
                status),
            Ui.Card("Solid colour",
                swatchPanel,
                Ui.Row("Custom colour", "A hex value such as #14141B.",
                    Ui.Buttons(hex, Ui.Action("Apply", async () =>
                    {
                        var value = hex.Text?.Trim() ?? "";
                        if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9A-Fa-f]{6}$")) { Ui.Report(status, false, "Enter a colour like #14141B."); return; }
                        await Run("Colour applied.", "color", value);
                    }, primary: true)))),
            Ui.Card("Picture",
                Ui.Label("Use an image file as the wallpaper.", 12, Ui.Muted),
                FileRow(image, "Images", ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"], "drawable", "Picture applied.")),
            Ui.Card("Live wallpaper",
                Ui.Label("Play a video file behind the desktop.", 12, Ui.Muted),
                FileRow(video, "Videos", ["*.mp4", "*.mkv", "*.webm", "*.mov", "*.gif"], "animation", "Live wallpaper applied."),
                Ui.Row("Playback", "Pause or resume the current live wallpaper.",
                    Ui.Action("Pause / resume", () => Run("Playback toggled.", "animation")))),
            Ui.Card("Restore",
                Ui.Row("Last choices", "Switch back to the last static or live wallpaper you used.",
                    Ui.Buttons(
                        Ui.Action("Last static", () => Run("Static wallpaper restored.", "static", "latest")),
                        Ui.Action("Last live", () => Run("Live wallpaper restored.", "live", "latest"))))));
    }

    public override Task OnShownAsync()
    {
        LoadSavedState();
        return Task.CompletedTask;
    }

    private void LoadSavedState()
    {
        _loading = true;
        try
        {
            var dir = ConfigDir;

            // Panel blur quality (~/.config/voltrix/blur.json)
            if (_blurBox is not null)
            {
                var level = ReadJsonString(Path.Combine(dir, "blur.json"), "level") ?? "balanced";
                var idx = Array.FindIndex(BlurModes, m => string.Equals(m.Value, level, StringComparison.OrdinalIgnoreCase));
                _blurBox.SelectedIndex = idx >= 0 ? idx : 2;
            }

            // Panel material (~/.config/voltrix/blur-style.json)
            if (_blurStyleBox is not null)
            {
                var style = ReadJsonString(Path.Combine(dir, "blur-style.json"), "style") ?? "crystal";
                var idx = Array.FindIndex(BlurStyles, s => string.Equals(s.Value, style, StringComparison.OrdinalIgnoreCase));
                _blurStyleBox.SelectedIndex = idx >= 0 ? idx : 0;
            }

            // Cursor theme & scale (~/.config/voltrix/cursor-state.json)
            if (_cursorBox is not null && _cursorSize is not null)
            {
                var cursorPath = Path.Combine(dir, "cursor-state.json");
                string? source = null;
                decimal scale = 1.0m;
                try
                {
                    if (File.Exists(cursorPath))
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(cursorPath));
                        if (doc.RootElement.TryGetProperty("active_theme_source", out var srcProp) && srcProp.ValueKind == JsonValueKind.String)
                            source = srcProp.GetString();
                        if (doc.RootElement.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetDecimal(out var px) && px > 0)
                            scale = Math.Clamp(Math.Round(px / 24m, 2), 0.5m, 4.0m);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                _cursorBox.Text = source ?? "";
                _cursorSize.Value = scale;
            }

            // Wallpaper target (~/.config/voltrix/settings.json -> WallpaperTarget)
            var savedTarget = ReadJsonString(Path.Combine(dir, "settings.json"), "WallpaperTarget") ?? "all";
            if (_target is not null)
            {
                var idx = Array.FindIndex(Targets, t => string.Equals(t.Target, savedTarget, StringComparison.OrdinalIgnoreCase));
                _target.SelectedIndex = idx >= 0 ? idx : 0;
                savedTarget = Targets[_target.SelectedIndex].Target;
            }

            LoadWallpaperFields(savedTarget);
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadWallpaperFields(string targetKey)
    {
        if (_hex is null || _image is null || _video is null) return;
        try
        {
            var dir = ConfigDir;
            void Take(JsonElement entry)
            {
                if (entry.ValueKind != JsonValueKind.Object) return;
                var mode = entry.TryGetProperty("mode", out var m) ? m.GetString() : null;
                var value = entry.TryGetProperty("value", out var x) ? x.GetString() : null;
                if (string.IsNullOrEmpty(value)) return;
                if (mode == "color") _hex.Text = value;
                else if (mode == "drawable") _image.Text = value;
                else if (mode == "animation") _video.Text = value;
            }

            var surface = targetKey is "lockscreen" or "session" ? targetKey : "desktop";
            var history = Path.Combine(dir, $"wallpaper-history-{surface}.json");
            if (File.Exists(history))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(history));
                foreach (var name in new[] { "static", "live" })
                    if (document.RootElement.TryGetProperty(name, out var entry)) Take(entry);
            }
            var current = surface == "desktop"
                ? Path.Combine(dir, "wallpaper.json")
                : Path.Combine(dir, $"{surface}-wallpaper.json");
            if (File.Exists(current))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(current));
                Take(document.RootElement);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static string? ReadJsonString(string path, string property)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty(property, out var prop) && prop.ValueKind == JsonValueKind.String)
                return prop.GetString()?.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    private static void SaveWallpaperTarget(string targetValue)
    {
        try
        {
            var dir = ConfigDir;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "settings.json");
            JsonObject obj;
            try
            {
                obj = File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? new JsonObject() : new JsonObject();
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                obj = new JsonObject();
            }
            obj["WallpaperTarget"] = targetValue;
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
