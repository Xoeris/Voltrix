/* Android's libjnigraphics. Pixel access needs a real android.graphics.Bitmap, which RAVEN does not have yet: every call reports failure. */
#define BAD_PARAMETER (-1)
int AndroidBitmap_getInfo(void *env, void *bitmap, void *info) { (void)env; (void)bitmap; (void)info; return BAD_PARAMETER; }
int AndroidBitmap_lockPixels(void *env, void *bitmap, void **pixels) { (void)env; (void)bitmap; (void)pixels; return BAD_PARAMETER; }
int AndroidBitmap_unlockPixels(void *env, void *bitmap) { (void)env; (void)bitmap; return BAD_PARAMETER; }
