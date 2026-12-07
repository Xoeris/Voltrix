package android.content;

import android.database.ContentObserver;
import android.database.Cursor;
import android.net.Uri;
import android.os.Bundle;
import android.os.CancellationSignal;

import com.xoeris.raven.media.AudioIndex;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileNotFoundException;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.List;

/** Serves file URIs and the audio media store. There are no other content providers: their queries give null. */
public class ContentResolver {
    public static final String SCHEME_CONTENT = "content";
    public static final String SCHEME_FILE = "file";
    public static final String SCHEME_ANDROID_RESOURCE = "android.resource";

    public ContentResolver() {}
    public ContentResolver(Context context) {}

    public final Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder) {
        if (uri == null || !"media".equals(uri.getAuthority())) return null;
        List<String> path = uri.getPathSegments();
        if (path.size() < 3 || !"audio".equals(path.get(1)) || !"media".equals(path.get(2))) return null;
        Long id = path.size() > 3 ? Long.valueOf(path.get(3)) : null;
        return AudioIndex.query(projection, selection, selectionArgs, sortOrder, id);
    }

    public final Cursor query(Uri uri, String[] projection, String selection, String[] selectionArgs, String sortOrder, CancellationSignal signal) {
        return query(uri, projection, selection, selectionArgs, sortOrder);
    }

    public final Cursor query(Uri uri, String[] projection, Bundle queryArgs, CancellationSignal signal) {
        return query(uri, projection, null, null, null);
    }

    private static File file(Uri uri) throws FileNotFoundException {
        if (uri != null && SCHEME_FILE.equals(uri.getScheme())) return new File(uri.getPath());
        throw new FileNotFoundException("No content provider for " + uri);
    }

    public final InputStream openInputStream(Uri uri) throws FileNotFoundException { return new FileInputStream(file(uri)); }
    public final OutputStream openOutputStream(Uri uri) throws FileNotFoundException { return new FileOutputStream(file(uri)); }

    public final OutputStream openOutputStream(Uri uri, String mode) throws FileNotFoundException {
        return new FileOutputStream(file(uri), mode != null && mode.contains("a"));
    }

    public final void registerContentObserver(Uri uri, boolean notifyForDescendants, ContentObserver observer) {}
    public final void unregisterContentObserver(ContentObserver observer) {}
    public void notifyChange(Uri uri, ContentObserver observer) {}
    public void notifyChange(Uri uri, ContentObserver observer, boolean syncToNetwork) {}
    public void notifyChange(Uri uri, ContentObserver observer, int flags) {}
    public final String getType(Uri url) { return null; }
    public final Uri insert(Uri url, ContentValues values) { return null; }
    public final int update(Uri uri, ContentValues values, String where, String[] selectionArgs) { return 0; }
    public final int delete(Uri url, String where, String[] selectionArgs) { return 0; }
    public final int bulkInsert(Uri url, ContentValues[] values) { return 0; }
    public final Bundle call(Uri uri, String method, String arg, Bundle extras) { return null; }
    public void takePersistableUriPermission(Uri uri, int modeFlags) {}
    public void releasePersistableUriPermission(Uri uri, int modeFlags) {}
    public List<UriPermission> getPersistedUriPermissions() { return new ArrayList<>(); }
}
