package android.os;

public final class Message extends com.xoeris.raven.gen.MessageBase {
    public int what;
    public int arg1;
    public int arg2;
    public Object obj;
    Handler target;
    Runnable callback;
    long when;
    long seq;

    public Message() {}

    public static Message obtain() {
        return new Message();
    }

    public static Message obtain(Handler h) {
        Message m = new Message();
        m.target = h;
        return m;
    }

    public static Message obtain(Handler h, int what) {
        Message m = new Message();
        m.target = h;
        m.what = what;
        return m;
    }

    public static Message obtain(Handler h, Runnable callback) {
        Message m = new Message();
        m.target = h;
        m.callback = callback;
        return m;
    }

    public Handler getTarget() { return target; }
    public Runnable getCallback() { return callback; }
}
