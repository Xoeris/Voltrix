package android.content.res;

import android.util.AttributeSet;
import android.util.TypedValue;
import com.xoeris.raven.res.ArscTable;
import com.xoeris.raven.res.StyleResolver;
import com.xoeris.raven.res.ThemeBridge;
import com.xoeris.raven.res.ThemeState;

/** Targets of the redirected Resources.Theme methods; the rewriter calls these with the Theme as first argument. */
public final class ThemeHooks {
    private ThemeHooks() {}

    public static void applyStyle(Object t, int resid, boolean force) {
        ThemeState s = ThemeBridge.stateOf(t);
        if (s != null && resid != 0) s.styles.add(resid);
    }

    public static void setTo(Object t, Object other) {
        ThemeState a = ThemeBridge.stateOf(t), b = ThemeBridge.stateOf(other);
        if (a == null || b == null) return;
        a.styles.clear();
        a.styles.addAll(b.styles);
    }

    public static TypedArray obtainStyledAttributes(Object t, int[] attrs) {
        return (TypedArray) ThemeBridge.obtain(ThemeBridge.stateOf(t), null, attrs, 0, 0);
    }

    public static TypedArray obtainStyledAttributes(Object t, int resid, int[] attrs) {
        return (TypedArray) ThemeBridge.obtain(ThemeBridge.stateOf(t), null, attrs, 0, resid);
    }

    public static TypedArray obtainStyledAttributes(Object t, AttributeSet set, int[] attrs, int defStyleAttr, int defStyleRes) {
        return (TypedArray) ThemeBridge.obtain(ThemeBridge.stateOf(t), set, attrs, defStyleAttr, defStyleRes);
    }

    public static boolean resolveAttribute(Object t, int attr, TypedValue out, boolean resolveRefs) {
        ThemeState s = ThemeBridge.stateOf(t);
        if (s == null || out == null) return false;
        StyleResolver r = s.resolver;
        ArscTable.Value v = r.inTheme(s.styles, attr);
        if (v == null) return false;
        int[] ref = { 0 };
        if (v.type == ArscTable.TYPE_REFERENCE) ref[0] = v.data;
        if (resolveRefs) {
            ArscTable.Value rv = r.resolve(v, s.styles, ref);
            if (rv != null) v = rv;
        }
        out.type = v.type;
        out.data = v.data;
        out.string = v.str;
        out.resourceId = ref[0];
        return true;
    }

    public static Resources getResources(Object t) {
        ThemeState s = ThemeBridge.stateOf(t);
        return s == null ? null : (Resources) s.resources;
    }
}
