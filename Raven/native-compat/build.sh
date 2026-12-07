#!/usr/bin/env bash
# Builds RAVEN's stand-ins for the Android system libraries, so an APK's x86_64 .so files load with the host's dynamic loader.
set -euo pipefail
cd "$(dirname "$0")"
OUT="build"
rm -rf "$OUT"; mkdir -p "$OUT/gen"
printf 'LIBC { global: *; };\n' > "$OUT/gen/libc.map"
CFLAGS=(-O2 -fPIC -fno-builtin -Wall -Wno-attributes)

# libc/libm/libdl: forwards to glibc, plus (libc only) the bionic-specific functions. All export version "LIBC".
for lib in c m dl; do
    python3 gen_forwarders.py "lib$lib.forward" "$OUT/gen/lib${lib}_fwd.S"
    extra=(); [[ $lib == c ]] && extra=(libc_bionic.c)
    gcc "${CFLAGS[@]}" -shared -nostartfiles -Wl,-soname,"lib$lib.so" -Wl,--version-script="$OUT/gen/libc.map" \
        -o "$OUT/lib$lib.so" "$OUT/gen/lib${lib}_fwd.S" forward.c "${extra[@]}" -ldl
done
gcc "${CFLAGS[@]}" -shared -Wl,-soname,liblog.so -o "$OUT/liblog.so" liblog.c
gcc "${CFLAGS[@]}" -shared -Wl,-soname,libjnigraphics.so -o "$OUT/libjnigraphics.so" libjnigraphics.c
gcc "${CFLAGS[@]}" -shared -Wl,-soname,libmediandk.so -o "$OUT/libmediandk.so" libmediandk.c
# The bridge behind the android.database.sqlite shims: host SQLite, called from the JVM (not by APK libraries).
JDK="$(dirname "$(dirname "$(readlink -f "$(command -v javac)")")")"
gcc -O2 -fPIC -Wall -Wno-unused-parameter -shared -I"$JDK/include" -I"$JDK/include/linux" -o "$OUT/libravensqlite.so" ravensqlite.c -lsqlite3
echo "built $(ls "$OUT"/*.so | wc -l) libraries in $PWD/$OUT"
