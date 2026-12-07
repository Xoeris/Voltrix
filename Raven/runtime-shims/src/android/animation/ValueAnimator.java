package android.animation;

/** Headless ValueAnimator; behaviour lives in RavenValueAnimator (it must name SDK nested types the shim would hide). */
public class ValueAnimator extends com.xoeris.raven.res.RavenValueAnimator {
    public static final int RESTART = 1, REVERSE = 2, INFINITE = -1;

    public ValueAnimator() { }

    public static ValueAnimator ofFloat(float... values) { ValueAnimator a = new ValueAnimator(); a.setFloatValues(values); return a; }
    public static ValueAnimator ofInt(int... values) { ValueAnimator a = new ValueAnimator(); a.setIntValues(values); return a; }
    public static ValueAnimator ofArgb(int... values) { return ofInt(values); }
}
