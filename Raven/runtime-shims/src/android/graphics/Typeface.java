package android.graphics;

import java.awt.Font;

public final class Typeface extends com.xoeris.raven.gen.TypefaceBase {
    public static final int NORMAL = 0;
    public static final int BOLD = 1;
    public static final int ITALIC = 2;
    public static final int BOLD_ITALIC = 3;

    public static final Typeface DEFAULT = new Typeface(Font.SANS_SERIF, NORMAL);
    public static final Typeface DEFAULT_BOLD = new Typeface(Font.SANS_SERIF, BOLD);
    public static final Typeface SANS_SERIF = DEFAULT;
    public static final Typeface MONOSPACE = new Typeface(Font.MONOSPACED, NORMAL);

    private final String family;
    private final int style;

    private Typeface(String family, int style) {
        this.family = family;
        this.style = style;
    }

    public static Typeface create(Typeface base, int style) {
        String fam = base != null ? base.family : Font.SANS_SERIF;
        return new Typeface(fam, style);
    }

    public Font toAwtFont(float sizePx) {
        int awtStyle = Font.PLAIN;
        if ((style & BOLD) != 0) awtStyle |= Font.BOLD;
        if ((style & ITALIC) != 0) awtStyle |= Font.ITALIC;
        return new Font(family, awtStyle, Math.max(1, Math.round(sizePx)));
    }
}
