package com.xoeris.raven.runtime;

import android.content.Context;
import android.view.LayoutInflater;
import android.view.View;
import android.view.ViewGroup;

/** Minimal Window for headless/Wayland Activities: a LinearLayout decor view holding the content view. */
public class RavenWindow extends android.view.Window {
    private final Context context;
    private final android.widget.FrameLayout decor;   // like the platform's DecorView, which is a FrameLayout
    private final android.widget.FrameLayout contentParent;   // android.R.id.content
    private View content;
    private Runnable onContentChanged;

    public RavenWindow(Context context) {
        super(context);
        this.context = context;
        this.decor = new android.widget.FrameLayout(context);
        this.contentParent = new android.widget.FrameLayout(context);
        this.contentParent.setId(0x01020002);
        this.decor.addView(contentParent);
    }

    public void setContentChangedListener(Runnable r) { this.onContentChanged = r; }
    public View getContentView() { return content; }

    private void install(View v, ViewGroup.LayoutParams lp) {
        content = v;
        contentParent.removeAllViews();
        if (v != null) contentParent.addView(v);
        if (onContentChanged != null) onContentChanged.run();
    }

    public boolean isFloating() { return false; }
    public void setContentView(int layoutResID) { install(LayoutInflater.from(context).inflate(layoutResID, decor, false), null); }
    public void setContentView(View view) { install(view, null); }
    public void setContentView(View view, ViewGroup.LayoutParams params) { install(view, params); }
    public void addContentView(View view, ViewGroup.LayoutParams params) { contentParent.addView(view); }
    public LayoutInflater getLayoutInflater() { return LayoutInflater.from(context); }
    public View getDecorView() { return decor; }
    @Override public <T extends View> T findViewById(int id) { return decor.findViewById(id); }
    public View peekDecorView() { return decor; }
    public View getCurrentFocus() { return null; }
    public void takeSurface(android.view.SurfaceHolder.Callback2 a0) {  }
    public void takeInputQueue(android.view.InputQueue.Callback a0) {  }
    public void setTitle(java.lang.CharSequence a0) {  }
    public void setTitleColor(int a0) {  }
    public void openPanel(int a0, android.view.KeyEvent a1) {  }
    public void closePanel(int a0) {  }
    public void togglePanel(int a0, android.view.KeyEvent a1) {  }
    public void invalidatePanelMenu(int a0) {  }
    public boolean performPanelShortcut(int a0, int a1, android.view.KeyEvent a2, int a3) { return false; }
    public boolean performPanelIdentifierAction(int a0, int a1, int a2) { return false; }
    public void closeAllPanels() {  }
    public boolean performContextMenuIdentifierAction(int a0, int a1) { return false; }
    public void onConfigurationChanged(android.content.res.Configuration a0) {  }
    public void setBackgroundDrawable(android.graphics.drawable.Drawable a0) {  }
    public void setFeatureDrawableResource(int a0, int a1) {  }
    public void setFeatureDrawableUri(int a0, android.net.Uri a1) {  }
    public void setFeatureDrawable(int a0, android.graphics.drawable.Drawable a1) {  }
    public void setFeatureDrawableAlpha(int a0, int a1) {  }
    public void setFeatureInt(int a0, int a1) {  }
    public void takeKeyEvents(boolean a0) {  }
    public boolean superDispatchKeyEvent(android.view.KeyEvent a0) { return false; }
    public boolean superDispatchKeyShortcutEvent(android.view.KeyEvent a0) { return false; }
    public boolean superDispatchTouchEvent(android.view.MotionEvent a0) { return false; }
    public boolean superDispatchTrackballEvent(android.view.MotionEvent a0) { return false; }
    public boolean superDispatchGenericMotionEvent(android.view.MotionEvent a0) { return false; }
    public android.os.Bundle saveHierarchyState() { return null; }
    public void restoreHierarchyState(android.os.Bundle a0) {  }
    protected void onActive() {  }
    public void setChildDrawable(int a0, android.graphics.drawable.Drawable a1) {  }
    public void setChildInt(int a0, int a1) {  }
    public boolean isShortcutKey(int a0, android.view.KeyEvent a1) { return false; }
    public void setVolumeControlStream(int a0) {  }
    public int getVolumeControlStream() { return 0; }
    public int getStatusBarColor() { return 0; }
    public void setStatusBarColor(int a0) {  }
    public int getNavigationBarColor() { return 0; }
    public void setNavigationBarColor(int a0) {  }
    public void setDecorCaptionShade(int a0) {  }
    public void setResizingCaptionDrawable(android.graphics.drawable.Drawable a0) {  }
}
