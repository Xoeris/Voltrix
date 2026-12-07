package com.xoeris.raven.res;

import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.List;

/** Parsed binary XML (AXML) document: a flat list of events, plus the attribute-id resource map. */
public final class BinaryXml {
    public static final int START_TAG = 2, END_TAG = 3, TEXT = 4;

    public static final class Attr {
        public String ns, name;
        public int nameRes;          // attribute resource id (from the resource map), 0 when unknown
        public ArscTable.Value value; // typed value; for strings the text
        public String raw;            // raw string value when the file stored one
    }

    public static final class Event {
        public int type, depth, line;
        public String ns, name, text;
        public final List<Attr> attrs = new ArrayList<>();
        public final List<String[]> nsDecls = new ArrayList<>();   // (prefix, uri) declared on this element
    }

    public final List<Event> events = new ArrayList<>();

    public BinaryXml(byte[] data) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        if (data.length < 8 || (bb.getShort(0) & 0xFFFF) != 0x0003) throw new IllegalArgumentException("not binary XML");
        int pos = bb.getShort(2) & 0xFFFF, end = Math.min(bb.getInt(4), data.length);
        String[] strings = new String[0];
        int[] resMap = new int[0];
        int depth = 0;
        List<String[]> pendingNs = new ArrayList<>();
        while (pos + 8 <= end) {
            int type = bb.getShort(pos) & 0xFFFF, size = bb.getInt(pos + 4);
            if (size < 8 || pos + size > end) break;
            switch (type) {
                case 0x0001 -> strings = pool(bb, pos);
                case 0x0180 -> {
                    int n = (size - 8) / 4;
                    resMap = new int[n];
                    for (int i = 0; i < n; i++) resMap[i] = bb.getInt(pos + 8 + i * 4);
                }
                case 0x0100 -> pendingNs.add(new String[] { str(strings, bb.getInt(pos + 16)), str(strings, bb.getInt(pos + 20)) });
                case 0x0102 -> {
                    Event e = new Event();
                    e.type = START_TAG; e.depth = ++depth; e.line = bb.getInt(pos + 8);
                    e.ns = str(strings, bb.getInt(pos + 16)); e.name = str(strings, bb.getInt(pos + 20));
                    e.nsDecls.addAll(pendingNs); pendingNs.clear();
                    int attrStart = pos + 16 + (bb.getShort(pos + 24) & 0xFFFF), attrSize = bb.getShort(pos + 26) & 0xFFFF, count = bb.getShort(pos + 28) & 0xFFFF;
                    for (int i = 0; i < count; i++) {
                        int a = attrStart + i * attrSize;
                        Attr at = new Attr();
                        at.ns = str(strings, bb.getInt(a));
                        int nameIdx = bb.getInt(a + 4);
                        at.name = str(strings, nameIdx);
                        at.nameRes = nameIdx >= 0 && nameIdx < resMap.length ? resMap[nameIdx] : 0;
                        int rawIdx = bb.getInt(a + 8);
                        at.raw = str(strings, rawIdx);
                        int vt = bb.get(a + 15) & 0xFF, vd = bb.getInt(a + 16);
                        String vs = vt == ArscTable.TYPE_STRING ? str(strings, vd) : null;
                        at.value = new ArscTable.Value(vt, vd, vs);
                        e.attrs.add(at);
                    }
                    events.add(e);
                }
                case 0x0103 -> {
                    Event e = new Event();
                    e.type = END_TAG; e.depth = depth--; e.line = bb.getInt(pos + 8);
                    e.ns = str(strings, bb.getInt(pos + 16)); e.name = str(strings, bb.getInt(pos + 20));
                    events.add(e);
                }
                case 0x0104 -> {
                    Event e = new Event();
                    e.type = TEXT; e.depth = depth; e.line = bb.getInt(pos + 8);
                    e.text = str(strings, bb.getInt(pos + 16));
                    events.add(e);
                }
                default -> { }
            }
            pos += size;
        }
    }

    private static String str(String[] pool, int idx) { return idx >= 0 && idx < pool.length ? pool[idx] : null; }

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
}
