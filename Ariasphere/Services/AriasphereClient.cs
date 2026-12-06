using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using VoltAfx.Models;

namespace VoltAfx.Services;

public sealed class AriasphereClient
{
    public const string VirtualSinkName = "ariasphere_sink";

    private static readonly double[] Default10Freqs = [62.5, 115, 250, 450, 630, 1250, 2700, 5300, 7500, 13000];

    public static string ControlSocketPath()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(xdg))
            return Path.Combine(xdg, "voltrix-afx", "control.sock");
        return $"/run/user/{Environment.GetEnvironmentVariable("UID") ?? "1000"}/voltrix-afx/control.sock";
    }

    public static string ConfigDir()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (!string.IsNullOrWhiteSpace(xdg))
            return Path.Combine(xdg, "voltrix-afx");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "voltrix-afx");
    }

    public UiPreferences LoadPreferences()
    {
        var prefs = new UiPreferences();
        var path = Path.Combine(ConfigDir(), "ui.conf");
        if (!File.Exists(path)) return prefs;
        try
        {
            foreach (var line in File.ReadAllLines(path))
            {
                var idx = line.IndexOf('=');
                if (idx <= 0) continue;
                var k = line[..idx].Trim();
                var v = line[(idx + 1)..].Trim();
                switch (k)
                {
                    case "compact": prefs.Compact = v == "1"; break;
                    case "always_on_top": prefs.AlwaysOnTop = v == "1"; break;
                    case "theme": prefs.Theme = v == "light" ? "light" : "dark"; break;
                    case "auto_route": prefs.AutoRouteDefault = v != "0"; break;
                }
            }
        }
        catch { }
        return prefs;
    }

    public void SavePreferences(UiPreferences prefs)
    {
        try
        {
            var dir = ConfigDir();
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "ui.conf"),
                $"compact={(prefs.Compact ? 1 : 0)}\n" +
                $"always_on_top={(prefs.AlwaysOnTop ? 1 : 0)}\n" +
                $"theme={prefs.Theme}\n" +
                $"auto_route={(prefs.AutoRouteDefault ? 1 : 0)}\n");
        }
        catch { }
    }

    public async Task<string?> SendRawAsync(string command, CancellationToken ct = default)
    {
        var sockPath = ControlSocketPath();
        if (!File.Exists(sockPath)) return null;
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMilliseconds(1200));
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(sockPath), cts.Token).ConfigureAwait(false);
            var payload = Encoding.UTF8.GetBytes(command + "\n");
            await socket.SendAsync(payload, SocketFlags.None, cts.Token).ConfigureAwait(false);
            socket.Shutdown(SocketShutdown.Send);

            var sb = new StringBuilder();
            var buf = new byte[8192];
            while (true)
            {
                int n = await socket.ReceiveAsync(buf, SocketFlags.None, cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                if (sb.ToString().Contains('\n')) break;
            }
            return sb.ToString().Trim();
        }
        catch
        {
            return null;
        }
    }

    public async Task<bool> EnsureDaemonRunningAsync()
    {
        if (await SendRawAsync("STATUS").ConfigureAwait(false) is { Length: > 0 })
            return true;

        try
        {
            using var p = Process.Start(new ProcessStartInfo("systemctl", "--user start voltrix-ariasphere.service")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p != null)
            {
                await p.WaitForExitAsync().ConfigureAwait(false);
                for (int i = 0; i < 12; i++)
                {
                    if (await SendRawAsync("STATUS").ConfigureAwait(false) is { Length: > 0 })
                        return true;
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
        }
        catch { }

        // Dev fallback: spawn local/system binary directly if user unit is not installed yet
        string[] candidates =
        [
            "/usr/local/bin/voltrix-ariasphere",
            Path.Combine(AppContext.BaseDirectory, "voltrix-ariasphere"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Ariasphere/native/build/voltrix-ariasphere")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "native/build/voltrix-ariasphere")),
        ];
        var bin = candidates.FirstOrDefault(File.Exists);
        if (bin is null) return false;

        try
        {
            var psi = new ProcessStartInfo(bin)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            Process.Start(psi);
            for (int i = 0; i < 15; i++)
            {
                if (await SendRawAsync("STATUS").ConfigureAwait(false) is { Length: > 0 })
                    return true;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        catch { }
        return false;
    }

    public async Task<AriasphereStatus> GetStatusAsync()
    {
        var raw = await SendRawAsync("STATUS").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
            return new AriasphereStatus { Connected = false };

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var okProp) || !okProp.GetBoolean())
                return new AriasphereStatus { Connected = false };

            var eq = new List<EqBandState>();
            if (root.TryGetProperty("eq", out var eqArr) && eqArr.ValueKind == JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var item in eqArr.EnumerateArray())
                {
                    double f = item.TryGetProperty("f", out var fp) ? fp.GetDouble() : 1000;
                    double g = item.TryGetProperty("g", out var gp) ? gp.GetDouble() : 0;
                    double defF = idx < Default10Freqs.Length && eqArr.GetArrayLength() == 10
                        ? Default10Freqs[idx] : f;
                    eq.Add(new EqBandState
                    {
                        Index = idx++,
                        FrequencyHz = f,
                        DefaultFrequencyHz = defF,
                        GainDb = g,
                    });
                }
            }
            if (eq.Count == 0) eq = AriasphereStatus.CreateDefault10BandEq();
            else AriasphereStatus.RecomputeFrequencyRanges(eq);

            var fx = root.GetProperty("effects");
            var aud = root.GetProperty("audio");
            var eng = root.GetProperty("engine");
            var meters = root.GetProperty("meters");

            return new AriasphereStatus
            {
                Connected = true,
                Preset = root.GetProperty("preset").GetString() ?? "General",
                Custom = root.TryGetProperty("custom", out var cp) && cp.GetBoolean(),
                Modified = root.TryGetProperty("modified", out var mp) && mp.GetBoolean(),
                Power = root.GetProperty("power").GetBoolean(),
                PeakGuard = root.TryGetProperty("peak_guard", out var pgp) && pgp.GetBoolean(),
                OutputNode = root.GetProperty("output").GetString() ?? "",
                Clarity = fx.GetProperty("clarity").GetDouble(),
                Ambience = fx.GetProperty("ambience").GetDouble(),
                Surround = fx.GetProperty("surround").GetDouble(),
                DynamicBoost = fx.GetProperty("dynamic").GetDouble(),
                Bass = fx.GetProperty("bass").GetDouble(),
                VolumeLeveling = aud.GetProperty("volume_leveling").GetDouble(),
                MasterGain = aud.GetProperty("master_gain").GetDouble(),
                Balance = aud.GetProperty("balance").GetDouble(),
                FilterQ = aud.GetProperty("filter_q").GetDouble(),
                Bands = root.GetProperty("bands").GetInt32(),
                SampleRate = eng.GetProperty("rate").GetInt32(),
                Channels = eng.GetProperty("channels").GetInt32(),
                LatencyMs = eng.GetProperty("latency_ms").GetInt32(),
                InputFrames = eng.TryGetProperty("input_frames", out var ifp) ? ifp.GetUInt64() : 0,
                OutputFrames = eng.TryGetProperty("output_frames", out var ofp) ? ofp.GetUInt64() : 0,
                InputPeak = meters.GetProperty("input_peak").GetDouble(),
                OutputPeak = meters.GetProperty("output_peak").GetDouble(),
                Eq = eq,
            };
        }
        catch
        {
            return new AriasphereStatus { Connected = false };
        }
    }

    public async Task<List<PresetItem>> GetPresetsAsync()
    {
        var list = new List<PresetItem>();
        var raw = await SendRawAsync("PRESETS").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            string[] fallback = ["General", "Music", "Voice", "Volume Boost", "Gaming", "Classic Processing",
                "Light Processing", "Bass Boost", "Streaming Video", "Movies", "TV", "Transcription", "Default"];
            list.AddRange(fallback.Select(n => new PresetItem { Name = n, IsCustom = false }));
            return list;
        }
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("entries", out var entries) && entries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in entries.EnumerateArray())
                {
                    list.Add(new PresetItem
                    {
                        Name = e.GetProperty("name").GetString() ?? "",
                        IsCustom = e.GetProperty("custom").GetBoolean(),
                    });
                }
            }
            else if (doc.RootElement.TryGetProperty("presets", out var arr))
            {
                foreach (var p in arr.EnumerateArray())
                    list.Add(new PresetItem { Name = p.GetString() ?? "", IsCustom = false });
            }
        }
        catch { }
        return list;
    }

    public async Task<(string Selected, List<OutputDeviceItem> Devices)> GetOutputsAsync()
    {
        var list = new List<OutputDeviceItem>();
        string selected = "";
        var raw = await SendRawAsync("OUTPUTS").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
            return (selected, list);
        try
        {
            using var doc = JsonDocument.Parse(raw);
            selected = doc.RootElement.TryGetProperty("selected", out var sp) ? sp.GetString() ?? "" : "";
            if (doc.RootElement.TryGetProperty("outputs", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    list.Add(new OutputDeviceItem
                    {
                        Id = item.TryGetProperty("id", out var idp) ? idp.GetUInt32() : 0,
                        Name = item.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "",
                        Description = item.TryGetProperty("description", out var dp) ? dp.GetString() ?? "" : "",
                    });
                }
            }
        }
        catch { }
        return (selected, list);
    }

    public async Task<double[]> GetSpectrumAsync()
    {
        var bands = new double[10];
        var raw = await SendRawAsync("SPECTRUM").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw)) return bands;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("ok", out var okp) && okp.GetBoolean()
                && doc.RootElement.TryGetProperty("bands", out var arr))
            {
                int i = 0;
                foreach (var v in arr.EnumerateArray())
                {
                    if (i >= bands.Length) break;
                    bands[i++] = Math.Clamp(v.GetDouble(), 0.0, 1.0);
                }
            }
        }
        catch { }
        return bands;
    }

    public Task<bool> SetPowerAsync(bool on) => SendOkAsync($"POWER {(on ? 1 : 0)}");
    public Task<bool> SetPeakGuardAsync(bool on) => SendOkAsync($"PEAKGUARD {(on ? 1 : 0)}");
    public Task<bool> SetPresetAsync(string name) => SendOkAsync($"PRESET {name}");
    public Task<bool> SaveCurrentPresetAsync() => SendOkAsync("SAVECURRENT");
    public Task<bool> SaveCustomPresetAsync(string name) => SendOkAsync($"SAVEPRESET {name}");
    public Task<bool> DeleteCustomPresetAsync(string name) => SendOkAsync($"DELETEPRESET {name}");
    public Task<bool> ExportPresetAsync(string filePath) => SendOkAsync($"EXPORTPRESET {filePath}");
    public Task<bool> ImportPresetAsync(string filePath) => SendOkAsync($"IMPORTPRESET {filePath}");
    public Task<bool> ResetPresetAsync() => SendOkAsync("RESET");
    public Task<bool> SetOutputAsync(string nodeName) => SendOkAsync($"OUTPUT {nodeName}");
    public Task<bool> SetNumBandsAsync(int bands) => SendOkAsync($"BANDS {bands}");

    public Task<bool> SetEffectAsync(string effectKey, double val0To10) =>
        SendOkAsync(string.Create(CultureInfo.InvariantCulture, $"EFFECT {effectKey} {val0To10:F4}"));

    public Task<bool> SetEqGainAsync(int band, double db) =>
        SendOkAsync(string.Create(CultureInfo.InvariantCulture, $"EQ {band} {db:F4}"));

    public Task<bool> SetEqFreqAsync(int band, double hz) =>
        SendOkAsync(string.Create(CultureInfo.InvariantCulture, $"EQFREQ {band} {hz:F4}"));

    public Task<bool> SetAudioControlAsync(string key, double value) =>
        SendOkAsync(string.Create(CultureInfo.InvariantCulture, $"AUDIO {key} {value:F4}"));

    private async Task<bool> SendOkAsync(string cmd)
    {
        var raw = await SendRawAsync(cmd).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.TryGetProperty("ok", out var ok) && ok.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> IsAriasphereDefaultSinkAsync()
    {
        var def = await RunCommandStdoutAsync("pactl", "get-default-sink").ConfigureAwait(false);
        return string.Equals(def?.Trim(), VirtualSinkName, StringComparison.Ordinal);
    }

    public async Task<bool> RouteSystemAudioAsync(bool throughAriasphere, string? hardwareFallbackNode = null)
    {
        string? target = throughAriasphere ? VirtualSinkName : hardwareFallbackNode;
        if (string.IsNullOrWhiteSpace(target)) return false;

        try
        {
            using var p = Process.Start(new ProcessStartInfo("pactl")
            {
                ArgumentList = { "set-default-sink", target },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p != null) await p.WaitForExitAsync().ConfigureAwait(false);

            // Move currently playing streams (excluding Ariasphere's own output stream!)
            var inputsRaw = await RunCommandStdoutAsync("pactl", "list", "short", "sink-inputs").ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(inputsRaw))
            {
                foreach (var line in inputsRaw.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (line.Contains("ariasphere_processed_output", StringComparison.OrdinalIgnoreCase))
                        continue;
                    var parts = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && int.TryParse(parts[0].Trim(), out int streamId))
                    {
                        using var mv = Process.Start(new ProcessStartInfo("pactl")
                        {
                            ArgumentList = { "move-sink-input", streamId.ToString(), target },
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                        });
                        if (mv != null) await mv.WaitForExitAsync().ConfigureAwait(false);
                    }
                }
            }
            return p?.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string?> RunCommandStdoutAsync(string cmd, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(cmd)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p is null) return null;
            var txt = await p.StandardOutput.ReadToEndAsync().ConfigureAwait(false);
            await p.WaitForExitAsync().ConfigureAwait(false);
            return p.ExitCode == 0 ? txt : null;
        }
        catch
        {
            return null;
        }
    }
}
