#!/usr/bin/env bash
# The ONE owner of the Denice build version. Prints it as key=value lines; the CI `version` job runs this once and
# passes the values to every downstream job as -p:Denice... so every job stamps the identical version. The MSBuild
# mirror for a plain local `dotnet build` (eng/version.compute.targets) computes the same height with git.
#
# The version is MAJOR.MINOR.PATCH[-channel]+hash, with no clock anywhere:
#   HEIGHT  the number of first-parent commits on the commit since the last commit that set <DeniceMajorMinor> in
#           eng/version.props to its current value. A new minor starts again at 0. The same commit always gets the same
#           height.
#   PATCH   HEIGHT on every build but a local one; HEIGHT + 10000 on a local build, so a local build always outranks
#           every release of the same MAJOR.MINOR. HEIGHT must stay below 10000: at 10000 this fails and asks for the
#           minor version to be bumped.
#   hash    the commit's short SHA; a local build of a working tree with uncommitted changes adds `.dirty` to it, in the
#           build metadata only (+<hash>.dirty), so the pre-release stays exactly `local`.
#
# Usage: eng/compute-build-id.sh [channel] [version-file] [commit] [release-tag]
#   channel       "dev" => -pre-release; "fast" => -internal; "working" => -working; "merge-queue" => -merge-queue;
#                 "local" => -local (eng/devsetup.sh run: kept beside its app, never updated);
#                 "pr-<number>" => -pr-<number> (pr-build-version-channel), in CI -pr-<number>.<run>.<attempt>;
#                 "pr-0" => -pr-0, a probe build (.github/actions/ci-proof-plan/probe.py), no pull request; else release.
#   version-file  the commit's version file (Tim: "WE MAKE THE VErsion FILE ONCE!  ITS LIVES THE LIFE OF THE COMMIT"):
#                 JSON {major_minor, height, hash}, no channel.
#   commit        the commit whose height and short SHA make the version (default HEAD, which reads eng/version.props
#                 from the working tree): the pull request head, merge group head or push commit, never GitHub's
#                 temporary merge commit.
#   release-tag   a release tag that points at the commit (e.g. 0.2.41-internal). A release numbered by the earlier clock
#                 scheme (e.g. 0.1.109154872-internal) keeps its number as it is; it sorts below every 0.2 version.
# The number, in this order (.github/actions/ci-version-file finds the release and the file):
#   1. release-tag given: MAJOR.MINOR and the number from the tag without its channel indicator, the hash from commit;
#      the version file is written from them. A promotion pins the released commit, so it keeps the release's number.
#   2. version-file exists and holds a height: read from it, nothing computed (Tim: "WE ARE ONLY GOING TO embed what's in
#      the file."). A file of the earlier clock scheme (day, time, combined; no height) counts as missing.
#      Promotions to fast, dev or main (DENICE_RELEASE_BRANCH) require a release tag or valid file and stop here if
#      neither is available: a promotion never computes a new number (.github/actions/ci-version-file recovers an
#      expired file from the release-versions registry, read only).
#   3. DENICE_HEIGHT and DENICE_HASH set: the number a CI job was given by the `version` job, with eng/version.props'
#      MAJOR.MINOR, so a job's step can build the same number on another channel without the history.
#   4. otherwise the first run for this commit: computed as below and, given a version-file, written to it.
# Either way the channel is this run's own ("THE channel indicator CAN GET CHANGED on later builds").
# If $GITHUB_OUTPUT is set, the values are also appended there for use as job outputs.
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
CHANNEL="${1:-${DENICE_CHANNEL:-}}"
VERSION_FILE="${2:-}"
COMMIT="${3:-HEAD}"
RELEASE_TAG="${4:-}"
WRITE_FILE=false
LOCAL_OFFSET=10000

fail() { echo "compute-build-id: $*" >&2; exit 1; }
in_ci() { [ -n "${CI:-}" ] || [ -n "${GITHUB_OUTPUT:-}" ]; }
git_repo() { git -C "$REPO_ROOT" "$@"; }

# The <DeniceMajorMinor> element of eng/version.props: the working tree's for HEAD, otherwise the commit's.
major_minor_element() {
  if [ "$COMMIT" = HEAD ]; then
    grep -oE '<DeniceMajorMinor>[^<]+</DeniceMajorMinor>' "$SCRIPT_DIR/version.props" || true
  else
    git_repo show "$COMMIT:eng/version.props" | grep -oE '<DeniceMajorMinor>[^<]+</DeniceMajorMinor>' || true
  fi
}

# compute_height <element>: the first-parent commits on COMMIT since the commit that set <element> in eng/version.props.
# A working tree whose eng/version.props sets a minor no commit has set yet is at height 0 of that minor.
compute_height() {
  local base
  if [ "$(git_repo rev-parse --is-shallow-repository)" = true ]; then
    fail "the clone is shallow, so the height cannot be counted; check out the full history (fetch-depth: 0)"
  fi
  base="$(git_repo log -1 --first-parent --diff-merges=first-parent -s --format=%H -S"$1" "$COMMIT" -- eng/version.props)"
  if [ -n "$base" ]; then
    git_repo rev-list --first-parent --count "$base..$COMMIT"
  elif [ "$COMMIT" = HEAD ]; then
    echo 0
  else
    fail "no commit in $COMMIT's history sets $1 in eng/version.props"
  fi
}

release_suffix() {
  case "$1" in
    fast) echo "-internal" ;;
    dev) echo "-pre-release" ;;
    main) echo "" ;;
    *) return 1 ;;
  esac
}

# A promotion can start before the preceding channel has saved its number.
# Never give that commit a new number based on the destination branch's history.
destination="${DENICE_RELEASE_BRANCH:-}"
promotion=false
if suffix="$(release_suffix "${destination#refs/heads/}")" && [ "$CHANNEL" != local ]; then
  promotion=true
fi

if [ -n "$RELEASE_TAG" ]; then
  # The release's number: the tag without its channel indicator.
  if [[ ! $RELEASE_TAG =~ ^([0-9]+\.[0-9]+)\.([0-9]+)(-.+)?$ ]]; then
    fail "release tag '$RELEASE_TAG' is not MAJOR.MINOR.<number>[-channel]"
  fi
  MAJOR_MINOR="${BASH_REMATCH[1]}"
  HEIGHT="${BASH_REMATCH[2]}"
  HASH=$(git_repo rev-parse --short=7 "$COMMIT")
  WRITE_FILE=true
elif [ "$promotion" = true ] || { [ -n "$VERSION_FILE" ] && [ -e "$VERSION_FILE" ] && jq -e 'has("height")' "$VERSION_FILE" > /dev/null; }; then
  # A single complete payload must be available before any promotion can proceed.
  [ -f "$VERSION_FILE" ] || fail "no version assignment for $COMMIT on $destination yet"
  assigned="$(jq -ers --argjson promotion "$promotion" --argjson limit "$LOCAL_OFFSET" '
    select(length == 1) | .[0] |
    select(.major_minor | test("^[0-9]+\\.[0-9]+\\z")) |
    select(.height | type == "number" and . >= 0 and floor == . and ($promotion == false or . < $limit)) |
    select(.hash | test("^[0-9a-f]{7,}\\z")) |
    select($promotion == false or (.hash | length <= 40)) |
    [.major_minor, .height, .hash] | @tsv' "$VERSION_FILE")" || fail "invalid version assignment for $COMMIT in $VERSION_FILE"
  read -r MAJOR_MINOR HEIGHT HASH <<< "$assigned"
else
  if [ -n "$VERSION_FILE" ] && [ -e "$VERSION_FILE" ]; then
    echo "compute-build-id: $VERSION_FILE holds no height (the earlier clock scheme), so the commit's height is computed" >&2
  fi
  ELEMENT="$(major_minor_element)"
  [ -n "$ELEMENT" ] || fail "could not read <DeniceMajorMinor> from eng/version.props"
  MAJOR_MINOR="${ELEMENT#<DeniceMajorMinor>}"
  MAJOR_MINOR="${MAJOR_MINOR%</DeniceMajorMinor>}"
  [[ $MAJOR_MINOR =~ ^[0-9]+\.[0-9]+$ ]] || fail "<DeniceMajorMinor> in eng/version.props is '$MAJOR_MINOR', not MAJOR.MINOR"
  if [ -n "${DENICE_HEIGHT:-}" ] && [ -n "${DENICE_HASH:-}" ]; then
    [[ $DENICE_HEIGHT =~ ^[0-9]+$ ]] || fail "DENICE_HEIGHT '$DENICE_HEIGHT' is not a number"
    [[ $DENICE_HASH =~ ^[0-9a-f]{7,}$ ]] || fail "DENICE_HASH '$DENICE_HASH' is not a short git hash"
    HEIGHT="$DENICE_HEIGHT"
    HASH="$DENICE_HASH"
  elif HASH=$(git_repo rev-parse --short=7 "$COMMIT" 2>/dev/null); then
    HEIGHT="$(compute_height "$ELEMENT")"
  else
    # A local build with no git may carry the placeholder; a CI build stamping a release as +local may not.
    in_ci && fail "git rev-parse failed in CI, so the build would be stamped +local"
    HASH=local
    HEIGHT=0
  fi
  if [ "$HEIGHT" -ge "$LOCAL_OFFSET" ]; then
    fail "height $HEIGHT of $MAJOR_MINOR has reached $LOCAL_OFFSET, so a local build would no longer outrank it: bump the minor version in eng/version.props"
  fi
  [ -z "$VERSION_FILE" ] || WRITE_FILE=true
fi
if [ "$WRITE_FILE" = true ]; then
  # The commit's version file: the number only, never the channel.
  jq -n --arg mm "$MAJOR_MINOR" --argjson height "$HEIGHT" --arg hash "$HASH" \
    '{major_minor: $mm, height: $height, hash: $hash}' > "$VERSION_FILE"
fi

# The prerelease suffix is applied HERE and nowhere else (the MSBuild mirror applies only `local`). `dev` =>
# `-pre-release`; a pull-request channel `pr-<number>` stamps `-pr-<number>` so a PR build is labelled by its PR, not as
# a pre-release (decision pr-build-version-channel); `fast` => `-internal` (internal builds, released only to the internal
# update channel; Tim, 2026-11-29); `working` => `-working` (artifacts only, never released); anything else (main) => no
# suffix.
PATCH="$HEIGHT"
METADATA="$HASH"
# The destination's release tag (the checkout holds every tag: fetch-depth 0), checked before packaging, also on a
# pull request or merge queue aimed at the destination, whose own tag has another suffix. Never renumber a commit: a tag
# on another commit refuses the build. The tag on this very commit is the retry of its own publication; the release job
# resumes it only from the files its signed record lists (eng/work/release.py resume).
if [ "$promotion" = true ]; then
  candidate="$MAJOR_MINOR.$HEIGHT$suffix"
  existing="$(git_repo tag --list "$candidate")" || fail "cannot check release tag $candidate"
  if [ -n "$existing" ]; then
    tagged="$(git_repo rev-parse --verify "refs/tags/$candidate^{commit}")" || fail "cannot read release tag $candidate"
    [ "$tagged" = "$(git_repo rev-parse --verify "$COMMIT^{commit}")" ] \
      || fail "release tag $candidate is already in use by $tagged. Promote a new version."
    echo "compute-build-id: release tag $candidate is already on $COMMIT: a retry of its own publication" >&2
  fi
fi
case "$CHANNEL" in
  dev|fast|main) PRE="$(release_suffix "$CHANNEL")" ;;
  working) PRE="-working" ;;
  merge-queue) PRE="-merge-queue" ;;   # a merge-queue group build: never released
  local)                               # a local build (eng/devsetup.sh run): kept beside its own app and never updated
    PRE="-local"
    PATCH=$(( HEIGHT + LOCAL_OFFSET ))
    if [ "$COMMIT" = HEAD ] && [ "$HASH" != local ] \
       && [ -n "$(git_repo --no-optional-locks status --porcelain --untracked-files=no)" ]; then
      METADATA="$HASH.dirty"
    fi
    ;;
  pr-*)
    # A pull request build is identified by its pull request, and in CI by the run and attempt that built it, so a
    # retry is told apart; it never takes a release number (#319). The tested commit is the hash.
    # pr-0 is a probe build, not a pull request: its version stays the same across simultaneous launches, as its proof
    # keys need (.github/actions/ci-version-file, probe).
    [[ $CHANNEL =~ ^pr-(0|[1-9][0-9]*)$ ]] || fail "the pull request channel '$CHANNEL' is not pr-<number>"
    PRE="-$CHANNEL"
    # GitHub tests the pull request head merged into its base: TESTED_COMMIT, the merge it checked out. The number and the
    # hash stay the head's; when the tested merge differs, its hash follows as tested-<hash>, so the same head tested on
    # another base is told apart.
    if [ "$CHANNEL" != pr-0 ] && { [ -n "${GITHUB_RUN_ID:-}${GITHUB_RUN_ATTEMPT:-}${TESTED_COMMIT:-}" ] || in_ci; }; then
      [[ ${GITHUB_RUN_ID:-} =~ ^[1-9][0-9]*$ && ${GITHUB_RUN_ATTEMPT:-} =~ ^[1-9][0-9]*$ ]] \
        || fail "a pull request build in CI needs its run and attempt (GITHUB_RUN_ID, GITHUB_RUN_ATTEMPT)"
      [[ ${TESTED_COMMIT:-} =~ ^[0-9a-f]{40}$ ]] || fail "a pull request build in CI needs the full commit it tested (TESTED_COMMIT)"
      PRE="-$CHANNEL.$GITHUB_RUN_ID.$GITHUB_RUN_ATTEMPT"
      if [ "${TESTED_COMMIT:0:7}" != "${HASH:0:7}" ]; then METADATA="$HASH.tested-${TESTED_COMMIT:0:7}"; fi
    fi
    ;;
  *)    PRE="" ;;
esac
# `tag` is the release tag / MSBuild Version (no +hash); `version` is the full SemVer / InformationalVersion (with
# +hash). No downstream job re-reads eng/version.props or re-joins the string (compute-version-once).
TAG="${MAJOR_MINOR}.${PATCH}${PRE}"
VERSION="${TAG}+${METADATA}"

OUTPUT="$(printf 'height=%s\npatch=%s\nhash=%s\nchannel=%s\ntag=%s\nversion=%s\ntested=%s' \
  "$HEIGHT" "$PATCH" "$HASH" "$CHANNEL" "$TAG" "$VERSION" "${TESTED_COMMIT:-}")"
echo "$OUTPUT"
[ -z "${GITHUB_OUTPUT:-}" ] || echo "$OUTPUT" >> "$GITHUB_OUTPUT"
