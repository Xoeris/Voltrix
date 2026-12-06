#!/usr/bin/env bash
set -Eeuo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
OUT_JAR="${1:-$SCRIPT_DIR/build/raven-shims.jar}"
CLASSES_DIR="$SCRIPT_DIR/build/classes"

rm -rf "$CLASSES_DIR"
mkdir -p "$CLASSES_DIR" "$(dirname -- "$OUT_JAR")"

mapfile -t JAVA_FILES < <(find "$SCRIPT_DIR/src" -name '*.java' | sort)
javac --release 17 -d "$CLASSES_DIR" "${JAVA_FILES[@]}"
jar cf "$OUT_JAR" -C "$CLASSES_DIR" .
printf 'Built %s (%d classes)\n' "$OUT_JAR" "$(find "$CLASSES_DIR" -name '*.class' | wc -l)"
