package android.graphics;

import java.awt.FontMetrics;
import java.awt.Graphics2D;
import java.awt.image.BufferedImage;

public class Paint extends com.xoeris.raven.gen.PaintBase {
    public enum Style { FILL, STROKE, FILL_AND_STROKE }

    private static final BufferedImage METRICS_IMG = new BufferedImage(1, 1, BufferedImage.TYPE_INT_ARGB);

    private int color = Color.BLACK;
    private Style style = Style.FILL;
    private float strokeWidth = 1.0f;
    private float textSize = 16.0f;
    private boolean antiAlias = true;
    private Typeface typeface = Typeface.DEFAULT;

    public Paint() {}
    public Paint(int flags) {}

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
            FontMetrics fm = g.getFontMetrics(typeface.toAwtFont(textSize));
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
