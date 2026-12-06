package com.xoeris.raven.runtime;

import android.app.Fragment;
import android.app.FragmentTransaction;

final class RavenFragmentTransaction extends RavenFragmentTransactionBase {
    private final RavenFragmentManager manager;
    RavenFragmentTransaction(RavenFragmentManager manager) { this.manager = manager; }

    @Override public FragmentTransaction add(Fragment f, String tag) { manager.put(f, tag, 0); return this; }
    @Override public FragmentTransaction add(int id, Fragment f) { manager.put(f, null, id); return this; }
    @Override public FragmentTransaction add(int id, Fragment f, String tag) { manager.put(f, tag, id); return this; }
    @Override public int commit() { return 0; }
    @Override public int commitAllowingStateLoss() { return 0; }
    @Override public void commitNow() {}
    @Override public void commitNowAllowingStateLoss() {}
}
