using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VoltDsk;
using Voltrix.Shared;
using XIME.Animation;

namespace VoltWlc;

public partial class MainWindow : Window
{
    private static readonly string[] Greetings =
    [
        "Hello", "Halo", "Bonjour", "Hola", "こんにちは", "안녕하세요", "Hallo", "Ciao"
    ];

    private static readonly (string Name, string Hex)[] AccentPresets =
    [
        ("Voltrix Gold", "#FFE600"),
        ("Electric Cyan", "#00D4FF"),
        ("Aurora Violet", "#9B6BFF"),
        ("Crimson Pulse", "#FF4D6A"),
        ("Emerald Mint", "#2EE6A6"),
        ("Sunset Coral", "#FF8A3D"),
        ("Pure Ice", "#E6ECF5")
    ];

    private static readonly string[] StepCategories =
    [
        "APPEARANCE & MATERIAL",
        "ACCENT & WALLPAPER",
        "CONNECTIVITY",
        "ACCOUNT & SECURITY",
        "SYSTEM UPDATES",
        "DISPLAY & PREFERENCES",
        "BUILT-IN APPS",
        "READY TO LAUNCH"
    ];

    private static readonly MorphOptions PillMorphOptions = new()
    {
        OpenResponseSeconds = 0.62,
        OpenDampingRatio = 0.84,
        SqueezeIntensity = 0.035
    };

    private readonly Dictionary<Control, int> _slideTokens = new();
    private int _nextSlideToken;

    private readonly DispatcherTimer _greetingTimer = new() { Interval = TimeSpan.FromSeconds(3.8) };
    private int _greetingIndex;
    private int _currentStep;
    private bool _auroraRunning;
    private double _lastAuroraSeconds;
    private bool _finalizing;
    private readonly Stopwatch _auroraClock = Stopwatch.StartNew();

    // Chosen setup state
    private string _selectedTheme = "rounded";
    private string _selectedBlurStyle = "crystal";
    private string _selectedBlurQuality = "balanced";
    private string _selectedAccentHex = "#FFE600";
    private string? _selectedWallpaperPath;
    private double _selectedScale = 1.0;
    private int _selectedCursorSize = 24;
    private bool _use24HourClock = true;
    private string? _pendingWifiSsid;
    private bool _wifiSkipped;
    private string _accountSummary = "Existing account";
    private string _updateSummary = "Not checked";
    private bool _updatesCheckedOnce;

    private Control[] _steps = [];
    private Border[] _stepDots = [];
    private readonly List<Button> _swatchButtons = [];
    private readonly List<Button> _wallpaperButtons = [];

    public MainWindow()
    {
        InitializeComponent();

        // Fullscreen when running as the Wayland first-run compositor surface (or inside Preview.sh --welcomer).
        var isManagedPreview = Environment.GetEnvironmentVariable("VOLTRIX_MANAGED_PREVIEW") == "1";
        if ((!Program.PreviewMode || isManagedPreview) && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            WindowState = WindowState.FullScreen;
        }

        _steps = [StepAppearance, StepPersonalize, StepNetwork, StepAccounts, StepUpdates, StepDisplay, StepApps, StepFinish];
        _stepDots = [StepDot0, StepDot1, StepDot2, StepDot3, StepDot4, StepDot5, StepDot6, StepDot7];

        DisplayNameBox.Text = Environment.UserName;
        UsernameBox.Text = Environment.UserName;

        GlassPanel.SolidMode = false;
        GlassPanel.RealtimeMode = true;
        GlassPanel.CrystalMode = true;
        GlassPanel.RoundedTheme = true;

        PopulateHostInfo();
        BuildAccentSwatches();
        BuildWallpaperGallery();
        BuildAppChoices();
        WireChamferedControls();
        BuildLivingBackground();
        WireSelectionPop();
        _greetingTimer.Tick += (_, _) => CycleGreeting();
    }

    private void PopulateHostInfo()
    {
        var user = Environment.UserName;
        var host = Environment.MachineName;
        HostInfoBadge.Text = $"{user}@{host}".ToUpperInvariant();
        if (Program.PreviewMode)
            PreviewModeHint.Text = "PREVIEW MODE (SETTINGS WON'T LOCK FIRST-RUN)";
    }

    private void Window_Opened(object? sender, EventArgs e)
    {
        StartAuroraLoop();
        _greetingTimer.Start();
        PlayHelloIntro();
    }

    private void Window_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Program.PreviewMode)
        {
            Close();
            return;
        }

        if (e.Key == Key.Enter && HelloStage.IsVisible && !_finalizing)
        {
            StartSetup_Click(StartSetupButton, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    // ------------------------------------------------------------------
    // Ambient VSync Aurora Loop
    // ------------------------------------------------------------------
    private void StartAuroraLoop()
    {
        if (_auroraRunning) return;
        _auroraRunning = true;
        RequestAnimationFrame(TickAurora);
    }

    private void TickAurora(TimeSpan _)
    {
        if (!_auroraRunning || !IsVisible) return;
        var t = _auroraClock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(t - _lastAuroraSeconds, 0.001, 0.1);
        _lastAuroraSeconds = t;
        var w = Math.Max(960, Bounds.Width);
        var h = Math.Max(640, Bounds.Height);

        var ax = -120 + Math.Sin(t * 0.31) * (w * 0.14) + _parX;
        var ay = -140 + Math.Cos(t * 0.23) * (h * 0.12) + _parY;
        var bx = (w - 420) + Math.Cos(t * 0.27) * (w * 0.12) - _parX;
        var by = (h - 380) + Math.Sin(t * 0.35) * (h * 0.12) - _parY;
        TickLivingBackground(t, dt, w, h);

        Canvas.SetLeft(AuroraOrbA, ax);
        Canvas.SetTop(AuroraOrbA, ay);
        Canvas.SetLeft(AuroraOrbB, bx);
        Canvas.SetTop(AuroraOrbB, by);

        RequestAnimationFrame(TickAurora);
    }

    // ------------------------------------------------------------------
    // VSync-Locked Smooth Slide + Fade Engine (for pages & stages)
    // ------------------------------------------------------------------
    private static TranslateTransform EnsureSlideTransform(Control control)
    {
        if (control.RenderTransform is TranslateTransform existing)
            return existing;
        var transform = new TranslateTransform();
        control.RenderTransform = transform;
        return transform;
    }

    private void SlideFadeIn(Control target, double fromX, double fromY, double durationMs = 760, Action? onComplete = null)
    {
        var token = ++_nextSlideToken;
        _slideTokens[target] = token;

        target.Transitions = null;
        var transform = EnsureSlideTransform(target);
        transform.X = fromX;
        transform.Y = fromY;
        target.Opacity = 0.0;
        target.IsVisible = true;

        var startTicks = Stopwatch.GetTimestamp();
        void Step(TimeSpan _)
        {
            if (!_slideTokens.TryGetValue(target, out var cur) || cur != token)
                return;

            var elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            var t = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);

            var inv = 1.0 - t;
            var slideEase = 1.0 - inv * inv * inv * inv * inv; // EaseOutQuint (silky slow-motion glide)
            var fadeEase = 1.0 - inv * inv * inv;              // EaseOutCubic

            transform.X = fromX * (1.0 - slideEase);
            transform.Y = fromY * (1.0 - slideEase);
            target.Opacity = fadeEase;

            if (t >= 1.0)
            {
                transform.X = 0.0;
                transform.Y = 0.0;
                target.Opacity = 1.0;
                onComplete?.Invoke();
                return;
            }

            RequestAnimationFrame(Step);
        }

        RequestAnimationFrame(Step);
    }

    private void SlideFadeOut(Control target, double toX, double toY, double durationMs = 480, bool hideOnComplete = true, Action? onComplete = null)
    {
        var token = ++_nextSlideToken;
        _slideTokens[target] = token;

        target.Transitions = null;
        var transform = EnsureSlideTransform(target);
        var startX = transform.X;
        var startY = transform.Y;
        var startOpacity = target.Opacity;

        var startTicks = Stopwatch.GetTimestamp();
        void Step(TimeSpan _)
        {
            if (!_slideTokens.TryGetValue(target, out var cur) || cur != token)
                return;

            var elapsedMs = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            var t = Math.Clamp(elapsedMs / durationMs, 0.0, 1.0);

            // EaseInOutCubic
            var ease = t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;

            transform.X = startX + (toX - startX) * ease;
            transform.Y = startY + (toY - startY) * ease;
            target.Opacity = startOpacity * (1.0 - ease);

            if (t >= 1.0)
            {
                transform.X = 0.0;
                transform.Y = 0.0;
                target.Opacity = 0.0;
                if (hideOnComplete)
                    target.IsVisible = false;
                onComplete?.Invoke();
                return;
            }

            RequestAnimationFrame(Step);
        }

        RequestAnimationFrame(Step);
    }

    // ------------------------------------------------------------------
    // Stage 0: Multilingual Hello Splash
    // ------------------------------------------------------------------
    private void CycleGreeting()
    {
        if (!HelloStage.IsVisible || _finalizing) return;

        _greetingIndex = (_greetingIndex + 1) % Greetings.Length;
        SlideFadeOut(HelloGreetingText, toX: 0, toY: -26, durationMs: 420, hideOnComplete: false, onComplete: () =>
        {
            HelloGreetingText.Text = Greetings[_greetingIndex];
            SlideFadeIn(HelloGreetingText, fromX: 0, fromY: 26, durationMs: 680);
        });
    }

    private void StartSetup_Click(object? sender, RoutedEventArgs e)
    {
        _greetingTimer.Stop();
        SlideFadeOut(HelloStage, toX: 0, toY: -38, durationMs: 460, hideOnComplete: true);
        ShowStep(0, animate: false);
        MorphIntoWizard();
    }

    private async void SkipSetup_Click(object? sender, RoutedEventArgs e)
    {
        _greetingTimer.Stop();
        await FinalizeAndLaunchDesktopAsync(applySelections: false);
    }

    // ------------------------------------------------------------------
    // Wizard Step Navigation & Smooth Slide + Fade Transitions
    // ------------------------------------------------------------------
    private void ShowStep(int index, bool animate)
    {
        index = Math.Clamp(index, 0, _steps.Length - 1);
        var previous = _currentStep;
        var forward = index >= previous;
        _currentStep = index;

        if (animate && previous != index)
        {
            SwapHeaderText(StepCategoryText, StepCategories[index], forward);
            SwapHeaderText(StepCounterText, $"{index + 1:00} / {_steps.Length:00}", forward);
        }
        else
        {
            StepCategoryText.Text = StepCategories[index];
            StepCounterText.Text = $"{index + 1:00} / {_steps.Length:00}";
        }
        SetParallaxForStep(index);
        if (animate)
        {
            var size = StepShellSizes[Math.Min(index, StepShellSizes.Length - 1)];
            MorphAnimator.MorphSize(WizardShell, size.W, size.H, options: ShellMorphOptions);
        }
        BackButton.IsVisible = index > 0;
        NextButton.Content = index == _steps.Length - 1 ? "Enter Voltrix  →" : "Continue  →";

        // Morph step indicator pills
        for (var i = 0; i < _stepDots.Length; i++)
        {
            var dot = _stepDots[i];
            var active = i == index;
            dot.Background = active
                ? AccentTheme.Solid(255)
                : i < index
                    ? AccentTheme.Solid(0x88)
                    : new SolidColorBrush(Color.Parse("#3A3C4E"));
            MorphAnimator.MorphSize(dot, active ? 34 : 10, 7, options: PillMorphOptions);
        }

        if (index == 2)
            _ = ScanWifiAsync();
        if (index == 4 && !_updatesCheckedOnce)
        {
            _updatesCheckedOnce = true;
            _ = RunCheckUpdatesAsync();
        }
        if (index == _steps.Length - 1)
            RefreshSummaryChips();

        var outgoing = previous != index && previous >= 0 && previous < _steps.Length ? _steps[previous] : null;
        for (var i = 0; i < _steps.Length; i++)
        {
            if (i != index && !ReferenceEquals(_steps[i], outgoing))
                _steps[i].IsVisible = false;
        }

        var target = _steps[index];
        if (animate && outgoing is not null)
        {
            var outX = forward ? -60.0 : 60.0;
            var inX = forward ? 76.0 : -76.0;
            SlideFadeOut(outgoing, toX: outX, toY: 0, durationMs: 420, hideOnComplete: true);
            SlideFadeIn(target, fromX: inX * 0.55, fromY: 0, durationMs: 700);
            StaggerStep(target, baseDelayMs: 110);
        }
        else if (animate)
        {
            SlideFadeIn(target, fromX: forward ? 40.0 : -40.0, fromY: 0, durationMs: 700);
            StaggerStep(target, baseDelayMs: 110);
        }
        else
        {
            if (outgoing is not null)
                outgoing.IsVisible = false;
            var transform = EnsureSlideTransform(target);
            transform.X = 0.0;
            transform.Y = 0.0;
            target.IsVisible = true;
            target.Opacity = 1.0;
        }
    }

    private void SwapHeaderText(TextBlock label, string text, bool forward)
    {
        SlideFadeOut(label, toX: 0, toY: forward ? -14 : 14, durationMs: 190, hideOnComplete: false, onComplete: () =>
        {
            label.Text = text;
            SlideFadeIn(label, fromX: 0, fromY: forward ? 14 : -14, durationMs: 420);
        });
    }

    private void Back_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentStep > 0)
            ShowStep(_currentStep - 1, animate: true);
    }

    private async void Next_Click(object? sender, RoutedEventArgs e)
    {
        if (_currentStep < _steps.Length - 1)
        {
            ShowStep(_currentStep + 1, animate: true);
            return;
        }

        await FinalizeAndLaunchDesktopAsync(applySelections: true);
    }

    // ------------------------------------------------------------------
    // Step 0: Appearance & Material (live preview!)
    // ------------------------------------------------------------------
    private void SelectRoundedTheme_Click(object? sender, RoutedEventArgs e)
    {
        _selectedTheme = "rounded";
        ThemeRoundedCard.Classes.Add("selected");
        ThemeSharpedCard.Classes.Remove("selected");
        GlassPanel.RoundedTheme = true;
        if (Application.Current is not null)
            Application.Current.Resources["CardCornerRadius"] = new CornerRadius(16);
        WizardShell.CornerRadius = new CornerRadius(22);
        WizardShell.InvalidateVisual();
        RefreshChamfers();
        WelcomerConfig.SaveTheme(_selectedTheme);
    }

    private void SelectSharpedTheme_Click(object? sender, RoutedEventArgs e)
    {
        _selectedTheme = "sharped";
        ThemeSharpedCard.Classes.Add("selected");
        ThemeRoundedCard.Classes.Remove("selected");
        GlassPanel.RoundedTheme = false;
        if (Application.Current is not null)
            Application.Current.Resources["CardCornerRadius"] = new CornerRadius(3);
        WizardShell.CornerRadius = new CornerRadius(3);
        WizardShell.InvalidateVisual();
        RefreshChamfers();
        WelcomerConfig.SaveTheme(_selectedTheme);
    }

    private void SelectCrystal_Click(object? sender, RoutedEventArgs e)
    {
        _selectedBlurStyle = "crystal";
        MaterialCrystalBtn.Classes.Add("selected");
        MaterialGlassBtn.Classes.Remove("selected");
        GlassPanel.CrystalMode = true;
        WizardShell.InvalidateVisual();
        WelcomerConfig.SaveBlurStyle(_selectedBlurStyle);
    }

    private void SelectGlass_Click(object? sender, RoutedEventArgs e)
    {
        _selectedBlurStyle = "glass";
        MaterialGlassBtn.Classes.Add("selected");
        MaterialCrystalBtn.Classes.Remove("selected");
        GlassPanel.CrystalMode = false;
        WizardShell.InvalidateVisual();
        WelcomerConfig.SaveBlurStyle(_selectedBlurStyle);
    }

    private void SelectBlur_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string level) return;
        _selectedBlurQuality = level;
        foreach (var b in new[] { BlurRealtimeBtn, BlurHighBtn, BlurBalancedBtn, BlurWallpaperBtn, BlurOffBtn })
            b.Classes.Set("selected", ReferenceEquals(b, btn));

        GlassPanel.SolidMode = level == "off";
        GlassPanel.RealtimeMode = level != "off";
        WizardShell.InvalidateVisual();
        WelcomerConfig.SaveBlurQuality(level);
    }

    // ------------------------------------------------------------------
    // Step 1: Accent Color & Wallpaper
    // ------------------------------------------------------------------
    private void BuildAccentSwatches()
    {
        AccentSwatchesPanel.Children.Clear();
        _swatchButtons.Clear();

        foreach (var (name, hex) in AccentPresets)
        {
            var btn = new Button
            {
                Classes = { "swatch-dot" },
                Background = new SolidColorBrush(Color.Parse(hex)),
                Tag = hex
            };
            ToolTip.SetTip(btn, $"{name} ({hex})");
            if (string.Equals(hex, _selectedAccentHex, StringComparison.OrdinalIgnoreCase))
                btn.Classes.Add("selected");

            btn.Click += (_, _) => ApplyAccentHex(hex, btn);
            _swatchButtons.Add(btn);
            AccentSwatchesPanel.Children.Add(btn);
        }
    }

    private void ApplyAccentHex(string hex, Button? activeSwatch = null)
    {
        if (!AccentTheme.TryParse(hex, out var color)) return;
        _selectedAccentHex = AccentTheme.ToHex(color);
        CustomAccentBox.Text = _selectedAccentHex;

        foreach (var btn in _swatchButtons)
            btn.Classes.Set("selected", activeSwatch is not null
                ? ReferenceEquals(btn, activeSwatch)
                : string.Equals(btn.Tag as string, _selectedAccentHex, StringComparison.OrdinalIgnoreCase));

        WelcomerConfig.SaveAccent(_selectedAccentHex);
        // Repaint step dots immediately with new accent
        ShowStep(_currentStep, animate: false);
    }

    private void ApplyCustomAccent_Click(object? sender, RoutedEventArgs e)
        => ApplyAccentHex(CustomAccentBox.Text ?? "");

    private void CustomAccentBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ApplyAccentHex(CustomAccentBox.Text ?? "");
            e.Handled = true;
        }
    }

    private void BuildWallpaperGallery()
    {
        WallpaperGallery.Children.Clear();
        _wallpaperButtons.Clear();
        var wallpapers = WelcomerConfig.DiscoverWallpapers();
        if (wallpapers.Count == 0)
        {
            WallpaperStatusText.Text = "No bundled wallpapers found yet — you can set any image or video later in Settings.";
            return;
        }

        for (var i = 0; i < wallpapers.Count; i++)
        {
            var path = wallpapers[i];
            var idx = i + 1;
            Bitmap? thumb = null;
            try
            {
                using var stream = File.OpenRead(path);
                thumb = Bitmap.DecodeToWidth(stream, 320);
            }
            catch { }

            var cardContent = new StackPanel { Spacing = 6 };
            if (thumb is not null)
            {
                cardContent.Children.Add(new Border
                {
                    Width = 220,
                    Height = 124,
                    CornerRadius = new CornerRadius(10),
                    ClipToBounds = true,
                    Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill }
                });
            }
            cardContent.Children.Add(new TextBlock
            {
                Text = $"Voltrix {idx:00}",
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                Foreground = Brushes.White
            });

            var btn = new Button
            {
                Classes = { "choice-card" },
                Width = 252,
                Margin = new Thickness(0, 0, 12, 12),
                Padding = new Thickness(12),
                Content = cardContent,
                Tag = path
            };
            btn.Click += (_, _) => SelectWallpaper(path, btn);
            _wallpaperButtons.Add(btn);
            WallpaperGallery.Children.Add(btn);

            if (i == 0)
                SelectWallpaper(path, btn, persist: false);
        }
    }

    private void SelectWallpaper(string path, Button selectedBtn, bool persist = true)
    {
        _selectedWallpaperPath = path;
        foreach (var b in _wallpaperButtons)
            b.Classes.Set("selected", ReferenceEquals(b, selectedBtn));

        try
        {
            using var stream = File.OpenRead(path);
            BackdropWallpaper.Source = Bitmap.DecodeToWidth(stream, 1600);
            WallpaperStatusText.Text = $"Selected: {Path.GetFileName(path)}";
        }
        catch
        {
            WallpaperStatusText.Text = Path.GetFileName(path);
        }

        if (persist)
            _ = WelcomerConfig.ApplyWallpaperAsync(path);
    }

    // ------------------------------------------------------------------
    // Step 2: Wi-Fi Connectivity (nmcli) + Skip
    // ------------------------------------------------------------------
    private void RefreshWifi_Click(object? sender, RoutedEventArgs e) => _ = ScanWifiAsync();

    private void SkipWifi_Click(object? sender, RoutedEventArgs e)
    {
        _wifiSkipped = true;
        ShowStep(3, animate: true);
    }

    private async Task ScanWifiAsync()
    {
        RefreshWifiButton.IsEnabled = false;
        NetworkStatusBanner.Text = "Scanning nearby Wi-Fi networks...";
        WifiListPanel.Children.Clear();

        var (okState, stateOut) = await WelcomerConfig.RunCommandAsync("nmcli", ["-t", "-f", "TYPE,STATE,CONNECTION", "dev"]);
        if (okState)
        {
            var connected = stateOut.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.Contains(":connected:", StringComparison.OrdinalIgnoreCase));
            if (connected is not null)
            {
                var parts = connected.Split(':');
                var connName = parts.Length >= 3 ? parts[2] : "Connected";
                NetworkStatusBanner.Text = $"Connected via {parts[0]} ({connName})";
            }
            else
            {
                NetworkStatusBanner.Text = "Not connected yet — pick a Wi-Fi network below or continue offline.";
            }
        }
        else
        {
            NetworkStatusBanner.Text = "NetworkManager unavailable in this environment — you can continue offline.";
            RefreshWifiButton.IsEnabled = true;
            return;
        }

        var (okList, listOut) = await WelcomerConfig.RunCommandAsync("nmcli", ["-t", "-f", "ACTIVE,SSID,SIGNAL,SECURITY", "dev", "wifi", "list"]);
        RefreshWifiButton.IsEnabled = true;
        if (!okList || string.IsNullOrWhiteSpace(listOut))
        {
            WifiListPanel.Children.Add(new TextBlock
            {
                Text = "No Wi-Fi networks detected. Ethernet or offline setup is ready to continue.",
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.Parse("#8E92A8")),
                Margin = new Thickness(4, 8)
            });
            return;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in listOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var cols = raw.Split(':');
            if (cols.Length < 4) continue;
            var active = cols[0].Equals("yes", StringComparison.OrdinalIgnoreCase);
            var ssid = cols[1].Trim();
            if (string.IsNullOrEmpty(ssid) || !seen.Add(ssid)) continue;
            var signal = cols[2].Trim();
            var security = string.IsNullOrWhiteSpace(cols[3]) || cols[3] == "--" ? "Open" : cols[3].Trim();

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 12 };
            row.Children.Add(new TextBlock
            {
                Text = ssid,
                FontSize = 14,
                FontWeight = active ? FontWeight.Bold : FontWeight.SemiBold,
                Foreground = active ? AccentTheme.Solid(255) : Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            });
            var secText = new TextBlock
            {
                Text = active ? "Connected" : security,
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.Parse(active ? "#7CE8B5" : "#9EA1B6")),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(secText, 1);
            row.Children.Add(secText);

            var sigText = new TextBlock
            {
                Text = $"{signal}%",
                FontSize = 12,
                FontWeight = FontWeight.Bold,
                Foreground = AccentTheme.Solid(220),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sigText, 2);
            row.Children.Add(sigText);

            var itemBtn = new Button
            {
                Classes = { "choice-card" },
                Padding = new Thickness(16, 11),
                Content = row
            };
            if (active) itemBtn.Classes.Add("selected");
            itemBtn.Click += (_, _) => OnWifiSelected(ssid, security, itemBtn);
            WifiListPanel.Children.Add(itemBtn);
        }
    }

    private void OnWifiSelected(string ssid, string security, Button sourceBtn)
    {
        _pendingWifiSsid = ssid;
        if (security == "Open")
        {
            _ = ConnectWifiAsync(ssid, null);
            return;
        }

        WifiSelectedSsidText.Text = $"Connect to \"{ssid}\" ({security})";
        WifiPasswordBox.Text = "";
        SlideFadeIn(WifiPasswordCard, fromX: 0, fromY: 22, durationMs: 480);
        WifiPasswordBox.Focus();
    }

    private void WifiCancel_Click(object? sender, RoutedEventArgs e)
    {
        _pendingWifiSsid = null;
        SlideFadeOut(WifiPasswordCard, toX: 0, toY: 22, durationMs: 380, hideOnComplete: true);
    }

    private void WifiConnect_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_pendingWifiSsid))
            _ = ConnectWifiAsync(_pendingWifiSsid, WifiPasswordBox.Text);
    }

    private void WifiPasswordBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(_pendingWifiSsid))
        {
            _ = ConnectWifiAsync(_pendingWifiSsid, WifiPasswordBox.Text);
            e.Handled = true;
        }
    }

    private async Task ConnectWifiAsync(string ssid, string? password)
    {
        WifiConnectBtn.IsEnabled = false;
        NetworkStatusBanner.Text = $"Connecting to {ssid}...";

        var args = string.IsNullOrEmpty(password)
            ? new[] { "dev", "wifi", "connect", ssid }
            : new[] { "dev", "wifi", "connect", ssid, "password", password };

        var (ok, output) = await WelcomerConfig.RunCommandAsync("nmcli", args, 15000);
        WifiConnectBtn.IsEnabled = true;

        if (ok)
        {
            NetworkStatusBanner.Text = $"Connected to {ssid}!";
            SlideFadeOut(WifiPasswordCard, toX: 0, toY: 22, durationMs: 380, hideOnComplete: true);
            await ScanWifiAsync();
        }
        else
        {
            NetworkStatusBanner.Text = $"Could not connect to {ssid}: {output}";
        }
    }

    // ------------------------------------------------------------------
    // Step 3: User & Root Account Setup
    // ------------------------------------------------------------------
    private void SamePasswordForRoot_Click(object? sender, RoutedEventArgs e)
    {
        RootPasswordFields.IsVisible = SamePasswordForRootCheck.IsChecked != true;
    }

    private void SkipAccounts_Click(object? sender, RoutedEventArgs e)
    {
        _accountSummary = $"{Environment.UserName} (existing)";
        ShowStep(4, animate: true);
    }

    private async void ApplyAccount_Click(object? sender, RoutedEventArgs e)
    {
        var displayName = string.IsNullOrWhiteSpace(DisplayNameBox.Text) ? Environment.UserName : DisplayNameBox.Text.Trim();
        var username = string.IsNullOrWhiteSpace(UsernameBox.Text) ? Environment.UserName : UsernameBox.Text.Trim();
        var userPw = UserPasswordBox.Text ?? "";
        var userPwConfirm = UserPasswordConfirmBox.Text ?? "";
        var sameForRoot = SamePasswordForRootCheck.IsChecked == true;
        var rootPw = RootPasswordBox.Text ?? "";
        var rootPwConfirm = RootPasswordConfirmBox.Text ?? "";

        if (!string.IsNullOrEmpty(userPw) && userPw != userPwConfirm)
        {
            AccountStatusText.Text = "User passwords do not match.";
            return;
        }
        if (!sameForRoot && !string.IsNullOrEmpty(rootPw) && rootPw != rootPwConfirm)
        {
            AccountStatusText.Text = "Root passwords do not match.";
            return;
        }

        ApplyAccountBtn.IsEnabled = false;
        AccountStatusText.Text = "Applying account settings...";
        WelcomerConfig.SaveAccountProfile(displayName, username);

        var (ok, msg) = await WelcomerConfig.ApplyAccountPasswordsAsync(username, userPw, rootPw, sameForRoot);
        ApplyAccountBtn.IsEnabled = true;
        AccountStatusText.Text = msg;
        if (ok)
            _accountSummary = $"{displayName} ({username})";
    }

    // ------------------------------------------------------------------
    // Step 4: Check for Updates
    // ------------------------------------------------------------------
    private void CheckUpdates_Click(object? sender, RoutedEventArgs e) => _ = RunCheckUpdatesAsync();

    private void SkipUpdates_Click(object? sender, RoutedEventArgs e)
    {
        _updateSummary = "Skipped";
        ShowStep(5, animate: true);
    }

    private async Task RunCheckUpdatesAsync()
    {
        CheckUpdatesBtn.IsEnabled = false;
        InstallUpdatesBtn.IsVisible = false;
        UpdateProgressBar.IsVisible = true;
        UpdateStatusBadge.Text = "CHECKING";
        UpdateStatusTitle.Text = "Checking for Voltrix updates...";
        UpdateStatusDetail.Text = "Contacting update channel and inspecting local build.";

        var (state, title, detail, canInstall) = await WelcomerConfig.CheckUpdatesAsync();

        UpdateProgressBar.IsVisible = false;
        CheckUpdatesBtn.IsEnabled = true;
        UpdateStatusTitle.Text = title;
        UpdateStatusDetail.Text = detail;
        InstallUpdatesBtn.IsVisible = canInstall;

        UpdateStatusBadge.Text = state switch
        {
            "available" => "UPDATE AVAILABLE",
            "offline" => "OFFLINE",
            _ => "UP TO DATE"
        };
        _updateSummary = state switch
        {
            "available" => "Updates available",
            "offline" => "Offline",
            _ => "Up to date"
        };
    }

    private async void InstallUpdates_Click(object? sender, RoutedEventArgs e)
    {
        InstallUpdatesBtn.IsEnabled = false;
        CheckUpdatesBtn.IsEnabled = false;
        UpdateProgressBar.IsVisible = true;
        UpdateStatusBadge.Text = "UPDATING";
        UpdateStatusTitle.Text = "Pulling Voltrix updates...";

        var (ok, msg) = await WelcomerConfig.RunUpdateAsync();

        UpdateProgressBar.IsVisible = false;
        InstallUpdatesBtn.IsEnabled = true;
        CheckUpdatesBtn.IsEnabled = true;
        UpdateStatusBadge.Text = ok ? "UPDATED" : "UPDATE FAILED";
        UpdateStatusTitle.Text = ok ? "Updates ready" : "Update did not complete";
        UpdateStatusDetail.Text = msg;
        if (ok)
        {
            InstallUpdatesBtn.IsVisible = false;
            _updateSummary = "Updated";
        }
    }

    // ------------------------------------------------------------------
    // Step 5: Display Scale, Cursor & Clock
    // ------------------------------------------------------------------
    private void SelectScale_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string raw || !double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var scale))
            return;
        _selectedScale = scale;
        foreach (var child in ScaleOptionsPanel.Children.OfType<Button>())
            child.Classes.Set("selected", ReferenceEquals(child, btn));
        WelcomerConfig.SaveManualDpi(scale);
    }

    private void SelectCursor_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string raw || !int.TryParse(raw, out var size))
            return;
        _selectedCursorSize = size;
        foreach (var child in CursorOptionsPanel.Children.OfType<Button>())
            child.Classes.Set("selected", ReferenceEquals(child, btn));
        WelcomerConfig.SaveCursorSize(size);
    }

    private void SelectClock24_Click(object? sender, RoutedEventArgs e)
    {
        _use24HourClock = true;
        Clock24Btn.Classes.Add("selected");
        Clock12Btn.Classes.Remove("selected");
        WelcomerConfig.SaveClockFormat(true);
    }

    private void SelectClock12_Click(object? sender, RoutedEventArgs e)
    {
        _use24HourClock = false;
        Clock12Btn.Classes.Add("selected");
        Clock24Btn.Classes.Remove("selected");
        WelcomerConfig.SaveClockFormat(false);
    }

    // ------------------------------------------------------------------
    // Step 4: Summary & Finalize
    // ------------------------------------------------------------------
    private void RefreshSummaryChips()
    {
        SummaryChipsPanel.Children.Clear();
        var items = new[]
        {
            ("Shape", _selectedTheme == "rounded" ? "Rounded" : "Sharped"),
            ("Material", _selectedBlurStyle == "crystal" ? "Crystal" : "Glass"),
            ("Blur", char.ToUpperInvariant(_selectedBlurQuality[0]) + _selectedBlurQuality[1..]),
            ("Accent", _selectedAccentHex),
            ("Network", _wifiSkipped ? "Skipped" : "Configured"),
            ("Account", _accountSummary),
            ("Updates", _updateSummary),
            ("Scale", $"{Math.Round(_selectedScale * 100)}%"),
            ("Cursor", $"{_selectedCursorSize} px"),
            ("Clock", _use24HourClock ? "24-Hour" : "12-Hour"),
            ("Apps", $"{_appChoices.Count(kv => kv.Value)}/{_appChoices.Count}")
        };

        foreach (var (k, v) in items)
        {
            SummaryChipsPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.Parse("#661E202E")),
                BorderBrush = AccentTheme.Solid(0x55),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 7),
                Margin = new Thickness(0, 0, 8, 8),
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = $"{k}:", FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#9EA1B6")) },
                        new TextBlock { Text = v, FontSize = 11.5, FontWeight = FontWeight.Bold, Foreground = AccentTheme.Solid(255) }
                    }
                }
            });
        }
    }

    private async Task FinalizeAndLaunchDesktopAsync(bool applySelections)
    {
        if (_finalizing) return;
        _finalizing = true;
        if (applySelections && !Program.PreviewMode) WelcomerConfig.SaveBuiltInApps(_appChoices);

        var outgoing = WizardShell.IsVisible ? (Control)WizardShell : HelloStage;
        SlideFadeOut(outgoing, toX: 0, toY: -36, durationMs: 520, hideOnComplete: true);
        SlideFadeIn(FinalizingStage, fromX: 0, fromY: 36, durationMs: 860);

        await Task.Delay(450);

        if (applySelections)
        {
            FinalizingTitleText.Text = "Applying your style...";
            WelcomerConfig.SaveTheme(_selectedTheme);
            WelcomerConfig.SaveBlurStyle(_selectedBlurStyle);
            WelcomerConfig.SaveBlurQuality(_selectedBlurQuality);
            WelcomerConfig.SaveAccent(_selectedAccentHex);
            WelcomerConfig.SaveManualDpi(_selectedScale);
            WelcomerConfig.SaveCursorSize(_selectedCursorSize);
            WelcomerConfig.SaveClockFormat(_use24HourClock);
            if (!string.IsNullOrWhiteSpace(_selectedWallpaperPath))
                await WelcomerConfig.ApplyWallpaperAsync(_selectedWallpaperPath);
            await Task.Delay(550);
        }

        FinalizingTitleText.Text = "Preparing your workspace...";
        FinalizingSubText.Text = "Starting Voltrix Desktop Shell";
        WelcomerConfig.MarkCompleted(_selectedTheme, _selectedBlurStyle, _selectedBlurQuality, _selectedAccentHex, _selectedScale, _selectedCursorSize, _use24HourClock);
        await Task.Delay(500);

        FinalizingTitleText.Text = "Welcome to Voltrix";
        FinalizingSubText.Text = "Enjoy your new workspace";
        await WelcomerConfig.NotifyCompositorCompleteAsync();
        await Task.Delay(450);

        _auroraRunning = false;
        Close();
    }
}
