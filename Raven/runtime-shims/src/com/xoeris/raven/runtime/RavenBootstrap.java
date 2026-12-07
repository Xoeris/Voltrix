package com.xoeris.raven.runtime;

import android.app.Activity;
import android.content.Context;
import android.content.ContextWrapper;
import android.content.res.Resources;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.TextView;

import java.io.File;
import java.lang.reflect.Method;
import java.util.Arrays;

public final class RavenBootstrap {
    private static final String TAG = "RavenBootstrap";

    public static void main(String[] args) throws Exception {
        if (args.length < 3) {
            System.err.println("Usage: RavenBootstrap <packageName> <entryClass> <dataDir> [timeoutMs] [apkPath] [mode]");
            System.exit(2);
        }

        String packageName = args[0];
        String entryClassName = args[1];
        File dataDir = new File(args[2]);
        long timeoutMs = args.length >= 4 ? Long.parseLong(args[3]) : 10_000L;
        File apkFile = args.length >= 5 && !args[4].isEmpty() ? new File(args[4]) : null;
        String mode = args.length >= 6 ? args[5] : "headless";
        String appClassName = args.length >= 7 ? args[6] : "";

        dataDir.mkdirs();
        if (apkFile != null) System.setProperty("raven.apk", apkFile.getAbsolutePath());
        // The app's "external storage" stays inside its own data unless the user names a folder to share with it.
        String external = System.getenv("RAVEN_EXTERNAL_STORAGE");
        System.setProperty("raven.external", external != null && !external.isEmpty() ? external : new File(dataDir, "storage").getAbsolutePath());
        Looper.prepareMainLooper();

        ApkResourceStore resStore = new ApkResourceStore(apkFile);
        Resources resources = new Resources(resStore);
        Context appContext = new ContextWrapper(packageName, dataDir, resources);

        android.app.Application application = createApplication(packageName, appClassName, appContext, resStore.startupInitializers());
        ((ContextWrapper) appContext).setRavenApplication(application);

        Log.i(TAG, "Booting " + packageName + " -> " + entryClassName + " (mode=" + mode + ", dataDir=" + dataDir + ")");
        Class<?> entryClass = Class.forName(entryClassName);

        if (Activity.class.isAssignableFrom(entryClass)) {
            Activity activity = (Activity) entryClass.getDeclaredConstructor().newInstance();
            sApplication = application; sContext = appContext; sStore = resStore; sPackage = packageName;
            attach(activity, entryClassName);
            activity.setIntent(new android.content.Intent(appContext, entryClass));
            sStack.add(activity);

            boolean isWindowMode = "window".equalsIgnoreCase(mode);
            boolean isUiSmoke = "ui-smoke".equalsIgnoreCase(mode);
            if (isWindowMode) {
                WaylandWindow.tryLoadNative(null);
            }

            WaylandWindow window = (isWindowMode || isUiSmoke)
                    ? new WaylandWindow(activity, packageName, "raven." + packageName, 412, 720, isWindowMode)
                    : null;
            if (window != null) {
                activity.setRavenInvalidateCallback(window::markDirty);
            }

            Handler watchdog = new Handler(Looper.getMainLooper());
            if (!isWindowMode) {
                watchdog.postDelayed(() -> {
                    Log.w(TAG, "Headless timeout reached (" + timeoutMs + " ms), stopping main Looper");
                    Looper.getMainLooper().quit();
                }, timeoutMs);
            }

            activity.performCreate(null);
            activity.performStart();
            activity.performResume();

            if (isUiSmoke && window != null) {
                runUiSmokeSequence(activity, window);
            } else if (isWindowMode && window != null && window.isNativeWayland()) {
                runWaylandLoop(activity, window);
            } else if (!sStack.isEmpty()) {
                Looper.loop();
            }

            for (int i = sStack.size() - 1; i >= 0; i--) {
                Activity a = sStack.get(i);
                a.performPause();
                a.performStop();
                a.performDestroy();
            }
            sStack.clear();
            if (window != null) {
                window.destroy();
            }
            Log.i(TAG, "Activity lifecycle completed cleanly: " + entryClassName);
            // The app's background threads would otherwise keep the process alive with no screen left.
            if (isWindowMode) System.exit(0);
        } else {
            Method mainMethod = entryClass.getMethod("main", String[].class);
            mainMethod.invoke(null, (Object) new String[0]);
            Log.i(TAG, "Console entrypoint completed cleanly: " + entryClassName);
        }
    }

    private static android.app.Application sApplication;
    private static Context sContext;
    private static ApkResourceStore sStore;
    private static String sPackage;
    private static final java.util.ArrayList<Activity> sStack = new java.util.ArrayList<>();

    private static void attach(Activity activity, String className) {
        activity.attachRavenApplication(sApplication);
        activity.attachRavenContext(sContext);
        int theme = sStore.manifestTheme(sPackage, className);
        if (theme != 0) activity.setTheme(theme);
        Log.i(TAG, "Activity theme: 0x" + Integer.toHexString(theme) + " (" + (sStore.table() != null ? sStore.table().nameOf(theme) : "no arsc") + ")");
    }

    /** startActivity: runs the target Activity's lifecycle on the main looper once the caller returns. Implicit intents have no target here. */
    public static void launch(Activity from, android.content.Intent intent) {
        android.content.ComponentName cn = intent == null ? null : intent.getComponent();
        if (cn == null) {
            Log.w(TAG, "startActivity: implicit intent ignored (action=" + (intent == null ? null : intent.getAction()) + ")");
            return;
        }
        String cls = cn.getClassName();
        if (cls.startsWith(".")) cls = sPackage + cls;
        final String className = cls;
        new Handler(Looper.getMainLooper()).post(() -> {
            try {
                Activity a = (Activity) Class.forName(className).getDeclaredConstructor().newInstance();
                Log.i(TAG, "Starting " + className);
                attach(a, className);
                a.setIntent(intent);
                if (from != null && sStack.contains(from)) from.performPause();
                sStack.add(a);
                a.performCreate(null);
                a.performStart();
                a.performResume();
                if (from != null && sStack.contains(from)) from.performStop();
            } catch (Throwable t) {
                sStack.removeIf(x -> x.getClass().getName().equals(className) && !x.isFinishing() && x != from && x.getIntent() == intent);
                Log.e(TAG, "Could not start " + className + ": " + t);
                t.printStackTrace();
            }
        });
    }

    /** Activity.finish(): tears it down on the main looper; the looper stops when no Activity is left. */
    public static void onFinish(Activity a) {
        new Handler(Looper.getMainLooper()).post(() -> {
            if (sStack.remove(a)) {
                a.performPause();
                a.performStop();
                a.performDestroy();
            }
            if (sStack.isEmpty()) Looper.getMainLooper().quitSafely();
        });
    }

    /** Instantiates the manifest's Application class (relative names resolve against the package) and runs its onCreate(). */
    private static android.app.Application createApplication(String packageName, String className, Context base, java.util.List<String> initializers) throws Exception {
        String name = className == null ? "" : className.trim();
        if (name.startsWith(".")) name = packageName + name;
        android.app.Application app;
        if (name.isEmpty()) {
            app = new android.app.Application();
        } else {
            app = (android.app.Application) Class.forName(name).getDeclaredConstructor().newInstance();
        }
        app.attachRavenContext(base);
        ((ContextWrapper) base).setRavenApplication(app);
        declareToAppInitializer(initializers, app);
        java.util.Set<Class<?>> done = new java.util.HashSet<>();
        for (String initializer : initializers) {
            try {
                runInitializer(Class.forName(initializer), app, done);
            } catch (Throwable t) {
                Log.w(TAG, "Startup initializer " + initializer + " failed: " + t);
                (t.getCause() != null ? t.getCause() : t).printStackTrace();
            }
        }
        app.onCreate();
        return app;
    }

    /** Tells androidx.startup's own registry which initializers the manifest declares; some check before running. */
    @SuppressWarnings("unchecked")
    private static void declareToAppInitializer(java.util.List<String> initializers, Context context) {
        if (initializers.isEmpty()) return;
        try {
            Class<?> type = Class.forName("androidx.startup.AppInitializer");
            Object registry = type.getMethod("getInstance", Context.class).invoke(null, context);
            java.util.Set<Object> declared = new java.util.HashSet<>();
            for (String name : initializers) declared.add(Class.forName(name));
            for (java.lang.reflect.Field field : type.getDeclaredFields()) {
                if (!java.util.Set.class.isAssignableFrom(field.getType()) || !field.getName().equals("mDiscovered")) continue;
                field.setAccessible(true);
                ((java.util.Set<Object>) field.get(registry)).addAll(declared);
            }
        } catch (ReflectiveOperationException e) {
            Log.w(TAG, "androidx.startup registry not available: " + e);
        }
    }

    /** What androidx.startup does: an initializer's dependencies first, each class once. */
    private static void runInitializer(Class<?> type, Context context, java.util.Set<Class<?>> done) throws Exception {
        if (!done.add(type)) return;
        Object initializer = type.getDeclaredConstructor().newInstance();
        Object dependencies = type.getMethod("dependencies").invoke(initializer);
        if (dependencies instanceof java.util.List<?>) {
            for (Object dependency : (java.util.List<?>) dependencies) runInitializer((Class<?>) dependency, context, done);
        }
        type.getMethod("create", Context.class).invoke(initializer, context);
    }

    private static void runWaylandLoop(Activity first, WaylandWindow window) {
        Handler mainHandler = new Handler(Looper.getMainLooper());
        Runnable frameTick = new Runnable() {
            @Override
            public void run() {
                if (window.isClosed() || sStack.isEmpty()) {
                    Looper.getMainLooper().quitSafely();
                    return;
                }
                Activity top = sStack.get(sStack.size() - 1);
                if (top != window.getActivity()) {
                    window.show(top);
                    top.setRavenInvalidateCallback(window::markDirty);
                }
                window.pollAndDispatchNativeEvents();
                try {
                    window.renderIfDirty();
                } catch (RuntimeException e) {
                    Log.e(TAG, "Drawing " + top.getClass().getName() + " failed: " + e);
                    e.printStackTrace();
                }
                mainHandler.postDelayed(this, 16); // ~60 FPS frame/event pump
            }
        };
        if (!window.isNativeWayland()) return;
        mainHandler.post(frameTick);
        Looper.loop();
    }

    /**
     * Automated Phase 2 verification sequence:
     * renders initial frame, checks non-blank pixels, clicks the first Button, verifies pixels & text changed,
     * resizes the window (412x720 -> 800x600), and re-renders cleanly.
     */
    private static void runUiSmokeSequence(Activity activity, WaylandWindow window) {
        window.renderIfDirty();
        int[] frame1 = window.getFramebuffer().getRawArgbPixels().clone();
        long nonBackdrop1 = countNonBackdrop(frame1, 0xFFF8FAFC);
        Log.i(TAG, "UI_SMOKE frame1=" + window.getWidth() + "x" + window.getHeight() + " nonBackdropPixels=" + nonBackdrop1);

        Button btn = findFirstButton(activity.getContentView());
        if (btn != null) {
            float cx = btn.getLeft() + btn.getWidth() / 2f;
            float cy = btn.getTop() + btn.getHeight() / 2f;
            Log.i(TAG, "UI_SMOKE clicking Button '" + btn.getText() + "' at (" + cx + "," + cy + ")");
            window.injectClick(cx, cy);
            int[] frame2 = window.getFramebuffer().getRawArgbPixels().clone();
            boolean pixelsChanged = !Arrays.equals(frame1, frame2);
            TextView tv = findFirstNonButtonTextView(activity.getContentView());
            Log.i(TAG, "UI_SMOKE afterClick text='" + (tv != null ? tv.getText() : "") + "' pixelsChanged=" + pixelsChanged);
        }

        window.resize(800, 600);
        window.renderIfDirty();
        long nonBackdropResize = countNonBackdrop(window.getFramebuffer().getRawArgbPixels(), 0xFFF8FAFC);
        Log.i(TAG, "UI_SMOKE resized=" + window.getWidth() + "x" + window.getHeight() + " nonBackdropPixels=" + nonBackdropResize);
        activity.finish();
    }

    private static long countNonBackdrop(int[] pixels, int backdrop) {
        long n = 0;
        for (int p : pixels) {
            if (p != backdrop) n++;
        }
        return n;
    }

    private static Button findFirstButton(View v) {
        if (v instanceof Button b) return b;
        if (v instanceof ViewGroup vg) {
            for (int i = 0; i < vg.getChildCount(); i++) {
                Button found = findFirstButton(vg.getChildAt(i));
                if (found != null) return found;
            }
        }
        return null;
    }

    private static TextView findFirstNonButtonTextView(View v) {
        if (v instanceof TextView tv && !(v instanceof Button)) return tv;
        if (v instanceof ViewGroup vg) {
            for (int i = 0; i < vg.getChildCount(); i++) {
                TextView found = findFirstNonButtonTextView(vg.getChildAt(i));
                if (found != null) return found;
            }
        }
        return null;
    }
}
