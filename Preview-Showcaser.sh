#!/usr/bin/env bash
set -Eeuo pipefail

ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
PROJECT="$ROOT_DIR/Showcaser/Showcaser.csproj"
OUT_DIR="$ROOT_DIR/Showcaser/bin/Release/net8.0"

if [[ "${1:-}" == "--help" || "${1:-}" == "-h" ]]; then
    printf 'Usage: %s [--fullscreen | -f] [--once]\n' "$0"
    printf 'Keys: Space pause, Left/Right seek, R restart, F or double-click fullscreen, Esc quit.\n\n'
    printf 'Render to a video file:\n'
    printf '  %s --render-<quality>-<fps>-audio "/path/to/audio" [--start-<seconds>] --output "/path/to/output"\n' "$0"
    printf '  %s --render-<quality>-<fps>-mute --output "/path/to/output"\n' "$0"
    printf '  quality: 720p, 1080p, 1440p (or 2k), 4k    fps: 1-240    --start-<seconds>: where the audio begins (default 0)\n'
    printf '  --output: a folder, or a file name ending in .mp4 (existing files are never overwritten)\n'
    printf '  --splits: render each scene to its own file, in a new folder\n'
    printf 'Example:\n  %s --render-4k-60-audio "$HOME/Music/song.mp3" --start-34 --output "$HOME/Videos"\n' "$0"
    exit 0
fi

printf 'Building Voltrix Showcaser…\n'
dotnet build "$PROJECT" -c Release -nologo --verbosity quiet

# The film renders the real shell. Give it a throwaway home, runtime dir and
# D-Bus session so it can never change the desktop you are sitting in.
SANDBOX="$(mktemp -d -t voltrix-showcaser.XXXXXX)"
# The sandboxed D-Bus session starts a document portal that mounts a folder in the runtime dir.
trap 'fusermount3 -uz -- "$SANDBOX/run/doc" 2>/dev/null || true; rm -rf -- "$SANDBOX"' EXIT
mkdir -p "$SANDBOX/home/.config/voltrix" "$SANDBOX/run"
chmod 700 "$SANDBOX/run"
for item in "$HOME"/.config/voltrix/{*.json,desktop-static.png,desktop-static.jpg,profile}; do
    if [[ -e "$item" ]]; then cp -r -- "$item" "$SANDBOX/home/.config/voltrix/"; fi
done

# Soundtrack (starts 34 s into the track). SHOWCASER_MUSIC= (empty) plays silently.
MUSIC="${SHOWCASER_MUSIC-$HOME/Music/Justice - Flower In A Hurricane (feat. Tame Impala, SZA, King Gizzard & the Lizard Wizard) [From GTAVI_ Original Score].mp3}"
# Only the audio sockets of the real session are shared with the sandbox.
REAL_RUN="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"

WALLPAPER="${SHOWCASER_WALLPAPER-$HOME/Wallpapers/Static/Acelbyte Wallpaper 03 V1 2025.png}"

env -i PATH="$PATH" LANG="${LANG:-C.UTF-8}" DISPLAY="${DISPLAY:-:0}" \
    XAUTHORITY="${XAUTHORITY:-$HOME/.Xauthority}" DOTNET_ROOT="${DOTNET_ROOT:-}" SHOWCASER_FPS="${SHOWCASER_FPS:-0}" \
    SHOWCASER_MUSIC="$MUSIC" SHOWCASER_WALLPAPER="$WALLPAPER" SHOWCASER_AO="${SHOWCASER_AO:-}" SHOWCASER_MUTE="${SHOWCASER_MUTE:-0}" PIPEWIRE_RUNTIME_DIR="$REAL_RUN" PULSE_SERVER="unix:$REAL_RUN/pulse/native" \
    HOME="$SANDBOX/home" XDG_RUNTIME_DIR="$SANDBOX/run" VOLTRIX_REPO_ROOT="$ROOT_DIR" \
    dbus-run-session -- "$OUT_DIR/Voltrix.Showcaser" "$@" 2>"$SANDBOX/log" || { tail -20 "$SANDBOX/log" >&2; exit 1; }
