package com.xoeris.raven.res;

/** Attributes written directly on a view or XML element, looked up by attribute resource id. */
public interface AttrSource {
    /** Typed value of the attribute with this resource id, or null when not written. */
    ArscTable.Value get(int attrId);

    /** The element's style="@style/..." resource id, or 0. */
    int styleResId();
}
