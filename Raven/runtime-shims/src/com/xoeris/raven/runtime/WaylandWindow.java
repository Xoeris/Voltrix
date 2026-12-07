package com.xoeris.raven.runtime;

import android.app.Activity;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.View;

import java.io.File;

/**
 * Bridges a RAVEN Activity's root View to a software ARGB_8888 Bitmap and (when available)
 * a native Wayland xdg_toplevel window via libraven_native.so (wl_shm).
 */
public final class WaylandWindow {
    public static final int EVT_POINTER_DOWN = 1;
    public static final int EVT_POINTER_MOVE = 2;
    public static final int EVT_POINTER_UP = 3;
    public static final int EVT_KEY_DOWN = 4;
    public static final int EVT_KEY_UP = 5;
    public static final int EVT_RESIZE = 6;
    public static final int EVT_CLOSE = 7;

    private static volatile boolean nativeLoaded;

    private static native long nativeCreate(String title, String appId, int width, int height);
    private static native boolean nativePresent(long handle, int[] argbPixels, int width, int height);
    private static native int[] nativePollEvents(long handle);
    private static native void nativeDestroy(long handle);

    public static boolean tryLoadNative(String explicitPath) {
        if (nativeLoaded) return true;
        String[] candidates = {
                explicitPath,
                System.getProperty("raven.native.lib"),
                "/usr/lib/voltrix/raven/libraven_native.so",
        };
        for (String path : candidates) {
            if (path != null && !path.isEmpty() && new File(path).isFile()) {
                try {
                    System.load(new File(path).getAbsolutePath());
                    nativeLoaded = true;
                    return true;
                } catch (UnsatisfiedLinkError ignored) {
                }
            }
        }
        return false;
    }

    private Activity activity;
    private int width;
    private int height;
    private Bitmap framebuffer;
    private long nativeHandle;
    private boolean dirty = true;
    private boolean closed;

    public WaylandWindow(Activity activity, String title, String appId, int width, int height, boolean useWayland) {
        this.activity = activity;
        this.width = Math.max(1, width);
        this.height = Math.max(1, height);
        this.framebuffer = Bitmap.createBitmap(this.width, this.height, Bitmap.Config.ARGB_8888);

        if (useWayland && nativeLoaded && System.getenv("WAYLAND_DISPLAY") != null) {
            this.nativeHandle = nativeCreate(title, appId, this.width, this.height);
        }
    }

    public boolean isNativeWayland() { return nativeHandle != 0; }
    public boolean isClosed() { return closed; }
    public int getWidth() { return width; }
    public int getHeight() { return height; }
    public Bitmap getFramebuffer() { return framebuffer; }

    public void markDirty() { this.dirty = true; }

    public Activity getActivity() { return activity; }

    /** The window shows whichever Activity is on top of the stack. */
    public void show(Activity next) {
        this.activity = next;
        this.dirty = true;
    }

    public void resize(int newWidth, int newHeight) {
        int w = Math.max(1, newWidth);
        int h = Math.max(1, newHeight);
        if (w == width && h == height) return;
        this.width = w;
        this.height = h;
        this.framebuffer = Bitmap.createBitmap(w, h, Bitmap.Config.ARGB_8888);
        this.dirty = true;
    }

    /** Debugging: RAVEN_DUMP_FRAME=<file.png> keeps the last drawn frame there. */
    private void saveFrameIfAsked() {
        String path = System.getenv("RAVEN_DUMP_FRAME");
        if (path == null || path.isEmpty()) return;
        java.awt.image.BufferedImage image = new java.awt.image.BufferedImage(width, height, java.awt.image.BufferedImage.TYPE_INT_ARGB);
        image.setRGB(0, 0, width, height, framebuffer.getRawArgbPixels(), 0, width);
        try {
            javax.imageio.ImageIO.write(image, "png", new File(path));
        } catch (java.io.IOException e) {
            android.util.Log.w("WaylandWindow", "Could not save the frame: " + e);
        }
    }

    private static void dumpViews(View view, String indent) {
        android.util.Log.i("Views", indent + view.getClass().getName() + " " + view.getLeft() + "," + view.getTop() + " "
                + view.getWidth() + "x" + view.getHeight() + (view instanceof android.widget.TextView ? " text='" + ((android.widget.TextView) view).getText() + "' color=" + Integer.toHexString(((android.widget.TextView) view).getCurrentTextColor()) : "") + (view.getVisibility() == View.VISIBLE ? "" : " hidden(" + view.getVisibility() + ")"));
        if (view instanceof android.view.ViewGroup) {
            android.view.ViewGroup group = (android.view.ViewGroup) view;
            for (int i = 0; i < group.getChildCount(); i++) dumpViews(group.getChildAt(i), indent + "  ");
        }
    }

    public void renderIfDirty() {
        if (!dirty) return;
        View root = activity.getContentView();
        if (root == null) return;

        int wSpec = View.MeasureSpec.makeMeasureSpec(width, View.MeasureSpec.EXACTLY);
        int hSpec = View.MeasureSpec.makeMeasureSpec(height, View.MeasureSpec.EXACTLY);
        root.measure(wSpec, hSpec);
        root.layout(0, 0, width, height);

        framebuffer.eraseColor(0xFFF8FAFC); // Default RAVEN light theme backdrop
        Canvas canvas = new Canvas(framebuffer);
        // The theme's android:windowBackground, when it is a plain colour.
        android.content.res.TypedArray theme = activity.obtainStyledAttributes(new int[] {0x01010054});
        if (theme != null) {
            int background = theme.getColor(0, 0);
            if (background != 0) canvas.drawColor(background);
            theme.recycle();
        }
        try {
            root.draw(canvas);
        } finally {
            canvas.dispose();
        }
        dirty = false;
        saveFrameIfAsked();
        if (System.getenv("RAVEN_DUMP_VIEWS") != null) dumpViews(root, "");

        if (nativeHandle != 0) {
            nativePresent(nativeHandle, framebuffer.getRawArgbPixels(), width, height);
        }
    }

    public void pollAndDispatchNativeEvents() {
        if (nativeHandle == 0) return;
        int[] packed = nativePollEvents(nativeHandle);
        if (packed == null) return;

        for (int i = 0; i + 3 < packed.length; i += 4) {
            int type = packed[i];
            int a = packed[i + 1];
            int b = packed[i + 2];
            switch (type) {
                case EVT_POINTER_DOWN -> dispatchTouch(MotionEvent.ACTION_DOWN, a, b);
                case EVT_POINTER_MOVE -> dispatchTouch(MotionEvent.ACTION_MOVE, a, b);
                case EVT_POINTER_UP -> dispatchTouch(MotionEvent.ACTION_UP, a, b);
                case EVT_KEY_DOWN -> {
                    if (a == KeyEvent.KEYCODE_BACK) {
                        activity.finish();
                        closed = true;
                    }
                }
                case EVT_RESIZE -> resize(a, b);
                case EVT_CLOSE -> {
                    closed = true;
                    activity.finish();
                }
            }
        }
    }

    public void dispatchTouch(int action, float x, float y) {
        View root = activity.getContentView();
        if (root == null) return;
        root.dispatchTouchEvent(MotionEvent.obtain(action, x, y));
        dirty = true;
    }

    public void injectClick(float x, float y) {
        dispatchTouch(MotionEvent.ACTION_DOWN, x, y);
        dispatchTouch(MotionEvent.ACTION_UP, x, y);
        renderIfDirty();
    }

    public void destroy() {
        if (nativeHandle != 0) {
            nativeDestroy(nativeHandle);
            nativeHandle = 0;
        }
    }
}
