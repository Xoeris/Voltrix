using System.Diagnostics;
using System.Text.RegularExpressions;

namespace VoltArx.Services;

public sealed record CompressRequest(
    IReadOnlyList<string> Sources, string Output, string Format, int Level,
    string Password = "", bool EncryptNames = false, string VolumeSize = "", bool Solid = true,
    bool UpdateExisting = false, bool TestAfter = false);

/// <summary>Creates archives with 7z (zip, 7z) and tar (tar and compressed tar), as chosen in the compress window.</summary>
public static partial class Compressor
{
    public static readonly string[] Formats = ["xoarx", "zip", "7z", "tar", "tar.gz", "tar.xz", "tar.zst"];

    public static bool UsesSevenZip(string format) => format is "zip" || IsSevenZipData(format);

    /// <summary>.xoarx is XoArx's own extension; the data inside is 7z (LZMA2).</summary>
    public static bool IsSevenZipData(string format) => format is "7z" or "xoarx";

    /// <summary>Compresses the sources. The result is built beside the target and moved into place only when it is complete.</summary>
    public static async Task RunAsync(CompressRequest request, IProgress<int>? progress, CancellationToken cancel)
    {
        var output = Path.GetFullPath(request.Output);
        if (request.Sources.Any(source => Path.GetFullPath(source) == output))
            throw new IOException("The archive cannot be one of the files being compressed.");
        var split = request.VolumeSize.Length > 0;
        if (split && !SizePattern().IsMatch(request.VolumeSize))
            throw new IOException("Volume size must look like 100m, 700m or 4g.");
        if (split && (File.Exists(output) || File.Exists(output + ".001")))
            throw new IOException("Split archives cannot replace an existing file. Choose another name.");
        var update = request.UpdateExisting && File.Exists(output) && !split;
        var work = Path.Combine(Path.GetDirectoryName(output)!, $".voltarx-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        try
        {
            var temporary = Path.Combine(work, Path.GetFileName(output));
            if (update) File.Copy(output, temporary);
            if (UsesSevenZip(request.Format))
            {
                var arguments = new List<string> { "a", "-t" + (IsSevenZipData(request.Format) ? "7z" : request.Format), "-mx=" + request.Level, "-bsp1", "-y", "-spd" };
                if (IsSevenZipData(request.Format)) arguments.Add("-ms=" + (request.Solid && !update ? "on" : "off"));
                if (split) arguments.Add("-v" + request.VolumeSize);
                if (request.Password.Length > 0)
                {
                    arguments.Add("-p");        // asked on stdin, so the password never shows in the process list
                    if (request.Format == "zip") arguments.Add("-mem=AES256");
                    else if (request.EncryptNames) arguments.Add("-mhe=on");
                }
                arguments.Add("--");
                arguments.Add(temporary);
                arguments.AddRange(request.Sources.Select(Path.GetFullPath));
                await ProcessAsync("7z", arguments, request.Password, progress, cancel);
                if (request.TestAfter)
                {
                    var test = new List<string> { "t", "-bsp1", "--" };       // 7z asks for the password if it needs one
                    test.Add(split ? temporary + ".001" : temporary);
                    await ProcessAsync("7z", test, request.Password, progress, cancel);
                }
            }
            else
            {
                var arguments = new List<string>();
                var filter = request.Format switch
                {
                    "tar.gz" => $"gzip -{Math.Clamp(request.Level, 1, 9)}",
                    "tar.xz" => $"xz -T0 -{request.Level}",
                    "tar.zst" => $"zstd -T0 -{Math.Clamp(request.Level * 2, 1, 19)}",
                    _ => null,
                };
                if (filter is not null) arguments.AddRange(["-I", filter]);
                arguments.AddRange(["-cf", temporary]);
                foreach (var source in request.Sources.Select(s => Path.TrimEndingDirectorySeparator(Path.GetFullPath(s))))
                    arguments.AddRange(["-C", Path.GetDirectoryName(source)!, "--add-file=" + Path.GetFileName(source)]);
                await ProcessAsync("tar", arguments, "", null, cancel);
                if (request.TestAfter) await ProcessAsync("tar", ["-tf", temporary], "", null, cancel);
            }
            foreach (var file in Directory.GetFiles(work))
                File.Move(file, Path.Combine(Path.GetDirectoryName(output)!, Path.GetFileName(file)), overwrite: !split);
        }
        finally
        {
            Directory.Delete(work, recursive: true);       // only our own temporary folder
        }
    }

    private static async Task ProcessAsync(string program, IReadOnlyList<string> arguments, string password,
        IProgress<int>? progress, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {program}.");
        using var stop = cancel.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
        if (password.Length > 0)
        {
            await process.StandardInput.WriteLineAsync(password);
            await process.StandardInput.WriteLineAsync(password);   // 7z asks twice when creating
        }
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var buffer = new char[512];
        int read;
        while ((read = await process.StandardOutput.ReadAsync(buffer)) > 0)
            if (PercentPattern().Matches(new string(buffer, 0, read)) is { Count: > 0 } found)
                progress?.Report(int.Parse(found[^1].Groups[1].Value));
        await process.WaitForExitAsync();
        cancel.ThrowIfCancellationRequested();
        var message = (await errors).Trim();
        if (process.ExitCode != 0)
            throw new IOException(message.Length > 0 ? message : $"{program} failed with code {process.ExitCode}.");
    }

    [GeneratedRegex(@"^[1-9]\d*[bkmg]$")] private static partial Regex SizePattern();
    [GeneratedRegex(@"(\d{1,3})%")] private static partial Regex PercentPattern();
}
