package com.xoeris.raven.runtime;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Lightweight runtime parser for resources.arsc and binary AXML layouts inside an APK.
 */
public final class ApkResourceStore {
    public record AxmlAttr(String name, String rawValue, int dataType, int data) {}

    public static final class AxmlNode {
        public final String name;
        public final List<AxmlAttr> attrs = new ArrayList<>();
        public final List<AxmlNode> children = new ArrayList<>();

        public AxmlNode(String name) {
            this.name = name;
        }

        public AxmlAttr getAttr(String name) {
            for (AxmlAttr a : attrs) {
                if (name.equals(a.name())) return a;
            }
            return null;
        }
    }

    private com.xoeris.raven.res.ArscTable table;
    private com.xoeris.raven.res.StyleResolver resolver;
    private final File apkFile;
    private final Map<Integer, String> stringValues = new HashMap<>();
    private final Map<Integer, Integer> intValues = new HashMap<>();

    public ApkResourceStore(File apkFile) {
        this.apkFile = apkFile;
        if (apkFile != null && apkFile.isFile()) {
            loadArsc();
        }
    }

    /** Full resource table (null when the APK has no resources.arsc). */
    public com.xoeris.raven.res.ArscTable table() { return table; }

    /** Style/theme resolver over the full table; null without resources.arsc. */
    public com.xoeris.raven.res.StyleResolver resolver() { return resolver; }

    private String packageName = "";
    public String packageName() { return packageName; }

    /** android:theme of the given activity (class name as in the manifest), else of the application, else 0. */
    public int manifestTheme(String packageName, String activityClass) {
        this.packageName = packageName;
        if (apkFile == null) return 0;
        try (ZipFile zip = new ZipFile(apkFile)) {
            ZipEntry entry = zip.getEntry("AndroidManifest.xml");
            if (entry == null) return 0;
            AxmlNode root = parseAxml(readAll(zip.getInputStream(entry)));
            AxmlNode app = null;
            for (AxmlNode c : root.children) if (c.name.equals("application")) app = c;
            if (app == null) return 0;
            int appTheme = 0;
            AxmlAttr at = app.getAttr("theme");
            if (at != null) appTheme = at.data();
            for (AxmlNode c : app.children) {
                if (!c.name.equals("activity")) continue;
                AxmlAttr n = c.getAttr("name");
                if (n == null || n.rawValue() == null) continue;
                String cls = n.rawValue();
                if (cls.startsWith(".")) cls = packageName + cls;
                else if (!cls.contains(".")) cls = packageName + "." + cls;
                if (cls.equals(activityClass)) {
                    AxmlAttr t = c.getAttr("theme");
                    return t != null ? t.data() : appTheme;
                }
            }
            return appTheme;
        } catch (IOException e) {
            return 0;
        }
    }

    /** Classes the manifest asks androidx.startup to run before Application.onCreate. */
    public java.util.List<String> startupInitializers() {
        java.util.List<String> names = new java.util.ArrayList<>();
        if (apkFile == null) return names;
        try (ZipFile zip = new ZipFile(apkFile)) {
            ZipEntry entry = zip.getEntry("AndroidManifest.xml");
            if (entry == null) return names;
            for (AxmlNode app : parseAxml(readAll(zip.getInputStream(entry))).children) {
                if (!app.name.equals("application")) continue;
                for (AxmlNode provider : app.children) {
                    AxmlAttr name = provider.name.equals("provider") ? provider.getAttr("name") : null;
                    if (name == null || !"androidx.startup.InitializationProvider".equals(name.rawValue())) continue;
                    for (AxmlNode meta : provider.children) {
                        AxmlAttr key = meta.getAttr("name");
                        if (meta.name.equals("meta-data") && key != null && key.rawValue() != null) names.add(key.rawValue());
                    }
                }
            }
        } catch (IOException e) {
            android.util.Log.w("ApkResourceStore", "Could not read startup initializers: " + e);
        }
        return names;
    }

    public String getString(int resId) {
        return stringValues.get(resId);
    }

    public Integer getIntValue(int resId) {
        return intValues.get(resId);
    }

    /** Bytes of a file inside the APK (e.g. res/xml/foo.xml), or null. */
    public byte[] readFile(String path) {
        if (path == null || apkFile == null) return null;
        try (ZipFile zip = new ZipFile(apkFile)) {
            ZipEntry entry = zip.getEntry(path);
            return entry == null ? null : readAll(zip.getInputStream(entry));
        } catch (IOException e) {
            return null;
        }
    }

    /** Names directly under a directory prefix inside the APK. */
    public String[] listFiles(String prefix) {
        java.util.TreeSet<String> names = new java.util.TreeSet<>();
        if (apkFile != null) {
            try (ZipFile zip = new ZipFile(apkFile)) {
                zip.stream().map(ZipEntry::getName).filter(n -> n.startsWith(prefix) && n.length() > prefix.length()).forEach(n -> {
                    int slash = n.indexOf('/', prefix.length());
                    names.add(n.substring(prefix.length(), slash < 0 ? n.length() : slash));
                });
            } catch (IOException e) {
                return new String[0];
            }
        }
        return names.toArray(new String[0]);
    }

    public AxmlNode loadLayout(int layoutResId) {
        String path = stringValues.get(layoutResId);
        if (path == null || apkFile == null) return null;
        try (ZipFile zip = new ZipFile(apkFile)) {
            ZipEntry entry = zip.getEntry(path);
            if (entry == null) return null;
            byte[] bytes = readAll(zip.getInputStream(entry));
            return parseAxml(bytes);
        } catch (IOException e) {
            return null;
        }
    }

    private void loadArsc() {
        try (ZipFile zip = new ZipFile(apkFile)) {
            ZipEntry entry = zip.getEntry("resources.arsc");
            if (entry == null) return;
            byte[] data = readAll(zip.getInputStream(entry));
            parseArsc(data);
            table = new com.xoeris.raven.res.ArscTable(data);
            resolver = new com.xoeris.raven.res.StyleResolver(table);
        } catch (IOException ignored) {
        }
    }

    private void parseArsc(byte[] data) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        if (data.length < 12) return;
        int type = bb.getShort(0) & 0xFFFF;
        int headerSize = bb.getShort(2) & 0xFFFF;
        int chunkSize = bb.getInt(4);
        if (type != 0x0002) return;

        String[] globalStrings = new String[0];
        int pos = headerSize;
        int end = Math.min(chunkSize, data.length);
        while (pos + 8 <= end) {
            int cType = bb.getShort(pos) & 0xFFFF;
            int cHdr = bb.getShort(pos + 2) & 0xFFFF;
            int cSize = bb.getInt(pos + 4);
            if (cSize < 8 || pos + cSize > end) break;

            if (cType == 0x0001) {
                globalStrings = parseStringPool(data, pos, cSize);
            } else if (cType == 0x0200) {
                parsePackage(data, pos, cHdr, cSize, globalStrings);
            }
            pos += cSize;
        }
    }

    private void parsePackage(byte[] data, int pkgStart, int pkgHdr, int pkgSize, String[] globalStrings) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        int pkgId = bb.getInt(pkgStart + 8);
        int pos = pkgStart + pkgHdr;
        int end = pkgStart + pkgSize;

        while (pos + 8 <= end) {
            int cType = bb.getShort(pos) & 0xFFFF;
            int cHdr = bb.getShort(pos + 2) & 0xFFFF;
            int cSize = bb.getInt(pos + 4);
            if (cSize < 8 || pos + cSize > end) break;

            if (cType == 0x0201 && cHdr >= 28) {
                int typeId = bb.get(pos + 8) & 0xFF;
                int flags = bb.get(pos + 9) & 0xFF;
                int entryCount = bb.getInt(pos + 12);
                int entriesStart = bb.getInt(pos + 16);
                boolean isSparse = (flags & 1) != 0;
                boolean isOff16 = (flags & 2) != 0;

                int offPos = pos + cHdr;
                for (int i = 0; i < entryCount; i++) {
                    int idx;
                    int entryOff;
                    if (isSparse) {
                        if (offPos + 4 > pos + cSize) break;
                        idx = bb.getShort(offPos) & 0xFFFF;
                        entryOff = (bb.getShort(offPos + 2) & 0xFFFF) * 4;
                        offPos += 4;
                    } else if (isOff16) {
                        if (offPos + 2 > pos + cSize) break;
                        idx = i;
                        int raw = bb.getShort(offPos) & 0xFFFF;
                        offPos += 2;
                        if (raw == 0xFFFF) continue;
                        entryOff = raw * 4;
                    } else {
                        if (offPos + 4 > pos + cSize) break;
                        idx = i;
                        entryOff = bb.getInt(offPos);
                        offPos += 4;
                        if (entryOff == -1) continue;
                    }

                    int ePos = pos + entriesStart + entryOff;
                    if (ePos + 8 > pos + cSize) continue;
                    int resId = ((pkgId & 0xFF) << 24) | ((typeId & 0xFF) << 16) | (idx & 0xFFFF);
                    int eSize = bb.getShort(ePos) & 0xFFFF;
                    int eFlags = bb.getShort(ePos + 2) & 0xFFFF;
                    if ((eFlags & 0x0008) != 0) {
                        // Compact entry
                        int valType = (eFlags >>> 8) & 0xFF;
                        int valData = bb.getInt(ePos + 4);
                        recordValue(resId, valType, valData, globalStrings);
                    } else if ((eFlags & 0x0001) == 0 && ePos + eSize + 8 <= pos + cSize) {
                        int valPos = ePos + eSize;
                        int valType = bb.get(valPos + 3) & 0xFF;
                        int valData = bb.getInt(valPos + 4);
                        recordValue(resId, valType, valData, globalStrings);
                    }
                }
            }
            pos += cSize;
        }
    }

    private void recordValue(int resId, int valType, int valData, String[] globalStrings) {
        if (valType == 0x03 && valData >= 0 && valData < globalStrings.length) {
            stringValues.putIfAbsent(resId, globalStrings[valData]);
        } else if (valType == 0x05 || valType == 0x10 || valType == 0x11 || valType == 0x12 ||
                   (valType >= 0x1C && valType <= 0x1F)) {
            intValues.putIfAbsent(resId, valData);
        }
    }

    public static AxmlNode parseAxml(byte[] data) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        if (data.length < 8 || (bb.getShort(0) & 0xFFFF) != 0x0003) return null;
        int headerSize = bb.getShort(2) & 0xFFFF;
        int end = Math.min(bb.getInt(4), data.length);

        String[] pool = new String[0];
        List<AxmlNode> stack = new ArrayList<>();
        AxmlNode root = null;

        int pos = headerSize;
        while (pos + 8 <= end) {
            int cType = bb.getShort(pos) & 0xFFFF;
            int cHdr = bb.getShort(pos + 2) & 0xFFFF;
            int cSize = bb.getInt(pos + 4);
            if (cSize < 8 || pos + cSize > end) break;

            if (cType == 0x0001) {
                pool = parseStringPool(data, pos, cSize);
            } else if (cType == 0x0102) {
                int payload = pos + cHdr;
                int nameIdx = bb.getInt(payload + 4);
                int attrStart = bb.getShort(payload + 8) & 0xFFFF;
                int attrSize = bb.getShort(payload + 10) & 0xFFFF;
                int attrCount = bb.getShort(payload + 12) & 0xFFFF;
                String elName = getStr(pool, nameIdx);
                AxmlNode node = new AxmlNode(elName);

                int aPos = payload + attrStart;
                int stride = Math.max(20, attrSize);
                for (int i = 0; i < attrCount && aPos + 20 <= pos + cSize; i++, aPos += stride) {
                    int aNameIdx = bb.getInt(aPos + 4);
                    int aRawIdx = bb.getInt(aPos + 8);
                    int valType = bb.get(aPos + 15) & 0xFF;
                    int valData = bb.getInt(aPos + 16);
                    String aName = getStr(pool, aNameIdx);
                    String aRaw = aRawIdx >= 0 ? getStr(pool, aRawIdx) : null;
                    if (aRaw == null && valType == 0x03) {
                        aRaw = getStr(pool, valData);
                    }
                    node.attrs.add(new AxmlAttr(aName, aRaw, valType, valData));
                }

                if (!stack.isEmpty()) {
                    stack.get(stack.size() - 1).children.add(node);
                } else if (root == null) {
                    root = node;
                }
                stack.add(node);
            } else if (cType == 0x0103) {
                if (!stack.isEmpty()) {
                    stack.remove(stack.size() - 1);
                }
            }
            pos += cSize;
        }
        return root;
    }

    private static String getStr(String[] pool, int idx) {
        return idx >= 0 && idx < pool.length ? pool[idx] : "";
    }

    private static String[] parseStringPool(byte[] data, int start, int size) {
        ByteBuffer bb = ByteBuffer.wrap(data).order(ByteOrder.LITTLE_ENDIAN);
        int hdrSize = bb.getShort(start + 2) & 0xFFFF;
        int strCount = bb.getInt(start + 8);
        int flags = bb.getInt(start + 16);
        int stringsStart = bb.getInt(start + 20);
        boolean isUtf8 = (flags & 0x100) != 0;

        String[] result = new String[strCount];
        int offBase = start + hdrSize;
        for (int i = 0; i < strCount; i++) {
            int rel = bb.getInt(offBase + i * 4);
            int p = start + stringsStart + rel;
            if (p < start || p >= start + size) {
                result[i] = "";
                continue;
            }
            if (isUtf8) {
                int b0 = data[p++] & 0xFF;
                if ((b0 & 0x80) != 0) p++;
                int bLen = data[p++] & 0xFF;
                if ((bLen & 0x80) != 0) {
                    bLen = ((bLen & 0x7F) << 8) | (data[p++] & 0xFF);
                }
                result[i] = new String(data, p, Math.min(bLen, start + size - p), StandardCharsets.UTF_8);
            } else {
                int cLen = bb.getShort(p) & 0xFFFF;
                p += 2;
                if ((cLen & 0x8000) != 0) {
                    cLen = ((cLen & 0x7FFF) << 16) | (bb.getShort(p) & 0xFFFF);
                    p += 2;
                }
                result[i] = new String(data, p, Math.min(cLen * 2, start + size - p), StandardCharsets.UTF_16LE);
            }
        }
        return result;
    }

    private static byte[] readAll(InputStream in) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buf = new byte[4096];
        int n;
        while ((n = in.read(buf)) >= 0) out.write(buf, 0, n);
        return out.toByteArray();
    }
}
