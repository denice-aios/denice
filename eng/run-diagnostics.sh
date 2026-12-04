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
# A run that does not end in time is stopped with everything it started: the loader runs the version (the host and .NET)
# as its child, so Denice gets its own process group (job control) and the whole group is stopped, TERM and then KILL
# after DENICE_DIAGNOSTICS_GRACE seconds; on Windows taskkill ends the loader's process tree.
# Environment: DENICE_DIAGNOSTICS_TIMEOUT (seconds, default 180), DENICE_DIAGNOSTICS_GRACE (seconds, default 10),
# GITHUB_SHA (the commit the .txt names; otherwise git names HEAD, and the step fails when it cannot).
set -euo pipefail

[ $# -eq 3 ] || { echo "usage: $0 <install-layout> <rid> <out-dir>" >&2; exit 2; }
LAYOUT="$(cd "$1" && pwd)"
RID="$2"
mkdir -p "$3"
OUT="$(cd "$3" && pwd)"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TIMEOUT="${DENICE_DIAGNOSTICS_TIMEOUT:-180}"
GRACE="${DENICE_DIAGNOSTICS_GRACE:-10}"
COMMIT="${GITHUB_SHA:-}"
[ -n "$COMMIT" ] || COMMIT="$(git -C "$REPO_ROOT" rev-parse HEAD)"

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

# Signals Denice's whole process group (its leader is the loader), noting a group that has already gone.
signal_group() {
  if kill -0 -- "-$pid" 2> /dev/null && kill "-$1" -- "-$pid" 2> /dev/null; then
    echo "run-diagnostics: sent $1 to Denice's process group $pid" >> "$LOG"
  else
    echo "run-diagnostics: Denice's process group $pid had already ended before $1" >> "$LOG"
  fi
}

# Stops Denice and every process it started: the loader, the host and .NET.
stop_denice() {
  if [ "$OS" = windows ]; then
    # Git Bash: the loader's Windows process id; taskkill /T ends the tree under it.
    if [ ! -r "/proc/$pid/winpid" ]; then
      echo "run-diagnostics: the loader had already ended before taskkill" >> "$LOG"
    elif ! taskkill //T //F //PID "$(cat "/proc/$pid/winpid")" >> "$LOG" 2>&1; then
      echo "run-diagnostics: taskkill could not end the loader's process tree" >> "$LOG"
    else
      echo "run-diagnostics: taskkill ended the loader's process tree" >> "$LOG"
    fi
    return
  fi
  signal_group TERM
  waited=0
  while [ "$waited" -lt "$GRACE" ] && kill -0 -- "-$pid" 2> /dev/null; do
    sleep 1
    waited=$(( waited + 1 ))
  done
  signal_group KILL
}

# Job control: the background job below is its own process group, whose id is the loader's pid.
set -m
started="$(date +%s)"
killed=""
HOME="$HOME_DIR" LOCALAPPDATA="$(native "$HOME_DIR")" \
  "$LOADER" gui --record "$(native "$VIDEO")" --diagnostics-script "$(native "$SCRIPT")" < /dev/null > "$LOG" 2>&1 &
pid=$!
while kill -0 "$pid" 2> /dev/null; do
  if [ $(( $(date +%s) - started )) -ge "$TIMEOUT" ]; then
    killed="Denice did not end within $TIMEOUT seconds; the run stopped Denice and every process it started"
    echo "run-diagnostics: $killed" >> "$LOG"
    stop_denice
    break
  fi
  sleep 1
done
if wait "$pid"; then exit_code=0; else exit_code=$?; fi
set +m

problems=()
[ -z "$killed" ] || problems+=("$killed")
[ "$exit_code" -eq 0 ] || problems+=("Denice exited $exit_code")
size=0
[ -f "$VIDEO" ] && size="$(wc -c < "$VIDEO" | tr -d ' ')"
[ "$size" -gt 1024 ] || problems+=("the recording is $size bytes, not over 1 KB")
for event in first-frame ready show-finished; do
  grep -q "^startup event=$event ms=" "$LOG" || problems+=("the start has no $event")
done
grep -q '^diagnostics run state=Passed ' "$LOG" || problems+=("the run did not pass")
steps="$(awk '/^diagnostics step / { n++ } END { print n + 0 }' "$LOG")"
[ "$steps" -gt 0 ] || problems+=("the run lists no steps")
failed_steps="$(awk '/^diagnostics step / && !/ state=Passed / { n++ } END { print n + 0 }' "$LOG")"
[ "$failed_steps" -eq 0 ] || problems+=("$failed_steps step(s) did not pass")

{
  echo "Denice diagnostics on $OS ($RID)"
  echo "script: diagnostics/$NAME"
  echo "commit: $COMMIT"
  echo "exit: $exit_code"
  [ -z "$killed" ] || echo "killed: $killed"
  echo "recording: diagnostics-$OS.mp4, $size bytes"
  awk '/^(startup event=|diagnostics (run|step) )/' "$LOG"
  awk '/^DENICE (diagnostics|recording|audio|could)/' "$LOG"
  # The run's frame statistics: totals, each second's browser and recorded frames, and the recording's drop trace.
  awk '/^(Renderer: |Recording drop )/' "$LOG"
  if [ ${#problems[@]} -eq 0 ]; then
    echo "RESULT: PASS"
  else
    printf 'problem: %s\n' "${problems[@]}"
    echo "RESULT: FAIL"
  fi
} > "$RESULT"
cat "$RESULT"
[ ${#problems[@]} -eq 0 ]
