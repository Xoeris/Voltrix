package android.view;

import android.content.Context;
import android.content.res.Resources;
import android.graphics.Color;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import com.xoeris.raven.runtime.ApkResourceStore;

public class LayoutInflater extends com.xoeris.raven.res.RavenInflaterCore {
    protected LayoutInflater(Context context) {
        super(context);
    }

    public static LayoutInflater from(Context context) {
        return new LayoutInflater(context);
    }

    @Override
    public LayoutInflater cloneInContext(Context newContext) {
        LayoutInflater copy = new LayoutInflater(newContext);
        copy.copyFactoriesFrom(this);
        return copy;
    }

    public View inflate(int resource, ViewGroup root) { return inflate(resource, root, root != null); }

    public View inflate(int resource, ViewGroup root, boolean attachToRoot) {
        Resources res = context.getResources();
        android.content.res.XmlResourceParser parser = res.getLayout(resource);
        try {
            return inflate(parser, root, attachToRoot);
        } finally {
            parser.close();
        }
    }

    public View inflate(org.xmlpull.v1.XmlPullParser parser, ViewGroup root) { return inflate(parser, root, root != null); }

    public View inflate(org.xmlpull.v1.XmlPullParser parser, ViewGroup root, boolean attachToRoot) {
        try {
            int ev;
            while ((ev = parser.next()) != org.xmlpull.v1.XmlPullParser.START_TAG && ev != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) { }
            if (ev != org.xmlpull.v1.XmlPullParser.START_TAG) throw new android.view.InflateException("No start tag found");
            android.util.AttributeSet attrs = (android.util.AttributeSet) parser;
            View result;
            if ("merge".equals(parser.getName())) {
                if (root == null || !attachToRoot) throw new android.view.InflateException("<merge /> can be used only with a valid ViewGroup root and attachToRoot=true");
                inflateChildren(parser, root);
                return root;
            }
            result = createViewFromTag(parser, attrs, root);
            if (result instanceof ViewGroup vg) inflateChildren(parser, vg);
            if (root != null && attachToRoot) root.addView(result, result.getLayoutParams());
            return root != null && attachToRoot ? root : result;
        } catch (android.view.InflateException e) {
            throw e;
        } catch (Exception e) {
            android.view.InflateException ie = new android.view.InflateException(e.getMessage(), e);
            throw ie;
        }
    }

    private void inflateChildren(org.xmlpull.v1.XmlPullParser parser, ViewGroup parent) throws Exception {
        int depth = parser.getDepth();
        int ev;
        while ((ev = parser.next()) != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) {
            if (ev == org.xmlpull.v1.XmlPullParser.END_TAG && parser.getDepth() <= depth) return;
            if (ev != org.xmlpull.v1.XmlPullParser.START_TAG) continue;
            String name = parser.getName();
            android.util.AttributeSet attrs = (android.util.AttributeSet) parser;
            if ("include".equals(name)) {
                int layout = attrs.getAttributeResourceValue(null, "layout", 0);
                int idOverride = attrs.getAttributeResourceValue(RavenAndroidNs, "id", View.NO_ID);
                if (layout == 0) throw new android.view.InflateException("<include /> must specify a valid layout reference");
                int before = parent.getChildCount();
                inflate(layout, parent, true);
                if (idOverride != View.NO_ID && parent.getChildCount() > before) parent.getChildAt(before).setId(idOverride);
                skipElement(parser);
                continue;
            }
            if ("requestFocus".equals(name) || "tag".equals(name)) { skipElement(parser); continue; }
            View child = createViewFromTag(parser, attrs, parent);
            if (child instanceof ViewGroup vg) inflateChildren(parser, vg);
            parent.addView(child, child.getLayoutParams());
        }
    }

    private static void skipElement(org.xmlpull.v1.XmlPullParser parser) throws Exception {
        int depth = parser.getDepth();
        int ev;
        while ((ev = parser.next()) != org.xmlpull.v1.XmlPullParser.END_DOCUMENT) if (ev == org.xmlpull.v1.XmlPullParser.END_TAG && parser.getDepth() <= depth) return;
    }

    private static final String RavenAndroidNs = "http://schemas.android.com/apk/res/android";

    private static ViewGroup.LayoutParams defaultParams(ViewGroup parent) {
        return new ViewGroup.MarginLayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
    }

    private View createViewFromTag(org.xmlpull.v1.XmlPullParser parser, android.util.AttributeSet attrs, ViewGroup parent) throws Exception {
        String name = parser.getName();
        if ("view".equals(name)) name = attrs.getAttributeValue(null, "class");
        // Factories match plain tag names ("TextView"), so normalise slash-separated class tags first.
        name = name.replace('/', '.');
        View view = createWithFactory(parent, name, attrs);
        if (view == null) view = instantiate(name, attrs);
        applyAttributes(view, (android.content.res.RavenXmlParser) parser, parent);
        return view;
    }

    private View instantiate(String name, android.util.AttributeSet attrs) throws Exception {
        name = name.replace('/', '.');
        Class<?> cls = null;
        if (name.indexOf('.') >= 0) cls = Class.forName(name, true, LayoutInflater.class.getClassLoader());
        else {
            for (String prefix : new String[] { "android.widget.", "android.view.", "android.webkit." }) {
                try { cls = Class.forName(prefix + name, true, LayoutInflater.class.getClassLoader()); break; } catch (ClassNotFoundException ignored) { }
            }
            if (cls == null) throw new android.view.InflateException("Class not found: " + name);
        }
        try {
            return (View) cls.getConstructor(Context.class, android.util.AttributeSet.class).newInstance(context, attrs);
        } catch (NoSuchMethodException e) {
            return (View) cls.getConstructor(Context.class).newInstance(context);
        } catch (java.lang.reflect.InvocationTargetException e) {
            Throwable c = e.getCause();
            if (c instanceof RuntimeException re) throw re;
            if (c instanceof Error er) throw er;
            throw e;
        }
    }

    private void applyAttributes(View view, android.content.res.RavenXmlParser p, ViewGroup parent) {
        Resources res = context.getResources();
        ApkResourceStore store = res.getStore();
        int lpW = ViewGroup.LayoutParams.WRAP_CONTENT, lpH = ViewGroup.LayoutParams.WRAP_CONTENT;
        int margin = 0, marginTop = 0, marginBottom = 0, marginLeft = 0, marginRight = 0;
        for (int i = 0; i < p.getAttributeCount(); i++) {
            if (!android.content.res.RavenXmlParser.ANDROID_NS.equals(p.getAttributeNamespace(i))) continue;
            com.xoeris.raven.res.ArscTable.Value v = p.attrValue(i);
            switch (p.getAttributeName(i)) {
                case "id" -> { if (v.type == com.xoeris.raven.res.ArscTable.TYPE_REFERENCE) view.setId(v.data); }
                case "layout_width" -> lpW = layoutSize(v, store);
                case "layout_height" -> lpH = layoutSize(v, store);
                case "layout_margin" -> margin = Math.round(dimen(v, store));
                case "layout_marginTop" -> marginTop = Math.round(dimen(v, store));
                case "layout_marginBottom" -> marginBottom = Math.round(dimen(v, store));
                case "layout_marginLeft", "layout_marginStart" -> marginLeft = Math.round(dimen(v, store));
                case "layout_marginRight", "layout_marginEnd" -> marginRight = Math.round(dimen(v, store));
                case "visibility" -> view.setVisibility(v.data == 1 ? View.INVISIBLE : v.data == 2 ? View.GONE : View.VISIBLE);
                case "padding" -> { int px = Math.round(dimen(v, store)); view.setPadding(px, px, px, px); }
                case "background" -> { Integer c = color(v, store); if (c != null) view.setBackgroundColor(c); }
                case "orientation" -> { if (view instanceof LinearLayout ll) ll.setOrientation(v.data); }
                case "gravity" -> {
                    if (view instanceof LinearLayout ll) ll.setGravity(v.data);
                    else if (view instanceof TextView tv) tv.setGravity(v.data);
                }
                case "text" -> {
                    if (view instanceof TextView tv) {
                        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_REFERENCE) tv.setText(res.getString(v.data));
                        else if (v.str != null) tv.setText(v.str);
                    }
                }
                case "textSize" -> { if (view instanceof TextView tv) tv.setTextSize(dimen(v, store)); }
                case "textColor" -> { if (view instanceof TextView tv) { Integer c = color(v, store); if (c != null) tv.setTextColor(c); } }
                default -> { }
            }
        }
        // The parent knows which attributes its children may carry (gravity, rules, constraints).
        ViewGroup.LayoutParams own = parent == null ? null : parent.generateLayoutParams((android.util.AttributeSet) p);
        if (own != null) {
            own.width = lpW;
            own.height = lpH;
        }
        ViewGroup.LayoutParams params = own != null ? own : new ViewGroup.MarginLayoutParams(lpW, lpH);
        ViewGroup.MarginLayoutParams lp = params instanceof ViewGroup.MarginLayoutParams ? (ViewGroup.MarginLayoutParams) params : null;
        if (lp != null) lp.setMargins(marginLeft != 0 ? marginLeft : margin, marginTop != 0 ? marginTop : margin, marginRight != 0 ? marginRight : margin, marginBottom != 0 ? marginBottom : margin);
        view.setLayoutParams(params);
    }

    private static int layoutSize(com.xoeris.raven.res.ArscTable.Value v, ApkResourceStore store) {
        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_DIMENSION) return Math.round(Resources.decodeDimensionPx(v.data));
        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_REFERENCE) return Math.round(dimen(v, store));
        return v.data == -1 || v.data == -2 ? v.data : ViewGroup.LayoutParams.WRAP_CONTENT;
    }

    private static float dimen(com.xoeris.raven.res.ArscTable.Value v, ApkResourceStore store) {
        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_DIMENSION) return Resources.decodeDimensionPx(v.data);
        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_REFERENCE && store != null) {
            Integer raw = store.getIntValue(v.data);
            if (raw != null) return Resources.decodeDimensionPx(raw);
        }
        return v.data;
    }

    private static Integer color(com.xoeris.raven.res.ArscTable.Value v, ApkResourceStore store) {
        if (v.type >= 0x1C && v.type <= 0x1F) return v.data;
        if (v.type == com.xoeris.raven.res.ArscTable.TYPE_REFERENCE && store != null) return store.getIntValue(v.data);
        return null;
    }
}
