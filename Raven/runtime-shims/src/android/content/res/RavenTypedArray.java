package android.content.res;

import com.xoeris.raven.res.ArscTable;
import com.xoeris.raven.res.StyleResolver;
import java.util.List;

/** TypedArray backed by resolved arsc values. Same package as the SDK class because its constructor is package-private. */
public final class RavenTypedArray extends TypedArray {
    /** Source of attributes written directly on a view (XML attribute set), by attribute resource id. */
    public interface AttrSource {
        ArscTable.Value get(int attrId);
        int styleResId();            // the view's style="@style/..." id, or 0
    }

    private final int[] types, datas, refIds;
    private final String[] strs;
    private final int length;
    private final int[] indices;

    private RavenTypedArray(int n) {
        length = n; types = new int[n]; datas = new int[n]; refIds = new int[n]; strs = new String[n]; indices = new int[n];
    }

    private int count;

    public static TypedArray empty() { return new RavenTypedArray(0); }

    /** Resolution order matches the platform: XML attribute, view style, defStyleAttr from theme, defStyleRes, then the theme itself. */
    public static TypedArray obtain(StyleResolver r, List<Integer> theme, AttrSource set, int[] attrs, int defStyleAttr, int defStyleRes) {
        int n = attrs == null ? 0 : attrs.length;
        RavenTypedArray ta = new RavenTypedArray(n);
        int viewStyle = set != null ? set.styleResId() : 0;
        int defStyle = 0;
        if (defStyleAttr != 0) {
            ArscTable.Value dv = r.resolve(r.inTheme(theme, defStyleAttr), theme, null);
            if (dv != null && dv.type == ArscTable.TYPE_REFERENCE) defStyle = dv.data;
        }
        for (int i = 0; i < n; i++) {
            int attr = attrs[i];
            ArscTable.Value v = set != null ? set.get(attr) : null;
            if (v == null && viewStyle != 0) v = r.inStyle(viewStyle, attr);
            if (v == null && defStyle != 0) v = r.inStyle(defStyle, attr);
            if (v == null && defStyleRes != 0) v = r.inStyle(defStyleRes, attr);
            if (v == null) v = r.inTheme(theme, attr);
            if (v == null) continue;
            int[] ref = { 0 };
            if (v.type == ArscTable.TYPE_REFERENCE) ref[0] = v.data;
            ArscTable.Value rv = r.resolve(v, theme, ref);
            if (rv == null) continue;
            ta.types[i] = rv.type; ta.datas[i] = rv.data; ta.strs[i] = rv.str; ta.refIds[i] = ref[0];
            ta.indices[ta.count++] = i;
        }
        return ta;
    }

    private boolean ok(int i) { return i >= 0 && i < length; }
    private boolean set(int i) { return ok(i) && types[i] != 0; }

    @Override public int length() { return length; }
    @Override public int getIndexCount() { return count; }
    @Override public int getIndex(int at) { return indices[at]; }
    @Override public boolean hasValue(int i) { return set(i); }
    @Override public boolean hasValueOrEmpty(int i) { return set(i); }
    @Override public int getType(int i) { return ok(i) ? types[i] : 0; }
    @Override public boolean getBoolean(int i, boolean def) { return set(i) ? datas[i] != 0 : def; }
    @Override public int getInt(int i, int def) { return set(i) ? datas[i] : def; }
    @Override public int getInteger(int i, int def) { return set(i) ? datas[i] : def; }
    @Override public float getFloat(int i, float def) {
        if (!set(i)) return def;
        return types[i] == ArscTable.TYPE_FLOAT ? Float.intBitsToFloat(datas[i]) : datas[i];
    }
    @Override public int getColor(int i, int def) { return set(i) ? datas[i] : def; }
    @Override public int getResourceId(int i, int def) { return ok(i) && refIds[i] != 0 ? refIds[i] : def; }
    @Override public String getString(int i) { return set(i) && types[i] == ArscTable.TYPE_STRING ? strs[i] : null; }
    @Override public String getNonResourceString(int i) { return getString(i); }
    @Override public CharSequence getText(int i) { return getString(i); }
    @Override public CharSequence[] getTextArray(int i) { return null; }
    @Override public float getDimension(int i, float def) { return set(i) ? Resources.decodeDimensionPx(datas[i]) : def; }
    @Override public int getDimensionPixelSize(int i, int def) { return set(i) ? Math.round(Resources.decodeDimensionPx(datas[i])) : def; }
    @Override public int getDimensionPixelOffset(int i, int def) { return set(i) ? (int) Resources.decodeDimensionPx(datas[i]) : def; }
    @Override public int getLayoutDimension(int i, int def) { return set(i) ? (types[i] >= ArscTable.TYPE_INT_DEC && types[i] <= ArscTable.TYPE_INT_HEX ? datas[i] : Math.round(Resources.decodeDimensionPx(datas[i]))) : def; }
    @Override public int getLayoutDimension(int i, String name) { return getLayoutDimension(i, 0); }
    @Override public float getFraction(int i, int base, int pbase, float def) { return def; }
    @Override public void recycle() {}
    @Override public void close() {}
}
