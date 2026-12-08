using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Musify.Core.Downloader;

/// <summary>
/// Unified persistent downloader settings (General, Download directory, Format, Network, Custom command)
/// tailored for Musify audio downloads (no video settings).
/// </summary>
public sealed class DownloadSettings
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static string SettingsPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Musify");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "download_settings.json");
        }
    }

    public static string DefaultAudioFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Musify Downloads");

    // General
    public bool DownloadNotification { get; set; } = true;
    public bool ConfigureBeforeDownload { get; set; } = false;
    public bool SaveThumbnail { get; set; } = true;
    public bool DetailedOutput { get; set; } = false;
    public bool Incognito { get; set; } = false;
    public bool DisablePreview { get; set; } = false;
    public bool DownloadPlaylist { get; set; } = true;
    public bool DownloadArchive { get; set; } = false;
    public bool SponsorBlock { get; set; } = false;

    // Download directory
    public string AudioFolder { get; set; } = DefaultAudioFolder;
    public string CustomCommandDirectory { get; set; } = DefaultAudioFolder;
    public bool SaveToSubdirectory { get; set; } = false;
    public bool PrivateDirectory { get; set; } = false;
    public string OutputTemplate { get; set; } = "%(artist,uploader|Unknown Artist)s - %(title)s.%(ext)s";
    public bool RestrictFilenames { get; set; } = false;

    // Format (audio-only)
    public string AudioFormat { get; set; } = "default";
    public string ConvertFormat { get; set; } = "original";
    public string AudioBitrate { get; set; } = "320K";
    public bool EmbedLyrics { get; set; } = true;
    public bool SaveLrcSidecar { get; set; } = true;
    public bool MergeMultipleAudioStreams { get; set; } = false;
    public bool FormatSortingEnabled { get; set; } = false;
    public string FormatSorting { get; set; } = "";
    public bool FormatSelection { get; set; } = false;

    // Network
    public bool RateLimitEnabled { get; set; } = false;
    public int RateLimitKbps { get; set; } = 1000;
    public bool DownloadUsingCellular { get; set; } = true;
    public bool UseAria2c { get; set; } = true;
    public bool ProxyEnabled { get; set; } = false;
    public string ProxyUrl { get; set; } = "";
    public bool MultiThreadedDownload { get; set; } = true;
    public int ConcurrentFragments { get; set; } = 4;
    public bool ForceIpv4 { get; set; } = false;
    public bool CookiesEnabled { get; set; } = false;
    public string CookiesPath { get; set; } = "";

    // Custom command
    public bool CustomCommandEnabled { get; set; } = false;
    public string CustomCommandArgs { get; set; } = "";

    public static DownloadSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<DownloadSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.AudioFolder)) loaded.AudioFolder = DefaultAudioFolder;
                    if (string.IsNullOrWhiteSpace(loaded.CustomCommandDirectory)) loaded.CustomCommandDirectory = DefaultAudioFolder;
                    if (string.IsNullOrWhiteSpace(loaded.OutputTemplate)) loaded.OutputTemplate = "%(artist,uploader|Unknown Artist)s - %(title)s.%(ext)s";
                    return loaded;
                }
            }
        }
        catch { }
        return new DownloadSettings();
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { }
    }

    public void AppendYtDlpFlags(IList<string> args)
    {
        if (!DetailedOutput && !args.Contains("--no-warnings"))
            args.Add("--no-warnings");
        if (MergeMultipleAudioStreams)
            args.Add("--audio-multistreams");
        if (FormatSortingEnabled && !string.IsNullOrWhiteSpace(FormatSorting))
        {
            args.Add("-S");
            args.Add(FormatSorting.Trim());
        }
        if (RestrictFilenames)
            args.Add("--restrict-filenames");
        if (SponsorBlock)
        {
            args.Add("--sponsorblock-remove");
            args.Add("default");
        }
        if (DownloadArchive)
        {
            string archPath = Path.Combine(Path.GetDirectoryName(SettingsPath)!, "download_archive.txt");
            args.Add("--download-archive");
            args.Add(archPath);
        }
        if (RateLimitEnabled && RateLimitKbps > 0)
        {
            args.Add("--limit-rate");
            args.Add($"{RateLimitKbps}K");
        }
        if (ProxyEnabled && !string.IsNullOrWhiteSpace(ProxyUrl))
        {
            args.Add("--proxy");
            args.Add(ProxyUrl.Trim());
        }
        if (MultiThreadedDownload && ConcurrentFragments > 1)
        {
            args.Add("-N");
            args.Add(Math.Clamp(ConcurrentFragments, 1, 16).ToString());
        }
        if (ForceIpv4)
            args.Add("-4");
        if (CookiesEnabled && !string.IsNullOrWhiteSpace(CookiesPath) && File.Exists(CookiesPath))
        {
            args.Add("--cookies");
            args.Add(CookiesPath.Trim());
        }
        if (CustomCommandEnabled && !string.IsNullOrWhiteSpace(CustomCommandArgs))
        {
            foreach (var tok in CustomCommandArgs.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                args.Add(tok);
        }
    }

    public int ClearTemporaryFiles()
    {
        int removed = 0;
        var dirs = new[] { AudioFolder, Path.GetTempPath() };
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(d))
                {
                    var name = Path.GetFileName(f);
                    if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith(".embed_", StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(f); removed++; } catch { }
                    }
                }
            }
            catch { }
        }
        return removed;
    }

    public static async Task<string> GetYtDlpVersionAsync(CancellationToken ct = default)
    {
        string? exe = MusicDownloadService.FindExecutable("yt-dlp");
        if (exe == null) return "Not installed";
        try
        {
            var psi = new ProcessStartInfo(exe, "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return "Unknown";
            string ver = (await p.StandardOutput.ReadToEndAsync(ct)).Trim();
            await p.WaitForExitAsync(ct);
            return string.IsNullOrWhiteSpace(ver) ? "Unknown" : ver;
        }
        catch { return "Unknown"; }
    }

    public static async Task<string> UpdateYtDlpAsync(CancellationToken ct = default)
    {
        string? exe = MusicDownloadService.FindExecutable("yt-dlp");
        if (exe == null)
        {
            var svc = new MusicDownloadService();
            exe = await svc.EnsureYtDlpAsync(null, ct);
            return $"Installed {await GetYtDlpVersionAsync(ct)}";
        }
        try
        {
            var psi = new ProcessStartInfo(exe, "-U")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return "Update failed";
            string outStr = (await p.StandardOutput.ReadToEndAsync(ct)).Trim();
            await p.WaitForExitAsync(ct);
            return string.IsNullOrWhiteSpace(outStr) ? $"Version {await GetYtDlpVersionAsync(ct)}" : outStr.Split('\n')[^1].Trim();
        }
        catch (Exception ex) { return ex.Message; }
    }
}
