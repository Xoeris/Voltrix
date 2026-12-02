using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Voltrix.Filewave;

/// <summary>
/// Built-in package installer dialog for Linux packages clicked in Filewave:
///   • Arch Linux (.pkg.tar.zst, .pkg.tar.xz, .pkg.tar.gz, .pkg.tar.bz2, .pkg.tar.lz4, .pkg.tar.lzo, .pkg.tar) — native pacman -U
///   • Debian/Ubuntu (.deb) — native dpkg -i when available, or on-the-fly Arch .pkg.tar.zst conversion + pacman -U
///   • Fedora/RHEL (.rpm) — native rpm -Uvh when available, or on-the-fly Arch .pkg.tar.zst conversion + pacman -U
/// Displays package metadata, live progress bar (0–100%), streaming console output, and cancellation support.
/// </summary>
public partial class MainWindow
{
    private enum PackageKind { Arch, Deb, Rpm }

    private sealed record PackageMetadata(
        string FilePath,
        PackageKind Kind,
        string Name,
        string Version,
        string Description,
        string Architecture,
        string InstalledSize,
        string Depends,
        string? InstalledVersion,
        long FileSizeBytes);

    private PackageMetadata? _pkgMeta;
    private CancellationTokenSource? _pkgCts;
    private Process? _pkgProcess;
    private bool _pkgInstalling;
    private readonly StringBuilder _pkgLogBuffer = new();

    private static PackageKind DetectPackageKind(string path)
    {
        if (path.EndsWith(".deb", StringComparison.OrdinalIgnoreCase)) return PackageKind.Deb;
        if (path.EndsWith(".rpm", StringComparison.OrdinalIgnoreCase)) return PackageKind.Rpm;
        return PackageKind.Arch;
    }

    private async void ShowPackageInstaller(string filePath)
    {
        if (!File.Exists(filePath))
        {
            ShowMessage("Package not found", $"“{filePath}” no longer exists.");
            return;
        }

        _pkgCts?.Cancel();
        _pkgCts?.Dispose();
        _pkgCts = null;
        _pkgInstalling = false;
        _pkgMeta = null;
        _pkgLogBuffer.Clear();

        var kind = DetectPackageKind(filePath);
        var fileName = Path.GetFileName(filePath);
        var fileSize = new FileInfo(filePath).Length;

        PkgFormatText.Text = kind switch
        {
            PackageKind.Arch => "ARCH PKG",
            PackageKind.Deb => "DEB",
            PackageKind.Rpm => "RPM",
            _ => "PACKAGE",
        };
        PkgTitle.Text = fileName;
        PkgSubtitle.Text = $"{FileEntry.FormatSize(fileSize)} · Reading package metadata…";
        PkgDetails.Children.Clear();
        PkgDetails.Children.Add(PropertyRow("File", filePath, out _));
        PkgDetails.Children.Add(PropertyRow("Status", "Inspecting package…", out _));

        PkgStageText.Text = "Inspecting package…";
        PkgStageText.Foreground = (IBrush)Res("TextBrush")!;
        PkgPercentText.Text = "";
        PkgProgressBar.IsIndeterminate = true;
        PkgProgressBar.Value = 0;
        PkgLogText.Text = "";
        PkgLogBorder.IsVisible = false;
        PkgCopyLogBtn.IsVisible = false;
        PkgCancelBtn.Content = "Cancel";
        PkgCancelBtn.IsEnabled = true;
        PkgInstallBtn.Content = "Install";
        PkgInstallBtn.IsVisible = true;
        PkgInstallBtn.IsEnabled = false;
        PackageInstallLayer.IsVisible = true;

        var meta = await Task.Run(() => InspectPackage(filePath, kind, fileSize));
        if (!PackageInstallLayer.IsVisible) return;

        _pkgMeta = meta;
        PkgTitle.Text = meta.Name;

        var actionVerb = "Install";
        var statusLine = $"{meta.Version} · {FileEntry.FormatSize(meta.FileSizeBytes)}";
        if (!string.IsNullOrEmpty(meta.InstalledVersion))
        {
            if (string.Equals(meta.InstalledVersion, meta.Version, StringComparison.OrdinalIgnoreCase))
            {
                actionVerb = "Reinstall";
                statusLine = $"{meta.Version} · Already installed (same version)";
            }
            else
            {
                actionVerb = "Upgrade";
                statusLine = $"{meta.InstalledVersion} → {meta.Version} · {FileEntry.FormatSize(meta.FileSizeBytes)}";
            }
        }
        PkgSubtitle.Text = statusLine;

        PkgDetails.Children.Clear();
        if (!string.IsNullOrWhiteSpace(meta.Description))
            PkgDetails.Children.Add(PropertyRow("Description", meta.Description, out _));
        PkgDetails.Children.Add(PropertyRow("Version", meta.Version, out _));
        PkgDetails.Children.Add(PropertyRow("Architecture", meta.Architecture, out _));
        if (!string.IsNullOrWhiteSpace(meta.InstalledSize))
            PkgDetails.Children.Add(PropertyRow("Installed size", meta.InstalledSize, out _));
        if (!string.IsNullOrWhiteSpace(meta.Depends))
            PkgDetails.Children.Add(PropertyRow("Dependencies", meta.Depends, out _));
        PkgDetails.Children.Add(PropertyRow("Location", filePath, out _));

        if (kind == PackageKind.Deb && !HasTool("dpkg"))
            PkgDetails.Children.Add(PropertyRow("Installer", "Convert .deb → Arch package and install via pacman", out _));
        else if (kind == PackageKind.Rpm && !HasTool("rpm"))
            PkgDetails.Children.Add(PropertyRow("Installer", "Convert .rpm → Arch package and install via pacman", out _));

        PkgProgressBar.IsIndeterminate = false;
        PkgProgressBar.Value = 0;
        PkgStageText.Text = $"Ready to {actionVerb.ToLowerInvariant()}";
        PkgPercentText.Text = "0%";
        PkgInstallBtn.Content = actionVerb;
        PkgInstallBtn.IsEnabled = true;
        PkgInstallBtn.Focus();
    }

    private static PackageMetadata InspectPackage(string filePath, PackageKind kind, long fileSize)
    {
        var fileName = Path.GetFileName(filePath);
        string name = StripPackageSuffix(fileName);
        string version = "unknown";
        string description = "";
        string arch = "x86_64";
        string installedSize = "";
        string depends = "";

        if (kind == PackageKind.Arch && HasTool("pacman"))
        {
            var res = RunToolSync(TimeSpan.FromSeconds(10), "pacman", "-Qip", "--", filePath);
            if (res.Code == 0)
            {
                foreach (var line in res.Output.Split('\n'))
                {
                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    var key = line[..idx].Trim();
                    var val = line[(idx + 1)..].Trim();
                    switch (key)
                    {
                        case "Name": name = val; break;
                        case "Version": version = val; break;
                        case "Description": description = val; break;
                        case "Architecture": arch = val; break;
                        case "Installed Size": installedSize = val; break;
                        case "Depends On": if (val != "None") depends = val; break;
                    }
                }
            }
        }
        else if (kind == PackageKind.Deb)
        {
            var control = ReadDebControl(filePath);
            if (control is not null)
            {
                foreach (var line in control.Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line) || char.IsWhiteSpace(line[0])) continue;
                    var idx = line.IndexOf(':');
                    if (idx <= 0) continue;
                    var key = line[..idx].Trim();
                    var val = line[(idx + 1)..].Trim();
                    switch (key)
                    {
                        case "Package": name = val; break;
                        case "Version": version = val; break;
                        case "Description": description = val; break;
                        case "Architecture": arch = MapDebArch(val); break;
                        case "Installed-Size":
                            if (long.TryParse(val, out var kb)) installedSize = FileEntry.FormatSize(kb * 1024);
                            break;
                        case "Depends": depends = val; break;
                    }
                }
            }
        }
        else if (kind == PackageKind.Rpm)
        {
            if (HasTool("rpm"))
            {
                var res = RunToolSync(TimeSpan.FromSeconds(10), "rpm", "-qp", "--qf", "%{NAME}\n%{VERSION}-%{RELEASE}\n%{SUMMARY}\n%{ARCH}\n%{SIZE}\n", "--", filePath);
                if (res.Code == 0)
                {
                    var lines = res.Output.Split('\n');
                    if (lines.Length > 0 && !string.IsNullOrWhiteSpace(lines[0])) name = lines[0].Trim();
                    if (lines.Length > 1 && !string.IsNullOrWhiteSpace(lines[1])) version = lines[1].Trim();
                    if (lines.Length > 2) description = lines[2].Trim();
                    if (lines.Length > 3 && !string.IsNullOrWhiteSpace(lines[3])) arch = MapRpmArch(lines[3].Trim());
                    if (lines.Length > 4 && long.TryParse(lines[4].Trim(), out var sz)) installedSize = FileEntry.FormatSize(sz);
                }
            }
            else
            {
                ParseNameVersionFromFilename(StripPackageSuffix(fileName), out name, out version, out arch);
                description = "RPM software package";
            }
        }

        string? installedVer = null;
        if (HasTool("pacman") && !string.IsNullOrWhiteSpace(name))
        {
            var q = RunToolSync(TimeSpan.FromSeconds(5), "pacman", "-Q", "--", SanitizeArchPkgName(name));
            if (q.Code == 0)
            {
                var parts = q.Output.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) installedVer = parts[1];
            }
        }

        return new PackageMetadata(filePath, kind, name, version, description, arch, installedSize, depends, installedVer, fileSize);
    }

    private static string? ReadDebControl(string debPath)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "fw-deb-meta-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tmp);
            var unpack = RunToolSync(TimeSpan.FromSeconds(10), "bsdtar", "-xf", debPath, "-C", tmp, "control.tar*");
            if (unpack.Code != 0)
            {
                // Some bsdtar versions don't glob member patterns; list members and extract the control archive explicitly.
                var list = RunToolSync(TimeSpan.FromSeconds(10), "bsdtar", "-tf", debPath);
                var member = list.Output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("control.tar", StringComparison.Ordinal));
                if (member is null) return null;
                unpack = RunToolSync(TimeSpan.FromSeconds(10), "bsdtar", "-xf", debPath, "-C", tmp, member);
                if (unpack.Code != 0) return null;
            }
            var controlArchive = Directory.EnumerateFiles(tmp, "control.tar*").FirstOrDefault();
            if (controlArchive is null) return null;
            var ctl = RunToolSync(TimeSpan.FromSeconds(10), "bsdtar", "-xOf", controlArchive, "./control");
            if (ctl.Code != 0) ctl = RunToolSync(TimeSpan.FromSeconds(10), "bsdtar", "-xOf", controlArchive, "control");
            return ctl.Code == 0 ? ctl.Output : null;
        }
        catch { return null; }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    private static (int Code, string Output, string Error) RunToolSync(TimeSpan timeout, string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var arg in arguments) start.ArgumentList.Add(arg);
            using var p = Process.Start(start);
            if (p is null) return (-1, "", $"Could not start {program}");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                return (-1, "", $"{program} timed out");
            }
            return (p.ExitCode, outTask.GetAwaiter().GetResult(), errTask.GetAwaiter().GetResult());
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }

    private static string StripPackageSuffix(string fileName)
    {
        string[] suffixes = [".pkg.tar.zst", ".pkg.tar.xz", ".pkg.tar.gz", ".pkg.tar.bz2", ".pkg.tar.lz4", ".pkg.tar.lzo", ".pkg.tar", ".deb", ".rpm"];
        foreach (var s in suffixes)
            if (fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return fileName[..^s.Length];
        return fileName;
    }

    private static void ParseNameVersionFromFilename(string stem, out string name, out string version, out string arch)
    {
        arch = "x86_64";
        var m = Regex.Match(stem, @"^(.+?)-([0-9][A-Za-z0-9.+~_-]*?)(?:\.(x86_64|aarch64|noarch|i686|any|amd64|arm64))?$");
        if (m.Success)
        {
            name = m.Groups[1].Value;
            version = m.Groups[2].Value;
            if (m.Groups[3].Success) arch = MapRpmArch(m.Groups[3].Value);
            return;
        }
        name = stem;
        version = "1.0";
    }

    private static string MapDebArch(string a) => a.Trim().ToLowerInvariant() switch
    {
        "amd64" => "x86_64",
        "arm64" => "aarch64",
        "all" => "any",
        "i386" => "i686",
        var other => other.Length > 0 ? other : "x86_64",
    };

    private static string MapRpmArch(string a) => a.Trim().ToLowerInvariant() switch
    {
        "noarch" => "any",
        "amd64" => "x86_64",
        "arm64" => "aarch64",
        var other => other.Length > 0 ? other : "x86_64",
    };

    private static string SanitizeArchPkgName(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw.Trim().ToLowerInvariant())
            sb.Append((ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '@' or '.' or '_' or '+' or '-') ? ch : '-');
        var res = sb.ToString().TrimStart('-', '.');
        return res.Length > 0 ? res : "local-package";
    }

    private static string SanitizeArchPkgVer(string raw)
    {
        var cleaned = raw.Trim().Replace(':', '.').Replace('-', '_').Replace('~', '.');
        var sb = new StringBuilder();
        foreach (var ch in cleaned)
            sb.Append((ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '.' or '_' or '+') ? ch : '.');
        var res = sb.ToString().Trim('.');
        if (res.Length == 0) res = "1.0";
        return res.Contains('-') ? res : res + "-1";
    }

    private void SetPkgProgress(double percent, string stage, IBrush? stageBrush = null)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var clamped = Math.Clamp(percent, 0, 100);
            PkgProgressBar.IsIndeterminate = false;
            PkgProgressBar.Value = clamped;
            PkgStageText.Text = stage;
            PkgStageText.Foreground = stageBrush ?? (IBrush)Res("TextBrush")!;
            PkgPercentText.Text = $"{(int)Math.Round(clamped)}%";
        });
    }

    private void AppendPkgLog(string line)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_pkgLogBuffer.Length > 0) _pkgLogBuffer.Append('\n');
            _pkgLogBuffer.Append(line);
            PkgLogBorder.IsVisible = true;
            PkgCopyLogBtn.IsVisible = true;
            PkgLogText.Text = _pkgLogBuffer.ToString();
            PkgLogScroll.ScrollToEnd();
        });
    }

    private async void PkgInstall_Click(object? sender, RoutedEventArgs e)
    {
        if (_pkgInstalling || _pkgMeta is not { } meta) return;
        _pkgInstalling = true;
        _pkgCts?.Dispose();
        _pkgCts = new CancellationTokenSource();
        var token = _pkgCts.Token;

        _pkgLogBuffer.Clear();
        PkgLogText.Text = "";
        PkgLogBorder.IsVisible = true;
        PkgCopyLogBtn.IsVisible = true;
        PkgInstallBtn.IsEnabled = false;
        PkgCancelBtn.Content = "Cancel";
        PkgCancelBtn.IsEnabled = true;

        var success = false;
        var cancelled = false;
        string? tempDir = null;

        try
        {
            SetPkgProgress(5, "Checking privileges…");
            var (elevProg, elevPrefix) = await ResolveElevationAsync(token);

            if (meta.Kind == PackageKind.Arch)
            {
                if (!HasTool("pacman")) throw new InvalidOperationException("pacman is not available on this system.");
                SetPkgProgress(10, "Starting pacman installation…");
                success = await RunPacmanInstallAsync(meta.FilePath, elevProg, elevPrefix, 10, 100, token);
            }
            else if (meta.Kind == PackageKind.Deb && HasTool("dpkg"))
            {
                SetPkgProgress(15, "Installing .deb with dpkg…");
                var args = elevPrefix.Concat(["dpkg", "-i", "--", meta.FilePath]).ToArray();
                success = await RunStreamingProcessAsync(elevProg, args, line =>
                {
                    AppendPkgLog(line);
                    if (line.Contains("Unpacking", StringComparison.OrdinalIgnoreCase)) SetPkgProgress(55, "Unpacking package…");
                    else if (line.Contains("Setting up", StringComparison.OrdinalIgnoreCase)) SetPkgProgress(80, "Configuring package…");
                    else if (line.Contains("Processing triggers", StringComparison.OrdinalIgnoreCase)) SetPkgProgress(92, "Processing triggers…");
                }, token) == 0;
            }
            else if (meta.Kind == PackageKind.Rpm && HasTool("rpm"))
            {
                SetPkgProgress(15, "Installing .rpm with rpm…");
                var args = elevPrefix.Concat(["rpm", "-Uvh", "--", meta.FilePath]).ToArray();
                success = await RunStreamingProcessAsync(elevProg, args, line =>
                {
                    AppendPkgLog(line);
                    if (line.Contains("Updating / installing", StringComparison.OrdinalIgnoreCase)) SetPkgProgress(65, "Installing package…");
                }, token) == 0;
            }
            else
            {
                if (!HasTool("pacman") || !HasTool("bsdtar"))
                    throw new InvalidOperationException("pacman and bsdtar are required to install this package on Voltrix.");

                tempDir = Path.Combine(Path.GetTempPath(), "fw-pkg-install-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                var convertedPkg = await ConvertForeignPackageToArchAsync(meta, tempDir, token);
                SetPkgProgress(62, "Installing package with pacman…");
                success = await RunPacmanInstallAsync(convertedPkg, elevProg, elevPrefix, 62, 100, token);
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
            AppendPkgLog("Installation cancelled by user.");
        }
        catch (Exception ex)
        {
            AppendPkgLog("ERROR: " + ex.Message);
        }
        finally
        {
            _pkgInstalling = false;
            _pkgProcess = null;
            if (tempDir is not null) { try { Directory.Delete(tempDir, true); } catch { } }
        }

        if (cancelled)
        {
            SetPkgProgress(0, "Installation cancelled", new SolidColorBrush(Color.Parse("#F0B429")));
            PkgInstallBtn.Content = "Retry";
            PkgInstallBtn.IsEnabled = true;
            PkgCancelBtn.Content = "Close";
            SetStatus($"Cancelled installing {meta.Name}");
        }
        else if (success)
        {
            SetPkgProgress(100, $"{meta.Name} installed successfully", new SolidColorBrush(Color.Parse("#3FB950")));
            PkgInstallBtn.IsVisible = false;
            PkgCancelBtn.Content = "Close";
            PkgCancelBtn.Focus();
            SetStatus($"Installed {meta.Name} ({meta.Version})");
        }
        else
        {
            SetPkgProgress(PkgProgressBar.Value, "Installation failed — see log below", new SolidColorBrush(Color.Parse("#FF7B72")));
            PkgInstallBtn.Content = "Retry";
            PkgInstallBtn.IsEnabled = true;
            PkgCancelBtn.Content = "Close";
            SetStatus($"Failed to install {meta.Name}");
        }
    }

    private static async Task<(string Program, string[] Prefix)> ResolveElevationAsync(CancellationToken token)
    {
        if (HasTool("sudo"))
        {
            var test = await RunToolAsync(TimeSpan.FromSeconds(3), "sudo", "-n", "true");
            token.ThrowIfCancellationRequested();
            if (test.Code == 0) return ("sudo", ["-n"]);
        }
        if (HasTool("pkexec")) return ("pkexec", []);
        if (HasTool("sudo")) return ("sudo", []);
        throw new InvalidOperationException("No privilege elevation tool (sudo or pkexec) is available.");
    }

    private async Task<string> ConvertForeignPackageToArchAsync(PackageMetadata meta, string tempDir, CancellationToken token)
    {
        var pkgRoot = Path.Combine(tempDir, "pkgroot");
        Directory.CreateDirectory(pkgRoot);

        if (meta.Kind == PackageKind.Deb)
        {
            SetPkgProgress(12, "Extracting .deb archive…");
            AppendPkgLog($"Extracting {Path.GetFileName(meta.FilePath)}…");
            var extractDir = Path.Combine(tempDir, "deb");
            Directory.CreateDirectory(extractDir);
            if (await RunStreamingProcessAsync("bsdtar", ["-xf", meta.FilePath, "-C", extractDir], AppendPkgLog, token) != 0)
                throw new InvalidOperationException("Failed to extract .deb container.");

            var dataArchive = Directory.EnumerateFiles(extractDir, "data.tar*").FirstOrDefault()
                ?? throw new InvalidOperationException("No data.tar.* payload found inside .deb package.");

            SetPkgProgress(28, "Unpacking package payload…");
            AppendPkgLog($"Unpacking {Path.GetFileName(dataArchive)}…");
            if (await RunStreamingProcessAsync("bsdtar", ["-xf", dataArchive, "-C", pkgRoot], AppendPkgLog, token) != 0)
                throw new InvalidOperationException("Failed to extract .deb data payload.");
        }
        else
        {
            SetPkgProgress(18, "Extracting .rpm payload…");
            AppendPkgLog($"Extracting {Path.GetFileName(meta.FilePath)}…");
            if (await RunStreamingProcessAsync("bsdtar", ["-xf", meta.FilePath, "-C", pkgRoot], AppendPkgLog, token) != 0)
                throw new InvalidOperationException("Failed to extract .rpm payload.");
        }

        token.ThrowIfCancellationRequested();
        SetPkgProgress(42, "Normalizing Arch Linux filesystem layout…");
        NormalizeMergedUsr(pkgRoot);

        var installedBytes = await Task.Run(() => FileOperations.DirectorySize(pkgRoot, token), token);
        var pkgName = SanitizeArchPkgName(meta.Name);
        var pkgVer = SanitizeArchPkgVer(meta.Version);
        var pkgDesc = string.IsNullOrWhiteSpace(meta.Description) ? $"Converted from {Path.GetFileName(meta.FilePath)}" : meta.Description.Replace('\n', ' ');
        var pkgArch = string.IsNullOrWhiteSpace(meta.Architecture) ? "x86_64" : meta.Architecture;
        var buildDate = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var pkgInfo = new StringBuilder();
        pkgInfo.AppendLine($"pkgname = {pkgName}");
        pkgInfo.AppendLine($"pkgbase = {pkgName}");
        pkgInfo.AppendLine($"pkgver = {pkgVer}");
        pkgInfo.AppendLine($"pkgdesc = {pkgDesc}");
        pkgInfo.AppendLine($"builddate = {buildDate}");
        pkgInfo.AppendLine("packager = Voltrix Filewave");
        pkgInfo.AppendLine($"size = {installedBytes}");
        pkgInfo.AppendLine($"arch = {pkgArch}");
        File.WriteAllText(Path.Combine(pkgRoot, ".PKGINFO"), pkgInfo.ToString(), new UTF8Encoding(false));

        SetPkgProgress(52, "Building local Arch package (.pkg.tar.zst)…");
        var outPkg = Path.Combine(tempDir, $"{pkgName}-{pkgVer}-{pkgArch}.pkg.tar.zst");
        AppendPkgLog($"Packing {Path.GetFileName(outPkg)}…");

        var entries = Directory.EnumerateFileSystemEntries(pkgRoot).Select(Path.GetFileName).Where(n => n is not null).Cast<string>().ToList();
        var tarArgs = new List<string> { "--zstd", "-cf", outPkg, "-C", pkgRoot };
        tarArgs.AddRange(entries);
        if (await RunStreamingProcessAsync("bsdtar", tarArgs.ToArray(), AppendPkgLog, token) != 0)
            throw new InvalidOperationException("Failed to pack local Arch package.");

        return outPkg;
    }

    /// <summary>Moves legacy /bin, /sbin, /lib, /lib64 and /usr/sbin directories into /usr/bin and /usr/lib for Arch merged-usr compatibility.</summary>
    private static void NormalizeMergedUsr(string root)
    {
        (string From, string To)[] merges =
        [
            ("bin", Path.Combine("usr", "bin")),
            ("sbin", Path.Combine("usr", "bin")),
            (Path.Combine("usr", "sbin"), Path.Combine("usr", "bin")),
            ("lib", Path.Combine("usr", "lib")),
            ("lib64", Path.Combine("usr", "lib")),
            (Path.Combine("usr", "lib64"), Path.Combine("usr", "lib")),
        ];
        foreach (var (fromRel, toRel) in merges)
        {
            var src = Path.Combine(root, fromRel);
            if (!Directory.Exists(src) || new DirectoryInfo(src).LinkTarget is not null) continue;
            var dst = Path.Combine(root, toRel);
            MergeDirectoryContents(src, dst);
            try { Directory.Delete(src, true); } catch { }
        }
    }

    private static void MergeDirectoryContents(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var entry in Directory.EnumerateFileSystemEntries(source))
        {
            var dest = Path.Combine(target, Path.GetFileName(entry));
            var info = new FileInfo(entry);
            if (info.LinkTarget is not null)
            {
                if (!File.Exists(dest) && !Directory.Exists(dest))
                    File.CreateSymbolicLink(dest, info.LinkTarget);
            }
            else if (Directory.Exists(entry))
            {
                MergeDirectoryContents(entry, dest);
            }
            else
            {
                File.Move(entry, dest, overwrite: true);
            }
        }
    }

    private async Task<bool> RunPacmanInstallAsync(string pkgPath, string elevProg, string[] elevPrefix, double startPct, double endPct, CancellationToken token)
    {
        double Map(double frac) => startPct + (endPct - startPct) * Math.Clamp(frac, 0, 1);
        var args = elevPrefix.Concat(["pacman", "-U", "--noconfirm", "--", pkgPath]).ToArray();

        var code = await RunStreamingProcessAsync(elevProg, args, line =>
        {
            AppendPkgLog(line);
            var lower = line.ToLowerInvariant();
            if (lower.Contains("loading packages")) SetPkgProgress(Map(0.08), "Loading package…");
            else if (lower.Contains("resolving dependencies")) SetPkgProgress(Map(0.18), "Resolving dependencies…");
            else if (lower.Contains("looking for conflicting")) SetPkgProgress(Map(0.28), "Checking for conflicts…");
            else if (lower.Contains("checking keyring")) SetPkgProgress(Map(0.38), "Verifying keyring…");
            else if (lower.Contains("checking package integrity")) SetPkgProgress(Map(0.48), "Verifying package integrity…");
            else if (lower.Contains("loading package files")) SetPkgProgress(Map(0.58), "Loading package files…");
            else if (lower.Contains("checking for file conflicts")) SetPkgProgress(Map(0.68), "Checking for file conflicts…");
            else if (lower.Contains("checking available disk space")) SetPkgProgress(Map(0.75), "Checking disk space…");
            else if (lower.Contains("processing package changes") || lower.StartsWith("installing ") || lower.StartsWith("upgrading ") || lower.StartsWith("reinstalling "))
                SetPkgProgress(Map(0.84), line.TrimStart(':', ' '));
            else if (lower.Contains("running post-transaction hooks")) SetPkgProgress(Map(0.90), "Running post-transaction hooks…");
            else
            {
                var hookMatch = Regex.Match(line, @"^\((\d+)/(\d+)\)\s+(.+)");
                if (hookMatch.Success && int.TryParse(hookMatch.Groups[1].Value, out var step) && int.TryParse(hookMatch.Groups[2].Value, out var total) && total > 0)
                {
                    var frac = 0.88 + 0.11 * ((double)step / total);
                    SetPkgProgress(Map(frac), hookMatch.Groups[3].Value.Trim());
                }
            }
        }, token);
        return code == 0;
    }

    private async Task<int> RunStreamingProcessAsync(string program, string[] arguments, Action<string> onLine, CancellationToken token)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        start.Environment["LC_ALL"] = "C";
        foreach (var arg in arguments) start.ArgumentList.Add(arg);

        using var proc = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {program}.");
        _pkgProcess = proc;
        proc.StandardInput.Close();

        using var reg = token.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        async Task Pump(StreamReader reader)
        {
            while (await reader.ReadLineAsync(token) is { } line)
            {
                if (line.Length > 0) onLine(line);
            }
        }

        await Task.WhenAll(Pump(proc.StandardOutput), Pump(proc.StandardError), proc.WaitForExitAsync(token));
        return proc.ExitCode;
    }

    private void PkgCancel_Click(object? sender, RoutedEventArgs e)
    {
        if (_pkgInstalling)
        {
            PkgCancelBtn.IsEnabled = false;
            PkgStageText.Text = "Cancelling…";
            _pkgCts?.Cancel();
            try { if (_pkgProcess is { HasExited: false } p) p.Kill(entireProcessTree: true); } catch { }
            return;
        }
        ClosePackageInstaller();
    }

    private void ClosePackageInstaller()
    {
        _pkgCts?.Cancel();
        _pkgCts?.Dispose();
        _pkgCts = null;
        PackageInstallLayer.IsVisible = false;
        FilesList.Focus();
    }

    private void PkgCopyLog_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard && _pkgLogBuffer.Length > 0)
        {
            _ = clipboard.SetTextAsync(_pkgLogBuffer.ToString());
            SetStatus("Copied installation log to clipboard");
        }
    }
}
