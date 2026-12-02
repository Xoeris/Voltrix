#!/usr/bin/env python3
"""
Mirrors Musify's desktop sources into VoltMsc, so VoltMsc always builds the current Musify.

VoltMsc keeps its own copy of Musify (same folders, same files). This script is what keeps that copy in step: every Musify fix,
update and change is copied over, and files Musify removed are removed here too. Build.sh runs it before it builds VoltMsc.

It mirrors two folders: Musify's desktop app into VoltMsc itself, and Musify's command-line tool (Musify/cli, the `musify`
command) into musify/cli.

What it does not copy: bin/obj, the project files (VoltMsc has its own: VoltMsc.csproj and cli/VoltMsc.Cli.csproj) and the
desktop Program.cs (VoltMsc has its own entry point, which adds the Voltrix Wayland backend). Because those are written by
hand, their hashes are stored in musify-entry.sha256, and the script warns when Musify's version changed so they can be compared:

    python3 sync-musify.py                  copy what changed
    python3 sync-musify.py --accept-entry   after reviewing VoltMsc.csproj / Program.cs, remember Musify's current ones
    python3 sync-musify.py --check          report what would change, copy nothing

Musify is found at ../../Musify/desktop (beside Voltrix), or at $MUSIFY_DESKTOP_DIR.
"""
import hashlib
import json
import os
import shutil
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
MANIFEST = HERE / ".musify-sync.list"        # the files copied last time, so removed ones can be removed here too
ENTRY_HASHES = HERE / "musify-entry.sha256"  # Musify's Program.cs and Musify.csproj as VoltMsc last matched them
SKIP_DIRS = {"bin", "obj", ".vs", ".git"}
SKIP_SUFFIXES = (".csproj", ".user", ".suo")
# Written by hand in VoltMsc, so never taken from Musify.
OWN_FILES = {"Program.cs"}
# Files Musify links in from outside its folder: (path relative to Musify's desktop folder, path inside VoltMsc).
EXTRA_FILES = [("../../shared/ManualDpiSettings.cs", "Shared/ManualDpiSettings.cs")]


def musify_dir() -> Path:
    override = os.environ.get("MUSIFY_DESKTOP_DIR")
    return Path(override).resolve() if override else (HERE / ".." / ".." / "Musify" / "desktop").resolve()


def digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def same_content(a: Path, b: Path) -> bool:
    return a.stat().st_size == b.stat().st_size and a.read_bytes() == b.read_bytes()


def tree_files(root: Path, prefix: str, own: set):
    """(path in Musify, relative path in VoltMsc) for every file of one folder that gets copied."""
    for current, dirs, files in os.walk(root):
        dirs[:] = sorted(d for d in dirs if d not in SKIP_DIRS)
        for name in sorted(files):
            relative = (Path(current) / name).relative_to(root)
            if name.endswith(SKIP_SUFFIXES) or (relative.parent == Path(".") and name in own):
                continue
            yield Path(current) / name, prefix + relative.as_posix()


def source_files(root: Path):
    """Everything that gets copied: the desktop app, the files it links in from outside, and the command-line tool."""
    yield from tree_files(root, "", OWN_FILES)
    for relative_source, target in EXTRA_FILES:
        extra = (root / relative_source).resolve()
        if extra.is_file():
            yield extra, target
    cli = (root / ".." / "cli").resolve()
    if (cli / "Musify.Cli.csproj").is_file():
        yield from tree_files(cli, "cli/", set())


def check_entry(root: Path, accept: bool) -> bool:
    """True when Musify's Program.cs and Musify.csproj are the ones VoltMsc's hand-written versions were checked against."""
    watched = {"Program.cs": root / "Program.cs", "Musify.csproj": root / "Musify.csproj",
               "cli/Musify.Cli.csproj": (root / ".." / "cli" / "Musify.Cli.csproj").resolve()}
    current = {name: digest(path) for name, path in watched.items() if path.is_file()}
    known = {}
    if ENTRY_HASHES.is_file():
        for line in ENTRY_HASHES.read_text().splitlines():
            if " " in line:
                name, value = line.split(" ", 1)
                known[name] = value.strip()
    if accept:
        ENTRY_HASHES.write_text("".join(f"{name} {value}\n" for name, value in sorted(current.items())))
        print("Musify's Program.cs, Musify.csproj and Musify.Cli.csproj are now recorded as checked.")
        return True
    changed = [name for name, value in current.items() if known.get(name) != value]
    for name in changed:
        mine = {"Program.cs": "Program.cs", "Musify.csproj": "VoltMsc.csproj", "cli/Musify.Cli.csproj": "cli/VoltMsc.Cli.csproj"}[name]
        print(f"WARNING: Musify's {name} changed since musify/{mine} was last compared with it. "
              f"Compare them, then run: python3 musify/sync-musify.py --accept-entry", file=sys.stderr)
    return not changed


def main() -> int:
    args = set(sys.argv[1:])
    root = musify_dir()
    if not (root / "Musify.csproj").is_file():
        if MANIFEST.is_file():
            print(f"Musify was not found at {root}; building VoltMsc from its existing copy of Musify.")
            return 0
        print(f"ERROR: Musify's desktop sources were not found at {root}, and VoltMsc has no copy yet. "
              f"Put Musify beside Voltrix, or set MUSIFY_DESKTOP_DIR.", file=sys.stderr)
        return 1
    if "--accept-entry" in args:
        check_entry(root, accept=True)
        return 0

    copied = unchanged = 0
    wanted = []
    for source, relative in source_files(root):
        wanted.append(relative)
        target = HERE / relative
        if target.is_file() and same_content(source, target):
            unchanged += 1
            continue
        copied += 1
        if "--check" in args:
            print(f"  would copy {relative}")
            continue
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, target)   # keeps Musify's timestamp, so the build only recompiles what changed

    previous = json.loads(MANIFEST.read_text()) if MANIFEST.is_file() else []
    removed = 0
    for relative in sorted(set(previous) - set(wanted)):
        target = HERE / relative
        if target.is_file():
            removed += 1
            if "--check" in args:
                print(f"  would remove {relative}")
                continue
            target.unlink()
            parent = target.parent
            while parent != HERE and not any(parent.iterdir()):
                parent.rmdir()
                parent = parent.parent
    if "--check" not in args:
        MANIFEST.write_text(json.dumps(sorted(wanted), indent=0) + "\n")

    version = (root / "VERSION.md").read_text().strip().splitlines()[0] if (root / "VERSION.md").is_file() else "unknown"
    verb = "would copy" if "--check" in args else "copied"
    print(f"Musify {version} -> VoltMsc: {verb} {copied}, removed {removed}, unchanged {unchanged}.")
    check_entry(root, accept=False)
    return 0


if __name__ == "__main__":
    sys.exit(main())
