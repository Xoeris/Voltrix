package android.database.sqlite;

import java.util.ArrayList;
import java.util.List;

/** Runs its query on first use and keeps all rows in memory. */
public class SQLiteCursor extends android.database.AbstractCursor {
    private final SQLiteQuery query;
    private String[] columns;
    private List<Object[]> rows;

    public SQLiteCursor(SQLiteCursorDriver driver, String editTable, SQLiteQuery query) {
        this.query = query;
    }

    /** @deprecated kept for callers built against old SDKs. */
    @Deprecated
    public SQLiteCursor(SQLiteDatabase database, SQLiteCursorDriver driver, String editTable, SQLiteQuery query) {
        this.query = query;
    }

    private synchronized void load() {
        if (rows != null) return;
        List<Object[]> loaded = new ArrayList<>();
        columns = query.database.run(query.sql, query.arguments(), loaded).columns;
        rows = loaded;
    }

    public SQLiteDatabase getDatabase() { return query.database; }

    @Override
    public int getCount() {
        load();
        return rows.size();
    }

    @Override
    public String[] getColumnNames() {
        load();
        return columns;
    }

    @Override
    protected Object value(int column) {
        load();
        checkPosition();
        return rows.get(mPos)[column];
    }

    @Override
    public boolean requery() {
        if (isClosed()) return false;
        synchronized (this) {
            rows = null;
        }
        mPos = -1;
        return super.requery();
    }
}
