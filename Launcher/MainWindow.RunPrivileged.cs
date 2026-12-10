using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>
/// Launches any desktop application with elevated privileges ("Run as Priviledge") from the Dock,
/// App Drawer, or Advanced App Drawer. Prompts for the administrator password inside the shell
/// when sudo requires one (mirroring MainWindow.Uninstall.cs), grants XWayland access to root
/// via <c>xhost +SI:localuser:root</c> when X11 is active, and launches the GUI application with
/// the active Wayland/X11 session environment preserved.
/// </summary>
public partial class MainWindow
{
    private Grid? _privilegedLayer;
    private GlassPanel? _privilegedCard;
    private TextBlock? _privilegedTitle, _privilegedDetail, _privilegedStatus;
    private TextBox? _privilegedPassword;
    private Button? _privilegedConfirm, _privilegedCancel;
    private bool _privilegedDialogOpen, _privilegedBusy;
    private DesktopApp? _privilegedApp;

    private async void RunAppPrivileged(DesktopApp app)
    {
        if (_privilegedDialogOpen) return;
        SetDockMenuVisible(false);
        SetAppsDrawerVisible(false);
        SetAdvancedDrawerVisible(false);

        var arguments = ParseDesktopExecArguments(app.Exec);
        if (arguments.Count == 0)
        {
            ReportLaunchFailure(app, "Its desktop entry has no executable command.");
            return;
        }
        var resolved = ResolveApplicationExecutable(arguments[0], app);
        if (resolved is null)
        {
            ReportLaunchFailure(app, $"Could not find the application command '{arguments[0]}'.");
            return;
        }

        EnsurePrivilegedDialog();
        _privilegedApp = app;
        _privilegedTitle!.Text = $"Run {app.Name} as Priviledge";
        _privilegedDetail!.Text = $"Administrator authentication is required to launch:\n{resolved}";
        _privilegedStatus!.Text = "";
        _privilegedPassword!.Text = "";
        _privilegedConfirm!.IsEnabled = true;
        _privilegedCancel!.IsEnabled = true;
        _privilegedBusy = false;
        _privilegedDialogOpen = true;
        _privilegedCard!.Wallpaper = _backdropBitmap ?? _wallpaperBitmap;
        _privilegedCard.Opacity = 0;
        if (_privilegedCard.RenderTransform is TranslateTransform tt) tt.Y = 12;
        _privilegedCard.IsVisible = true;
        _privilegedLayer!.IsVisible = true;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        ApplyBlurLevel();
        Dispatcher.UIThread.Post(() =>
        {
            if (!_privilegedDialogOpen) return;
            _privilegedCard.Opacity = 1;
            if (_privilegedCard.RenderTransform is TranslateTransform t) t.Y = 0;
            PublishBlurRegions();
            _privilegedPassword.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void EnsurePrivilegedDialog()
    {
        if (_privilegedLayer is not null) return;
        var accent = new SolidColorBrush(Voltrix.Shared.AccentTheme.Accent);
        _privilegedTitle = new TextBlock { FontSize = 18, FontWeight = FontWeight.SemiBold, Foreground = accent, TextWrapping = TextWrapping.Wrap };
        _privilegedDetail = new TextBlock { FontSize = 13, Foreground = new SolidColorBrush(Color.Parse("#E6E2F0")), TextWrapping = TextWrapping.Wrap };
        _privilegedPassword = new TextBox
        {
            PasswordChar = '●',
            PlaceholderText = "Administrator password",
            Background = new SolidColorBrush(Color.Parse("#4414131A")),
            BorderBrush = new SolidColorBrush(Color.Parse("#665B5566")),
            Foreground = Brushes.White,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 9),
        };
        _privilegedPassword.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            _ = ConfirmPrivilegedLaunchAsync();
        };
        _privilegedStatus = new TextBlock { FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#FF8A8A")), TextWrapping = TextWrapping.Wrap };
        _privilegedCancel = new Button
        {
            Content = "Cancel",
            Padding = new Thickness(16, 8),
            Foreground = new SolidColorBrush(Color.Parse("#F4F0FA")),
            Background = new SolidColorBrush(Color.Parse("#332A2B31")),
            CornerRadius = new CornerRadius(10),
        };
        _privilegedCancel.Click += (_, _) => ClosePrivilegedDialog();
        _privilegedConfirm = new Button
        {
            Content = "Run as Priviledge",
            Padding = new Thickness(16, 8),
            Foreground = Brushes.Black,
            FontWeight = FontWeight.SemiBold,
            Background = accent,
            CornerRadius = new CornerRadius(10),
        };
        _privilegedConfirm.Click += (_, _) => _ = ConfirmPrivilegedLaunchAsync();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _privilegedCancel, _privilegedConfirm } };

        var slideTransform = new TranslateTransform(0, 12);
        slideTransform.Transitions = new Avalonia.Animation.Transitions
        {
            new Avalonia.Animation.DoubleTransition
            {
                Property = TranslateTransform.YProperty,
                Duration = TimeSpan.FromMilliseconds(200),
                Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
            },
        };

        _privilegedCard = new GlassPanel
        {
            Width = 440,
            MaxHeight = 420,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Chamfered = true,
            Focusable = true,
            Background = new SolidColorBrush(Color.Parse("#3319181F")),
            BorderBrush = new SolidColorBrush(Color.Parse("#665B5566")),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(24, 22, 24, 22),
            Wallpaper = _backdropBitmap ?? _wallpaperBitmap,
            Opacity = 0,
            IsVisible = false,
            RenderTransform = slideTransform,
            Transitions = new Avalonia.Animation.Transitions
            {
                new Avalonia.Animation.DoubleTransition
                {
                    Property = Visual.OpacityProperty,
                    Duration = TimeSpan.FromMilliseconds(200),
                    Easing = new Avalonia.Animation.Easings.CubicEaseOut(),
                },
            },
            Child = new StackPanel
            {
                Spacing = 14,
                Children =
                {
                    _privilegedTitle,
                    _privilegedDetail,
                    _privilegedPassword,
                    _privilegedStatus,
                    buttons,
                },
            },
        };
        _privilegedCard.PointerPressed += (_, e) => e.Handled = true;

        _privilegedLayer = new Grid
        {
            Background = new SolidColorBrush(Color.Parse("#44000000")),
            IsVisible = false,
            ZIndex = 1_000_002,
            Children = { _privilegedCard },
        };
        _privilegedLayer.PointerPressed += (_, _) => ClosePrivilegedDialog();
        Grid.SetColumnSpan(_privilegedLayer, Math.Max(1, DesktopRoot.ColumnDefinitions.Count));
        Grid.SetRowSpan(_privilegedLayer, Math.Max(1, DesktopRoot.RowDefinitions.Count));
        DesktopRoot.Children.Add(_privilegedLayer);
        _glassPanelsCache = null;
    }

    private void ClosePrivilegedDialog()
    {
        if (_privilegedBusy) return;
        _privilegedDialogOpen = false;
        _privilegedApp = null;
        if (_privilegedPassword is not null) _privilegedPassword.Text = "";
        if (_privilegedCard is not null)
        {
            _privilegedCard.Opacity = 0;
            _privilegedCard.IsVisible = false;
        }
        if (_privilegedLayer is not null) _privilegedLayer.IsVisible = false;
        _overlayRegionSignature = "";
        PublishOverlayRegions();
        PublishBlurRegions();
    }

    private async Task ConfirmPrivilegedLaunchAsync()
    {
        if (_privilegedApp is not { } app || _privilegedBusy) return;
        var password = _privilegedPassword!.Text ?? "";
        if (password.Length == 0)
        {
            _privilegedStatus!.Text = "Enter the administrator password.";
            return;
        }

        _privilegedBusy = true;
        _privilegedConfirm!.IsEnabled = false;
        _privilegedCancel!.IsEnabled = false;
        _privilegedStatus!.Foreground = new SolidColorBrush(Color.Parse("#CFCBDA"));
        _privilegedStatus.Text = "Authenticating…";

        var pamOk = await Task.Run(() => PamPasswordVerifier.Verify(Environment.UserName, password));
        if (!pamOk)
        {
            _privilegedPassword.Text = "";
            _privilegedBusy = false;
            _privilegedCancel.IsEnabled = true;
            _privilegedStatus.Foreground = new SolidColorBrush(Color.Parse("#FF8A8A"));
            _privilegedStatus.Text = "Wrong password. Try again.";
            _privilegedConfirm.IsEnabled = true;
            _privilegedPassword.Focus();
            return;
        }

        var needsSudoPassword = await NeedsSudoPasswordAsync();
        if (needsSudoPassword)
        {
            var auth = await RunPrivilegedAsync(usePassword: true, password, "true", Array.Empty<string>());
            if (!auth.Ok)
            {
                _privilegedPassword.Text = "";
                _privilegedBusy = false;
                _privilegedCancel.IsEnabled = true;
                _privilegedStatus.Foreground = new SolidColorBrush(Color.Parse("#FF8A8A"));
                _privilegedStatus.Text = auth.Message;
                _privilegedConfirm.IsEnabled = true;
                _privilegedPassword.Focus();
                return;
            }
        }

        _privilegedPassword.Text = "";
        _privilegedBusy = false;
        _privilegedCancel.IsEnabled = true;

        var arguments = ParseDesktopExecArguments(app.Exec);
        var resolved = arguments.Count > 0 ? ResolveApplicationExecutable(arguments[0], app) : null;
        ClosePrivilegedDialog();
        if (resolved is not null)
            _ = Task.Run(() => LaunchPrivilegedCore(app, resolved, arguments, usePassword: needsSudoPassword, password: needsSudoPassword ? password : ""));
    }

    private static void AuthorizeRootXDisplay(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return;
        try
        {
            var psi = new ProcessStartInfo("xhost")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.Environment["DISPLAY"] = display;
            psi.ArgumentList.Add("+SI:localuser:root");
            using var proc = Process.Start(psi);
            proc?.WaitForExit(2000);
        }
        catch { }
    }

    private bool LaunchPrivilegedCore(DesktopApp app, string resolvedExecutable, List<string> arguments, bool usePassword, string password)
    {
        var originalExecutable = arguments[0];
        var appStart = new ProcessStartInfo(resolvedExecutable) { UseShellExecute = false };
        foreach (var arg in arguments.Skip(1)) appStart.ArgumentList.Add(arg);

        var inVoltrixSession = Environment.GetEnvironmentVariable("VOLTRIX_SESSION") == "1" &&
                               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) &&
                               !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR"));
        if (inVoltrixSession) ConfigureVoltrixApplicationEnvironment(appStart, app);
        if (IsChromiumApp(app, originalExecutable))
        {
            if (!appStart.ArgumentList.Any(a => a.Equals("--no-sandbox", StringComparison.OrdinalIgnoreCase)))
                appStart.ArgumentList.Add("--no-sandbox");
            if (!appStart.ArgumentList.Any(a => a.StartsWith("--ozone-platform", StringComparison.OrdinalIgnoreCase)))
                appStart.ArgumentList.Add("--ozone-platform-hint=auto");
        }

        // Allow root to connect to the user's XWayland / X11 display when DISPLAY is present.
        var display = appStart.Environment.TryGetValue("DISPLAY", out var configuredDisplay)
            ? configuredDisplay
            : Environment.GetEnvironmentVariable("DISPLAY");
        AuthorizeRootXDisplay(display);

        if (Environment.UserName == "root")
        {
            try { return Process.Start(appStart) is not null; }
            catch (Exception error)
            {
                ReportLaunchFailure(app, error.Message);
                return false;
            }
        }

        var sudo = new ProcessStartInfo("sudo")
        {
            UseShellExecute = false,
            RedirectStandardInput = usePassword,
            RedirectStandardError = true,
        };
        if (usePassword)
        {
            sudo.ArgumentList.Add("-S");
            sudo.ArgumentList.Add("-p");
            sudo.ArgumentList.Add("");
        }
        else
        {
            sudo.ArgumentList.Add("-n");
        }
        sudo.ArgumentList.Add("--");
        sudo.ArgumentList.Add("env");
        sudo.ArgumentList.Add("-u");
        sudo.ArgumentList.Add("WAYLAND_SOCKET");

        // Pass exact configured environment variables from appStart (respecting ConfigureVoltrixApplicationEnvironment).
        var userHome = appStart.Environment.TryGetValue("HOME", out var envHome) && !string.IsNullOrEmpty(envHome)
            ? envHome
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(userHome))
        {
            appStart.Environment["HOME"] = userHome;
            if (!appStart.Environment.TryGetValue("XDG_CONFIG_HOME", out var cfg) || string.IsNullOrEmpty(cfg))
                appStart.Environment["XDG_CONFIG_HOME"] = Path.Combine(userHome, ".config");
            if (!appStart.Environment.TryGetValue("XDG_DATA_HOME", out var data) || string.IsNullOrEmpty(data))
                appStart.Environment["XDG_DATA_HOME"] = Path.Combine(userHome, ".local", "share");
            if (!appStart.Environment.TryGetValue("XDG_CACHE_HOME", out var cache) || string.IsNullOrEmpty(cache))
                appStart.Environment["XDG_CACHE_HOME"] = Path.Combine(userHome, ".cache");
            if (!appStart.Environment.TryGetValue("XDG_STATE_HOME", out var state) || string.IsNullOrEmpty(state))
                appStart.Environment["XDG_STATE_HOME"] = Path.Combine(userHome, ".local", "state");
        }

        string[] forwardVars =
        {
            "HOME", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME",
            "ANDROID_HOME", "ANDROID_SDK_ROOT", "ANDROID_USER_HOME", "JAVA_HOME", "GRADLE_USER_HOME",
            "WAYLAND_DISPLAY", "XDG_RUNTIME_DIR", "DISPLAY", "XAUTHORITY",
            "XDG_SESSION_TYPE", "XDG_CURRENT_DESKTOP", "XDG_SESSION_DESKTOP", "DESKTOP_SESSION",
            "XCURSOR_THEME", "XCURSOR_SIZE", "QT_QPA_PLATFORM", "GDK_BACKEND", "SDL_VIDEODRIVER",
            "DBUS_SESSION_BUS_ADDRESS", "XDG_DATA_DIRS", "PATH",
            "__NV_PRIME_RENDER_OFFLOAD", "__NV_PRIME_RENDER_OFFLOAD_PROVIDER",
            "__GLX_VENDOR_LIBRARY_NAME", "__VK_LAYER_NV_optimus", "DRI_PRIME"
        };
        foreach (var name in forwardVars)
        {
            if (appStart.Environment.TryGetValue(name, out var val) && !string.IsNullOrEmpty(val))
                sudo.ArgumentList.Add($"{name}={val}");
        }

        sudo.ArgumentList.Add(resolvedExecutable);
        foreach (var arg in appStart.ArgumentList) sudo.ArgumentList.Add(arg);

        try
        {
            var proc = Process.Start(sudo);
            if (proc is null)
            {
                ReportLaunchFailure(app, $"Could not start '{app.Name}' with elevated privileges.");
                return false;
            }
            if (usePassword)
            {
                try
                {
                    proc.StandardInput.WriteLine(password);
                    proc.StandardInput.Close();
                }
                catch (IOException) { }
            }
            // Check if sudo failed immediately (e.g. bad binary or sudoers error) and report stderr.
            if (proc.WaitForExit(1200) && proc.ExitCode != 0)
            {
                var err = proc.StandardError.ReadToEnd().Trim();
                var reason = err.Split('\n').LastOrDefault(l => l.Length > 0) ?? $"Exited with code {proc.ExitCode}.";
                ReportLaunchFailure(app, reason);
                return false;
            }
            return true;
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ReportLaunchFailure(app, error.Message);
            return false;
        }
    }

    private static class PamPasswordVerifier
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PamConversation { public ConversationCallback Callback; public IntPtr Data; }
        [StructLayout(LayoutKind.Sequential)]
        private struct PamMessage { public int Style; public IntPtr Message; }
        [StructLayout(LayoutKind.Sequential)]
        private struct PamResponse { public IntPtr Response; public int ReturnCode; }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int ConversationCallback(int count, IntPtr messages, out IntPtr responses, IntPtr data);

        [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
        private static extern int pam_start(string service, string user, ref PamConversation conversation, out IntPtr handle);
        [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
        private static extern int pam_authenticate(IntPtr handle, int flags);
        [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
        private static extern int pam_acct_mgmt(IntPtr handle, int flags);
        [DllImport("libpam.so.0", CallingConvention = CallingConvention.Cdecl)]
        private static extern int pam_end(IntPtr handle, int status);
        [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr calloc(nuint count, nuint size);
        [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr strdup(string value);
        [DllImport("libc.so.6", CallingConvention = CallingConvention.Cdecl)]
        private static extern void free(IntPtr memory);

        public static bool Verify(string user, string password)
        {
            if (!OperatingSystem.IsLinux()) return false;
            ConversationCallback callback = (int count, IntPtr messages, out IntPtr responses, IntPtr _) =>
            {
                responses = IntPtr.Zero;
                if (count <= 0 || count > 32) return 19;
                var size = Marshal.SizeOf<PamResponse>();
                var allocated = calloc((nuint)count, (nuint)size);
                if (allocated == IntPtr.Zero) return 5;
                for (var i = 0; i < count; i++)
                {
                    var messagePtr = Marshal.ReadIntPtr(messages, i * IntPtr.Size);
                    var message = Marshal.PtrToStructure<PamMessage>(messagePtr);
                    if (message.Style is 1 or 2)
                    {
                        var response = new PamResponse { Response = strdup(password), ReturnCode = 0 };
                        if (response.Response == IntPtr.Zero)
                        {
                            for (var j = 0; j < i; j++) free(Marshal.PtrToStructure<PamResponse>(allocated + j * size).Response);
                            free(allocated);
                            return 5;
                        }
                        Marshal.StructureToPtr(response, allocated + i * size, false);
                    }
                }
                responses = allocated;
                return 0;
            };
            var conversation = new PamConversation { Callback = callback };
            IntPtr handle = IntPtr.Zero;
            try
            {
                var result = pam_start("login", user, ref conversation, out handle);
                if (result == 0) result = pam_authenticate(handle, 0);
                if (result == 0) result = pam_acct_mgmt(handle, 0);
                return result == 0;
            }
            catch (DllNotFoundException) { return false; }
            finally
            {
                if (handle != IntPtr.Zero) pam_end(handle, 0);
                GC.KeepAlive(callback);
            }
        }
    }
}
