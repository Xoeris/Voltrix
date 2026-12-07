package android.content.res;

import com.xoeris.raven.runtime.ApkResourceStore;

public class Resources extends com.xoeris.raven.gen.ResourcesBase {
    private final ApkResourceStore store;

    /** Mirrors the SDK constructor so the generated base can call it; RAVEN resources always come from an ApkResourceStore. */
    public Resources(android.content.res.AssetManager assets, android.util.DisplayMetrics metrics, Configuration config) {
        super();
        this.store = null;
    }

    public Resources(ApkResourceStore store) {
        super();
        this.store = store;
    }

    public ApkResourceStore getStore() {
        return store;
    }

    public String getString(int id) {
        String s = store != null ? store.getString(id) : null;
        return s != null ? s : ("@0x" + Integer.toHexString(id));
    }

    public int getColor(int id) {
        Integer v = store != null ? store.getIntValue(id) : null;
        return v != null ? v : 0xFF000000;
    }

    public float getDimension(int id) {
        Integer raw = store != null ? store.getIntValue(id) : null;
        if (raw == null) return 0f;
        return decodeDimensionPx(raw);
    }

    public static float decodeDimensionPx(int data) {
        int mantissa = (data & 0xFFFFFF00) >> 8;
        int radix = (data >> 4) & 0x03;
        float[] mult = { 1f, 1f / 128f, 1f / 32768f, 1f / 8388608f };
        float val = mantissa * mult[radix];
        int unit = data & 0x0F;
        // Baseline 1.0 density (160 dpi): 1dp == 1px, 1sp == 1px
        return switch (unit) {
            case 0, 1, 2 -> val;
            case 3 -> val * (160f / 72f);
            case 4 -> val * 160f;
            case 5 -> val * (160f / 25.4f);
            default -> val;
        };
    }

    @Override
    public void getValue(int id, android.util.TypedValue outValue, boolean resolveRefs) {
        com.xoeris.raven.res.ArscTable t = store != null ? store.table() : null;
        com.xoeris.raven.res.ArscTable.Entry e = t != null ? t.get(id) : null;
        if (e == null || e.complex || e.value == null) System.err.println("Resources.getValue: id 0x" + Integer.toHexString(id) + (t == null ? " (no arsc)" : e == null ? " not in table" : " complex=" + e.complex));
        if (e == null || e.complex || e.value == null) throw com.xoeris.raven.res.ThemeBridge.notFound("Resource ID #0x" + Integer.toHexString(id));
        com.xoeris.raven.res.ArscTable.Value v = e.value;
        int ref = id;
        if (resolveRefs) {
            int[] r = { id };
            com.xoeris.raven.res.ArscTable.Value rv = store.resolver().resolve(v, new java.util.ArrayList<>(), r);
            if (rv != null) { v = rv; ref = r[0] != 0 ? r[0] : id; }
        }
        outValue.type = v.type;
        outValue.data = v.data;
        outValue.string = v.str;
        outValue.resourceId = ref;
        outValue.assetCookie = 0;
        outValue.changingConfigurations = 0;
    }

    private AssetManager assetManager;

    @Override
    public AssetManager getAssets() {
        if (assetManager == null) assetManager = new AssetManager(store);
        return assetManager;
    }

    private String resourceName(int id) {
        com.xoeris.raven.res.ArscTable t = store != null ? store.table() : null;
        String n = t == null ? null : t.nameOf(id);      // "type/key"
        if (n == null) {
            com.xoeris.raven.res.ArscTable.Entry e = t == null ? null : t.get(id);
            if (e != null) n = e.typeName + "/" + e.key;
        }
        if (n == null) throw com.xoeris.raven.res.ThemeBridge.notFound("Unable to find resource ID #0x" + Integer.toHexString(id));
        return n;
    }

    @Override public String getResourceTypeName(int id) { String n = resourceName(id); return n.substring(0, n.indexOf('/')); }
    @Override public String getResourceEntryName(int id) { String n = resourceName(id); return n.substring(n.indexOf('/') + 1); }
    @Override public String getResourcePackageName(int id) { return (id >>> 24) == 0x01 ? "android" : store.packageName(); }
    @Override public String getResourceName(int id) { return getResourcePackageName(id) + ":" + resourceName(id); }

    @Override
    public int getIdentifier(String name, String defType, String defPackage) {
        if (name == null || store == null || store.table() == null || "android".equals(defPackage)) return 0;
        int colon = name.indexOf(':');
        if (colon >= 0) name = name.substring(colon + 1);
        int slash = name.indexOf('/');
        if (slash >= 0) { defType = name.substring(0, slash); name = name.substring(slash + 1); }
        return defType == null ? 0 : store.table().idOf(defType, name);
    }

    /** Path of the file a resource points at (xml, layout, drawable, raw...). */
    private String filePath(int id) {
        com.xoeris.raven.res.ArscTable t = store != null ? store.table() : null;
        com.xoeris.raven.res.ArscTable.Entry e = t != null ? t.get(id) : null;
        if (e == null || e.complex || e.value == null || e.value.type != com.xoeris.raven.res.ArscTable.TYPE_STRING)
            throw com.xoeris.raven.res.ThemeBridge.notFound("File resource ID #0x" + Integer.toHexString(id));
        return e.value.str;
    }

    @Override
    public XmlResourceParser getXml(int id) {
        byte[] bytes = store.readFile(filePath(id));
        if (bytes == null) throw com.xoeris.raven.res.ThemeBridge.notFound("XML resource ID #0x" + Integer.toHexString(id));
        return new RavenXmlParser(bytes);
    }

    @Override public XmlResourceParser getLayout(int id) { return getXml(id); }
    @Override public XmlResourceParser getAnimation(int id) { return getXml(id); }

    @Override
    public java.io.InputStream openRawResource(int id) {
        byte[] bytes = store.readFile(filePath(id));
        if (bytes == null) throw com.xoeris.raven.res.ThemeBridge.notFound("Raw resource ID #0x" + Integer.toHexString(id));
        return new java.io.ByteArrayInputStream(bytes);
    }

    /** Attributes of an XML element with no theme (view style and the element's own attributes only). */
    @Override
    public TypedArray obtainAttributes(android.util.AttributeSet set, int[] attrs) {
        if (store == null || store.resolver() == null) return RavenTypedArray.empty();
        return RavenTypedArray.obtain(store.resolver(), new java.util.ArrayList<>(),
                set instanceof com.xoeris.raven.res.AttrSource src ? src : null, attrs, 0, 0);
    }

    /**
     * Drawable for a resource id. Real drawing is not implemented yet: XML drawables become the matching framework
     * Drawable class (so type checks like AppCompat's vector setup pass), colours become ColorDrawable, images BitmapDrawable.
     */
    @Override
    public android.graphics.drawable.Drawable getDrawable(int id) {
        com.xoeris.raven.res.ArscTable t = store != null ? store.table() : null;
        com.xoeris.raven.res.ArscTable.Entry e = t != null ? t.get(id) : null;
        if (e == null || e.complex || e.value == null) throw com.xoeris.raven.res.ThemeBridge.notFound("Drawable resource ID #0x" + Integer.toHexString(id));
        com.xoeris.raven.res.ArscTable.Value v = e.value;
        if (v.type != com.xoeris.raven.res.ArscTable.TYPE_STRING) return new android.graphics.drawable.ColorDrawable(v.data);
        if (!v.str.endsWith(".xml")) return new android.graphics.drawable.BitmapDrawable();
        RavenXmlParser p = (RavenXmlParser) getXml(id);
        try {
            int ev;
            while ((ev = p.next()) != org.xmlpull.v1.XmlPullParser.START_TAG && ev != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) { }
        } catch (RuntimeException ex) { /* fall through with whatever the parser is on */ }
        String tag = p.getName();
        if (tag == null) return new android.graphics.drawable.ColorDrawable(0);
        switch (tag) {
            case "vector": return new android.graphics.drawable.VectorDrawable();
            case "selector": return new android.graphics.drawable.StateListDrawable();
            case "layer-list": return new android.graphics.drawable.LayerDrawable(new android.graphics.drawable.Drawable[0]);
            case "shape": return new android.graphics.drawable.GradientDrawable();
            case "ripple": return new android.graphics.drawable.RippleDrawable(null, null, null);
            case "inset": return new android.graphics.drawable.InsetDrawable((android.graphics.drawable.Drawable) null, 0);
            case "animated-vector": return new android.graphics.drawable.AnimatedVectorDrawable();
            case "bitmap": case "nine-patch": return new android.graphics.drawable.BitmapDrawable();
            default: return new android.graphics.drawable.ColorDrawable(0);
        }
    }

    private Configuration configuration;
    private android.util.DisplayMetrics displayMetrics;

    @Override
    public synchronized Configuration getConfiguration() {
        if (configuration == null) {
            Configuration c = new Configuration();
            c.setLocale(java.util.Locale.getDefault());
            c.uiMode = Configuration.UI_MODE_TYPE_NORMAL | Configuration.UI_MODE_NIGHT_NO;
            c.orientation = Configuration.ORIENTATION_PORTRAIT;
            c.screenWidthDp = 412;
            c.screenHeightDp = 720;
            c.smallestScreenWidthDp = 412;
            c.densityDpi = 160;
            c.fontScale = 1f;
            c.screenLayout = Configuration.SCREENLAYOUT_SIZE_NORMAL | Configuration.SCREENLAYOUT_LONG_NO;
            c.touchscreen = Configuration.TOUCHSCREEN_FINGER;
            c.keyboard = Configuration.KEYBOARD_NOKEYS;
            c.navigation = Configuration.NAVIGATION_NONAV;
            c.mcc = 0;
            c.mnc = 0;
            configuration = c;
        }
        return configuration;
    }

    @Override
    public synchronized android.util.DisplayMetrics getDisplayMetrics() {
        if (displayMetrics == null) {
            android.util.DisplayMetrics m = new android.util.DisplayMetrics();
            m.density = 1f;
            m.scaledDensity = 1f;
            m.densityDpi = 160;
            m.xdpi = 160f;
            m.ydpi = 160f;
            m.widthPixels = 412;
            m.heightPixels = 720;
            displayMetrics = m;
        }
        return displayMetrics;
    }
}
