package android.content;

import android.content.res.Resources;
import android.os.Looper;
import com.xoeris.raven.runtime.FileSharedPreferences;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.util.HashMap;
import java.util.Map;

public class ContextWrapper extends com.xoeris.raven.gen.ContextWrapperBase {
    private Context base;
    private String packageName;
    private File dataDir;
    private Resources resources;
    private final Map<String, SharedPreferences> prefsCache = new HashMap<>();
    private android.content.pm.PackageManager packageManager;

    public ContextWrapper() {}

    public ContextWrapper(Context base) {
        this.base = base;
    }

    public ContextWrapper(String packageName, File dataDir) {
        this(packageName, dataDir, null);
    }

    public ContextWrapper(String packageName, File dataDir, Resources resources) {
        this.packageName = packageName;
        this.dataDir = dataDir;
        this.resources = resources;
    }

    protected void attachBaseContext(Context base) {
        this.base = base;
    }

    /** The root context (no base) owns the resources, so their assets are its assets. */
    @Override
    public android.content.res.AssetManager getAssets() {
        if (base != null) return base.getAssets();
        return resources != null ? resources.getAssets() : null;
    }

    @Override
    public Context getBaseContext() {
        return base;
    }

    @Override
    public String getPackageCodePath() {
        return System.getProperty("raven.apk", "");
    }

    @Override
    public String getPackageResourcePath() {
        return getPackageCodePath();
    }

    @Override
    public String getPackageName() {
        return base != null ? base.getPackageName() : packageName;
    }

    private Context application;

    /** Set by RavenBootstrap on the root context: the Application that getApplicationContext() returns. */
    public final void setRavenApplication(Context app) { this.application = app; }

    @Override
    public Context getApplicationContext() {
        if (base != null) return base.getApplicationContext();
        return application != null ? application : this;
    }

    @Override
    public Looper getMainLooper() {
        return Looper.getMainLooper();
    }

    @Override
    public Resources getResources() {
        return base != null ? base.getResources() : resources;
    }

    @Override
    public File getFilesDir() {
        if (base != null) return base.getFilesDir();
        File f = new File(dataDir, "files");
        f.mkdirs();
        return f;
    }

    @Override
    public File getCacheDir() {
        if (base != null) return base.getCacheDir();
        File f = new File(dataDir, "cache");
        f.mkdirs();
        return f;
    }

    @Override
    public File getDir(String name, int mode) {
        if (base != null) return base.getDir(name, mode);
        File f = new File(dataDir, "app_" + name);
        f.mkdirs();
        return f;
    }

    @Override
    public FileOutputStream openFileOutput(String name, int mode) throws FileNotFoundException {
        if (base != null) return base.openFileOutput(name, mode);
        File f = new File(getFilesDir(), name);
        return new FileOutputStream(f, (mode & MODE_APPEND) != 0);
    }

    @Override
    public FileInputStream openFileInput(String name) throws FileNotFoundException {
        if (base != null) return base.openFileInput(name);
        File f = new File(getFilesDir(), name);
        return new FileInputStream(f);
    }

    @Override
    public boolean deleteFile(String name) {
        if (base != null) return base.deleteFile(name);
        return new File(getFilesDir(), name).delete();
    }

    @Override
    public String[] fileList() {
        if (base != null) return base.fileList();
        String[] list = getFilesDir().list();
        return list != null ? list : new String[0];
    }

    private android.app.ActivityManager activityManager;
    private android.net.ConnectivityManager connectivityManager;

    /** Services RAVEN does not provide stay null. */
    @Override
    public synchronized Object getSystemService(String name) {
        if (base != null) return base.getSystemService(name);
        if ("activity".equals(name)) {
            if (activityManager == null) activityManager = new android.app.ActivityManager(packageName);
            return activityManager;
        }
        if ("connectivity".equals(name)) {
            if (connectivityManager == null) connectivityManager = new android.net.ConnectivityManager();
            return connectivityManager;
        }
        if ("jobscheduler".equals(name)) return new com.xoeris.raven.runtime.RavenJobScheduler();
        return super.getSystemService(name);
    }

    private ContentResolver contentResolver;

    @Override
    public synchronized ContentResolver getContentResolver() {
        if (base != null) return base.getContentResolver();
        if (contentResolver == null) contentResolver = new ContentResolver(this);
        return contentResolver;
    }

    @Override
    public File getExternalFilesDir(String type) {
        File root = new File(android.os.Environment.getExternalStorageDirectory(), "Android/data/" + getPackageName() + "/files");
        File dir = type == null ? root : new File(root, type);
        dir.mkdirs();
        return dir;
    }

    @Override
    public File[] getExternalFilesDirs(String type) {
        return new File[] {getExternalFilesDir(type)};
    }

    @Override
    public File getExternalCacheDir() {
        File dir = new File(android.os.Environment.getExternalStorageDirectory(), "Android/data/" + getPackageName() + "/cache");
        dir.mkdirs();
        return dir;
    }

    @Override
    public File[] getExternalCacheDirs() {
        return new File[] {getExternalCacheDir()};
    }

    @Override
    public File getDataDir() {
        return base != null ? base.getDataDir() : dataDir;
    }

    @Override
    public File getNoBackupFilesDir() {
        if (base != null) return base.getNoBackupFilesDir();
        File f = new File(dataDir, "no_backup");
        f.mkdirs();
        return f;
    }

    @Override
    public File getDatabasePath(String name) {
        if (base != null) return base.getDatabasePath(name);
        if (name.startsWith("/")) return new File(name);
        File dir = new File(dataDir, "databases");
        dir.mkdirs();
        return new File(dir, name);
    }

    @Override
    public android.database.sqlite.SQLiteDatabase openOrCreateDatabase(String name, int mode,
            android.database.sqlite.SQLiteDatabase.CursorFactory factory) {
        return openOrCreateDatabase(name, mode, factory, null);
    }

    @Override
    public android.database.sqlite.SQLiteDatabase openOrCreateDatabase(String name, int mode,
            android.database.sqlite.SQLiteDatabase.CursorFactory factory, android.database.DatabaseErrorHandler errorHandler) {
        if (base != null) return base.openOrCreateDatabase(name, mode, factory, errorHandler);
        android.database.sqlite.SQLiteDatabase db =
                android.database.sqlite.SQLiteDatabase.openOrCreateDatabase(getDatabasePath(name).getPath(), factory);
        if ((mode & MODE_ENABLE_WRITE_AHEAD_LOGGING) != 0) db.enableWriteAheadLogging();
        return db;
    }

    @Override
    public boolean deleteDatabase(String name) {
        if (base != null) return base.deleteDatabase(name);
        return android.database.sqlite.SQLiteDatabase.deleteDatabase(getDatabasePath(name));
    }

    @Override
    public String[] databaseList() {
        if (base != null) return base.databaseList();
        String[] list = new File(dataDir, "databases").list();
        return list != null ? list : new String[0];
    }

    @Override
    public synchronized SharedPreferences getSharedPreferences(String name, int mode) {
        if (base != null) return base.getSharedPreferences(name, mode);
        return prefsCache.computeIfAbsent(name, n -> {
            File prefsDir = new File(dataDir, "shared_prefs");
            prefsDir.mkdirs();
            return new FileSharedPreferences(new File(prefsDir, n + ".xml"));
        });
    }

    @Override
    public synchronized android.content.pm.PackageManager getPackageManager() {
        if (base != null) return base.getPackageManager();
        if (packageManager == null) packageManager = new com.xoeris.raven.runtime.RavenPackageManager(String.valueOf(packageName));
        return packageManager;
    }

    @Override
    public Context createConfigurationContext(android.content.res.Configuration overrideConfiguration) {
        // RAVEN has one configuration. Delegate down to the root so a wrapper never answers with itself (AppCompat's
        // ContextThemeWrapper asks this context for its Resources and would recurse forever).
        return base != null ? base.createConfigurationContext(overrideConfiguration) : this;
    }

    @Override
    public android.content.pm.ApplicationInfo getApplicationInfo() {
        if (base != null) return base.getApplicationInfo();
        android.content.pm.ApplicationInfo ai = new android.content.pm.ApplicationInfo();
        ai.packageName = String.valueOf(packageName);
        ai.enabled = true;
        ai.dataDir = dataDir != null ? dataDir.getPath() : null;
        ai.sourceDir = ai.publicSourceDir = System.getProperty("raven.apk", "");
        return ai;
    }
}
