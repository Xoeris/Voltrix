package android.content;

import android.content.res.Resources;
import android.os.Looper;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;

public abstract class Context {
    public static final int MODE_PRIVATE = 0x0000;
    public static final int MODE_APPEND = 0x8000;

    public abstract String getPackageName();
    public abstract Context getApplicationContext();
    public abstract Looper getMainLooper();
    public abstract Resources getResources();
    public abstract File getFilesDir();
    public abstract File getCacheDir();
    public abstract File getDir(String name, int mode);
    public abstract FileOutputStream openFileOutput(String name, int mode) throws FileNotFoundException;
    public abstract FileInputStream openFileInput(String name) throws FileNotFoundException;
    public abstract boolean deleteFile(String name);
    public abstract String[] fileList();
    public abstract SharedPreferences getSharedPreferences(String name, int mode);
}
