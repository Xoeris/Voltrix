package android.database.sqlite;

import android.content.ContentValues;
import android.database.Cursor;
import android.database.DatabaseErrorHandler;
import android.os.CancellationSignal;

import com.xoeris.raven.db.Sqlite;

import java.io.File;
import java.nio.charset.StandardCharsets;
import java.util.ArrayDeque;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.locks.ReentrantLock;

/**
 * One host SQLite connection. Android keeps a pool; here a lock serialises it, and a transaction holds the lock so that
 * other threads wait for its end instead of joining it.
 */
public final class SQLiteDatabase extends SQLiteClosable {
    public static final int OPEN_READWRITE = 0;
    public static final int OPEN_READONLY = 1;
    public static final int NO_LOCALIZED_COLLATORS = 16;
    public static final int CREATE_IF_NECESSARY = 0x10000000;
    public static final int ENABLE_WRITE_AHEAD_LOGGING = 0x20000000;
    public static final int CONFLICT_NONE = 0;
    public static final int CONFLICT_ROLLBACK = 1;
    public static final int CONFLICT_ABORT = 2;
    public static final int CONFLICT_FAIL = 3;
    public static final int CONFLICT_IGNORE = 4;
    public static final int CONFLICT_REPLACE = 5;
    public static final int MAX_SQL_CACHE_SIZE = 100;
    public static final int SQLITE_MAX_LIKE_PATTERN_LENGTH = 50000;
    private static final String[] CONFLICT = {"", " OR ROLLBACK ", " OR ABORT ", " OR FAIL ", " OR IGNORE ", " OR REPLACE "};

    public interface CursorFactory {
        Cursor newCursor(SQLiteDatabase db, SQLiteCursorDriver masterQuery, String editTable, SQLiteQuery query);
    }

    static final class Result {
        String[] columns = new String[0];
        long changes;
        long lastRowId;
    }

    private static final class Transaction {
        final SQLiteTransactionListener listener;
        boolean successful;
        boolean childFailed;

        Transaction(SQLiteTransactionListener listener) { this.listener = listener; }
    }

    private final ReentrantLock lock = new ReentrantLock();
    private final ArrayDeque<Transaction> transactions = new ArrayDeque<>();
    private final String path;
    private final boolean readOnly;
    private final CursorFactory factory;
    private long handle;
    private boolean writeAheadLogging;

    private SQLiteDatabase(String path, CursorFactory factory, int flags) {
        this.path = path;
        this.factory = factory;
        this.readOnly = (flags & OPEN_READONLY) != 0;
        int[] rc = new int[1];
        handle = Sqlite.open(path.getBytes(StandardCharsets.UTF_8), readOnly, (flags & CREATE_IF_NECESSARY) != 0, rc);
        if (handle == 0) throw new SQLiteCantOpenDatabaseException("unable to open database " + path + " (code " + rc[0] + ")");
        if ((flags & ENABLE_WRITE_AHEAD_LOGGING) != 0) enableWriteAheadLogging();
    }

    public static SQLiteDatabase openDatabase(String path, CursorFactory factory, int flags) {
        return new SQLiteDatabase(path, factory, flags);
    }

    public static SQLiteDatabase openDatabase(String path, CursorFactory factory, int flags, DatabaseErrorHandler errorHandler) {
        return new SQLiteDatabase(path, factory, flags);
    }

    public static SQLiteDatabase openOrCreateDatabase(File file, CursorFactory factory) {
        return openOrCreateDatabase(file.getPath(), factory);
    }

    public static SQLiteDatabase openOrCreateDatabase(String path, CursorFactory factory) {
        return openDatabase(path, factory, CREATE_IF_NECESSARY);
    }

    public static SQLiteDatabase openOrCreateDatabase(String path, CursorFactory factory, DatabaseErrorHandler errorHandler) {
        return openOrCreateDatabase(path, factory);
    }

    public static SQLiteDatabase create(CursorFactory factory) {
        return openDatabase(":memory:", factory, CREATE_IF_NECESSARY);
    }

    public static boolean deleteDatabase(File file) {
        if (file == null) throw new IllegalArgumentException("file must not be null");
        boolean deleted = file.delete();
        for (String suffix : new String[] {"-journal", "-shm", "-wal"}) deleted |= new File(file.getPath() + suffix).delete();
        return deleted;
    }

    public static int releaseMemory() { return 0; }

    @Override
    protected void onAllReferencesReleased() {
        lock.lock();
        try {
            if (handle != 0) Sqlite.close(handle);
            handle = 0;
        } finally {
            lock.unlock();
        }
    }

    // ---- statement execution ----

    private SQLiteException error(int code, String sql) {
        String message = Sqlite.errorMessage(handle) + " (code " + code + "): " + sql;
        return (code & 0xff) == Sqlite.CONSTRAINT ? new SQLiteConstraintException(message) : new SQLiteException(message);
    }

    private void requireOpen() {
        if (handle == 0) throw new IllegalStateException("attempt to re-open an already-closed object: " + path);
    }

    /** Runs one statement to completion, collecting its rows when {@code rows} is not null. */
    Result run(String sql, Object[] arguments, List<Object[]> rows) {
        lock.lock();
        try {
            requireOpen();
            Result result = new Result();
            int[] rc = new int[1];
            long statement = Sqlite.prepare(handle, sql, rc);
            if (rc[0] != Sqlite.OK) throw error(rc[0], sql);
            if (statement == 0) return result;
            try {
                bind(statement, arguments, sql);
                int count = Sqlite.columnCount(statement);
                result.columns = new String[count];
                for (int i = 0; i < count; i++) result.columns[i] = Sqlite.columnName(statement, i);
                int step;
                while ((step = Sqlite.step(statement)) == Sqlite.ROW) {
                    if (rows != null) rows.add(row(statement, count));
                }
                if (step != Sqlite.DONE) throw error(step, sql);
                result.changes = Sqlite.changes(handle);
                result.lastRowId = Sqlite.lastInsertRowId(handle);
                return result;
            } finally {
                Sqlite.finalizeStatement(statement);
            }
        } finally {
            lock.unlock();
        }
    }

    private void bind(long statement, Object[] arguments, String sql) {
        if (arguments == null) return;
        for (int i = 0; i < arguments.length; i++) {
            Object value = arguments[i];
            int index = i + 1;
            int code;
            if (value == null) code = Sqlite.bindNull(statement, index);
            else if (value instanceof byte[]) code = Sqlite.bindBlob(statement, index, (byte[]) value);
            else if (value instanceof Float || value instanceof Double) code = Sqlite.bindDouble(statement, index, ((Number) value).doubleValue());
            else if (value instanceof Number) code = Sqlite.bindLong(statement, index, ((Number) value).longValue());
            else if (value instanceof Boolean) code = Sqlite.bindLong(statement, index, (Boolean) value ? 1 : 0);
            else code = Sqlite.bindText(statement, index, value.toString());
            if (code != Sqlite.OK) throw error(code, sql);
        }
    }

    private static Object[] row(long statement, int count) {
        Object[] values = new Object[count];
        for (int i = 0; i < count; i++) {
            switch (Sqlite.columnType(statement, i)) {
                case Sqlite.INTEGER: values[i] = Sqlite.columnLong(statement, i); break;
                case Sqlite.FLOAT: values[i] = Sqlite.columnDouble(statement, i); break;
                case Sqlite.TEXT: values[i] = Sqlite.columnText(statement, i); break;
                case Sqlite.BLOB: values[i] = Sqlite.columnBlob(statement, i); break;
                default: values[i] = null;
            }
        }
        return values;
    }

    private long queryLong(String sql) {
        List<Object[]> rows = new ArrayList<>();
        run(sql, null, rows);
        return rows.isEmpty() || !(rows.get(0)[0] instanceof Number) ? 0 : ((Number) rows.get(0)[0]).longValue();
    }

    public void execSQL(String sql) {
        run(sql, null, null);
    }

    public void execSQL(String sql, Object[] bindArgs) {
        if (bindArgs == null) throw new IllegalArgumentException("Empty bindArgs");
        run(sql, bindArgs, null);
    }

    public SQLiteStatement compileStatement(String sql) {
        lock.lock();
        try {
            requireOpen();
            // Compile once now so that a bad statement fails here, as on Android.
            int[] rc = new int[1];
            long statement = Sqlite.prepare(handle, sql, rc);
            if (rc[0] != Sqlite.OK) throw error(rc[0], sql);
            if (statement != 0) Sqlite.finalizeStatement(statement);
        } finally {
            lock.unlock();
        }
        return new SQLiteStatement(this, sql, null);
    }

    // ---- transactions ----

    public void beginTransaction() { begin(null, "EXCLUSIVE"); }
    public void beginTransactionNonExclusive() { begin(null, "IMMEDIATE"); }
    public void beginTransactionWithListener(SQLiteTransactionListener listener) { begin(listener, "EXCLUSIVE"); }
    public void beginTransactionWithListenerNonExclusive(SQLiteTransactionListener listener) { begin(listener, "IMMEDIATE"); }

    private void begin(SQLiteTransactionListener listener, String mode) {
        lock.lock();
        boolean started = false;
        try {
            requireOpen();
            if (transactions.isEmpty()) run("BEGIN " + mode, null, null);
            transactions.push(new Transaction(listener));
            started = true;
            if (listener != null) listener.onBegin();
        } catch (RuntimeException e) {
            if (started) endTransaction();
            throw e;
        } finally {
            if (!started) lock.unlock();
        }
    }

    public void setTransactionSuccessful() {
        Transaction current = transactions.peek();
        if (!lock.isHeldByCurrentThread() || current == null) throw new IllegalStateException("Cannot perform this operation because there is no current transaction.");
        if (current.successful) throw new IllegalStateException("The transaction has already been marked successful");
        current.successful = true;
    }

    public void endTransaction() {
        if (!lock.isHeldByCurrentThread() || transactions.isEmpty()) throw new IllegalStateException("Cannot perform this operation because there is no current transaction.");
        try {
            Transaction current = transactions.pop();
            boolean commit = current.successful && !current.childFailed;
            RuntimeException failure = null;
            if (current.listener != null) {
                try {
                    if (commit) current.listener.onCommit();
                    else current.listener.onRollback();
                } catch (RuntimeException e) {
                    commit = false;
                    failure = e;
                }
            }
            if (!transactions.isEmpty()) {
                if (!commit) transactions.peek().childFailed = true;
            } else if (commit) {
                try {
                    run("COMMIT", null, null);
                } catch (RuntimeException e) {
                    run("ROLLBACK", null, null);
                    throw e;
                }
            } else {
                run("ROLLBACK", null, null);
            }
            if (failure != null) throw failure;
        } finally {
            lock.unlock();
        }
    }

    public boolean inTransaction() { return lock.isHeldByCurrentThread() && !transactions.isEmpty(); }
    public boolean isDbLockedByCurrentThread() { return lock.isHeldByCurrentThread(); }
    public boolean isDbLockedByOtherThreads() { return false; }
    public boolean yieldIfContended() { return false; }
    public boolean yieldIfContendedSafely() { return false; }
    public boolean yieldIfContendedSafely(long sleepAfterYieldDelay) { return false; }

    // ---- queries ----

    public Cursor rawQuery(String sql, String[] selectionArgs) {
        return rawQueryWithFactory(null, sql, selectionArgs, null, null);
    }

    public Cursor rawQuery(String sql, String[] selectionArgs, CancellationSignal cancellationSignal) {
        return rawQueryWithFactory(null, sql, selectionArgs, null, cancellationSignal);
    }

    public Cursor rawQueryWithFactory(CursorFactory cursorFactory, String sql, String[] selectionArgs, String editTable) {
        return rawQueryWithFactory(cursorFactory, sql, selectionArgs, editTable, null);
    }

    public Cursor rawQueryWithFactory(CursorFactory cursorFactory, String sql, String[] selectionArgs, String editTable, CancellationSignal cancellationSignal) {
        requireOpen();
        SQLiteQuery query = new SQLiteQuery(this, sql);
        query.bindAllArgsAsStrings(selectionArgs);
        CursorFactory chosen = cursorFactory != null ? cursorFactory : factory;
        return chosen != null ? chosen.newCursor(this, null, editTable, query) : new SQLiteCursor(null, editTable, query);
    }

    public Cursor query(String table, String[] columns, String selection, String[] selectionArgs, String groupBy, String having, String orderBy) {
        return queryWithFactory(null, false, table, columns, selection, selectionArgs, groupBy, having, orderBy, null);
    }

    public Cursor query(String table, String[] columns, String selection, String[] selectionArgs, String groupBy, String having, String orderBy, String limit) {
        return queryWithFactory(null, false, table, columns, selection, selectionArgs, groupBy, having, orderBy, limit);
    }

    public Cursor query(boolean distinct, String table, String[] columns, String selection, String[] selectionArgs, String groupBy, String having, String orderBy, String limit) {
        return queryWithFactory(null, distinct, table, columns, selection, selectionArgs, groupBy, having, orderBy, limit);
    }

    public Cursor query(boolean distinct, String table, String[] columns, String selection, String[] selectionArgs, String groupBy, String having, String orderBy, String limit, CancellationSignal cancellationSignal) {
        return queryWithFactory(null, distinct, table, columns, selection, selectionArgs, groupBy, having, orderBy, limit);
    }

    public Cursor queryWithFactory(CursorFactory cursorFactory, boolean distinct, String table, String[] columns, String selection, String[] selectionArgs, String groupBy, String having, String orderBy, String limit) {
        StringBuilder sql = new StringBuilder("SELECT ");
        if (distinct) sql.append("DISTINCT ");
        sql.append(columns == null || columns.length == 0 ? "*" : String.join(", ", columns));
        sql.append(" FROM ").append(table);
        clause(sql, " WHERE ", selection);
        clause(sql, " GROUP BY ", groupBy);
        clause(sql, " HAVING ", having);
        clause(sql, " ORDER BY ", orderBy);
        clause(sql, " LIMIT ", limit);
        return rawQueryWithFactory(cursorFactory, sql.toString(), selectionArgs, findEditTable(table), null);
    }

    private static void clause(StringBuilder sql, String keyword, String value) {
        if (value != null && !value.isEmpty()) sql.append(keyword).append(value);
    }

    public static String findEditTable(String tables) {
        if (tables == null || tables.isEmpty()) throw new IllegalStateException("Invalid tables");
        int end = 0;
        while (end < tables.length() && tables.charAt(end) != ' ' && tables.charAt(end) != ',') end++;
        return tables.substring(0, end);
    }

    // ---- writes ----

    public long insert(String table, String nullColumnHack, ContentValues values) {
        try {
            return insertWithOnConflict(table, nullColumnHack, values, CONFLICT_NONE);
        } catch (android.database.SQLException e) {
            android.util.Log.e("SQLiteDatabase", "Error inserting " + values + ": " + e.getMessage());
            return -1;
        }
    }

    public long insertOrThrow(String table, String nullColumnHack, ContentValues values) {
        return insertWithOnConflict(table, nullColumnHack, values, CONFLICT_NONE);
    }

    public long replace(String table, String nullColumnHack, ContentValues initialValues) {
        try {
            return insertWithOnConflict(table, nullColumnHack, initialValues, CONFLICT_REPLACE);
        } catch (android.database.SQLException e) {
            android.util.Log.e("SQLiteDatabase", "Error inserting " + initialValues + ": " + e.getMessage());
            return -1;
        }
    }

    public long replaceOrThrow(String table, String nullColumnHack, ContentValues initialValues) {
        return insertWithOnConflict(table, nullColumnHack, initialValues, CONFLICT_REPLACE);
    }

    public long insertWithOnConflict(String table, String nullColumnHack, ContentValues initialValues, int conflictAlgorithm) {
        StringBuilder names = new StringBuilder();
        StringBuilder marks = new StringBuilder();
        List<Object> arguments = new ArrayList<>();
        if (initialValues != null) {
            for (String key : initialValues.keySet()) {
                names.append(arguments.isEmpty() ? "" : ",").append(key);
                marks.append(arguments.isEmpty() ? "?" : ",?");
                arguments.add(initialValues.get(key));
            }
        }
        if (arguments.isEmpty()) {
            names.append(nullColumnHack);
            marks.append("NULL");
        }
        Result result = run("INSERT" + CONFLICT[conflictAlgorithm] + " INTO " + table + "(" + names + ") VALUES (" + marks + ")", arguments.toArray(), null);
        return result.changes > 0 ? result.lastRowId : -1;
    }

    public int update(String table, ContentValues values, String whereClause, String[] whereArgs) {
        return updateWithOnConflict(table, values, whereClause, whereArgs, CONFLICT_NONE);
    }

    public int updateWithOnConflict(String table, ContentValues values, String whereClause, String[] whereArgs, int conflictAlgorithm) {
        if (values == null || values.size() == 0) throw new IllegalArgumentException("Empty values");
        StringBuilder sql = new StringBuilder("UPDATE ").append(CONFLICT[conflictAlgorithm]).append(table).append(" SET ");
        List<Object> arguments = new ArrayList<>();
        for (String key : values.keySet()) {
            sql.append(arguments.isEmpty() ? "" : ",").append(key).append("=?");
            arguments.add(values.get(key));
        }
        clause(sql, " WHERE ", whereClause);
        if (whereArgs != null) java.util.Collections.addAll(arguments, (Object[]) whereArgs);
        return (int) run(sql.toString(), arguments.toArray(), null).changes;
    }

    public int delete(String table, String whereClause, String[] whereArgs) {
        StringBuilder sql = new StringBuilder("DELETE FROM ").append(table);
        clause(sql, " WHERE ", whereClause);
        return (int) run(sql.toString(), whereArgs, null).changes;
    }

    // ---- settings ----

    public int getVersion() { return (int) queryLong("PRAGMA user_version"); }
    public void setVersion(int version) { execSQL("PRAGMA user_version = " + version); }
    public boolean needUpgrade(int newVersion) { return newVersion > getVersion(); }
    public long getPageSize() { return queryLong("PRAGMA page_size"); }
    public void setPageSize(long numBytes) { execSQL("PRAGMA page_size = " + numBytes); }
    public long getMaximumSize() { return queryLong("PRAGMA max_page_count") * getPageSize(); }

    public long setMaximumSize(long numBytes) {
        long page = getPageSize();
        long pages = numBytes / page + (numBytes % page != 0 ? 1 : 0);
        return queryLong("PRAGMA max_page_count = " + pages) * page;
    }

    public boolean isOpen() { return handle != 0; }
    public boolean isReadOnly() { return readOnly; }
    public String getPath() { return path; }
    public void setLocale(Locale locale) {}
    public void setMaxSqlCacheSize(int cacheSize) {}

    public void setForeignKeyConstraintsEnabled(boolean enable) {
        execSQL("PRAGMA foreign_keys = " + (enable ? "ON" : "OFF"));
    }

    public boolean enableWriteAheadLogging() {
        if (readOnly || ":memory:".equals(path) || inTransaction()) return false;
        List<Object[]> rows = new ArrayList<>();
        run("PRAGMA journal_mode = WAL", null, rows);
        writeAheadLogging = !rows.isEmpty() && "wal".equalsIgnoreCase(String.valueOf(rows.get(0)[0]));
        return writeAheadLogging;
    }

    public void disableWriteAheadLogging() {
        if (!writeAheadLogging) return;
        run("PRAGMA journal_mode = TRUNCATE", null, new ArrayList<>());
        writeAheadLogging = false;
    }

    public boolean isWriteAheadLoggingEnabled() { return writeAheadLogging; }

    public List<android.util.Pair<String, String>> getAttachedDbs() { return null; }

    public boolean isDatabaseIntegrityOk() {
        List<Object[]> rows = new ArrayList<>();
        run("PRAGMA quick_check", null, rows);
        return !rows.isEmpty() && "ok".equalsIgnoreCase(String.valueOf(rows.get(0)[0]));
    }

    @Override
    public String toString() { return "SQLiteDatabase: " + path; }
}
