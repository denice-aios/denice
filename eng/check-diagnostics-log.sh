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
# --part-crash <part>: the script waits for <part> to be ready (a step <part>.wait timeout: <seconds> before the crash),
# forces a crash of <part> once (the step whose command is <part>.crash) and waits for its recovery (the step
# <part>.wait timeout: <seconds> after the crash), as diagnostics/graphics-crash.yaml does with webengine.graphics (Tim's
# script: force the crash once, wait for the part's recovery, then go on; #333: only once the part is ready, so the crash
# always lands on a part that was up). A wait before the crash step is the readiness wait and one after it the recovery
# wait, by the steps' order; a result line belongs to the readiness when it is ready before the crash and to the recovery
# otherwise. The run must show, on the run's clock (the ms= of each line, the start-ms= and end-ms= of steps):
#   - exactly one forced crash of <part>;
#   - the readiness, before that crash: exactly one wait for <part>'s readiness, ending at or before the crash; <part> up
#     (a status part=<part> line) before the crash and at or before that wait's end; exactly one readiness result,
#     "<part> recovered revision=<r> failed=none ready=<ms>" (the wait's evidence when no crash came before it), with no
#     loss and a valid ready time at or after that first up and at or before that wait's end. A status line without a
#     valid time (ms=<digits>) is a problem and never counts as that up;
#   - <part> never down before that crash, and after it exactly one down and then one up (status part=<part> lines);
#   - exactly one wait for <part>'s recovery, starting at or after the crash and ending at or after that up;
#   - exactly one recovery result, "<part> recovered revision=<r> failed=<ms> ready=<ms>" ready at or after the crash:
#     failed (the observed loss) at or after the crash and at or before that up, ready at or after that up and at or
#     before the wait's end;
#   - a page check answered (page check state=answered) at or after that up and at or before the wait's end: the
#     recovered page's input check. Every new page has its own check, so the start's check, before the crash, is not it;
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
    if (part != "" && index($0, "command=\"" part ".wait ") > 0) {
      # Before the crash step, the readiness wait; after it, the recovery wait (the steps are listed in their order).
      if (crashes == 0) { if (ready_waits++ == 0) { ready_wait_end = field("end-ms") + 0 } }
      else if (waits++ == 0) { wait_start = field("start-ms") + 0; wait_end = field("end-ms") + 0 }
    }
    if (after_up != "" && index($0, "command=\"" after_up "\"") > 0 && after_runs++ == 0) { after_ms = field("start-ms") + 0 }
    if (index($0, "command=\"end\"") > 0) { end_ms = field("start-ms") + 0; ended = 1 }
    next
  }
  /^shutdown disposed=/ { shutdowns++; disposal_failed = field("failed") + 0; disposal_kept = field("kept") + 0; disposal_ms = field("duration-ms") + 0; next }
  # A status line counts only with a valid time (ms=<digits> last); one without cannot be an up before the crash.
  part != "" && index($0, "status part=" part " ") == 1 {
    if ($NF !~ /^ms=[0-9]+$/) { untimed++; next }
    statuses++; state[statuses] = field("state"); at[statuses] = field("ms") + 0
  }
  part != "" && /^orb state=/ { orbs++; orb[orbs] = field("state"); orb_at[orbs] = field("ms") + 0 }
  part != "" && index($0, part " recovered ") == 1 { results++; result_failed[results] = field("failed"); result_ready[results] = field("ready") }
  part != "" && /^page check state=answered / { answers++; answered_at[answers] = field("ms") + 0 }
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
    # The readiness before the crash: its one wait, the part up by its end, and its one result with no loss.
    first_up = ""
    for (i = 1; i <= statuses; i++) { if (at[i] < crash_ms && state[i] == "up" && first_up == "") { first_up = at[i] } }
    readies = 0; recoveries = 0
    # A result is the readiness when its valid ready time is before the crash; one with no valid ready time is the
    # readiness when it names no loss, else the recovery, and either way it fails below.
    for (i = 1; i <= results; i++) {
      timed = (result_ready[i] ~ /^[0-9]+$/)
      if (timed ? result_ready[i] + 0 < crash_ms : result_failed[i] == "none") { if (readies++ == 0) { readiness_failed = result_failed[i]; readiness_ready = result_ready[i] } }
      else if (recoveries++ == 0) { failed_at = result_failed[i]; ready_at = result_ready[i] }
    }
    if (untimed > 0) { print part " reported " untimed " status line(s) with no valid time (ms=)" }
    if (ready_waits != 1) { print "the run waited for " part "'"'"'s readiness " ready_waits + 0 " time(s) before the forced crash, not exactly once" }
    else if (ready_wait_end > crash_ms) { print "the wait for " part "'"'"'s readiness ended at " ready_wait_end " ms, after the forced crash (" crash_ms " ms)" }
    if (first_up == "") { print part " reported no up before the forced crash (" crash_ms " ms)" }
    else if (ready_waits == 1 && first_up > ready_wait_end) { print part "'"'"'s first up (" first_up " ms) came after the wait for its readiness ended (" ready_wait_end " ms)" }
    if (readies != 1) { print part " was ready " readies + 0 " time(s) before the forced crash, not exactly once" }
    else {
      if (readiness_failed != "none") { print part "'"'"'s readiness before the forced crash names a loss at failed=" readiness_failed ", not none" }
      if (readiness_ready !~ /^[0-9]+$/) { print part "'"'"'s readiness before the forced crash has no valid ready time (ready=" readiness_ready ")" }
      else {
        if (first_up != "" && readiness_ready + 0 < first_up) { print part " was ready at " readiness_ready " ms, before its first up (" first_up " ms)" }
        if (ready_waits == 1 && readiness_ready + 0 > ready_wait_end) { print part " was ready at " readiness_ready " ms, after the wait for its readiness ended (" ready_wait_end " ms)" }
      }
    }
    after = ""; downs_before = 0
    for (i = 1; i <= statuses; i++) {
      if (at[i] < crash_ms) { if (state[i] == "down") { downs_before++ }; continue }
      after = after (after == "" ? "" : ", ") state[i]
      if (state[i] == "down" && down_ms == "") { down_ms = at[i] } else if (state[i] == "up" && down_ms != "" && up_ms == "") { up_ms = at[i] }
    }
    if (downs_before > 0) { print part " went down " downs_before " time(s) before the forced crash" }
    if (after != "down, up") { print "after the forced crash " part " reported " (after == "" ? "nothing" : after) ", not down then up"; exit }
    if (waits != 1) { print "the run waited for " part "'"'"'s recovery " waits + 0 " time(s), not exactly once" }
    else {
      if (wait_start < crash_ms) { print "the wait for " part "'"'"'s recovery started at " wait_start " ms, before the forced crash (" crash_ms " ms)" }
      if (wait_end < up_ms) { print "the wait for " part "'"'"'s recovery ended at " wait_end " ms, before " part "'"'"'s up (" up_ms " ms)" }
      checked = 0
      for (i = 1; i <= answers; i++) { if (answered_at[i] >= up_ms && answered_at[i] <= wait_end) { checked = 1 } }
      if (!checked) { print "no page check answered between " part "'"'"'s up (" up_ms " ms) and the end of its wait (" wait_end " ms)" }
    }
    if (recoveries != 1) { print part " recovered " recoveries + 0 " time(s), not exactly once" }
    else {
      if (failed_at !~ /^[0-9]+$/ || failed_at + 0 < crash_ms || failed_at + 0 > up_ms) { print part " recovered from a loss at failed=" failed_at ", not between the forced crash (" crash_ms " ms) and " part "'"'"'s up (" up_ms " ms)" }
      if (ready_at !~ /^[0-9]+$/) { print part " recovered with no valid ready time (ready=" ready_at ")" }
      else if (ready_at + 0 < up_ms || (waits == 1 && ready_at + 0 > wait_end)) { print part " recovered ready at " ready_at " ms, not between " part "'"'"'s up (" up_ms " ms) and the end of its wait (" wait_end " ms)" }
    }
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
