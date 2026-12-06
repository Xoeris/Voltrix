package com.xoeris.raven.runtime;

import android.content.SharedPreferences;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.util.Collections;
import java.util.HashMap;
import java.util.HashSet;
import java.util.Map;
import java.util.Properties;
import java.util.Set;

public final class FileSharedPreferences implements SharedPreferences {
    private final File file;
    private final Map<String, Object> values = new HashMap<>();

    public FileSharedPreferences(File file) {
        this.file = file;
        load();
    }

    private synchronized void load() {
        if (!file.exists()) return;
        Properties props = new Properties();
        try (FileInputStream in = new FileInputStream(file)) {
            props.loadFromXML(in);
        } catch (IOException ignored) {
            return;
        }
        for (String key : props.stringPropertyNames()) {
            String raw = props.getProperty(key);
            if (raw == null || raw.length() < 2 || raw.charAt(1) != ':') continue;
            char type = raw.charAt(0);
            String val = raw.substring(2);
            switch (type) {
                case 'S' -> values.put(key, val);
                case 'I' -> values.put(key, Integer.parseInt(val));
                case 'L' -> values.put(key, Long.parseLong(val));
                case 'F' -> values.put(key, Float.parseFloat(val));
                case 'B' -> values.put(key, Boolean.parseBoolean(val));
                default -> values.put(key, val);
            }
        }
    }

    private synchronized boolean save() {
        File parent = file.getParentFile();
        if (parent != null && !parent.exists()) {
            parent.mkdirs();
        }
        Properties props = new Properties();
        for (Map.Entry<String, Object> e : values.entrySet()) {
            Object v = e.getValue();
            if (v instanceof String s) props.setProperty(e.getKey(), "S:" + s);
            else if (v instanceof Integer i) props.setProperty(e.getKey(), "I:" + i);
            else if (v instanceof Long l) props.setProperty(e.getKey(), "L:" + l);
            else if (v instanceof Float f) props.setProperty(e.getKey(), "F:" + f);
            else if (v instanceof Boolean b) props.setProperty(e.getKey(), "B:" + b);
        }
        try (FileOutputStream out = new FileOutputStream(file)) {
            props.storeToXML(out, "RAVEN SharedPreferences", "UTF-8");
            return true;
        } catch (IOException e) {
            return false;
        }
    }

    @Override
    public synchronized Map<String, ?> getAll() {
        return Collections.unmodifiableMap(new HashMap<>(values));
    }

    @Override
    public synchronized String getString(String key, String defValue) {
        Object v = values.get(key);
        return v instanceof String s ? s : defValue;
    }

    @Override
    @SuppressWarnings("unchecked")
    public synchronized Set<String> getStringSet(String key, Set<String> defValues) {
        Object v = values.get(key);
        return v instanceof Set<?> s ? new HashSet<>((Set<String>) s) : defValues;
    }

    @Override
    public synchronized int getInt(String key, int defValue) {
        Object v = values.get(key);
        return v instanceof Integer i ? i : defValue;
    }

    @Override
    public synchronized long getLong(String key, long defValue) {
        Object v = values.get(key);
        return v instanceof Long l ? l : defValue;
    }

    @Override
    public synchronized float getFloat(String key, float defValue) {
        Object v = values.get(key);
        return v instanceof Float f ? f : defValue;
    }

    @Override
    public synchronized boolean getBoolean(String key, boolean defValue) {
        Object v = values.get(key);
        return v instanceof Boolean b ? b : defValue;
    }

    @Override
    public synchronized boolean contains(String key) {
        return values.containsKey(key);
    }

    @Override
    public Editor edit() {
        return new EditorImpl();
    }

    private final class EditorImpl implements Editor {
        private final Map<String, Object> staged = new HashMap<>();
        private final Set<String> removed = new HashSet<>();
        private boolean clearAll;

        @Override public Editor putString(String key, String value) { staged.put(key, value); return this; }
        @Override public Editor putStringSet(String key, Set<String> values) { staged.put(key, values == null ? null : new HashSet<>(values)); return this; }
        @Override public Editor putInt(String key, int value) { staged.put(key, value); return this; }
        @Override public Editor putLong(String key, long value) { staged.put(key, value); return this; }
        @Override public Editor putFloat(String key, float value) { staged.put(key, value); return this; }
        @Override public Editor putBoolean(String key, boolean value) { staged.put(key, value); return this; }
        @Override public Editor remove(String key) { removed.add(key); staged.remove(key); return this; }
        @Override public Editor clear() { clearAll = true; staged.clear(); removed.clear(); return this; }

        @Override
        public boolean commit() {
            synchronized (FileSharedPreferences.this) {
                if (clearAll) values.clear();
                for (String k : removed) values.remove(k);
                for (Map.Entry<String, Object> e : staged.entrySet()) {
                    if (e.getValue() == null) values.remove(e.getKey());
                    else values.put(e.getKey(), e.getValue());
                }
                return save();
            }
        }

        @Override
        public void apply() {
            commit();
        }
    }
}
