using Avalonia.Controls;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using Musify.ViewModels;

namespace Musify.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        Xoeris.Shared.DpiSettingsSection.Attach(this);
        // Language picker: the choice is saved by Loc and applied to the translated texts straight away.
        foreach (var l in Loc.Languages) LanguageCombo.Items.Add(new ComboBoxItem { Content = l.Name, Tag = l.Code });
        LanguageCombo.SelectedIndex = System.Math.Max(0, System.Linq.Enumerable.ToList(Loc.Languages).FindIndex(l => l.Code == Loc.Current));
        LanguageCombo.SelectionChanged += (_, _) => { if (LanguageCombo.SelectedItem is ComboBoxItem { Tag: string code } && code != Loc.Current) Loc.Set(code); };
        Loc.Changed += ApplyLanguage;
        ApplyLanguage();

        DataContext = App.Services.GetRequiredService<SettingsViewModel>();
        DownloaderSettingsPanel.Populate(DownloaderSettingsHost);
        var blurStyle = Xoeris.Shared.GlassBlur.Picker();
        blurStyle.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
        BlurStyleHost.Content = blurStyle;
        var version = typeof(SettingsPage).Assembly.GetName().Version;
        if (version != null) VersionText.Text = $"Version {version.Major}.{version.Minor}.{version.Build}";
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e) => await MainWindow.Instance.PickMusicFolderAsync();

    private void ApplyLanguage()
    {
        SettingsTitle.Text = Loc.T("settings.title");
        LanguageTitle.Text = Loc.T("language.title");
        LanguageDesc.Text = Loc.T("language.desc");
    }
}
