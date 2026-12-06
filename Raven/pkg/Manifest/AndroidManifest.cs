namespace Xoeris.Raven.Pkg.Manifest;

public sealed class IntentFilterInfo
{
    public List<string> Actions { get; } = [];
    public List<string> Categories { get; } = [];
    public List<string> DataSchemes { get; } = [];
    public List<string> DataHosts { get; } = [];
    public List<string> DataMimeTypes { get; } = [];

    public bool IsMainLauncher =>
        Actions.Contains("android.intent.action.MAIN", StringComparer.Ordinal) &&
        Categories.Contains("android.intent.category.LAUNCHER", StringComparer.Ordinal);
}

public sealed class ComponentInfo
{
    public required string Kind { get; init; } // activity, activity-alias, service, receiver, provider
    public required string Name { get; init; }
    public string? Label { get; init; }
    public bool? Exported { get; init; }
    public bool Enabled { get; init; } = true;
    public string? Permission { get; init; }
    public string? TargetActivity { get; init; }
    public string? Authorities { get; init; }
    public List<IntentFilterInfo> IntentFilters { get; } = [];

    public bool IsMainLauncher => IntentFilters.Any(f => f.IsMainLauncher);
}

public sealed class UsesFeatureInfo
{
    public string? Name { get; init; }
    public bool Required { get; init; } = true;
    public uint? GlEsVersion { get; init; }
}

public sealed class UsesLibraryInfo
{
    public required string Name { get; init; }
    public bool Required { get; init; } = true;
}

public sealed class ApplicationManifestInfo
{
    public string? Name { get; init; }
    public string? Label { get; init; }
    public string? Icon { get; init; }
    public string? RoundIcon { get; init; }
    public string? Theme { get; init; }
    public bool Debuggable { get; init; }
    public bool AllowBackup { get; init; } = true;
    public bool? UsesCleartextTraffic { get; init; }
    public bool? HardwareAccelerated { get; init; }
    public Dictionary<string, string> MetaData { get; } = new(StringComparer.Ordinal);
}

public sealed class AndroidManifest
{
    public required string PackageName { get; init; }
    public long? VersionCode { get; init; }
    public string? VersionName { get; init; }
    public int? MinSdkVersion { get; init; }
    public int? TargetSdkVersion { get; init; }
    public int? MaxSdkVersion { get; init; }
    public int? CompileSdkVersion { get; init; }
    public string? SharedUserId { get; init; }

    public ApplicationManifestInfo Application { get; init; } = new();
    public List<string> UsesPermissions { get; } = [];
    public List<UsesFeatureInfo> UsesFeatures { get; } = [];
    public List<UsesLibraryInfo> UsesLibraries { get; } = [];
    public List<ComponentInfo> Activities { get; } = [];
    public List<ComponentInfo> ActivityAliases { get; } = [];
    public List<ComponentInfo> Services { get; } = [];
    public List<ComponentInfo> Receivers { get; } = [];
    public List<ComponentInfo> Providers { get; } = [];

    public IEnumerable<ComponentInfo> LauncherActivities =>
        Activities.Concat(ActivityAliases).Where(c => c.IsMainLauncher);
}
