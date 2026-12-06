package android.content.res;

import com.xoeris.raven.runtime.ApkResourceStore;

public class Resources {
    private final ApkResourceStore store;

    public Resources(ApkResourceStore store) {
        this.store = store;
    }

    public ApkResourceStore getStore() {
        return store;
    }

    public String getString(int id) {
        String s = store != null ? store.getString(id) : null;
        return s != null ? s : ("@0x" + Integer.toHexString(id));
    }

    public int getColor(int id) {
        Integer v = store != null ? store.getIntValue(id) : null;
        return v != null ? v : 0xFF000000;
    }

    public float getDimension(int id) {
        Integer raw = store != null ? store.getIntValue(id) : null;
        if (raw == null) return 0f;
        return decodeDimensionPx(raw);
    }

    public static float decodeDimensionPx(int data) {
        int mantissa = (data & 0xFFFFFF00) >> 8;
        int radix = (data >> 4) & 0x03;
        float[] mult = { 1f, 1f / 128f, 1f / 32768f, 1f / 8388608f };
        float val = mantissa * mult[radix];
        int unit = data & 0x0F;
        // Baseline 1.0 density (160 dpi): 1dp == 1px, 1sp == 1px
        return switch (unit) {
            case 0, 1, 2 -> val;
            case 3 -> val * (160f / 72f);
            case 4 -> val * 160f;
            case 5 -> val * (160f / 25.4f);
            default -> val;
        };
    }
}
