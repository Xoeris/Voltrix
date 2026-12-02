#!/usr/bin/env bash
set -Eeuo pipefail

source_dir="${1:?Source directory required}"
destination="${2:?Destination directory required}"
[[ -d "$source_dir" ]] || { printf 'Missing payload: %s\n' "$source_dir" >&2; exit 1; }
[[ ! -L "$destination" ]] || { printf 'Refusing to replace a symlink: %s\n' "$destination" >&2; exit 1; }
parent="$(dirname -- "$destination")"
mkdir -p -- "$parent"
stage="$(mktemp -d "$parent/.voltrix-install.XXXXXX")"
backup="$stage.previous"
cleanup() {
    if [[ -e "$backup" && ! -e "$destination" ]]; then mv -- "$backup" "$destination"; fi
    [[ ! -d "$stage" ]] || rm -rf -- "$stage"
}
trap cleanup EXIT
cp -a -- "$source_dir/." "$stage/"
chmod 0755 "$stage"
if [[ -e "$destination" ]]; then mv -- "$destination" "$backup"; fi
mv -- "$stage" "$destination"
[[ ! -d "$backup" ]] || rm -rf -- "$backup"
