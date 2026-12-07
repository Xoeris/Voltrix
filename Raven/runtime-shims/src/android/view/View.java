package android.view;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;

public class View extends com.xoeris.raven.gen.ViewBase {
    public static final int NO_ID = -1;
    public static final int VISIBLE = 0;
    public static final int INVISIBLE = 4;
    public static final int GONE = 8;

    public interface OnClickListener {
        void onClick(View v);
    }

    public static final class MeasureSpec {
        private static final int MODE_MASK = 0x3 << 30;
        public static final int UNSPECIFIED = 0 << 30;
        public static final int EXACTLY = 1 << 30;
        public static final int AT_MOST = 2 << 30;

        public static int makeMeasureSpec(int size, int mode) {
            return (size & ~MODE_MASK) | (mode & MODE_MASK);
        }

        public static int getMode(int measureSpec) { return measureSpec & MODE_MASK; }
        public static int getSize(int measureSpec) { return measureSpec & ~MODE_MASK; }
    }

    protected final Context context;
    private int id = NO_ID;
    private int visibility = VISIBLE;
    private int left, top, right, bottom;
    private int measuredWidth, measuredHeight;
    protected int paddingLeft, paddingTop, paddingRight, paddingBottom;
    private int backgroundColor = Color.TRANSPARENT;
    private ViewGroup.LayoutParams layoutParams;
    private OnClickListener onClickListener;
    private boolean pressed;
    private Runnable invalidateCallback;

    public View(Context context, android.util.AttributeSet attrs) { this(context); }
    public View(Context context, android.util.AttributeSet attrs, int defStyleAttr) { this(context); }
    public View(Context context, android.util.AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    public View(Context context) {
        this.context = context;
    }

    public Context getContext() { return context; }

    private ViewTreeObserver treeObserver;
    /** The platform class has no public constructor and nothing here dispatches layout yet, so listeners are accepted and never fire. */
    public ViewTreeObserver getViewTreeObserver() {
        if (treeObserver == null) {
            try {
                java.lang.reflect.Constructor<ViewTreeObserver> c = ViewTreeObserver.class.getDeclaredConstructor();
                c.setAccessible(true);
                treeObserver = c.newInstance();
            } catch (ReflectiveOperationException e) {
                throw new IllegalStateException("ViewTreeObserver unavailable", e);
            }
        }
        return treeObserver;
    }
    public android.content.res.Resources getResources() { return context.getResources(); }
    public int getId() { return id; }
    public void setId(int id) { this.id = id; }

    private float alpha = 1f, translationX, translationY, translationZ, scaleX = 1f, scaleY = 1f, rotation, rotationX, rotationY;
    private ViewPropertyAnimator propertyAnimator;

    public float getAlpha() { return alpha; }
    public void setAlpha(float value) { alpha = value; invalidate(); }
    public float getTranslationX() { return translationX; }
    public void setTranslationX(float value) { translationX = value; invalidate(); }
    public float getTranslationY() { return translationY; }
    public void setTranslationY(float value) { translationY = value; invalidate(); }
    public float getTranslationZ() { return translationZ; }
    public void setTranslationZ(float value) { translationZ = value; invalidate(); }
    public float getScaleX() { return scaleX; }
    public void setScaleX(float value) { scaleX = value; invalidate(); }
    public float getScaleY() { return scaleY; }
    public void setScaleY(float value) { scaleY = value; invalidate(); }
    public float getRotation() { return rotation; }
    public void setRotation(float value) { rotation = value; invalidate(); }
    public float getRotationX() { return rotationX; }
    public void setRotationX(float value) { rotationX = value; invalidate(); }
    public float getRotationY() { return rotationY; }
    public void setRotationY(float value) { rotationY = value; invalidate(); }
    public float getX() { return getLeft() + translationX; }
    public void setX(float value) { setTranslationX(value - getLeft()); }
    public float getY() { return getTop() + translationY; }
    public void setY(float value) { setTranslationY(value - getTop()); }

    public synchronized ViewPropertyAnimator animate() {
        if (propertyAnimator == null) propertyAnimator = new ViewPropertyAnimator(this);
        return propertyAnimator;
    }

    public int getVisibility() { return visibility; }
    public void setVisibility(int visibility) { this.visibility = visibility; invalidate(); }

    public int getLeft() { return left; }
    public int getTop() { return top; }
    public int getRight() { return right; }
    public int getBottom() { return bottom; }
    public int getWidth() { return right - left; }
    public int getHeight() { return bottom - top; }
    public int getMeasuredWidth() { return measuredWidth; }
    public int getMeasuredHeight() { return measuredHeight; }

    public void setPadding(int left, int top, int right, int bottom) {
        this.paddingLeft = left;
        this.paddingTop = top;
        this.paddingRight = right;
        this.paddingBottom = bottom;
        invalidate();
    }

    public int getPaddingLeft() { return paddingLeft; }
    public int getPaddingTop() { return paddingTop; }
    public int getPaddingRight() { return paddingRight; }
    public int getPaddingBottom() { return paddingBottom; }

    public void setBackgroundColor(int color) {
        this.backgroundColor = color;
        invalidate();
    }

    public int getBackgroundColor() { return backgroundColor; }

    public ViewGroup.LayoutParams getLayoutParams() { return layoutParams; }
    public void setLayoutParams(ViewGroup.LayoutParams params) { this.layoutParams = params; }

    public void setOnClickListener(OnClickListener l) { this.onClickListener = l; }
    public boolean isPressed() { return pressed; }

    public void setInvalidateCallback(Runnable cb) { this.invalidateCallback = cb; }
    public final Runnable getRavenInvalidateCallback() { return invalidateCallback; }

    public void invalidate() {
        if (invalidateCallback != null) invalidateCallback.run();
    }

    protected void setMeasuredDimension(int width, int height) {
        this.measuredWidth = Math.max(0, width);
        this.measuredHeight = Math.max(0, height);
    }

    public void measure(int widthMeasureSpec, int heightMeasureSpec) {
        onMeasure(widthMeasureSpec, heightMeasureSpec);
    }

    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        int w = resolveSize(paddingLeft + paddingRight, widthMeasureSpec);
        int h = resolveSize(paddingTop + paddingBottom, heightMeasureSpec);
        setMeasuredDimension(w, h);
    }

    public static int resolveSize(int desired, int measureSpec) {
        int mode = MeasureSpec.getMode(measureSpec);
        int size = MeasureSpec.getSize(measureSpec);
        return switch (mode) {
            case MeasureSpec.EXACTLY -> size;
            case MeasureSpec.AT_MOST -> Math.min(desired, size);
            default -> desired;
        };
    }

    public void layout(int l, int t, int r, int b) {
        this.left = l;
        this.top = t;
        this.right = r;
        this.bottom = b;
        onLayout(true, l, t, r, b);
    }

    protected void onLayout(boolean changed, int l, int t, int r, int b) {}

    public void draw(Canvas canvas) {
        if (visibility != VISIBLE) return;
        if (Color.alpha(backgroundColor) != 0) {
            Paint bg = new Paint();
            bg.setColor(backgroundColor);
            canvas.drawRect(0, 0, getWidth(), getHeight(), bg);
        }
        onDraw(canvas);
        dispatchDraw(canvas);
    }

    @Override
    protected void dispatchDraw(Canvas canvas) {}

    protected void onDraw(Canvas canvas) {}

    @SuppressWarnings("unchecked")
    public <T extends View> T findViewById(int id) {
        return id != NO_ID && this.id == id ? (T) this : null;
    }

    public boolean dispatchTouchEvent(MotionEvent event) {
        return onTouchEvent(event);
    }

    public boolean onTouchEvent(MotionEvent event) {
        if (visibility != VISIBLE) return false;
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            if (onClickListener != null) {
                pressed = true;
                invalidate();
                return true;
            }
            return false;
        }
        if (action == MotionEvent.ACTION_UP) {
            boolean wasPressed = pressed;
            pressed = false;
            invalidate();
            if (wasPressed) {
                return performClick();
            }
        } else if (action == MotionEvent.ACTION_CANCEL) {
            pressed = false;
            invalidate();
        }
        return false;
    }

    public boolean performClick() {
        if (onClickListener != null) {
            onClickListener.onClick(this);
            return true;
        }
        return false;
    }
}
