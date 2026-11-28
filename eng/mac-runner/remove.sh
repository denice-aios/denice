#!/bin/bash
# Undoes eng/mac-runner/start.sh completely: stops it, unregisters the runner from GitHub, clears the approved-commit
# variable, and deletes only the runner's own folder. Safe to run more than once.
# Deletes nothing unless the folder is exactly "$HOME/actions-runner-denice" (no symlink, its canonical path equal to
# the canonical HOME plus that name) and holds start.sh's ownership marker naming that same canonical path. Stops a
# process only when it is start.sh or the runner listener running from that folder.
set -uo pipefail
REPO=denice-aios/denice
NAME=denice-dev-mac-intel
MARKER_TEXT="denice self-hosted osx-x64 runner (eng/mac-runner/start.sh)"
fail() { echo "remove.sh: $*" >&2; exit 1; }
case "${HOME:-}" in /*) ;; *) fail "HOME must be an absolute path" ;; esac
HOME_REAL=$(cd "$HOME" 2>/dev/null && pwd -P) || fail "HOME is not a folder"
DIR="$HOME/actions-runner-denice"
EXPECTED="$HOME_REAL/actions-runner-denice"
owned=no
if [ -L "$DIR" ]; then
  fail "$DIR is a symbolic link; leaving it and its target alone"
elif [ -d "$DIR" ]; then
  real=$(cd "$DIR" && pwd -P)
  [ "$real" = "$EXPECTED" ] || fail "$DIR resolves to $real, not $EXPECTED; leaving it alone"
  m="$DIR/.denice-runner-owned"
  [ -f "$m" ] && [ ! -L "$m" ] || fail "$DIR has no ownership marker; not this runner's folder, leaving it alone"
  [ "$(sed -n 1p "$m")" = "$MARKER_TEXT" ] && [ "$(sed -n 2p "$m")" = "$EXPECTED" ] || fail "$m does not name $EXPECTED; leaving it alone"
  owned=yes
elif [ -e "$DIR" ]; then
  fail "$DIR is not a folder; leaving it alone"
fi
# The working folder of a process, canonical; empty when it cannot be read.
cwd_of() { lsof -a -p "$1" -d cwd -Fn 2>/dev/null | sed -n 's/^n//p' | head -1; }
if [ "$owned" = yes ]; then
  for pid in $(pgrep -f 'eng/mac-runner/start\.sh|bin/Runner\.Listener' 2>/dev/null); do
    [ "$pid" = $$ ] && continue
    cmd=$(ps -o command= -p "$pid" 2>/dev/null) || continue
    case "$cmd" in
      *eng/mac-runner/start.sh*) [ "$(cwd_of "$pid")" = "$EXPECTED" ] || continue ;;
      "$DIR/bin/Runner.Listener"*|"$EXPECTED/bin/Runner.Listener"*) ;;
      *) continue ;;
    esac
    pkill -P "$pid" 2>/dev/null; kill "$pid" 2>/dev/null && echo "remove.sh: stopped $pid ($cmd)"
  done
  if [ -f "$DIR/.runner" ] && [ -x "$DIR/config.sh" ]; then
    ( cd "$DIR" && ./config.sh remove --token "$(gh api -X POST "repos/$REPO/actions/runners/remove-token" --jq .token)" )
  fi
fi
for id in $(gh api "repos/$REPO/actions/runners" --jq ".runners[] | select(.name == \"$NAME\") | .id"); do
  gh api -X DELETE "repos/$REPO/actions/runners/$id"
done
gh variable delete DENICE_MAC_INTEL_HEAD --repo "$REPO" 2>/dev/null
[ "$owned" = yes ] && rm -rf -- "$EXPECTED"
left=$(gh api "repos/$REPO/actions/runners" --jq "[.runners[] | select(.name == \"$NAME\")] | length")
if [ "$left" = 0 ] && [ ! -e "$DIR" ]; then echo "remove.sh: runner unregistered, $DIR removed (or absent), DENICE_MAC_INTEL_HEAD cleared"; else fail "incomplete (runners left: $left)"; fi
