#!/usr/bin/env bash
# Launch the Welcomer-only preview.
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec "$ROOT_DIR/Preview.sh" --welcomer "$@"
