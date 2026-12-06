using Xoeris.Raven.Pkg.Axml;
using Xoeris.Raven.Pkg.Resources;

namespace Xoeris.Raven.Pkg.Manifest;

/// <summary>
/// Extracts a structured AndroidManifest from a parsed binary AXML document.
/// </summary>
public static class ManifestParser
{
    private const string AndroidNs = AxmlDocument.AndroidNamespace;

    public static AndroidManifest Parse(AxmlDocument doc, ArscTable? arsc = null)
    {
        var root = doc.Root ?? throw new InvalidDataException("AndroidManifest.xml has no root element.");
        if (!string.Equals(root.Name, "manifest", StringComparison.Ordinal))
            throw new InvalidDataException($"Expected <manifest> root element, found <{root.Name}>.");

        string packageName = GetString(root, "package", null, doc, arsc) ?? string.Empty;
        long? versionCode = GetInt(root, "versionCode", AndroidNs);
        int? versionCodeMajor = GetInt(root, "versionCodeMajor", AndroidNs);
        if (versionCode.HasValue && versionCodeMajor.HasValue)
            versionCode = ((long)versionCodeMajor.Value << 32) | (uint)versionCode.Value;

        string? versionName = GetString(root, "versionName", AndroidNs, doc, arsc);
        int? compileSdk = GetInt(root, "compileSdkVersion", AndroidNs);
        string? sharedUserId = GetString(root, "sharedUserId", AndroidNs, doc, arsc);

        int? minSdk = null, targetSdk = null, maxSdk = null;
        var usesSdk = root.Elements("uses-sdk").FirstOrDefault();
        if (usesSdk != null)
        {
            minSdk = GetInt(usesSdk, "minSdkVersion", AndroidNs);
            targetSdk = GetInt(usesSdk, "targetSdkVersion", AndroidNs);
            maxSdk = GetInt(usesSdk, "maxSdkVersion", AndroidNs);
        }

        var appEl = root.Elements("application").FirstOrDefault();
        var appInfo = appEl != null ? ParseApplication(appEl, packageName, doc, arsc) : new ApplicationManifestInfo();

        var manifest = new AndroidManifest
        {
            PackageName = packageName,
            VersionCode = versionCode,
            VersionName = versionName,
            MinSdkVersion = minSdk,
            TargetSdkVersion = targetSdk,
            MaxSdkVersion = maxSdk,
            CompileSdkVersion = compileSdk,
            SharedUserId = sharedUserId,
            Application = appInfo,
        };

        foreach (var permEl in root.Elements("uses-permission").Concat(root.Elements("uses-permission-sdk-23")))
        {
            string? name = GetString(permEl, "name", AndroidNs, doc, arsc);
            if (!string.IsNullOrEmpty(name) && !manifest.UsesPermissions.Contains(name, StringComparer.Ordinal))
                manifest.UsesPermissions.Add(name);
        }

        foreach (var featEl in root.Elements("uses-feature"))
        {
            string? name = GetString(featEl, "name", AndroidNs, doc, arsc);
            bool required = GetBool(featEl, "required", AndroidNs) ?? true;
            int? glEs = GetInt(featEl, "glEsVersion", AndroidNs);
            manifest.UsesFeatures.Add(new UsesFeatureInfo
            {
                Name = name,
                Required = required,
                GlEsVersion = glEs.HasValue ? unchecked((uint)glEs.Value) : null,
            });
        }

        if (appEl != null)
        {
            foreach (var libEl in appEl.Elements("uses-library"))
            {
                string? name = GetString(libEl, "name", AndroidNs, doc, arsc);
                if (!string.IsNullOrEmpty(name))
                {
                    manifest.UsesLibraries.Add(new UsesLibraryInfo
                    {
                        Name = name,
                        Required = GetBool(libEl, "required", AndroidNs) ?? true,
                    });
                }
            }

            foreach (var el in appEl.Elements("activity"))
                manifest.Activities.Add(ParseComponent("activity", el, packageName, doc, arsc));
            foreach (var el in appEl.Elements("activity-alias"))
                manifest.ActivityAliases.Add(ParseComponent("activity-alias", el, packageName, doc, arsc));
            foreach (var el in appEl.Elements("service"))
                manifest.Services.Add(ParseComponent("service", el, packageName, doc, arsc));
            foreach (var el in appEl.Elements("receiver"))
                manifest.Receivers.Add(ParseComponent("receiver", el, packageName, doc, arsc));
            foreach (var el in appEl.Elements("provider"))
                manifest.Providers.Add(ParseComponent("provider", el, packageName, doc, arsc));
        }

        return manifest;
    }

    private static ApplicationManifestInfo ParseApplication(AxmlElement appEl, string pkg, AxmlDocument doc, ArscTable? arsc)
    {
        string? rawName = GetString(appEl, "name", AndroidNs, doc, arsc);
        var info = new ApplicationManifestInfo
        {
            Name = rawName != null ? QualifyClassName(pkg, rawName) : null,
            Label = GetString(appEl, "label", AndroidNs, doc, arsc),
            Icon = GetString(appEl, "icon", AndroidNs, doc, arsc),
            RoundIcon = GetString(appEl, "roundIcon", AndroidNs, doc, arsc),
            Theme = GetString(appEl, "theme", AndroidNs, doc, arsc),
            Debuggable = GetBool(appEl, "debuggable", AndroidNs) ?? false,
            AllowBackup = GetBool(appEl, "allowBackup", AndroidNs) ?? true,
            UsesCleartextTraffic = GetBool(appEl, "usesCleartextTraffic", AndroidNs),
            HardwareAccelerated = GetBool(appEl, "hardwareAccelerated", AndroidNs),
        };

        foreach (var meta in appEl.Elements("meta-data"))
        {
            string? k = GetString(meta, "name", AndroidNs, doc, arsc);
            string? v = GetString(meta, "value", AndroidNs, doc, arsc)
                        ?? GetString(meta, "resource", AndroidNs, doc, arsc);
            if (!string.IsNullOrEmpty(k))
                info.MetaData[k] = v ?? string.Empty;
        }

        return info;
    }

    private static ComponentInfo ParseComponent(string kind, AxmlElement el, string pkg, AxmlDocument doc, ArscTable? arsc)
    {
        string rawName = GetString(el, "name", AndroidNs, doc, arsc) ?? "<unnamed>";
        string? targetAct = GetString(el, "targetActivity", AndroidNs, doc, arsc);
        var comp = new ComponentInfo
        {
            Kind = kind,
            Name = QualifyClassName(pkg, rawName),
            Label = GetString(el, "label", AndroidNs, doc, arsc),
            Exported = GetBool(el, "exported", AndroidNs),
            Enabled = GetBool(el, "enabled", AndroidNs) ?? true,
            Permission = GetString(el, "permission", AndroidNs, doc, arsc),
            TargetActivity = targetAct != null ? QualifyClassName(pkg, targetAct) : null,
            Authorities = GetString(el, "authorities", AndroidNs, doc, arsc),
        };

        foreach (var filterEl in el.Elements("intent-filter"))
        {
            var filter = new IntentFilterInfo();
            foreach (var action in filterEl.Elements("action"))
            {
                string? name = GetString(action, "name", AndroidNs, doc, arsc);
                if (!string.IsNullOrEmpty(name)) filter.Actions.Add(name);
            }
            foreach (var cat in filterEl.Elements("category"))
            {
                string? name = GetString(cat, "name", AndroidNs, doc, arsc);
                if (!string.IsNullOrEmpty(name)) filter.Categories.Add(name);
            }
            foreach (var dataEl in filterEl.Elements("data"))
            {
                string? scheme = GetString(dataEl, "scheme", AndroidNs, doc, arsc);
                string? host = GetString(dataEl, "host", AndroidNs, doc, arsc);
                string? mime = GetString(dataEl, "mimeType", AndroidNs, doc, arsc);
                if (!string.IsNullOrEmpty(scheme)) filter.DataSchemes.Add(scheme);
                if (!string.IsNullOrEmpty(host)) filter.DataHosts.Add(host);
                if (!string.IsNullOrEmpty(mime)) filter.DataMimeTypes.Add(mime);
            }
            comp.IntentFilters.Add(filter);
        }

        return comp;
    }

    private static string QualifyClassName(string packageName, string name)
    {
        if (string.IsNullOrEmpty(packageName) || string.IsNullOrEmpty(name))
            return name;
        if (name.StartsWith('.'))
            return packageName + name;
        if (!name.Contains('.'))
            return $"{packageName}.{name}";
        return name;
    }

    private static string? GetString(AxmlElement el, string name, string? ns, AxmlDocument doc, ArscTable? arsc)
    {
        var attr = el.GetAttribute(name, ns) ?? el.GetAttribute(name, null);
        if (attr is null) return null;
        return attr.FormatValue(doc.StringPool, arsc);
    }

    private static int? GetInt(AxmlElement el, string name, string? ns)
    {
        var attr = el.GetAttribute(name, ns) ?? el.GetAttribute(name, null);
        if (attr is null) return null;
        return attr.TypedValue.DataType switch
        {
            ResValueType.IntDec or ResValueType.IntHex => attr.TypedValue.AsInt32,
            ResValueType.String when int.TryParse(attr.RawValue, out int parsed) => parsed,
            _ => null,
        };
    }

    private static bool? GetBool(AxmlElement el, string name, string? ns)
    {
        var attr = el.GetAttribute(name, ns) ?? el.GetAttribute(name, null);
        if (attr is null) return null;
        return attr.TypedValue.DataType switch
        {
            ResValueType.IntBoolean or ResValueType.IntDec or ResValueType.IntHex => attr.TypedValue.AsBool,
            ResValueType.String when bool.TryParse(attr.RawValue, out bool parsed) => parsed,
            _ => null,
        };
    }
}
