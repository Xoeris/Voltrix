package android.content.res;

import com.xoeris.raven.res.ArscTable;
import com.xoeris.raven.res.AttrSource;
import com.xoeris.raven.res.BinaryXml;
import java.io.IOException;
import java.io.InputStream;
import java.io.Reader;
import org.xmlpull.v1.XmlPullParser;
import org.xmlpull.v1.XmlPullParserException;

/** XmlResourceParser over a binary XML resource. Also an AttrSource so TypedArray can read its attributes by resource id. */
public final class RavenXmlParser implements XmlResourceParser, AttrSource {
    public static final String ANDROID_NS = "http://schemas.android.com/apk/res/android";

    private final BinaryXml doc;
    private int index = -1;                  // index of the current event; -1 before the first
    private int eventType = START_DOCUMENT;
    private BinaryXml.Event cur;

    public RavenXmlParser(byte[] data) { this.doc = new BinaryXml(data); }

    private BinaryXml.Attr attr(int i) {
        if (cur == null || cur.type != BinaryXml.START_TAG || i < 0 || i >= cur.attrs.size()) throw new IndexOutOfBoundsException("attribute " + i);
        return cur.attrs.get(i);
    }

    private int find(String ns, String name) {
        if (cur == null || cur.type != BinaryXml.START_TAG || name == null) return -1;
        for (int i = 0; i < cur.attrs.size(); i++) {
            BinaryXml.Attr a = cur.attrs.get(i);
            if (name.equals(a.name) && (ns == null || ns.equals(a.ns))) return i;
        }
        return -1;
    }

    /** Typed value of attribute i on the current element. */
    public ArscTable.Value attrValue(int i) { return attr(i).value; }
    public String attrRaw(int i) { return attr(i).raw; }

    // ---- AttrSource ---------------------------------------------------------------------------------------------

    @Override public ArscTable.Value get(int attrId) {
        if (cur == null || cur.type != BinaryXml.START_TAG) return null;
        for (BinaryXml.Attr a : cur.attrs) if (a.nameRes == attrId && attrId != 0) return a.value;
        return null;
    }

    @Override public int styleResId() {
        int i = find(null, "style");
        if (i < 0) return 0;
        ArscTable.Value v = cur.attrs.get(i).value;
        return v.type == ArscTable.TYPE_REFERENCE ? v.data : 0;
    }

    // ---- value coercion -----------------------------------------------------------------------------------------

    static String asString(ArscTable.Value v) {
        switch (v.type) {
            case ArscTable.TYPE_STRING: return v.str;
            case ArscTable.TYPE_INT_DEC: return Integer.toString(v.data);
            case ArscTable.TYPE_INT_HEX: return "0x" + Integer.toHexString(v.data);
            case ArscTable.TYPE_INT_BOOLEAN: return v.data != 0 ? "true" : "false";
            case ArscTable.TYPE_REFERENCE: return "@" + v.data;
            case ArscTable.TYPE_ATTRIBUTE: return "?" + v.data;
            case ArscTable.TYPE_FLOAT: return Float.toString(Float.intBitsToFloat(v.data));
            case ArscTable.TYPE_DIMENSION: return Resources.decodeDimensionPx(v.data) + "px";
            default:
                if (v.type >= 0x1C && v.type <= 0x1F) return "#" + Integer.toHexString(v.data);
                return Integer.toString(v.data);
        }
    }

    private String text(BinaryXml.Attr a) { return a.raw != null ? a.raw : asString(a.value); }

    private static boolean isInt(int t) { return t >= 0x10 && t <= 0x1F; }

    private static int parseInt(String s, int def) {
        if (s == null) return def;
        try { return s.startsWith("0x") ? (int) Long.parseLong(s.substring(2), 16) : Integer.parseInt(s.trim()); } catch (NumberFormatException e) { return def; }
    }

    // ---- AttributeSet -------------------------------------------------------------------------------------------

    @Override public int getAttributeCount() { return cur != null && cur.type == BinaryXml.START_TAG ? cur.attrs.size() : -1; }
    @Override public String getAttributeNamespace(int i) { String n = attr(i).ns; return n == null ? "" : n; }
    @Override public String getAttributeName(int i) { return attr(i).name; }
    @Override public String getAttributePrefix(int i) { return null; }
    @Override public String getAttributeValue(int i) { return text(attr(i)); }
    @Override public String getAttributeValue(String ns, String name) { int i = find(ns, name); return i < 0 ? null : text(cur.attrs.get(i)); }
    @Override public String getAttributeType(int i) { return "CDATA"; }
    @Override public boolean isAttributeDefault(int i) { return false; }
    @Override public String getPositionDescription() { return "Binary XML file line #" + (cur != null ? cur.line : 0); }
    @Override public int getAttributeNameResource(int i) { return attr(i).nameRes; }

    @Override public int getAttributeListValue(String ns, String name, String[] options, int def) { int i = find(ns, name); return i < 0 ? def : getAttributeListValue(i, options, def); }
    @Override public int getAttributeListValue(int i, String[] options, int def) {
        BinaryXml.Attr a = attr(i);
        String s = text(a);
        if (s != null && options != null) for (int k = 0; k < options.length; k++) if (s.equals(options[k])) return k;
        return isInt(a.value.type) ? a.value.data : def;
    }
    @Override public boolean getAttributeBooleanValue(String ns, String name, boolean def) { int i = find(ns, name); return i < 0 ? def : getAttributeBooleanValue(i, def); }
    @Override public boolean getAttributeBooleanValue(int i, boolean def) {
        BinaryXml.Attr a = attr(i);
        if (isInt(a.value.type)) return a.value.data != 0;
        String s = a.raw;
        return "true".equals(s) ? true : "false".equals(s) ? false : def;
    }
    @Override public int getAttributeResourceValue(String ns, String name, int def) { int i = find(ns, name); return i < 0 ? def : getAttributeResourceValue(i, def); }
    @Override public int getAttributeResourceValue(int i, int def) { ArscTable.Value v = attr(i).value; return v.type == ArscTable.TYPE_REFERENCE ? v.data : def; }
    @Override public int getAttributeIntValue(String ns, String name, int def) { int i = find(ns, name); return i < 0 ? def : getAttributeIntValue(i, def); }
    @Override public int getAttributeIntValue(int i, int def) { BinaryXml.Attr a = attr(i); return isInt(a.value.type) ? a.value.data : parseInt(a.raw, def); }
    @Override public int getAttributeUnsignedIntValue(String ns, String name, int def) { return getAttributeIntValue(ns, name, def); }
    @Override public int getAttributeUnsignedIntValue(int i, int def) { return getAttributeIntValue(i, def); }
    @Override public float getAttributeFloatValue(String ns, String name, float def) { int i = find(ns, name); return i < 0 ? def : getAttributeFloatValue(i, def); }
    @Override public float getAttributeFloatValue(int i, float def) {
        BinaryXml.Attr a = attr(i);
        if (a.value.type == ArscTable.TYPE_FLOAT) return Float.intBitsToFloat(a.value.data);
        if (isInt(a.value.type)) return a.value.data;
        try { return Float.parseFloat(a.raw); } catch (RuntimeException e) { return def; }
    }
    @Override public String getIdAttribute() { int i = find(null, "id"); return i < 0 ? null : text(cur.attrs.get(i)); }
    @Override public String getClassAttribute() { int i = find(null, "class"); return i < 0 ? null : text(cur.attrs.get(i)); }
    @Override public int getIdAttributeResourceValue(int def) { int i = find(null, "id"); return i < 0 ? def : getAttributeResourceValue(i, def); }
    @Override public int getStyleAttribute() { return styleResId(); }

    // ---- XmlPullParser ------------------------------------------------------------------------------------------

    @Override public void setFeature(String name, boolean state) throws XmlPullParserException { if (!FEATURE_PROCESS_NAMESPACES.equals(name) && !FEATURE_REPORT_NAMESPACE_ATTRIBUTES.equals(name)) throw new XmlPullParserException("Unsupported feature: " + name); }
    @Override public boolean getFeature(String name) { return FEATURE_PROCESS_NAMESPACES.equals(name) || FEATURE_REPORT_NAMESPACE_ATTRIBUTES.equals(name); }
    @Override public void setProperty(String name, Object value) throws XmlPullParserException { throw new XmlPullParserException("setProperty() not supported"); }
    @Override public Object getProperty(String name) { return null; }
    @Override public void setInput(Reader in) throws XmlPullParserException { throw new XmlPullParserException("setInput() not supported"); }
    @Override public void setInput(InputStream in, String encoding) throws XmlPullParserException { throw new XmlPullParserException("setInput() not supported"); }
    @Override public String getInputEncoding() { return null; }
    @Override public void defineEntityReplacementText(String entity, String text) throws XmlPullParserException { throw new XmlPullParserException("defineEntityReplacementText() not supported"); }
    @Override public int getNamespaceCount(int depth) { return 0; }
    @Override public String getNamespacePrefix(int pos) throws XmlPullParserException { throw new XmlPullParserException("getNamespacePrefix() not supported"); }
    @Override public String getNamespaceUri(int pos) throws XmlPullParserException { throw new XmlPullParserException("getNamespaceUri() not supported"); }
    @Override public String getNamespace(String prefix) { return null; }
    @Override public int getDepth() { return cur != null ? cur.depth : 0; }
    @Override public int getLineNumber() { return cur != null ? cur.line : -1; }
    @Override public int getColumnNumber() { return -1; }
    @Override public boolean isWhitespace() { return cur != null && cur.type == BinaryXml.TEXT && cur.text != null && cur.text.trim().isEmpty(); }
    @Override public String getText() { return cur != null && cur.type == BinaryXml.TEXT ? cur.text : null; }
    @Override public char[] getTextCharacters(int[] holderForStartAndLength) {
        String t = getText();
        if (t == null) return null;
        holderForStartAndLength[0] = 0; holderForStartAndLength[1] = t.length();
        return t.toCharArray();
    }
    @Override public String getNamespace() { return cur != null && cur.ns != null ? cur.ns : ""; }
    @Override public String getName() { return cur != null && (cur.type == BinaryXml.START_TAG || cur.type == BinaryXml.END_TAG) ? cur.name : null; }
    @Override public String getPrefix() { return null; }
    @Override public boolean isEmptyElementTag() { return false; }
    @Override public int getEventType() { return eventType; }

    @Override public int next() {
        index++;
        if (index >= doc.events.size()) { cur = null; eventType = END_DOCUMENT; index = doc.events.size(); return eventType; }
        cur = doc.events.get(index);
        eventType = cur.type;
        return eventType;
    }
    @Override public int nextToken() { return next(); }

    @Override public void require(int type, String namespace, String name) throws XmlPullParserException {
        if (type != getEventType() || (namespace != null && !namespace.equals(getNamespace())) || (name != null && !name.equals(getName())))
            throw new XmlPullParserException("expected " + TYPES[type] + (name != null ? " " + name : "") + " but was " + TYPES[getEventType()] + " " + getName());
    }

    @Override public String nextText() throws XmlPullParserException, IOException {
        if (getEventType() != START_TAG) throw new XmlPullParserException("parser must be on START_TAG to read next text");
        int t = next();
        if (t == TEXT) { String r = getText(); t = next(); if (t != END_TAG) throw new XmlPullParserException("event TEXT must be immediately followed by END_TAG"); return r; }
        if (t == END_TAG) return "";
        throw new XmlPullParserException("parser must be on START_TAG or TEXT to read text");
    }

    @Override public int nextTag() throws XmlPullParserException, IOException {
        int t = next();
        if (t == TEXT && isWhitespace()) t = next();
        if (t != START_TAG && t != END_TAG) throw new XmlPullParserException("expected start or end tag");
        return t;
    }

    @Override public void close() {}
}
