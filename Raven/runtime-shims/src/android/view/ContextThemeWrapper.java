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
    @Override public void setTheme(int resid) { themeResId = resid; }
    public int getThemeResId() { return themeResId; }
}
