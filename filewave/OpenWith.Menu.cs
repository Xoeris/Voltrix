using Avalonia.Controls;

namespace Voltrix.Filewave;

public partial class MainWindow
{
    private int _openWithGeneration;

    /// <summary>Fills the "Open with" submenu with the installed apps for the selected files' type and category.</summary>
    private async void RefreshOpenWith(List<FileEntry> selected)
    {
        var item = _openWithItem!;
        var generation = ++_openWithGeneration;
        var paths = selected.Select(entry => entry.FullPath).ToList();
        var files = selected.Where(entry => !entry.IsDirectory).Select(entry => entry.FullPath).ToList();
        item.IsEnabled = paths.Count > 0 && _picker is null;
        item.Items.Clear();
        if (!item.IsEnabled) return;
        AddVoltrixApps(item, paths, files);
        if (files.Count == 0) return;   // only folders selected: the Voltrix apps are all that applies
        var voltrixCount = item.Items.Count;   // everything below is replaced once the installed applications are known
        item.Items.Add(new Separator());
        item.Items.Add(new MenuItem { Header = "Looking for applications…", IsEnabled = false });

        List<AppChoice> matching, others;
        string mime;
        try
        {
            mime = await OpenWith.MimeTypeAsync(files[0]);
            (matching, others) = await OpenWith.FindAsync(mime);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Text.Json.JsonException)
        {
            if (generation == _openWithGeneration)
            {
                while (item.Items.Count > voltrixCount) item.Items.RemoveAt(item.Items.Count - 1);
                item.Items.Add(new Separator());
                item.Items.Add(new MenuItem { Header = "Applications unavailable", IsEnabled = false });
            }
            return;
        }
        if (generation != _openWithGeneration) return; // the menu was reopened for another selection

        MenuItem ForApp(AppChoice app)
        {
            var entry = new MenuItem { Header = app.IsDefault ? app.Name + " (default)" : app.Name };
            entry.Click += (_, _) => LaunchWith(app, files);
            return entry;
        }

        while (item.Items.Count > voltrixCount) item.Items.RemoveAt(item.Items.Count - 1);
        item.Items.Add(new Separator());
        if (matching.Count == 0) item.Items.Add(new MenuItem { Header = $"No application found for {mime}", IsEnabled = false });
        foreach (var app in matching) item.Items.Add(ForApp(app));
        if (others.Count > 0)
        {
            item.Items.Add(new Separator());
            var more = new MenuItem { Header = "Other applications" };
            foreach (var app in others) more.Items.Add(ForApp(app));
            item.Items.Add(more);
        }

        // Choosing a default rewrites the association for the whole file type, so it lives in its own submenu.
        item.Items.Add(new Separator());
        var defaults = new MenuItem { Header = $"Set default for {mime}" };
        MenuItem ChooseDefault(AppChoice app)
        {
            var choose = new MenuItem { Header = app.Name };
            choose.Click += async (_, _) =>
            {
                var done = await OpenWith.SetDefaultAsync(app, mime);
                SetStatus(done ? $"{app.Name} is now the default for {mime}" : $"Could not set {app.Name} as the default for {mime}");
            };
            return choose;
        }
        foreach (var app in matching.Where(app => !app.IsDefault)) defaults.Items.Add(ChooseDefault(app));
        if (others.Count > 0)
        {
            var moreDefaults = new MenuItem { Header = "Other applications" };
            foreach (var app in others) moreDefaults.Items.Add(ChooseDefault(app));
            defaults.Items.Add(moreDefaults);
        }
        defaults.IsEnabled = defaults.Items.Count > 0;
        item.Items.Add(defaults);
    }

    /// <summary>The Voltrix apps at the top of "Open with": Filewave, XCU, HIDE for text, VoltArx for archives, and VoltMsc for audio.</summary>
    private void AddVoltrixApps(MenuItem menu, List<string> paths, List<string> files)
    {
        menu.Items.Add(new MenuItem { Header = "Voltrix apps", IsEnabled = false });
        void Add(string title, Action<string> open, List<string> targets)
        {
            var entry = new MenuItem { Header = title };
            entry.Click += (_, _) => LaunchVoltrixApp(title, targets, open);
            menu.Items.Add(entry);
        }
        Add("Filewave", VoltrixApps.OpenInFilewave, paths);
        Add("XCU (terminal)", VoltrixApps.OpenInXcu, paths);
        if (files.Count > 0 && files.All(VoltrixApps.LooksLikeText) && VoltrixApps.IdeExecutable() is not null)
        {
            // One HIDE launch for the whole selection: each file opens in its own tab.
            var ide = new MenuItem { Header = "HIDE" };
            ide.Click += (_, _) => LaunchVoltrixApp("HIDE", files.Take(1).ToList(), _ => VoltrixApps.OpenInIde(files));
            menu.Items.Add(ide);
        }
        if (files.Count > 0 && files.All(VoltrixApps.IsArchive) && VoltrixApps.ArxExecutable() is not null)
            Add("VoltArx", VoltrixApps.OpenInArx, files);
        if (files.Count > 0 && files.All(VoltrixApps.IsAudio) && VoltrixApps.MscExecutable() is not null)
        {
            // One VoltMsc launch for the whole selection: the first file plays and the others are queued.
            var msc = new MenuItem { Header = "VoltMsc" };
            msc.Click += (_, _) => LaunchVoltrixApp("VoltMsc", files.Take(1).ToList(), _ => VoltrixApps.OpenInMsc(files));
            menu.Items.Add(msc);
        }
    }

    private void LaunchVoltrixApp(string app, List<string> targets, Action<string> open)
    {
        const int Limit = 6;   // one window per item: more than this is almost certainly a mistake
        try
        {
            foreach (var target in targets.Take(Limit)) open(target);
            var opened = Math.Min(targets.Count, Limit);
            SetStatus($"Opening {(opened == 1 ? Path.GetFileName(targets[0]) : opened + " items")} with {app}"
                + (targets.Count > Limit ? $" (the first {Limit} of {targets.Count})" : ""));
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowMessage("Could not open", $"{app}: {ex.Message}");
        }
    }

    private void LaunchWith(AppChoice app, List<string> files)
    {
        try
        {
            OpenWith.Launch(app, files);
            SetStatus($"Opening {(files.Count == 1 ? Path.GetFileName(files[0]) : files.Count + " files")} with {app.Name}");
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            ShowMessage("Could not open file", $"{app.Name}: {ex.Message}");
        }
    }
}
