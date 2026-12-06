package android.graphics;

import java.awt.BasicStroke;
import java.awt.Graphics2D;
import java.awt.RenderingHints;
import java.awt.Shape;
import java.awt.geom.AffineTransform;
import java.util.ArrayDeque;
import java.util.Deque;

public class Canvas extends com.xoeris.raven.gen.CanvasBase {
    private final Bitmap bitmap;
    private final Graphics2D g;
    private final Deque<State> stack = new ArrayDeque<>();

    private record State(AffineTransform transform, Shape clip) {}

    public Canvas(Bitmap bitmap) {
        this.bitmap = bitmap;
        this.g = bitmap.getBufferedImage().createGraphics();
        this.g.setRenderingHint(RenderingHints.KEY_ANTIALIASING, RenderingHints.VALUE_ANTIALIAS_ON);
        this.g.setRenderingHint(RenderingHints.KEY_TEXT_ANTIALIASING, RenderingHints.VALUE_TEXT_ANTIALIAS_ON);
    }

    public int getWidth() { return bitmap.getWidth(); }
    public int getHeight() { return bitmap.getHeight(); }

    public int save() {
        stack.push(new State(g.getTransform(), g.getClip()));
        return stack.size();
    }

    public void restore() {
        if (!stack.isEmpty()) {
            State s = stack.pop();
            g.setTransform(s.transform());
            g.setClip(s.clip());
        }
    }

    public void translate(float dx, float dy) {
        g.translate(dx, dy);
    }

    public boolean clipRect(int left, int top, int right, int bottom) {
        g.clipRect(left, top, Math.max(0, right - left), Math.max(0, bottom - top));
        return true;
    }

    public void drawColor(int color) {
        java.awt.Color prev = g.getColor();
        g.setColor(new java.awt.Color(color, true));
        g.fillRect(0, 0, bitmap.getWidth(), bitmap.getHeight());
        g.setColor(prev);
    }

    public void drawRect(float left, float top, float right, float bottom, Paint paint) {
        applyPaint(paint);
        int x = Math.round(left), y = Math.round(top);
        int w = Math.max(0, Math.round(right - left));
        int h = Math.max(0, Math.round(bottom - top));
        if (paint.getStyle() == Paint.Style.STROKE) {
            g.drawRect(x, y, w, h);
        } else {
            g.fillRect(x, y, w, h);
        }
    }

    public void drawRoundRect(RectF rect, float rx, float ry, Paint paint) {
        applyPaint(paint);
        int x = Math.round(rect.left), y = Math.round(rect.top);
        int w = Math.max(0, Math.round(rect.width()));
        int h = Math.max(0, Math.round(rect.height()));
        int arcW = Math.round(rx * 2), arcH = Math.round(ry * 2);
        if (paint.getStyle() == Paint.Style.STROKE) {
            g.drawRoundRect(x, y, w, h, arcW, arcH);
        } else {
            g.fillRoundRect(x, y, w, h, arcW, arcH);
        }
    }

    public void drawCircle(float cx, float cy, float radius, Paint paint) {
        applyPaint(paint);
        int d = Math.round(radius * 2);
        int x = Math.round(cx - radius), y = Math.round(cy - radius);
        if (paint.getStyle() == Paint.Style.STROKE) {
            g.drawOval(x, y, d, d);
        } else {
            g.fillOval(x, y, d, d);
        }
    }

    public void drawLine(float startX, float startY, float stopX, float stopY, Paint paint) {
        applyPaint(paint);
        g.drawLine(Math.round(startX), Math.round(startY), Math.round(stopX), Math.round(stopY));
    }

    public void drawText(String text, float x, float y, Paint paint) {
        if (text == null || text.isEmpty()) return;
        applyPaint(paint);
        g.setFont(paint.getTypeface().toAwtFont(paint.getTextSize()));
        g.drawString(text, x, y);
    }

    public void drawBitmap(Bitmap src, float left, float top, Paint paint) {
        if (src == null) return;
        g.drawImage(src.getBufferedImage(), Math.round(left), Math.round(top), null);
    }

    public void dispose() {
        g.dispose();
    }

    private void applyPaint(Paint paint) {
        g.setColor(new java.awt.Color(paint.getColor(), true));
        g.setStroke(new BasicStroke(Math.max(1f, paint.getStrokeWidth())));
        g.setRenderingHint(
                RenderingHints.KEY_ANTIALIASING,
                paint.isAntiAlias() ? RenderingHints.VALUE_ANTIALIAS_ON : RenderingHints.VALUE_ANTIALIAS_OFF);
    }
}
