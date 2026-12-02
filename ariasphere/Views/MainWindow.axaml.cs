using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using VoltAfx.Models;
using VoltAfx.Services;
using Voltrix.Shared;

namespace VoltAfx.Views;

public partial class MainWindow : Window
{
    private SettingsMorph? _settingsMorph;
    private string _activeSettingsCategory = "Audio";

    private void InitSettings()
    {
        _settingsMorph = new SettingsMorph(
            owner: this,
            shellHost: SettingsShellHost,
            fadeOutTargets: [MainWorkspaceBorder],
            headerHideTargets: [TopMenu],
            headerShowTargets: [SettingsHeaderLabel],
            settingsButton: SettingsBtn,
            backButton: ShellBackBtn,
            onOpen: BuildSettingsView);
    }

    private void BuildSettingsView()
    {
        (string Name, Action<StackPanel> Populate)[] categories =
        [
            ("Audio", stack =>
            {
                var routeBtn = new Button { Classes = { "outlineBtn" }, Content = "Route Audio", Height = 30, Padding = new Thickness(12, 0) };
                routeBtn.Click += (_, _) => MenuRouteAudio_Click(null, new RoutedEventArgs());
                stack.Children.Add(SettingsMorph.Card("PipeWire Audio Routing", "Route system audio through Ariasphere DSP.", routeBtn));

                var guardToggle = new ToggleSwitch { IsChecked = _status.PeakGuard, OnContent = "On", OffContent = "Off" };
                guardToggle.IsCheckedChanged += (_, _) => MenuTogglePeakGuard_Click(null, new RoutedEventArgs());
                stack.Children.Add(SettingsMorph.Card("Peak Limiter Guard", "Smooth soft-knee peak guard to prevent output clipping.", guardToggle));

                var bands = new[] { 5, 10, 15, 20, 31 };
                var bandBox = new ComboBox
                {
                    ItemsSource = bands.Select(b => $"{b} Bands").ToArray(),
                    SelectedItem = $"{_status.Bands} Bands",
                    MinWidth = 120
                };
                bandBox.SelectionChanged += (_, _) =>
                {
                    if (bandBox.SelectedIndex >= 0)
                        MenuSetBands_Click(new MenuItem { Tag = bands[bandBox.SelectedIndex].ToString() }, new RoutedEventArgs());
                };
                stack.Children.Add(SettingsMorph.Card("EQ Band Resolution", "Number of graphic equalizer bands.", bandBox));
            }),
            ("Window", stack =>
            {
                var topToggle = new ToggleSwitch { IsChecked = Topmost, OnContent = "On", OffContent = "Off" };
                topToggle.IsCheckedChanged += (_, _) => MenuAlwaysOnTop_Click(null, new RoutedEventArgs());
                stack.Children.Add(SettingsMorph.Card("Always on Top", "Keep Ariasphere above other windows.", topToggle));

                var compactBtn = new Button { Classes = { "outlineBtn" }, Content = _compact ? "Expand" : "Compact", Height = 30, Padding = new Thickness(12, 0) };
                compactBtn.Click += (_, _) => { _settingsMorph?.Close(); BtnCompact_Click(null, new RoutedEventArgs()); };
                stack.Children.Add(SettingsMorph.Card("Compact Mode", "Switch between Studio and Compact player bar.", compactBtn));
            }),
            ("Shortcuts", stack =>
            {
                (string Key, string Desc)[] shortcuts =
                [
                    ("Ctrl + ,", "Open or close Ariasphere Settings"),
                    ("Ctrl + P", "Toggle DSP processing"),
                    ("Ctrl + S", "Save current preset"),
                    ("F5", "Refresh engine & audio devices"),
                ];
                foreach (var (key, desc) in shortcuts)
                    stack.Children.Add(SettingsMorph.Card(desc, null, new TextBlock { Text = key, FontSize = 12, FontWeight = FontWeight.SemiBold }));
            }),
            ("About", stack =>
            {
                stack.Children.Add(SettingsMorph.Card("Voltrix Ariasphere Audio FX", "Real-time PipeWire graphic EQ, effects processor, and spectrum visualizer.", new TextBlock { Text = "v1.0", FontSize = 12 }));
            }),
        ];

        SettingsShellBody.Child = SettingsMorph.BuildCategoryPage(
            categories,
            _activeSettingsCategory,
            cat => { _activeSettingsCategory = cat; BuildSettingsView(); });
    }

    private readonly AriasphereClient _client = new();
    private readonly DispatcherTimer _blobTimer;
    private readonly DispatcherTimer _spectrumTimer;
    private readonly DispatcherTimer _statusTimer;
    private double _blobT;

    private UiPreferences _prefs = new();
    private AriasphereStatus _status = new();
    private List<PresetItem> _presets = [];
    private List<OutputDeviceItem> _outputs = [];
    private bool _suppressUiEvents;
    private bool _compact;
    private bool _audioPanelShown;
    private bool _modalAboutMode;

    private const double FullWidth = 1040;
    private const double FullHeight = 568;
    private const double CompactWidth = 600;
    private const double CompactHeight = 114;

    public MainWindow()
    {
        InitializeComponent();
        Voltrix.Shared.TitlebarMenu.Attach(TopBar);
        Voltrix.Shared.AccentTheme.BindThemeToggle(ThemeToggleBtn, isLight => ThemeToggleIcon.Source = isLight ? "Assets/icons/xoeris_moon.svg" : "Assets/icons/xoeris_sun.svg");
        ManualDpiScale.ApplySaved(this);

        _prefs = _client.LoadPreferences();
        Topmost = _prefs.AlwaysOnTop;
        MenuAlwaysOnTopItem.IsChecked = _prefs.AlwaysOnTop;
        AccentTheme.Changed += () => Dispatcher.UIThread.Post(RefreshAccentVisuals);

        WireControlEvents();
        InitSettings();

        _blobTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _blobTimer.Tick += (_, _) => AnimateBlobs();
        _blobTimer.Start();

        // 30 Hz live spectrum polling (matches FxVisualizer 30 Hz cadence)
        _spectrumTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _spectrumTimer.Tick += async (_, _) => await PollSpectrumAsync();
        _spectrumTimer.Start();

        // 2s status / device-hotplug sync
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += async (_, _) => await RefreshStateAsync(includeLists: true);
        _statusTimer.Start();

        KeyDown += OnMainKeyDown;
        Opened += async (_, _) =>
        {
            ApplyCompactLayout(_prefs.Compact, resizeWindow: true);
            await InitializeBackendAsync();
        };
    }

    private void WireControlEvents()
    {
        SliderClarity.ValueChangedByUser += v => _ = SendAndMarkModifiedAsync(() => _client.SetEffectAsync("clarity", v));
        SliderAmbience.ValueChangedByUser += v => _ = SendAndMarkModifiedAsync(() => _client.SetEffectAsync("ambience", v));
        SliderSurround.ValueChangedByUser += v => _ = SendAndMarkModifiedAsync(() => _client.SetEffectAsync("surround", v));
        SliderDynamic.ValueChangedByUser += v => _ = SendAndMarkModifiedAsync(() => _client.SetEffectAsync("dynamic", v));
        SliderBass.ValueChangedByUser += v => _ = SendAndMarkModifiedAsync(() => _client.SetEffectAsync("bass", v));

        SliderMasterGain.ValueChangedByUser += v => _ = _client.SetAudioControlAsync("master", v);
        SliderVolumeLeveling.ValueChangedByUser += v => _ = _client.SetAudioControlAsync("volume", v);
        SliderFilterQ.ValueChangedByUser += v => _ = _client.SetAudioControlAsync("filterq", v);
        SliderBalance.ValueChangedByUser += v => _ = _client.SetAudioControlAsync("balance", v);

        EqualizerCanvas.BandGainChanged += (band, db) =>
            _ = SendAndMarkModifiedAsync(() => _client.SetEqGainAsync(band, db));
        EqualizerCanvas.BandFrequencyChanged += (band, hz) =>
            _ = SendAndMarkModifiedAsync(() => _client.SetEqFreqAsync(band, hz));
    }

    private async Task SendAndMarkModifiedAsync(Func<Task<bool>> op)
    {
        if (await op())
        {
            Dispatcher.UIThread.Post(() => ModifiedBadge.IsVisible = !_status.Custom);
        }
    }

    private async Task InitializeBackendAsync()
    {
        await _client.EnsureDaemonRunningAsync();
        await RefreshStateAsync(includeLists: true);
        if (_prefs.AutoRouteDefault && _status.Connected && _status.Power)
        {
            if (!await _client.IsAriasphereDefaultSinkAsync())
            {
                await _client.RouteSystemAudioAsync(true, _status.OutputNode);
                await RefreshRoutingChipAsync();
            }
        }
    }

    private async Task RefreshStateAsync(bool includeLists)
    {
        var st = await _client.GetStatusAsync();
        if (includeLists)
        {
            _presets = await _client.GetPresetsAsync();
            var outs = await _client.GetOutputsAsync();
            _outputs = outs.Devices;
        }
        bool isDefault = st.Connected && await _client.IsAriasphereDefaultSinkAsync();

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            _status = st;
            ApplyStatusToUi(st, includeLists, isDefault);
        });
    }

    private async Task RefreshRoutingChipAsync()
    {
        bool isDefault = _status.Connected && await _client.IsAriasphereDefaultSinkAsync();
        await Dispatcher.UIThread.InvokeAsync(() => UpdateStatusChip(_status, isDefault));
    }

    private void ApplyStatusToUi(AriasphereStatus st, bool updateLists, bool isDefaultSink)
    {
        _suppressUiEvents = true;
        try
        {
            if (updateLists)
            {
                PresetCombo.ItemsSource = _presets;
                var presetMatch = _presets.FirstOrDefault(p => string.Equals(p.Name, st.Preset, StringComparison.Ordinal));
                if (presetMatch != null) PresetCombo.SelectedItem = presetMatch;

                OutputCombo.ItemsSource = _outputs;
                var outMatch = _outputs.FirstOrDefault(o => string.Equals(o.Name, st.OutputNode, StringComparison.Ordinal));
                if (outMatch != null) OutputCombo.SelectedItem = outMatch;
                OutputCombo.IsEnabled = st.Power && _outputs.Count > 0;
            }

            bool active = st.Power;
            PresetCombo.IsEnabled = active;
            EffectsPanel.IsEnabled = active;
            AudioControlsPanel.IsEnabled = active;
            EqualizerCanvas.IsEnabled = active;
            SpectrumVisualizer.IsEnabled = active;
            BtnSaveCurrentPreset.IsEnabled = active;
            BtnSavePreset.IsEnabled = active;
            BtnResetPreset.IsEnabled = active;
            ModifiedBadge.IsVisible = active && st.Modified && !st.Custom;
            MenuDeletePresetItem.IsEnabled = st.Custom;
            MenuPeakGuardItem.IsChecked = st.PeakGuard;
            ChkPeakGuard.IsChecked = st.PeakGuard;

            SliderClarity.Value = st.Clarity;
            SliderAmbience.Value = st.Ambience;
            SliderSurround.Value = st.Surround;
            SliderDynamic.Value = st.DynamicBoost;
            SliderBass.Value = st.Bass;

            SliderMasterGain.Value = st.MasterGain;
            SliderVolumeLeveling.Value = st.VolumeLeveling;
            SliderFilterQ.Value = st.FilterQ;
            SliderBalance.Value = st.Balance;

            foreach (var item in BandsCombo.Items.OfType<ComboBoxItem>())
            {
                if (item.Tag is string tag && int.TryParse(tag, out int b) && b == st.Bands)
                {
                    BandsCombo.SelectedItem = item;
                    break;
                }
            }

            EqualizerCanvas.SetBands(st.Eq);
            UpdatePowerVisual(active);
            UpdateStatusChip(st, isDefaultSink);
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdatePowerVisual(bool on)
    {
        PowerIconPath.Foreground = on ? AccentTheme.Solid() : new SolidColorBrush(Color.Parse("#666678"));
    }

    private void UpdateStatusChip(AriasphereStatus st, bool isDefaultSink)
    {
        if (!st.Connected)
        {
            StatusDot.Fill = new SolidColorBrush(Color.Parse("#EF4444"));
            TxtStatusChip.Text = "Engine Offline";
            BtnStatusChip.BorderBrush = new SolidColorBrush(Color.Parse("#552828"));
            return;
        }
        if (!st.Power)
        {
            StatusDot.Fill = new SolidColorBrush(Color.Parse("#666678"));
            TxtStatusChip.Text = "Bypassed";
            BtnStatusChip.BorderBrush = new SolidColorBrush(Color.Parse("#2A2A38"));
            return;
        }
        if (!isDefaultSink)
        {
            StatusDot.Fill = new SolidColorBrush(Color.Parse("#F59E0B"));
            TxtStatusChip.Text = "Click to Route Audio";
            BtnStatusChip.BorderBrush = AccentTheme.Solid(140);
            return;
        }
        StatusDot.Fill = new SolidColorBrush(Color.Parse("#6DBE47"));
        TxtStatusChip.Text = $"{st.SampleRate / 1000} kHz · Active";
        BtnStatusChip.BorderBrush = new SolidColorBrush(Color.Parse("#2A3A2E"));
    }

    private void RefreshAccentVisuals()
    {
        UpdatePowerVisual(_status.Power);
        EqualizerCanvas.InvalidateVisual();
        SpectrumVisualizer.InvalidateVisual();
    }

    private async Task PollSpectrumAsync()
    {
        if (WindowState == WindowState.Minimized || _compact || !_status.Connected || !_status.Power)
        {
            if (!_status.Power) SpectrumVisualizer.PushSpectrum([], false);
            return;
        }
        var bands = await _client.GetSpectrumAsync();
        SpectrumVisualizer.PushSpectrum(bands, _status.Power && _status.Connected);
    }

    private async void PresetCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || PresetCombo.SelectedItem is not PresetItem item) return;
        await _client.SetPresetAsync(item.Name);
        await RefreshStateAsync(includeLists: false);
    }

    private async void OutputCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || OutputCombo.SelectedItem is not OutputDeviceItem item) return;
        await _client.SetOutputAsync(item.Name);
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("vlt.hardware")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("audio-apply-device-volume");
            psi.ArgumentList.Add(item.Name);
            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc != null) await proc.WaitForExitAsync();
        }
        catch { }
        await RefreshStateAsync(includeLists: false);
    }

    private async void BandsCombo_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents || BandsCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag) return;
        if (int.TryParse(tag, out int bands))
        {
            await _client.SetNumBandsAsync(bands);
            await RefreshStateAsync(includeLists: false);
        }
    }

    private async void BtnPower_Click(object? sender, RoutedEventArgs e)
    {
        bool next = !_status.Power;
        await _client.SetPowerAsync(next);
        if (_prefs.AutoRouteDefault)
        {
            await _client.RouteSystemAudioAsync(next, _status.OutputNode);
        }
        await RefreshStateAsync(includeLists: false);
    }

    private void MenuTogglePower_Click(object? sender, RoutedEventArgs e) => BtnPower_Click(sender, e);

    private async void BtnRouteStatus_Click(object? sender, RoutedEventArgs e)
    {
        if (!_status.Connected)
        {
            await InitializeBackendAsync();
            return;
        }
        bool isDef = await _client.IsAriasphereDefaultSinkAsync();
        await _client.RouteSystemAudioAsync(!isDef, _status.OutputNode);
        await RefreshRoutingChipAsync();
    }

    private async void MenuRouteAudio_Click(object? sender, RoutedEventArgs e)
    {
        await _client.RouteSystemAudioAsync(true, _status.OutputNode);
        await RefreshRoutingChipAsync();
    }

    private void BtnFlipControls_Click(object? sender, RoutedEventArgs e)
    {
        _audioPanelShown = !_audioPanelShown;
        EffectsPanel.IsVisible = !_audioPanelShown;
        AudioControlsPanel.IsVisible = _audioPanelShown;
    }

    private void BtnCompact_Click(object? sender, RoutedEventArgs e)
    {
        ApplyCompactLayout(!_compact, resizeWindow: true);
        _prefs.Compact = _compact;
        _client.SavePreferences(_prefs);
    }

    private void ApplyCompactLayout(bool compact, bool resizeWindow)
    {
        _compact = compact;
        FullStudioDeck.IsVisible = !compact;
        PresetQuickActions.IsVisible = !compact;
        BtnRefreshOutputs.IsVisible = !compact;
        TopMenu.IsVisible = !compact;
        MenuCompactItem.IsChecked = compact;

        if (resizeWindow && WindowState == WindowState.Normal)
        {
            Width = compact ? CompactWidth : FullWidth;
            Height = compact ? CompactHeight : FullHeight;
        }
    }

    private void MenuAlwaysOnTop_Click(object? sender, RoutedEventArgs e)
    {
        _prefs.AlwaysOnTop = !Topmost;
        Topmost = _prefs.AlwaysOnTop;
        MenuAlwaysOnTopItem.IsChecked = _prefs.AlwaysOnTop;
        _client.SavePreferences(_prefs);
    }

    private async void MenuSetBands_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string tag } && int.TryParse(tag, out int bands))
        {
            await _client.SetNumBandsAsync(bands);
            await RefreshStateAsync(includeLists: false);
        }
    }

    private async void ChkPeakGuard_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        await _client.SetPeakGuardAsync(ChkPeakGuard.IsChecked == true);
        await RefreshStateAsync(includeLists: false);
    }

    private async void MenuTogglePeakGuard_Click(object? sender, RoutedEventArgs e)
    {
        await _client.SetPeakGuardAsync(!_status.PeakGuard);
        await RefreshStateAsync(includeLists: false);
    }

    private async void BtnRestoreAudioDefaults_Click(object? sender, RoutedEventArgs e)
    {
        await _client.SetNumBandsAsync(10);
        await _client.SetAudioControlAsync("volume", 0);
        await _client.SetAudioControlAsync("balance", 0);
        await _client.SetAudioControlAsync("filterq", 1.0);
        await _client.SetAudioControlAsync("master", 0);
        await RefreshStateAsync(includeLists: false);
    }

    private async void MenuResetPreset_Click(object? sender, RoutedEventArgs e)
    {
        await _client.ResetPresetAsync();
        await RefreshStateAsync(includeLists: true);
    }

    private async void MenuDeletePreset_Click(object? sender, RoutedEventArgs e)
    {
        if (_status.Custom)
        {
            await _client.DeleteCustomPresetAsync(_status.Preset);
            await RefreshStateAsync(includeLists: true);
        }
    }

    private async void MenuRefresh_Click(object? sender, RoutedEventArgs e) =>
        await RefreshStateAsync(includeLists: true);

    private void MenuQuit_Click(object? sender, RoutedEventArgs e) => Close();

    private async void MenuSaveCurrentPreset_Click(object? sender, RoutedEventArgs e)
    {
        await _client.SaveCurrentPresetAsync();
        await RefreshStateAsync(includeLists: true);
    }

    private void MenuSavePreset_Click(object? sender, RoutedEventArgs e)
    {
        _modalAboutMode = false;
        ModalTitle.Text = "Save Custom Preset";
        ModalBody.Text = "Save your current Clarity, Ambience, Surround, Dynamic Boost, Bass, and EQ curve as a custom .xafx preset:";
        ModalInput.IsVisible = true;
        ModalInput.Text = _status.Custom ? _status.Preset : $"{_status.Preset} Mix";
        ModalCancelBtn.IsVisible = true;
        ModalConfirmBtn.Content = "Save Preset";
        ModalOverlay.IsVisible = true;
        ModalInput.Focus();
    }

    private void BtnAbout_Click(object? sender, RoutedEventArgs e)
    {
        _modalAboutMode = true;
        ModalTitle.Text = "Ariasphere";
        ModalBody.Text =
            $"Real-time PipeWire audio processor powered by upstream FxSound DfxDsp (AGPL-3.0-or-later).\n\n" +
            $"Preset: {_status.Preset}{(_status.Modified ? " (Modified)" : "")}\n" +
            $"Output Sink: {(_status.OutputNode.Length > 0 ? _status.OutputNode : "Default")}\n" +
            $"Format: {_status.SampleRate} Hz · {_status.Channels}ch float32 · {_status.LatencyMs} ms nominal\n" +
            $"Processed Frames: {_status.InputFrames:N0} in / {_status.OutputFrames:N0} out";
        ModalInput.IsVisible = false;
        ModalCancelBtn.IsVisible = false;
        ModalConfirmBtn.Content = "Close";
        ModalOverlay.IsVisible = true;
    }

    private void ModalCancel_Click(object? sender, RoutedEventArgs e) => ModalOverlay.IsVisible = false;

    private async void ModalConfirm_Click(object? sender, RoutedEventArgs e)
    {
        if (_modalAboutMode)
        {
            ModalOverlay.IsVisible = false;
            return;
        }
        var name = ModalInput.Text?.Trim();
        ModalOverlay.IsVisible = false;
        if (!string.IsNullOrWhiteSpace(name))
        {
            await _client.SaveCustomPresetAsync(name);
            await RefreshStateAsync(includeLists: true);
        }
    }

    private async void MenuImportPreset_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Ariasphere .xafx Preset",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Ariasphere Presets") { Patterns = ["*.xafx", "*.fac"] }]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            await _client.ImportPresetAsync(path);
            await RefreshStateAsync(includeLists: true);
        }
    }

    private async void MenuExportPreset_Click(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export Ariasphere .xafx Preset",
            SuggestedFileName = $"{_status.Preset}.xafx",
            DefaultExtension = "xafx",
            FileTypeChoices = [new FilePickerFileType("Ariasphere Presets") { Patterns = ["*.xafx"] }],
        });
        var path = file?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
        {
            await _client.ExportPresetAsync(path);
        }
    }

    private void OnMainKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Q)
        {
            Close();
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.P)
        {
            BtnPower_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S)
        {
            MenuSaveCurrentPreset_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.F5)
        {
            _ = RefreshStateAsync(includeLists: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ModalOverlay.IsVisible)
        {
            ModalOverlay.IsVisible = false;
            e.Handled = true;
        }
    }

    private void AnimateBlobs()
    {
        if (WindowState == WindowState.Minimized || _compact) return;
        _blobT += 0.015;
        static void Move(Ellipse e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); }
        Move(Blob1, -90 + Math.Sin(_blobT * 0.7) * 280 + Math.Cos(_blobT * 0.4) * 140, -90 + Math.Cos(_blobT * 0.6) * 210);
        Move(Blob2, 460 + Math.Sin(_blobT * 0.5 + 2) * 260, 70 + Math.Cos(_blobT * 0.8 + 1) * 240);
        Move(Blob3, 80 + Math.Cos(_blobT * 0.6 + 4) * 320, 210 + Math.Sin(_blobT * 0.7 + 3) * 170);
        Move(Blob4, 420 + Math.Sin(_blobT * 0.4 + 5) * 300, -40 + Math.Cos(_blobT * 0.5 + 6) * 180);
        Move(Blob5, 220 + Math.Cos(_blobT * 0.8 + 7) * 250, 140 + Math.Sin(_blobT * 0.4 + 8) * 210);
    }
}
