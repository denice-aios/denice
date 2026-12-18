#!/usr/bin/env bash
# Before a release is published: would `denice update` give it to its own channel's users? (Tim, 2026-12-02, on "before
# publishing, confirm that update would actually give the release to its own channel's users. If not, stop and name both
# versions": "Right.")
# Adds the release about to be published (its denice-v<version>-<rid>.zip files in <dist-dir>) to the list of published
# releases and runs eng/release-check/release-check.cs, which asks the updater's own ReleaseCandidate.Highest, for every
# platform and every channel the release's users are on, which release it picks. Fails naming both versions when another
# release beats this one.
#
# Usage: eng/release-check/check.sh <published.json> <tag> <asset-version> <dist-dir>
#   <published.json>  the published releases (eng/list-releases.sh)
#   <tag>             the release's tag, e.g. 0.1.200-pre-release
#   <asset-version>   the version its files carry, e.g. 0.1.200-pre-release+abc1234
#   <dist-dir>        the folder holding its denice-v<asset-version>-<rid>.zip files
# Requires: jq, the pinned .NET SDK (global.json).
set -euo pipefail

[ "$#" -eq 4 ] || { echo "usage: check.sh <published.json> <tag> <asset-version> <dist-dir>" >&2; exit 2; }
PUBLISHED="$1"; TAG="$2"; VERSION="$3"; DIST="$4"
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

rids=()
assets='[]'
for zip in "$DIST/denice-v$VERSION"-*.zip; do
  [ -f "$zip" ] || continue
  name="$(basename "$zip")"
  rid="${name#"denice-v$VERSION-"}"; rid="${rid%.zip}"
  rids+=("$rid")
  assets="$(jq --arg name "$name" --argjson size "$(wc -c < "$zip" | tr -d ' ')" \
    --arg url "https://github.com/denice-aios/denice/releases/download/$TAG/$name" \
    '. + [{name: $name, size: $size, browser_download_url: $url}]' <<< "$assets")"
done
[ "${#rids[@]}" -gt 0 ] || { echo "release-check: FAIL: no denice-v$VERSION-<rid>.zip in $DIST" >&2; exit 1; }

# Published as GitHub publishes it: a pre-release unless it is a main (stable) release, whose tag has no channel.
case "$TAG" in *-*) prerelease=true ;; *) prerelease=false ;; esac
jq --arg tag "$TAG" --argjson prerelease "$prerelease" --argjson assets "$assets" \
  '. + [{tag_name: $tag, draft: false, prerelease: $prerelease, assets: $assets}]' "$PUBLISHED" > "$WORK/releases.json"

# Unsigned, so Denice.Updates' InternalsVisibleTo for the tool needs no key (eng/release-check/Directory.Build.props).
# Without the binary categories file (DeniceBuildsBeforeBinaryCategories): this build restores only Denice.Updates and
# what it references, so the located-types pass could not read the other projects' registrations, and the rules that
# read the file (DN0111 among them) would judge Denice.Updates on a partial file. Every product build checks it in full.
dotnet build "$HERE/release-check.cs" -nologo -v q -p:DeniceSigned=false -p:DenicePublicSigned=false -p:DeniceBuildsBeforeBinaryCategories=true -o "$WORK/tool"
dotnet "$WORK/tool/Denice.ReleaseCheck.dll" "$WORK/releases.json" "$TAG" "${rids[@]}"
