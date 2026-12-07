package com.xoeris.raven.media;

import android.database.Cursor;
import android.database.MatrixCursor;
import android.database.sqlite.SQLiteDatabase;
import android.os.Environment;

import java.io.File;

/**
 * RAVEN's media store for audio: the audio files under external storage, put into an in-memory table so that the app's
 * own selection and sort order run as SQL. Tags are not read: the title is the file name and the album the folder.
 */
public final class AudioIndex {
    private static final String[][] TYPES = {{"mp3", "audio/mpeg"}, {"flac", "audio/flac"}, {"m4a", "audio/mp4"}, {"aac", "audio/aac"},
            {"ogg", "audio/ogg"}, {"opus", "audio/opus"}, {"wav", "audio/x-wav"}};

    private AudioIndex() {}

    public static Cursor query(String[] projection, String selection, String[] selectionArgs, String sortOrder, Long id) {
        SQLiteDatabase db = SQLiteDatabase.create(null);
        try {
            db.execSQL("CREATE TABLE audio(_id INTEGER PRIMARY KEY, _data TEXT, _display_name TEXT, title TEXT, artist TEXT, artist_id INTEGER, "
                    + "album TEXT, album_id INTEGER, duration INTEGER, date_added INTEGER, date_modified INTEGER, _size INTEGER, mime_type TEXT, "
                    + "track INTEGER, year INTEGER, composer TEXT, relative_path TEXT, is_music INTEGER, is_podcast INTEGER, is_audiobook INTEGER, "
                    + "is_ringtone INTEGER, is_alarm INTEGER, is_notification INTEGER)");
            db.beginTransaction();
            try {
                scan(db, Environment.getExternalStorageDirectory(), 0);
                db.setTransactionSuccessful();
            } finally {
                db.endTransaction();
            }
            String where = selection;
            if (id != null) where = "_id = " + id + (selection == null ? "" : " AND (" + selection + ")");
            Cursor rows = db.query("audio", projection, where, selectionArgs, null, null, sortOrder);
            // Copy out: the table goes away with this method.
            MatrixCursor copy = new MatrixCursor(rows.getColumnNames());
            while (rows.moveToNext()) {
                Object[] values = new Object[rows.getColumnCount()];
                for (int i = 0; i < values.length; i++) {
                    int type = rows.getType(i);
                    values[i] = type == Cursor.FIELD_TYPE_NULL ? null : type == Cursor.FIELD_TYPE_INTEGER ? (Object) rows.getLong(i) : rows.getString(i);
                }
                copy.addRow(values);
            }
            rows.close();
            return copy;
        } finally {
            db.close();
        }
    }

    private static void scan(SQLiteDatabase db, File dir, int depth) {
        File[] files = dir.listFiles();
        if (files == null || depth > 12) return;
        for (File file : files) {
            String name = file.getName();
            if (name.startsWith(".")) continue;
            if (file.isDirectory()) {
                scan(db, file, depth + 1);
                continue;
            }
            int dot = name.lastIndexOf('.');
            String type = null;
            for (String[] known : TYPES) if (dot > 0 && name.substring(dot + 1).equalsIgnoreCase(known[0])) type = known[1];
            if (type == null) continue;
            String path = file.getAbsolutePath();
            String album = dir.getName();
            long modified = file.lastModified() / 1000;
            db.execSQL("INSERT OR IGNORE INTO audio VALUES(?,?,?,?,'<unknown>',0,?,?,0,?,?,?,?,0,0,NULL,?,1,0,0,0,0,0)",
                    new Object[] {(long) (path.hashCode() & 0x7fffffff), path, name, name.substring(0, dot), album,
                            (long) (dir.getAbsolutePath().hashCode() & 0x7fffffff), modified, modified, file.length(), type, album + "/"});
        }
    }
}
