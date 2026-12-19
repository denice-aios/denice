#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Downloads one pinned file: our copy first, then the original host, and keeps it only when its SHA-256 is the pin.
# Every script that fetches a pinned outside file uses this, so one host that does not answer never fails a CI job
# (Dec 16: three linux-media runs failed on "curl: (7) Failed connect to dri.freedesktop.org:443; Connection timed
# out", which curl's own --retry does not retry).
#
#   eng/download-pinned.sh <name> <sha256> <destination> <original-url>
#   eng/download-pinned.sh <name> <sha256> <destination> ''      a file only we have (one CI built): our copy alone
#   eng/download-pinned.sh --tool <file> <destination>
#                                        a pinned tool file of eng/dev-tools.json (an installer, cosign, yq, the Mac
#                                        runner, Windows' embeddable Python): its SHA-256 is the pin "<file>-sha256", its version the pin of its
#                                        tool, and our copy's name and its original address come from the table below
#   eng/download-pinned.sh --tool-plan  one line per pinned tool file: <name of our copy> <sha256> <original url>
#                                        (.github/workflows/ci-mirror-tools.yml stores the copies ci-mirror lacks)
#   eng/download-pinned.sh --mirror     prints the base address of our copies (for Cerbero's extra_mirrors)
#   eng/download-pinned.sh --stored-sha256 <name>
#                                        prints the SHA-256 our copy of a file only we have was stored with (its
#                                        <name>.sha256 beside it), or exits 3 when no copy is stored under that name
#
# <name> is the file's name on our copy: an asset of the "ci-mirror" release of denice-aios/denice, a release that only
# holds these copies (prerelease, never "latest", left out of the release list Denice and install.sh read; see
# eng/list-releases.sh). Each try connects within 20 s; any failure (no connection, an HTTP error, a cut-off transfer,
# a different SHA-256) moves to the next address, and after both addresses failed the script waits (10, 20, 40 s) and
# tries both again, four rounds in all. The file appears at <destination> only once its SHA-256 matched.
#
# Works with the curl and coreutils of CentOS 7 (the manylinux2014 image eng/build-linux-media.sh builds in): it uses no
# curl option newer than 7.29. Tests set DENICE_DOWNLOAD_MIRROR (another base address, e.g. file://),
# DENICE_DOWNLOAD_PAUSE (the first wait in seconds; 0 for none) and DENICE_DEV_TOOLS (another eng/dev-tools.json).
set -euo pipefail

mirror=${DENICE_DOWNLOAD_MIRROR:-https://github.com/denice-aios/denice/releases/download/ci-mirror}
if [[ $# -eq 1 && $1 == --mirror ]]; then echo "$mirror"; exit 0; fi
dev_tools=${DENICE_DEV_TOOLS:-"$(dirname "${BASH_SOURCE[0]}")/dev-tools.json"}
pin() { sed -n "s/^[[:space:]]*\"$1\"[[:space:]]*:[[:space:]]*\"\([^\"]*\)\".*/\1/p" "$dev_tools"; }

# <file>: sets TOOL (its version's pin), COPY (the name of our copy) and ORIGINAL (its project's address), or returns 1
# when <file> is no pinned tool file (the cargo tools and Zig pins have their own installs). Every name of our copy
# carries the version, so two versions never share a name (a stored copy is never replaced).
#   dotnet-install  Microsoft's install scripts; the pin is the dotnet/install-scripts commit they were served from.
#                   Microsoft serves only the newest at its address, so once it changes only our copy matches the pin.
#   rustup          rustup's installer for macOS and Linux, and rustup-init.exe per Windows triple.
#   cosign, yq      the project's release files.
#   actions-runner  GitHub's runner for the development Mac (eng/mac-runner/start.sh), per platform.
#   python-embed    Python's embeddable package for Windows: the Windows GPU job runs eng/rerun-unstable-tests.py with it,
#                   since that runner has no Python of its own.
describe_tool() {
  local file=$1 version triple
  case "$file" in
    dotnet-install.sh | dotnet-install.ps1) TOOL=dotnet-install ;;
    rustup-init.sh | rustup-init-*.exe) TOOL=rustup ;;
    cosign-*) TOOL=cosign ;;
    yq_*) TOOL=yq ;;
    actions-runner-*) TOOL=actions-runner ;;
    python-embed-*) TOOL=python-embed ;;
    *) return 1 ;;
  esac
  version=$(pin "$TOOL")
  [[ -n $version ]] || { echo "download-pinned: $dev_tools has no \"$TOOL\"" >&2; exit 2; }
  case "$file" in
    dotnet-install.*)
      COPY="dotnet-install-${version:0:12}.${file##*.}"
      ORIGINAL="https://builds.dotnet.microsoft.com/dotnet/scripts/v1/$file" ;;
    rustup-init.sh)
      COPY="rustup-init-$version.sh"
      ORIGINAL="https://raw.githubusercontent.com/rust-lang/rustup/$version/rustup-init.sh" ;;
    rustup-init-*.exe)
      triple=${file#rustup-init-}
      triple=${triple%.exe}
      COPY="rustup-init-$version-$triple.exe"
      ORIGINAL="https://static.rust-lang.org/rustup/archive/$version/$triple/rustup-init.exe" ;;
    cosign-*)
      COPY="cosign-$version-${file#cosign-}"
      ORIGINAL="https://github.com/sigstore/cosign/releases/download/v$version/$file" ;;
    yq_*)
      COPY="yq-$version-${file#yq_}"
      ORIGINAL="https://github.com/mikefarah/yq/releases/download/v$version/$file" ;;
    actions-runner-*)
      COPY="$file-$version.tar.gz"
      ORIGINAL="https://github.com/actions/runner/releases/download/v$version/$COPY" ;;
    python-embed-*)
      COPY="python-$version-${file#python-}"
      ORIGINAL="https://www.python.org/ftp/python/$version/$COPY" ;;
  esac
}
if [[ $# -eq 1 && $1 == --tool-plan ]]; then
  sed -n 's/^[[:space:]]*"\([^"]*\)-sha256"[[:space:]]*:[[:space:]]*"\([[:xdigit:]]\{64\}\)".*/\1 \2/p' "$dev_tools" |
    while read -r file sha256; do
      if describe_tool "$file"; then echo "$COPY $sha256 $ORIGINAL"; fi
    done
  exit 0
fi
if [[ $# -eq 3 && $1 == --tool ]]; then
  describe_tool "$2" || { echo "download-pinned: $2 is not a pinned tool file" >&2; exit 2; }
  sha256=$(pin "$2-sha256")
  [[ -n $sha256 ]] || { echo "download-pinned: $dev_tools has no \"$2-sha256\"" >&2; exit 2; }
  set -- "$COPY" "$sha256" "$3" "$ORIGINAL"
fi
pause=${DENICE_DOWNLOAD_PAUSE:-10}
rounds=4

# A file only we have (the Linux media bundle, a cargo tool built where its project publishes no build) is stored with
# its SHA-256 in <name>.sha256, written once by the job that stored it. "Not stored" (HTTP 404) is an answer; any other
# failure is retried as a download is, and fails the step when every round failed.
if [[ $# -eq 2 && $1 == --stored-sha256 ]]; then
  name=$2
  for ((round = 1; round <= rounds; round++)); do
    status=0
    code=$(curl --location --silent --show-error --connect-timeout 20 --max-time 120 -o /dev/null -w '%{http_code}' "$mirror/$name.sha256") || status=$?
    if ((status == 0)) && [[ $code == 404 ]]; then
      echo "download-pinned: $name: not stored ($mirror/$name.sha256: HTTP 404)" >&2
      exit 3
    fi
    if ((status == 0)) && [[ $code == 200 ]]; then
      value=$(curl --fail --location --silent --show-error --connect-timeout 20 --max-time 120 "$mirror/$name.sha256") || status=$?
      if ((status == 0)) && [[ $value =~ ^[[:xdigit:]]{64}$ ]]; then echo "$value"; exit 0; fi
    fi
    echo "download-pinned: $name.sha256: round $round failed (curl exit $status, HTTP ${code:-none})" >&2
    if ((round < rounds)); then sleep $((pause * (1 << (round - 1)))); fi
  done
  exit 1
fi
[[ $# -eq 4 ]] || { echo 'usage: download-pinned.sh <name> <sha256> <destination> <original-url> | --tool <file> <destination> | --tool-plan | --mirror | --stored-sha256 <name>' >&2; exit 2; }
name=$1 sha256=$2 destination=$3 original=$4
addresses=("$mirror/$name")
if [[ -n $original ]]; then addresses+=("$original"); fi

# From standard input: given a file name with a backslash (a Windows path such as Git Bash's $RUNNER_TEMP), sha256sum
# starts its line with "\".
file_sha256() {
  if command -v sha256sum >/dev/null; then sha256sum < "$1" | cut -d' ' -f1; else shasum -a 256 < "$1" | cut -d' ' -f1; fi
}

partial="$destination.download"
for ((round = 1; round <= rounds; round++)); do
  for url in "${addresses[@]}"; do
    rm -f "$partial"
    status=0
    curl --fail --location --silent --show-error --connect-timeout 20 --max-time 1800 -o "$partial" "$url" || status=$?
    if ((status != 0)); then
      echo "download-pinned: $name: round $round: $url failed (curl exit $status)" >&2
      continue
    fi
    actual=$(file_sha256 "$partial")
    if [[ $actual == "$sha256" ]]; then
      mv "$partial" "$destination"
      echo "download-pinned: $name: from $url (SHA-256 $sha256)" >&2
      exit 0
    fi
    echo "download-pinned: $name: round $round: $url gave SHA-256 $actual, not the pinned $sha256" >&2
  done
  if ((round < rounds)); then
    sleep $((pause * (1 << (round - 1))))
  fi
done
rm -f "$partial"
echo "download-pinned: $name: no copy with SHA-256 $sha256 from ${addresses[*]} after $rounds rounds" >&2
exit 1
