using System.Diagnostics;
using Avalonia.Threading;

namespace Aurevia.Views;

/// <summary>Keyed tweens with a cubic ease-out, as Horizone IDE's Animate/CancelAnimations: starting a key replaces its running tween.</summary>
internal sealed class Animator
{
    private readonly Dictionary<string, DispatcherTimer> _running = new();

    public void Run(string key, double from, double to, Action<double> set, Action? done, int ms, int delay = 0)
    {
        Cancel(key, exact: true);
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) =>
        {
            double t = clock.Elapsed.TotalMilliseconds - delay;
            if (t < 0) return;
            double p = Math.Min(1, t / ms);
            set(from + (to - from) * (1 - Math.Pow(1 - p, 3)));
            if (p < 1) return;
            timer.Stop();
            _running.Remove(key);
            done?.Invoke();
        };
        _running[key] = timer;
        if (delay == 0) set(from);
        timer.Start();
    }

    /// <summary>Stops every tween whose key starts with <paramref name="prefix"/> (or equals it when exact), without running its end action.</summary>
    public void Cancel(string prefix, bool exact = false)
    {
        foreach (var k in _running.Keys.Where(k => exact ? k == prefix : k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            _running[k].Stop();
            _running.Remove(k);
        }
    }
}
