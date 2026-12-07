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

        public LayoutParams(LayoutParams source) { this(source.width, source.height); }

        public LayoutParams(Context context, android.util.AttributeSet attrs) {
            // android:layout_width / layout_height
            android.content.res.TypedArray a = context.obtainStyledAttributes(attrs, new int[] { 0x010100f4, 0x010100f5 });
            width = a.getLayoutDimension(0, WRAP_CONTENT);
            height = a.getLayoutDimension(1, WRAP_CONTENT);
            a.recycle();
        }
    }

    public static class MarginLayoutParams extends LayoutParams {
        public int leftMargin, topMargin, rightMargin, bottomMargin;

        public MarginLayoutParams(int width, int height) {
            super(width, height);
        }

        public MarginLayoutParams(LayoutParams source) { super(source); }

        public MarginLayoutParams(MarginLayoutParams source) {
            super(source);
            setMargins(source.leftMargin, source.topMargin, source.rightMargin, source.bottomMargin);
        }

        public MarginLayoutParams(Context context, android.util.AttributeSet attrs) {
            super(context, attrs);
            // android:layout_margin, layout_marginLeft/Top/Right/Bottom
            android.content.res.TypedArray a = context.obtainStyledAttributes(attrs, new int[] { 0x010100f6, 0x010100f7, 0x010100f8, 0x010100f9, 0x010100fa });
            int all = a.getDimensionPixelSize(0, 0);
            leftMargin = a.getDimensionPixelSize(1, all);
            topMargin = a.getDimensionPixelSize(2, all);
            rightMargin = a.getDimensionPixelSize(3, all);
            bottomMargin = a.getDimensionPixelSize(4, all);
            a.recycle();
        }

        public void setMarginStart(int start) { leftMargin = start; }
        public void setMarginEnd(int end) { rightMargin = end; }
        public int getMarginStart() { return leftMargin; }
        public int getMarginEnd() { return rightMargin; }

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
        if (getRavenInvalidateCallback() != null) child.setInvalidateCallback(getRavenInvalidateCallback());
        invalidate();
    }

    public void addView(View child, LayoutParams params) {
        child.setLayoutParams(params);
        children.add(child);
        if (getRavenInvalidateCallback() != null) child.setInvalidateCallback(getRavenInvalidateCallback());
        invalidate();
    }

    public static int getChildMeasureSpec(int spec, int padding, int childDimension) {
        int mode = View.MeasureSpec.getMode(spec);
        int size = Math.max(0, View.MeasureSpec.getSize(spec) - padding);
        if (childDimension >= 0) return View.MeasureSpec.makeMeasureSpec(childDimension, View.MeasureSpec.EXACTLY);
        if (mode == View.MeasureSpec.UNSPECIFIED) return View.MeasureSpec.makeMeasureSpec(size, View.MeasureSpec.UNSPECIFIED);
        if (childDimension == LayoutParams.MATCH_PARENT && mode == View.MeasureSpec.EXACTLY) {
            return View.MeasureSpec.makeMeasureSpec(size, View.MeasureSpec.EXACTLY);
        }
        return View.MeasureSpec.makeMeasureSpec(size, View.MeasureSpec.AT_MOST);
    }

    @Override
    protected void measureChild(View child, int parentWidthSpec, int parentHeightSpec) {
        LayoutParams params = child.getLayoutParams();
        child.measure(getChildMeasureSpec(parentWidthSpec, paddingLeft + paddingRight, params.width),
                getChildMeasureSpec(parentHeightSpec, paddingTop + paddingBottom, params.height));
    }

    @Override
    protected void measureChildWithMargins(View child, int parentWidthSpec, int widthUsed, int parentHeightSpec, int heightUsed) {
        LayoutParams params = child.getLayoutParams();
        MarginLayoutParams m = params instanceof MarginLayoutParams ? (MarginLayoutParams) params : new MarginLayoutParams(0, 0);
        child.measure(getChildMeasureSpec(parentWidthSpec, paddingLeft + paddingRight + m.leftMargin + m.rightMargin + widthUsed, params.width),
                getChildMeasureSpec(parentHeightSpec, paddingTop + paddingBottom + m.topMargin + m.bottomMargin + heightUsed, params.height));
    }

    @Override
    public LayoutParams generateLayoutParams(android.util.AttributeSet attrs) {
        return new MarginLayoutParams(getContext(), attrs);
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
    protected void dispatchDraw(Canvas canvas) {
        for (View child : children) {
            if (child.getVisibility() == VISIBLE) drawChild(canvas, child, 0);
        }
    }

    @Override
    protected boolean drawChild(Canvas canvas, View child, long drawingTime) {
        canvas.save();
        canvas.translate(child.getLeft(), child.getTop());
        canvas.clipRect(0, 0, child.getWidth(), child.getHeight());
        child.draw(canvas);
        canvas.restore();
        return false;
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
