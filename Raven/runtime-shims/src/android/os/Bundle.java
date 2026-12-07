package android.os;

import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.Set;

public final class Bundle extends com.xoeris.raven.gen.BundleBase {
    private final Map<String, Object> map = new LinkedHashMap<>();

    public Bundle() {}
    public Bundle(int capacity) {}
    public Bundle(ClassLoader loader) {}

    public Bundle(Bundle other) {
        if (other != null) {
            map.putAll(other.map);
        }
    }

    public boolean isEmpty() { return map.isEmpty(); }
    public int size() { return map.size(); }
    public void clear() { map.clear(); }
    public boolean containsKey(String key) { return map.containsKey(key); }
    public void remove(String key) { map.remove(key); }
    public Set<String> keySet() { return Collections.unmodifiableSet(map.keySet()); }

    public void putString(String key, String value) { map.put(key, value); }
    public String getString(String key) { return getString(key, null); }
    public String getString(String key, String defaultValue) {
        Object v = map.get(key);
        return v instanceof String s ? s : defaultValue;
    }

    public void putInt(String key, int value) { map.put(key, value); }
    public int getInt(String key) { return getInt(key, 0); }
    public int getInt(String key, int defaultValue) {
        Object v = map.get(key);
        return v instanceof Integer i ? i : defaultValue;
    }

    public void putLong(String key, long value) { map.put(key, value); }
    public long getLong(String key) { return getLong(key, 0L); }
    public long getLong(String key, long defaultValue) {
        Object v = map.get(key);
        return v instanceof Long l ? l : defaultValue;
    }

    public void putBoolean(String key, boolean value) { map.put(key, value); }
    public boolean getBoolean(String key) { return getBoolean(key, false); }
    public boolean getBoolean(String key, boolean defaultValue) {
        Object v = map.get(key);
        return v instanceof Boolean b ? b : defaultValue;
    }
}
