#!/usr/bin/env bash
# THROWAWAY (branch mp-proof, never merged): what Denice's window title and the macOS menu-bar app name read in
# multi-process mode (MainBundlePath = Denice Helper.app). Starts one real diagnostics run (eng/run-diagnostics.sh, the
# real loader) and, once Denice's window is on screen, reads the names four ways and takes a screenshot.
# Usage: eng/mp-proof/mac-names.sh <layout> <out-dir>
set -uo pipefail
LAYOUT=$1 OUT=$2
mkdir -p "$OUT"
REPORT="$OUT/names.txt"
swiftc -O -o "$OUT/mac-names" eng/mp-proof/mac-names.swift
bash eng/run-diagnostics.sh "$LAYOUT" osx-arm64 "$OUT/run" > "$OUT/run.out" 2>&1 &
RUN=$!
pids="" found=""
for _ in $(seq 1 120); do
  pids=$(ps -axo pid=,command= | grep "Application Support/Denice/versions/" | grep -v -e grep -e '--type=' | awk '{print $1}' | paste -sd' ' -)
  if [ -n "$pids" ] && "$OUT/mac-names" $pids | grep -q 'window owner'; then found=yes; break; fi
  sleep 0.5
done
sleep 3
{
  echo "Denice main processes: ${pids:-none} (window found: ${found:-no})"
  for p in $pids; do echo "pid $p command: $(ps -o command= -p "$p")"; done
  echo "--- AppKit and the window server"
  "$OUT/mac-names" $pids
  echo "--- Launch Services (lsappinfo)"
  lsappinfo front
  for p in $pids; do lsappinfo info -only name -app "pid=$p"; lsappinfo info -only bundlepath -app "pid=$p"; done
  echo "--- System Events (accessibility)"
  for p in $pids; do
    osascript -e "tell application \"System Events\" to set p to first process whose unix id is $p" \
      -e 'tell application "System Events" to return "process name: " & (name of p) & " | window titles: " & ((name of every window of p) as text) & " | menu bar: " & ((name of every menu bar item of menu bar 1 of p) as text)' 2>&1
  done
} > "$REPORT" 2>&1
screencapture -x "$OUT/screen.png" 2>> "$REPORT"
cat "$REPORT"
wait "$RUN"
echo "diagnostics run exit: $?" | tee -a "$REPORT"
