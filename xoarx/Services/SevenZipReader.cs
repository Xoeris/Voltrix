using System.Diagnostics;
using System.Globalization;

namespace VoltArx.Services;

/// <summary>Reading .xoarx archives (XoArx's own extension; the data inside is 7z), .7z files and password zips, through 7z.</summary>
public static class SevenZipReader
{
    // Passwords the user typed, kept in memory only, for as long as XoArx runs.
    private static readonly Dictionary<string, string> Passwords = new(StringComparer.Ordinal);
    private static readonly HashSet<string> LockedZips = new(StringComparer.Ordinal);

    public static bool Handles(string path) => path.EndsWith(".xoarx", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".7z", StringComparison.OrdinalIgnoreCase) || LockedZips.Contains(Path.GetFullPath(path));

    /// <summary>
    /// True when the archive can be read: it needs no password, or <paramref name="password"/> is right (it is then
    /// remembered). False when a password is needed or wrong. Throws for damaged archives.
    /// </summary>
    public static bool TryUnlock(string archive, string? password = null)
    {
        var full = Path.GetFullPath(archive);
        var zip = full.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        if (!zip && !Handles(full)) return true;
        if (password is not null) Passwords[full] = password;
        try
        {
            var locked = ReadEntries(archive, out var encrypted);
            if (encrypted is null) return true;
            if (zip) LockedZips.Add(full);       // .NET cannot read encrypted zips, so 7z takes over
            if (!Passwords.ContainsKey(full)) return false;
            // File names were readable, so check the password against the smallest encrypted file.
            Run(archive, ["t", "-spd", "--", archive, encrypted]);
            return true;
        }
        catch (ArchivePasswordException)
        {
            if (zip) LockedZips.Add(full);
            Passwords.Remove(full);
            return false;
        }
    }

    public static List<ArchiveEntryModel> ReadEntries(string archive) => ReadEntries(archive, out _);

    private static List<ArchiveEntryModel> ReadEntries(string archive, out string? smallestEncrypted)
    {
        smallestEncrypted = null;
        var smallest = long.MaxValue;
        var list = new List<ArchiveEntryModel>();
        var fields = new Dictionary<string, string>();
        foreach (var line in Run(archive, ["l", "-slt", "-ba", "--", archive]).Split('\n').Append(""))
        {
            var split = line.IndexOf(" = ", StringComparison.Ordinal);
            if (split > 0) { fields[line[..split]] = line[(split + 3)..].TrimEnd('\r'); continue; }
            if (fields.TryGetValue("Path", out var name))
            {
                var folder = fields.GetValueOrDefault("Attributes", "").StartsWith('D') || fields.GetValueOrDefault("Folder") == "+";
                long Number(string key) => long.TryParse(fields.GetValueOrDefault(key), out var n) ? n : 0;
                DateTime.TryParse(fields.GetValueOrDefault("Modified"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var modified);
                if (!folder && fields.GetValueOrDefault("Encrypted") == "+" && Number("Size") < smallest)
                    (smallest, smallestEncrypted) = (Number("Size"), name);
                list.Add(new ArchiveEntryModel
                {
                    FullName = folder ? name + "/" : name, Name = Path.GetFileName(name), Size = Number("Size"), Packed = Number("Packed Size"),
                    Modified = modified, Crc32 = fields.GetValueOrDefault("CRC", "-"), IsFolder = folder,
                });
            }
            fields.Clear();
        }
        return list;
    }

    /// <summary>Unpacks the named files into <paramref name="folder"/>, an empty private folder the caller moves them out of.</summary>
    public static void ExtractTo(string archive, IEnumerable<string> names, string folder, CancellationToken cancel)
    {
        var list = folder + ".list";       // a list file: thousands of names do not fit on a command line
        File.WriteAllLines(list, names);
        try { Run(archive, ["x", "-y", "-spd", "-o" + folder, "-i@" + list, "--", archive], cancel); }
        finally { File.Delete(list); }
    }

    private static string Run(string archive, string[] arguments, CancellationToken cancel = default)
    {
        var start = new ProcessStartInfo("7z")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("Could not start 7z.");
            using var stop = cancel.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
            // 7z asks on stdin only when it needs the password, so it never appears in the process list.
            if (Passwords.TryGetValue(Path.GetFullPath(archive), out var password)) process.StandardInput.WriteLine(password);
            process.StandardInput.Close();
            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            cancel.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
            {
                if (errors.Result.Contains("Wrong password", StringComparison.OrdinalIgnoreCase) || output.Contains("Enter password"))
                    throw new ArchivePasswordException();
                throw new IOException("7z could not read this archive. " + errors.Result.Trim());
            }
            return output;
        }
        catch (System.ComponentModel.Win32Exception error) { throw new IOException("7z is not installed.", error); }
    }
}

public sealed class ArchivePasswordException() : IOException("The password is missing or wrong.");
