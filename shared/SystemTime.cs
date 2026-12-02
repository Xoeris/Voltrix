using System;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace Voltrix.Shared;

/// <summary>
/// Live local wall-clock accessor that invalidates .NET's cached <see cref="TimeZoneInfo"/>
/// whenever <c>/etc/localtime</c> is updated (e.g. by <c>vlt set time</c>) so running clocks refresh immediately,
/// and reads <c>~/.config/voltrix/time.json</c> for 24h/12h, seconds, and custom format preferences.
/// </summary>
public static class SystemTime
{
    private static readonly object Sync = new();
    private static string? _lastTarget;
    private static DateTime _lastWriteUtc;

    private static DateTime _lastTimeConfigWriteUtc;
    private static bool _is24Hour = true;
    private static bool _useSeconds = true;
    private static string _customFormat = "";

    private static string TimeConfigPath => Path.Combine(
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } xdg
            ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"),
        "voltrix", "time.json");

    public static DateTime Now
    {
        get
        {
            RefreshIfTimezoneChanged();
            return DateTime.Now;
        }
    }

    public static bool Is24Hour
    {
        get { RefreshTimeConfig(); return _is24Hour; }
    }

    public static bool UseSeconds
    {
        get { RefreshTimeConfig(); return _useSeconds; }
    }

    public static string CustomFormat
    {
        get { RefreshTimeConfig(); return _customFormat; }
    }

    public static string EffectiveFormat
    {
        get
        {
            RefreshTimeConfig();
            if (!string.IsNullOrWhiteSpace(_customFormat))
                return _customFormat;
            return (_is24Hour, _useSeconds) switch
            {
                (true, true) => "HH:mm:ss",
                (true, false) => "HH:mm",
                (false, true) => "h:mm:ss tt",
                (false, false) => "h:mm tt",
            };
        }
    }

    public static string FormatTime(DateTime dt)
    {
        var fmt = EffectiveFormat;
        try
        {
            return dt.ToString(fmt, CultureInfo.InvariantCulture);
        }
        catch (FormatException)
        {
            return dt.ToString(_is24Hour ? "HH:mm:ss" : "h:mm:ss tt", CultureInfo.InvariantCulture);
        }
    }

    public static string FormatCompactTime(DateTime dt)
    {
        RefreshTimeConfig();
        return dt.ToString(_is24Hour ? "HH:mm" : "h:mm tt", CultureInfo.InvariantCulture);
    }

    private static void RefreshTimeConfig()
    {
        try
        {
            var path = TimeConfigPath;
            if (!File.Exists(path))
            {
                lock (Sync)
                {
                    _lastTimeConfigWriteUtc = default;
                    _is24Hour = true;
                    _useSeconds = true;
                    _customFormat = "";
                }
                return;
            }
            var writeUtc = File.GetLastWriteTimeUtc(path);
            lock (Sync)
            {
                if (writeUtc == _lastTimeConfigWriteUtc) return;
                _lastTimeConfigWriteUtc = writeUtc;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                _is24Hour = !root.TryGetProperty("format", out var f) || !string.Equals(f.GetString(), "12h", StringComparison.OrdinalIgnoreCase);
                _useSeconds = !root.TryGetProperty("use_seconds", out var s) || s.GetBoolean();
                _customFormat = root.TryGetProperty("custom_format", out var c) && c.ValueKind == JsonValueKind.String
                    ? (c.GetString() ?? "").Trim()
                    : "";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { }
    }

    private static void RefreshIfTimezoneChanged()
    {
        try
        {
            const string localtimePath = "/etc/localtime";
            var target = File.ResolveLinkTarget(localtimePath, returnFinalTarget: true)?.FullName;
            var writeUtc = File.GetLastWriteTimeUtc(localtimePath);
            lock (Sync)
            {
                if (_lastTarget is not null &&
                    (_lastTarget != target || _lastWriteUtc != writeUtc))
                {
                    TimeZoneInfo.ClearCachedData();
                }

                _lastTarget = target ?? localtimePath;
                _lastWriteUtc = writeUtc;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
