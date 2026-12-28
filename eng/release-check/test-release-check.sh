#!/usr/bin/env bash
# Tests eng/release-check/check.sh (and through it release-check.cs and the updater's own ReleaseCandidate.Highest) on
# made-up release lists, without the network: each case is the published releases, the release about to be published,
# and whether `denice update` on that release's own channel must pick it. Tim's channels (2026-12-02): "A user is on main
# (published) by default, can be invited into dev and fast. ... users do not get fast if they are only on dev, they only
# get dev or main (a higher main with more features should include any existing dev drops)."
# The cases also pin the order the check uses to DeniceVersion's: numbers compare as numbers, a release outranks a
# pre-release of the same number, and internal builds are seen only on the internal channel.
#
# Usage: eng/release-check/test-release-check.sh
# Requires: jq, the pinned .NET SDK (global.json).
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
RIDS="osx-arm64 win-x64 linux-x64"
CATEGORIES="$HERE/../obj/binary-categories.yaml"

passed=0
die() { printf '  FAIL %s\n' "$*" >&2; exit 1; }

# release <tag> <rid>...: a published release with a release file for each <rid> (version <tag>+<7 hex>).
release() {
  local tag="$1" assets='[]' rid name prerelease=false; shift
  case "$tag" in *-*) prerelease=true ;; esac
  for rid in "$@"; do
    name="denice-v$tag+0000000-$rid.zip"
    assets="$(jq --arg name "$name" --arg url "https://github.com/denice-aios/denice/releases/download/$tag/$name" \
      '. + [{name: $name, size: 1, browser_download_url: $url}]' <<< "$assets")"
  done
  jq -n --arg tag "$tag" --argjson prerelease "$prerelease" --argjson assets "$assets" \
    '{tag_name: $tag, draft: false, prerelease: $prerelease, assets: $assets}'
}

# expect <pass|fail:<winner>|usage> <what> <tag-to-publish> <rids-it-ships> [<published>...]: runs check.sh and checks
# its verdict; a failure must name the version that beats the release. A <published> release is <tag> (a file for every
# platform) or <tag>@<rid>,<rid>... (files for those platforms only).
expect() {
  local want="$1" what="$2" tag="$3" ships="$4" dist out code published winner=""; shift 4
  dist="$WORK/dist-$passed"; published="$WORK/published-$passed.json"
  mkdir -p "$dist"
  for rid in $ships; do printf 'zip' > "$dist/denice-v$tag+abc1234-$rid.zip"; done
  { echo '['; local first=1; for t in "$@"; do [ "$first" = 1 ] || echo ','; first=0; case "$t" in *@*) release "${t%@*}" $(tr ',' ' ' <<< "${t#*@}") ;; *) release "$t" $RIDS ;; esac; done; echo ']'; } > "$published"
  code=0; out="$("$HERE/check.sh" "$published" "$tag" "$tag+abc1234" "$dist" 2>&1)" || code=$?
  case "$want" in
    pass) [ "$code" = 0 ] || die "$what: expected $tag to be picked; exit $code: $out" ;;
    fail:*)
      winner="${want#fail:}"
      [ "$code" = 1 ] || die "$what: expected exit 1; exit $code: $out"
      grep -qF "would pick $winner+0000000, not $tag+abc1234" <<< "$out" || die "$what: the failure does not name $winner and $tag: $out" ;;
    usage) [ "$code" = 2 ] || die "$what: expected exit 2; exit $code: $out" ;;
  esac
  passed=$((passed + 1)); printf '  ok   %s\n' "$what"
}

echo "release-check: fast (internal channel) sees fast, dev and main"
expect pass "fast over earlier fast, dev and main" 0.1.300-internal "$RIDS" 0.1.250-internal 0.1.200-pre-release 0.1.100
expect fail:0.1.200 "fast with main's own number loses to main (a release outranks a pre-release of its number)" \
  0.1.200-internal "$RIDS" 0.1.200
expect fail:0.1.400-pre-release "fast loses to a later dev" 0.1.300-internal "$RIDS" 0.1.400-pre-release
expect fail:0.1.400-internal "fast loses to a later fast" 0.1.300-internal "$RIDS" 0.1.400-internal

echo "release-check: dev (pre-release channel) sees dev and main, never fast"
expect pass "dev over earlier dev and main, though fast is later" 0.1.300-pre-release "$RIDS" 0.1.900-internal 0.1.250-pre-release 0.1.100
expect fail:0.1.400 "dev loses to a later main" 0.1.300-pre-release "$RIDS" 0.1.400
expect fail:0.1.300 "dev loses to main of the same number" 0.1.300-pre-release "$RIDS" 0.1.300
expect pass "numbers compare as numbers, not text (1000 > 999)" 0.1.1000-pre-release "$RIDS" 0.1.999-pre-release

echo "release-check: main (stable channel, and the default) sees main only"
expect pass "main over earlier main, though dev and fast are later" 0.1.300 "$RIDS" 0.1.900-internal 0.1.800-pre-release 0.1.200
expect pass "the first main release (the default channel turns stable with it)" 0.1.300 "$RIDS" 0.1.800-pre-release
expect fail:0.1.400 "main loses to a later main" 0.1.300 "$RIDS" 0.1.400

echo "release-check: every platform, and only real release channels"
expect fail:0.1.600-pre-release "each platform on its own: a later release for one platform beats it there" \
  0.1.500-pre-release "$RIDS" 0.1.400-pre-release 0.1.600-pre-release@win-x64
expect usage "a working build is on no release channel" 0.1.300-working "$RIDS" 0.1.100

# The tool's build (check.sh) is a build of Denice.Updates and what it references like any other: it writes the binary
# categories file, restoring what the located-types pass needs, so the rules that read the file (DN0107, DN0108, DN0111,
# DN0113, DN0116) judge it. No file, or one the pass could not read wholly, fails (on a fresh checkout, as in CI, the
# file is the one this build wrote).
[ -f "$CATEGORIES" ] || die "the release check's build wrote no $CATEGORIES"
unread="$(grep -c 'locatedComplete: false' "$CATEGORIES" || true)"
[ "$unread" = 0 ] || die "the release check's build could not read every registration ($unread binaries locatedComplete: false)"
echo "release-check: the tool was built with the binary categories file ($(grep -c '^  - name:' "$CATEGORIES") binaries, every one read), so the rules that read it judged Denice.Updates"
echo "release-check: $passed cases passed"
