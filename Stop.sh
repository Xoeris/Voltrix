#!/usr/bin/env bash
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
# Preview.sh validates the exact nested compositor executable, --nested flag,
# per-user runtime instance and preview marker. It never stops voltrix.service.
exec "$ROOT_DIR/Preview.sh" --stop-preview
