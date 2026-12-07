package android.database.sqlite;

public final class SQLiteStatement extends SQLiteProgram {
    SQLiteStatement(SQLiteDatabase database, String sql, Object[] arguments) {
        super(database, sql, arguments);
    }

    public void execute() {
        database.run(sql, arguments(), null);
    }

    public int executeUpdateDelete() {
        return (int) database.run(sql, arguments(), null).changes;
    }

    /** The new row's id, or -1 when no row was inserted. */
    public long executeInsert() {
        SQLiteDatabase.Result result = database.run(sql, arguments(), null);
        return result.changes > 0 ? result.lastRowId : -1;
    }

    public long simpleQueryForLong() {
        Object value = firstValue();
        if (value instanceof Number) return ((Number) value).longValue();
        try {
            return value == null ? 0 : Long.parseLong(value.toString().trim());
        } catch (NumberFormatException e) {
            return 0;
        }
    }

    public String simpleQueryForString() {
        Object value = firstValue();
        return value == null ? null : value.toString();
    }

    private Object firstValue() {
        java.util.List<Object[]> rows = new java.util.ArrayList<>();
        database.run(sql, arguments(), rows);
        if (rows.isEmpty() || rows.get(0).length == 0) throw new SQLiteDoneException();
        return rows.get(0)[0];
    }
}
