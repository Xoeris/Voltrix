package android.util;

/** Behaviour of TypedValue's static unit conversions (the lenient SDK class calls here). */
public final class TypedValueHooks {
    private TypedValueHooks() {}

    public static float applyDimension(int unit, float value, DisplayMetrics m) {
        switch (unit) {
            case 0: return value;                               // px
            case 1: return value * m.density;                   // dp
            case 2: return value * m.scaledDensity;             // sp
            case 3: return value * m.xdpi * (1.0f / 72);        // pt
            case 4: return value * m.xdpi;                      // in
            case 5: return value * m.xdpi * (1.0f / 25.4f);     // mm
            default: return 0;
        }
    }

    /** Complex format: mantissa in bits 8..31, radix (23p0 / 16p7 / 8p15 / 0p23) in bits 4..5. */
    public static float complexToFloat(int complex) {
        float[] radix = { 1.0f / (1 << 8), 1.0f / (1 << 15), 1.0f / (1 << 23), 1.0f / (1L << 31) };
        return (complex & 0xFFFFFF00) * radix[(complex >> 4) & 3];
    }

    public static float complexToDimension(int data, DisplayMetrics m) { return applyDimension(data & 0xF, complexToFloat(data), m); }

    public static int complexToDimensionPixelOffset(int data, DisplayMetrics m) { return (int) complexToDimension(data, m); }

    public static int complexToDimensionPixelSize(int data, DisplayMetrics m) {
        float f = complexToDimension(data, m);
        int res = (int) (f >= 0 ? f + 0.5f : f - 0.5f);
        if (res != 0) return res;
        float v = complexToFloat(data);
        return v == 0 ? 0 : v > 0 ? 1 : -1;
    }
}
