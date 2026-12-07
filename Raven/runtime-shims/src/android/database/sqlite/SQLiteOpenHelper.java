package android.database.sqlite;

import android.content.Context;
import android.database.DatabaseErrorHandler;

/** Opens a database on first use and brings its schema to the wanted version through the subclass's callbacks. */
public abstract class SQLiteOpenHelper implements AutoCloseable {
    private final Context context;
    private final String name;
    private final SQLiteDatabase.CursorFactory factory;
    private final int version;
    private SQLiteDatabase database;
    private boolean writeAheadLogging;
    private boolean initializing;

    public SQLiteOpenHelper(Context context, String name, SQLiteDatabase.CursorFactory factory, int version) {
        this(context, name, factory, version, (DatabaseErrorHandler) null);
    }

    public SQLiteOpenHelper(Context context, String name, SQLiteDatabase.CursorFactory factory, int version, DatabaseErrorHandler errorHandler) {
        if (version < 1) throw new IllegalArgumentException("Version must be >= 1, was " + version);
        this.context = context;
        this.name = name;
        this.factory = factory;
        this.version = version;
    }

    public String getDatabaseName() { return name; }

    public synchronized void setWriteAheadLoggingEnabled(boolean enabled) {
        if (writeAheadLogging == enabled) return;
        if (database != null && database.isOpen()) {
            if (enabled) database.enableWriteAheadLogging();
            else database.disableWriteAheadLogging();
        }
        writeAheadLogging = enabled;
    }

    public SQLiteDatabase getWritableDatabase() { return open(); }
    public SQLiteDatabase getReadableDatabase() { return open(); }

    private synchronized SQLiteDatabase open() {
        if (database != null && database.isOpen()) return database;
        if (initializing) throw new IllegalStateException("getDatabase called recursively");
        initializing = true;
        SQLiteDatabase db = null;
        try {
            if (name == null) {
                db = SQLiteDatabase.create(factory);
            } else {
                java.io.File file = context.getDatabasePath(name);
                java.io.File parent = file.getParentFile();
                if (parent != null) parent.mkdirs();
                db = SQLiteDatabase.openDatabase(file.getPath(), factory, SQLiteDatabase.CREATE_IF_NECESSARY);
            }
            if (writeAheadLogging) db.enableWriteAheadLogging();
            onConfigure(db);
            int current = db.getVersion();
            if (current != version) {
                db.beginTransaction();
                try {
                    if (current == 0) onCreate(db);
                    else if (current > version) onDowngrade(db, current, version);
                    else onUpgrade(db, current, version);
                    db.setVersion(version);
                    db.setTransactionSuccessful();
                } finally {
                    db.endTransaction();
                }
            }
            onOpen(db);
            database = db;
            return db;
        } finally {
            initializing = false;
            if (db != null && db != database) db.close();
        }
    }

    @Override
    public synchronized void close() {
        if (initializing) throw new IllegalStateException("Closed during initialization");
        if (database != null && database.isOpen()) database.close();
        database = null;
    }

    public void onConfigure(SQLiteDatabase db) {}
    public abstract void onCreate(SQLiteDatabase db);
    public abstract void onUpgrade(SQLiteDatabase db, int oldVersion, int newVersion);

    public void onDowngrade(SQLiteDatabase db, int oldVersion, int newVersion) {
        throw new SQLiteException("Can't downgrade database from version " + oldVersion + " to " + newVersion);
    }

    public void onOpen(SQLiteDatabase db) {}
    public void setLookasideConfig(int slotSize, int slotCount) {}
    public void setIdleConnectionTimeout(long idleConnectionTimeoutMs) {}
}
