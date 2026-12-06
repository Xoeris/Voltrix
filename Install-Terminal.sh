#!/usr/bin/env bash
# Build and install only the terminal component (extra flags such as --no-restart pass through).
set -Eeuo pipefail
ROOT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
exec "$ROOT_DIR/Install.sh" --components terminal "$@"
