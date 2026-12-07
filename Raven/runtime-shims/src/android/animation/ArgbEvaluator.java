package android.animation;

/** Blends two ARGB colours the way Android does: alpha linearly, colour channels in linear light. */
public class ArgbEvaluator implements TypeEvaluator {
    private static final ArgbEvaluator INSTANCE = new ArgbEvaluator();

    public static ArgbEvaluator getInstance() { return INSTANCE; }

    @Override
    public Object evaluate(float fraction, Object startValue, Object endValue) {
        int start = (Integer) startValue, end = (Integer) endValue;
        float a = (start >>> 24) + fraction * ((end >>> 24) - (start >>> 24));
        int out = Math.round(a) << 24;
        for (int shift = 16; shift >= 0; shift -= 8) {
            double from = Math.pow(((start >> shift) & 0xFF) / 255.0, 2.2);
            double to = Math.pow(((end >> shift) & 0xFF) / 255.0, 2.2);
            out |= (int) Math.round(Math.pow(from + fraction * (to - from), 1 / 2.2) * 255) << shift;
        }
        return out;
    }
}
