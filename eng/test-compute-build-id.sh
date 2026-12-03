#!/usr/bin/env bash
# Tests eng/compute-build-id.sh's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT
# -> TROUGH JOINS UP TO FINAL BRANCH -> THAT file is used to compute any BUILDS... BUT THE channel indicator CAN GET
# CHANGED on later builds."). Runs in the CI version job before the run's own number is made.
#   1. A first run (no file yet) computes the number and writes the file: the number only, no channel.
#   2. A second run of the same commit, later and on another channel, reads the file: the same Day, Time, combined and
#      hash, and a tag and version that differ only in the channel indicator.
#   3. The hash is the given commit's own short SHA.
#   4. Release first: a release tag gives the number without its channel indicator, over an existing file, and
#      rewrites the file; a tag that is not MAJOR.MINOR.combined[-channel] fails.
#   5. A file that does not hold together (combined is not day*43200+time) fails instead of stamping it.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-compute-build-id.sh: FAIL $*" >&2; exit 1; }

# value <key> <key=value output>: one field of compute-build-id.sh's output.
value() { sed -n "s/^$1=//p" <<< "$2"; }

file="$work/version.json"
first="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" pr-7 "$file")"
[ -s "$file" ] || fail "the first run wrote no version file"
jq -e 'keys == ["combined", "day", "hash", "major_minor", "time"]' "$file" > /dev/null \
  || fail "the version file holds other fields than the number: $(cat "$file")"
echo "test-compute-build-id.sh: ok  first run wrote $(jq -c . "$file")"

# Wait past the 2-second Time resolution, so a second run that computed instead of reading would get another number.
sleep 3
second="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" working "$file")"
for key in day time combined hash; do
  [ "$(value "$key" "$first")" = "$(value "$key" "$second")" ] \
    || fail "second run's $key is $(value "$key" "$second"), the first run's was $(value "$key" "$first")"
done
number="$(jq -r '"\(.major_minor).\(.combined)"' "$file")"
hash="$(jq -r .hash "$file")"
[ "$(value tag "$first")" = "$number-pr-7" ] || fail "first tag $(value tag "$first") is not $number-pr-7"
[ "$(value tag "$second")" = "$number-working" ] || fail "second tag $(value tag "$second") is not $number-working"
[ "$(value version "$first")" = "$number-pr-7+$hash" ] || fail "first version $(value version "$first")"
[ "$(value version "$second")" = "$number-working+$hash" ] || fail "second version $(value version "$second")"
[ "$(value channel "$second")" = working ] || fail "second channel $(value channel "$second")"
echo "test-compute-build-id.sh: ok  second run of the same commit: $(value version "$first") -> $(value version "$second")"

# A local build (eng/devsetup.sh run) is marked -local: the loader keeps its versions beside its app and it never updates.
local_build="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" local "$file")"
[ "$(value version "$local_build")" = "$number-local+$hash" ] || fail "local version $(value version "$local_build")"
echo "test-compute-build-id.sh: ok  a local build is $(value version "$local_build")"

# The hash is the given commit's own short SHA (a pull request run's head, not GitHub's temporary merge commit).
parent="$(git rev-parse HEAD~1)"
own="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" pr-7 "$work/own.json" "$parent")"
[ "$(value hash "$own")" = "$(git rev-parse --short=7 "$parent")" ] || fail "hash $(value hash "$own") is not the given commit's"
[ "$(jq -r .hash "$work/own.json")" = "$(git rev-parse --short=7 "$parent")" ] || fail "the file's hash is not the given commit's"
echo "test-compute-build-id.sh: ok  the hash is the given commit's own ($(value hash "$own"))"

# Release first: a release tag that points at the commit gives the number, without its channel indicator, even when a
# version file with another number exists; the file is rewritten from the release.
released="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" dev "$file" "$parent" 0.1.109154872-internal)"
[ "$(value tag "$released")" = 0.1.109154872-pre-release ] || fail "release-first tag $(value tag "$released") is not 0.1.109154872-pre-release"
[ "$(value version "$released")" = "0.1.109154872-pre-release+$(git rev-parse --short=7 "$parent")" ] \
  || fail "release-first version $(value version "$released")"
[ "$(value day "$released")" = 2526 ] && [ "$(value time "$released")" = 31672 ] \
  || fail "release-first day/time $(value day "$released")/$(value time "$released") are not 2526/31672"
[ "$(jq -c '[.major_minor, .combined]' "$file")" = '["0.1",109154872]' ] || fail "the file was not rewritten from the release"
main="$(GITHUB_OUTPUT='' "$here/compute-build-id.sh" '' "$work/main.json" "$parent" 0.1.109154872-pre-release)"
[ "$(value tag "$main")" = 0.1.109154872 ] || fail "a main build of the released commit got tag $(value tag "$main")"
echo "test-compute-build-id.sh: ok  release first: 0.1.109154872-internal -> $(value version "$released"), main $(value tag "$main")"
if GITHUB_OUTPUT='' "$here/compute-build-id.sh" dev "$work/bad.json" "$parent" v0.1-internal > /dev/null 2>&1; then
  fail "a release tag that is not MAJOR.MINOR.combined[-channel] was accepted"
fi

jq '.combined += 1' "$file" > "$work/broken.json"
if GITHUB_OUTPUT='' "$here/compute-build-id.sh" working "$work/broken.json" > /dev/null 2>&1; then
  fail "a version file whose combined is not day*43200+time was accepted"
fi
echo "test-compute-build-id.sh: ok  an inconsistent version file is refused"
