package android.content;

import com.xoeris.raven.gen.ContextLenient;

/** Framework Context. Unimplemented methods come from the generated lenient base (default values). */
public abstract class Context extends ContextLenient {
    public static final int MODE_PRIVATE = 0x0000;
    public static final int MODE_WORLD_READABLE = 0x0001;
    public static final int MODE_WORLD_WRITEABLE = 0x0002;
    public static final int MODE_APPEND = 0x8000;
    public static final int MODE_MULTI_PROCESS = 0x0004;
    public static final int MODE_ENABLE_WRITE_AHEAD_LOGGING = 0x0008;
    public static final int BIND_AUTO_CREATE = 0x0001;
    public static final int CONTEXT_INCLUDE_CODE = 0x0001;
    public static final int CONTEXT_IGNORE_SECURITY = 0x0002;
    public static final int CONTEXT_RESTRICTED = 0x0004;

    @Override public android.content.res.TypedArray obtainStyledAttributes(int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, null, attrs, 0, 0); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(int resid, int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, null, attrs, 0, resid); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(android.util.AttributeSet set, int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, set, attrs, 0, 0); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(android.util.AttributeSet set, int[] attrs, int defStyleAttr, int defStyleRes) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, set, attrs, defStyleAttr, defStyleRes); }

    @Override public android.content.res.AssetManager getAssets() { return getResources().getAssets(); }
    @Override public android.graphics.drawable.Drawable getDrawable(int id) { return getResources().getDrawable(id); }
    public int getColor(int id) { return getResources().getColor(id); }
    public android.content.res.ColorStateList getColorStateList(int id) { return android.content.res.ColorStateList.valueOf(getColor(id)); }
}
