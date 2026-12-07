package android.widget;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.view.Gravity;
import android.view.View;

public class TextView extends com.xoeris.raven.gen.TextViewBase {
    protected final android.text.TextPaint textPaint = new android.text.TextPaint();
    private CharSequence text = "";
    private int gravity = Gravity.LEFT | Gravity.TOP;

    public TextView(Context context, android.util.AttributeSet attrs) { this(context); }
    public TextView(Context context, android.util.AttributeSet attrs, int defStyleAttr) { this(context); }
    public TextView(Context context, android.util.AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    public TextView(Context context) {
        super(context);
        textPaint.setColor(0xFF1F242D);
        textPaint.setTextSize(18f);
        textPaint.setAntiAlias(true);
        setPadding(12, 8, 12, 8);
    }

    public CharSequence getText() { return text; }
    public android.text.TextPaint getPaint() { return textPaint; }
    public float getTextSize() { return textPaint.getTextSize(); }
    public Typeface getTypeface() { return textPaint.getTypeface(); }
    public int getGravity() { return gravity; }
    public int getCurrentTextColor() { return textPaint.getColor(); }
    public void setTextSize(int unit, float size) { setTextSize(android.util.TypedValue.applyDimension(unit, size, getResources().getDisplayMetrics())); }

    public void setText(CharSequence text) {
        this.text = text != null ? text : "";
        invalidate();
    }

    public void setText(int resId) {
        setText(context != null && context.getResources() != null
                ? context.getResources().getString(resId)
                : ("@0x" + Integer.toHexString(resId)));
    }

    public void setTextSize(float sizeSp) {
        textPaint.setTextSize(sizeSp);
        invalidate();
    }

    public void setTextColor(int color) {
        textPaint.setColor(color);
        invalidate();
    }

    public void setTypeface(Typeface tf) {
        textPaint.setTypeface(tf);
        invalidate();
    }

    public void setGravity(int gravity) {
        this.gravity = gravity;
        invalidate();
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        String s = text.toString();
        int textW = (int) Math.ceil(textPaint.measureText(s));
        int textH = (int) Math.ceil(-textPaint.ascent() + textPaint.descent());
        setMeasuredDimension(
                resolveSize(textW + paddingLeft + paddingRight, widthMeasureSpec),
                resolveSize(textH + paddingTop + paddingBottom, heightMeasureSpec));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        String s = text.toString();
        if (s == null || s.isEmpty()) return;

        float textW = textPaint.measureText(s);
        float textH = -textPaint.ascent() + textPaint.descent();
        float x = paddingLeft;
        if ((gravity & Gravity.CENTER_HORIZONTAL) == Gravity.CENTER_HORIZONTAL) {
            x = (getWidth() - textW) / 2f;
        }
        float y = paddingTop - textPaint.ascent();
        if ((gravity & Gravity.CENTER_VERTICAL) == Gravity.CENTER_VERTICAL) {
            y = (getHeight() - textH) / 2f - textPaint.ascent();
        }
        canvas.drawText(s, x, y, textPaint);
    }

    private android.text.InputFilter[] filters = new android.text.InputFilter[0];

    public android.text.InputFilter[] getFilters() { return filters; }

    public void setFilters(android.text.InputFilter[] value) {
        if (value == null) throw new IllegalArgumentException();
        filters = value;
    }
}
