import jdk.internal.org.objectweb.asm.*;
import java.io.*;
import java.nio.file.*;
import java.util.*;
import java.util.jar.*;
import java.util.zip.*;

/**
 * Rewrites the SDK stub android.jar into a "lenient" jar: every method body returns a default value and every constructor
 * calls a super constructor with default arguments, instead of throwing "Stub!". Local build artifact, never bundled.
 *
 * Run: java --add-exports java.base/jdk.internal.org.objectweb.asm=ALL-UNNAMED Lenient.java <in.jar> <out.jar>
 */
public class Lenient {
    static final Map<String, byte[]> CLASSES = new HashMap<>();
    static final Map<String, List<String>> CTORS = new HashMap<>();   // class -> constructor descriptors
    static final Map<String, String> SUPER = new HashMap<>();
    static final Map<String, String> BUILDABLE = new HashMap<>();   // concrete class -> its shortest public constructor

    public static void main(String[] a) throws Exception {
        List<String> order = new ArrayList<>();
        try (ZipFile in = new ZipFile(a[0])) {
            for (var e = in.entries(); e.hasMoreElements();) {
                ZipEntry ze = e.nextElement();
                if (!ze.getName().endsWith(".class")) continue;
                byte[] b = in.getInputStream(ze).readAllBytes();
                String name = ze.getName().substring(0, ze.getName().length() - 6);
                CLASSES.put(name, b);
                order.add(name);
                ClassReader cr = new ClassReader(b);
                SUPER.put(name, cr.getSuperName());
                List<String> ctors = new ArrayList<>();
                cr.accept(new ClassVisitor(Opcodes.ASM9) {
                    @Override public MethodVisitor visitMethod(int acc, String n, String d, String s, String[] ex) {
                        if (n.equals("<init>") && (acc & (Opcodes.ACC_PUBLIC | Opcodes.ACC_PROTECTED)) != 0) ctors.add(d);
                        return null;
                    }
                }, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);
                CTORS.put(name, ctors);
                if ((cr.getAccess() & (Opcodes.ACC_ABSTRACT | Opcodes.ACC_INTERFACE | Opcodes.ACC_ENUM)) == 0) {
                    cr.accept(new ClassVisitor(Opcodes.ASM9) {
                        @Override public MethodVisitor visitMethod(int acc, String n, String d, String s, String[] ex) {
                            if (n.equals("<init>") && (acc & Opcodes.ACC_PUBLIC) != 0) {
                                String old = BUILDABLE.get(name);
                                if (old == null || Type.getArgumentTypes(d).length < Type.getArgumentTypes(old).length) BUILDABLE.put(name, d);
                            }
                            return null;
                        }
                    }, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);
                }
            }
        }
        int done = 0, skipped = 0;
        try (JarOutputStream out = new JarOutputStream(Files.newOutputStream(Path.of(a[1])))) {
            for (String name : order) {
                byte[] b = CLASSES.get(name);
                byte[] r;
                try { r = rewrite(name, b); } catch (RuntimeException ex) { r = null; if (skipped < 3) System.err.println(name + ": " + ex); }
                if (r == null) { skipped++; r = b; }   // enums etc.: keep the original stub class
                out.putNextEntry(new ZipEntry(name + ".class"));
                out.write(r);
                out.closeEntry();
                done++;
            }
        }
        System.out.println("lenient: " + done + " classes rewritten, " + skipped + " skipped");
    }

    static byte[] rewrite(String className, byte[] bytes) {
        ClassReader cr = new ClassReader(bytes);
        if ((cr.getAccess() & Opcodes.ACC_ENUM) != 0) return null;
        ClassWriter cw = new ClassWriter(ClassWriter.COMPUTE_MAXS);
        cr.accept(new ClassVisitor(Opcodes.ASM9, cw) {
            @Override public MethodVisitor visitMethod(int acc, String n, String d, String sig, String[] ex) {
                if ((acc & Opcodes.ACC_ABSTRACT) != 0) return super.visitMethod(acc, n, d, sig, ex);
                final MethodVisitor target = super.visitMethod(acc & ~Opcodes.ACC_NATIVE, n, d, sig, ex);
                return new MethodVisitor(Opcodes.ASM9, null) {   // discard the stub body, emit our own at visitEnd
                    @Override public void visitEnd() {
                        target.visitCode();
                        if (n.equals("<clinit>")) { target.visitInsn(Opcodes.RETURN); }
                        else if (n.equals("<init>")) { emitCtor(target, className, d); }
                        else if (className.equals("android/view/Window") && emitWindow(target, n, d)) { }
                        else if (className.equals("android/content/res/Resources$Theme") && emitTheme(target, n, d)) { }
                        else if ((acc & Opcodes.ACC_STATIC) != 0 && STATIC_HOOKS.containsKey(className + "." + n)) { emitStaticHook(target, STATIC_HOOKS.get(className + "." + n), n, d); }
                        // Builder chaining: a stub setter must hand back the builder, not null.
                        else if ((acc & Opcodes.ACC_STATIC) == 0 && className.endsWith("Builder") && Type.getReturnType(d).getDescriptor().equals("L" + className + ";")) {
                            target.visitVarInsn(Opcodes.ALOAD, 0);
                            target.visitInsn(Opcodes.ARETURN);
                        }
                        // ...and build()/create() must hand back an object when the product has a public constructor.
                        else if ((acc & Opcodes.ACC_STATIC) == 0 && className.endsWith("Builder") && (n.equals("build") || n.equals("create"))
                                && Type.getReturnType(d).getSort() == Type.OBJECT && BUILDABLE.containsKey(Type.getReturnType(d).getInternalName())) {
                            String product = Type.getReturnType(d).getInternalName(), ctor = BUILDABLE.get(product);
                            target.visitTypeInsn(Opcodes.NEW, product);
                            target.visitInsn(Opcodes.DUP);
                            for (Type t : Type.getArgumentTypes(ctor)) pushDefault(target, t);
                            target.visitMethodInsn(Opcodes.INVOKESPECIAL, product, "<init>", ctor, false);
                            target.visitInsn(Opcodes.ARETURN);
                        }
                        else emitDefault(target, Type.getReturnType(d));
                        target.visitMaxs(0, 0);
                        target.visitEnd();
                    }
                };
            }
            @Override public void visitEnd() {
                if (className.equals("android/view/Window")) {
                    super.visitField(Opcodes.ACC_PRIVATE, "ravenCallback", "Landroid/view/Window$Callback;", null, null).visitEnd();
                    super.visitField(Opcodes.ACC_PRIVATE, "ravenAttrs", "Landroid/view/WindowManager$LayoutParams;", null, null).visitEnd();
                }
                super.visitEnd();
            }
        }, ClassReader.SKIP_FRAMES);
        return cw.toByteArray();
    }

    /** Static SDK methods whose real behaviour lives in a hand-written hooks class with the same name and signature. */
    static final Map<String, String> STATIC_HOOKS = new HashMap<>();
    static {
        for (String m : new String[] { "applyDimension", "complexToFloat", "complexToDimension", "complexToDimensionPixelSize", "complexToDimensionPixelOffset" })
            STATIC_HOOKS.put("android/util/TypedValue." + m, "android/util/TypedValueHooks");
        STATIC_HOOKS.put("android/util/Xml.asAttributeSet", "android/util/XmlHooks");
    }

    static void emitStaticHook(MethodVisitor mv, String owner, String n, String d) {
        int slot = 0;
        for (Type t : Type.getArgumentTypes(d)) { mv.visitVarInsn(t.getOpcode(Opcodes.ILOAD), slot); slot += t.getSize(); }
        mv.visitMethodInsn(Opcodes.INVOKESTATIC, owner, n, d, false);
        mv.visitInsn(Type.getReturnType(d).getOpcode(Opcodes.IRETURN));
    }

    /** Resources.Theme is final; its methods call android.content.res.ThemeHooks with the Theme (as Object) first. */
    static boolean emitTheme(MethodVisitor mv, String n, String d) {
        switch (n + d) {
            case "applyStyle(IZ)V", "setTo(Landroid/content/res/Resources$Theme;)V",
                 "obtainStyledAttributes([I)Landroid/content/res/TypedArray;",
                 "obtainStyledAttributes(I[I)Landroid/content/res/TypedArray;",
                 "obtainStyledAttributes(Landroid/util/AttributeSet;[III)Landroid/content/res/TypedArray;",
                 "resolveAttribute(ILandroid/util/TypedValue;Z)Z", "getResources()Landroid/content/res/Resources;" -> { }
            default -> { return false; }
        }
        Type[] args = Type.getArgumentTypes(d);
        StringBuilder hook = new StringBuilder("(Ljava/lang/Object;");
        mv.visitVarInsn(Opcodes.ALOAD, 0);
        int slot = 1;
        for (Type t : args) {
            mv.visitVarInsn(t.getOpcode(Opcodes.ILOAD), slot);
            slot += t.getSize();
            hook.append(t.getDescriptor().equals("Landroid/content/res/Resources$Theme;") ? "Ljava/lang/Object;" : t.getDescriptor());
        }
        hook.append(')').append(Type.getReturnType(d).getDescriptor());
        mv.visitMethodInsn(Opcodes.INVOKESTATIC, "android/content/res/ThemeHooks", n, hook.toString(), false);
        mv.visitInsn(Type.getReturnType(d).getOpcode(Opcodes.IRETURN));
        return true;
    }

    /** Window keeps its Callback and attributes (real fields), because those methods are final and apps rely on them. */
    static boolean emitWindow(MethodVisitor mv, String n, String d) {
        String W = "android/view/Window", CB = "Landroid/view/Window$Callback;", LP = "Landroid/view/WindowManager$LayoutParams;";
        if (n.equals("getCallback") && d.equals("()" + CB)) {
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitFieldInsn(Opcodes.GETFIELD, W, "ravenCallback", CB); mv.visitInsn(Opcodes.ARETURN); return true;
        }
        if (n.equals("setCallback") && d.equals("(" + CB + ")V")) {
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitVarInsn(Opcodes.ALOAD, 1); mv.visitFieldInsn(Opcodes.PUTFIELD, W, "ravenCallback", CB); mv.visitInsn(Opcodes.RETURN); return true;
        }
        if (n.equals("getAttributes") && d.equals("()" + LP)) {
            Label has = new Label();
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitFieldInsn(Opcodes.GETFIELD, W, "ravenAttrs", LP); mv.visitJumpInsn(Opcodes.IFNONNULL, has);
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitTypeInsn(Opcodes.NEW, "android/view/WindowManager$LayoutParams"); mv.visitInsn(Opcodes.DUP);
            mv.visitMethodInsn(Opcodes.INVOKESPECIAL, "android/view/WindowManager$LayoutParams", "<init>", "()V", false);
            mv.visitFieldInsn(Opcodes.PUTFIELD, W, "ravenAttrs", LP);
            mv.visitLabel(has);
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitFieldInsn(Opcodes.GETFIELD, W, "ravenAttrs", LP); mv.visitInsn(Opcodes.ARETURN); return true;
        }
        if (n.equals("setAttributes") && d.equals("(" + LP + ")V")) {
            mv.visitVarInsn(Opcodes.ALOAD, 0); mv.visitVarInsn(Opcodes.ALOAD, 1); mv.visitFieldInsn(Opcodes.PUTFIELD, W, "ravenAttrs", LP); mv.visitInsn(Opcodes.RETURN); return true;
        }
        return false;
    }

    static void pushDefault(MethodVisitor mv, Type t) {
        switch (t.getSort()) {
            case Type.BOOLEAN, Type.BYTE, Type.CHAR, Type.SHORT, Type.INT -> mv.visitInsn(Opcodes.ICONST_0);
            case Type.LONG -> mv.visitInsn(Opcodes.LCONST_0);
            case Type.FLOAT -> mv.visitInsn(Opcodes.FCONST_0);
            case Type.DOUBLE -> mv.visitInsn(Opcodes.DCONST_0);
            default -> mv.visitInsn(Opcodes.ACONST_NULL);
        }
    }

    static void emitDefault(MethodVisitor mv, Type ret) {
        if (ret.getSort() == Type.VOID) { mv.visitInsn(Opcodes.RETURN); return; }
        pushDefault(mv, ret);
        mv.visitInsn(ret.getOpcode(Opcodes.IRETURN));
    }

    static void emitCtor(MethodVisitor mv, String cls, String desc) {
        String sup = SUPER.get(cls);
        if (sup == null) sup = "java/lang/Object";
        List<String> supCtors = CTORS.get(sup);
        // Forward the longest leading run of the arguments that the super class has a constructor for: views keep their
        // Context and AttributeSet, and e.g. LayoutParams(w, h, gravity) still sets the parent's width and height.
        Type[] mine = Type.getArgumentTypes(desc);
        for (int n = mine.length; n > 0 && supCtors != null; n--) {
            String prefix = Type.getMethodDescriptor(Type.VOID_TYPE, Arrays.copyOf(mine, n));
            if (!supCtors.contains(prefix)) continue;
            mv.visitVarInsn(Opcodes.ALOAD, 0);
            int slot = 1;
            for (int i = 0; i < n; i++) { mv.visitVarInsn(mine[i].getOpcode(Opcodes.ILOAD), slot); slot += mine[i].getSize(); }
            mv.visitMethodInsn(Opcodes.INVOKESPECIAL, sup, "<init>", prefix, false);
            mv.visitInsn(Opcodes.RETURN);
            return;
        }
        String superDesc = pickSuperCtor(sup);
        mv.visitVarInsn(Opcodes.ALOAD, 0);
        for (Type t : Type.getArgumentTypes(superDesc)) pushDefault(mv, t);
        mv.visitMethodInsn(Opcodes.INVOKESPECIAL, sup, "<init>", superDesc, false);
        mv.visitInsn(Opcodes.RETURN);
    }

    static String pickSuperCtor(String sup) {
        List<String> list = CTORS.get(sup);
        if (list == null) {   // JDK class
            try {
                Class<?> c = Class.forName(sup.replace('/', '.'), false, ClassLoader.getPlatformClassLoader());
                String best = null; int bestN = 99;
                for (var k : c.getDeclaredConstructors()) {
                    int m = k.getModifiers();
                    if (!java.lang.reflect.Modifier.isPublic(m) && !java.lang.reflect.Modifier.isProtected(m)) continue;
                    if (k.getParameterCount() < bestN) { bestN = k.getParameterCount(); best = Type.getConstructorDescriptor(k); }
                }
                return best != null ? best : "()V";
            } catch (Throwable t) { return "()V"; }
        }
        String best = "()V"; int bestN = 99;
        for (String d : list) { int n = Type.getArgumentTypes(d).length; if (n < bestN) { bestN = n; best = d; } }
        return best;
    }
}
