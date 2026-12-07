package com.xoeris.raven.res;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;

/**
 * Full resources.arsc model: every resource id maps to one entry (the best configuration for a phone-like device),
 * either a simple value or a bag (style/attr/array/plurals). Only signatures of the binary format are used; no framework code.
 */
public final class ArscTable {
    public static final int TYPE_REFERENCE = 0x01, TYPE_ATTRIBUTE = 0x02, TYPE_STRING = 0x03, TYPE_FLOAT = 0x04,
            TYPE_DIMENSION = 0x05, TYPE_FRACTION = 0x06, TYPE_INT_DEC = 0x10, TYPE_INT_HEX = 0x11, TYPE_INT_BOOLEAN = 0x12;

    /** A typed value: type is one of the Res_value data types; str is set for TYPE_STRING. */
    public static final class Value {
        public final int type, data;
        public final String str;
        public Value(int type, int data, String str) { this.type = type; this.data = data; this.str = str; }
        @Override public String toString() { return "Value(0x" + Integer.toHexString(type) + ", 0x" + Integer.toHexString(data) + (str != null ? ", \"" + str + "\"" : "") + ")"; }
    }

    public static final class Entry {
        public int id;
        public String typeName, key;
        public Value value;                              // simple entry
        public boolean complex;
        public int parent;                               // complex: parent style id (0 = none)
        public final Map<Integer, Value> bag = new HashMap<>();   // complex: attr id -> value (unordered lookup)
        public final List<int[]> bagOrder = new ArrayList<>();   // complex: (name, index into bagValues) in file order
        public final List<Value> bagValues = new ArrayList<>();
        int score = -1;
    }

    private final Map<Integer, Entry> entries = new HashMap<>();
    private final Map<String, Integer> byName = new HashMap<>();   // "type/key" -> id
    private final Map<Integer, String> names = new HashMap<>();
    private String[] globalStrings = new String[0];

    public ArscTable(byte[] data) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        if (data.length < 12 || (bb.getShort(0) & 0xFFFF) != 0x0002) return;
        int pos = bb.getShort(2) & 0xFFFF, end = Math.min(bb.getInt(4), data.length);
        while (pos + 8 <= end) {
            int t = bb.getShort(pos) & 0xFFFF, size = bb.getInt(pos + 4);
            if (size < 8 || pos + size > end) break;
            if (t == 0x0001) globalStrings = pool(bb, pos);
            else if (t == 0x0200) readPackage(bb, pos, size);
            pos += size;
        }
    }

    public Entry get(int id) {
        Entry e = entries.get(id);
        return e != null || (id >>> 24) != 0x01 ? e : FrameworkRes.entry(id);
    }
    public int idOf(String type, String key) { Integer i = byName.get(type + "/" + key); return i == null ? 0 : i; }
    public String nameOf(int id) { return names.get(id); }
    public Iterable<Entry> all() { return entries.values(); }

    // ---- parsing ----------------------------------------------------------------------------------------------

    private static String[] pool(ByteBuffer bb, int start) {
        int hdr = bb.getShort(start + 2) & 0xFFFF;
        int count = bb.getInt(start + 8), flags = bb.getInt(start + 16), strStart = start + bb.getInt(start + 20);
        boolean utf8 = (flags & (1 << 8)) != 0;
        String[] out = new String[count];
        for (int i = 0; i < count; i++) {
            int p = strStart + bb.getInt(start + hdr + i * 4);
            if (utf8) {
                int u16 = bb.get(p++) & 0xFF; if ((u16 & 0x80) != 0) p++;
                int len = bb.get(p++) & 0xFF; if ((len & 0x80) != 0) { len = ((len & 0x7F) << 8) | (bb.get(p++) & 0xFF); }
                byte[] b = new byte[len]; bb.get(p, b);
                out[i] = new String(b, StandardCharsets.UTF_8);
            } else {
                int len = bb.getShort(p) & 0xFFFF; p += 2;
                if ((len & 0x8000) != 0) { len = ((len & 0x7FFF) << 16) | (bb.getShort(p) & 0xFFFF); p += 2; }
                char[] c = new char[len];
                for (int k = 0; k < len; k++) c[k] = (char) (bb.getShort(p + k * 2) & 0xFFFF);
                out[i] = new String(c);
            }
        }
        return out;
    }

    private void readPackage(ByteBuffer bb, int start, int size) {
        int hdr = bb.getShort(start + 2) & 0xFFFF;
        int pkgId = bb.getInt(start + 8);
        String[] types = pool(bb, start + bb.getInt(start + 268));
        String[] keys = pool(bb, start + bb.getInt(start + 276));
        int pos = start + hdr, end = start + size;
        while (pos + 8 <= end) {
            int t = bb.getShort(pos) & 0xFFFF, h = bb.getShort(pos + 2) & 0xFFFF, s = bb.getInt(pos + 4);
            if (s < 8 || pos + s > end) break;
            if (t == 0x0201) readType(bb, pos, h, s, pkgId, types, keys);
            pos += s;
        }
    }

    private void readType(ByteBuffer bb, int start, int hdr, int size, int pkgId, String[] types, String[] keys) {
        int typeId = bb.get(start + 8) & 0xFF, flags = bb.get(start + 9) & 0xFF;
        int count = bb.getInt(start + 12), entriesStart = start + bb.getInt(start + 16);
        int score = configScore(bb, start + 20);
        if (score < 0) return;
        boolean sparse = (flags & 1) != 0, off16 = (flags & 2) != 0;
        String typeName = typeId - 1 < types.length ? types[typeId - 1] : "?";
        int offPos = start + hdr;
        for (int i = 0; i < count; i++) {
            int idx, off;
            if (sparse) { idx = bb.getShort(offPos) & 0xFFFF; off = (bb.getShort(offPos + 2) & 0xFFFF) * 4; offPos += 4; }
            else if (off16) { idx = i; int r = bb.getShort(offPos) & 0xFFFF; offPos += 2; if (r == 0xFFFF) continue; off = r * 4; }
            else { idx = i; off = bb.getInt(offPos); offPos += 4; if (off == -1) continue; }
            int id = (pkgId << 24) | (typeId << 16) | idx;
            Entry old = entries.get(id);
            if (old != null && old.score >= score) continue;
            int e = entriesStart + off;
            int eFlags = bb.getShort(e + 2) & 0xFFFF, keyIdx = bb.getInt(e + 4);
            Entry en = new Entry();
            en.id = id; en.score = score; en.typeName = typeName;
            en.key = keyIdx >= 0 && keyIdx < keys.length ? keys[keyIdx] : "?";
            if ((eFlags & 1) != 0) {
                en.complex = true;
                en.parent = bb.getInt(e + 8);
                int n = bb.getInt(e + 12), p = e + 16;
                for (int k = 0; k < n; k++, p += 12) {
                    int name = bb.getInt(p);
                    Value v = value(bb, p + 4);
                    en.bag.put(name, v);
                    en.bagOrder.add(new int[] { name, en.bagValues.size() });
                    en.bagValues.add(v);
                }
            } else {
                en.value = value(bb, e + 8);
            }
            entries.put(id, en);
            byName.put(typeName + "/" + en.key, id);
            names.put(id, typeName + "/" + en.key);
        }
    }

    private Value value(ByteBuffer bb, int p) {
        int type = bb.get(p + 3) & 0xFF, data = bb.getInt(p + 4);
        String s = null;
        if (type == TYPE_STRING && data >= 0 && data < globalStrings.length) s = globalStrings[data];
        return new Value(type, data, s);
    }

    /** -1 = never used on this virtual device; larger = more specific match (default config scores 0). */
    private static int configScore(ByteBuffer bb, int c) {
        int size = bb.getInt(c);
        if (size < 28) return 0;
        int mcc = bb.getShort(c + 4) & 0xFFFF, mnc = bb.getShort(c + 6) & 0xFFFF;
        int l0 = bb.get(c + 8) & 0xFF, l1 = bb.get(c + 9) & 0xFF;
        int orientation = bb.get(c + 12) & 0xFF, touch = bb.get(c + 13) & 0xFF, density = bb.getShort(c + 14) & 0xFFFF;
        int keyboard = bb.get(c + 16) & 0xFF, navigation = bb.get(c + 17) & 0xFF, inputFlags = bb.get(c + 18) & 0xFF;
        int sw = bb.getShort(c + 20) & 0xFFFF, sh = bb.getShort(c + 22) & 0xFFFF, sdk = bb.getShort(c + 24) & 0xFFFF;
        int layout = size > 28 ? bb.get(c + 28) & 0xFF : 0, uiMode = size > 29 ? bb.get(c + 29) & 0xFF : 0;
        int smallest = size > 31 ? bb.getShort(c + 30) & 0xFFFF : 0, wdp = size > 33 ? bb.getShort(c + 32) & 0xFFFF : 0, hdp = size > 35 ? bb.getShort(c + 34) & 0xFFFF : 0;
        if (mcc != 0 || mnc != 0 || orientation != 0 || touch != 0 || keyboard != 0 || navigation != 0 || inputFlags != 0 || sw != 0 || sh != 0) return -1;
        int sz = layout & 0x0F;
        if ((sz != 0 && sz != 2) || (layout & 0xC0) == 0x80 || (layout & 0x30) == 0x20) return -1;   // not normal size, ldrtl, long
        if ((uiMode & 0x0F) != 0 || (uiMode & 0x30) == 0x20) return -1;                                           // car/tv/..., night
        if (smallest > 411 || wdp > 411 || hdp > 720) return -1;
        if (sdk > 34) return -1;
        int score = 1;
        if (l0 != 0 || l1 != 0) { if (l0 == 'e' && l1 == 'n') score += 4; else return -1; }
        if (density != 0) {
            if (density == 0xFFFE) score += 1;                                          // anydpi
            else if (density == 160 || density == 240 || density == 320 || density == 213 || density == 0xFFFF) score += 10 - Math.min(9, Math.abs(density - 320) / 40);
            else score += 5 - Math.min(4, Math.abs(density - 320) / 80);
        }
        score += sdk > 0 ? 20 + sdk : 0;
        if (smallest != 0 || wdp != 0 || hdp != 0) score += 2;
        return score;
    }
}
