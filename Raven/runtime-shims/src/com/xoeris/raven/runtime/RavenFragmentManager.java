package com.xoeris.raven.runtime;

import android.app.Fragment;
import android.app.FragmentTransaction;
import java.util.ArrayList;
import java.util.List;

/** Platform FragmentManager (the deprecated android.app one): keeps fragments by tag/id; no lifecycle driving yet. */
public final class RavenFragmentManager extends RavenFragmentManagerBase {
    final List<Fragment> fragments = new ArrayList<>();
    final List<String> tags = new ArrayList<>();
    final List<Integer> ids = new ArrayList<>();

    void put(Fragment f, String tag, int id) {
        fragments.add(f); tags.add(tag); ids.add(id);
    }

    @Override public FragmentTransaction beginTransaction() { return new RavenFragmentTransaction(this); }
    @Override public boolean executePendingTransactions() { return false; }
    @Override public Fragment findFragmentByTag(String tag) {
        if (tag == null) return null;
        for (int i = 0; i < fragments.size(); i++) if (tag.equals(tags.get(i))) return fragments.get(i);
        return null;
    }
    @Override public Fragment findFragmentById(int id) {
        for (int i = 0; i < fragments.size(); i++) if (ids.get(i) == id && id != 0) return fragments.get(i);
        return null;
    }
    @Override public int getBackStackEntryCount() { return 0; }
    @Override public boolean isDestroyed() { return false; }
    @Override public boolean isStateSaved() { return false; }
}
