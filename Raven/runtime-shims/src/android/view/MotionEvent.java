package android.view;

public final class MotionEvent extends com.xoeris.raven.gen.MotionEventBase {
    public static final int ACTION_DOWN = 0;
    public static final int ACTION_UP = 1;
    public static final int ACTION_MOVE = 2;
    public static final int ACTION_CANCEL = 3;

    private final int action;
    private final float x;
    private final float y;

    private MotionEvent(int action, float x, float y) {
        this.action = action;
        this.x = x;
        this.y = y;
    }

    public static MotionEvent obtain(int action, float x, float y) {
        return new MotionEvent(action, x, y);
    }

    public int getAction() { return action; }
    public int getActionMasked() { return action & 0xFF; }
    public float getX() { return x; }
    public float getY() { return y; }
}
