#!/usr/bin/env bash
# Sourced. helper_apps prints the standard macOS helper set (variants.txt), one app per line, as
#   <app name>|<bundle id suffix>|<entitlements file, absolute; empty for none>
# with each name resolved from the base app's place in eng/loader-protocol.json (browser.helper.osx): "Denice Helper",
# then "Denice Helper (<variant>)". The one reader of variants.txt, shared by the build (eng/build-browser-helper.sh),
# the layout check (eng/check-desktop-native.sh) and CI's mac signing step.
helper_apps() {
  local dir repo base variant id entitlements
  dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
  repo="$(cd "$dir/../../.." && pwd)"
  base="$(basename "$(jq -er '.browser.helper.osx' "$repo/eng/loader-protocol.json")")"
  while IFS='|' read -r variant id entitlements; do
    case "$variant" in '#'*) continue ;; esac
    if [ "$entitlements" = - ]; then entitlements=""; else entitlements="$dir/$entitlements"; fi
    echo "$base${variant:+ ($variant)}|$id|$entitlements"
  done < "$dir/variants.txt"
}
