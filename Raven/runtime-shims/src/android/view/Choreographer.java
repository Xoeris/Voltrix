package android.view;

import android.os.Handler;
import android.os.Looper;
import java.util.HashMap;
import java.util.Map;

/** Frame clock on the main looper at 60 Hz (there is no display vsync to follow yet). */
public final class Choreographer extends com.xoeris.raven.gen.ChoreographerBase {
    public interface FrameCallback { void doFrame(long frameTimeNanos); }

    private static final long FRAME_MS = 16;
    private static Choreographer instance;

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final Map<FrameCallback, Runnable> pending = new HashMap<>();

    private Choreographer() { }

    public static synchronized Choreographer getInstance() {
        if (instance == null) instance = new Choreographer();
        return instance;
    }

    public void postFrameCallback(FrameCallback callback) { postFrameCallbackDelayed(callback, 0); }

    public synchronized void postFrameCallbackDelayed(FrameCallback callback, long delayMillis) {
        if (callback == null) throw new IllegalArgumentException("callback must not be null");
        Runnable run = () -> {
            synchronized (this) { pending.remove(callback); }
            callback.doFrame(System.nanoTime());
        };
        pending.put(callback, run);
        handler.postDelayed(run, delayMillis + FRAME_MS);
    }

    public synchronized void removeFrameCallback(FrameCallback callback) {
        Runnable run = pending.remove(callback);
        if (run != null) handler.removeCallbacks(run);
    }
}
