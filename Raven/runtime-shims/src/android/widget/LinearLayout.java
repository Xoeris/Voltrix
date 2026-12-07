package android.widget;

import android.content.Context;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;

public class LinearLayout extends com.xoeris.raven.gen.LinearLayoutBase {
    public static final int HORIZONTAL = 0;
    public static final int VERTICAL = 1;

    public static class LayoutParams extends ViewGroup.MarginLayoutParams {
        public float weight;
        public int gravity = -1;

        public LayoutParams(int width, int height) {
            super(width, height);
        }

        public LayoutParams(ViewGroup.LayoutParams source) { super(source); }
        public LayoutParams(ViewGroup.MarginLayoutParams source) { super(source); }
        public LayoutParams(LayoutParams source) { super((ViewGroup.MarginLayoutParams) source); weight = source.weight; gravity = source.gravity; }
        public LayoutParams(Context context, android.util.AttributeSet attrs) { super(context, attrs); }

        public LayoutParams(int width, int height, float weight) {
            super(width, height);
            this.weight = weight;
        }
    }

    private int orientation = HORIZONTAL;
    private int gravity = Gravity.LEFT | Gravity.TOP;

    public LinearLayout(Context context, android.util.AttributeSet attrs) { this(context); }
    public LinearLayout(Context context, android.util.AttributeSet attrs, int defStyleAttr) { this(context); }
    public LinearLayout(Context context, android.util.AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    public LinearLayout(Context context) {
        super(context);
    }

    @Override
    public LayoutParams generateLayoutParams(android.util.AttributeSet attrs) {
        LayoutParams params = new LayoutParams(getContext(), attrs);
        android.content.res.TypedArray a = getContext().obtainStyledAttributes(attrs, new int[] {0x010100b3}); // layout_gravity
        params.gravity = a.getInt(0, -1);
        a.recycle();
        a = getContext().obtainStyledAttributes(attrs, new int[] {0x01010181}); // layout_weight
        params.weight = a.getFloat(0, 0f);
        a.recycle();
        return params;
    }

    public int getOrientation() { return orientation; }
    public void setOrientation(int orientation) { this.orientation = orientation; invalidate(); }

    public int getGravity() { return gravity; }
    public void setGravity(int gravity) { this.gravity = gravity; invalidate(); }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int maxW = MeasureSpec.getSize(widthMeasureSpec);
        int maxH = MeasureSpec.getSize(heightMeasureSpec);
        int availW = Math.max(0, maxW - paddingLeft - paddingRight);
        int availH = Math.max(0, maxH - paddingTop - paddingBottom);

        int totalW = 0;
        int totalH = 0;

        for (View child : children) {
            if (child.getVisibility() == GONE) continue;
            ViewGroup.LayoutParams lp = child.getLayoutParams();
            int cwSpec = makeChildSpec(lp != null ? lp.width : LayoutParams.WRAP_CONTENT, availW);
            int chSpec = makeChildSpec(lp != null ? lp.height : LayoutParams.WRAP_CONTENT, availH);
            child.measure(cwSpec, chSpec);

            int ml = lp instanceof MarginLayoutParams m ? m.leftMargin : 0;
            int mt = lp instanceof MarginLayoutParams m ? m.topMargin : 0;
            int mr = lp instanceof MarginLayoutParams m ? m.rightMargin : 0;
            int mb = lp instanceof MarginLayoutParams m ? m.bottomMargin : 0;

            if (orientation == VERTICAL) {
                totalW = Math.max(totalW, child.getMeasuredWidth() + ml + mr);
                totalH += child.getMeasuredHeight() + mt + mb;
            } else {
                totalW += child.getMeasuredWidth() + ml + mr;
                totalH = Math.max(totalH, child.getMeasuredHeight() + mt + mb);
            }
        }

        setMeasuredDimension(
                resolveSize(totalW + paddingLeft + paddingRight, widthMeasureSpec),
                resolveSize(totalH + paddingTop + paddingBottom, heightMeasureSpec));
    }

    private static int makeChildSpec(int lpSize, int available) {
        if (lpSize == LayoutParams.MATCH_PARENT) {
            return MeasureSpec.makeMeasureSpec(available, MeasureSpec.EXACTLY);
        }
        if (lpSize == LayoutParams.WRAP_CONTENT) {
            return MeasureSpec.makeMeasureSpec(available, MeasureSpec.AT_MOST);
        }
        return MeasureSpec.makeMeasureSpec(Math.max(0, lpSize), MeasureSpec.EXACTLY);
    }

    @Override
    protected void onLayout(boolean changed, int l, int t, int r, int b) {
        int contentW = getWidth() - paddingLeft - paddingRight;
        int contentH = getHeight() - paddingTop - paddingBottom;

        if (orientation == VERTICAL) {
            int totalChildrenH = 0;
            for (View child : children) {
                if (child.getVisibility() == GONE) continue;
                int mt = child.getLayoutParams() instanceof MarginLayoutParams m ? m.topMargin : 0;
                int mb = child.getLayoutParams() instanceof MarginLayoutParams m ? m.bottomMargin : 0;
                totalChildrenH += child.getMeasuredHeight() + mt + mb;
            }

            int y = paddingTop;
            if ((gravity & Gravity.CENTER_VERTICAL) == Gravity.CENTER_VERTICAL) {
                y = paddingTop + Math.max(0, (contentH - totalChildrenH) / 2);
            }

            for (View child : children) {
                if (child.getVisibility() == GONE) continue;
                int ml = child.getLayoutParams() instanceof MarginLayoutParams m ? m.leftMargin : 0;
                int mt = child.getLayoutParams() instanceof MarginLayoutParams m ? m.topMargin : 0;
                int mb = child.getLayoutParams() instanceof MarginLayoutParams m ? m.bottomMargin : 0;
                int cw = child.getMeasuredWidth();
                int ch = child.getMeasuredHeight();
                int x = paddingLeft + ml;
                if ((gravity & Gravity.CENTER_HORIZONTAL) == Gravity.CENTER_HORIZONTAL) {
                    x = paddingLeft + Math.max(0, (contentW - cw) / 2);
                }
                y += mt;
                child.layout(x, y, x + cw, y + ch);
                y += ch + mb;
            }
        } else {
            int x = paddingLeft;
            for (View child : children) {
                if (child.getVisibility() == GONE) continue;
                int ml = child.getLayoutParams() instanceof MarginLayoutParams m ? m.leftMargin : 0;
                int mt = child.getLayoutParams() instanceof MarginLayoutParams m ? m.topMargin : 0;
                int mr = child.getLayoutParams() instanceof MarginLayoutParams m ? m.rightMargin : 0;
                int cw = child.getMeasuredWidth();
                int ch = child.getMeasuredHeight();
                x += ml;
                child.layout(x, paddingTop + mt, x + cw, paddingTop + mt + ch);
                x += cw + mr;
            }
        }
    }
}
