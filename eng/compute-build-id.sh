#!/usr/bin/env bash
# CI pre-job build-id computation (decision 25, option b). Computes the ONE build id for a CI run and prints it
# as key=value lines; a GitHub Actions pre-job runs this once and passes the values to every downstream job as
# -p:Denice... so the 3 per-OS machine jobs + the release job all stamp the identical id. The Day/Time math
# here intentionally mirrors the pre-solution MSBuild target (authorized to live in these two places).
#
# Usage: eng/compute-build-id.sh [channel] [version-file]
#   channel       "dev" => -pre-release; "fast" => -internal; "working" => -working; "merge-queue" => -merge-queue;
#                 "pr-<number>" => -pr-<number> (pr-build-version-channel); else release.
#   version-file  the commit's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT"):
#                 JSON {major_minor, day, time, combined, hash}, no channel. If it exists, the number is read from it and
#                 nothing is computed (Tim: "WE ARE ONLY GOING TO embed what's in the file."); if not, the number is
#                 computed as below and written to it. Either way the channel is this run's own ("THE channel indicator
#                 CAN GET CHANGED on later builds"). .github/actions/ci-version-file finds and keeps the file.
# If $GITHUB_OUTPUT is set, the values are also appended there for use as job outputs.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CHANNEL="${1:-${DENICE_CHANNEL:-}}"
VERSION_FILE="${2:-}"

if [ -n "$VERSION_FILE" ] && [ -e "$VERSION_FILE" ]; then
  # The commit's number, exactly as its first run made it.
  MAJOR_MINOR=$(jq -er '.major_minor | select(test("^[0-9]+\\.[0-9]+$"))' "$VERSION_FILE")
  DAY=$(jq -er '.day | select(type == "number" and . >= 0 and . <= 65535)' "$VERSION_FILE")
  TIME=$(jq -er '.time | select(type == "number" and . >= 0 and . <= 43199)' "$VERSION_FILE")
  COMBINED=$(jq -er '.combined | select(type == "number")' "$VERSION_FILE")
  HASH=$(jq -er '.hash | select(test("^[0-9a-f]{7,}$"))' "$VERSION_FILE")
  if [ "$COMBINED" -ne $(( DAY * 43200 + TIME )) ]; then
    echo "compute-build-id: $VERSION_FILE: combined $COMBINED is not day*43200+time ($DAY, $TIME)" >&2
    exit 1
  fi
else
  EPOCH=1577836800                       # 2020-01-01T00:00:00Z
  NOW=$(date -u +%s)
  DAY=$(( (NOW - EPOCH) / 86400 ))
  TIME=$(( (NOW % 86400) / 2 ))
  COMBINED=$(( DAY * 43200 + TIME ))
  if ! HASH=$(git rev-parse --short=7 HEAD 2>/dev/null); then
    # A local build with no git may carry the placeholder; a CI build stamping a release as +local may not.
    if [ -n "${CI:-}" ] || [ -n "${GITHUB_OUTPUT:-}" ]; then
      echo "compute-build-id: git rev-parse failed in CI, so the build would be stamped +local" >&2
      exit 1
    fi
    HASH=local
  fi
fi

# The SINGLE owner of the assembled version string on the CI side (decisions compute-version-once /
# two-version-forms / channel-by-prerelease-id / release-fields). MAJOR.MINOR comes from the one config file
# (eng/version.props); the -pre-release suffix is applied HERE and nowhere else — no downstream job re-reads
# version.props or re-joins the string. `tag` is the release tag / MSBuild Version (no +hash); `version` is the
# full SemVer / InformationalVersion (with +hash). This mirrors the MSBuild owner in eng/version.compute.targets
# (the same authorized two-place mirror as the Day/Time formula above).
if [ -z "${MAJOR_MINOR:-}" ]; then
  MAJOR_MINOR=$(grep -oE '<DeniceMajorMinor>[^<]+' "$SCRIPT_DIR/version.props" | sed 's/.*>//')
fi
if [ -z "$MAJOR_MINOR" ]; then
  echo "compute-build-id: could not read <DeniceMajorMinor> from $SCRIPT_DIR/version.props" >&2
  exit 1
fi
if [ -n "$VERSION_FILE" ] && [ ! -e "$VERSION_FILE" ]; then
  # The first run for this commit: write its version file (the number only; never the channel).
  jq -n --arg mm "$MAJOR_MINOR" --argjson day "$DAY" --argjson time "$TIME" --argjson combined "$COMBINED" --arg hash "$HASH" \
    '{major_minor: $mm, day: $day, time: $time, combined: $combined, hash: $hash}' > "$VERSION_FILE"
fi
# The prerelease suffix is applied HERE and nowhere else. `dev` => `-pre-release`; a pull-request channel
# `pr-<number>` stamps `-pr-<number>` so a PR build is labelled by its PR, not as a pre-release
# (decision pr-build-version-channel); `fast` => `-internal` (internal builds, released only to the internal update
# channel; Tim, 2026-11-29); `working` => `-working` (artifacts only, never released); anything else
# (main) => no suffix.
case "$CHANNEL" in
  dev)  PRE="-pre-release" ;;
  fast) PRE="-internal" ;;
  working) PRE="-working" ;;
  merge-queue) PRE="-merge-queue" ;;   # a merge-queue group build: never released
  pr-*) PRE="-$CHANNEL" ;;
  *)    PRE="" ;;
esac
TAG="${MAJOR_MINOR}.${COMBINED}${PRE}"
VERSION="${TAG}+${HASH}"

printf 'day=%s\ntime=%s\ncombined=%s\nhash=%s\nchannel=%s\ntag=%s\nversion=%s\n' \
  "$DAY" "$TIME" "$COMBINED" "$HASH" "$CHANNEL" "$TAG" "$VERSION"

if [ -n "${GITHUB_OUTPUT:-}" ]; then
  {
    printf 'day=%s\n' "$DAY"
    printf 'time=%s\n' "$TIME"
    printf 'combined=%s\n' "$COMBINED"
    printf 'hash=%s\n' "$HASH"
    printf 'channel=%s\n' "$CHANNEL"
    printf 'tag=%s\n' "$TAG"
    printf 'version=%s\n' "$VERSION"
  } >> "$GITHUB_OUTPUT"
fi
