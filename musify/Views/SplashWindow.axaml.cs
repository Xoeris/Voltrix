using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Musify.Core;
using Musify.ViewModels;

namespace Musify.Views;

/// <summary>
/// Startup splash in the Horizone Engine style. Unlike the Engine's timed steps, each stage waits for the real work:
/// the audio engine (VLC loads its plugins) and the library database, then the main window is built and shown.
/// Turned off in Settings -> Startup ("Show splash screen").
/// </summary>
public partial class SplashWindow : Window
{
    /// <summary>Keeps the splash up long enough to read, even when everything is already warm.</summary>
    private static readonly TimeSpan MinimumShown = TimeSpan.FromMilliseconds(600);

    // The bar creeps toward the end of the current stage while its work runs (VLC can take a few seconds and reports no
    // progress of its own), and jumps ahead as soon as the stage completes, so it never sits still.
    private readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private double _shown, _stageCeiling;

    public SplashWindow()
    {
        InitializeComponent();
        _ticker.Tick += (_, _) =>
        {
            _shown += (_stageCeiling - _shown) * 0.035;
            ProgressBar.Value = _shown * 100;
        };
        Opened += async (_, _) => { _ticker.Start(); await LoadAsync(); };
        Closed += (_, _) => _ticker.Stop();
    }

    private async Task LoadAsync()
    {
        StartupLog.Mark("splash shown");
        var clock = Stopwatch.StartNew();
        try
        {
            Stage("Starting audio engine...", 0.05, 0.55);
            await App.Services.GetRequiredService<PlayerViewModel>().MediaReady;

            Stage("Opening your library...", 0.55, 0.8);
            await App.LibraryWarmUp;

            Stage("Preparing interface...", 0.8, 0.95);
            await Task.Delay(50); // let the text and bar repaint before the main window is built on this thread
            var main = App.CreateMainWindow();

            Stage("Ready", 1.0, 1.0);
            var left = MinimumShown - clock.Elapsed;
            if (left > TimeSpan.Zero) await Task.Delay(left);

            main.Show();
            Close();
        }
        catch (Exception ex)
        {
            // Never block startup on the splash: report briefly, then open Musify anyway.
            StatusText.Text = "Startup error: " + ex.Message;
            await Task.Delay(2500);
            App.CreateMainWindow().Show();
            Close();
        }
    }

    /// <summary>Shows a stage: the bar jumps to at least <paramref name="from"/> and then creeps toward <paramref name="to"/>.</summary>
    private void Stage(string text, double from, double to)
    {
        StatusText.Text = text;
        _shown = Math.Max(_shown, from);
        _stageCeiling = to;
        ProgressBar.Value = _shown * 100;
    }
}
