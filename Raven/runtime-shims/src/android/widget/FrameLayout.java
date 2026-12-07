package android.widget;

import android.content.Context;
import android.util.AttributeSet;
import android.view.ViewGroup;
import com.xoeris.raven.runtime.FrameBox;

public class FrameLayout extends com.xoeris.raven.gen.FrameLayoutBase {
    public static class LayoutParams extends ViewGroup.MarginLayoutParams {
        public static final int UNSPECIFIED_GRAVITY = -1;
        public int gravity = UNSPECIFIED_GRAVITY;

        public LayoutParams(int width, int height) { super(width, height); }
        public LayoutParams(int width, int height, int gravity) { super(width, height); this.gravity = gravity; }
        public LayoutParams(ViewGroup.LayoutParams source) { super(source); }
        public LayoutParams(ViewGroup.MarginLayoutParams source) { super(source); }
        public LayoutParams(LayoutParams source) { super((ViewGroup.MarginLayoutParams) source); gravity = source.gravity; }

        public LayoutParams(Context context, AttributeSet attrs) {
            super(context, attrs);
            android.content.res.TypedArray a = context.obtainStyledAttributes(attrs, new int[] {0x010100b3}); // layout_gravity
            gravity = a.getInt(0, UNSPECIFIED_GRAVITY);
            a.recycle();
        }
    }

    public FrameLayout(Context context) { super(context); }
    public FrameLayout(Context context, AttributeSet attrs) { this(context); }
    public FrameLayout(Context context, AttributeSet attrs, int defStyleAttr) { this(context); }
    public FrameLayout(Context context, AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    @Override
    public LayoutParams generateLayoutParams(AttributeSet attrs) { return new LayoutParams(getContext(), attrs); }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int[] size = FrameBox.measure(this, widthMeasureSpec, heightMeasureSpec);
        setMeasuredDimension(size[0], size[1]);
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        FrameBox.layout(this, r - l, b - t, p -> p instanceof LayoutParams ? ((LayoutParams) p).gravity : -1);
    }
}
