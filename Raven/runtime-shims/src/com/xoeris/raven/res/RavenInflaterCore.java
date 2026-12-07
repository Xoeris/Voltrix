package com.xoeris.raven.res;

import android.content.Context;
import android.util.AttributeSet;
import android.view.LayoutInflater;
import android.view.View;

/**
 * Context and view factories of a LayoutInflater (the shim android.view.LayoutInflater extends this). Compiled together with the
 * generated bases so it can name LayoutInflater.Factory/Factory2, which the shim itself would hide.
 */
public abstract class RavenInflaterCore extends com.xoeris.raven.gen.LayoutInflaterBase {
    protected final Context context;
    private LayoutInflater.Factory factory;
    private LayoutInflater.Factory2 factory2;

    protected RavenInflaterCore(Context context) { this.context = context; }

    @Override public Context getContext() { return context; }
    @Override public void setFactory(LayoutInflater.Factory f) { factory = f; }
    @Override public void setFactory2(LayoutInflater.Factory2 f) { factory = f; factory2 = f; }
    @Override public LayoutInflater.Factory getFactory() { return factory; }
    @Override public LayoutInflater.Factory2 getFactory2() { return factory2; }

    protected void copyFactoriesFrom(RavenInflaterCore other) { factory = other.factory; factory2 = other.factory2; }

    /** The view the installed factory creates for this tag, or null to create it by class name. */
    protected View createWithFactory(View parent, String name, AttributeSet attrs) {
        if (factory2 != null) return factory2.onCreateView(parent, name, context, attrs);
        if (factory != null) return factory.onCreateView(name, context, attrs);
        return null;
    }
}
