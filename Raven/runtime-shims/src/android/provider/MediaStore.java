package android.provider;

import android.net.Uri;

public final class MediaStore {
    public static final String AUTHORITY = "media";

    private static Uri uri(String path) { return Uri.parse("content://" + AUTHORITY + "/" + path); }

    public static Uri getMediaUri(android.content.Context context, Uri documentUri) { return null; }

    public static final class Audio {
        public static final class Media {
            public static final Uri EXTERNAL_CONTENT_URI = uri("external/audio/media");
            public static final Uri INTERNAL_CONTENT_URI = uri("internal/audio/media");
            public static Uri getContentUri(String volumeName) { return uri(volumeName + "/audio/media"); }
            public static Uri getContentUri(String volumeName, long id) { return uri(volumeName + "/audio/media/" + id); }
        }

        public static final class Albums {
            public static final Uri EXTERNAL_CONTENT_URI = uri("external/audio/albums");
            public static final Uri INTERNAL_CONTENT_URI = uri("internal/audio/albums");
            public static Uri getContentUri(String volumeName) { return uri(volumeName + "/audio/albums"); }
        }
    }
}
