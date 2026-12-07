package android.view;

import android.content.Context;

/** Platform gesture constants at the 1.0-density baseline this runtime reports. */
public class ViewConfiguration extends com.xoeris.raven.gen.ViewConfigurationBase {
    private static final ViewConfiguration INSTANCE = new ViewConfiguration();

    public ViewConfiguration() { }
    public static ViewConfiguration get(Context context) { return INSTANCE; }

    public static int getTapTimeout() { return 100; }
    public static int getPressedStateDuration() { return 64; }
    public static int getLongPressTimeout() { return 500; }
    public static int getKeyRepeatTimeout() { return 500; }
    public static int getKeyRepeatDelay() { return 50; }
    public static int getDoubleTapTimeout() { return 300; }
    public static int getJumpTapTimeout() { return 500; }
    public static long getZoomControlsTimeout() { return 3000; }
    public static int getScrollBarSize() { return 4; }
    public static int getScrollBarFadeDuration() { return 250; }
    public static int getScrollDefaultDelay() { return 300; }
    public static int getEdgeSlop() { return 12; }
    public static int getFadingEdgeLength() { return 12; }
    public static float getScrollFriction() { return 0.015f; }
    public static long getDefaultActionModeHideDuration() { return 2000; }

    public int getScaledScrollBarSize() { return 4; }
    public int getScaledFadingEdgeLength() { return 12; }
    public int getScaledEdgeSlop() { return 12; }
    public int getScaledTouchSlop() { return 8; }
    public int getScaledPagingTouchSlop() { return 16; }
    public int getScaledDoubleTapSlop() { return 100; }
    public int getScaledWindowTouchSlop() { return 16; }
    public int getScaledMinimumFlingVelocity() { return 50; }
    public int getScaledMaximumFlingVelocity() { return 8000; }
    public int getScaledMaximumDrawingCacheSize() { return 480 * 800 * 4; }
    public int getScaledOverscrollDistance() { return 0; }
    public int getScaledOverflingDistance() { return 6; }
    public float getScaledVerticalScrollFactor() { return 64f; }
    public float getScaledHorizontalScrollFactor() { return 64f; }
    public int getScaledHoverSlop() { return 4; }
    public boolean hasPermanentMenuKey() { return false; }
    public boolean shouldShowMenuShortcutsWhenKeyboardPresent() { return false; }
}
