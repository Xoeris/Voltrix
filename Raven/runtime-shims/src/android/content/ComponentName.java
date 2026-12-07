package android.content;

/** Package + class name pair identifying an app component. */
public final class ComponentName extends com.xoeris.raven.gen.ComponentNameBase {
    private final String pkg, cls;

    public ComponentName(String pkg, String cls) {
        if (pkg == null) throw new NullPointerException("package name is null");
        if (cls == null) throw new NullPointerException("class name is null");
        this.pkg = pkg; this.cls = cls;
    }
    public ComponentName(Context ctx, String cls) { this(ctx.getPackageName(), cls); }
    public ComponentName(Context ctx, Class<?> cls) { this(ctx.getPackageName(), cls.getName()); }

    public String getPackageName() { return pkg; }
    public String getClassName() { return cls; }
    public String getShortClassName() { return cls.startsWith(pkg) && cls.length() > pkg.length() && cls.charAt(pkg.length()) == '.' ? cls.substring(pkg.length()) : cls; }
    public String flattenToString() { return pkg + "/" + cls; }
    public String flattenToShortString() { return pkg + "/" + getShortClassName(); }
    public ComponentName clone() { return new ComponentName(pkg, cls); }
    public static ComponentName unflattenFromString(String s) {
        int i = s.indexOf('/');
        if (i < 0 || i + 1 >= s.length()) return null;
        String p = s.substring(0, i), c = s.substring(i + 1);
        if (c.length() > 0 && c.charAt(0) == '.') c = p + c;
        return new ComponentName(p, c);
    }
    public static ComponentName createRelative(String pkg, String cls) { return new ComponentName(pkg, cls.startsWith(".") ? pkg + cls : cls); }
    public int compareTo(ComponentName o) { int c = pkg.compareTo(o.pkg); return c != 0 ? c : cls.compareTo(o.cls); }
    @Override public boolean equals(Object o) { return o instanceof ComponentName c && c.pkg.equals(pkg) && c.cls.equals(cls); }
    @Override public int hashCode() { return pkg.hashCode() * 31 + cls.hashCode(); }
    @Override public String toString() { return "ComponentInfo{" + pkg + "/" + cls + "}"; }
}
