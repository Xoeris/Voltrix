#!/usr/bin/env bash
# Stop the running nested preview.
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec "$ROOT_DIR/Preview.sh" --stop-preview "$@"
