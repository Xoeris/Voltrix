package android.app;

import android.content.Context;
import android.content.res.Configuration;
import com.xoeris.raven.gen.ApplicationBase;

/** The per-app singleton context. Created by RavenBootstrap before any component, like the real framework does. */
public class Application extends ApplicationBase {
    public Application() {}

    public final void attachRavenContext(Context base) { attachBaseContext(base); }

    @Override public Context getApplicationContext() { return this; }

    public void onCreate() {}
    public void onTerminate() {}
    public void onLowMemory() {}
    public void onTrimMemory(int level) {}
    public void onConfigurationChanged(Configuration newConfig) {}
}
