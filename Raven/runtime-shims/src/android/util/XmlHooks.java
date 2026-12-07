package android.util;

import org.xmlpull.v1.XmlPullParser;

/** Behaviour of android.util.Xml's static methods (the lenient SDK class calls here). */
public final class XmlHooks {
    private XmlHooks() {}

    /** RAVEN's resource parser already is an AttributeSet. */
    public static AttributeSet asAttributeSet(XmlPullParser parser) { return parser instanceof AttributeSet a ? a : null; }
}
