package com.xoeris.raven.runtime;

/** Runtime helper for the Dalvik fill-array-data opcode. Data arrives as a latin-1 string, one char per byte, little-endian. */
public final class ArrayFill {
    private ArrayFill() {}

    public static void fill(Object array, int width, String data) {
        if (array == null) throw new NullPointerException("fill-array-data on null array");
        int n = data.length() / width;
        if (array instanceof byte[] a) { for (int i = 0; i < n; i++) a[i] = (byte) data.charAt(i); }
        else if (array instanceof boolean[] a) { for (int i = 0; i < n; i++) a[i] = data.charAt(i) != 0; }
        else if (array instanceof short[] a) { for (int i = 0; i < n; i++) a[i] = (short) read(data, i, 2); }
        else if (array instanceof char[] a) { for (int i = 0; i < n; i++) a[i] = (char) read(data, i, 2); }
        else if (array instanceof int[] a) { for (int i = 0; i < n; i++) a[i] = (int) read(data, i, 4); }
        else if (array instanceof float[] a) { for (int i = 0; i < n; i++) a[i] = Float.intBitsToFloat((int) read(data, i, 4)); }
        else if (array instanceof long[] a) { for (int i = 0; i < n; i++) a[i] = read(data, i, 8); }
        else if (array instanceof double[] a) { for (int i = 0; i < n; i++) a[i] = Double.longBitsToDouble(read(data, i, 8)); }
        else throw new IllegalArgumentException("fill-array-data: not a primitive array: " + array.getClass());
    }

    private static long read(String data, int index, int width) {
        long v = 0;
        for (int b = width - 1; b >= 0; b--) v = (v << 8) | (data.charAt(index * width + b) & 0xFF);
        return v;
    }
}
