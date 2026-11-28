#!/bin/bash
# Undoes eng/mac-runner/start.sh completely: stops it, unregisters the runner from GitHub, clears the approved-commit
# variable, and deletes only the runner's own folder. Safe to run more than once.
set -uo pipefail
REPO=denice-aios/denice
DIR="${DENICE_RUNNER_DIR:-$HOME/actions-runner-denice}"
case "$DIR" in "$HOME"/actions-runner-denice*) ;; *) echo "remove.sh: refusing to delete '$DIR'" >&2; exit 1 ;; esac
if [ -f "$DIR/start.pid" ]; then
  pid=$(cat "$DIR/start.pid"); pkill -P "$pid" 2>/dev/null; kill "$pid" 2>/dev/null
fi
pkill -f "$DIR/bin/Runner.Listener" 2>/dev/null
if [ -f "$DIR/.runner" ]; then
  ( cd "$DIR" && ./config.sh remove --token "$(gh api -X POST "repos/$REPO/actions/runners/remove-token" --jq .token)" )
fi
for id in $(gh api "repos/$REPO/actions/runners" --jq '.runners[] | select(.name == "denice-dev-mac-intel") | .id'); do
  gh api -X DELETE "repos/$REPO/actions/runners/$id"
done
gh variable delete DENICE_MAC_INTEL_HEAD --repo "$REPO" 2>/dev/null
rm -rf "$DIR"
left=$(gh api "repos/$REPO/actions/runners" --jq '[.runners[] | select(.name == "denice-dev-mac-intel")] | length')
if [ "$left" = 0 ] && [ ! -e "$DIR" ]; then echo "remove.sh: runner unregistered, $DIR removed, DENICE_MAC_INTEL_HEAD cleared"; else echo "remove.sh: incomplete (runners left: $left)" >&2; exit 1; fi
