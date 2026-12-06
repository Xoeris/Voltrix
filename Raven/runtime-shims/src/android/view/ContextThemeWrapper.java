package android.view;

import android.content.Context;
import android.content.res.Resources;
import com.xoeris.raven.gen.ContextThemeWrapperBase;

/** A ContextWrapper that carries a theme resource id. Resources come from the base context. */
public class ContextThemeWrapper extends ContextThemeWrapperBase {
    private int themeResId;

    public ContextThemeWrapper() {}

    public ContextThemeWrapper(Context base, int themeResId) {
        attachBaseContext(base);
        this.themeResId = themeResId;
    }

    @Override public Resources getResources() { return getBaseContext() != null ? getBaseContext().getResources() : super.getResources(); }
    @Override public void setTheme(int resid) { themeResId = resid; com.xoeris.raven.res.ThemeBridge.reset(this); }
    public int getThemeResId() { return themeResId; }

    // The base class forwards to the base context; styled attributes must come from THIS context's theme.
    @Override public android.content.res.TypedArray obtainStyledAttributes(int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, null, attrs, 0, 0); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(int resid, int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, null, attrs, 0, resid); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(android.util.AttributeSet set, int[] attrs) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, set, attrs, 0, 0); }
    @Override public android.content.res.TypedArray obtainStyledAttributes(android.util.AttributeSet set, int[] attrs, int defStyleAttr, int defStyleRes) { return (android.content.res.TypedArray) com.xoeris.raven.res.ThemeBridge.obtain(this, set, attrs, defStyleAttr, defStyleRes); }
}
