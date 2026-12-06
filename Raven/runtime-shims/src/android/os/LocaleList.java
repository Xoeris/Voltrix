package android.os;

import com.xoeris.raven.gen.LocaleListBase;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

/** Ordered list of locales, backed by java.util.Locale. */
public final class LocaleList extends LocaleListBase {
    private static final LocaleList EMPTY = new LocaleList();
    private final Locale[] locales;

    public LocaleList(Locale... list) { this.locales = list == null ? new Locale[0] : list.clone(); }

    public static LocaleList getEmptyLocaleList() { return EMPTY; }
    public static LocaleList getDefault() { return new LocaleList(Locale.getDefault()); }
    public static LocaleList getAdjustedDefault() { return getDefault(); }
    public static void setDefault(LocaleList list) { if (list != null && list.size() > 0) Locale.setDefault(list.get(0)); }

    public static LocaleList forLanguageTags(String tags) {
        if (tags == null || tags.isEmpty()) return EMPTY;
        List<Locale> out = new ArrayList<>();
        for (String t : tags.split(",")) out.add(Locale.forLanguageTag(t.trim()));
        return new LocaleList(out.toArray(new Locale[0]));
    }

    public Locale get(int index) { return index >= 0 && index < locales.length ? locales[index] : null; }
    public boolean isEmpty() { return locales.length == 0; }
    public int size() { return locales.length; }
    public int indexOf(Locale locale) { for (int i = 0; i < locales.length; i++) if (locales[i].equals(locale)) return i; return -1; }
    public Locale getFirstMatch(String[] supportedLocales) {
        for (Locale l : locales) for (String s : supportedLocales) if (Locale.forLanguageTag(s).getLanguage().equals(l.getLanguage())) return Locale.forLanguageTag(s);
        return null;
    }

    public String toLanguageTags() {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < locales.length; i++) { if (i > 0) sb.append(','); sb.append(locales[i].toLanguageTag()); }
        return sb.toString();
    }

    @Override public boolean equals(Object o) { return o instanceof LocaleList l && java.util.Arrays.equals(locales, l.locales); }
    @Override public int hashCode() { return java.util.Arrays.hashCode(locales); }
    @Override public String toString() { return "[" + toLanguageTags() + "]"; }
}
