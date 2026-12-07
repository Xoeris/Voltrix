namespace VoltDsk;

public partial class MainWindow
{
    private void WireCinematicOverlays()
    {
        Cinematic.UseWelcomerSpring();
        Cinematic.Cascade(SystemQuickPanel);
        Cinematic.Cascade(PerformanceQuickPanel);
        Cinematic.Cascade(WiFiLoginPanel);
        Cinematic.Cascade(NotificationPanel);
        Cinematic.Cascade(TrayContextMenuPanel);
        Cinematic.Cascade(DockUnpinMenu);
        Cinematic.Cascade(WindowTitlebarMenu);
        Cinematic.Cascade(CaptureMenu);
        Cinematic.Cascade(PowerOverlay, PowerPanel);
        Cinematic.Cascade(AppsDrawer, DrawerPanel);
        Cinematic.Cascade(AdvancedDrawer, AdvancedDrawerPanel);
        Cinematic.Cascade(RecentAppsOverlay, RecentAppsPanel);
    }
}
