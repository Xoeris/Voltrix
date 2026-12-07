package com.xoeris.raven.db;

/** Native calls into the host's SQLite (native-compat/ravensqlite.c). */
public final class Sqlite {
    public static final int OK = 0;
    public static final int CONSTRAINT = 19;
    public static final int ROW = 100;
    public static final int DONE = 101;

    public static final int INTEGER = 1;
    public static final int FLOAT = 2;
    public static final int TEXT = 3;
    public static final int BLOB = 4;
    public static final int NULL = 5;

    static {
        String dir = System.getProperty("raven.native.compat");
        if (dir == null) throw new UnsatisfiedLinkError("raven.native.compat is not set; build Raven/native-compat");
        System.load(new java.io.File(dir, "libravensqlite.so").getAbsolutePath());
    }

    private Sqlite() {}

    public static native long open(byte[] utf8Path, boolean readOnly, boolean create, int[] rc);
    public static native void close(long db);
    public static native String errorMessage(long db);
    public static native int errorCode(long db);
    public static native long prepare(long db, String sql, int[] rc);
    public static native void finalizeStatement(long statement);
    public static native int bindNull(long statement, int index);
    public static native int bindLong(long statement, int index, long value);
    public static native int bindDouble(long statement, int index, double value);
    public static native int bindText(long statement, int index, String value);
    public static native int bindBlob(long statement, int index, byte[] value);
    public static native int step(long statement);
    public static native int columnCount(long statement);
    public static native String columnName(long statement, int column);
    public static native int columnType(long statement, int column);
    public static native long columnLong(long statement, int column);
    public static native double columnDouble(long statement, int column);
    public static native String columnText(long statement, int column);
    public static native byte[] columnBlob(long statement, int column);
    public static native int changes(long db);
    public static native long lastInsertRowId(long db);
}
