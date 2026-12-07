package android.database;

import java.util.ArrayList;
import java.util.List;

/** A cursor over rows held in memory. */
public class MatrixCursor extends AbstractCursor {
    private final String[] columns;
    private final List<Object[]> rows = new ArrayList<>();

    public MatrixCursor(String[] columnNames) { this(columnNames, 16); }
    public MatrixCursor(String[] columnNames, int initialCapacity) { columns = columnNames.clone(); }

    public void addRow(Object[] values) {
        if (values.length != columns.length) throw new IllegalArgumentException("columnNames.length = " + columns.length + ", columnValues.length = " + values.length);
        rows.add(values.clone());
    }

    public void addRow(Iterable<?> values) {
        List<Object> row = new ArrayList<>();
        for (Object value : values) row.add(value);
        addRow(row.toArray());
    }

    public RowBuilder newRow() {
        Object[] row = new Object[columns.length];
        rows.add(row);
        return new RowBuilder(row);
    }

    @Override public int getCount() { return rows.size(); }
    @Override public String[] getColumnNames() { return columns; }

    @Override
    protected Object value(int column) {
        checkPosition();
        return rows.get(mPos)[column];
    }

    public class RowBuilder {
        private final Object[] row;
        private int next;

        RowBuilder(Object[] row) { this.row = row; }

        public RowBuilder add(Object value) {
            row[next++] = value;
            return this;
        }

        public RowBuilder add(String columnName, Object value) {
            for (int i = 0; i < columns.length; i++) if (columns[i].equals(columnName)) row[i] = value;
            return this;
        }
    }
}
