package android.graphics;

import java.awt.image.BufferedImage;
import java.awt.image.DataBufferInt;
import java.util.Arrays;

public final class Bitmap extends com.xoeris.raven.gen.BitmapBase {
    public enum Config { ALPHA_8, RGB_565, ARGB_4444, ARGB_8888, RGBA_F16, HARDWARE, RGBA_1010102 }

    private final BufferedImage image;
    private final int[] pixels;

    private Bitmap(int width, int height) {
        this.image = new BufferedImage(Math.max(1, width), Math.max(1, height), BufferedImage.TYPE_INT_ARGB);
        this.pixels = ((DataBufferInt) image.getRaster().getDataBuffer()).getData();
    }

    public static Bitmap createBitmap(int width, int height, Config config) {
        return new Bitmap(width, height);
    }

    public int getWidth() { return image.getWidth(); }
    public int getHeight() { return image.getHeight(); }

    public int getPixel(int x, int y) {
        return image.getRGB(x, y);
    }

    public void setPixel(int x, int y, int color) {
        image.setRGB(x, y, color);
    }

    public void eraseColor(int color) {
        Arrays.fill(pixels, color);
    }

    public int[] getRawArgbPixels() {
        return pixels;
    }

    BufferedImage getBufferedImage() {
        return image;
    }
}
