package android.content;

import android.net.Uri;
import android.os.Bundle;
import java.io.Serializable;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.Map;
import java.util.Set;

/** Data-carrying Intent: action, data, type, component, categories, flags and extras. */
public class Intent extends com.xoeris.raven.gen.IntentBase {
    private String action, type, pkg;
    private Uri data;
    private ComponentName component;
    private int flags;
    private final Set<String> categories = new LinkedHashSet<>();
    private final Map<String, Object> extras = new LinkedHashMap<>();

    public Intent() { }
    public Intent(Intent o) { action = o.action; type = o.type; pkg = o.pkg; data = o.data; component = o.component; flags = o.flags; categories.addAll(o.categories); extras.putAll(o.extras); }
    public Intent(String action) { this.action = action; }
    public Intent(String action, Uri uri) { this.action = action; this.data = uri; }
    public Intent(Context ctx, Class<?> cls) { component = new ComponentName(ctx, cls); }
    public Intent(String action, Uri uri, Context ctx, Class<?> cls) { this.action = action; this.data = uri; component = new ComponentName(ctx, cls); }

    public String getAction() { return action; }
    public Intent setAction(String a) { action = a; return this; }
    public Uri getData() { return data; }
    public String getDataString() { return data == null ? null : data.toString(); }
    public Intent setData(Uri d) { data = d; type = null; return this; }
    public Intent setDataAndType(Uri d, String t) { data = d; type = t; return this; }
    public String getType() { return type; }
    public Intent setType(String t) { type = t; data = null; return this; }
    public String getPackage() { return pkg; }
    public Intent setPackage(String p) { pkg = p; return this; }
    public ComponentName getComponent() { return component; }
    public Intent setComponent(ComponentName c) { component = c; return this; }
    public Intent setClass(Context ctx, Class<?> cls) { component = new ComponentName(ctx, cls); return this; }
    public Intent setClassName(Context ctx, String cls) { component = new ComponentName(ctx.getPackageName(), cls); return this; }
    public Intent setClassName(String p, String cls) { component = new ComponentName(p, cls); return this; }
    public int getFlags() { return flags; }
    public Intent setFlags(int f) { flags = f; return this; }
    public Intent addFlags(int f) { flags |= f; return this; }
    public void removeFlags(int f) { flags &= ~f; }
    public Intent addCategory(String c) { categories.add(c); return this; }
    public void removeCategory(String c) { categories.remove(c); }
    public boolean hasCategory(String c) { return categories.contains(c); }
    public Set<String> getCategories() { return categories.isEmpty() ? null : categories; }

    private Intent put(String k, Object v) { extras.put(k, v); return this; }
    public Intent putExtra(String k, String v) { return put(k, v); }
    public Intent putExtra(String k, int v) { return put(k, v); }
    public Intent putExtra(String k, long v) { return put(k, v); }
    public Intent putExtra(String k, boolean v) { return put(k, v); }
    public Intent putExtra(String k, float v) { return put(k, v); }
    public Intent putExtra(String k, double v) { return put(k, v); }
    public Intent putExtra(String k, short v) { return put(k, v); }
    public Intent putExtra(String k, byte v) { return put(k, v); }
    public Intent putExtra(String k, char v) { return put(k, v); }
    public Intent putExtra(String k, CharSequence v) { return put(k, v); }
    public Intent putExtra(String k, String[] v) { return put(k, v); }
    public Intent putExtra(String k, int[] v) { return put(k, v); }
    public Intent putExtra(String k, long[] v) { return put(k, v); }
    public Intent putExtra(String k, byte[] v) { return put(k, v); }
    public Intent putExtra(String k, Serializable v) { return put(k, v); }
    public Intent putExtra(String k, android.os.Parcelable v) { return put(k, v); }
    public Intent putExtra(String k, Bundle v) { return put(k, v); }
    public Intent putExtras(Intent o) { extras.putAll(o.extras); return this; }
    public Intent putExtras(Bundle b) { if (b != null) for (String k : b.keySet()) extras.put(k, b.get(k)); return this; }
    public Bundle getExtras() {
        if (extras.isEmpty()) return null;
        Bundle b = new Bundle();
        for (Map.Entry<String, Object> e : extras.entrySet()) {
            Object v = e.getValue();
            if (v instanceof String s) b.putString(e.getKey(), s);
            else if (v instanceof Integer i) b.putInt(e.getKey(), i);
            else if (v instanceof Long l) b.putLong(e.getKey(), l);
            else if (v instanceof Boolean z) b.putBoolean(e.getKey(), z);
        }
        return b;
    }
    public boolean hasExtra(String k) { return extras.containsKey(k); }
    public void removeExtra(String k) { extras.remove(k); }
    public Object getExtra(String k) { return extras.get(k); }

    public String getStringExtra(String k) { return extras.get(k) instanceof String s ? s : null; }
    public CharSequence getCharSequenceExtra(String k) { return extras.get(k) instanceof CharSequence s ? s : null; }
    public int getIntExtra(String k, int d) { return extras.get(k) instanceof Number n ? n.intValue() : d; }
    public long getLongExtra(String k, long d) { return extras.get(k) instanceof Number n ? n.longValue() : d; }
    public float getFloatExtra(String k, float d) { return extras.get(k) instanceof Number n ? n.floatValue() : d; }
    public double getDoubleExtra(String k, double d) { return extras.get(k) instanceof Number n ? n.doubleValue() : d; }
    public boolean getBooleanExtra(String k, boolean d) { return extras.get(k) instanceof Boolean z ? z : d; }
    public String[] getStringArrayExtra(String k) { return extras.get(k) instanceof String[] a ? a : null; }
    public int[] getIntArrayExtra(String k) { return extras.get(k) instanceof int[] a ? a : null; }
    public byte[] getByteArrayExtra(String k) { return extras.get(k) instanceof byte[] a ? a : null; }
    public Serializable getSerializableExtra(String k) { return extras.get(k) instanceof Serializable s ? s : null; }
    public Bundle getBundleExtra(String k) { return extras.get(k) instanceof Bundle b ? b : null; }
}
