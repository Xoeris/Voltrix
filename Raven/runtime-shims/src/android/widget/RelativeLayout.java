package android.widget;

import android.content.Context;
import android.util.AttributeSet;
import android.view.ViewGroup;
import com.xoeris.raven.runtime.FrameBox;

/** Places children by the rules that refer to the parent; rules relative to siblings are not applied yet. */
public class RelativeLayout extends com.xoeris.raven.gen.RelativeLayoutBase {
    public static final int TRUE = -1;

    public static class LayoutParams extends ViewGroup.MarginLayoutParams {
        private final int[] rules = new int[22];

        public LayoutParams(int width, int height) { super(width, height); }
        public LayoutParams(ViewGroup.LayoutParams source) { super(source); }
        public LayoutParams(ViewGroup.MarginLayoutParams source) { super(source); }

        public LayoutParams(Context context, AttributeSet attrs) {
            super(context, attrs);
            // alignParent Left, Top, Right, Bottom, then centerInParent, centerHorizontal, centerVertical: verbs 9..15.
            int[] ids = {0x0101018b, 0x0101018c, 0x0101018d, 0x0101018e, 0x0101018f, 0x01010190, 0x01010191};
            android.content.res.TypedArray a = context.obtainStyledAttributes(attrs, ids);
            for (int i = 0; i < ids.length; i++) if (a.getBoolean(i, false)) rules[9 + i] = TRUE;
            a.recycle();
        }

        public void addRule(int verb) { addRule(verb, TRUE); }
        public void addRule(int verb, int subject) { if (verb >= 0 && verb < rules.length) rules[verb] = subject; }
        public void removeRule(int verb) { addRule(verb, 0); }
        public int getRule(int verb) { return verb >= 0 && verb < rules.length ? rules[verb] : 0; }
        public int[] getRules() { return rules; }

        int gravity() {
            int x = rules[13] != 0 || rules[14] != 0 ? 0x01 : rules[11] != 0 || rules[21] != 0 ? 0x05 : 0x03;
            int y = rules[13] != 0 || rules[15] != 0 ? 0x10 : rules[12] != 0 ? 0x50 : 0x30;
            return x | y;
        }
    }

    public RelativeLayout(Context context) { super(context); }
    public RelativeLayout(Context context, AttributeSet attrs) { this(context); }
    public RelativeLayout(Context context, AttributeSet attrs, int defStyleAttr) { this(context); }
    public RelativeLayout(Context context, AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    @Override
    public LayoutParams generateLayoutParams(AttributeSet attrs) { return new LayoutParams(getContext(), attrs); }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int[] size = FrameBox.measure(this, widthMeasureSpec, heightMeasureSpec);
        setMeasuredDimension(size[0], size[1]);
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        FrameBox.layout(this, r - l, b - t, p -> p instanceof LayoutParams ? ((LayoutParams) p).gravity() : -1);
    }
}
