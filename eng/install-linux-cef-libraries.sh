#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Installs the Ubuntu 24.04 system libraries CEF and the desktop need on a Linux test host, plus any extra packages named
# as arguments. Test-host provisioning only: the product installs no system packages. Source: DT_NEEDED of the pinned
# cef.runtime.linux-x64 156.0.15 ELFs plus libSkiaSharp.so, and libraries libcef.so opens at runtime
# (handoff/linux-cef-deps/AUDIT.md). Used by the Linux GPU fixture job and by the hosted Linux test legs.
#
#   install-linux-cef-libraries.sh [extra-package ...]
#   install-linux-cef-libraries.sh --list      prints the list, one package per line, and installs nothing (eng/devsetup.sh
#                                              checks a developer's machine against it)
#
# DENICE_APT_DEB_CACHE=<dir> (the Linux GPU job keeps <dir> in the Actions cache): when <dir> holds a Packages index, it
# is a local repository of the .debs an earlier run downloaded, and apt installs from it with no mirror in its sources
# (Azure mirror stalls failed PR #139's GPU runs twice). Otherwise apt installs from the mirror, keeps each .deb it
# downloads in <dir>, and the Packages index is written for the next run.
set -euo pipefail

packages=(
  libasound2t64 libatk1.0-0t64 libatk-bridge2.0-0t64 libatspi2.0-0t64 libcairo2 libcups2t64 libdbus-1-3
  libdrm2 libexpat1 libfontconfig1 libgbm1 libglib2.0-0t64 libnspr4 libnss3 libpango-1.0-0 libudev1
  libx11-6 libx11-xcb1 libxcb1 libxcb-dri3-0 libxcomposite1 libxcursor1 libxdamage1 libxext6 libxfixes3
  libxkbcommon0 libxrandr2 libxshmfence1 libegl1 libgles2 libgl1 libpulse0 libpci3 libicu74
)
if [ "${1:-}" = --list ]; then
  printf '%s\n' "${packages[@]}"
  exit 0
fi

apt="$(dirname "${BASH_SOURCE[0]}")/apt-get.sh"   # sudo apt-get that waits for the package lock
cache=${DENICE_APT_DEB_CACHE:-}
if [ -z "$cache" ]; then
  "$apt" update -q
  "$apt" install -y -q --no-install-recommends "${packages[@]}" "$@"
  exit 0
fi

mkdir -p "$cache"
cache=$(realpath "$cache")
if [ -f "$cache/Packages" ]; then
  # The cached repository is apt's only source: its own source list, an empty sources.list.d and its own package lists.
  echo "Installing from the cached .debs in $cache; no mirror is in apt's sources:"
  awk '/^Filename: / { print "  " $2 }' "$cache/Packages"
  state=$(mktemp -d)
  mkdir -p "$state/sources.list.d" "$state/lists/partial" "$state/archives/partial"
  echo "deb [trusted=yes] file:$cache ./" > "$state/sources.list"
  local_only=(-o "Dir::Etc::SourceList=$state/sources.list" -o "Dir::Etc::SourceParts=$state/sources.list.d"
    -o "Dir::State::Lists=$state/lists" -o "Dir::Cache::Archives=$state/archives")
  "$apt" update -q "${local_only[@]}"
  "$apt" install -y -q --no-install-recommends "${local_only[@]}" "${packages[@]}" "$@"
  exit 0
fi

echo "No cached .debs in $cache: installing from the mirror and keeping each downloaded .deb there."
mkdir -p "$cache/partial"
"$apt" update -q
"$apt" install -y -q --no-install-recommends -o "Dir::Cache::Archives=$cache" "${packages[@]}" "$@"
sudo rm -rf "$cache/partial" "$cache/lock"
sudo chown -R "$(id -u):$(id -g)" "$cache"
# The Packages index: each .deb's control fields plus the Filename, Size and SHA256 apt needs to read it.
: > "$cache/Packages"
shopt -s nullglob
for deb in "$cache"/*.deb; do
  {
    dpkg-deb --field "$deb"
    printf 'Filename: ./%s\nSize: %s\nSHA256: %s\n\n' "$(basename "$deb")" "$(stat -c %s "$deb")" "$(sha256sum "$deb" | cut -d' ' -f1)"
  } >> "$cache/Packages"
  echo "  cached $(basename "$deb")"
done
