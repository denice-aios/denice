#!/usr/bin/env bash
# CI pre-job build-id computation (decision 25, option b). Computes the ONE build id for a CI run and prints it
# as key=value lines; a GitHub Actions pre-job runs this once and passes the values to every downstream job as
# -p:Denice... so the 3 per-OS machine jobs + the release job all stamp the identical id. The Day/Time math
# here intentionally mirrors the pre-solution MSBuild target (authorized to live in these two places).
#
# Usage: eng/compute-build-id.sh [channel] [version-file] [commit] [release-tag]
#   channel       "dev" => -pre-release; "fast" => -internal; "working" => -working; "merge-queue" => -merge-queue;
#                 "local" => -local (eng/devsetup.sh run: kept beside its app, never updated);
#                 "pr-<number>" => -pr-<number> (pr-build-version-channel); else release.
#   version-file  the commit's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT"):
#                 JSON {major_minor, day, time, combined, hash}, no channel.
#   commit        the commit whose short SHA is the hash (default HEAD): the pull request head, merge group head or push
#                 commit, never GitHub's temporary merge commit.
#   release-tag   a release tag that points at the commit (e.g. 0.1.109154872-internal).
# The number, in this order (.github/actions/ci-version-file finds the release and the file):
#   1. release-tag given: MAJOR.MINOR and combined from the tag without its channel indicator, the hash from commit; the
#      version file is written from them. A promotion pins the released commit, so it keeps the release's number.
#   2. version-file exists: read from it, nothing computed (Tim: "WE ARE ONLY GOING TO embed what's in the file.").
#   3. otherwise the first run for this commit: computed as below and, given a version-file, written to it.
# Either way the channel is this run's own ("THE channel indicator CAN GET CHANGED on later builds").
# If $GITHUB_OUTPUT is set, the values are also appended there for use as job outputs.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
CHANNEL="${1:-${DENICE_CHANNEL:-}}"
VERSION_FILE="${2:-}"
COMMIT="${3:-HEAD}"
RELEASE_TAG="${4:-}"
WRITE_FILE=false

if [ -n "$RELEASE_TAG" ]; then
  # The release's number: the tag without its channel indicator.
  if [[ ! $RELEASE_TAG =~ ^([0-9]+\.[0-9]+)\.([0-9]+)(-.+)?$ ]]; then
    echo "compute-build-id: release tag '$RELEASE_TAG' is not MAJOR.MINOR.combined[-channel]" >&2
    exit 1
  fi
  MAJOR_MINOR="${BASH_REMATCH[1]}"
  COMBINED="${BASH_REMATCH[2]}"
  DAY=$(( COMBINED / 43200 ))
  TIME=$(( COMBINED % 43200 ))
  HASH=$(git rev-parse --short=7 "$COMMIT")
  WRITE_FILE=true
elif [ -n "$VERSION_FILE" ] && [ -e "$VERSION_FILE" ]; then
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
  if [ "${CI_PROBE_VERSION_STAMP:-false}" = true ]; then
    NOW=$(git show -s --format=%ct "$COMMIT")
  else
    NOW=$(date -u +%s)
  fi
  DAY=$(( (NOW - EPOCH) / 86400 ))
  TIME=$(( (NOW % 86400) / 2 ))
  COMBINED=$(( DAY * 43200 + TIME ))
  if ! HASH=$(git rev-parse --short=7 "$COMMIT" 2>/dev/null); then
    # A local build with no git may carry the placeholder; a CI build stamping a release as +local may not.
    if [ -n "${CI:-}" ] || [ -n "${GITHUB_OUTPUT:-}" ]; then
      echo "compute-build-id: git rev-parse failed in CI, so the build would be stamped +local" >&2
      exit 1
    fi
    HASH=local
  fi
  [ -z "$VERSION_FILE" ] || WRITE_FILE=true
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
if [ "$WRITE_FILE" = true ]; then
  # The commit's version file: the number only, never the channel.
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
  local) PRE="-local" ;;   # a local build (eng/devsetup.sh run): kept beside its own app and never updated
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
