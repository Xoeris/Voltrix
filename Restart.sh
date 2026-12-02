#!/usr/bin/env bash
set -Eeuo pipefail

# A direct "vlt stop; vlt start" in the desktop terminal would kill
# that terminal halfway through. Launch the exact sequence as a transient
# SYSTEM service so it survives stopping the tty1 PAM session.
if [[ "${1:-}" == --help || "${1:-}" == -h ]]; then
    echo 'Usage: ./Restart.sh  # runs vlt stop, then vlt start via systemd-run'
    exit 0
fi
if (($#)); then echo 'Restart.sh accepts no arguments.' >&2; exit 2; fi

VOLTRIX_BIN="$(command -v vlt 2>/dev/null || true)"
[[ -n "$VOLTRIX_BIN" ]] || VOLTRIX_BIN=/usr/local/bin/vlt
[[ -x "$VOLTRIX_BIN" ]] || { echo 'Voltrix CLI is not installed.' >&2; exit 127; }
command -v systemd-run >/dev/null || { echo 'systemd-run is required for safe restart.' >&2; exit 127; }
systemctl cat voltrix.service >/dev/null 2>&1 || { echo 'voltrix.service is not installed.' >&2; exit 1; }

PRIV=()
if (( EUID != 0 )); then
    command -v sudo >/dev/null || { echo 'sudo is required.' >&2; exit 127; }
    sudo -v  # authenticate while the current terminal still exists
    PRIV=(sudo)
fi
printf 'Scheduling: vlt stop -> vlt start (independent of tty1).\n'
"${PRIV[@]}" systemd-run --collect --unit="voltrix-script-restart-$$" \
    --description='Voltrix stop and start' \
    /usr/bin/bash -c '"$1" stop && "$1" start' bash "$VOLTRIX_BIN"
printf 'Restart queued. Check: journalctl -u "voltrix-script-restart-*" --no-pager\n'
