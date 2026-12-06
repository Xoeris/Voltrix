using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Threading;

namespace VoltDsk;

/// <summary>Lets other Voltrix programs ask the shell to open its panels, menus, dock and island.
/// The request is one line in the file "ui-request" in the shell's runtime folder (the same folder the screenshot and workspace requests use).
/// The file is read and deleted a moment after it appears. Unknown requests are ignored.
///   panel wifi|bluetooth|battery|monitors|hardware|audio   open that sidebar panel (hardware is the performance panel)
///   panel close
///   power | sidedialog | drawer | notifications           power menu, side dialog (volume and brightness), app drawer, notification panel
///   dock show|hide | minidock show|hide
///   island open|expand|collapse
///   notiland open|close                                     the compact notification island at the top</summary>
public partial class MainWindow
{
    private DispatcherTimer? _uiRequestTimer;

    private void StartUiRequestWatcher()
    {
        if (DisplayIndex != 0) return;   // one window answers: the primary display's
        _uiRequestTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _uiRequestTimer.Tick += async (_, _) => await ProcessUiRequestAsync();
        _uiRequestTimer.Start();
    }

    private async Task ProcessUiRequestAsync()
    {
        var directory = FrameDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return;
        var path = Path.Combine(directory, "ui-request");
        if (!File.Exists(path)) return;
        string text;
        try { text = File.ReadAllText(path).Trim().ToLowerInvariant(); File.Delete(path); }
        catch (IOException) { return; }   // still being written: next tick
        if (text.Length == 0) return;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var verb = parts[0];
        var arg = parts.Length > 1 ? parts[1] : "";
        try
        {
            switch (verb)
            {
                case "panel" when arg is "wifi" or "bluetooth" or "battery" or "monitors" or "hardware" or "audio":
                    await OpenQuickPanelAsync(arg);
                    break;
                case "panel" when arg == "close":
                    CloseQuickPanel();
                    break;
                case "power":
                    ShowPowerOverlay();
                    break;
                case "sidedialog":
                    HoldSidedialogFeedback();
                    break;
                case "drawer":
                    SetAppsDrawerVisible(true);
                    break;
                case "notifications":
                    SetNotificationPanelVisible(true);
                    break;
                case "dock" when arg is "show" or "hide":
                    SetDockVisible(arg == "show");
                    break;
                case "minidock" when arg is "show" or "hide":
                    SetMiniDockVisible(arg == "show");
                    break;
                case "island" when arg is "open" or "expand" or "collapse":
                    SetDynamicIslandExpanded(arg == "expand");
                    ((TranslateTransform)DynamicIslandShell.RenderTransform!).Y = 0;   // slide it into view if it was tucked away
                    PublishOverlayRegions();
                    break;
                case "notiland" when arg is "open" or "close":
                    ((TranslateTransform)NotificationCompact.RenderTransform!).Y = arg == "open" ? 0 : -86;
                    PublishOverlayRegions();
                    break;
                case "mode" when !string.IsNullOrWhiteSpace(arg):
                    TriggerModeSwitchFromCli(arg);
                    break;
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"ui-request '{text}' failed: {exception.Message}");
        }
    }
}
