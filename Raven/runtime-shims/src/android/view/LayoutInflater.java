package android.view;

import android.content.Context;
import android.content.res.Resources;
import android.graphics.Color;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import com.xoeris.raven.runtime.ApkResourceStore;

public class LayoutInflater extends com.xoeris.raven.gen.LayoutInflaterBase {
    private final Context context;

    private LayoutInflater(Context context) {
        this.context = context;
    }

    public static LayoutInflater from(Context context) {
        return new LayoutInflater(context);
    }

    public View inflate(int resource, ViewGroup root) {
        Resources res = context.getResources();
        ApkResourceStore store = res != null ? res.getStore() : null;
        if (store == null) {
            throw new IllegalStateException("No APK resources loaded for LayoutInflater.");
        }
        ApkResourceStore.AxmlNode rootNode = store.loadLayout(resource);
        if (rootNode == null) {
            throw new IllegalArgumentException("Layout resource not found: 0x" + Integer.toHexString(resource));
        }
        View inflated = inflateNode(rootNode, root);
        if (root != null) {
            root.addView(inflated);
        }
        return inflated;
    }

    private View inflateNode(ApkResourceStore.AxmlNode node, ViewGroup parent) {
        View view = createViewByTag(node.name);
        Resources res = context.getResources();
        ApkResourceStore store = res.getStore();

        int lpW = ViewGroup.LayoutParams.WRAP_CONTENT;
        int lpH = ViewGroup.LayoutParams.WRAP_CONTENT;
        int margin = 0, marginTop = 0, marginBottom = 0;

        for (ApkResourceStore.AxmlAttr a : node.attrs) {
            switch (a.name()) {
                case "id" -> view.setId(a.data());
                case "layout_width" -> lpW = decodeLayoutSize(a);
                case "layout_height" -> lpH = decodeLayoutSize(a);
                case "layout_margin" -> margin = Math.round(decodeDimen(a, store));
                case "layout_marginTop" -> marginTop = Math.round(decodeDimen(a, store));
                case "layout_marginBottom" -> marginBottom = Math.round(decodeDimen(a, store));
                case "padding" -> {
                    int p = Math.round(decodeDimen(a, store));
                    view.setPadding(p, p, p, p);
                }
                case "background" -> {
                    Integer c = decodeColor(a, store);
                    if (c != null) view.setBackgroundColor(c);
                }
                case "orientation" -> {
                    if (view instanceof LinearLayout ll) {
                        ll.setOrientation(a.data());
                    }
                }
                case "gravity" -> {
                    if (view instanceof LinearLayout ll) ll.setGravity(a.data());
                    else if (view instanceof TextView tv) tv.setGravity(a.data());
                }
                case "text" -> {
                    if (view instanceof TextView tv) {
                        if (a.dataType() == 0x01) {
                            tv.setText(res.getString(a.data()));
                        } else if (a.rawValue() != null) {
                            tv.setText(a.rawValue());
                        }
                    }
                }
                case "textSize" -> {
                    if (view instanceof TextView tv) {
                        tv.setTextSize(decodeDimen(a, store));
                    }
                }
                case "textColor" -> {
                    if (view instanceof TextView tv) {
                        Integer c = decodeColor(a, store);
                        if (c != null) tv.setTextColor(c);
                    }
                }
            }
        }

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(lpW, lpH);
        lp.setMargins(margin, marginTop != 0 ? marginTop : margin, margin, marginBottom != 0 ? marginBottom : margin);
        view.setLayoutParams(lp);

        if (view instanceof ViewGroup vg) {
            for (ApkResourceStore.AxmlNode childNode : node.children) {
                View child = inflateNode(childNode, vg);
                vg.addView(child, child.getLayoutParams());
            }
        }
        return view;
    }

    private View createViewByTag(String tag) {
        return switch (tag) {
            case "LinearLayout", "android.widget.LinearLayout" -> new LinearLayout(context);
            case "Button", "android.widget.Button" -> new Button(context);
            case "TextView", "android.widget.TextView" -> new TextView(context);
            default -> new View(context);
        };
    }

    private static int decodeLayoutSize(ApkResourceStore.AxmlAttr a) {
        if (a.dataType() == 0x10) {
            return a.data(); // MATCH_PARENT (-1) or WRAP_CONTENT (-2)
        }
        if (a.dataType() == 0x05) {
            return Math.round(Resources.decodeDimensionPx(a.data()));
        }
        return ViewGroup.LayoutParams.WRAP_CONTENT;
    }

    private static float decodeDimen(ApkResourceStore.AxmlAttr a, ApkResourceStore store) {
        if (a.dataType() == 0x05) return Resources.decodeDimensionPx(a.data());
        if (a.dataType() == 0x01 && store != null) {
            Integer raw = store.getIntValue(a.data());
            if (raw != null) return Resources.decodeDimensionPx(raw);
        }
        return a.data();
    }

    private static Integer decodeColor(ApkResourceStore.AxmlAttr a, ApkResourceStore store) {
        if (a.dataType() >= 0x1C && a.dataType() <= 0x1F) return a.data();
        if (a.dataType() == 0x01 && store != null) return store.getIntValue(a.data());
        if (a.rawValue() != null && a.rawValue().startsWith("#")) return Color.parseColor(a.rawValue());
        return null;
    }
}
