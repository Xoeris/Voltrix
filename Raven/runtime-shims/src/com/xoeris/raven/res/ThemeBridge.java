package com.xoeris.raven.res;

import java.lang.reflect.Constructor;
import java.lang.reflect.Method;
import java.util.Collections;
import java.util.IdentityHashMap;
import java.util.Map;

/**
 * Creates and finds Theme objects for contexts. Compiled with the generated framework bases (before the hand-written
 * shims), so it only touches framework and shim classes by reflection. The SDK's Resources.Theme is final and its
 * methods are redirected to ThemeHooks by the stub rewriter (tools/shimgen/Lenient.java).
 */
public final class ThemeBridge {
    private static final Map<Object, Object> THEMES = Collections.synchronizedMap(new IdentityHashMap<>());      // owner -> Theme
    private static final Map<Object, ThemeState> STATES = Collections.synchronizedMap(new IdentityHashMap<>());  // Theme -> state

    private ThemeBridge() {}

    public static ThemeState stateOf(Object theme) { return STATES.get(theme); }

    /** The Theme of a Context (its android:theme chain) or of a Resources. Null when the resources have no arsc. */
    public static Object theme(Object owner) {
        Object existing = THEMES.get(owner);
        if (existing != null) return existing;
        try {
            Object resources = owner.getClass().getName().startsWith("android.content.res.Resources") ? owner : call(owner, "getResources");
            if (resources == null) return null;
            Object store = call(resources, "getStore");
            Object resolver = store == null ? null : call(store, "resolver");
            if (resolver == null) return null;
            Class<?> themeClass = Class.forName("android.content.res.Resources$Theme");
            Constructor<?> ctor = themeClass.getDeclaredConstructor(Class.forName("android.content.res.Resources"));
            ctor.setAccessible(true);
            Object theme = ctor.newInstance(resources);
            ThemeState state = new ThemeState((StyleResolver) resolver, resources);
            // Like the platform: a wrapping context starts from its base context's theme and applies its own style on top.
            Object base = owner == resources ? null : callOrNull(owner, "getBaseContext");
            if (base != null && base != owner) {
                Object baseTheme = theme(base);
                ThemeState inherited = baseTheme == null ? null : STATES.get(baseTheme);
                if (inherited != null) state.styles.addAll(inherited.styles);
            }
            Object themeResId = owner == resources ? null : callOrNull(owner, "getThemeResId");
            if (themeResId instanceof Integer i && i != 0) state.styles.add(i);
            STATES.put(theme, state);
            THEMES.put(owner, theme);
            return theme;
        } catch (ReflectiveOperationException e) {
            throw new IllegalStateException("cannot create Theme: " + e, e);
        }
    }

    /** android.content.res.Resources.NotFoundException (a nested SDK class the shims cannot name). */
    public static RuntimeException notFound(String message) {
        try {
            return (RuntimeException) Class.forName("android.content.res.Resources$NotFoundException").getConstructor(String.class).newInstance(message);
        } catch (ReflectiveOperationException e) {
            return new RuntimeException(message);
        }
    }

    /** A fresh, empty Theme for Resources.newTheme(). */
    public static Object newTheme(Object resources) {
        try {
            Object store = call(resources, "getStore");
            Object resolver = store == null ? null : call(store, "resolver");
            if (resolver == null) return null;
            Constructor<?> ctor = Class.forName("android.content.res.Resources$Theme").getDeclaredConstructor(Class.forName("android.content.res.Resources"));
            ctor.setAccessible(true);
            Object theme = ctor.newInstance(resources);
            STATES.put(theme, new ThemeState((StyleResolver) resolver, resources));
            return theme;
        } catch (ReflectiveOperationException e) {
            throw new IllegalStateException("cannot create Theme: " + e, e);
        }
    }

    /** Drop the cached theme so the next getTheme() rebuilds it (Context.setTheme). */
    public static void reset(Object owner) {
        Object t = THEMES.remove(owner);
        if (t != null) STATES.remove(t);
    }

    /** TypedArray for Context.obtainStyledAttributes: null when no arsc is available. */
    public static Object obtain(Object ctx, Object attrSet, int[] attrs, int defStyleAttr, int defStyleRes) {
        Object theme = theme(ctx);
        ThemeState st = theme == null ? null : STATES.get(theme);
        return obtain(st, attrSet, attrs, defStyleAttr, defStyleRes);
    }

    public static Object obtain(ThemeState st, Object attrSet, int[] attrs, int defStyleAttr, int defStyleRes) {
        try {
            Class<?> ta = Class.forName("android.content.res.RavenTypedArray");
            if (st == null) return ta.getMethod("empty").invoke(null);
            Method m = null;
            for (Method k : ta.getMethods()) if (k.getName().equals("obtain")) m = k;
            return m.invoke(null, st.resolver, st.styles, attrSet == null ? null : AttrSources.of(attrSet, st), attrs, defStyleAttr, defStyleRes);
        } catch (ReflectiveOperationException e) {
            throw new IllegalStateException("cannot build TypedArray: " + e, e);
        }
    }

    private static Object call(Object o, String name) throws ReflectiveOperationException {
        return o.getClass().getMethod(name).invoke(o);
    }

    private static Object callOrNull(Object o, String name) {
        try { return o.getClass().getMethod(name).invoke(o); } catch (ReflectiveOperationException e) { return null; }
    }
}
