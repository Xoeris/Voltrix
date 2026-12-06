namespace Voltrix.Filewave;

/// <summary>A named file filter ("Images": *.png *.jpg). An empty name shows the globs themselves.</summary>
internal sealed record PickerFilter(string Name, string[] Globs);

/// <summary>
/// Picker mode lets any Voltrix app use Filewave as its file chooser:
/// <c>Filewave --pick file|files|folder|save [--title TEXT] [--filter "*.png *.jpg"] [--filters "Images|*.png *.jpg;;All files|*"
/// [--filter-index N]] [--start DIR] [--name FILE]</c>. <c>--filters</c> gives named filters the user can switch between.
/// The chosen path(s) are printed to standard output, one per line (absolute paths), followed by <c>#filter N</c> when named filters
/// were given (N = the filter that was active); the exit code is 0 when something was chosen and 1 on cancel.
/// </summary>
internal sealed record PickerOptions(string Mode, string Title, PickerFilter[] Groups, string? Start, string? Name = null)
{
    /// <summary>Index into <see cref="Groups"/> of the filter in effect; changes when the user picks another one.</summary>
    public int ActiveFilter { get; set; }

    /// <summary>The globs of the active filter (empty = everything).</summary>
    public string[] Filters => Groups.Length == 0 ? [] : Groups[Math.Clamp(ActiveFilter, 0, Groups.Length - 1)].Globs;

    /// <summary>The extension ("." + ext) a typed Save name gets when it has none: the first glob of a small, specific filter ("*.png").</summary>
    public string? DefaultExtension()
    {
        var globs = Filters;
        if (globs.Length is 0 or > 4) return null;
        var first = globs[0];
        return first.StartsWith("*.") && first.Length > 2 && first[2..].All(char.IsLetterOrDigit) ? first[1..] : null;
    }

    public bool Folder => Mode == "folder";
    public bool Save => Mode == "save";
    public bool Multiple => Mode == "files";

    public static (PickerOptions? Picker, string? StartPath) Parse(string[] args)
    {
        string? mode = null, title = null, filter = null, start = null, positional = null, name = null, groupsText = null;
        var filterIndex = 0;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--pick":
                    mode = i + 1 < args.Length && args[i + 1] is "file" or "files" or "folder" or "save" ? args[++i] : "file";
                    break;
                case "--title" when i + 1 < args.Length: title = args[++i]; break;
                case "--filter" when i + 1 < args.Length: filter = args[++i]; break;
                case "--filters" when i + 1 < args.Length: groupsText = args[++i]; break;
                case "--filter-index" when i + 1 < args.Length: _ = int.TryParse(args[++i], out filterIndex); break;
                case "--start" when i + 1 < args.Length: start = args[++i]; break;
                case "--name" when i + 1 < args.Length: name = args[++i]; break;
                default:
                    if (!args[i].StartsWith('-')) positional ??= args[i];
                    break;
            }
        }
        if (mode is null) return (null, positional);
        var groups = groupsText is not null ? ParseGroups(groupsText)
            : SplitGlobs(filter ?? "") is { Length: > 0 } single ? [new PickerFilter("", single)] : [];
        var picker = new PickerOptions(mode, title ?? (mode == "folder" ? "Choose a folder" : mode == "save" ? "Save as" : "Choose a file"), groups, start ?? positional, name)
        {
            ActiveFilter = groups.Length == 0 ? 0 : Math.Clamp(filterIndex, 0, groups.Length - 1),
        };
        return (picker, picker.Start);
    }

    private static string[] SplitGlobs(string text) => text.Split([' ', ';', ','], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"Images|*.png *.jpg;;All files|*" into named filters; a part without '|' is a filter that is its own name.</summary>
    private static PickerFilter[] ParseGroups(string text)
    {
        var groups = new List<PickerFilter>();
        foreach (var part in text.Split(";;", StringSplitOptions.RemoveEmptyEntries))
        {
            var bar = part.IndexOf('|');
            var globs = SplitGlobs(bar < 0 ? part : part[(bar + 1)..]);
            if (globs.Length > 0) groups.Add(new PickerFilter(bar < 0 ? "" : part[..bar].Trim(), globs));
        }
        return [.. groups];
    }

    /// <summary>Case-insensitive match of a file name against the globs ("*.png", "photo?.jpg").</summary>
    public bool Matches(string name)
    {
        if (Filters.Length == 0) return true;
        foreach (var glob in Filters)
        {
            var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(glob).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            if (System.Text.RegularExpressions.Regex.IsMatch(name, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return true;
        }
        return false;
    }
}
