#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Prints the start's timeline that the screen fixture logged on a GPU job, as one Markdown line for the job summary:
# milliseconds from main (zero, where the desktop starts booting) to the first presented frame and to the screen's ready,
# plus a fallback or failure when the start had one. Each timeline line is `startup event=<name> ms=<elapsed>`
# (src/Denice.Engine/StartupTimeline.cs); the first of each event in the given logs is used.
# Usage: eng/startup-times.sh <target> <log>...
set -euo pipefail
target=${1:?usage: eng/startup-times.sh <target> <log>...}
shift
for log in "$@"; do
  if [[ ! -f $log ]]; then
    echo "Startup on $target: not measured ($log is missing)."
    exit 0
  fi
done
awk -v target="$target" '
  match($0, /startup event=[a-z-]+ ms=[0-9]+/) {
    split(substr($0, RSTART, RLENGTH), parts, /[ =]/)
    if (!(parts[3] in ms)) { ms[parts[3]] = parts[5]; order[++count] = parts[3] }
  }
  END {
    if (count == 0) { print "Startup on " target ": not measured (no startup lines in the screen fixture log)."; exit }
    line = "Startup on " target " (ms from main):"
    for (i = 1; i <= count; i++) line = line (i > 1 ? " →" : "") " " order[i] " " ms[order[i]]
    print line "."
  }' "$@"
