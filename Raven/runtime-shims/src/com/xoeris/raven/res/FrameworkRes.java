package com.xoeris.raven.res;

import java.util.HashMap;
import java.util.Map;

/**
 * Values for the platform's own android.R resources (ids 0x01xxxxxx), which are not in any APK. Only the well-known colours are real;
 * every other framework resource gets a neutral default of its type (transparent / 0dp / 0 / empty) instead of failing.
 */
final class FrameworkRes {
    private FrameworkRes() {}

    private static final int COLOR_ARGB8 = 0x1C;
    private static final Map<Integer, Integer> COLORS = new HashMap<>();
    static {
        COLORS.put(0x1060000 + 0x0, 0xFFAAAAAA);   // darker_gray (17170432)
        COLORS.put(17170433, 0xFFFFFFFF); COLORS.put(17170434, 0xFFFFFFFF);   // primary_text_dark(_nodisable)
        COLORS.put(17170435, 0xFF000000); COLORS.put(17170436, 0xFF000000);   // primary_text_light(_nodisable)
        COLORS.put(17170437, 0xFFBEBEBE); COLORS.put(17170438, 0xFFBEBEBE);   // secondary_text_dark(_nodisable)
        COLORS.put(17170439, 0xFF323232); COLORS.put(17170440, 0xFF323232);   // secondary_text_light(_nodisable)
        COLORS.put(17170448, 0xFF808080); COLORS.put(17170449, 0xFF808080);   // tertiary_text_dark/light
        COLORS.put(17170444, 0xFF000000);   // black
        COLORS.put(17170443, 0xFFFFFFFF);   // white
        COLORS.put(17170445, 0x00000000);   // transparent
        COLORS.put(17170446, 0xFF000000);   // background_dark
        COLORS.put(17170447, 0xFFFFFFFF);   // background_light
        COLORS.put(17170450, 0xFF33B5E5);   // holo_blue_light
        COLORS.put(17170452, 0xFF99CC00);   // holo_green_light
        COLORS.put(17170454, 0xFFFF4444);   // holo_red_light
        COLORS.put(17170456, 0xFFFFBB33);   // holo_orange_light
    }

    static ArscTable.Entry entry(int id) {
        int type = (id >>> 16) & 0xFF;
        ArscTable.Value v;
        switch (type) {
            case 6, 8 -> v = new ArscTable.Value(COLOR_ARGB8, COLORS.getOrDefault(id, 0), null);                 // color, drawable
            case 5 -> v = new ArscTable.Value(ArscTable.TYPE_DIMENSION, 0, null);
            case 14 -> v = new ArscTable.Value(ArscTable.TYPE_INT_DEC, 0, null);
            case 4 -> v = new ArscTable.Value(ArscTable.TYPE_STRING, 0, "");
            default -> { return null; }
        }
        ArscTable.Entry e = new ArscTable.Entry();
        e.id = id; e.value = v; e.typeName = type == 6 ? "color" : type == 8 ? "drawable" : type == 5 ? "dimen" : type == 14 ? "integer" : "string"; e.key = "android_" + Integer.toHexString(id);
        return e;
    }
}
