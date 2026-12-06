using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;

namespace Voltrix.Filewave;

/// <summary>
/// The DEVICES section: every kind of storage the system can show as a folder.
///   • Mounted drives (system, USB disks, SD cards, optical discs) — open directly, Eject for removable ones.
///   • Unmounted drives and partitions — mounted on click with udisks (udisksctl), then opened.
///   • Phones (Android MTP), iPhone/iPad, cameras (PTP) — detected from USB, mounted on click through gvfs (gio) or,
///     for Apple devices, ifuse; already-mounted gvfs/FUSE phones and cameras are listed as folders.
///   • Network shares (SMB/CIFS, NFS, SSHFS, rclone, WebDAV via gvfs) that are mounted.
/// Each device is a plain folder once mounted, so every Filewave feature works on it.
/// </summary>
public partial class MainWindow
{
    private sealed record DeviceItem(string Key, string Title, string Icon, string? Detail, string? Path,
        Func<Task>? Open = null, Func<Task>? Eject = null, string EjectLabel = "Eject");

    private static string RuntimeDir => Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? $"/run/user/{Environment.UserName}";
    private static string GvfsRoot => System.IO.Path.Combine(RuntimeDir, "gvfs");
    private static string FuseDeviceRoot => System.IO.Path.Combine(RuntimeDir, "voltrix-devices");

    private static async Task<(int Code, string Output, string Error)> RunToolAsync(TimeSpan timeout, string program, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return (-1, "", $"could not start {program}");
            using var cancel = new CancellationTokenSource(timeout);
            var output = process.StandardOutput.ReadToEndAsync(cancel.Token);
            var error = process.StandardError.ReadToEndAsync(cancel.Token);
            await process.WaitForExitAsync(cancel.Token);
            return (process.ExitCode, await output, await error);
        }
        catch (OperationCanceledException) { return (-1, "", $"{program} did not answer in time"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return (-1, "", ex.Message); }
    }

    private static bool HasTool(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "/usr/bin").Split(':').Any(directory => File.Exists(System.IO.Path.Combine(directory, name)));

    // ------------------------------------------------------------------ discovery

    private sealed record BlockDevice(string Path, string? Label, string Size, string Type, string? MountPoint, bool Removable, string? FsType, string? Transport, string? Model, string? Parent);

    private static List<BlockDevice> ReadBlockDevices()
    {
        var list = new List<BlockDevice>();
        try
        {
            var start = new ProcessStartInfo("lsblk", "-J -o PATH,LABEL,SIZE,TYPE,MOUNTPOINT,RM,HOTPLUG,FSTYPE,TRAN,MODEL,PKNAME") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var process = Process.Start(start);
            if (process is null) return list;
            var text = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(1500)) { try { process.Kill(); } catch (InvalidOperationException) { } return list; }
            using var document = JsonDocument.Parse(text);
            void Walk(JsonElement devices, string? parentTransport, string? parentModel)
            {
                foreach (var device in devices.EnumerateArray())
                {
                    string? Str(string name) => device.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    bool Bool(string name) => device.TryGetProperty(name, out var value) && (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && value.GetString() == "1"));
                    var transport = Str("tran") ?? parentTransport;
                    var model = Str("model") ?? parentModel;
                    var isExternalBus = transport is "usb" or "thunderbolt" or "ieee1394" or "mmc";
                    list.Add(new BlockDevice(Str("path") ?? "", Str("label"), Str("size") ?? "", Str("type") ?? "", Str("mountpoint"),
                        Bool("rm") || Bool("hotplug") || isExternalBus, Str("fstype"), transport, model?.Trim(), Str("pkname")));
                    if (device.TryGetProperty("children", out var children)) Walk(children, transport, model);
                }
            }
            if (document.RootElement.TryGetProperty("blockdevices", out var root)) Walk(root, null, null);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or JsonException) { }
        return list;
    }

    private sealed record UsbDevice(string Id, string Vendor, string Product, string Manufacturer, string Name, string Kind);

    /// <summary>Phones, tablets and cameras on USB, from sysfs: MTP/PTP use interface class 06 ("still image"); Apple is vendor 05ac.</summary>
    private static List<UsbDevice> ReadUsbMediaDevices()
    {
        var result = new List<UsbDevice>();
        try
        {
            foreach (var directory in Directory.EnumerateDirectories("/sys/bus/usb/devices"))
            {
                string Read(string file) { try { return File.ReadAllText(System.IO.Path.Combine(directory, file)).Trim(); } catch (Exception) { return ""; } }
                var vendor = Read("idVendor");
                if (vendor.Length == 0) continue;
                var product = Read("product");
                var manufacturer = Read("manufacturer");
                var interfaces = Directory.EnumerateDirectories(directory, System.IO.Path.GetFileName(directory) + ":*").ToList();
                var classes = interfaces.Select(i => { try { return File.ReadAllText(System.IO.Path.Combine(i, "bInterfaceClass")).Trim(); } catch (Exception) { return ""; } }).ToList();
                var names = interfaces.Select(i => { try { return File.ReadAllText(System.IO.Path.Combine(i, "interface")).Trim(); } catch (Exception) { return ""; } }).ToList();
                string? kind = null;
                if (vendor == "05ac" && (product.Contains("iPhone", StringComparison.OrdinalIgnoreCase) || product.Contains("iPad", StringComparison.OrdinalIgnoreCase) || product.Contains("iPod", StringComparison.OrdinalIgnoreCase)))
                    kind = "apple";
                else if (names.Any(name => name.Contains("MTP", StringComparison.OrdinalIgnoreCase)))
                    kind = "mtp";
                else if (classes.Contains("06"))
                    kind = names.Any(name => name.Contains("PTP", StringComparison.OrdinalIgnoreCase)) || !names.Any(n => n.Length > 0) ? "ptp" : "mtp";
                if (kind is null) continue;
                var title = product.Length > 0 ? product : $"{manufacturer} device".Trim();
                if (manufacturer.Length > 0 && !title.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase) && kind != "apple") title = $"{manufacturer} {title}";
                result.Add(new UsbDevice(System.IO.Path.GetFileName(directory), vendor, Read("idProduct"), manufacturer, title, kind));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }

    private static readonly string[] NetworkFsTypes = ["cifs", "smb3", "smbfs", "nfs", "nfs4", "fuse.sshfs", "fuse.rclone", "fuse.davfs", "davfs", "fuse.s3fs", "9p"];
    private static readonly string[] DeviceFuseTypes = ["fuse.jmtpfs", "fuse.simple-mtpfs", "fuse.go-mtpfs", "fuse.aft-mtp-mount", "fuse.ifuse", "fuse.gphotofs", "fuse.android-file-transfer"];

    private static List<(string Device, string MountPoint, string Type, string Options)> ReadMountsWithType()
    {
        var mounts = new List<(string, string, string, string)>();
        try
        {
            foreach (var line in File.ReadLines("/proc/self/mounts"))
            {
                var fields = line.Split(' ');
                if (fields.Length >= 4) mounts.Add((fields[0], Unescape(fields[1]), fields[2], fields[3]));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return mounts;
    }

    private static bool IsMountReadOnly(string? options) =>
        !string.IsNullOrEmpty(options) && options.Split(',').Any(o => o.Trim() == "ro");

    /// <summary>An internal Windows partition: NTFS or BitLocker on a non-removable disk. USB sticks stay listed.</summary>
    private static bool IsWindowsDisk(BlockDevice? block) =>
        block is { Removable: false } && block.FsType is "ntfs" or "ntfs3" or "BitLocker";

    private List<DeviceItem> DiscoverDevices()
    {
        var items = new List<DeviceItem>();
        var blocks = ReadBlockDevices();
        var mounts = ReadMountsWithType();

        // 1. Mounted local drives (existing behaviour, now with Eject for removable media and auto RW remount if RO).
        var seenMountDevices = new HashSet<string>(StringComparer.Ordinal);
        var mountedLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in UserVisibleMounts(ReadMounts()))
        {
            var mountEntry = mounts.FirstOrDefault(m => m.MountPoint == device.MountPoint);
            // Skip stale/orphaned kernel mounts whose backing /dev/* node no longer exists (e.g. a USB drive that
            // re-enumerated from /dev/sda1 to /dev/sdb1 while the old mount remained in /proc/self/mounts).
            if (!string.IsNullOrEmpty(mountEntry.Device) && mountEntry.Device.StartsWith("/dev/", StringComparison.Ordinal))
            {
                if (!File.Exists(mountEntry.Device)) continue;
                if (!seenMountDevices.Add(mountEntry.Device)) continue;
            }
            var block = blocks.FirstOrDefault(b => b.MountPoint == device.MountPoint)
                ?? (!string.IsNullOrEmpty(mountEntry.Device) ? blocks.FirstOrDefault(b => b.Path == mountEntry.Device) : null);
            if (_hideWindowsDisks && IsWindowsDisk(block)) continue;
            var removable = block is { Removable: true } || block?.Type == "rom";
            var isReadOnlyExternal = block is { Removable: true } && block.Type != "rom" && IsMountReadOnly(mountEntry.Options);
            var title = device.MountPoint == "/" ? "Filesystem" : block?.Label ?? System.IO.Path.GetFileName(device.MountPoint.TrimEnd('/'));
            if (!string.IsNullOrWhiteSpace(block?.Label)) mountedLabels.Add(block.Label);
            var icon = block?.Type == "rom" ? "IconDisc" : removable ? "IconUsb" : "IconDrive";
            var detail = isReadOnlyExternal ? "Read-only · click to remount RW" : FreeSpaceText(device.MountPoint);
            items.Add(new DeviceItem("mount:" + device.MountPoint, title, icon, detail, device.MountPoint,
                Open: isReadOnlyExternal && block is not null ? () => RemountExternalReadWriteAsync(block, device.MountPoint) : null,
                Eject: removable && block is not null ? () => EjectBlockAsync(block, blocks) : null));
        }

        // 2. Drives and partitions that have a filesystem but are not mounted: mount on click.
        foreach (var block in blocks.Where(b => b.MountPoint is null && !string.IsNullOrEmpty(b.FsType)
                     && b.FsType is not ("swap" or "crypto_LUKS" or "LVM2_member" or "linux_raid_member")
                     && (b.Type is "part" or "disk" or "rom")))
        {
            if (seenMountDevices.Contains(block.Path)) continue;
            if (!string.IsNullOrWhiteSpace(block.Label) && mountedLabels.Contains(block.Label)) continue;
            if (!block.Removable && SizeInBytes(block.Size) < 1L << 30) continue;   // skip small internal system partitions (EFI, recovery)
            if (_hideWindowsDisks && IsWindowsDisk(block)) continue;
            var name = block.Label ?? (block.Type == "rom" ? "Optical disc" : block.FsType == "ntfs" && !block.Removable ? "Windows" : block.Model ?? System.IO.Path.GetFileName(block.Path));
            var icon = block.Type == "rom" ? "IconDisc" : block.Removable ? "IconUsb" : "IconDrive";
            items.Add(new DeviceItem("block:" + block.Path, name, icon, $"{block.Size} · not mounted — click to mount", null,
                Open: () => MountBlockAsync(block)));
        }

        // 3. Phones, iPhones and cameras mounted through gvfs or a FUSE tool.
        var mountedKinds = new HashSet<string>();
        try
        {
            if (Directory.Exists(GvfsRoot))
            {
                foreach (var directory in Directory.EnumerateDirectories(GvfsRoot))
                {
                    var name = System.IO.Path.GetFileName(directory);
                    var scheme = name.Split(':')[0];
                    var host = System.Text.RegularExpressions.Regex.Match(name, "(?:host|server)=([^,]+)").Groups[1].Value.Replace('_', ' ');
                    var share = System.Text.RegularExpressions.Regex.Match(name, "share=([^,]+)").Groups[1].Value;
                    var (icon, kind, label) = scheme switch
                    {
                        "mtp" => ("IconPhone", "mtp", "Phone"),
                        "afc" => ("IconPhone", "apple", "iPhone / iPad"),
                        "gphoto2" => ("IconCamera", "ptp", "Camera"),
                        "smb-share" or "smb" => ("IconNetwork", "net", "Windows share"),
                        "sftp" or "ftp" or "dav" or "davs" or "nfs" => ("IconNetwork", "net", scheme.ToUpperInvariant()),
                        _ => ("IconDrive", "other", scheme),
                    };
                    mountedKinds.Add(kind);
                    var title = share.Length > 0 ? $"{share} on {host}" : host.Length > 0 ? host : name;
                    items.Add(new DeviceItem("gvfs:" + name, title, icon, label, directory,
                        Eject: () => UnmountGvfsAsync(directory), EjectLabel: kind == "net" ? "Disconnect" : "Eject"));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        foreach (var (_, mountPoint, type, _) in mounts.Where(m => DeviceFuseTypes.Contains(m.Type)))
        {
            var kind = type.Contains("ifuse") ? "apple" : type.Contains("gphoto") ? "ptp" : "mtp";
            mountedKinds.Add(kind);
            items.Add(new DeviceItem("fuse:" + mountPoint, System.IO.Path.GetFileName(mountPoint), kind == "ptp" ? "IconCamera" : "IconPhone",
                kind == "apple" ? "iPhone / iPad" : kind == "ptp" ? "Camera" : "Phone", mountPoint, Eject: () => UnmountFuseAsync(mountPoint)));
        }

        // 4. USB phones/cameras that are plugged in but not mounted yet: mount on click.
        foreach (var usb in ReadUsbMediaDevices())
        {
            if (mountedKinds.Contains(usb.Kind)) continue;
            var detail = usb.Kind switch { "apple" => "iPhone / iPad · click to open", "ptp" => "Camera · click to open", _ => "Phone · click to open" };
            items.Add(new DeviceItem("usb:" + usb.Id, usb.Name, usb.Kind == "ptp" ? "IconCamera" : "IconPhone", detail, null,
                Open: () => MountUsbMediaAsync(usb)));
        }

        // 5. Mounted network shares.
        foreach (var (device, mountPoint, type, _) in mounts.Where(m => NetworkFsTypes.Contains(m.Type)))
        {
            var title = type.StartsWith("nfs", StringComparison.Ordinal) || type is "cifs" or "smb3" ? device.TrimStart('/').Replace("//", "") : System.IO.Path.GetFileName(mountPoint);
            items.Add(new DeviceItem("net:" + mountPoint, title, "IconNetwork", type.Replace("fuse.", "").ToUpperInvariant(), mountPoint,
                Eject: type.StartsWith("fuse.", StringComparison.Ordinal) ? () => UnmountFuseAsync(mountPoint) : null, EjectLabel: "Disconnect"));
        }
        return items;
    }

    private static long SizeInBytes(string size)
    {
        if (size.Length < 2) return 0;
        var unit = char.ToUpperInvariant(size[^1]);
        if (!double.TryParse(size[..^1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value)) return 0;
        return (long)(value * unit switch { 'K' => 1L << 10, 'M' => 1L << 20, 'G' => 1L << 30, 'T' => 1L << 40, _ => 1 });
    }

    // ------------------------------------------------------------------ actions

    private async Task RemountExternalReadWriteAsync(BlockDevice block, string currentMountPoint)
    {
        SetStatus($"Remounting {block.Label ?? block.Path} read-write…");
        if (File.Exists("/usr/local/sbin/voltrix-external-mount"))
        {
            var helper = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "/usr/local/sbin/voltrix-external-mount", block.Path);
            if (helper.Code == 0)
            {
                BuildSidebar(rebuildIfChanged: true);
                var updated = await RunToolAsync(TimeSpan.FromSeconds(5), "findmnt", "-rn", "--source", block.Path, "-o", "TARGET");
                var target = updated.Code == 0 && updated.Output.Trim() is { Length: > 0 } mp ? mp.Split('\n')[0].Trim() : currentMountPoint;
                SetStatus($"{block.Label ?? block.Path} mounted read-write.");
                Navigate(target);
                return;
            }
        }
        await RunToolAsync(TimeSpan.FromSeconds(15), "sudo", "-n", "mount", "-o", "remount,rw", "--", currentMountPoint);
        BuildSidebar(rebuildIfChanged: true);
        Navigate(currentMountPoint);
    }

    private async Task MountBlockAsync(BlockDevice block)
    {
        SetStatus($"Mounting {block.Label ?? block.Path}…");
        var existing = await RunToolAsync(TimeSpan.FromSeconds(5), "findmnt", "-rn", "--source", block.Path, "-o", "TARGET,OPTIONS");
        if (existing.Code == 0 && existing.Output.Trim() is { Length: > 0 } alreadyLine)
        {
            var parts = alreadyLine.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var firstMount = parts[0].Trim();
            if (block.Removable && block.Type != "rom" && parts.Length > 1 && IsMountReadOnly(parts[1]))
            {
                await RemountExternalReadWriteAsync(block, firstMount);
                return;
            }
            BuildSidebar(rebuildIfChanged: true);
            Navigate(firstMount);
            return;
        }

        // Prefer Voltrix's dedicated external RW mounter for external non-optical disks so dirty NTFS / uid ownership always mount RW.
        if (block.Removable && block.Type != "rom" && File.Exists("/usr/local/sbin/voltrix-external-mount"))
        {
            var helper = await RunToolAsync(TimeSpan.FromSeconds(35), "sudo", "-n", "/usr/local/sbin/voltrix-external-mount", block.Path);
            if (helper.Code == 0)
            {
                var mounted = await RunToolAsync(TimeSpan.FromSeconds(5), "findmnt", "-rn", "--source", block.Path, "-o", "TARGET");
                if (mounted.Code == 0 && mounted.Output.Trim() is { Length: > 0 } target)
                {
                    BuildSidebar(rebuildIfChanged: true);
                    Navigate(target.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim());
                    return;
                }
            }
        }

        string? udisksError = null;
        if (HasTool("udisksctl"))
        {
            var result = block.Type == "rom"
                ? await RunToolAsync(TimeSpan.FromSeconds(30), "udisksctl", "mount", "-b", block.Path)
                : await RunToolAsync(TimeSpan.FromSeconds(30), "udisksctl", "mount", "-b", block.Path, "-o", "rw");
            // "Mounted /dev/sdb1 at /run/media/user/LABEL"
            var match = System.Text.RegularExpressions.Regex.Match(result.Output, @" at (.+?)\.?\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (result.Code == 0 && match.Success)
            {
                var path = match.Groups[1].Value.Trim();
                // Verify it did not silently fall back to read-only.
                var optCheck = await RunToolAsync(TimeSpan.FromSeconds(5), "findmnt", "-rn", "--target", path, "-o", "OPTIONS");
                if (block.Type != "rom" && optCheck.Code == 0 && IsMountReadOnly(optCheck.Output.Trim()))
                {
                    await RemountExternalReadWriteAsync(block, path);
                    return;
                }
                BuildSidebar(rebuildIfChanged: true);
                Navigate(path);
                return;
            }
            udisksError = (result.Error.Length > 0 ? result.Error : result.Output).Trim();
        }

        var (ok, mountPath, sudoError) = await MountBlockWithSudoAsync(block);
        if (ok && mountPath is not null)
        {
            BuildSidebar(rebuildIfChanged: true);
            Navigate(mountPath);
            return;
        }

        var message = !string.IsNullOrWhiteSpace(sudoError) ? sudoError : udisksError ?? "Mount failed.";
        SetStatus($"Could not mount {block.Path}: {message}");
    }

    private static string SanitizeMountName(string? raw, string fallback)
    {
        var candidate = string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();
        var cleaned = new string(candidate.Select(c => c is '/' or '\0' ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) || cleaned is "." or ".." ? fallback : cleaned;
    }

    private static async Task<(bool Ok, string? MountPoint, string Error)> MountBlockWithSudoAsync(BlockDevice block)
    {
        var fs = block.FsType?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(fs))
        {
            var probe = await RunToolAsync(TimeSpan.FromSeconds(5), "sudo", "-n", "blkid", "-p", "-s", "TYPE", "-o", "value", "--", block.Path);
            if (probe.Code == 0) fs = probe.Output.Trim().ToLowerInvariant();
        }
        if (string.IsNullOrEmpty(fs))
            return (false, null, $"Cannot determine filesystem type for {block.Path}");

        var uidRes = await RunToolAsync(TimeSpan.FromSeconds(3), "id", "-u");
        var gidRes = await RunToolAsync(TimeSpan.FromSeconds(3), "id", "-g");
        var uid = uidRes.Code == 0 ? uidRes.Output.Trim() : "";
        var gid = gidRes.Code == 0 ? gidRes.Output.Trim() : "";
        if (!int.TryParse(uid, out _) || !int.TryParse(gid, out _))
            return (false, null, "Cannot determine mount ownership.");

        var devName = System.IO.Path.GetFileName(block.Path);
        var folderName = SanitizeMountName(block.Label, devName);
        var baseDir = System.IO.Path.Combine("/run/media", Environment.UserName);
        var mountPoint = System.IO.Path.Combine(baseDir, folderName);
        var check = await RunToolAsync(TimeSpan.FromSeconds(3), "findmnt", "-rn", "--mountpoint", mountPoint);
        if (check.Code == 0)
            mountPoint = System.IO.Path.Combine(baseDir, $"{folderName}_{devName}");

        var mk = await RunToolAsync(TimeSpan.FromSeconds(5), "sudo", "-n", "mkdir", "-p", "--", mountPoint);
        if (mk.Code != 0)
            return (false, null, (mk.Error.Length > 0 ? mk.Error : mk.Output).Trim());

        (int Code, string Output, string Error) res;
        if (fs is "ntfs" or "ntfs3")
        {
            var opts = $"rw,nosuid,nodev,uid={uid},gid={gid},umask=022";
            res = (Code: -1, Output: "", Error: "");
            if (HasTool("mount.ntfs-3g"))
            {
                res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "ntfs-3g", "-o", opts + ",big_writes", "--", block.Path, mountPoint);
                if (res.Code != 0 && HasTool("ntfsfix"))
                {
                    await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "ntfsfix", "-d", "--", block.Path);
                    res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "ntfs-3g", "-o", opts + ",big_writes", "--", block.Path, mountPoint);
                }
            }
            if (res.Code != 0)
            {
                var ntfs3Opts = opts + ",iocharset=utf8";
                res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "ntfs3", "-o", ntfs3Opts, "--", block.Path, mountPoint);
                if (res.Code != 0 && HasTool("ntfsfix"))
                {
                    await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "ntfsfix", "-d", "--", block.Path);
                    res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "ntfs3", "-o", ntfs3Opts, "--", block.Path, mountPoint);
                }
                if (res.Code != 0)
                    res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "ntfs3", "-o", ntfs3Opts + ",force", "--", block.Path, mountPoint);
            }
        }
        else if (fs is "vfat" or "exfat" or "msdos")
        {
            var opts = $"rw,nosuid,nodev,uid={uid},gid={gid},umask=022";
            res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", fs, "-o", opts, "--", block.Path, mountPoint);
        }
        else if (fs == "hfsplus")
        {
            var opts = $"rw,force,nosuid,nodev,uid={uid},gid={gid},nls=utf8";
            res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-t", "hfsplus", "-o", opts, "--", block.Path, mountPoint);
        }
        else
        {
            res = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "mount", "-o", "rw,nosuid,nodev", "--", block.Path, mountPoint);
        }

        if (res.Code != 0)
        {
            await RunToolAsync(TimeSpan.FromSeconds(3), "sudo", "-n", "rmdir", "--", mountPoint);
            return (false, null, (res.Error.Length > 0 ? res.Error : res.Output).Trim());
        }
        return (true, mountPoint, "");
    }

    private async Task EjectBlockAsync(BlockDevice block, List<BlockDevice> all)
    {
        if (IsSameOrInside(_currentPath, block.MountPoint ?? "\0")) Navigate(Home);
        SetStatus($"Ejecting {block.Label ?? block.Path}…");
        var unmount = HasTool("udisksctl")
            ? await RunToolAsync(TimeSpan.FromSeconds(30), "udisksctl", "unmount", "-b", block.Path)
            : (Code: -1, Output: "", Error: "");
        if (unmount.Code != 0 && block.MountPoint is { Length: > 0 } mp)
        {
            unmount = await RunToolAsync(TimeSpan.FromSeconds(30), "sudo", "-n", "umount", "--", mp);
            if (unmount.Code == 0 && mp.StartsWith("/run/media/", StringComparison.Ordinal))
                await RunToolAsync(TimeSpan.FromSeconds(3), "sudo", "-n", "rmdir", "--", mp);
        }
        if (unmount.Code != 0) { SetStatus($"Could not unmount: {(unmount.Error.Length > 0 ? unmount.Error : unmount.Output).Trim()} (is a file still open?)"); return; }
        // Power off the whole USB disk once none of its partitions is mounted, so it is safe to unplug.
        var disk = block.Type == "disk" ? block.Path : block.Parent is { Length: > 0 } parent ? "/dev/" + parent : null;
        if (HasTool("udisksctl") && disk is not null && block.Type != "rom" && !all.Any(b => b.Parent == System.IO.Path.GetFileName(disk) && b.MountPoint is not null && b.Path != block.Path))
            await RunToolAsync(TimeSpan.FromSeconds(15), "udisksctl", "power-off", "-b", disk);
        SetStatus($"{block.Label ?? block.Path} can be removed safely.");
        BuildSidebar(rebuildIfChanged: true);
    }

    private async Task UnmountGvfsAsync(string directory)
    {
        if (IsSameOrInside(_currentPath, directory)) Navigate(Home);
        var result = await RunToolAsync(TimeSpan.FromSeconds(20), "gio", "mount", "-u", directory);
        SetStatus(result.Code == 0 ? "Device disconnected." : $"Could not disconnect: {result.Error.Trim()}");
        BuildSidebar(rebuildIfChanged: true);
    }

    private async Task UnmountFuseAsync(string mountPoint)
    {
        if (IsSameOrInside(_currentPath, mountPoint)) Navigate(Home);
        var tool = HasTool("fusermount3") ? "fusermount3" : "fusermount";
        var result = await RunToolAsync(TimeSpan.FromSeconds(20), tool, "-u", mountPoint);
        SetStatus(result.Code == 0 ? "Device disconnected." : $"Could not disconnect: {result.Error.Trim()}");
        if (result.Code == 0 && mountPoint.StartsWith(FuseDeviceRoot, StringComparison.Ordinal)) { try { Directory.Delete(mountPoint); } catch (IOException) { } }
        BuildSidebar(rebuildIfChanged: true);
    }

    /// <summary>Mounts a phone, iPhone or camera: gvfs first (covers Android MTP, Apple AFC and PTP cameras), then ifuse for
    /// Apple devices. Tells the user exactly what to install when neither is available.</summary>
    private async Task MountUsbMediaAsync(UsbDevice usb)
    {
        SetStatus($"Opening {usb.Name}… (unlock the phone and allow file access if it asks)");
        if (HasTool("gio"))
        {
            var volumes = await RunToolAsync(TimeSpan.FromSeconds(10), "gio", "mount", "-li");
            var scheme = usb.Kind switch { "apple" => "afc", "ptp" => "gphoto2", _ => "mtp" };
            var roots = System.Text.RegularExpressions.Regex.Matches(volumes.Output, $@"activation_root=({scheme}://\S+)")
                .Select(match => match.Groups[1].Value).Distinct().ToList();
            if (roots.Count == 0 && usb.Kind == "ptp")   // some phones in PTP mode appear as gphoto2 cameras only
                roots = System.Text.RegularExpressions.Regex.Matches(volumes.Output, @"activation_root=(gphoto2://\S+)").Select(m => m.Groups[1].Value).Distinct().ToList();
            foreach (var root in roots)
            {
                var result = await RunToolAsync(TimeSpan.FromSeconds(40), "gio", "mount", root);
                if (result.Code != 0 && !result.Error.Contains("already mounted", StringComparison.OrdinalIgnoreCase)) continue;
                // gvfs exposes it under $XDG_RUNTIME_DIR/gvfs/<scheme>:host=<host>
                for (var attempt = 0; attempt < 20; attempt++)
                {
                    var path = Directory.Exists(GvfsRoot) ? Directory.EnumerateDirectories(GvfsRoot).FirstOrDefault(d => System.IO.Path.GetFileName(d).StartsWith(scheme + ":", StringComparison.Ordinal)) : null;
                    if (path is not null) { BuildSidebar(rebuildIfChanged: true); Navigate(path); return; }
                    await Task.Delay(250);
                }
            }
        }
        if (usb.Kind == "apple" && HasTool("ifuse"))
        {
            var target = System.IO.Path.Combine(FuseDeviceRoot, usb.Name.Replace('/', '_'));
            Directory.CreateDirectory(target);
            var result = await RunToolAsync(TimeSpan.FromSeconds(30), "ifuse", target);
            if (result.Code == 0) { BuildSidebar(rebuildIfChanged: true); Navigate(target); return; }
            SetStatus($"Could not open the iPhone: {result.Error.Trim()} (unlock it and tap Trust)");
            return;
        }
        var package = usb.Kind switch { "apple" => "gvfs-afc (or ifuse)", "ptp" => "gvfs-gphoto2", _ => "gvfs-mtp" };
        SetStatus(roots_hint(usb) + $" Install {package} to browse it (sudo pacman -S gvfs {package.Split(' ')[0]}), then click it again.");

        static string roots_hint(UsbDevice device) => device.Kind == "mtp"
            ? $"{device.Name} is connected in file-transfer (MTP) mode, but no MTP support is installed."
            : $"{device.Name} is connected, but no support for it is installed.";
    }
}
