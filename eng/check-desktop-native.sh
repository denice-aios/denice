#!/usr/bin/env bash
# Validate the published payload, independently of NuGet package names or the build host.
set -euo pipefail
if [ "$#" -ne 2 ]; then
  echo "usage: $0 <published-version-directory> <rid>" >&2
  exit 2
fi
ROOT="$1"
RID="$2"
case "$RID" in
  osx-x64) ARCH='x86_64'; KIND='Mach-O'; SKIA='libSkiaSharp.dylib'; RESOURCE='CEF/Chromium Embedded Framework.framework/Resources' ;;
  osx-arm64) ARCH='arm64'; KIND='Mach-O'; SKIA='libSkiaSharp.dylib'; RESOURCE='CEF/Chromium Embedded Framework.framework/Resources' ;;
  win-x64) ARCH='x86-64'; KIND='PE32+'; SKIA='libSkiaSharp.dll'; RESOURCE='CEF' ;;
  win-arm64) ARCH='Aarch64'; KIND='PE32+'; SKIA='libSkiaSharp.dll'; RESOURCE='CEF' ;;
  linux-x64) ARCH='x86-64'; KIND='ELF 64-bit'; SKIA='libSkiaSharp.so'; RESOURCE='CEF' ;;
  linux-arm64) ARCH='aarch64'; KIND='ELF 64-bit'; SKIA='libSkiaSharp.so'; RESOURCE='CEF' ;;
  *) echo "desktop-native: unsupported RID $RID" >&2; exit 2 ;;
esac
# The browser library's path is the loader protocol's (the entry preloads it from there): the payload must put it there.
PROTOCOL="$(dirname "${BASH_SOURCE[0]}")/loader-protocol.json"
CEF="$(jq -er --arg os "${RID%%-*}" '.browser.library[$os]' "$PROTOCOL")"
require_file() {
  [ -s "$ROOT/$1" ] || { echo "desktop-native: missing or empty $1 for $RID" >&2; exit 1; }
}
check_binary() {
  require_file "$1"
  local description
  description="$(file -b "$ROOT/$1")"
  if [[ "$description" != *"$KIND"* || ( "$description" != *"$ARCH"* && ! ( "$RID" == win-arm64 && "$description" == *ARM64* ) ) ]]; then
    echo "desktop-native: wrong native architecture for $RID: $1: $description" >&2
    exit 1
  fi
  echo "desktop-native: $RID $1: $description"
}
check_binary "$CEF"
# The libraries the entry loads before the browser library are the loader protocol's too: the payload must put each there.
while IFS= read -r shared; do
  check_binary "$shared"
done < <(jq -r --arg os "${RID%%-*}" '.sharedLibraries[$os][]' "$PROTOCOL")
check_binary "$SKIA"
# The browser helper, at the protocol's place (eng/build-browser-helper.sh); on macOS the whole standard helper set.
case "$RID" in
  osx-*)
    # shellcheck source=eng/macos/helpers/helper-apps.sh
    source "$(dirname "${BASH_SOURCE[0]}")/macos/helpers/helper-apps.sh"
    while IFS='|' read -r name _id _entitlements; do
      check_binary "CEF/$name.app/Contents/MacOS/$name"
    done < <(helper_apps)
    ;;
  *) check_binary "$(jq -er --arg os "${RID%%-*}" '.browser.helper[$os]' "$(dirname "${BASH_SOURCE[0]}")/loader-protocol.json")" ;;
esac
while IFS= read -r -d '' binary; do
  [ "$binary" = "$ROOT/$CEF" ] || check_binary "${binary#"$ROOT/"}"
done < <(find "$ROOT/CEF" -type f \( -name '*.dll' -o -name '*.so' -o -name '*.so.*' -o -name '*.dylib' \) -print0)
require_file "$RESOURCE/icudtl.dat"
require_file "$RESOURCE/resources.pak"
case "$RID" in
  osx-*) require_file "$RESOURCE/en.lproj/locale.pak" ;;
  *) require_file "$RESOURCE/locales/en-US.pak" ;;
esac
require_file 'licenses/CEF-LICENSE.txt'
require_file 'licenses/SkiaSharp-LICENSE.txt'
require_file 'licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt'
for font in NotoSans OpenDyslexic AtkinsonHyperlegibleNext Lexend; do
  require_file "licenses/$font-OFL.txt"
done
case "$RID" in
  win-*) check_binary 'av_libglesv2.dll'; require_file 'licenses/ANGLE-LICENSE.txt' ;;
  linux-*)
    bash "$(dirname "$0")/build-linux-media.sh" --rid "$RID" --output "$ROOT/media" --verify-output
    while IFS= read -r -d '' binary; do
      check_binary "${binary#"$ROOT/"}"
    done < <(find "$ROOT/media/lib" -type f \( -name '*.so' -o -name '*.so.*' \) -print0)
    ;;
esac
echo "desktop-native: $RID payload architecture and resources passed; desktop execution remains a separate check"
