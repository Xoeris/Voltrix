package android.os;

public class Handler extends com.xoeris.raven.gen.HandlerBase {
    private final Looper looper;
    private final MessageQueue queue;
    private Callback callback;

    public interface Callback { boolean handleMessage(Message msg); }

    public Handler(Callback callback) { this(); this.callback = callback; }
    public Handler(Looper looper, Callback callback) { this(looper); this.callback = callback; }

    public Handler() {
        Looper l = Looper.myLooper();
        if (l == null) {
            l = Looper.getMainLooper();
        }
        if (l == null) {
            throw new RuntimeException("Can't create handler inside thread that has not called Looper.prepare()");
        }
        this.looper = l;
        this.queue = l.getQueue();
    }

    public Handler(Looper looper) {
        if (looper == null) throw new NullPointerException("looper");
        this.looper = looper;
        this.queue = looper.getQueue();
    }

    /** Hidden on Android, reached by reflection from androidx. There are no vsync barriers here, so every handler is "async". */
    public Handler(Looper looper, Callback callback, boolean async) { this(looper, callback); }

    public static Handler createAsync(Looper looper) { return new Handler(looper); }
    public static Handler createAsync(Looper looper, Callback callback) { return new Handler(looper, callback); }

    public Looper getLooper() { return looper; }

    public void handleMessage(Message msg) {}

    public void dispatchMessage(Message msg) {
        if (msg.callback != null) {
            msg.callback.run();
        } else if (callback == null || !callback.handleMessage(msg)) {
            handleMessage(msg);
        }
    }

    public final boolean post(Runnable r) {
        return sendMessageDelayed(Message.obtain(this, r), 0);
    }

    public final boolean postDelayed(Runnable r, long delayMillis) {
        return sendMessageDelayed(Message.obtain(this, r), delayMillis);
    }

    public final boolean sendEmptyMessage(int what) {
        return sendEmptyMessageDelayed(what, 0);
    }

    public final boolean sendEmptyMessageDelayed(int what, long delayMillis) {
        return sendMessageDelayed(Message.obtain(this, what), delayMillis);
    }

    public final boolean sendMessage(Message msg) {
        return sendMessageDelayed(msg, 0);
    }

    public final boolean sendMessageDelayed(Message msg, long delayMillis) {
        if (delayMillis < 0) delayMillis = 0;
        msg.target = this;
        return queue.enqueueMessage(msg, System.currentTimeMillis() + delayMillis);
    }

    public final void removeCallbacks(Runnable r) {
        queue.removeCallbacks(this, r);
    }

    public final void removeMessages(int what) {
        queue.removeMessages(this, what);
    }
}
