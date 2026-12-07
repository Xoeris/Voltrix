#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
OUT_JAR="${1:-$SCRIPT_DIR/build/raven-shims.jar}"
CLASSES_DIR="$SCRIPT_DIR/build/classes"

rm -rf "$CLASSES_DIR"
mkdir -p "$CLASSES_DIR" "$(dirname -- "$OUT_JAR")"

# Complete "lenient" bases for the big framework classes, generated from the local SDK stub signatures (not bundled).
GEN_DIR="$SCRIPT_DIR/build/gen"
STUB_JAR="${ANDROID_HOME:-/opt/android-sdk}/platforms/android-34/android.jar"
SHIMGEN="$SCRIPT_DIR/../tools/shimgen/shimgen.py"
rm -rf "$GEN_DIR"
if [[ -f "$STUB_JAR" ]]; then
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.content.Context ContextLenient java.lang.Object
    python3 "$SHIMGEN" "$GEN_DIR" delegate android.content.ContextWrapper ContextWrapperBase android.content.Context
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.view.ContextThemeWrapper ContextThemeWrapperBase android.content.ContextWrapper
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.app.Application ApplicationBase android.content.ContextWrapper
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.content.res.Resources ResourcesBase java.lang.Object
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.content.pm.PackageManager PackageManagerBase android.content.pm.PackageManager
    python3 "$SHIMGEN" "$GEN_DIR" defaults android.app.Activity ActivityBase android.view.ContextThemeWrapper \
        'android.view.LayoutInflater$Factory2' 'android.view.Window$Callback' 'android.view.KeyEvent$Callback' \
        'android.view.View$OnCreateContextMenuListener' android.content.ComponentCallbacks2
    # Hand-written shims that shadow SDK classes extend a generated base so every SDK method still exists.
    for cls in android.util.Log android.os.Looper android.os.MessageQueue android.os.Message android.os.Handler android.os.Bundle \
               android.view.View android.view.ViewGroup android.view.LayoutInflater android.view.KeyEvent android.view.MotionEvent \
               android.view.Gravity android.widget.Button android.widget.TextView android.widget.LinearLayout android.widget.FrameLayout android.widget.RelativeLayout android.graphics.Typeface \
               android.graphics.Rect android.graphics.Color android.graphics.Paint android.graphics.Bitmap android.graphics.RectF \
               android.graphics.Canvas android.animation.ValueAnimator android.content.Intent android.content.ComponentName android.view.ViewConfiguration android.view.Choreographer android.content.res.AssetManager android.os.SystemClock android.content.res.Configuration android.os.LocaleList; do
        python3 "$SHIMGEN" "$GEN_DIR" auto "$cls"
    done
else
    echo "warning: $STUB_JAR missing; framework shims will be incomplete" >&2
fi
mapfile -t JAVA_FILES < <(find "$SCRIPT_DIR/src" -name '*.java' -not -path '*/com/xoeris/raven/res/*' | sort)
CP_ARGS=(); [[ -f "$STUB_JAR" ]] && CP_ARGS=(-cp "$STUB_JAR")
# Pass 1: generated bases against the SDK stubs only (hand-written shims would hide the stubs' nested types, e.g. Resources.Theme).
if [[ -d "$GEN_DIR" ]]; then
    mapfile -t GEN_FILES < <(find "$GEN_DIR" "$SCRIPT_DIR/src/com/xoeris/raven/res" -name '*.java' | sort)
    javac --release 17 -nowarn "${CP_ARGS[@]}" -d "$CLASSES_DIR" "${GEN_FILES[@]}"
    CP_ARGS=(-cp "$CLASSES_DIR:$STUB_JAR")
fi
# Pass 2: hand-written shims on top.
javac --release 17 -nowarn "${CP_ARGS[@]}" -d "$CLASSES_DIR" "${JAVA_FILES[@]}"
jar cf "$OUT_JAR" -C "$CLASSES_DIR" .
if [[ -f "$STUB_JAR" ]]; then
    java --add-exports java.base/jdk.internal.org.objectweb.asm=ALL-UNNAMED "$SCRIPT_DIR/../tools/shimgen/Lenient.java" \
        "$STUB_JAR" "$(dirname -- "$OUT_JAR")/android-lenient.jar"
fi
printf 'Built %s (%d classes)\n' "$OUT_JAR" "$(find "$CLASSES_DIR" -name '*.class' | wc -l)"
