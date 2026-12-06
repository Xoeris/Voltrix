using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Media;

namespace VoltDsk;

/// <summary>Immutable descriptor for one of the 4 Mode-System environments.</summary>
public sealed record DesktopModeDefinition(
    string Id,
    int Index,
    string Label,
    string AccentHex,
    Color Color,
    Color ElectricOuter,
    Color ElectricInner,
    Color ElectricCore,
    string IconAsset,
    string DefaultWallpaperFile,
    string FallbackWallpaperColor,
    string[] DefaultPinHints);

/// <summary>
/// Manages the 3 isolated desktop Mode-System environments (Programming, Design, Gaming) inside
/// <c>~/.config/voltrix/modes/{mode}/</c> without changing the Linux user.
/// Supports independent per-monitor modes when multiple monitors are detected.
/// </summary>
public static class ModeSystemManager
{
    public const string ModeProgramming = "programming";
    public const string ModeDesign = "design";
    public const string ModeGaming = "gaming";

    public static readonly DesktopModeDefinition[] Modes =
    [
        new(
            Id: ModeProgramming,
            Index: 0,
            Label: "Programming",
            AccentHex: "#FFE600",
            Color: Color.Parse("#FFE600"),
            ElectricOuter: Color.FromRgb(0xFF, 0xB8, 0x00),
            ElectricInner: Color.FromRgb(0xFF, 0xEA, 0x7A),
            ElectricCore: Color.FromRgb(0xFF, 0xFE, 0xF0),
            IconAsset: "Assets/mode-system/xoeris_coding.svg",
            DefaultWallpaperFile: "wallpaper01.png",
            FallbackWallpaperColor: "#14110A",
            DefaultPinHints: ["code", "ide", "android-studio", "terminal", "nemo", "opera", "browser", "spotify"]),
        new(
            Id: ModeDesign,
            Index: 1,
            Label: "Work",
            AccentHex: "#3B82F6",
            Color: Color.Parse("#3B82F6"),
            ElectricOuter: Color.FromRgb(0x25, 0x63, 0xEB),
            ElectricInner: Color.FromRgb(0x93, 0xC5, 0xFD),
            ElectricCore: Color.FromRgb(0xEF, 0xF6, 0xFF),
            IconAsset: "Assets/mode-system/xoeris_work.svg",
            DefaultWallpaperFile: "wallpaper02.png",
            FallbackWallpaperColor: "#081224",
            DefaultPinHints: ["blender", "gimp", "inkscape", "krita", "figma", "browser", "opera", "filewave", "nemo", "settings"]),
        new(
            Id: ModeGaming,
            Index: 2,
            Label: "Gaming",
            AccentHex: "#EF4444",
            Color: Color.Parse("#EF4444"),
            ElectricOuter: Color.FromRgb(0xDC, 0x26, 0x26),
            ElectricInner: Color.FromRgb(0xFC, 0xA5, 0xA5),
            ElectricCore: Color.FromRgb(0xFF, 0xF5, 0xF5),
            IconAsset: "Assets/mode-system/xoeris_gaming.svg",
            DefaultWallpaperFile: "Alenabyte AI Desktop Wallpaper 05.png",
            FallbackWallpaperColor: "#1C0808",
            DefaultPinHints: ["steam", "lutris", "heroic", "discord", "browser", "opera", "chromium", "musify", "ariasphere", "settings"]),
    ];

    /// <summary>
    /// Every Voltrix config file that is owned per-mode. Intentionally excludes
    /// <c>accent.json</c> (all modes use the Global Accent Color; only the Mode-System icons are colored differently),
    /// <c>connectivity.json</c> (global Wi-Fi/Bluetooth).
    /// </summary>
    public static readonly string[] ScopedConfigFiles =
    [
        "wallpaper.json",
        "wallpaper-poster.png",
        "wallpaper-history-desktop.json",
        "lockscreen-wallpaper.json",
        "vaultscreen-wallpaper.json",
        "wallpaper-history-lockscreen.json",
        "wallpaper-history-vaultscreen.json",
        "wallpaper-history-session.json",
        "dock-pins.json",
        "dock-order.json",
        "fav-dock.json",
        "app-groups.json",
        "theme.json",
        "settings.json",
        "display.json",
        "display-scales.tsv",
        "display-rotations.tsv",
        "display-projection.conf",
        "blur.json",
        "blur-style.json",
        "cursor-state.json",
        "time.json",
        "shortcuts.tsv",
        "keymap.tsv",
        "device-keymap.tsv",
        "recording.json",
        "explorer.json",
        "explorer-tabs.json",
        "xcu-theme.json",
        "xcu-pinned-tabs.json",
        "profile.json",
    ];

    /// <summary>Config files copied as baseline settings when first initializing Work / Study modes.</summary>
    private static readonly string[] BaselineSettingsFiles =
    [
        "settings.json",
        "blur.json",
        "blur-style.json",
        "display.json",
        "display-scales.tsv",
        "display-rotations.tsv",
        "display-projection.conf",
        "cursor-state.json",
        "time.json",
        "shortcuts.tsv",
        "keymap.tsv",
        "device-keymap.tsv",
        "recording.json",
        "profile.json",
        "theme.json",
    ];

    private static readonly object Sync = new();
    private static readonly HashSet<int> RegisteredDisplays = [];
    private static readonly Dictionary<int, string> DisplayModes = [];
    private static string _currentMode = ModeProgramming;
    private static bool _initialized;

    public static bool IsMultiMonitor
    {
        get { lock (Sync) return RegisteredDisplays.Count > 1; }
    }

    public static void RegisterDisplay(int displayIndex)
    {
        lock (Sync)
        {
            RegisteredDisplays.Add(displayIndex);
            DisplayModes.TryAdd(displayIndex, _currentMode);
        }
    }

    public static void UnregisterDisplay(int displayIndex)
    {
        lock (Sync)
        {
            RegisteredDisplays.Remove(displayIndex);
        }
    }

    public static string CurrentModeId
    {
        get { lock (Sync) return _currentMode; }
    }

    public static DesktopModeDefinition CurrentMode => GetDefinition(CurrentModeId);

    public static string GetCurrentModeId(int displayIndex)
    {
        lock (Sync)
        {
            if (RegisteredDisplays.Count > 1 && DisplayModes.TryGetValue(displayIndex, out var modeId))
                return modeId;
            return _currentMode;
        }
    }

    public static DesktopModeDefinition GetCurrentMode(int displayIndex) => GetDefinition(GetCurrentModeId(displayIndex));

    /// <summary>Raised on all displays when a global mode switch finishes swapping configs on disk.</summary>
    public static event Action<DesktopModeDefinition>? ModeChanged;

    /// <summary>Raised when a mode switch finishes: displayIndex &gt;= 0 targets that monitor only; -1 targets all monitors.</summary>
    public static event Action<int, DesktopModeDefinition>? ModeChangedForDisplay;

    /// <summary>Raised on displays to coordinate the thunder+blackhole cinematic transition.</summary>
    public static event Action<DesktopModeDefinition, int, double, double>? TransitionRequested;

    public static string ConfigRoot
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var baseDir = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(baseDir, "voltrix");
        }
    }

    public static string ModesRoot => Path.Combine(ConfigRoot, "modes");
    public static string CurrentModePath => Path.Combine(ConfigRoot, "current-mode.json");
    public static string CustomModesPath => Path.Combine(ModesRoot, "modes-custom.json");
    public static string ModeDirectory(string modeId) => Path.Combine(ModesRoot, NormalizeId(modeId));

    private sealed class CustomModeRecord
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public string ColorHex { get; set; } = "#FFE600";
        public string IconAsset { get; set; } = "Assets/mode-system/xoeris_coding.svg";
    }

    private static List<DesktopModeDefinition>? _resolvedModes;
    public static event Action? ModesListChanged;

    public static IReadOnlyList<DesktopModeDefinition> AllModes
    {
        get
        {
            lock (Sync)
            {
                if (_resolvedModes is null) LoadCustomModesLocked();
                return _resolvedModes!.ToArray();
            }
        }
    }

    private static void LoadCustomModesLocked()
    {
        var list = Modes.ToList();
        try
        {
            if (File.Exists(CustomModesPath))
            {
                var records = JsonSerializer.Deserialize<List<CustomModeRecord>>(File.ReadAllText(CustomModesPath));
                if (records is not null)
                {
                    foreach (var rec in records)
                    {
                        if (string.IsNullOrWhiteSpace(rec.Id)) continue;
                        Color col;
                        try { col = Color.Parse(rec.ColorHex); } catch { col = Color.Parse("#FFE600"); }
                        var hex = $"#{col.R:X2}{col.G:X2}{col.B:X2}";
                        var icon = string.IsNullOrWhiteSpace(rec.IconAsset) ? "Assets/mode-system/xoeris_coding.svg" : rec.IconAsset;
                        var label = string.IsNullOrWhiteSpace(rec.Label) ? rec.Id : rec.Label.Trim();
                        var idx = list.FindIndex(m => m.Id.Equals(rec.Id, StringComparison.OrdinalIgnoreCase));
                        if (idx >= 0)
                        {
                            var baseDef = list[idx];
                            list[idx] = baseDef with
                            {
                                Label = label,
                                AccentHex = hex,
                                Color = col,
                                ElectricOuter = col,
                                IconAsset = icon
                            };
                        }
                        else
                        {
                            list.Add(new DesktopModeDefinition(
                                Id: rec.Id.Trim().ToLowerInvariant(),
                                Index: list.Count,
                                Label: label,
                                AccentHex: hex,
                                Color: col,
                                ElectricOuter: col,
                                ElectricInner: Color.FromRgb((byte)Math.Min(255, col.R + 60), (byte)Math.Min(255, col.G + 60), (byte)Math.Min(255, col.B + 60)),
                                ElectricCore: Color.FromRgb(0xF8, 0xFA, 0xFC),
                                IconAsset: icon,
                                DefaultWallpaperFile: list[0].DefaultWallpaperFile,
                                FallbackWallpaperColor: "#101218",
                                DefaultPinHints: Array.Empty<string>()));
                        }
                    }
                }
            }
        }
        catch { }
        _resolvedModes = list;
    }

    private static void SaveCustomModesLocked()
    {
        if (_resolvedModes is null) return;
        try
        {
            Directory.CreateDirectory(ModesRoot);
            var records = _resolvedModes.Select(m => new CustomModeRecord
            {
                Id = m.Id,
                Label = m.Label,
                ColorHex = $"#{m.Color.R:X2}{m.Color.G:X2}{m.Color.B:X2}",
                IconAsset = m.IconAsset
            }).ToList();
            File.WriteAllText(CustomModesPath, JsonSerializer.Serialize(records, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public static DesktopModeDefinition UpdateMode(string id, string? displayName = null, string? iconAsset = null, Color? color = null)
    {
        DesktopModeDefinition updated;
        lock (Sync)
        {
            if (_resolvedModes is null) LoadCustomModesLocked();
            var idx = _resolvedModes!.FindIndex(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (idx < 0) idx = 0;
            var cur = _resolvedModes[idx];
            var col = color ?? cur.Color;
            updated = cur with
            {
                Label = !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : cur.Label,
                AccentHex = $"#{col.R:X2}{col.G:X2}{col.B:X2}",
                IconAsset = !string.IsNullOrWhiteSpace(iconAsset) ? iconAsset : cur.IconAsset,
                Color = col,
                ElectricOuter = col
            };
            _resolvedModes[idx] = updated;
            SaveCustomModesLocked();
        }
        ModesListChanged?.Invoke();
        return updated;
    }

    public static DesktopModeDefinition AddMode(string displayName, string iconAsset, Color color)
    {
        DesktopModeDefinition created;
        lock (Sync)
        {
            if (_resolvedModes is null) LoadCustomModesLocked();
            var baseSlug = new string((displayName ?? "custom").Trim().ToLowerInvariant()
                .Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
            if (string.IsNullOrWhiteSpace(baseSlug)) baseSlug = "mode";
            var slug = baseSlug;
            int n = 2;
            while (_resolvedModes!.Any(m => m.Id.Equals(slug, StringComparison.OrdinalIgnoreCase)))
                slug = $"{baseSlug}-{n++}";

            created = new DesktopModeDefinition(
                Id: slug,
                Index: _resolvedModes.Count,
                Label: string.IsNullOrWhiteSpace(displayName) ? "Custom Mode" : displayName.Trim(),
                AccentHex: $"#{color.R:X2}{color.G:X2}{color.B:X2}",
                Color: color,
                ElectricOuter: color,
                ElectricInner: Color.FromRgb((byte)Math.Min(255, color.R + 60), (byte)Math.Min(255, color.G + 60), (byte)Math.Min(255, color.B + 60)),
                ElectricCore: Color.FromRgb(0xF8, 0xFA, 0xFC),
                IconAsset: string.IsNullOrWhiteSpace(iconAsset) ? "Assets/mode-system/xoeris_coding.svg" : iconAsset,
                DefaultWallpaperFile: _resolvedModes[0].DefaultWallpaperFile,
                FallbackWallpaperColor: "#101218",
                DefaultPinHints: Array.Empty<string>());
            _resolvedModes.Add(created);
            Directory.CreateDirectory(Path.Combine(ModesRoot, slug));
            SaveCustomModesLocked();
        }
        ModesListChanged?.Invoke();
        return created;
    }

    public static bool IsBuiltIn(string id) => Modes.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Removes a custom mode from the list. Its settings folder is kept on disk; built-in modes cannot be deleted.</summary>
    public static bool DeleteMode(string id)
    {
        if (IsBuiltIn(id)) return false;
        lock (Sync)
        {
            if (_resolvedModes is null) LoadCustomModesLocked();
            if (_resolvedModes!.RemoveAll(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) == 0) return false;
            SaveCustomModesLocked();
        }
        if (CurrentModeId.Equals(id, StringComparison.OrdinalIgnoreCase)) SwitchMode(Modes[0].Id);
        ModesListChanged?.Invoke();
        return true;
    }

    public static DesktopModeDefinition GetDefinition(string? modeId)
    {
        var list = AllModes;
        if (!string.IsNullOrWhiteSpace(modeId))
        {
            var raw = modeId.Trim();
            var direct = list.FirstOrDefault(m => m.Id.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (direct is not null) return direct;
        }
        var id = NormalizeId(modeId);
        return list.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? list[0];
    }

    public static DesktopModeDefinition GetDefinitionByIndex(int index)
    {
        var list = AllModes;
        return index >= 0 && index < list.Count ? list[index] : list[0];
    }

    public static string NormalizeId(string? modeId)
    {
        if (string.IsNullOrWhiteSpace(modeId)) return ModeProgramming;
        var norm = modeId.Trim().ToLowerInvariant();
        if (norm is ModeProgramming or "0" or "coding" or "code") return ModeProgramming;
        if (norm is ModeDesign or "1" or "design-mode" or "work" or "work-mode") return ModeDesign;
        if (norm is ModeGaming or "2" or "3" or "game" or "study" or "gaming-mode") return ModeGaming;
        lock (Sync)
        {
            if (_resolvedModes is null) LoadCustomModesLocked();
            if (_resolvedModes!.Any(m => m.Id.Equals(norm, StringComparison.OrdinalIgnoreCase)))
                return norm;
        }
        return ModeProgramming;
    }

    public static void RequestTransition(DesktopModeDefinition target, int sourceDisplayIndex, double iconCenterX, double iconCenterY)
    {
        TransitionRequested?.Invoke(target, sourceDisplayIndex, iconCenterX, iconCenterY);
    }

    /// <summary>
    /// Ensures <c>~/.config/voltrix/modes/{programming,design,work,gaming}</c> and <c>current-mode.json</c> exist.
    /// The existing live Voltrix config seeds Programming mode untouched so the user never loses any setup.
    /// </summary>
    public static void EnsureInitialized(IReadOnlyList<(string Id, string Name)>? availableApps = null)
    {
        lock (Sync)
        {
            Directory.CreateDirectory(ConfigRoot);
            Directory.CreateDirectory(ModesRoot);

            // Migrate legacy "study" mode directory to "gaming" seamlessly if present.
            var legacyStudyDir = Path.Combine(ModesRoot, "study");
            var gamingDir = ModeDirectory(ModeGaming);
            if (Directory.Exists(legacyStudyDir) && !Directory.Exists(gamingDir))
            {
                try { Directory.Move(legacyStudyDir, gamingDir); } catch { }
            }

            var storedMode = ReadStoredModeId();
            _currentMode = storedMode ?? ModeProgramming;

            var progDir = ModeDirectory(ModeProgramming);
            if (!Directory.Exists(progDir) || !File.Exists(Path.Combine(progDir, ".seeded")))
            {
                // Preserve the user's existing desktop setup verbatim as Programming mode.
                SnapshotLiveToModeLocked(ModeProgramming);
                MarkSeeded(progDir);
            }

            foreach (var def in Modes)
            {
                var dir = ModeDirectory(def.Id);
                // Ensure stale per-mode global files from older builds never override Global Accent Color or Audio preferences.
                foreach (var staleName in new[] { "accent.json", "audio-events.json", "audio-selection.json", "audio-default-volumes.json", "audio-device-volumes.json" })
                {
                    var stalePath = Path.Combine(dir, staleName);
                    try { if (File.Exists(stalePath)) File.Delete(stalePath); } catch { }
                }

                if (def.Id == ModeProgramming) continue;
                if (!Directory.Exists(dir) || !File.Exists(Path.Combine(dir, ".seeded")))
                {
                    SeedFreshModeLocked(def, availableApps);
                    MarkSeeded(dir);
                }
            }

            // The live files are the current mode's newest state: its profile is only saved on a mode switch,
            // so restoring it at startup would undo every setting changed since then.
            if (storedMode is null)
                WriteCurrentModeLocked(_currentMode);
            else
                SyncEverywhereWallpapersLocked();

            _initialized = true;
        }
        SendCompositorModeRequest(CurrentMode.Index);
    }

    /// <summary>
    /// Atomically snapshots the outgoing mode's live files, restores the target mode's files into
    /// <c>~/.config/voltrix/</c>, updates <c>current-mode.json</c>, tells the compositor to swap
    /// mode workspaces/windows, and notifies all Shell windows to reload live state.
    /// </summary>
    public static DesktopModeDefinition SwitchMode(string targetModeId, IReadOnlyList<(string Id, string Name)>? availableApps = null)
    {
        DesktopModeDefinition target;
        bool wallpaperAnimationChanged;
        bool keymapChanged;
        bool cursorChanged;

        lock (Sync)
        {
            if (!_initialized) EnsureInitialized(availableApps);
            target = GetDefinition(targetModeId);
            if (target.Id.Equals(_currentMode, StringComparison.OrdinalIgnoreCase))
                return target;

            var previousMode = _currentMode;
            var oldWallpaperMode = ReadWallpaperMode(Path.Combine(ConfigRoot, "wallpaper.json"));
            var oldKeymap = ReadFileTextSafe(Path.Combine(ConfigRoot, "keymap.tsv"));
            var oldCursor = ReadFileTextSafe(Path.Combine(ConfigRoot, "cursor-state.json"));

            // 1. Save all live adjustments made in the outgoing mode back into its profile folder.
            SnapshotLiveToModeLocked(previousMode);

            // 2. Restore the target mode's complete configuration set into ~/.config/voltrix/.
            RestoreModeToLiveLocked(target.Id);

            // 3. Persist active mode pointer.
            _currentMode = target.Id;
            WriteCurrentModeLocked(target.Id);

            var newWallpaperMode = ReadWallpaperMode(Path.Combine(ConfigRoot, "wallpaper.json"));
            var newWallpaperValue = ReadWallpaperValue(Path.Combine(ConfigRoot, "wallpaper.json"));
            wallpaperAnimationChanged = oldWallpaperMode == "animation" || newWallpaperMode == "animation";
            keymapChanged = oldKeymap != ReadFileTextSafe(Path.Combine(ConfigRoot, "keymap.tsv"));
            cursorChanged = oldCursor != ReadFileTextSafe(Path.Combine(ConfigRoot, "cursor-state.json"));

            // 5. If either outgoing or incoming mode uses a live video wallpaper (mpvpaper), sync it via vlt.hardware.
            if (wallpaperAnimationChanged)
                SyncLiveWallpaperInBackground(newWallpaperMode, newWallpaperValue);
        }

        // 4. Ask compositor to swap per-mode workspaces/windows immediately behind the blackhole.
        SendCompositorModeRequest(target.Index);

        if (keymapChanged) SendCompositorCommand("reload-keymap");
        if (cursorChanged) SendCompositorCommand("reload-cursor");

        // 6. Notify all MainWindow displays to reload wallpaper, accent, Dock, FavDock, Drawer, Settings.
        ModeChanged?.Invoke(target);
        ModeChangedForDisplay?.Invoke(-1, target);
        return target;
    }

    /// <summary>
    /// Switches Mode-System for a specific monitor when multiple monitors are detected,
    /// or globally when running on a single monitor.
    /// </summary>
    public static DesktopModeDefinition SwitchModeForDisplay(
        int displayIndex,
        string targetModeId,
        IReadOnlyList<(string Id, string Name)>? availableApps = null)
    {
        if (!IsMultiMonitor)
            return SwitchMode(targetModeId, availableApps);

        DesktopModeDefinition target;
        bool isPrimary;
        bool wallpaperAnimationChanged = false;
        bool keymapChanged = false;
        bool cursorChanged = false;

        lock (Sync)
        {
            if (!_initialized) EnsureInitialized(availableApps);
            target = GetDefinition(targetModeId);
            var previousMode = DisplayModes.TryGetValue(displayIndex, out var prev) ? prev : _currentMode;
            if (target.Id.Equals(previousMode, StringComparison.OrdinalIgnoreCase))
                return target;

            DisplayModes[displayIndex] = target.Id;
            isPrimary = displayIndex == 0;
            if (isPrimary)
            {
                var oldWallpaperMode = ReadWallpaperMode(Path.Combine(ConfigRoot, "wallpaper.json"));
                var oldKeymap = ReadFileTextSafe(Path.Combine(ConfigRoot, "keymap.tsv"));
                var oldCursor = ReadFileTextSafe(Path.Combine(ConfigRoot, "cursor-state.json"));

                SnapshotLiveToModeLocked(_currentMode);
                RestoreModeToLiveLocked(target.Id);
                _currentMode = target.Id;
                WriteCurrentModeLocked(target.Id);

                var newWallpaperMode = ReadWallpaperMode(Path.Combine(ConfigRoot, "wallpaper.json"));
                var newWallpaperValue = ReadWallpaperValue(Path.Combine(ConfigRoot, "wallpaper.json"));
                wallpaperAnimationChanged = oldWallpaperMode == "animation" || newWallpaperMode == "animation";
                keymapChanged = oldKeymap != ReadFileTextSafe(Path.Combine(ConfigRoot, "keymap.tsv"));
                cursorChanged = oldCursor != ReadFileTextSafe(Path.Combine(ConfigRoot, "cursor-state.json"));
                if (wallpaperAnimationChanged)
                    SyncLiveWallpaperInBackground(newWallpaperMode, newWallpaperValue);
            }
            if (!isPrimary)
                WriteCurrentModeLocked(_currentMode);
        }

        SendCompositorModeRequest(target.Index, displayIndex);
        if (isPrimary)
        {
            if (keymapChanged) SendCompositorCommand("reload-keymap");
            if (cursorChanged) SendCompositorCommand("reload-cursor");
        }
        ModeChangedForDisplay?.Invoke(displayIndex, target);
        return target;
    }

    private static string? ReadStoredModeId()
    {
        try
        {
            if (!File.Exists(CurrentModePath)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(CurrentModePath));
            if (doc.RootElement.TryGetProperty("displays", out var displays) && displays.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in displays.EnumerateObject())
                {
                    if (int.TryParse(prop.Name, out var disp) && prop.Value.ValueKind == JsonValueKind.String)
                        DisplayModes[disp] = NormalizeId(prop.Value.GetString());
                }
            }
            if (doc.RootElement.TryGetProperty("mode", out var value) && value.ValueKind == JsonValueKind.String)
                return NormalizeId(value.GetString());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return null;
    }

    private static void WriteCurrentModeLocked(string modeId)
    {
        try
        {
            Directory.CreateDirectory(ConfigRoot);
            var tmp = CurrentModePath + ".tmp";
            var displays = new Dictionary<string, string>();
            foreach (var kv in DisplayModes)
                displays[kv.Key.ToString()] = NormalizeId(kv.Value);
            displays["0"] = NormalizeId(modeId);
            File.WriteAllText(tmp, JsonSerializer.Serialize(new
            {
                mode = modeId,
                displays,
                updated_utc = DateTime.UtcNow.ToString("O")
            }) + "\n");
            File.Move(tmp, CurrentModePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void MarkSeeded(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, ".seeded"), "1\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SnapshotLiveToModeLocked(string modeId)
    {
        var destDir = ModeDirectory(modeId);
        Directory.CreateDirectory(destDir);

        foreach (var fileName in ScopedConfigFiles)
        {
            var src = Path.Combine(ConfigRoot, fileName);
            var dst = Path.Combine(destDir, fileName);
            CopyOrRemoveFile(src, dst);
        }

        SyncDirectory(Path.Combine(ConfigRoot, "app-themes"), Path.Combine(destDir, "app-themes"));
        CopyOrRemoveFile(Path.Combine(ConfigRoot, "session-wallpaper", "config.json"), Path.Combine(destDir, "session-wallpaper-config.json"));
    }

    private static void RestoreModeToLiveLocked(string modeId)
    {
        var srcDir = ModeDirectory(modeId);
        if (!Directory.Exists(srcDir)) return;

        foreach (var fileName in ScopedConfigFiles)
        {
            var src = Path.Combine(srcDir, fileName);
            var dst = Path.Combine(ConfigRoot, fileName);
            CopyOrRemoveFile(src, dst);
        }

        SyncDirectory(Path.Combine(srcDir, "app-themes"), Path.Combine(ConfigRoot, "app-themes"));
        var savedSessionWp = Path.Combine(srcDir, "session-wallpaper-config.json");
        if (File.Exists(savedSessionWp))
            CopyAtomic(savedSessionWp, Path.Combine(ConfigRoot, "session-wallpaper", "config.json"));

        SyncEverywhereWallpapersLocked();
    }

    /// <summary>
    /// When WallpaperTarget is "all" (Everywhere), keep Lockscreen, Vaulter, and Manager (Session Selector)
    /// synced to the active Mode-System's desktop wallpaper.json.
    /// </summary>
    private static void SyncEverywhereWallpapersLocked()
    {
        try
        {
            var target = "all";
            var settingsPath = Path.Combine(ConfigRoot, "settings.json");
            if (File.Exists(settingsPath))
            {
                using var sdoc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (sdoc.RootElement.TryGetProperty("WallpaperTarget", out var tp) && tp.ValueKind == JsonValueKind.String)
                    target = tp.GetString()?.Trim().ToLowerInvariant() ?? "all";
            }
            if (target != "all") return;

            var wpPath = Path.Combine(ConfigRoot, "wallpaper.json");
            if (!File.Exists(wpPath)) return;
            using var wdoc = JsonDocument.Parse(File.ReadAllText(wpPath));
            var mode = wdoc.RootElement.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "" : "";
            var value = wdoc.RootElement.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            var paused = wdoc.RootElement.TryGetProperty("paused", out var p) && p.ValueKind == JsonValueKind.True;
            if (string.IsNullOrWhiteSpace(mode) || string.IsNullOrWhiteSpace(value)) return;

            var payload = JsonSerializer.Serialize(new { mode, value, paused }) + "\n";
            WriteAtomicText(Path.Combine(ConfigRoot, "lockscreen-wallpaper.json"), payload);
            WriteAtomicText(Path.Combine(ConfigRoot, "vaultscreen-wallpaper.json"), payload);
            WriteAtomicText(Path.Combine(ConfigRoot, "session-wallpaper", "config.json"), payload);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static void SeedFreshModeLocked(DesktopModeDefinition def, IReadOnlyList<(string Id, string Name)>? availableApps)
    {
        var dir = ModeDirectory(def.Id);
        Directory.CreateDirectory(dir);

        // Copy baseline non-personalization settings so display/audio/input stay comfortable on first switch.
        foreach (var fileName in BaselineSettingsFiles)
        {
            var src = Path.Combine(ConfigRoot, fileName);
            if (File.Exists(src))
                CopyAtomic(src, Path.Combine(dir, fileName));
        }
        SyncDirectory(Path.Combine(ConfigRoot, "app-themes"), Path.Combine(dir, "app-themes"));

        // Distinct mode wallpaper (picks from ~/Wallpapers/Static/ if present, otherwise rich dark tint).
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var staticWp = Path.Combine(home, "Wallpapers", "Static", def.DefaultWallpaperFile);
        var fallbackWp = Path.Combine(home, "Wallpapers", def.DefaultWallpaperFile);
        string wallpaperJson;
        if (File.Exists(staticWp))
        {
            wallpaperJson = JsonSerializer.Serialize(new { mode = "drawable", value = staticWp, render_path = staticWp });
        }
        else if (File.Exists(fallbackWp))
        {
            wallpaperJson = JsonSerializer.Serialize(new { mode = "drawable", value = fallbackWp, render_path = fallbackWp });
        }
        else
        {
            wallpaperJson = JsonSerializer.Serialize(new { mode = "color", value = def.FallbackWallpaperColor });
        }
        WriteAtomicText(Path.Combine(dir, "wallpaper.json"), wallpaperJson + "\n");

        // Curated per-mode Dock pins from currently installed apps.
        var pins = new List<string>();
        if (availableApps is { Count: > 0 })
        {
            foreach (var hint in def.DefaultPinHints)
            {
                var found = false;
                string matchId = "";
                foreach (var app in availableApps)
                {
                    if (app.Id.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                        app.Name.Contains(hint, StringComparison.OrdinalIgnoreCase))
                    {
                        found = true;
                        matchId = app.Id;
                        break;
                    }
                }
                if (found && !pins.Contains(matchId, StringComparer.OrdinalIgnoreCase))
                    pins.Add(matchId);
                if (pins.Count >= 6) break;
            }
        }
        if (pins.Count == 0)
        {
            pins.AddRange(["voltrix-settings.desktop", "voltrix-terminal.desktop"]);
        }
        WriteAtomicText(Path.Combine(dir, "dock-pins.json"), JsonSerializer.Serialize(pins));
        WriteAtomicText(Path.Combine(dir, "dock-order.json"), JsonSerializer.Serialize(pins));
        WriteAtomicText(Path.Combine(dir, "fav-dock.json"), "[]");
    }

    private static void CopyOrRemoveFile(string src, string dst)
    {
        try
        {
            if (File.Exists(src))
                CopyAtomic(src, dst);
            else if (File.Exists(dst))
                File.Delete(dst);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void CopyAtomic(string src, string dst)
    {
        var dir = Path.GetDirectoryName(dst);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = dst + ".mode.tmp";
        File.Copy(src, tmp, overwrite: true);
        File.Move(tmp, dst, overwrite: true);
    }

    private static void WriteAtomicText(string dst, string text)
    {
        try
        {
            var dir = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = dst + ".mode.tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, dst, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SyncDirectory(string srcDir, string dstDir)
    {
        try
        {
            if (!Directory.Exists(srcDir))
            {
                if (Directory.Exists(dstDir))
                {
                    foreach (var file in Directory.EnumerateFiles(dstDir, "*.json"))
                        try { File.Delete(file); } catch { }
                }
                return;
            }
            Directory.CreateDirectory(dstDir);
            var keep = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(srcDir, "*.json"))
            {
                var name = Path.GetFileName(file);
                keep.Add(name);
                CopyAtomic(file, Path.Combine(dstDir, name));
            }
            foreach (var existing in Directory.EnumerateFiles(dstDir, "*.json"))
            {
                if (!keep.Contains(Path.GetFileName(existing)))
                    try { File.Delete(existing); } catch { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static string ReadWallpaperMode(string path)
    {
        try
        {
            if (!File.Exists(path)) return "static";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String)
                return mode.GetString() ?? "static";
        }
        catch { }
        return "static";
    }

    private static string ReadWallpaperValue(string path)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        }
        catch { }
        return "";
    }

    private static string ReadFileTextSafe(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : ""; }
        catch { return ""; }
    }

    private static void SendCompositorModeRequest(int modeIndex, int? displayIndex = null)
    {
        var directory = Environment.GetEnvironmentVariable("VOLTRIX_FRAME_ASSET_DIR");
        if (string.IsNullOrWhiteSpace(directory)) return;
        try
        {
            var fileName = displayIndex.HasValue ? $"mode-request-{displayIndex.Value}" : "mode-request";
            var path = Path.Combine(directory, fileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, $"switch {modeIndex}");
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void SendCompositorCommand(string command)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var socketPath = Environment.GetEnvironmentVariable("VOLTRIX_LOCK_SOCKET");
                if (string.IsNullOrWhiteSpace(socketPath))
                {
                    var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
                    if (!string.IsNullOrWhiteSpace(runtime))
                    {
                        socketPath = Directory.EnumerateFiles(runtime, "voltrix-lock-*.sock").FirstOrDefault();
                    }
                }
                if (string.IsNullOrWhiteSpace(socketPath) || !File.Exists(socketPath)) return;
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.SendTimeout = 500;
                socket.ReceiveTimeout = 500;
                socket.Connect(new UnixDomainSocketEndPoint(socketPath));
                socket.Send(Encoding.UTF8.GetBytes(command));
            }
            catch { }
        });
    }

    private static void SyncLiveWallpaperInBackground(string newWallpaperMode, string newWallpaperValue)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var helper = File.Exists("/usr/lib/voltrix/vlt.hardware")
                    ? "/usr/lib/voltrix/vlt.hardware"
                    : "vlt.hardware";
                ProcessStartInfo info;
                if (newWallpaperMode == "animation" && !string.IsNullOrWhiteSpace(newWallpaperValue))
                {
                    info = new ProcessStartInfo(helper, "wallpaper")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                    info.Environment["VOLTRIX_WALLPAPER_MODE"] = "animation";
                    info.Environment["VOLTRIX_WALLPAPER_VALUE"] = newWallpaperValue;
                }
                else
                {
                    info = new ProcessStartInfo(helper, "wallpaper-stop")
                    {
                        UseShellExecute = false,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        CreateNoWindow = true,
                    };
                }
                using var proc = Process.Start(info);
                proc?.WaitForExit(4000);
            }
            catch { }
        });
    }
}
