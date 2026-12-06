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

public class ContextWrapper extends Context {
    private Context base;
    private String packageName;
    private File dataDir;
    private Resources resources;
    private final Map<String, SharedPreferences> prefsCache = new HashMap<>();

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

    public Context getBaseContext() {
        return base;
    }

    @Override
    public String getPackageName() {
        return base != null ? base.getPackageName() : packageName;
    }

    @Override
    public Context getApplicationContext() {
        return base != null ? base.getApplicationContext() : this;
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

    @Override
    public synchronized SharedPreferences getSharedPreferences(String name, int mode) {
        if (base != null) return base.getSharedPreferences(name, mode);
        return prefsCache.computeIfAbsent(name, n -> {
            File prefsDir = new File(dataDir, "shared_prefs");
            prefsDir.mkdirs();
            return new FileSharedPreferences(new File(prefsDir, n + ".xml"));
        });
    }
}
