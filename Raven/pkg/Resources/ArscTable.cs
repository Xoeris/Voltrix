using System.Text;

namespace Xoeris.Raven.Pkg.Resources;

public sealed class ArscConfig
{
    public ushort Mcc { get; init; }
    public ushort Mnc { get; init; }
    public string? Language { get; init; }
    public string? Country { get; init; }
    public byte Orientation { get; init; }
    public ushort Density { get; init; }
    public ushort SdkVersion { get; init; }
    public byte UiMode { get; init; }

    public bool IsDefault =>
        Mcc == 0 && Mnc == 0 &&
        string.IsNullOrEmpty(Language) && string.IsNullOrEmpty(Country) &&
        Orientation == 0 && Density == 0 && SdkVersion == 0 && (UiMode & 0x3F) == 0;

    public string QualifierString
    {
        get
        {
            if (IsDefault) return "default";
            var parts = new List<string>();
            if (Mcc != 0) parts.Add($"mcc{Mcc}");
            if (Mnc != 0) parts.Add($"mnc{Mnc}");
            if (!string.IsNullOrEmpty(Language))
                parts.Add(string.IsNullOrEmpty(Country) ? Language : $"{Language}-r{Country}");
            if (Orientation == 1) parts.Add("port");
            else if (Orientation == 2) parts.Add("land");
            int night = (UiMode >> 4) & 0x03;
            if (night == 1) parts.Add("notnight");
            else if (night == 2) parts.Add("night");
            if (Density != 0)
            {
                parts.Add(Density switch
                {
                    120 => "ldpi",
                    160 => "mdpi",
                    213 => "tvdpi",
                    240 => "hdpi",
                    320 => "xhdpi",
                    480 => "xxhdpi",
                    640 => "xxxhdpi",
                    0xFFFE => "anydpi",
                    0xFFFF => "nodpi",
                    _ => $"{Density}dpi",
                });
            }
            if (SdkVersion != 0) parts.Add($"v{SdkVersion}");
            return parts.Count == 0 ? "qualified" : string.Join("-", parts);
        }
    }
}

public readonly record struct ArscMapItem(uint NameResId, ResValue Value);

public sealed class ArscEntry
{
    public uint ResourceId { get; init; }
    public required string TypeName { get; init; }
    public required string Name { get; init; }
    public required ArscConfig Config { get; init; }
    public bool IsComplex { get; init; }
    public ResValue? Value { get; init; }
    public uint ParentResourceId { get; init; }
    public IReadOnlyList<ArscMapItem> BagItems { get; init; } = Array.Empty<ArscMapItem>();
}

public sealed class ArscPackage
{
    public uint Id { get; init; }
    public required string Name { get; init; }
    public required StringPool TypeStrings { get; init; }
    public required StringPool KeyStrings { get; init; }
    public IReadOnlyList<ArscEntry> Entries { get; init; } = Array.Empty<ArscEntry>();
    public IReadOnlyDictionary<string, int> TypeEntryCounts { get; init; } = new Dictionary<string, int>();
}

public sealed class ArscTable
{
    private readonly Dictionary<uint, List<ArscEntry>> _byId = new();

    public required StringPool GlobalStrings { get; init; }
    public required IReadOnlyList<ArscPackage> Packages { get; init; }

    internal void BuildIndex()
    {
        _byId.Clear();
        foreach (var pkg in Packages)
        {
            foreach (var entry in pkg.Entries)
            {
                if (!_byId.TryGetValue(entry.ResourceId, out var list))
                {
                    list = [];
                    _byId[entry.ResourceId] = list;
                }
                list.Add(entry);
            }
        }
    }

    public int TotalEntryCount => _byId.Count;

    public bool TryGetEntries(uint resId, out IReadOnlyList<ArscEntry> entries)
    {
        if (_byId.TryGetValue(resId, out var list))
        {
            entries = list;
            return true;
        }
        entries = Array.Empty<ArscEntry>();
        return false;
    }

    public ArscEntry? GetBestEntry(uint resId)
    {
        if (!_byId.TryGetValue(resId, out var list) || list.Count == 0)
            return null;
        // Prefer default config, then English, then lowest SDK / first entry.
        foreach (var e in list)
            if (e.Config.IsDefault) return e;
        foreach (var e in list)
            if (string.Equals(e.Config.Language, "en", StringComparison.OrdinalIgnoreCase)) return e;
        return list[0];
    }

    public bool TryGetResourceName(uint resId, out string name)
    {
        var entry = GetBestEntry(resId);
        if (entry != null)
        {
            name = $"{entry.TypeName}/{entry.Name}";
            return true;
        }
        name = string.Empty;
        return false;
    }

    /// <summary>
    /// Resolves a resource ID to a human-readable string value, following @reference chains up to maxDepth.
    /// </summary>
    public bool TryResolveDisplayValue(uint resId, out string value, int maxDepth = 8)
    {
        uint current = resId;
        for (int depth = 0; depth < maxDepth; depth++)
        {
            var entry = GetBestEntry(current);
            if (entry == null || entry.IsComplex || entry.Value is null)
            {
                value = string.Empty;
                return false;
            }
            var rv = entry.Value.Value;
            if (rv.IsReference && rv.Data != 0 && rv.Data != current)
            {
                current = rv.Data;
                continue;
            }
            value = rv.Format(GlobalStrings, this);
            return true;
        }
        value = string.Empty;
        return false;
    }

    public IEnumerable<ArscEntry> GetUniqueEntriesByType(string typeName)
    {
        var seen = new HashSet<uint>();
        foreach (var pkg in Packages)
        {
            foreach (var entry in pkg.Entries)
            {
                if (!string.Equals(entry.TypeName, typeName, StringComparison.Ordinal))
                    continue;
                if (seen.Add(entry.ResourceId))
                    yield return GetBestEntry(entry.ResourceId) ?? entry;
            }
        }
    }
}
