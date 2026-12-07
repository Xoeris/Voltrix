using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace VoltDsk;

public partial class MainWindow
{
    private static bool _cascadesEveryGlassPanel;

    private void WireCinematicOverlays()
    {
        Cinematic.UseWelcomerSpring();

        // Every panel, menu and dialog made of glass, including those created in code, flows its content in when shown.
        if (!_cascadesEveryGlassPanel)
        {
            _cascadesEveryGlassPanel = true;
            Visual.IsVisibleProperty.Changed.AddClassHandler<GlassPanel>((panel, e) =>
            {
                if (e.NewValue is true) Cinematic.FlowRowsSoon(panel);
            });
        }

        // These are shown by an overlay around them, so their own visibility never changes.
        Cinematic.Cascade(PowerOverlay, PowerPanel);
        Cinematic.Cascade(AppsDrawer, DrawerPanel);
        Cinematic.Cascade(AdvancedDrawer, AdvancedDrawerPanel);
        Cinematic.Cascade(RecentAppsOverlay, RecentAppsPanel);

        // The expanded island fades in rather than becoming visible; it takes input only while expanded.
        DynamicIslandExpandedContent.PropertyChanged += (_, e) =>
        {
            if (e.Property == InputElement.IsHitTestVisibleProperty && e.NewValue is true)
                Cinematic.FlowRowsSoon(DynamicIslandExpandedContent);
        };

        // Switching from one quick panel to another keeps the panel open; its title is what changes.
        QuickPanelTitle.PropertyChanged += (_, e) =>
        {
            if (e.Property.Name == "Text" && SystemQuickPanel.IsVisible) Cinematic.FlowRowsSoon(SystemQuickPanel);
        };
    }
}
