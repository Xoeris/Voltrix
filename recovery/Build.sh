#!/usr/bin/env bash
set -Eeuo pipefail
RECOVERY_ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
RECOVERY_OUT="${1:-$RECOVERY_ROOT/build}"
python3 - "$RECOVERY_ROOT/voltrix.recovery" <<'PY'
import ast, sys
from pathlib import Path
ast.parse(Path(sys.argv[1]).read_text(), filename=sys.argv[1])
PY
bash -n "$RECOVERY_ROOT/console.sh"
mkdir -p "$RECOVERY_OUT"
install -m755 "$RECOVERY_ROOT/voltrix.recovery" "$RECOVERY_OUT/voltrix.recovery"
install -m755 "$RECOVERY_ROOT/console.sh" "$RECOVERY_OUT/console.sh"
install -m755 "$RECOVERY_ROOT/command.sh" "$RECOVERY_OUT/command.sh"
install -m755 "$RECOVERY_ROOT/voltrix-recovery-condition" "$RECOVERY_OUT/voltrix-recovery-condition"
install -m755 "$RECOVERY_ROOT/voltrix-recovery-force" "$RECOVERY_OUT/voltrix-recovery-force"
install -m755 "$RECOVERY_ROOT/voltrix-recovery-hotkey" "$RECOVERY_OUT/voltrix-recovery-hotkey"
install -m755 "$RECOVERY_ROOT/voltrix-recovery-switch-vt" "$RECOVERY_OUT/voltrix-recovery-switch-vt"
install -m644 "$RECOVERY_ROOT/voltrix.recovery.service" "$RECOVERY_OUT/voltrix.recovery.service"
install -m644 "$RECOVERY_ROOT/voltrix.recovery@.service" "$RECOVERY_OUT/voltrix.recovery@.service"
install -m644 "$RECOVERY_ROOT/voltrix-recovery-hotkey.service" "$RECOVERY_OUT/voltrix-recovery-hotkey.service"
printf 'Built Voltrix-Recovery in %s\n' "$RECOVERY_OUT"
