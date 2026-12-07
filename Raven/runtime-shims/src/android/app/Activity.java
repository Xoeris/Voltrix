package android.app;

import android.content.Context;
import android.os.Bundle;
import android.os.Looper;
import android.view.LayoutInflater;
import android.view.View;

public class Activity extends com.xoeris.raven.gen.ActivityBase {
    private volatile boolean finishing;
    private View contentView;
    private Runnable onInvalidate;

    public Activity() {
        super();
    }

    private Application application;
    private final com.xoeris.raven.runtime.RavenFragmentManager fragmentManager = new com.xoeris.raven.runtime.RavenFragmentManager();

    @Override
    public FragmentManager getFragmentManager() { return fragmentManager; }

    @Override
    public android.content.ComponentName getComponentName() { return new android.content.ComponentName(getPackageName(), getClass().getName()); }
    private com.xoeris.raven.runtime.RavenWindow window;

    @Override
    public android.view.Window getWindow() {
        if (window == null) {
            window = new com.xoeris.raven.runtime.RavenWindow(this);
            window.setCallback(this);
            window.setContentChangedListener(() -> { View v = window.getContentView(); if (v != null) installContent(v); });
        }
        return window;
    }

    public final void attachRavenContext(Context base) {
        attachBaseContext(base);
    }

    public final void attachRavenApplication(Application app) { this.application = app; }

    @Override
    public final Application getApplication() { return application; }

    public final void setRavenInvalidateCallback(Runnable cb) {
        this.onInvalidate = cb;
        if (contentView != null) {
            contentView.setInvalidateCallback(cb);
        }
    }

    public void setContentView(int layoutResID) { getWindow().setContentView(layoutResID); }

    public void setContentView(View view) { getWindow().setContentView(view); }

    /** Called by the Window when its content view changes (never goes back through setContentView: subclasses override that). */
    private void installContent(View view) {
        this.contentView = view;
        if (view != null && onInvalidate != null) {
            view.setInvalidateCallback(onInvalidate);
            onInvalidate.run();
        }
    }

    public View getContentView() {
        return contentView;
    }

    public <T extends View> T findViewById(int id) {
        return contentView != null ? contentView.findViewById(id) : null;
    }

    protected void onCreate(Bundle savedInstanceState) {}
    protected void onStart() {}
    protected void onResume() {}
    protected void onPause() {}
    protected void onStop() {}
    protected void onDestroy() {}

    public void finish() {
        if (finishing) return;
        finishing = true;
        com.xoeris.raven.runtime.RavenBootstrap.onFinish(this);
    }

    private android.content.Intent intent;
    public LayoutInflater getLayoutInflater() { return LayoutInflater.from(this); }
    public android.content.Intent getIntent() { return intent != null ? intent : new android.content.Intent(); }
    public void setIntent(android.content.Intent i) { intent = i; }

    @Override public void startActivity(android.content.Intent i) { com.xoeris.raven.runtime.RavenBootstrap.launch(this, i); }
    @Override public void startActivity(android.content.Intent i, android.os.Bundle options) { com.xoeris.raven.runtime.RavenBootstrap.launch(this, i); }
    public void startActivityForResult(android.content.Intent i, int requestCode) { com.xoeris.raven.runtime.RavenBootstrap.launch(this, i); }
    public void startActivityForResult(android.content.Intent i, int requestCode, android.os.Bundle options) { com.xoeris.raven.runtime.RavenBootstrap.launch(this, i); }

    public boolean isFinishing() {
        return finishing;
    }

    public final void performCreate(Bundle savedInstanceState) { onCreate(savedInstanceState); }
    public final void performStart() { onStart(); }
    public final void performResume() { onResume(); }
    public final void performPause() { onPause(); }
    public final void performStop() { onStop(); }
    public final void performDestroy() { onDestroy(); }
}
