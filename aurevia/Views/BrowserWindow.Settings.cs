using Aurevia.Controls;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aurevia.Views;

/// <summary>
/// The Settings screen and its transition, ported from Horizone IDE (IDEWindow.Settings.cs): the sidebar columns fold away and the
/// toolbar fades while the browser fades, the screen slides in sideways, and the title bar swaps its tabs for the screen name.
/// Pages are native windows that cannot fade, so they are hidden first and come back once the browser has unfolded.
/// </summary>
public partial class BrowserWindow
{
    private const int ShellMs = 260;   // Horizone's ShellMs
    private const double ShellSlide = 40;   // px the screen travels sideways
    private readonly Animator _anim = new();
    private SettingsView? _settingsView;
    private bool _shellClosing;
    private double[]? _shellSnap;      // column widths before the fold
    private int _shellToken;
    private readonly List<AureviaWebView> _hiddenForShell = new();

    internal bool IsSettingsOpen => SettingsShellHost.IsVisible && !_shellClosing;

    private void InitSettings()
    {
        TitleSettingsBtn.Click += (_, _) => ToggleSettings();
        ShellBackBtn.Click += (_, _) => CloseSettings();
    }

    internal void ToggleSettings() { if (IsSettingsOpen) CloseSettings(); else OpenSettings(); }

    internal void OpenSettings(string? category = null)
    {
        if (_settingsView == null) { _settingsView = new SettingsView(this, _incognito); SettingsShellView.Child = _settingsView; }
        if (category != null) _settingsView.Select(category);
        if (SettingsShellHost.IsVisible && !_shellClosing) return;
        bool wasClosing = _shellClosing;
        _shellClosing = false;

        HideNativeForShell();
        FindBar.IsVisible = false;
        ShellColumnsEnter();
        TitleBarShell(true);
        SettingsShellHost.IsVisible = true;
        double from = wasClosing ? SettingsShellHost.Opacity : 0;
        _anim.Run("shellF", from, 1, v => SettingsShellHost.Opacity = v, null, 200, wasClosing ? 0 : 60);
        _anim.Run("shell", wasClosing ? 1 - from : 0, 1, v => SetShellOffset(ShellSlide * (1 - v)), null, ShellMs);
    }

    internal void CloseSettings()
    {
        if (!SettingsShellHost.IsVisible || _shellClosing) return;
        _shellClosing = true;
        _anim.Run("shellF", SettingsShellHost.Opacity, 0, v => SettingsShellHost.Opacity = v, () => { SettingsShellHost.IsVisible = false; _shellClosing = false; }, 140);
        _anim.Run("shell", 1, 0, v => SetShellOffset(ShellSlide * (1 - v)), null, ShellMs);
        ShellColumnsExit();
        TitleBarShell(false);
    }

    /// <summary>A Settings link that opens a sidebar panel: back to the browser first, then the panel.</summary>
    internal void OpenFromSettings(string panel)
    {
        CloseSettings();
        DispatcherTimer.RunOnce(() => { if (_openPanel != panel) OpenPanel(panel); }, TimeSpan.FromMilliseconds(ShellMs + 40));
    }

    internal void FocusSettingsSearch() => _settingsView?.FocusSearch();

    /// <summary>Horizontal only: the screen slides in from the right and back out to the right (no vertical move, no scale).</summary>
    private void SetShellOffset(double x)
    {
        if (SettingsShellHost.RenderTransform is TransformGroup g && g.Children[1] is TranslateTransform t) t.X = x;
    }

    /// <summary>The tabs and tab search fade out and the screen name fades in; the Settings button stays, lit in the accent colour.</summary>
    private void TitleBarShell(bool on)
    {
        _anim.Cancel("tb");
        Control[] others = { TabScroller, TabArea, TabSearchBtn };
        TitleSettingsBtn.Tag = on ? "Active" : null;
        if (on)
        {
            TitleBarSettingsLabel.IsVisible = true;
            _anim.Run("tb", 0, 1, v => { foreach (var c in others) c.Opacity = 1 - v; TitleBarSettingsLabel.Opacity = v; },
                () => { foreach (var c in others) c.IsVisible = false; }, 200);
        }
        else
        {
            foreach (var c in others) c.IsVisible = true;
            _anim.Run("tb", 0, 1, v => { foreach (var c in others) c.Opacity = v; TitleBarSettingsLabel.Opacity = 1 - v; },
                () => TitleBarSettingsLabel.IsVisible = false, 200);
        }
    }

    // ---- the browser folding away behind the screen (Horizone ShellColumnsEnter / ShellColumnsExit)

    private ColumnDefinition[] ShellCols => new[] { 0, 1, 2 }.Select(i => ContentGrid.ColumnDefinitions[i]).ToArray();

    private void ShellColumnsEnter()
    {
        ++_shellToken;
        _anim.Cancel("s:");
        var cols = ShellCols;
        if (_shellSnap == null)   // a re-open during the way out keeps the sizes from before the first open
            _shellSnap = cols.Select(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth).ToArray();
        cols[1].MinWidth = 0;     // the side panel's minimum would stop the collapse partway
        ContentGrid.IsHitTestVisible = false;
        for (int i = 0; i < cols.Length; i++)
        {
            var col = cols[i];
            _anim.Run("s:c" + i, col.Width.Value, 0, v => col.Width = new GridLength(v), null, ShellMs);
        }
        // the toolbar only fades (the screen covers its row): changing its height would move the screen's top edge vertically
        _anim.Run("s:toolF", ToolbarBorder.Opacity, 0, v => ToolbarBorder.Opacity = v, null, 150);
        _anim.Run("s:main", ContentGrid.Opacity, 0, v => ContentGrid.Opacity = v, null, 150);
    }

    private void ShellColumnsExit()
    {
        if (_shellSnap == null) { RestoreAfterShell(); return; }
        int token = ++_shellToken;
        _anim.Cancel("s:");
        var cols = ShellCols; var snap = _shellSnap;
        for (int i = 0; i < cols.Length; i++)
        {
            var col = cols[i];
            _anim.Run("s:c" + i, col.Width.Value, snap[i], v => col.Width = new GridLength(v), null, ShellMs);
        }
        _anim.Run("s:toolF", ToolbarBorder.Opacity, 1, v => ToolbarBorder.Opacity = v, null, 200, 60);
        _anim.Run("s:main", ContentGrid.Opacity, 1, v => ContentGrid.Opacity = v, null, 200, 60);

        DispatcherTimer.RunOnce(() =>
        {
            if (token != _shellToken) return;   // Settings was opened again in the meantime
            _anim.Cancel("s:");
            for (int i = 0; i < cols.Length; i++) cols[i].Width = new GridLength(snap[i]);   // literal final values
            if (_openPanel != null) cols[1].MinWidth = 260;
            ToolbarBorder.Opacity = 1; ContentGrid.Opacity = 1; ContentGrid.IsHitTestVisible = true;
            _shellSnap = null;
            RestoreAfterShell();
        }, TimeSpan.FromMilliseconds(ShellMs + 20));
    }

    /// <summary>Hides the native views in this window (pages, sidebar panels): they would stay drawn on top of the screen.
    /// Popped-out pages live in their own window and stay.</summary>
    private void HideNativeForShell()
    {
        foreach (var t in _tabs) if (t.Web != null && t.PopOut == null) t.Web.IsVisible = false;
        foreach (var v in _panelViews.Values.Where(v => v.IsVisible)) { v.IsVisible = false; _hiddenForShell.Add(v); }
    }

    private void RestoreAfterShell()
    {
        foreach (var v in _hiddenForShell) v.IsVisible = true;
        _hiddenForShell.Clear();
        ShowActive();   // the page view follows the active tab again
    }
}
