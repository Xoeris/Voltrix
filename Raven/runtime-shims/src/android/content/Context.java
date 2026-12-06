package android.content;

import com.xoeris.raven.gen.ContextLenient;

/** Framework Context. Unimplemented methods come from the generated lenient base (default values). */
public abstract class Context extends ContextLenient {
    public static final int MODE_PRIVATE = 0x0000;
    public static final int MODE_WORLD_READABLE = 0x0001;
    public static final int MODE_WORLD_WRITEABLE = 0x0002;
    public static final int MODE_APPEND = 0x8000;
    public static final int MODE_MULTI_PROCESS = 0x0004;
    public static final int MODE_ENABLE_WRITE_AHEAD_LOGGING = 0x0008;
    public static final int BIND_AUTO_CREATE = 0x0001;
    public static final int CONTEXT_INCLUDE_CODE = 0x0001;
    public static final int CONTEXT_IGNORE_SECURITY = 0x0002;
    public static final int CONTEXT_RESTRICTED = 0x0004;
}
