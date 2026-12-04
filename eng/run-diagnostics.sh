#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# The one diagnostics test step (Tim: "we need a final test that will run the given "diagnostics test script" for that
# build and output the result"): launches Denice through its REAL loader from an install layout, recording, with this
# build's diagnostics script, and checks the run.
#
# Usage: eng/run-diagnostics.sh <install-layout> <rid> <out-dir>
#   <install-layout>  a layout built by eng/build-install-layout.sh (the loader, versions/<version>/...)
#   <rid>             osx-arm64 | osx-x64 | win-x64 | win-arm64 | linux-x64 | linux-arm64
#   <out-dir>         receives diagnostics-<os>.mp4, diagnostics-<os>.txt (the run's result) and diagnostics-<os>.log
#
# This build's script: diagnostics/this-build names ONE script in diagnostics/ (Tim: "only one can run with a build
# that's what we are "proving" for that build. BUT it would be the same "test" or action in teh build to run it it just
# get's a different istruciton."). Run as `denice gui --record <mp4> --diagnostics-script <script>`, so the script's end
# stops the recording and closes Denice. Passes when Denice exits 0, the MP4 is over 1 KB, the start's timeline has
# first-frame, ready and show-finished, the run Passed and every step Passed. The .txt is written whether it passes or not.
# Environment: DENICE_DIAGNOSTICS_TIMEOUT (seconds, default 180).
set -euo pipefail

[ $# -eq 3 ] || { echo "usage: $0 <install-layout> <rid> <out-dir>" >&2; exit 2; }
LAYOUT="$(cd "$1" && pwd)"
RID="$2"
mkdir -p "$3"
OUT="$(cd "$3" && pwd)"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TIMEOUT="${DENICE_DIAGNOSTICS_TIMEOUT:-180}"

case "$RID" in
  osx-*) OS=macos; LOADER="$LAYOUT/Denice.app/Contents/MacOS/denice" ;;
  win-*) OS=windows; LOADER="$LAYOUT/denice.exe" ;;
  linux-*) OS=linux; LOADER="$LAYOUT/denice" ;;
  *) echo "run-diagnostics: unknown rid '$RID'" >&2; exit 2 ;;
esac
[ -x "$LOADER" ] || { echo "run-diagnostics: no loader at $LOADER" >&2; exit 2; }

NAME="$(tr -d '[:space:]' < "$REPO_ROOT/diagnostics/this-build")"
SCRIPT="$REPO_ROOT/diagnostics/$NAME"
[ -n "$NAME" ] && [ -f "$SCRIPT" ] || { echo "run-diagnostics: diagnostics/this-build names no script in diagnostics/ ('$NAME')" >&2; exit 2; }
VIDEO="$OUT/diagnostics-$OS.mp4"
RESULT="$OUT/diagnostics-$OS.txt"
LOG="$OUT/diagnostics-$OS.log"
rm -f "$VIDEO" "$RESULT" "$LOG"

# A throwaway user: Denice's settings and versions never touch the runner's own. On macOS the loader finds versions in
# ~/Library/Application Support/Denice/versions (pkg-494745156d56 macos-versions); elsewhere beside itself.
HOME_DIR="$(mktemp -d)"
trap 'rm -rf "$HOME_DIR"' EXIT
if [ "$OS" = macos ]; then
  mkdir -p "$HOME_DIR/Library/Application Support/Denice/versions"
  cp -R "$LAYOUT/versions/." "$HOME_DIR/Library/Application Support/Denice/versions/"
fi

# Git Bash on Windows: the loader takes Windows paths.
native() { if command -v cygpath > /dev/null; then cygpath -w "$1"; else printf '%s' "$1"; fi; }

started="$(date +%s)"
HOME="$HOME_DIR" LOCALAPPDATA="$(native "$HOME_DIR")" \
  "$LOADER" gui --record "$(native "$VIDEO")" --diagnostics-script "$(native "$SCRIPT")" > "$LOG" 2>&1 &
pid=$!
while kill -0 "$pid" 2> /dev/null; do
  if [ $(( $(date +%s) - started )) -ge "$TIMEOUT" ]; then
    echo "run-diagnostics: Denice did not end within $TIMEOUT seconds; stopping it" >> "$LOG"
    kill "$pid" 2> /dev/null || :
    break
  fi
  sleep 1
done
if wait "$pid"; then exit_code=0; else exit_code=$?; fi

problems=()
[ "$exit_code" -eq 0 ] || problems+=("Denice exited $exit_code")
size=0
[ -f "$VIDEO" ] && size="$(wc -c < "$VIDEO" | tr -d ' ')"
[ "$size" -gt 1024 ] || problems+=("the recording is $size bytes, not over 1 KB")
for event in first-frame ready show-finished; do
  grep -q "^startup event=$event ms=" "$LOG" || problems+=("the start has no $event")
done
grep -q '^diagnostics run state=Passed ' "$LOG" || problems+=("the run did not pass")
steps="$(grep -c '^diagnostics step ' "$LOG" || :)"
[ "${steps:-0}" -gt 0 ] || problems+=("the run lists no steps")
if grep '^diagnostics step ' "$LOG" | grep -qv ' state=Passed '; then problems+=("a step did not pass"); fi

{
  echo "Denice diagnostics on $OS ($RID)"
  echo "script: diagnostics/$NAME"
  echo "commit: $(git -C "$REPO_ROOT" rev-parse HEAD 2> /dev/null || echo unknown)"
  echo "exit: $exit_code"
  echo "recording: diagnostics-$OS.mp4, $size bytes"
  grep -E '^(startup event=|diagnostics (run|step) )' "$LOG" || :
  grep -E '^DENICE (diagnostics|recording|audio|could)' "$LOG" || :
  if [ ${#problems[@]} -eq 0 ]; then
    echo "RESULT: PASS"
  else
    printf 'problem: %s\n' "${problems[@]}"
    echo "RESULT: FAIL"
  fi
} > "$RESULT"
cat "$RESULT"
[ ${#problems[@]} -eq 0 ]
