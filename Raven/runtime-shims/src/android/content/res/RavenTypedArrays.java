package android.content.res;

/** Same-package helper: TypedArray's constructor is package-private. Yields an empty array (no attributes set). */
public final class RavenTypedArrays {
    private RavenTypedArrays() {}
    public static TypedArray empty() { return new TypedArray(); }
}
