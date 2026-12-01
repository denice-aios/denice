#!/bin/bash
# SPIKE driver (throwaway): runs the app twice with its own recorder.
#   run 1: embedded views, tabs, navigation, a real OS mouse click, tab swaps, then hibernate (app exits)
#   run 2: a NEW app process restores from the files on disk
# Usage: run-demo.sh <Denice.app> <click-tool> <out-dir>
set -u
APP="$1"; CLICK="$2"; OUT="$3"
HERE="$(cd "$(dirname "$0")/.." && pwd)"
EXE="$APP/Contents/MacOS/Denice.Runtime"
WORK="$OUT/work"
PROFILE="$WORK/cef-profile"
mkdir -p "$OUT"
rm -rf "$WORK" "$PROFILE" "$OUT/segment-1-run.mp4" "$OUT/segment-2-restore.mp4"
mkdir -p "$WORK/out"
cp -R "$HERE/pages" "$WORK/pages"

echo "== run 1 $(date '+%I:%M:%S %p')"
DENICE_SPIKE_DIR="$WORK" env -u DYLD_LIBRARY_PATH "$EXE" gui --record "$OUT/segment-1-run.mp4" > "$WORK/out/app-run.log" 2>&1 &
PID=$!
echo "pid $PID"
clicked=0
while kill -0 $PID 2>/dev/null; do
  if [ $clicked -eq 0 ] && [ -f "$WORK/out/click-target.txt" ]; then
    read -r X Y < "$WORK/out/click-target.txt"
    sleep 1
    "$CLICK" $PID "$X" "$Y" | tee "$WORK/out/click-driver.log"
    clicked=1
  fi
  sleep 0.3
done
wait $PID; echo "run 1 exit $?"
ps -p $PID >/dev/null && echo "run 1 process still alive" || echo "run 1 process $PID is gone"

echo "== files on disk after hibernate $(date '+%I:%M:%S %p')"
{
  echo "# Hibernate files on disk after run 1 exited (process $PID gone)"
  echo "## Manifest written by the spike host"
  ls -l "$WORK/hibernate"
  echo
  echo "## CEF's own profile of the second browser instance: $PROFILE"
  echo "total bytes: $(find "$PROFILE" -type f -exec stat -f %z {} + | awk '{s+=$1} END {print s}')"
  echo "files: $(find "$PROFILE" -type f | wc -l | tr -d ' ')"
  echo
  find "$PROFILE" -type f -exec stat -f '%z	%N' {} + | sed "s#$PROFILE/##" | sort -k2
} > "$OUT/hibernate-files.txt"
cp "$WORK/hibernate/manifest.json" "$OUT/hibernate-manifest.json"
sleep 2

echo "== run 2 (restore) $(date '+%I:%M:%S %p')"
DENICE_SPIKE_DIR="$WORK" DENICE_SPIKE_RESTORE=1 env -u DYLD_LIBRARY_PATH "$EXE" gui --record "$OUT/segment-2-restore.mp4" > "$WORK/out/app-restore.log" 2>&1 &
PID2=$!
echo "pid $PID2"
wait $PID2; echo "run 2 exit $?"
cp "$WORK/out/"*.log "$OUT/" 2>/dev/null
echo "== done $(date '+%I:%M:%S %p')"
