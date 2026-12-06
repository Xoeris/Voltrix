package com.xoeris.raven.runtime;

import android.content.ComponentName;
import android.content.pm.ActivityInfo;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.ServiceInfo;
import com.xoeris.raven.gen.PackageManagerBase;

/**
 * PackageManager for the single running app. Component lookups that RAVEN does not model throw NameNotFoundException,
 * which real apps already handle for missing components.
 */
public final class RavenPackageManager extends PackageManagerBase {
    private final String packageName;

    public RavenPackageManager(String packageName) { this.packageName = packageName; }

    @Override
    public PackageInfo getPackageInfo(String pkg, int flags) throws NameNotFoundException {
        if (!packageName.equals(pkg)) throw new NameNotFoundException(pkg);
        PackageInfo info = new PackageInfo();
        info.packageName = packageName;
        info.versionName = "1.0";
        info.applicationInfo = getApplicationInfo(pkg, flags);
        return info;
    }

    @Override
    public ApplicationInfo getApplicationInfo(String pkg, int flags) throws NameNotFoundException {
        if (!packageName.equals(pkg)) throw new NameNotFoundException(pkg);
        ApplicationInfo ai = new ApplicationInfo();
        ai.packageName = packageName;
        ai.name = null;
        ai.enabled = true;
        return ai;
    }

    @Override
    public ActivityInfo getActivityInfo(ComponentName component, int flags) throws NameNotFoundException {
        if (component == null || !packageName.equals(component.getPackageName())) throw new NameNotFoundException(String.valueOf(component));
        ActivityInfo ai = new ActivityInfo();
        ai.packageName = packageName;
        ai.name = component.getClassName();
        ai.applicationInfo = getApplicationInfo(packageName, flags);
        ai.enabled = true;
        ai.exported = true;
        return ai;
    }

    @Override
    public ServiceInfo getServiceInfo(ComponentName component, int flags) throws NameNotFoundException {
        throw new NameNotFoundException(String.valueOf(component));
    }

    @Override
    public boolean hasSystemFeature(String name) { return false; }
}
