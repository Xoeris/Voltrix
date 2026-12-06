package android.content.res;

import android.os.LocaleList;
import com.xoeris.raven.gen.ConfigurationBase;
import java.util.Locale;

/** Device configuration. Fields come from the generated base; RAVEN adds the locale handling. */
public final class Configuration extends ConfigurationBase {
    private LocaleList localeList = LocaleList.getDefault();

    public Configuration() { setToDefaults(); }

    public Configuration(Configuration o) { setTo(o); }

    public void setTo(Configuration o) {
        fontScale = o.fontScale; mcc = o.mcc; mnc = o.mnc;
        locale = o.locale; localeList = o.localeList;
        touchscreen = o.touchscreen; keyboard = o.keyboard; keyboardHidden = o.keyboardHidden; hardKeyboardHidden = o.hardKeyboardHidden;
        navigation = o.navigation; navigationHidden = o.navigationHidden; orientation = o.orientation; screenLayout = o.screenLayout;
        uiMode = o.uiMode; screenWidthDp = o.screenWidthDp; screenHeightDp = o.screenHeightDp; smallestScreenWidthDp = o.smallestScreenWidthDp;
        densityDpi = o.densityDpi;
    }

    public void setToDefaults() {
        fontScale = 1f; mcc = 0; mnc = 0;
        localeList = LocaleList.getDefault(); locale = Locale.getDefault();
        touchscreen = TOUCHSCREEN_NOTOUCH; keyboard = KEYBOARD_NOKEYS; keyboardHidden = KEYBOARDHIDDEN_NO; hardKeyboardHidden = HARDKEYBOARDHIDDEN_NO;
        navigation = NAVIGATION_NONAV; navigationHidden = NAVIGATIONHIDDEN_NO; orientation = ORIENTATION_UNDEFINED; screenLayout = SCREENLAYOUT_UNDEFINED;
        uiMode = 0; screenWidthDp = 0; screenHeightDp = 0; smallestScreenWidthDp = 0; densityDpi = 0;
    }

    public LocaleList getLocales() { return localeList; }

    public void setLocales(LocaleList list) {
        localeList = list == null ? LocaleList.getEmptyLocaleList() : list;
        locale = localeList.isEmpty() ? Locale.getDefault() : localeList.get(0);
    }

    public void setLocale(Locale l) { setLocales(l == null ? null : new LocaleList(l)); }

    public int getLayoutDirection() { return TextLayoutDirection(locale); }

    private static int TextLayoutDirection(Locale l) {
        if (l == null) return 0;
        String lang = l.getLanguage();
        return lang.equals("ar") || lang.equals("he") || lang.equals("fa") || lang.equals("ur") ? 1 : 0;
    }

    public boolean isLayoutSizeAtLeast(int size) {
        int cur = screenLayout & SCREENLAYOUT_SIZE_MASK;
        return cur != SCREENLAYOUT_SIZE_UNDEFINED && cur >= size;
    }

    public int diff(Configuration o) {
        int d = 0;
        if (orientation != o.orientation) d |= 0x80;
        if (uiMode != o.uiMode) d |= 0x200;
        if (screenLayout != o.screenLayout) d |= 0x100;
        if (densityDpi != o.densityDpi) d |= 0x1000;
        if (fontScale != o.fontScale) d |= 0x40000000;
        return d;
    }

    @Override public int compareTo(Configuration o) { return diff(o); }

    @Override public boolean equals(Object o) { return o instanceof Configuration c && diff(c) == 0 && localeList.equals(c.localeList); }
    @Override public int hashCode() { return uiMode * 31 + orientation; }
    @Override public String toString() { return "{" + fontScale + " " + localeList + " ui=" + uiMode + " o=" + orientation + "}"; }
}
