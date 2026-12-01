#!/usr/bin/env bash
# Tests eng/compute-build-id.sh's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT
# -> TROUGH JOINS UP TO FINAL BRANCH -> THAT file is used to compute any BUILDS... BUT THE channel indicator CAN GET
# CHANGED on later builds."). Runs in the CI version job before the run's own number is made.
#   1. A first run (no file yet) computes the number and writes the file: the number only, no channel.
#   2. A second run of the same commit, later and on another channel, reads the file: the same Day, Time, combined and
#      hash, and a tag and version that differ only in the channel indicator.
#   3. A file that does not hold together (combined is not day*43200+time) fails instead of stamping it.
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

jq '.combined += 1' "$file" > "$work/broken.json"
if GITHUB_OUTPUT='' "$here/compute-build-id.sh" working "$work/broken.json" > /dev/null 2>&1; then
  fail "a version file whose combined is not day*43200+time was accepted"
fi
echo "test-compute-build-id.sh: ok  an inconsistent version file is refused"
