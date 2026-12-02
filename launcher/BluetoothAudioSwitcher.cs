using System.Diagnostics;

namespace VoltDsk;

/// <summary>
/// Watches PipeWire/PulseAudio for new sinks and makes a freshly connected Bluetooth audio device the default output,
/// moving playing streams onto it. Runs once per process even though every display creates a MainWindow.
/// </summary>
internal static class BluetoothAudioSwitcher
{
    private static int _started;

    public static void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) == 1) return;
        _ = Task.Run(WatchLoop);
    }

    private static async Task WatchLoop()
    {
        while (true)
        {
            try
            {
                var known = new HashSet<string>(ListSinks());
                using var process = Process.Start(new ProcessStartInfo("pactl", "subscribe")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    Environment = { ["LC_ALL"] = "C" }
                });
                if (process is null) { await Task.Delay(5000); continue; }
                string? line;
                while ((line = await process.StandardOutput.ReadLineAsync()) is not null)
                {
                    if (!line.Contains("'new' on sink ", StringComparison.Ordinal)) continue;
                    foreach (var sink in ListSinks())
                    {
                        if (!known.Add(sink)) continue;
                        if (BluetoothAddress(sink) is { } address) _ = SettleAndSwitchAsync(address);
                    }
                    known = new HashSet<string>(ListSinks());   // forget sinks that vanished (a profile change recreates them)
                }
            }
            catch (Exception) { }
            await Task.Delay(3000); // pactl exited (audio server restart); reconnect
        }
    }

    private static string[] ListSinks() =>
        Run("pactl", "list", "short", "sinks")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(row => row.Split('\t'))
            .Where(parts => parts.Length > 1)
            .Select(parts => parts[1])
            .ToArray();

    private static readonly Dictionary<string, DateTime> Handling = new();

    /// <summary>bluez_output.AA_BB_CC_DD_EE_FF.1 or bluez_sink.AA_BB_CC_DD_EE_FF.a2dp_sink -> AA_BB_CC_DD_EE_FF.</summary>
    private static string? BluetoothAddress(string sink)
    {
        foreach (var prefix in new[] { "bluez_output.", "bluez_sink." })
            if (sink.StartsWith(prefix, StringComparison.Ordinal))
                return sink[prefix.Length..].Split('.')[0];
        return null;
    }

    /// <summary>
    /// A freshly connected headset often comes up on the headset (HFP/HSP) profile or switches profile a moment later;
    /// either way the sink is destroyed and recreated under a new name, so switching once to the first sink leaves the
    /// default pointing at a sink that no longer exists (silence). Put the card on A2DP, then resolve the CURRENT sink of
    /// that device and switch to it, repeating while the device settles.
    /// </summary>
    private static async Task SettleAndSwitchAsync(string address)
    {
        lock (Handling)
        {
            if (Handling.TryGetValue(address, out var since) && DateTime.UtcNow - since < TimeSpan.FromSeconds(10)) return;
            Handling[address] = DateTime.UtcNow;
        }
        try
        {
            foreach (var delay in new[] { 900, 1600, 3000 })
            {
                await Task.Delay(delay);
                EnsureA2dp(address);
                await Task.Delay(400);
                var sink = ListSinks().FirstOrDefault(name => BluetoothAddress(name) == address);
                if (sink is null) continue;
                Run("pactl", "suspend-sink", sink, "0");
                Run("pactl", "set-default-sink", sink);
                Run("vlt.hardware", "audio-apply-device-volume", sink);
                foreach (var row in Run("pactl", "list", "short", "sink-inputs").Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    Run("pactl", "move-sink-input", row.Split('\t')[0], sink);
            }
        }
        finally { lock (Handling) Handling.Remove(address); }
    }

    /// <summary>Moves the device's card to its best A2DP (high-quality playback) profile when it is on another one.</summary>
    private static void EnsureA2dp(string address)
    {
        var card = $"bluez_card.{address}";
        var listing = Run("pactl", "list", "cards");
        var start = listing.IndexOf($"Name: {card}", StringComparison.Ordinal);
        if (start < 0) return;
        var end = listing.IndexOf("\nCard #", start, StringComparison.Ordinal);
        var block = end < 0 ? listing[start..] : listing[start..end];
        var active = System.Text.RegularExpressions.Regex.Match(block, @"Active Profile:\s*(\S+)").Groups[1].Value;
        if (active.StartsWith("a2dp", StringComparison.Ordinal)) return;
        // Profile lines look like "\t\ta2dp-sink-aac: High Fidelity Playback (A2DP Sink, codec AAC) (sinks: 1, ..., available: yes)".
        var profiles = System.Text.RegularExpressions.Regex.Matches(block, @"^\s+(a2dp[\w-]*):.*available: (yes|unknown)", System.Text.RegularExpressions.RegexOptions.Multiline)
            .Select(match => match.Groups[1].Value).ToList();
        var best = profiles.FirstOrDefault(p => p.Contains("ldac")) ?? profiles.FirstOrDefault(p => p.Contains("aac"))
            ?? profiles.FirstOrDefault(p => p == "a2dp-sink") ?? profiles.FirstOrDefault();
        if (best is not null) Run("pactl", "set-card-profile", card, best);
    }

    private static string Run(string program, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            info.Environment["LC_ALL"] = "C";
            foreach (var arg in args) info.ArgumentList.Add(arg);
            using var process = Process.Start(info);
            if (process is null) return "";
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(3000);
            return output;
        }
        catch (Exception) { return ""; }
    }
}
