#!/bin/sh
# Builds XCU for macOS as one universal binary (Apple Silicon + Intel). Run it on a Mac from the utilities folder:
#     sh scripts/build-macos.sh
# Result: dist/xcu (send that file back). Needs only the Xcode command-line tools; Rust is installed if missing.
set -eu
cd "$(dirname "$0")/.."

# Xcode command-line tools provide the linker, the macOS SDK and lipo.
if ! xcode-select -p >/dev/null 2>&1; then
    echo "Installing the Xcode command-line tools: confirm the dialog, then run this script again."
    xcode-select --install
    exit 1
fi

# Rust, only for the current user (~/.cargo, ~/.rustup); remove later with: rustup self uninstall
if ! command -v cargo >/dev/null 2>&1 && [ ! -x "$HOME/.cargo/bin/cargo" ]; then
    curl --proto '=https' --tlsv1.2 -sSf https://sh.rustup.rs | sh -s -- -y --profile minimal --no-modify-path
fi
PATH="$HOME/.cargo/bin:$PATH"
rustup target add aarch64-apple-darwin x86_64-apple-darwin

for t in aarch64-apple-darwin x86_64-apple-darwin; do
    cargo build --release --locked -p xcu --target "$t"
done

mkdir -p dist
lipo -create -output dist/xcu \
    target/aarch64-apple-darwin/release/xcu \
    target/x86_64-apple-darwin/release/xcu
chmod +x dist/xcu
lipo -info dist/xcu
./dist/xcu --version 2>/dev/null || ./dist/xcu --help 2>/dev/null | head -n 5 || true
echo
echo "Done: $(pwd)/dist/xcu  - send this file back."
