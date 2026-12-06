using Avalonia.Controls;

namespace Voltrix.Settings;

internal abstract class SettingsPage
{
    public abstract string Key { get; }
    public abstract string Title { get; }
    public abstract string Description { get; }
    public abstract string Icon { get; }
    public abstract Control Build(Window owner);

    /// <summary>Called every time the page is shown so live values (volume, networks, ...) can refresh.</summary>
    public virtual Task OnShownAsync() => Task.CompletedTask;
}
