package android.graphics;

public final class Rect extends com.xoeris.raven.gen.RectBase {
    public int left, top, right, bottom;

    public Rect() {}
    public Rect(Rect r) { if (r != null) { left = r.left; top = r.top; right = r.right; bottom = r.bottom; } }
    public Rect(int left, int top, int right, int bottom) {
        this.left = left;
        this.top = top;
        this.right = right;
        this.bottom = bottom;
    }

    public int width() { return right - left; }
    public int height() { return bottom - top; }
    public boolean contains(int x, int y) { return x >= left && x < right && y >= top && y < bottom; }
}
