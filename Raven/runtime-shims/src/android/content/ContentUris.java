package android.content;

import android.net.Uri;

public class ContentUris {
    public static Uri withAppendedId(Uri contentUri, long id) { return contentUri.buildUpon().appendEncodedPath(Long.toString(id)).build(); }
    public static Uri.Builder appendId(Uri.Builder builder, long id) { return builder.appendEncodedPath(Long.toString(id)); }

    public static long parseId(Uri contentUri) {
        String last = contentUri.getLastPathSegment();
        return last == null ? -1 : Long.parseLong(last);
    }
}
