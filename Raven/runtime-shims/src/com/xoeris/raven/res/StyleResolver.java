package com.xoeris.raven.res;

import java.util.ArrayList;
import java.util.List;

/** Resolves attribute values through a theme (a stack of applied styles) and style parent chains. */
public final class StyleResolver {
    private final ArscTable table;
    public StyleResolver(ArscTable table) { this.table = table; }
    public ArscTable table() { return table; }

    /** Style ids from most specific to least: the style itself, then its parents. */
    public List<Integer> chain(int styleId) {
        List<Integer> out = new ArrayList<>();
        int id = styleId;
        while (id != 0 && out.size() < 32) {
            ArscTable.Entry e = table.get(id);
            if (e == null || !e.complex || out.contains(id)) break;
            out.add(id);
            int parent = e.parent;
            if (parent == 0 && e.key != null) {
                int dot = e.key.lastIndexOf('.');
                if (dot > 0) parent = table.idOf("style", e.key.substring(0, dot));
            }
            id = parent;
        }
        return out;
    }

    /** Value of an attribute in a style (following parents), or null. */
    public ArscTable.Value inStyle(int styleId, int attr) {
        for (int s : chain(styleId)) {
            ArscTable.Value v = table.get(s).bag.get(attr);
            if (v != null) return v;
        }
        return null;
    }

    /** Value of an attribute in a theme: later applied styles win. */
    public ArscTable.Value inTheme(List<Integer> themeStyles, int attr) {
        for (int i = themeStyles.size() - 1; i >= 0; i--) {
            ArscTable.Value v = inStyle(themeStyles.get(i), attr);
            if (v != null) return v;
        }
        return null;
    }

    /** Follows ?attr and @ref indirections until a concrete value; keeps the last reference id in refId[0]. Null if unresolvable. */
    public ArscTable.Value resolve(ArscTable.Value v, List<Integer> theme, int[] refId) {
        for (int guard = 0; v != null && guard < 16; guard++) {
            if (v.type == ArscTable.TYPE_ATTRIBUTE) {
                v = inTheme(theme, v.data);
            } else if (v.type == ArscTable.TYPE_REFERENCE) {
                if (refId != null) refId[0] = v.data;
                ArscTable.Entry e = table.get(v.data);
                if (e == null) return v;                  // framework or unknown resource: keep as a reference
                if (e.complex) return v;                  // style/array: caller wants the id
                v = e.value;
            } else {
                return v;
            }
        }
        return v;
    }
}
