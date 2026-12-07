package android.graphics;

import java.awt.Graphics2D;
import java.awt.image.BufferedImage;

public class Paint extends com.xoeris.raven.gen.PaintBase {
    public enum Style { FILL, STROKE, FILL_AND_STROKE }

    public static class FontMetrics { public float top, ascent, descent, bottom, leading; }

    public static class FontMetricsInt { public int top, ascent, descent, bottom, leading; }

    public float getFontMetrics(FontMetrics out) {
        float a = ascent(), d = descent();
        if (out != null) { out.ascent = a; out.top = a; out.descent = d; out.bottom = d; out.leading = 0; }
        return d - a;
    }

    public FontMetrics getFontMetrics() { FontMetrics m = new FontMetrics(); getFontMetrics(m); return m; }

    public int getFontMetricsInt(FontMetricsInt out) {
        int a = (int) Math.floor(ascent()), d = (int) Math.ceil(descent());
        if (out != null) { out.ascent = a; out.top = a; out.descent = d; out.bottom = d; out.leading = 0; }
        return d - a;
    }

    public FontMetricsInt getFontMetricsInt() { FontMetricsInt m = new FontMetricsInt(); getFontMetricsInt(m); return m; }
    public float getFontSpacing() { return descent() - ascent(); }

    private static final BufferedImage METRICS_IMG = new BufferedImage(1, 1, BufferedImage.TYPE_INT_ARGB);

    private int color = Color.BLACK;
    private Style style = Style.FILL;
    private float strokeWidth = 1.0f;
    private float textSize = 16.0f;
    private boolean antiAlias = true;
    private Typeface typeface = Typeface.DEFAULT;

    public Paint() {}
    public Paint(int flags) {}
    public Paint(Paint other) { set(other); }

    public void set(Paint other) {
        color = other.color; style = other.style; strokeWidth = other.strokeWidth;
        textSize = other.textSize; antiAlias = other.antiAlias; typeface = other.typeface;
    }

    public int getColor() { return color; }
    public void setColor(int color) { this.color = color; }

    public Style getStyle() { return style; }
    public void setStyle(Style style) { this.style = style != null ? style : Style.FILL; }

    public float getStrokeWidth() { return strokeWidth; }
    public void setStrokeWidth(float width) { this.strokeWidth = width; }

    public float getTextSize() { return textSize; }
    public void setTextSize(float textSize) { this.textSize = textSize; }

    public boolean isAntiAlias() { return antiAlias; }
    public void setAntiAlias(boolean aa) { this.antiAlias = aa; }

    public Typeface getTypeface() { return typeface; }
    public Typeface setTypeface(Typeface tf) { this.typeface = tf != null ? tf : Typeface.DEFAULT; return this.typeface; }

    public float measureText(String text) {
        if (text == null || text.isEmpty()) return 0f;
        Graphics2D g = METRICS_IMG.createGraphics();
        try {
            java.awt.FontMetrics fm = g.getFontMetrics(typeface.toAwtFont(textSize));
            return fm.stringWidth(text);
        } finally {
            g.dispose();
        }
    }

    public float ascent() {
        Graphics2D g = METRICS_IMG.createGraphics();
        try {
            return -g.getFontMetrics(typeface.toAwtFont(textSize)).getAscent();
        } finally {
            g.dispose();
        }
    }

    public float descent() {
        Graphics2D g = METRICS_IMG.createGraphics();
        try {
            return g.getFontMetrics(typeface.toAwtFont(textSize)).getDescent();
        } finally {
            g.dispose();
        }
    }
}
