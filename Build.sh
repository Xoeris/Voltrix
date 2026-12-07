#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
BUILD_DIR="$ROOT_DIR/build"
RECOVERY_DIR="${VOLTRIX_RECOVERY_SOURCE:-$ROOT_DIR/Recovery}"

# Components that are always built: the compositor, session manager, app registry and recovery service.
CORE_COMPONENTS=(app-registry recovery session compositor)
# Optional subprojects. Everything is built by default; --components picks a subset.
# Note: XCU and Terminal are merged into the single `terminal` component (`xcu` is accepted as an alias).
OPTIONAL_COMPONENTS=(desktop welcomer lockscreen filewave arx msc aur medialux afx hide terminal settings launcher raven)
COMPONENTS="all"

usage() {
    printf 'Usage: %s [--components LIST]\n' "$0"
    printf 'Builds the Voltrix projects. Core (always built): %s.\n' "${CORE_COMPONENTS[*]}"
    printf 'Optional components (default: all): %s (alias: xcu -> terminal).\n' "${OPTIONAL_COMPONENTS[*]}"
    printf 'LIST is comma-separated optional names, for example --components desktop,arx. "all" builds everything.\n'
}
while (($#)); do
    case "$1" in
        --help|-h) usage; exit 0 ;;
        --components) (($# >= 2)) || { echo '--components requires a list' >&2; exit 2; }; COMPONENTS="$2"; shift ;;
        --components=*) COMPONENTS="${1#*=}" ;;
        *) printf 'Unknown option: %s\n' "$1" >&2; usage >&2; exit 2 ;;
    esac
    shift
done
if [[ "$COMPONENTS" != all ]]; then
    IFS=',' read -r -a requested <<< "$COMPONENTS"
    normalized=()
    for name in "${requested[@]}"; do
        [[ "$name" == xcu ]] && name="terminal"
        [[ "$name" == none || " ${OPTIONAL_COMPONENTS[*]} " == *" $name "* ]] || { printf 'Unknown component: %s\n' "$name" >&2; usage >&2; exit 2; }
        normalized+=("$name")
    done
    COMPONENTS="$(IFS=,; printf '%s' "${normalized[*]}")"
fi
# selected NAME: true when the component should be built.
selected() { [[ "$COMPONENTS" == all || ",$COMPONENTS," == *",$1,"* ]]; }

require() {
    command -v "$1" >/dev/null 2>&1 || { printf 'Missing build tool: %s. Run ./Installer.sh --check-deps or --install-deps.\n' "$1" >&2; exit 127; }
}
require dotnet
require python3
require make
require cc

# cargo may be installed by pacman or rustup; GUI terminals sometimes omit ~/.cargo/bin.
CARGO_BIN="${CARGO:-$(command -v cargo 2>/dev/null || true)}"
if [[ -z "$CARGO_BIN" || ! -x "$CARGO_BIN" ]]; then
    CARGO_HOME_RESOLVED="${CARGO_HOME:-$HOME/.cargo}"
    if [[ -x "$CARGO_HOME_RESOLVED/bin/cargo" ]]; then
        CARGO_BIN="$CARGO_HOME_RESOLVED/bin/cargo"
        export PATH="$(dirname -- "$CARGO_BIN"):$PATH"
    fi
fi
[[ -n "$CARGO_BIN" && -x "$CARGO_BIN" ]] || { printf 'Cargo not found. Install rust/cargo or rustup before building.\n' >&2; exit 127; }

for sdk in 8 10; do
    if ! dotnet --list-sdks | grep -Eq "^${sdk}\."; then
        printf 'Missing .NET SDK %s. Run ./Installer.sh --install-deps.\n' "$sdk" >&2
        exit 127
    fi
done

mkdir -p "$BUILD_DIR" "$BUILD_DIR/shell"
# Ensure .NET does not leave persistent MSBuild / VBCSCompiler build servers (~900 MiB) sitting in RAM after builds.
trap 'dotnet build-server shutdown >/dev/null 2>&1 || true' EXIT
publish() {
    local project="$1" destination="$2"; shift 2
    printf '\n==> Publishing %s\n' "$project"
    dotnet publish "$ROOT_DIR/$project" -c Release -r linux-x64 --self-contained false -nr:false -p:UseSharedCompilation=false "$@" -o "$destination"
}

publish App-registry/Voltrix.AppRegistry.csproj "$BUILD_DIR/app-registry"
printf '\n==> Building recovery\n'
bash "$RECOVERY_DIR/Build.sh" "$BUILD_DIR/recovery"
selected desktop && publish Launcher/VoltDsk.csproj "$BUILD_DIR/shell"
selected welcomer && publish Welcomer/VoltWlc.csproj "$BUILD_DIR/shell"
selected lockscreen && publish Locker/VoltLck.csproj "$BUILD_DIR/shell"
selected filewave && publish Filewave/Filewave.csproj "$BUILD_DIR/shell/filewave"
selected arx && publish XoArx/VoltArx.csproj "$BUILD_DIR/shell/arx"
# VoltMsc is Musify's desktop app: its sources are a copy of Musify/desktop, brought up to date first so every Musify change is in this build.
if selected msc; then
    printf '\n==> Syncing Musify into VoltMsc\n'
    python3 "$ROOT_DIR/Musify/sync-musify.py"
    publish Musify/VoltMsc.csproj "$BUILD_DIR/shell/msc"
    # The Musify command-line tool (the `musify` command), published into the same folder so both share one set of libraries.
    publish Musify/cli/VoltMsc.Cli.csproj "$BUILD_DIR/shell/msc"
fi
# Aurevia (web browser): its sources are a copy of Aurevia/desktop, refreshed from that project first when it is present.
if selected aur; then
    AUREVIA_SOURCE="${VOLTRIX_AUREVIA_SOURCE:-$ROOT_DIR/../Aurevia/desktop}"
    if [[ -f "$AUREVIA_SOURCE/Aurevia.csproj" ]]; then
        printf '\n==> Syncing Aurevia into aurevia\n'
        rsync -a --exclude bin/ --exclude obj/ --exclude voltrix-aurevia.desktop "$AUREVIA_SOURCE/" "$ROOT_DIR/Aurevia/"
    fi
    # publish keeps newer files, so after a package downgrade old libraries would stay and crash the app: start clean.
    rm -rf -- "$BUILD_DIR/shell/aurevia"
    publish Aurevia/Aurevia.csproj "$BUILD_DIR/shell/aurevia"
fi
# Medialux (photos & videos gallery): its sources are a copy of Medialux/desktop, refreshed when present.
if selected medialux; then
    MEDIALUX_SOURCE="${VOLTRIX_MEDIALUX_SOURCE:-$ROOT_DIR/../Medialux/desktop}"
    if [[ -f "$MEDIALUX_SOURCE/Medialux.csproj" ]]; then
        printf '\n==> Syncing Medialux into medialux\n'
        rsync -a --exclude bin/ --exclude obj/ --exclude Medialux.csproj --exclude Program.cs --exclude voltrix-medialux.desktop --exclude Assets/logo.ico "$MEDIALUX_SOURCE/" "$ROOT_DIR/Medialux/"
    fi
    publish Medialux/Medialux.csproj "$BUILD_DIR/shell/medialux"
fi
build_afx() {
    printf '\n==> Building VoltAfx Ariasphere native PipeWire DSP\n'
    make -C "$ROOT_DIR/Ariasphere/native" -j"$(nproc)"
    make -C "$ROOT_DIR/Ariasphere/native" test
    [[ -x "$ROOT_DIR/Ariasphere/native/build/voltrix-ariasphere" ]] || {
        printf 'Ariasphere DSP build completed but executable is missing.\n' >&2; exit 1;
    }
    publish Ariasphere/VoltAfx.csproj "$BUILD_DIR/shell/afx"
}
selected afx && build_afx
# HIDE (code editor / IDE, replaces the old VoltDoc "IDE"): a copy of priv-apps/HIDE/desktop, refreshed from it first when present.
if selected hide; then
    HIDE_SOURCE="${VOLTRIX_HIDE_SOURCE:-$ROOT_DIR/../HIDE/desktop}"
    if [[ -f "$HIDE_SOURCE/HIDE.csproj" ]]; then
        printf '\n==> Syncing HIDE into hide\n'
        rsync -a --exclude bin/ --exclude obj/ --exclude voltrix-hide.desktop "$HIDE_SOURCE/" "$ROOT_DIR/HIDE/"
    fi
    publish HIDE/HIDE.csproj "$BUILD_DIR/shell/hide" -p:AllowMissingPrunePackageData=true
fi
build_terminal() {
    printf '\n==> Building XCU command utilities (merged with Terminal)\n'
    "$CARGO_BIN" build --release --manifest-path "$ROOT_DIR/XCU/xcu/Cargo.toml"
    publish XCU/terminal/Voltrix.Terminal.csproj "$BUILD_DIR/shell/terminal"
    install -Dm755 "$ROOT_DIR/XCU/xcu/target/release/xcu" "$BUILD_DIR/shell/terminal/xcu"
}
selected terminal && build_terminal
selected settings && publish Settings/Voltrix.Settings.csproj "$BUILD_DIR/shell/settings" -p:AllowMissingPrunePackageData=true
selected launcher && publish Drawer/Voltrix.Launcher.csproj "$BUILD_DIR/launcher"
build_raven() {
    printf '\n==> Building RAVEN (Reliability Android Vendor ENvironment)\n'
    mkdir -p "$BUILD_DIR/raven"
    "$CARGO_BIN" build --release --manifest-path "$ROOT_DIR/Raven/sysd/Cargo.toml"
    install -Dm755 "$ROOT_DIR/Raven/sysd/target/release/raven-sysd" "$BUILD_DIR/raven/raven-sysd"
    "$CARGO_BIN" build --release --manifest-path "$ROOT_DIR/Raven/host/native/Cargo.toml"
    install -Dm755 "$ROOT_DIR/Raven/host/native/target/release/libraven_native.so" "$BUILD_DIR/raven/libraven_native.so"
    if command -v javac >/dev/null 2>&1 && command -v jar >/dev/null 2>&1; then
        bash "$ROOT_DIR/Raven/runtime-shims/build.sh" "$BUILD_DIR/raven/raven-shims.jar"
    else
        printf 'Warning: javac/jar not found; skipping raven-shims.jar build.\n' >&2
    fi
    if command -v gcc >/dev/null 2>&1; then
        bash "$ROOT_DIR/Raven/native-compat/build.sh"
        mkdir -p "$BUILD_DIR/raven/native-compat"
        install -m755 "$ROOT_DIR"/Raven/native-compat/build/*.so "$BUILD_DIR/raven/native-compat/"
    else
        printf 'Warning: gcc not found; skipping RAVEN native-compat libraries.\n' >&2
    fi
    publish Raven/tools/raven-inspect/raven-inspect.csproj "$BUILD_DIR/raven"
    publish Raven/tools/raven-run/raven-run.csproj "$BUILD_DIR/raven"
    install -Dm755 "$ROOT_DIR/Raven/vlt.raven" "$BUILD_DIR/raven/vlt.raven"
}
selected raven && build_raven
publish Manager/VoltMgr.csproj "$BUILD_DIR/session"
cc -O2 -Wall -Wextra -Werror -fstack-protector-strong -D_FORTIFY_SOURCE=2 "$ROOT_DIR/Manager/voltrix-session-switch.c" -lpam -o "$BUILD_DIR/voltrix-session-switch"

printf '\n==> Building Rust/Smithay compositor\n'
"$CARGO_BIN" build --release --manifest-path "$ROOT_DIR/Compositor/Cargo.toml"
[[ -x "$ROOT_DIR/Compositor/target/release/voltrix-compositor" ]] || {
    printf 'Compositor build completed but executable is missing.\n' >&2; exit 1;
}
printf '\nVoltrix components built successfully (%s). Output: %s\n' "$COMPONENTS" "$BUILD_DIR"
