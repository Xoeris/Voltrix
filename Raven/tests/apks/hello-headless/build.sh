#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
SDK_ROOT="${ANDROID_HOME:-/opt/android-sdk}"
BUILD_TOOLS="${SDK_ROOT}/build-tools/36.0.0"
ANDROID_JAR="${SDK_ROOT}/platforms/android-34/android.jar"

OUT_DIR="$SCRIPT_DIR/build"
CLASSES_DIR="$OUT_DIR/classes"
APK_OUT="$OUT_DIR/hello-headless.apk"

rm -rf "$OUT_DIR"
mkdir -p "$CLASSES_DIR"

# 1. Compile Java sources against real Android 14 (API 34) android.jar
javac --release 11 -cp "$ANDROID_JAR" -d "$CLASSES_DIR" \
    "$SCRIPT_DIR/src/com/xoeris/raven/hello/MainActivity.java"

# 2. Dex with real Android d8
"$BUILD_TOOLS/d8" --min-api 21 --output "$OUT_DIR" \
    $(find "$CLASSES_DIR" -name '*.class' | sort)

# 3. Package binary AndroidManifest.xml with aapt2
"$BUILD_TOOLS/aapt2" link -I "$ANDROID_JAR" \
    --manifest "$SCRIPT_DIR/AndroidManifest.xml" \
    -o "$APK_OUT"

# 4. Add classes.dex into the APK
(cd "$OUT_DIR" && zip -q -u "$APK_OUT" classes.dex)

printf 'Built real Android test APK: %s\n' "$APK_OUT"
