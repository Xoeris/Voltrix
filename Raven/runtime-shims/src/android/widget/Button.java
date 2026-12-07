package android.widget;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.graphics.Typeface;
import android.view.Gravity;

public class Button extends com.xoeris.raven.gen.ButtonBase {
    private static final int NORMAL_BG = 0xFF3B82F6;
    private static final int PRESSED_BG = 0xFF2563EB;

    public Button(Context context, android.util.AttributeSet attrs) { this(context); }
    public Button(Context context, android.util.AttributeSet attrs, int defStyleAttr) { this(context); }
    public Button(Context context, android.util.AttributeSet attrs, int defStyleAttr, int defStyleRes) { this(context); }

    public Button(Context context) {
        super(context);
        setTextColor(0xFFFFFFFF);
        setTextSize(16f);
        setTypeface(Typeface.DEFAULT_BOLD);
        setGravity(Gravity.CENTER);
        setPadding(28, 16, 28, 16);
    }

    @Override
    protected void onDraw(Canvas canvas) {
        Paint bg = new Paint();
        bg.setColor(isPressed() ? PRESSED_BG : NORMAL_BG);
        bg.setAntiAlias(true);
        canvas.drawRoundRect(new RectF(0, 0, getWidth(), getHeight()), 12f, 12f, bg);
        super.onDraw(canvas);
    }
}
