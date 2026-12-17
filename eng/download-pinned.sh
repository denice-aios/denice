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
# curl option newer than 7.29. Tests set DENICE_DOWNLOAD_MIRROR (another base address, e.g. file://) and
# DENICE_DOWNLOAD_PAUSE (the first wait in seconds; 0 for none).
set -euo pipefail

mirror=${DENICE_DOWNLOAD_MIRROR:-https://github.com/denice-aios/denice/releases/download/ci-mirror}
if [[ $# -eq 1 && $1 == --mirror ]]; then echo "$mirror"; exit 0; fi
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
[[ $# -eq 4 ]] || { echo 'usage: download-pinned.sh <name> <sha256> <destination> <original-url> | --mirror | --stored-sha256 <name>' >&2; exit 2; }
name=$1 sha256=$2 destination=$3 original=$4
addresses=("$mirror/$name")
if [[ -n $original ]]; then addresses+=("$original"); fi

file_sha256() {
  if command -v sha256sum >/dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi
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
