package com.xoeris.raven.res;

/** Adapts a framework AttributeSet to AttrSource: RAVEN's own XML parser implements it directly. */
final class AttrSources {
    private AttrSources() {}
    static Object of(Object attributeSet, ThemeState st) { return attributeSet instanceof AttrSource ? attributeSet : null; }
}
