using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Voltrix.Launcher;

public partial class MainWindow : Window
{
    private DateTime _applicationRegistryStamp;
    private readonly List<DesktopApp> _allApps = [];
    private List<DesktopApp> _visibleApps = [];
    private string _category = "All";

    public MainWindow()
    {
        InitializeComponent();
        RefreshApps();
        UpdateClock();
        Opened += (_, _) => SearchBox.Focus();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => {
            UpdateClock();
            var stamp = File.GetLastWriteTimeUtc(Voltrix.AppRegistry.DesktopAppRegistry.CachePath);
            if (stamp != _applicationRegistryStamp) { _applicationRegistryStamp = stamp; RefreshApps(); }
        };
        timer.Start();
    }

    private void UpdateClock()
    {
        ClockText.Text = DateTime.Now.ToString("HH:mm");
        DateText.Text = DateTime.Now.ToString("ddd, MMM d");
        SystemInfo.Text = $"ARCH LINUX  ·  {Environment.UserName}@{Environment.MachineName}";
    }

    private void RefreshApps()
    {
        _allApps.Clear();
        foreach (var entry in Voltrix.AppRegistry.DesktopAppRegistry.Load())
        {
            var app = DesktopApp.Parse(entry);
            if (app is not null && !_allApps.Any(a => a.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase))) _allApps.Add(app);
        }
        _allApps.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox?.Text?.Trim() ?? "";
        var matches = _allApps.Where(a => (_category == "All" || a.Categories.Contains(_category, StringComparer.OrdinalIgnoreCase)) &&
                                            (query.Length == 0 || a.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) || a.CategoryLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
                              .Take(240).ToList();
        var totalMatches = matches.Count;
        matches = matches.Take(7).ToList();
        _visibleApps = matches;
        AppsList.ItemsSource = new ObservableCollection<DesktopApp>(matches);
        SectionTitle.Text = query.Length > 0 ? $"Results for “{query}”" : "Suggested apps";
        AppCount.Text = query.Length > 0
            ? $"{matches.Count} of {totalMatches}"
            : $"Top {matches.Count} of {_allApps.Count}";
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e) => ApplyFilter();

    private void Category_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string category })
        {
            _category = category;
            ApplyFilter();
        }
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e) => RefreshApps();

    private void Window_KeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (e.Key == Avalonia.Input.Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Enter)
        {
            var first = _visibleApps.FirstOrDefault();
            if (first is not null) Launch(first.Exec);
            e.Handled = true;
        }
    }

    private async void App_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command } || string.IsNullOrWhiteSpace(command)) return;
        Launch(command);
        await Task.CompletedTask;
    }

    private void Launch(string command)
    {
        try
        {
            var psi = new ProcessStartInfo("/bin/sh") { UseShellExecute = false };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add(command);
            Process.Start(psi);
            Close();
        }
        catch (Exception ex)
        {
            AppCount.Text = $"Could not launch app: {ex.Message}";
        }
    }

    private sealed record DesktopApp(string Name, string Exec, string[] Categories, string CategoryLabel, string Glyph)
    {
        public static DesktopApp? Parse(Voltrix.AppRegistry.RegistryEntry entry)
        {
            var path = entry.Path;
            if (!Voltrix.AppRegistry.DesktopAppRegistry.Visible(entry)) return null;
            var values = entry.Values;
            if (!values.TryGetValue("Name", out var name) || !values.TryGetValue("Exec", out var exec) || values.GetValueOrDefault("NoDisplay") == "true" || values.GetValueOrDefault("Hidden") == "true") return null;
            var categories = values.GetValueOrDefault("Categories", "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            var label = categories.FirstOrDefault(c => new[] { "Internet", "Development", "AudioVideo", "Graphics", "Utility", "Office", "Game" }.Contains(c, StringComparer.OrdinalIgnoreCase)) ?? "Application";
            var glyph = label switch { "Internet" => "⌁", "Development" => "⌘", "AudioVideo" => "♫", "Graphics" => "▧", "Utility" => "⚙", "Office" => "▤", "Game" => "✦", _ => "◈" };
            // Desktop Exec field codes are metadata placeholders, not shell arguments.
            exec = System.Text.RegularExpressions.Regex.Replace(exec, "%[fFuUdDnNickvm]", "").Trim();
            return new DesktopApp(name, exec, categories, label, glyph);
        }
    }
}
