#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Keeps each Linux media bundle (eng/build-linux-media.sh's output) once, in the ci-mirror release, so CI builds it
# only when its inputs change (Tim, Dec 17: "built once whenever its inputs change and stored in ci-mirror under a name
# made from the hash of eng/build-linux-media.sh ... plus the CPU type. Every run downloads it through
# download-pinned.sh and checks the hash; it never rebuilds unless no asset exists for that hash.").
#
#   eng/linux-media-store.sh name  --rid <rid>                 the bundle's name: linux-media-<rid>-<sha256 of the script>.tar.gz
#   eng/linux-media-store.sh fetch --rid <rid> --output <dir>  our stored bundle into <dir> (which must not exist),
#                                                              checked; exit 3 when none is stored for this script
#   eng/linux-media-store.sh store --rid <rid> --output <dir>  stores the bundle built into <dir>, unless one is
#                                                              stored under its name already (never replaced;
#                                                              eng/ci-mirror-store.sh, CI only)
#
# The script is the bundle's only input: it pins every source (SHA-256), the build images (digests) and the steps, and
# the bundle's build-manifest.json records its SHA-256, which `build-linux-media.sh --verify-output` requires to match
# the script that verifies it. A fetched bundle is checked twice: the archive against the SHA-256 stored beside it
# (<name>.sha256: the SHA-256 GitHub recorded when it was stored; eng/download-pinned.sh), then every file against the
# bundle's own SHA256SUMS, with the script hash, by --verify-output.
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
die() { echo "linux-media-store.sh: $*" >&2; exit 2; }
usage='usage: linux-media-store.sh name --rid <rid> | fetch|store --rid <rid> --output <dir>'

mode=${1:-}
[[ $# -gt 0 ]] && shift
rid='' output=''
while (($#)); do
  case "$1" in
    --rid) rid=${2:-}; shift 2 ;;
    --output) output=${2:-}; shift 2 ;;
    *) die "$usage" ;;
  esac
done
case "$rid" in linux-x64 | linux-arm64) ;; *) die "$usage" ;; esac

sha256() { if command -v sha256sum > /dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }
name="linux-media-$rid-$(sha256 "$REPO_ROOT/eng/build-linux-media.sh").tar.gz"
verify() { bash "$REPO_ROOT/eng/build-linux-media.sh" --rid "$rid" --output "$output" --verify-output > /dev/null; }

case "$mode" in
  name)
    echo "$name"
    ;;
  fetch)
    [[ -n $output ]] || die "$usage"
    [[ ! -e $output ]] || die "$output exists; fetch fills a new folder"
    status=0
    sum=$(bash "$REPO_ROOT/eng/download-pinned.sh" --stored-sha256 "$name") || status=$?
    if ((status == 3)); then
      echo "linux-media-store: no bundle is stored for this script ($name)" >&2
      exit 3
    fi
    ((status == 0)) || exit "$status"
    # The last line only: a shell startup file (BASH_ENV) may print before the script does.
    sum=$(tail -n 1 <<< "$sum")
    [[ $sum =~ ^[[:xdigit:]]{64}$ ]] || die "the SHA-256 stored for $name is not one: $sum"
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    bash "$REPO_ROOT/eng/download-pinned.sh" "$name" "$sum" "$work/$name" ''
    mkdir -p "$output.unpack"
    tar -xzf "$work/$name" -C "$output.unpack"
    mv "$output.unpack" "$output"
    verify
    echo "linux-media-store: $name (SHA-256 $sum) into $output, verified" >&2
    ;;
  store)
    [[ -n $output && -d $output ]] || die "$usage"
    verify
    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    # The same bytes for the same files: sorted names, no owners, no times, no gzip header time.
    (cd "$output" && find . -type f | LC_ALL=C sort | tar --no-recursion --owner=0 --group=0 --numeric-owner --mtime=@0 -cf - -T -) \
      | gzip -n -9 > "$work/$name"
    bash "$REPO_ROOT/eng/ci-mirror-store.sh" "$work/$name"
    ;;
  *) die "$usage" ;;
esac
