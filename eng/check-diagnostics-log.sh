#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# The rules a diagnostics run's log (eng/run-diagnostics.sh's diagnostics-<os>.log) must meet, one problem per line on
# standard output; exit 1 when there is any. Tested by eng/test-check-diagnostics-log.sh.
#
# Usage: eng/check-diagnostics-log.sh <log> [--part-crash <part> [--after-up <command>]]
#
# Every run: the run lists its steps (diagnostics step lines) and every step Passed, and Denice ended its services at
# shutdown: exactly one "shutdown disposed=<n> kept=<k> failed=<f> duration-ms=<ms>" line (Program.Main's ServiceLookup.Run, after
# CEF shutdown), with no service kept undisposed and no Dispose that failed, in at most 1000 ms, well inside the 10 s teardown watchdog of our CEF build
# (#283).
#
# --part-crash <part>: the script forces a crash of <part> once (the step whose command is <part>.crash), as
# diagnostics/graphics-crash.yaml does with webengine.graphics (Tim's script: force the crash once, wait while the part
# is down, then go on). The run must show, on the run's clock (the ms= of each line, the start-ms= of steps):
#   - exactly one forced crash of <part>;
#   - <part> never down before that crash, and after it exactly one down and then one up (status part=<part> lines);
#   - the orb degraded exactly once, after that down and before that up (orb state=degraded);
#   - the orb back to normal exactly once, after that up and before the run's end step starts (orb state=normal).
# --after-up <command>: also the step whose command is <command> (as the log writes it, such as
#   "diagnostics.show card: cpu") runs exactly once, and starts after that up.
set -euo pipefail

usage() { echo "usage: $0 <log> [--part-crash <part> [--after-up <command>]]" >&2; exit 2; }
[ $# -ge 1 ] || usage
LOG="$1"; shift
PART=""
AFTER_UP=""
while [ $# -gt 0 ]; do
  [ $# -ge 2 ] && [ -n "$2" ] || usage
  case "$1" in
    --part-crash) PART="$2" ;;
    --after-up) AFTER_UP="$2" ;;
    *) usage ;;
  esac
  shift 2
done
[ -z "$AFTER_UP" ] || [ -n "$PART" ] || usage
[ -f "$LOG" ] || { echo "check-diagnostics-log: no log at $LOG" >&2; exit 2; }

problems="$(awk -v part="$PART" -v after_up="$AFTER_UP" '
  # The value of a name=value field; ms is the last field (a status reason is quoted text that may hold spaces).
  function field(name,    i) {
    if (name == "ms") { return substr($NF, 4) }
    for (i = 1; i <= NF; i++) { if (index($i, name "=") == 1) { return substr($i, length(name) + 2) } }
    return ""
  }
  { sub(/\r$/, "") }
  /^diagnostics step / {
    steps++
    if ($0 !~ / state=Passed /) { failed++ }
    if (part != "" && index($0, "command=\"" part ".crash\"") > 0 && crashes++ == 0) { crash_ms = field("start-ms") + 0 }
    if (after_up != "" && index($0, "command=\"" after_up "\"") > 0 && after_runs++ == 0) { after_ms = field("start-ms") + 0 }
    if (index($0, "command=\"end\"") > 0) { end_ms = field("start-ms") + 0; ended = 1 }
    next
  }
  /^shutdown disposed=/ { shutdowns++; disposal_failed = field("failed") + 0; disposal_kept = field("kept") + 0; disposal_ms = field("duration-ms") + 0; next }
  part != "" && index($0, "status part=" part " ") == 1 { statuses++; state[statuses] = field("state"); at[statuses] = field("ms") + 0 }
  part != "" && /^orb state=/ { orbs++; orb[orbs] = field("state"); orb_at[orbs] = field("ms") + 0 }
  END {
    if (steps == 0) { print "the run lists no steps" }
    if (failed > 0) { print failed " step(s) did not pass" }
    if (shutdowns != 1) { print "the run ended its services " shutdowns + 0 " time(s) at shutdown, not exactly once" }
    else {
      if (disposal_kept > 0) { print disposal_kept " service(s) kept undisposed at shutdown" }
      if (disposal_failed > 0) { print disposal_failed " service(s) failed to dispose at shutdown" }
      if (disposal_ms > 1000) { print "disposing the services at shutdown took " disposal_ms " ms, over 1000 ms" }
    }
    if (part == "") { exit }
    if (crashes != 1) { print "the run forced " crashes + 0 " crash(es) of " part ", not exactly one"; if (crashes == 0) { exit } }
    if (!ended) { print "the run has no end step" }
    after = ""; downs_before = 0
    for (i = 1; i <= statuses; i++) {
      if (at[i] < crash_ms) { if (state[i] == "down") { downs_before++ }; continue }
      after = after (after == "" ? "" : ", ") state[i]
      if (state[i] == "down" && down_ms == "") { down_ms = at[i] } else if (state[i] == "up" && down_ms != "" && up_ms == "") { up_ms = at[i] }
    }
    if (downs_before > 0) { print part " went down " downs_before " time(s) before the forced crash" }
    if (after != "down, up") { print "after the forced crash " part " reported " (after == "" ? "nothing" : after) ", not down then up"; exit }
    for (i = 1; i <= orbs; i++) {
      if (orb[i] == "degraded") { degraded++; degraded_ms = orb_at[i] }
      if (orb[i] == "normal") { normal++; normal_ms = orb_at[i] }
    }
    if (degraded != 1) { print "the orb went degraded " degraded + 0 " time(s), not exactly once" }
    else if (!(degraded_ms >= down_ms && degraded_ms < up_ms)) { print "the orb went degraded at " degraded_ms " ms, not between " part "'"'"'s down (" down_ms " ms) and up (" up_ms " ms)" }
    if (after_up != "" && after_runs != 1) { print "the step " after_up " ran " after_runs + 0 " time(s), not exactly once" }
    else if (after_up != "" && !(after_ms > up_ms)) { print "the step " after_up " started at " after_ms " ms, not after " part "'"'"'s up (" up_ms " ms)" }
    if (normal != 1) { print "the orb went back to normal " normal + 0 " time(s), not exactly once" }
    else if (ended && !(normal_ms > up_ms && normal_ms < end_ms)) { print "the orb went back to normal at " normal_ms " ms, not between " part "'"'"'s up (" up_ms " ms) and the end step (" end_ms " ms)" }
  }
' "$LOG")"

[ -z "$problems" ] || { printf '%s\n' "$problems"; exit 1; }
