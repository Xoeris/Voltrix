using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Voltrix.Shared;

/// <summary>
/// Snapshot of Ariasphere DSP state queried over its local Unix domain control socket.
/// Keeps desktop shell components decoupled from the out-of-process AGPL DSP daemon.
/// </summary>
public sealed record AriasphereState(
    bool Online,
    string Preset,
    bool Custom,
    bool Modified,
    bool Power,
    bool PeakGuard,
    string OutputNode,
    double Clarity,
    double Ambience,
    double Surround,
    double DynamicBoost,
    double Bass,
    IReadOnlyList<string> Presets);

/// <summary>Lightweight client for Ariasphere's <c>control.sock</c> protocol.</summary>
public static class AriasphereControl
{
    public static string GetSocketPath()
    {
        var xdgRuntime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        return !string.IsNullOrWhiteSpace(xdgRuntime)
            ? Path.Combine(xdgRuntime, "voltrix-afx", "control.sock")
            : $"/run/user/{Environment.GetEnvironmentVariable("UID") ?? "1000"}/voltrix-afx/control.sock";
    }

    public static async Task<string?> QueryAsync(string command, int timeoutMs = 450)
    {
        var socketPath = GetSocketPath();
        if (!File.Exists(socketPath)) return null;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cts.Token);
            await socket.SendAsync(Encoding.UTF8.GetBytes(command + "\n"), SocketFlags.None, cts.Token);
            socket.Shutdown(SocketShutdown.Send);

            var sb = new StringBuilder();
            var buf = new byte[4096];
            while (true)
            {
                var n = await socket.ReceiveAsync(buf, SocketFlags.None, cts.Token);
                if (n <= 0) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                if (sb.ToString().Contains('\n')) break;
            }
            return sb.ToString().Trim();
        }
        catch (Exception error) when (error is SocketException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static async Task<AriasphereState?> ReadStateAsync()
    {
        var statusRaw = await QueryAsync("STATUS");
        if (string.IsNullOrWhiteSpace(statusRaw)) return null;
        try
        {
            using var statusDoc = JsonDocument.Parse(statusRaw);
            var root = statusDoc.RootElement;
            if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean()) return null;

            var preset = root.TryGetProperty("preset", out var presetProp) ? presetProp.GetString() ?? "General" : "General";
            var custom = root.TryGetProperty("custom", out var customProp) && customProp.GetBoolean();
            var modified = root.TryGetProperty("modified", out var modProp) && modProp.GetBoolean();
            var power = !root.TryGetProperty("power", out var powerProp) || powerProp.GetBoolean();
            var peakGuard = root.TryGetProperty("peak_guard", out var pgProp) && pgProp.GetBoolean();
            var outputNode = root.TryGetProperty("output", out var outProp) ? outProp.GetString() ?? "" : "";
            double clarity = 0, ambience = 0, surround = 0, dynamicBoost = 0, bass = 0;
            if (root.TryGetProperty("effects", out var fxProp) && fxProp.ValueKind == JsonValueKind.Object)
            {
                clarity = ReadDouble(fxProp, "clarity");
                ambience = ReadDouble(fxProp, "ambience");
                surround = ReadDouble(fxProp, "surround");
                dynamicBoost = ReadDouble(fxProp, "dynamic");
                bass = ReadDouble(fxProp, "bass");
            }

            var presets = new List<string>();
            var presetsRaw = await QueryAsync("PRESETS");
            if (!string.IsNullOrWhiteSpace(presetsRaw))
            {
                using var presetsDoc = JsonDocument.Parse(presetsRaw);
                if (presetsDoc.RootElement.TryGetProperty("presets", out var listProp) && listProp.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in listProp.EnumerateArray())
                    {
                        var name = item.GetString();
                        if (!string.IsNullOrWhiteSpace(name)) presets.Add(name!);
                    }
                }
            }

            return new AriasphereState(true, preset, custom, modified, power, peakGuard, outputNode,
                clarity, ambience, surround, dynamicBoost, bass, presets);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    private static double ReadDouble(JsonElement obj, string property) =>
        obj.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : 0;
}
