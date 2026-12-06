namespace VoltrixIcons;

/// <summary>Filewave icon keys → Xoeris icon set files (Assets/icons). Old Horizone drawing where a name exists in both sets.</summary>
internal static class FileIcons
{
    public static string Svg(string key) => "Assets/icons/xoeris_" + (Map.TryGetValue(key, out var f) ? f : "file") + ".svg";

    private static readonly Dictionary<string, string> Map = new()
    {
        ["IconBack"] = "arrow_left",
        ["IconForward"] = "arrow_right",
        ["IconUp"] = "arrow_up",
        ["IconRefresh"] = "refresh",
        ["IconFolder"] = "folder",
        ["IconFile"] = "file",
        ["IconHome"] = "home",
        ["IconDesktop"] = "monitor",
        ["IconDocument"] = "file",
        ["IconDownload"] = "download",
        ["IconMusic"] = "music_note",
        ["IconImage"] = "image",
        ["IconVideo"] = "video",
        ["IconCode"] = "code",
        ["IconArchive"] = "archive",
        ["IconPhone"] = "device",
        ["IconCamera"] = "camera",
        ["IconNetwork"] = "globe",
        ["IconUsb"] = "usb_plugged_in",
        ["IconDisc"] = "disc",
        ["IconDrive"] = "drive",
        ["IconTrash"] = "terminal_clear",
        ["IconSearch"] = "search",
        ["IconGrid"] = "speed_dial",
        ["IconList"] = "list",
        ["IconEye"] = "real_time_preview",
        ["IconSort"] = "sort",
        ["IconFolderPlus"] = "folder_add",
        ["IconSettings"] = "settings",
    };
}
