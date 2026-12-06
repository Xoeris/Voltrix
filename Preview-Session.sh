#!/usr/bin/env bash
# Launch the session selector preview.
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec "$ROOT_DIR/Preview.sh" --session "$@"
