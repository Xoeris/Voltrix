package android.content;

import android.os.Parcel;
import android.os.Parcelable;
import java.util.HashMap;
import java.util.Map;
import java.util.Set;

/** Column name to value map used by database and content provider writes. */
public final class ContentValues implements Parcelable {
    private final HashMap<String, Object> values;

    public ContentValues() { values = new HashMap<>(); }
    public ContentValues(int size) { values = new HashMap<>(); }
    public ContentValues(ContentValues from) { values = new HashMap<>(from.values); }

    public void put(String key, String value) { values.put(key, value); }
    public void put(String key, Byte value) { values.put(key, value); }
    public void put(String key, Short value) { values.put(key, value); }
    public void put(String key, Integer value) { values.put(key, value); }
    public void put(String key, Long value) { values.put(key, value); }
    public void put(String key, Float value) { values.put(key, value); }
    public void put(String key, Double value) { values.put(key, value); }
    public void put(String key, Boolean value) { values.put(key, value); }
    public void put(String key, byte[] value) { values.put(key, value); }
    public void putNull(String key) { values.put(key, null); }
    public void putAll(ContentValues other) { values.putAll(other.values); }

    public Object get(String key) { return values.get(key); }
    public int size() { return values.size(); }
    public boolean isEmpty() { return values.isEmpty(); }
    public void remove(String key) { values.remove(key); }
    public void clear() { values.clear(); }
    public boolean containsKey(String key) { return values.containsKey(key); }
    public Set<String> keySet() { return values.keySet(); }
    public Set<Map.Entry<String, Object>> valueSet() { return values.entrySet(); }

    public String getAsString(String key) {
        Object value = values.get(key);
        return value == null ? null : value.toString();
    }

    private Number number(String key) {
        Object value = values.get(key);
        if (value == null || value instanceof Number) return (Number) value;
        try {
            return Double.valueOf(value.toString());
        } catch (NumberFormatException e) {
            return null;
        }
    }

    public Long getAsLong(String key) { Number n = number(key); return n == null ? null : n.longValue(); }
    public Integer getAsInteger(String key) { Number n = number(key); return n == null ? null : n.intValue(); }
    public Short getAsShort(String key) { Number n = number(key); return n == null ? null : n.shortValue(); }
    public Byte getAsByte(String key) { Number n = number(key); return n == null ? null : n.byteValue(); }
    public Double getAsDouble(String key) { Number n = number(key); return n == null ? null : n.doubleValue(); }
    public Float getAsFloat(String key) { Number n = number(key); return n == null ? null : n.floatValue(); }

    public Boolean getAsBoolean(String key) {
        Object value = values.get(key);
        if (value == null || value instanceof Boolean) return (Boolean) value;
        if (value instanceof Number) return ((Number) value).intValue() != 0;
        return Boolean.valueOf(value.toString());
    }

    public byte[] getAsByteArray(String key) {
        Object value = values.get(key);
        return value instanceof byte[] ? (byte[]) value : null;
    }

    @Override public int describeContents() { return 0; }
    @Override public void writeToParcel(Parcel dest, int flags) {}

    @Override public boolean equals(Object other) { return other instanceof ContentValues && values.equals(((ContentValues) other).values); }
    @Override public int hashCode() { return values.hashCode(); }

    @Override
    public String toString() {
        StringBuilder out = new StringBuilder();
        for (Map.Entry<String, Object> entry : values.entrySet()) {
            if (out.length() > 0) out.append(' ');
            out.append(entry.getKey()).append('=').append(entry.getValue());
        }
        return out.toString();
    }
}
