using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace Voltrix.Settings;

internal sealed class ShortcutsPage : SettingsPage
{
    public override string Key => "Shortcuts";
    public override string Title => "Shortcuts";
    public override string Description => "Keyboard and mouse shortcuts for the session and the built-in apps.";
    public override string Icon => "Assets/icons/xoeris_keyboard.svg";

    public override Control Build(Window owner) => Ui.Page(
        Section("Session",
            ("Open the application drawer", "Super"),
            ("Lock the session", "Super + L"),
            ("Return to the session selector", "Super + M"),
            ("Recent applications", "Super + Tab"),
            ("Screenshot", "Print Screen"),
            ("Screenshot of a region", "Shift + Print Screen"),
            ("Cancel a region screenshot", "Esc")),
        Section("Windows",
            ("Move a window freely", "Super + drag"),
            ("Move without snapping", "Super + Shift + drag"),
            ("Row/column placement preview", "Super + Ctrl + drag")),
        Section("Terminal",
            ("New tab", "Ctrl + Shift + T"),
            ("Close tab", "Ctrl + Shift + W"),
            ("Clear tab (or run xcu clear)", "Ctrl + Shift + K"),
            ("New window", "Ctrl + Shift + N"),
            ("Next / previous tab", "Ctrl + Tab / Ctrl + Shift + Tab"),
            ("New line without running (Shift+Enter)", "Shift + Enter"),
            ("Insert dropped file paths / contents", "Drop / Ctrl + drop"),
            ("Copy / paste", "Ctrl + Shift + C / V"),
            ("Larger / smaller text", "Ctrl + Shift + + / −, Ctrl + scroll"),
            ("Scroll history", "Shift + Page Up / Down"),
            ("Scroll history one line", "Ctrl + Up / Down"),
            ("Word left / right", "Ctrl + Left / Right"),
            ("Delete previous / next word", "Ctrl + Backspace / Delete")),
        Section("Filewave",
            ("Back / forward / up", "Alt + ← / → / ↑"),
            ("Address bar / search", "Ctrl + L / Ctrl + F"),
            ("Rename", "F2"),
            ("Move to Trash / delete permanently", "Delete / Shift + Delete"),
            ("Cut, copy, paste", "Ctrl + X / C / V"),
            ("New folder", "Ctrl + Shift + N"),
            ("Show hidden files", "Ctrl + H")));

    private static Border Section(string title, params (string Action, string Keys)[] items)
    {
        var rows = items.Select(item =>
        {
            var chip = new Border
            {
                Background = new SolidColorBrush(Color.Parse("#1F1F28")), CornerRadius = new Avalonia.CornerRadius(6), Padding = new Avalonia.Thickness(9, 4),
                Child = new TextBlock { Text = item.Keys, FontSize = 12, Foreground = Ui.Accent, FontFamily = new FontFamily("monospace") }
            };
            return (Control)Ui.Row(item.Action, null, chip);
        }).ToArray();
        return Ui.Card(title, rows);
    }
}

internal sealed class AboutPage : SettingsPage
{
    public override string Key => "About";
    public override string Title => "About";
    public override string Description => "Version and system information.";
    public override string Icon => "Assets/icons/xoeris_informations.svg";

    private static string Read(string path, string fallback = "")
    {
        try { return File.ReadAllText(path).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return fallback; }
    }

    private static string CpuName()
    {
        try
        {
            var line = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal));
            return line?.Split(':', 2).ElementAtOrDefault(1)?.Trim() ?? "Unknown";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Unknown"; }
    }

    private static string GpuSummary()
    {
        var gpus = new List<string>();
        static string? RunSync(string file, params string[] args)
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in args) start.ArgumentList.Add(a);
                using var proc = System.Diagnostics.Process.Start(start);
                if (proc is null || !proc.WaitForExit(2500)) { try { proc?.Kill(true); } catch { } return null; }
                return proc.ExitCode == 0 ? proc.StandardOutput.ReadToEnd().Trim() : null;
            }
            catch { return null; }
        }
        var nvidia = RunSync("nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader,nounits");
        if (!string.IsNullOrWhiteSpace(nvidia))
        {
            foreach (var line in nvidia.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(',', StringSplitOptions.TrimEntries);
                if (parts.Length >= 2 && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var mib))
                    gpus.Add($"{parts[0]} ({mib / 1024.0:0.#} GiB)");
                else if (parts.Length >= 1 && parts[0].Length > 0)
                    gpus.Add(parts[0]);
            }
        }
        var lspci = RunSync("lspci");
        if (!string.IsNullOrWhiteSpace(lspci))
        {
            foreach (var line in lspci.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!line.Contains("VGA compatible controller", StringComparison.OrdinalIgnoreCase)
                    && !line.Contains("3D controller", StringComparison.OrdinalIgnoreCase)
                    && !line.Contains("Display controller", StringComparison.OrdinalIgnoreCase)) continue;
                var sep = line.IndexOf(": ", StringComparison.Ordinal);
                var name = sep >= 0 ? line[(sep + 2)..].Trim() : line.Trim();
                var isNvidia = name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
                if (isNvidia && gpus.Any(g => g.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))) continue;
                if (isNvidia) gpus.Insert(0, name);
                else gpus.Add(name);
            }
        }
        return gpus.Count > 0 ? string.Join(" · ", gpus) : "Unknown";
    }

    private static string Memory()
    {
        try
        {
            var line = File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemTotal:", StringComparison.Ordinal));
            var kib = line is null ? 0 : long.Parse(new string(line.Where(char.IsDigit).ToArray()), CultureInfo.InvariantCulture);
            return $"{kib / 1024.0 / 1024.0:0.#} GiB";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException) { return "Unknown"; }
    }

    private static string Uptime()
    {
        var seconds = double.TryParse(Read("/proc/uptime").Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalDays >= 1 ? $"{(int)span.TotalDays} d {span.Hours} h" : $"{span.Hours} h {span.Minutes} min";
    }

    private static string OsName()
    {
        var line = Read("/etc/os-release").Split('\n').FirstOrDefault(l => l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal));
        return line?[12..].Trim('"') ?? "Linux";
    }

    public override Control Build(Window owner)
    {
        var info = new (string Label, string Value)[]
        {
            ("Operating system", OsName()),
            ("Kernel", Read("/proc/sys/kernel/osrelease", "Unknown")),
            ("Host name", Environment.MachineName),
            ("Processor", CpuName()),
            ("Graphics", GpuSummary()),
            ("Memory", Memory()),
            ("Uptime", Uptime()),
            ("Session", $"{Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "unknown"} ({Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") ?? "no display"})"),
            (".NET runtime", RuntimeInformation.FrameworkDescription)
        };
        var status = Ui.Status();

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        header.Children.Add(new Image { Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Voltrix.Settings/Assets/logo.ico"))), Width = 104, Height = 104 });
        var titles = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(Ui.Label("A Wayland desktop session built on Smithay and Avalonia.", 12.5, Ui.Muted));
        header.Children.Add(titles);

        return Ui.Page(
            Ui.Card(null, header),
            Ui.Card("System", [.. info.Select(item => (Control)Ui.Row(item.Label, null, new TextBlock { Text = item.Value, FontSize = 13, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 380, TextAlignment = TextAlignment.Right }))]),
            Ui.Card(null, Ui.Row("Copy system information", "Handy for bug reports.", Ui.Action("Copy", async () =>
            {
                var text = new StringBuilder("Voltrix\n");
                foreach (var (label, value) in info) text.AppendLine($"{label}: {value}");
                if (TopLevel.GetTopLevel(owner)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(text.ToString());
                Ui.Report(status, true, "System information copied.");
            })), status));
    }
}
