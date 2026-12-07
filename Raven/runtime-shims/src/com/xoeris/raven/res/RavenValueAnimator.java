package com.xoeris.raven.res;

import android.animation.Animator;
import android.animation.TimeInterpolator;
import android.animation.ValueAnimator;
import java.util.ArrayList;
import java.util.List;

/**
 * Headless ValueAnimator behaviour (the shim android.animation.ValueAnimator extends this): there is no frame clock yet, so a
 * finite animation jumps straight to its end value (start, update, end listeners all fire) and an infinite one reports its
 * start value once and stays running. Compiled together with the generated bases so it can name SDK nested types.
 */
public abstract class RavenValueAnimator extends com.xoeris.raven.gen.ValueAnimatorBase {
    public static final int RESTART = 1, REVERSE = 2, INFINITE = -1;

    private float[] floats;
    private int[] ints;
    private boolean isInt;
    private long duration = 300, startDelay;
    private int repeatCount, repeatMode = RESTART;
    private TimeInterpolator interpolator;
    private Object animated;
    private boolean running, started;
    private float fraction;
    private final List<ValueAnimator.AnimatorUpdateListener> updateListeners = new ArrayList<>();
    private final List<Animator.AnimatorListener> listeners = new ArrayList<>();


    @Override public void setFloatValues(float... values) { floats = values; isInt = false; animated = values.length > 0 ? values[0] : 0f; }
    @Override public void setIntValues(int... values) { ints = values; isInt = true; animated = values.length > 0 ? values[0] : 0; }

    @Override public ValueAnimator setDuration(long d) { duration = d; return (ValueAnimator) (Object) this; }
    @Override public long getDuration() { return duration; }
    @Override public long getTotalDuration() { return duration; }
    @Override public void setStartDelay(long d) { startDelay = d; }
    @Override public long getStartDelay() { return startDelay; }
    @Override public void setInterpolator(TimeInterpolator i) { interpolator = i; }
    @Override public TimeInterpolator getInterpolator() { return interpolator; }
    @Override public void setRepeatCount(int c) { repeatCount = c; }
    @Override public int getRepeatCount() { return repeatCount; }
    @Override public void setRepeatMode(int m) { repeatMode = m; }
    @Override public int getRepeatMode() { return repeatMode; }
    @Override public Object getAnimatedValue() { return animated; }
    @Override public float getAnimatedFraction() { return fraction; }
    @Override public void setCurrentPlayTime(long t) { }
    @Override public boolean isRunning() { return running; }
    @Override public boolean isStarted() { return started; }

    @Override public void addUpdateListener(ValueAnimator.AnimatorUpdateListener l) { updateListeners.add(l); }
    @Override public void removeUpdateListener(ValueAnimator.AnimatorUpdateListener l) { updateListeners.remove(l); }
    @Override public void removeAllUpdateListeners() { updateListeners.clear(); }
    @Override public void addListener(Animator.AnimatorListener l) { listeners.add(l); }
    @Override public void removeListener(Animator.AnimatorListener l) { listeners.remove(l); }
    @Override public void removeAllListeners() { listeners.clear(); }
    @Override public java.util.ArrayList<Animator.AnimatorListener> getListeners() { return new ArrayList<>(listeners); }

    private void setFraction(float f, boolean toEnd) {
        fraction = f;
        if (isInt && ints != null && ints.length > 0) animated = toEnd ? ints[ints.length - 1] : ints[0];
        else if (floats != null && floats.length > 0) animated = toEnd ? floats[floats.length - 1] : floats[0];
        for (ValueAnimator.AnimatorUpdateListener l : new ArrayList<>(updateListeners)) l.onAnimationUpdate((ValueAnimator) (Object) this);
    }

    @Override public void start() {
        if (running) return;
        running = started = true;
        for (Animator.AnimatorListener l : new ArrayList<>(listeners)) l.onAnimationStart(this);
        if (repeatCount == INFINITE) { setFraction(0f, false); return; }
        setFraction(1f, true);
        finish(false);
    }

    private void finish(boolean cancelled) {
        if (!running) return;
        running = started = false;
        for (Animator.AnimatorListener l : new ArrayList<>(listeners)) {
            if (cancelled) l.onAnimationCancel(this);
            l.onAnimationEnd(this);
        }
    }

    @Override public void cancel() { finish(true); }
    @Override public void end() { if (running) { setFraction(1f, true); finish(false); } }
    @Override public void pause() { }
    @Override public void resume() { }
}
