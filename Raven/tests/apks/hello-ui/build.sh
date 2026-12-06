#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
SDK_ROOT="${ANDROID_HOME:-/opt/android-sdk}"
BUILD_TOOLS="${SDK_ROOT}/build-tools/36.0.0"
ANDROID_JAR="${SDK_ROOT}/platforms/android-34/android.jar"

OUT_DIR="$SCRIPT_DIR/build"
FLAT_DIR="$OUT_DIR/flat"
GEN_DIR="$OUT_DIR/gen"
CLASSES_DIR="$OUT_DIR/classes"
APK_OUT="$OUT_DIR/hello-ui.apk"

rm -rf "$OUT_DIR"
mkdir -p "$FLAT_DIR" "$GEN_DIR" "$CLASSES_DIR"

# 1. Compile XML resources with aapt2
"$BUILD_TOOLS/aapt2" compile --dir "$SCRIPT_DIR/res" -o "$FLAT_DIR/res.zip"

# 2. Link resources + binary AndroidManifest.xml + generate R.java
"$BUILD_TOOLS/aapt2" link -I "$ANDROID_JAR" \
    --manifest "$SCRIPT_DIR/AndroidManifest.xml" \
    --java "$GEN_DIR" \
    -o "$APK_OUT" \
    "$FLAT_DIR/res.zip"

# 3. Compile R.java and MainActivity.java against Android 14 android.jar
javac --release 11 -cp "$ANDROID_JAR" -d "$CLASSES_DIR" \
    "$GEN_DIR/com/xoeris/raven/helloui/R.java" \
    "$SCRIPT_DIR/src/com/xoeris/raven/helloui/MainActivity.java"

# 4. Dex with real Android d8
"$BUILD_TOOLS/d8" --min-api 21 --lib "$ANDROID_JAR" --output "$OUT_DIR" \
    $(find "$CLASSES_DIR" -name '*.class' | sort)

# 5. Bundle classes.dex into the APK
(cd "$OUT_DIR" && zip -q -u "$APK_OUT" classes.dex)

printf 'Built real Android UI test APK: %s\n' "$APK_OUT"
