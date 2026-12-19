#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
#
# Stores one file in the ci-mirror release (eng/download-pinned.sh's copies), under its own file name, with its SHA-256
# beside it as <name>.sha256, and never replaces a stored file (Tim, Dec 17: "A stored asset for a hash is never
# replaced."). The SHA-256 is the one GitHub recorded for the stored bytes, uploaded last, so a stored <name>.sha256
# always names a whole file; `eng/download-pinned.sh --stored-sha256 <name>` reads it.
#
#   eng/ci-mirror-store.sh <file>      needs gh with a token that may write release assets (GH_TOKEN); CI only
#   eng/ci-mirror-store.sh --stored    prints "<name> <sha256:digest>" per stored file
set -euo pipefail

RELEASE=ci-mirror
repository=${GITHUB_REPOSITORY:-denice-aios/denice}
die() { echo "ci-mirror-store.sh: $*" >&2; exit 2; }
[[ $# -eq 1 ]] || die 'usage: ci-mirror-store.sh <file> | --stored'
command -v gh > /dev/null || die 'storing needs gh'
release_id=$(gh api "repos/$repository/releases/tags/$RELEASE" --jq .id)
stored() { gh api --paginate "repos/$repository/releases/$release_id/assets?per_page=100" --jq '.[] | "\(.name) \(.digest)"'; }
if [[ $1 == --stored ]]; then stored; exit 0; fi
file=$1
[[ -f $file ]] || die "no file $file"
name=$(basename "$file")
digest_of() { stored | awk -v n="$1" '$1 == n { print $2 }'; }
sha256() { if command -v sha256sum > /dev/null; then sha256sum "$1" | cut -d' ' -f1; else shasum -a 256 "$1" | cut -d' ' -f1; fi; }

if [[ -n $(digest_of "$name.sha256") ]]; then
  echo "ci-mirror-store: $name is stored already; kept (a stored file is never replaced)" >&2
  exit 0
fi
if [[ -z $(digest_of "$name") ]]; then
  # A failed upload whose file is there afterwards is another run's, stored first: that copy stays.
  gh release upload "$RELEASE" "$file" --repo "$repository" || [[ -n $(digest_of "$name") ]] || die "could not store $name"
fi
digest=$(digest_of "$name")
[[ $digest =~ ^sha256:[[:xdigit:]]{64}$ ]] || die "GitHub recorded no SHA-256 for $name (${digest:-none})"
if [[ ${digest#sha256:} != $(sha256 "$file") ]]; then
  echo "ci-mirror-store: the stored $name is another run's (SHA-256 ${digest#sha256:}); it stays" >&2
fi
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
echo "${digest#sha256:}" > "$work/$name.sha256"
gh release upload "$RELEASE" "$work/$name.sha256" --repo "$repository" || [[ -n $(digest_of "$name.sha256") ]] \
  || die "could not store $name.sha256"
echo "ci-mirror-store: stored $name (SHA-256 ${digest#sha256:}) in $RELEASE" >&2
