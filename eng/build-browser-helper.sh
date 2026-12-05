#!/usr/bin/env bash
# Builds the browser helper (rust/crates/denice-browser-helper) for one platform into <out-dir>, laid out as it sits in
# a version's CEF/ folder (eng/loader-protocol.json, browser.helper):
#   Windows  denice-browser-helper.exe          Linux  denice-browser-helper
#   macOS    the standard helper set, every app running the same program (eng/macos/helpers/variants.txt):
#            Denice Helper.app, Denice Helper (Renderer).app, (GPU), (Plugin), (Alerts)
# eng/desktop-native.targets runs it before each desktop build, so every build output and publish (tests, install
# layouts) carries the helper beside CEF. A Rust program builds only on its own OS (Linux through cargo-zigbuild).
# Usage: eng/build-browser-helper.sh <rid> <out-dir>
# Environment: CARGO (default: cargo).
set -euo pipefail

if [ $# -ne 2 ]; then
  echo "usage: $0 <rid> <out-dir>" >&2
  exit 2
fi
RID="$1"
OUT="$2"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CARGO="${CARGO:-cargo}"
# shellcheck source=eng/rust-target.sh
source "$REPO_ROOT/eng/rust-target.sh"
rust_target "$RID" || exit 2

( cd "$REPO_ROOT/rust" && "$CARGO" "$BUILD" --release --locked --target "$TARGET$GLIBC" -p denice-browser-helper --bin denice-browser-helper )
PROGRAM="$REPO_ROOT/rust/target/$TARGET/release/denice-browser-helper$EXE"

STAGE="$OUT.tmp.$$"
rm -rf "$STAGE"; mkdir -p "$STAGE"
case "$RID" in
  osx-*)
    HELPERS="$REPO_ROOT/eng/macos/helpers"
    # The base app's program name, from its place in the protocol (Denice Helper); each variant adds " (<variant>)".
    BASE="$(basename "$(jq -er '.browser.helper.osx' "$REPO_ROOT/eng/loader-protocol.json")")"
    while IFS='|' read -r variant id _entitlements; do
      case "$variant" in '#'*) continue ;; esac
      name="$BASE${variant:+ ($variant)}"
      app="$STAGE/$name.app"
      mkdir -p "$app/Contents/MacOS"
      cp "$PROGRAM" "$app/Contents/MacOS/$name"
      sed -e "s/@NAME@/$name/g" -e "s/@ID@/$id/" "$HELPERS/Info.plist.in" > "$app/Contents/Info.plist"
    done < "$HELPERS/variants.txt"
    ;;
  *) cp "$PROGRAM" "$STAGE/denice-browser-helper$EXE" ;;
esac
# Left untouched when unchanged (each desktop build runs this, and its copy to the build output is then skipped);
# otherwise replaced whole, so a stale variant never lingers.
if [ -d "$OUT" ] && diff -r "$STAGE" "$OUT" > /dev/null; then
  rm -rf "$STAGE"
else
  rm -rf "$OUT"; mv "$STAGE" "$OUT"
fi
echo "build-browser-helper: $OUT ($RID)"
