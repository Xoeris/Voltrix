package android.database.sqlite;

import java.util.Arrays;

/** A statement text with its bound arguments (index 1 is the first). It is compiled each time it runs. */
public abstract class SQLiteProgram extends SQLiteClosable {
    final SQLiteDatabase database;
    final String sql;
    private Object[] arguments = new Object[0];

    SQLiteProgram(SQLiteDatabase database, String sql, Object[] initial) {
        this.database = database;
        this.sql = sql;
        if (initial != null) arguments = initial.clone();
    }

    private void bind(int index, Object value) {
        if (index < 1) throw new IllegalArgumentException("Cannot bind argument at index " + index);
        if (index > arguments.length) arguments = Arrays.copyOf(arguments, index);
        arguments[index - 1] = value;
    }

    final Object[] arguments() { return arguments; }

    public void bindNull(int index) { bind(index, null); }
    public void bindLong(int index, long value) { bind(index, value); }
    public void bindDouble(int index, double value) { bind(index, value); }

    public void bindString(int index, String value) {
        if (value == null) throw new IllegalArgumentException("the bind value at index " + index + " is null");
        bind(index, value);
    }

    public void bindBlob(int index, byte[] value) {
        if (value == null) throw new IllegalArgumentException("the bind value at index " + index + " is null");
        bind(index, value);
    }

    public void clearBindings() { arguments = new Object[0]; }

    public void bindAllArgsAsStrings(String[] values) {
        if (values == null) return;
        for (int i = values.length; i != 0; i--) bindString(i, values[i - 1]);
    }

    @Override
    protected void onAllReferencesReleased() { clearBindings(); }

    @Override
    public String toString() { return getClass().getSimpleName() + ": " + sql; }
}
