#!/usr/bin/env bash
set -Eeuo pipefail
RECOVERY_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
RECOVERY_OUT="${VOLTRIX_RECOVERY_BUILD_DIR:-$RECOVERY_ROOT/build}"
RECOVERY_PRIV=()
if [[ "$(id -u)" != "0" ]]; then RECOVERY_PRIV=(sudo); fi
if [[ "${VOLTRIX_RECOVERY_SKIP_BUILD:-0}" != "1" ]]; then
    bash "$RECOVERY_ROOT/Build.sh" "$RECOVERY_OUT"
fi
# Authenticated recovery needs util-linux login's shell override.
if ! /usr/bin/login --help | grep -q -- '--shell'; then
    printf 'Voltrix-Recovery requires util-linux login with --shell support.\n' >&2
    exit 1
fi
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/voltrix.recovery" /usr/lib/voltrix-recovery/voltrix.recovery
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/console.sh" /usr/local/libexec/voltrix-recovery-console
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/command.sh" /usr/local/bin/voltrix.recovery
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/voltrix-recovery-condition" /usr/local/libexec/voltrix-recovery-condition
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/voltrix-recovery-force" /usr/local/libexec/voltrix-recovery-force
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/voltrix-recovery-hotkey" /usr/local/libexec/voltrix-recovery-hotkey
"${RECOVERY_PRIV[@]}" install -Dm755 "$RECOVERY_OUT/voltrix-recovery-switch-vt" /usr/local/libexec/voltrix-recovery-switch-vt
"${RECOVERY_PRIV[@]}" install -Dm644 "$RECOVERY_OUT/voltrix.recovery.service" /etc/systemd/system/voltrix.recovery.service
"${RECOVERY_PRIV[@]}" install -Dm644 "$RECOVERY_OUT/voltrix.recovery@.service" /etc/systemd/system/voltrix.recovery@.service
"${RECOVERY_PRIV[@]}" install -Dm644 "$RECOVERY_OUT/voltrix-recovery-hotkey.service" /etc/systemd/system/voltrix-recovery-hotkey.service
VOLTRIX_SOURCE="${VOLTRIX_SOURCE_DIR:-$RECOVERY_ROOT/..}"
if [[ -f "$VOLTRIX_SOURCE/Install.sh" && -f "$VOLTRIX_SOURCE/Compositor/Cargo.toml" ]]; then
    RECOVERY_MANIFEST="$(mktemp)"
    trap 'rm -f -- "$RECOVERY_MANIFEST"' EXIT
    python3 - "$VOLTRIX_SOURCE" > "$RECOVERY_MANIFEST" <<'PY'
import json, sys
from pathlib import Path
print(json.dumps({"source": str(Path(sys.argv[1]).resolve())}, indent=2))
PY
    "${RECOVERY_PRIV[@]}" install -Dm644 "$RECOVERY_MANIFEST" /usr/share/voltrix/recovery/source.json
fi
"${RECOVERY_PRIV[@]}" systemctl daemon-reload
"${RECOVERY_PRIV[@]}" systemctl enable voltrix-recovery-hotkey.service
if [[ "${VOLTRIX_NO_RESTART:-0}" == 1 ]]; then
    # Keep the running keyboard watcher as it is; the new unit takes effect on its next start.
    :
elif "${RECOVERY_PRIV[@]}" systemctl is-active --quiet voltrix-recovery-hotkey.service; then
    "${RECOVERY_PRIV[@]}" systemctl restart voltrix-recovery-hotkey.service
else
    "${RECOVERY_PRIV[@]}" systemctl start voltrix-recovery-hotkey.service
fi
printf 'Installed Voltrix Recovery and its on-demand VT services. Recovery itself was not started.\n'
