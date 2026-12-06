package android.os;

public final class Looper extends com.xoeris.raven.gen.LooperBase {
    private static final ThreadLocal<Looper> THREAD_LOCAL = new ThreadLocal<>();
    private static volatile Looper mainLooper;

    private final MessageQueue queue = new MessageQueue();
    private final Thread thread;

    private Looper() {
        this.thread = Thread.currentThread();
    }

    public static void prepare() {
        if (THREAD_LOCAL.get() != null) {
            throw new RuntimeException("Only one Looper may be created per thread");
        }
        THREAD_LOCAL.set(new Looper());
    }

    public static void prepareMainLooper() {
        prepare();
        synchronized (Looper.class) {
            if (mainLooper != null) {
                throw new IllegalStateException("Main looper already prepared");
            }
            mainLooper = myLooper();
        }
    }

    public static Looper getMainLooper() {
        return mainLooper;
    }

    public static Looper myLooper() {
        return THREAD_LOCAL.get();
    }

    public static void loop() {
        Looper me = myLooper();
        if (me == null) {
            throw new RuntimeException("No Looper; Looper.prepare() wasn't called on this thread.");
        }
        MessageQueue q = me.queue;
        while (true) {
            Message msg = q.next();
            if (msg == null) {
                return;
            }
            if (msg.target != null) {
                msg.target.dispatchMessage(msg);
            } else if (msg.callback != null) {
                msg.callback.run();
            }
        }
    }

    public MessageQueue getQueue() { return queue; }
    public Thread getThread() { return thread; }
    public boolean isCurrentThread() { return Thread.currentThread() == thread; }
    public void quit() { queue.quit(false); }
    public void quitSafely() { queue.quit(true); }
}
