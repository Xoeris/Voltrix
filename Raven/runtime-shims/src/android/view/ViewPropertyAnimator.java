package android.view;

import android.animation.Animator;
import android.animation.TimeInterpolator;
import android.os.Handler;
import android.os.Looper;
import java.util.ArrayList;
import java.util.List;

/** Runs a view's property animations on the main looper, one batch per start, about sixty steps a second. */
public class ViewPropertyAnimator {
    private interface Getter { float get(); }
    private interface Setter { void set(float value); }

    private static final class Change {
        final String name;
        final Getter getter;
        final Setter setter;
        final float value;
        final boolean relative;
        float from, to;

        Change(String name, Getter getter, Setter setter, float value, boolean relative) {
            this.name = name; this.getter = getter; this.setter = setter; this.value = value; this.relative = relative;
        }
    }

    private final View view;
    private final Handler handler = new Handler(Looper.getMainLooper());
    private final List<Change> pending = new ArrayList<>();
    private final List<Runnable> running = new ArrayList<>();
    private long duration = 300, startDelay;
    private TimeInterpolator interpolator;
    private Animator.AnimatorListener listener;
    private Runnable startAction, endAction;
    private Runnable scheduled;

    ViewPropertyAnimator(View view) { this.view = view; }

    private ViewPropertyAnimator add(String name, Getter getter, Setter setter, float value, boolean relative) {
        pending.removeIf(change -> change.name.equals(name));
        pending.add(new Change(name, getter, setter, value, relative));
        if (scheduled == null) {
            // As on Android, setting a property starts the animation even without a call to start().
            scheduled = this::start;
            handler.post(scheduled);
        }
        return this;
    }

    public ViewPropertyAnimator alpha(float v) { return add("alpha", view::getAlpha, view::setAlpha, v, false); }
    public ViewPropertyAnimator alphaBy(float v) { return add("alpha", view::getAlpha, view::setAlpha, v, true); }
    public ViewPropertyAnimator translationX(float v) { return add("tx", view::getTranslationX, view::setTranslationX, v, false); }
    public ViewPropertyAnimator translationXBy(float v) { return add("tx", view::getTranslationX, view::setTranslationX, v, true); }
    public ViewPropertyAnimator translationY(float v) { return add("ty", view::getTranslationY, view::setTranslationY, v, false); }
    public ViewPropertyAnimator translationYBy(float v) { return add("ty", view::getTranslationY, view::setTranslationY, v, true); }
    public ViewPropertyAnimator translationZ(float v) { return add("tz", view::getTranslationZ, view::setTranslationZ, v, false); }
    public ViewPropertyAnimator scaleX(float v) { return add("sx", view::getScaleX, view::setScaleX, v, false); }
    public ViewPropertyAnimator scaleXBy(float v) { return add("sx", view::getScaleX, view::setScaleX, v, true); }
    public ViewPropertyAnimator scaleY(float v) { return add("sy", view::getScaleY, view::setScaleY, v, false); }
    public ViewPropertyAnimator scaleYBy(float v) { return add("sy", view::getScaleY, view::setScaleY, v, true); }
    public ViewPropertyAnimator rotation(float v) { return add("r", view::getRotation, view::setRotation, v, false); }
    public ViewPropertyAnimator rotationBy(float v) { return add("r", view::getRotation, view::setRotation, v, true); }
    public ViewPropertyAnimator rotationX(float v) { return add("rx", view::getRotationX, view::setRotationX, v, false); }
    public ViewPropertyAnimator rotationY(float v) { return add("ry", view::getRotationY, view::setRotationY, v, false); }
    public ViewPropertyAnimator x(float v) { return add("tx", view::getX, view::setX, v, false); }
    public ViewPropertyAnimator y(float v) { return add("ty", view::getY, view::setY, v, false); }

    public ViewPropertyAnimator setDuration(long value) { duration = value; return this; }
    public long getDuration() { return duration; }
    public ViewPropertyAnimator setStartDelay(long value) { startDelay = value; return this; }
    public long getStartDelay() { return startDelay; }
    public ViewPropertyAnimator setInterpolator(TimeInterpolator value) { interpolator = value; return this; }
    public ViewPropertyAnimator setListener(Animator.AnimatorListener value) { listener = value; return this; }
    public ViewPropertyAnimator withStartAction(Runnable value) { startAction = value; return this; }
    public ViewPropertyAnimator withEndAction(Runnable value) { endAction = value; return this; }
    public ViewPropertyAnimator withLayer() { return this; }

    public void start() {
        if (scheduled != null) handler.removeCallbacks(scheduled);
        scheduled = null;
        if (pending.isEmpty()) return;
        final List<Change> changes = new ArrayList<>(pending);
        pending.clear();
        final long length = Math.max(0, duration);
        final Runnable begin = startAction, end = endAction;
        startAction = null;
        endAction = null;
        final Animator.AnimatorListener observer = listener;
        final TimeInterpolator curve = interpolator;
        final long[] startedAt = {-1};
        Runnable step = new Runnable() {
            @Override
            public void run() {
                if (startedAt[0] < 0) {
                    startedAt[0] = System.nanoTime();
                    for (Change change : changes) {
                        change.from = change.getter.get();
                        change.to = change.relative ? change.from + change.value : change.value;
                    }
                    if (observer != null) observer.onAnimationStart(null);
                    if (begin != null) begin.run();
                }
                float t = length == 0 ? 1f : Math.min(1f, (System.nanoTime() - startedAt[0]) / 1e6f / length);
                float eased = curve != null ? curve.getInterpolation(t) : (float) (Math.cos((t + 1) * Math.PI) / 2 + 0.5);
                for (Change change : changes) {
                    change.setter.set(t >= 1f ? change.to : change.from + (change.to - change.from) * eased);
                }
                if (t < 1f) {
                    handler.postDelayed(this, 16);
                    return;
                }
                running.remove(this);
                if (observer != null) observer.onAnimationEnd(null);
                if (end != null) end.run();
            }
        };
        running.add(step);
        handler.postDelayed(step, startDelay);
    }

    public void cancel() {
        if (scheduled != null) handler.removeCallbacks(scheduled);
        scheduled = null;
        pending.clear();
        endAction = null;
        if (running.isEmpty()) return;
        for (Runnable step : running) handler.removeCallbacks(step);
        running.clear();
        if (listener != null) listener.onAnimationCancel(null);
    }
}
