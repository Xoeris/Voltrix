package android.database;

import android.net.Uri;
import android.os.Bundle;

public class CursorWrapper implements Cursor {
    protected final Cursor mCursor;

    public CursorWrapper(Cursor cursor) { mCursor = cursor; }

    public Cursor getWrappedCursor() { return mCursor; }

    @Override public int getCount() { return mCursor.getCount(); }
    @Override public int getPosition() { return mCursor.getPosition(); }
    @Override public boolean move(int offset) { return mCursor.move(offset); }
    @Override public boolean moveToPosition(int position) { return mCursor.moveToPosition(position); }
    @Override public boolean moveToFirst() { return mCursor.moveToFirst(); }
    @Override public boolean moveToLast() { return mCursor.moveToLast(); }
    @Override public boolean moveToNext() { return mCursor.moveToNext(); }
    @Override public boolean moveToPrevious() { return mCursor.moveToPrevious(); }
    @Override public boolean isFirst() { return mCursor.isFirst(); }
    @Override public boolean isLast() { return mCursor.isLast(); }
    @Override public boolean isBeforeFirst() { return mCursor.isBeforeFirst(); }
    @Override public boolean isAfterLast() { return mCursor.isAfterLast(); }
    @Override public int getColumnIndex(String name) { return mCursor.getColumnIndex(name); }
    @Override public int getColumnIndexOrThrow(String name) { return mCursor.getColumnIndexOrThrow(name); }
    @Override public String getColumnName(int column) { return mCursor.getColumnName(column); }
    @Override public String[] getColumnNames() { return mCursor.getColumnNames(); }
    @Override public int getColumnCount() { return mCursor.getColumnCount(); }
    @Override public byte[] getBlob(int column) { return mCursor.getBlob(column); }
    @Override public String getString(int column) { return mCursor.getString(column); }
    @Override public void copyStringToBuffer(int column, CharArrayBuffer buffer) { mCursor.copyStringToBuffer(column, buffer); }
    @Override public short getShort(int column) { return mCursor.getShort(column); }
    @Override public int getInt(int column) { return mCursor.getInt(column); }
    @Override public long getLong(int column) { return mCursor.getLong(column); }
    @Override public float getFloat(int column) { return mCursor.getFloat(column); }
    @Override public double getDouble(int column) { return mCursor.getDouble(column); }
    @Override public int getType(int column) { return mCursor.getType(column); }
    @Override public boolean isNull(int column) { return mCursor.isNull(column); }
    @Override @Deprecated public void deactivate() { mCursor.deactivate(); }
    @Override @Deprecated public boolean requery() { return mCursor.requery(); }
    @Override public void close() { mCursor.close(); }
    @Override public boolean isClosed() { return mCursor.isClosed(); }
    @Override public void registerContentObserver(ContentObserver observer) { mCursor.registerContentObserver(observer); }
    @Override public void unregisterContentObserver(ContentObserver observer) { mCursor.unregisterContentObserver(observer); }
    @Override public void registerDataSetObserver(DataSetObserver observer) { mCursor.registerDataSetObserver(observer); }
    @Override public void unregisterDataSetObserver(DataSetObserver observer) { mCursor.unregisterDataSetObserver(observer); }
    @Override public void setNotificationUri(android.content.ContentResolver resolver, Uri uri) { mCursor.setNotificationUri(resolver, uri); }
    @Override public Uri getNotificationUri() { return mCursor.getNotificationUri(); }
    @Override public boolean getWantsAllOnMoveCalls() { return mCursor.getWantsAllOnMoveCalls(); }
    @Override public void setExtras(Bundle extras) { mCursor.setExtras(extras); }
    @Override public Bundle getExtras() { return mCursor.getExtras(); }
    @Override public Bundle respond(Bundle request) { return mCursor.respond(request); }
}
