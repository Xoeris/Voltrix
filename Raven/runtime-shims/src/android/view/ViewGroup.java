package android.view;

import android.content.Context;
import android.graphics.Canvas;

import java.util.ArrayList;
import java.util.List;

public abstract class ViewGroup extends com.xoeris.raven.gen.ViewGroupBase {
    public static class LayoutParams {
        public static final int MATCH_PARENT = -1;
        public static final int WRAP_CONTENT = -2;

        public int width;
        public int height;

        public LayoutParams(int width, int height) {
            this.width = width;
            this.height = height;
        }
    }

    public static class MarginLayoutParams extends LayoutParams {
        public int leftMargin, topMargin, rightMargin, bottomMargin;

        public MarginLayoutParams(int width, int height) {
            super(width, height);
        }

        public void setMargins(int l, int t, int r, int b) {
            leftMargin = l;
            topMargin = t;
            rightMargin = r;
            bottomMargin = b;
        }
    }

    protected final List<View> children = new ArrayList<>();
    private View touchTarget;

    public ViewGroup(Context context, android.util.AttributeSet attrs) { this(context); }
    public ViewGroup(Context context, android.util.AttributeSet attrs, int defStyleAttr) { this(context); }
    public ViewGroup(Context context, android.util.AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    public ViewGroup(Context context) {
        super(context);
    }

    public void addView(View child) {
        if (child.getLayoutParams() == null) {
            child.setLayoutParams(new LayoutParams(LayoutParams.WRAP_CONTENT, LayoutParams.WRAP_CONTENT));
        }
        children.add(child);
        invalidate();
    }

    public void addView(View child, LayoutParams params) {
        child.setLayoutParams(params);
        children.add(child);
        invalidate();
    }

    public int getChildCount() { return children.size(); }
    public View getChildAt(int index) { return children.get(index); }

    @Override
    public void setInvalidateCallback(Runnable cb) {
        super.setInvalidateCallback(cb);
        for (View c : children) {
            c.setInvalidateCallback(cb);
        }
    }

    @Override
    public void draw(Canvas canvas) {
        super.draw(canvas);
        if (getVisibility() != VISIBLE) return;
        for (View child : children) {
            if (child.getVisibility() != VISIBLE) continue;
            canvas.save();
            canvas.translate(child.getLeft(), child.getTop());
            canvas.clipRect(0, 0, child.getWidth(), child.getHeight());
            child.draw(canvas);
            canvas.restore();
        }
    }

    @Override
    @SuppressWarnings("unchecked")
    public <T extends View> T findViewById(int id) {
        if (id != NO_ID && getId() == id) return (T) this;
        for (View child : children) {
            T found = child.findViewById(id);
            if (found != null) return found;
        }
        return null;
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent event) {
        int action = event.getActionMasked();
        float x = event.getX();
        float y = event.getY();

        if (action == MotionEvent.ACTION_DOWN) {
            touchTarget = null;
            for (int i = children.size() - 1; i >= 0; i--) {
                View child = children.get(i);
                if (child.getVisibility() != VISIBLE) continue;
                if (x >= child.getLeft() && x < child.getRight() && y >= child.getTop() && y < child.getBottom()) {
                    MotionEvent childEv = MotionEvent.obtain(action, x - child.getLeft(), y - child.getTop());
                    if (child.dispatchTouchEvent(childEv)) {
                        touchTarget = child;
                        return true;
                    }
                }
            }
            return onTouchEvent(event);
        }

        if (touchTarget != null) {
            MotionEvent childEv = MotionEvent.obtain(action, x - touchTarget.getLeft(), y - touchTarget.getTop());
            boolean handled = touchTarget.dispatchTouchEvent(childEv);
            if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
                touchTarget = null;
            }
            return handled;
        }

        return onTouchEvent(event);
    }
}
