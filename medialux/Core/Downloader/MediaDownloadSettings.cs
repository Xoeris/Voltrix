using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Medialux.Core.Downloader;

/// <summary>
/// Unified persistent downloader settings (General, Download directory, Format, Network, Custom command)
/// for Medialux Image &amp; Video downloads (audio-only settings excluded).
/// </summary>
public sealed class MediaDownloadSettings
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    private static string SettingsPath
    {
        get
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Medialux");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "download_settings.json");
        }
    }

    public static string DefaultVideoFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Medialux Downloads");

    public static string DefaultImageFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Medialux Downloads");

    // General
    public bool DownloadNotification { get; set; } = true;
    public bool ConfigureBeforeDownload { get; set; } = false;
    public bool SaveThumbnail { get; set; } = false;
    public bool DetailedOutput { get; set; } = false;
    public bool Incognito { get; set; } = false;
    public bool DisablePreview { get; set; } = false;
    public bool DownloadPlaylist { get; set; } = true;
    public bool DownloadArchive { get; set; } = false;
    public bool SponsorBlock { get; set; } = false;

    // Download directory (Video & Image only — no Audio folder)
    public string VideoFolder { get; set; } = DefaultVideoFolder;
    public string ImageFolder { get; set; } = DefaultImageFolder;
    public string CustomCommandDirectory { get; set; } = DefaultVideoFolder;
    public bool SaveToSubdirectory { get; set; } = false;
    public bool PrivateDirectory { get; set; } = false;
    public string OutputTemplate { get; set; } = "%(title)s.%(ext)s";
    public bool RestrictFilenames { get; set; } = false;

    // Format (Video & Image only — no Audio-only format/bitrate/lyrics)
    public string VideoFormat { get; set; } = "mp4";         // mp4, mkv, webm, original
    public string VideoQuality { get; set; } = "best";       // best, 2160, 1440, 1080, 720, 480
    public string VideoCodec { get; set; } = "auto";         // auto, avc1, hevc, vp9, av01
    public string ImageFormat { get; set; } = "original";    // original, jpg, png, webp
    public bool EmbedThumbnail { get; set; } = true;
    public bool EmbedMetadata { get; set; } = true;
    public bool EmbedSubtitles { get; set; } = false;
    public bool SaveSubtitles { get; set; } = false;
    public string SubtitleLangs { get; set; } = "en.*";
    public bool FormatSortingEnabled { get; set; } = false;
    public string FormatSorting { get; set; } = "";
    public bool FormatSelection { get; set; } = false;

    // Network
    public bool RateLimitEnabled { get; set; } = false;
    public int RateLimitKbps { get; set; } = 2000;
    public bool UseAria2c { get; set; } = false;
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

    public static MediaDownloadSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var loaded = JsonSerializer.Deserialize<MediaDownloadSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (loaded != null)
                {
                    if (string.IsNullOrWhiteSpace(loaded.VideoFolder)) loaded.VideoFolder = DefaultVideoFolder;
                    if (string.IsNullOrWhiteSpace(loaded.ImageFolder)) loaded.ImageFolder = DefaultImageFolder;
                    if (string.IsNullOrWhiteSpace(loaded.CustomCommandDirectory)) loaded.CustomCommandDirectory = DefaultVideoFolder;
                    if (string.IsNullOrWhiteSpace(loaded.OutputTemplate)) loaded.OutputTemplate = "%(title)s.%(ext)s";
                    return loaded;
                }
            }
        }
        catch { }
        return new MediaDownloadSettings();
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
        if (UseAria2c && MediaDownloadService.FindExecutable("aria2c") != null)
        {
            args.Add("--downloader");
            args.Add("aria2c");
            args.Add("--downloader-args");
            args.Add("aria2c:-x 8 -s 8 -k 1M --continue=true");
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
        var dirs = new[] { VideoFolder, ImageFolder, Path.GetTempPath() };
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d) || !Directory.Exists(d)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(d))
                {
                    var name = Path.GetFileName(f);
                    if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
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
        string? exe = MediaDownloadService.FindExecutable("yt-dlp");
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
        string? exe = MediaDownloadService.FindExecutable("yt-dlp");
        if (exe == null)
        {
            var svc = new MediaDownloadService();
            await svc.EnsureYtDlpAsync(null, ct);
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
