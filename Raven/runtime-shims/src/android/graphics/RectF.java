package android.graphics;

public final class RectF extends com.xoeris.raven.gen.RectFBase {
    public float left, top, right, bottom;

    public RectF() {}
    public RectF(RectF r) { if (r != null) { left = r.left; top = r.top; right = r.right; bottom = r.bottom; } }
    public RectF(Rect r) { if (r != null) { left = r.left; top = r.top; right = r.right; bottom = r.bottom; } }
    public RectF(float left, float top, float right, float bottom) {
        this.left = left;
        this.top = top;
        this.right = right;
        this.bottom = bottom;
    }

    public float width() { return right - left; }
    public float height() { return bottom - top; }
}
