package com.xoeris.raven.res;

import java.util.ArrayList;
import java.util.List;

/** The data behind one android.content.res.Resources.Theme: the styles applied to it, oldest first. */
public final class ThemeState {
    public final StyleResolver resolver;
    public final Object resources;      // the owning android.content.res.Resources (as Object: this class is compiled before the framework shims)
    public final List<Integer> styles = new ArrayList<>();

    public ThemeState(StyleResolver resolver, Object resources) { this.resolver = resolver; this.resources = resources; }
}
