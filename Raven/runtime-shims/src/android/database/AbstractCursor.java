package android.database;

import android.net.Uri;
import android.os.Bundle;
import java.util.ArrayList;
import java.util.List;

/** Cursor positioning and value conversion. A subclass either overrides {@link #value} or the typed getters. */
public abstract class AbstractCursor implements Cursor {
    protected int mPos = -1;
    private boolean closed;
    private final List<ContentObserver> contentObservers = new ArrayList<>();
    private final List<DataSetObserver> dataSetObservers = new ArrayList<>();
    private Uri notificationUri;
    private Bundle extras;

    public abstract int getCount();
    public abstract String[] getColumnNames();

    /** The raw value at the current row: null, Long/Integer, Double/Float, String or byte[]. */
    protected Object value(int column) {
        throw new UnsupportedOperationException(getClass().getName() + " has no column values");
    }

    protected void checkPosition() {
        if (mPos < 0 || mPos >= getCount()) throw new CursorIndexOutOfBoundsException("Index " + mPos + " requested, with a size of " + getCount());
    }

    public boolean onMove(int oldPosition, int newPosition) { return true; }

    @Override public int getColumnCount() { return getColumnNames().length; }
    @Override public String getColumnName(int column) { return getColumnNames()[column]; }

    @Override
    public int getColumnIndex(String name) {
        String[] names = getColumnNames();
        for (int i = 0; i < names.length; i++) if (names[i].equals(name)) return i;
        for (int i = 0; i < names.length; i++) if (names[i].equalsIgnoreCase(name)) return i;
        return -1;
    }

    @Override
    public int getColumnIndexOrThrow(String name) {
        int index = getColumnIndex(name);
        if (index < 0) throw new IllegalArgumentException("column '" + name + "' does not exist. Available columns: " + java.util.Arrays.toString(getColumnNames()));
        return index;
    }

    @Override public int getPosition() { return mPos; }

    @Override
    public boolean moveToPosition(int position) {
        int count = getCount();
        if (position >= count) { mPos = count; return false; }
        if (position < 0) { mPos = -1; return false; }
        if (position == mPos) return true;
        boolean moved = onMove(mPos, position);
        mPos = moved ? position : -1;
        return moved;
    }

    @Override public boolean move(int offset) { return moveToPosition(mPos + offset); }
    @Override public boolean moveToFirst() { return moveToPosition(0); }
    @Override public boolean moveToLast() { return moveToPosition(getCount() - 1); }
    @Override public boolean moveToNext() { return moveToPosition(mPos + 1); }
    @Override public boolean moveToPrevious() { return moveToPosition(mPos - 1); }
    @Override public boolean isFirst() { return mPos == 0 && getCount() != 0; }
    @Override public boolean isLast() { int count = getCount(); return mPos == count - 1 && count != 0; }
    @Override public boolean isBeforeFirst() { return getCount() == 0 || mPos == -1; }
    @Override public boolean isAfterLast() { return getCount() == 0 || mPos == getCount(); }

    @Override
    public String getString(int column) {
        Object v = value(column);
        return v == null ? null : v.toString();
    }

    @Override
    public long getLong(int column) {
        Object v = value(column);
        if (v instanceof Number) return ((Number) v).longValue();
        if (v == null || v instanceof byte[]) return 0;
        try {
            return Long.parseLong(v.toString().trim());
        } catch (NumberFormatException e) {
            return (long) parse(v);
        }
    }

    @Override
    public double getDouble(int column) {
        Object v = value(column);
        if (v instanceof Number) return ((Number) v).doubleValue();
        return v == null || v instanceof byte[] ? 0 : parse(v);
    }

    private static double parse(Object v) {
        try {
            return Double.parseDouble(v.toString().trim());
        } catch (NumberFormatException e) {
            return 0;
        }
    }

    @Override public int getInt(int column) { return (int) getLong(column); }
    @Override public short getShort(int column) { return (short) getLong(column); }
    @Override public float getFloat(int column) { return (float) getDouble(column); }

    @Override
    public byte[] getBlob(int column) {
        Object v = value(column);
        if (v == null || v instanceof byte[]) return (byte[]) v;
        return v.toString().getBytes(java.nio.charset.StandardCharsets.UTF_8);
    }

    @Override
    public int getType(int column) {
        Object v = value(column);
        if (v == null) return FIELD_TYPE_NULL;
        if (v instanceof byte[]) return FIELD_TYPE_BLOB;
        if (v instanceof Float || v instanceof Double) return FIELD_TYPE_FLOAT;
        return v instanceof Number ? FIELD_TYPE_INTEGER : FIELD_TYPE_STRING;
    }

    @Override public boolean isNull(int column) { return value(column) == null; }

    @Override
    public void copyStringToBuffer(int column, CharArrayBuffer buffer) {
        String text = getString(column);
        if (text == null) { buffer.sizeCopied = 0; return; }
        if (buffer.data == null || buffer.data.length < text.length()) buffer.data = new char[text.length()];
        text.getChars(0, text.length(), buffer.data, 0);
        buffer.sizeCopied = text.length();
    }

    @Override @Deprecated public void deactivate() {}
    @Override @Deprecated public boolean requery() { return true; }

    @Override
    public void close() {
        closed = true;
        contentObservers.clear();
        dataSetObservers.clear();
    }

    @Override public boolean isClosed() { return closed; }
    @Override public void registerContentObserver(ContentObserver observer) { contentObservers.add(observer); }
    @Override public void unregisterContentObserver(ContentObserver observer) { contentObservers.remove(observer); }
    @Override public void registerDataSetObserver(DataSetObserver observer) { dataSetObservers.add(observer); }
    @Override public void unregisterDataSetObserver(DataSetObserver observer) { dataSetObservers.remove(observer); }
    @Override public void setNotificationUri(android.content.ContentResolver resolver, Uri uri) { notificationUri = uri; }
    @Override public Uri getNotificationUri() { return notificationUri; }
    @Override public boolean getWantsAllOnMoveCalls() { return false; }
    @Override public void setExtras(Bundle value) { extras = value; }
    @Override public Bundle getExtras() { return extras != null ? extras : new Bundle(); }
    @Override public Bundle respond(Bundle request) { return new Bundle(); }
}
