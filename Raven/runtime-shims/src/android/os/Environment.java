package android.os;

import java.io.File;

/** External storage is the folder named by "raven.external": private to the app unless the user points it elsewhere. */
public class Environment {
    public static String DIRECTORY_MUSIC = "Music";
    public static String DIRECTORY_PODCASTS = "Podcasts";
    public static String DIRECTORY_RINGTONES = "Ringtones";
    public static String DIRECTORY_ALARMS = "Alarms";
    public static String DIRECTORY_NOTIFICATIONS = "Notifications";
    public static String DIRECTORY_PICTURES = "Pictures";
    public static String DIRECTORY_MOVIES = "Movies";
    public static String DIRECTORY_DOWNLOADS = "Download";
    public static String DIRECTORY_DCIM = "DCIM";
    public static String DIRECTORY_DOCUMENTS = "Documents";
    public static String DIRECTORY_SCREENSHOTS = "Screenshots";
    public static String DIRECTORY_AUDIOBOOKS = "Audiobooks";
    public static String DIRECTORY_RECORDINGS = "Recordings";

    public static final String MEDIA_MOUNTED = "mounted";
    public static final String MEDIA_MOUNTED_READ_ONLY = "mounted_ro";
    public static final String MEDIA_REMOVED = "removed";
    public static final String MEDIA_UNKNOWN = "unknown";

    public static File getExternalStorageDirectory() {
        File dir = new File(System.getProperty("raven.external", System.getProperty("java.io.tmpdir") + "/raven-storage"));
        dir.mkdirs();
        return dir;
    }

    public static File getExternalStoragePublicDirectory(String type) {
        return new File(getExternalStorageDirectory(), type);
    }

    public static String getExternalStorageState() { return MEDIA_MOUNTED; }
    public static String getExternalStorageState(File path) { return MEDIA_MOUNTED; }
    public static File getStorageDirectory() { return getExternalStorageDirectory(); }
    public static File getDataDirectory() { return new File(getExternalStorageDirectory(), ".data"); }
    public static File getDownloadCacheDirectory() { return new File(getExternalStorageDirectory(), ".cache"); }
    public static File getRootDirectory() { return new File(getExternalStorageDirectory(), ".system"); }
    public static boolean isExternalStorageRemovable() { return false; }
    public static boolean isExternalStorageRemovable(File path) { return false; }
    public static boolean isExternalStorageEmulated() { return true; }
    public static boolean isExternalStorageEmulated(File path) { return true; }
    public static boolean isExternalStorageManager() { return true; }
    public static boolean isExternalStorageLegacy() { return true; }
}
