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
# Every run also shows the start went online once, from its owner (the startup owner lines of Denice.Desktop's StartupOwner):
#   - exactly one "startup owner online attempt=<a> boundary-frame=<b> boundary-ns=<ns> transition-ms=<t>
#     animation-turn-shown=true animation-behind-ms=<d> animation-allowed-ms=<m> animation-longest-gap-ms=<g> lead-received=<r> lead-status=Proven
#     run=<id> evidence="<step>: <proof>; ..."", naming the evidence of every step, none of it unproven, with the final
#     animation's coin turn shown finished on screen (d, m and g are reported, not judged);
#   - before it, the browser's lead proven ("startup owner lead status=Proven ... heard-from=<h> misaligned-by=0"), and the
#     boundary exactly the lead's length after the frame it was heard from: b - h = r, every frame of the lead received;
#   - a line that names the coordinator's wait for a late turn (scheduled-frame=<s> waited-for-turn=<true|false>
#     waited-through-frame=<w|none|invalid>, all three or none) has its scheduled boundary the lead's length after it was
#     heard: s - h = r. Not waiting, b = s and w is none. Waiting (#335: the THUMP on the first eligible cycle after the
#     turn), the coordinator's w is the frame just after the last cycle that found the turn lacking, every cycle of the
#     wait beginning where the one before it ended (invalid otherwise), w > s, and the release the very next frame: b = w.
#     A line naming none of the three (an older run's) keeps b - h = r;
#   - exactly one "startup event=ready" and one "startup event=thump", both at the transition's moment t;
#   - no attempt ended ("startup owner attempt=<a> state=lost|refused ...").
# A log from before the start had an owner (an older Alpha's or pull request's) has no online line, so it never passes.
#
# --part-crash <part>: the script forces a crash of <part> once (the step whose command is <part>.crash) and waits for its
# recovery (the step <part>.wait timeout: <seconds>), as diagnostics/graphics-crash.yaml does with webengine.graphics (Tim's
# script: force the crash once, wait for the part's recovery, then go on). The run must show, on the run's clock (the ms= of
# each line, the start-ms= and end-ms= of steps):
#   - exactly one forced crash of <part>;
#   - <part> never down before that crash, and after it exactly one down and then one up (status part=<part> lines);
#   - exactly one wait for <part>'s recovery, starting at or after the crash and ending at or after that up;
#   - exactly one recovery result, "<part> recovered revision=<r> failed=<ms> ready=<ms>": failed (the observed loss) at
#     or after the crash and at or before that up, ready at or after that up and at or before the wait's end;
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
    if (part != "" && index($0, "command=\"" part ".wait ") > 0 && waits++ == 0) { wait_start = field("start-ms") + 0; wait_end = field("end-ms") + 0 }
    if (after_up != "" && index($0, "command=\"" after_up "\"") > 0 && after_runs++ == 0) { after_ms = field("start-ms") + 0 }
    if (index($0, "command=\"end\"") > 0) { end_ms = field("start-ms") + 0; ended = 1 }
    next
  }
  /^startup owner lead status=Proven / { proven++; proven_heard = field("heard-from"); proven_misaligned = field("misaligned-by"); next }
  /^startup owner online / {
    if (onlines++ == 0) {
      online_boundary = field("boundary-frame"); online_received = field("lead-received"); online_status = field("lead-status")
      online_ms = field("ms") + 0; online_heard = proven_heard; online_misaligned = proven_misaligned; online_proven = proven
      online_evidence = index($0, " evidence=\"") > 0; online_unproven = index($0, ": unproven") > 0; online_mixer = index($0, "mixer output: ") > 0
      online_transition = field("transition-ms"); online_turned = field("animation-turn-shown"); online_behind = field("animation-behind-ms"); online_allowed = field("animation-allowed-ms")
      online_scheduled = field("scheduled-frame"); online_waited = field("waited-for-turn"); online_through = field("waited-through-frame")
    }
    next
  }
  /^startup owner attempt=[0-9]+ state=/ { owner_ends++; next }
  /^startup event=ready / { readies++; ready_ms = field("ms") + 0; next }
  /^startup event=thump / { thumps++; thump_ms = field("ms") + 0; next }
  /^shutdown disposed=/ { shutdowns++; disposal_failed = field("failed") + 0; disposal_kept = field("kept") + 0; disposal_ms = field("duration-ms") + 0; next }
  part != "" && index($0, "status part=" part " ") == 1 { statuses++; state[statuses] = field("state"); at[statuses] = field("ms") + 0 }
  part != "" && /^orb state=/ { orbs++; orb[orbs] = field("state"); orb_at[orbs] = field("ms") + 0 }
  part != "" && index($0, part " recovered ") == 1 { if (recoveries++ == 0) { failed_at = field("failed"); ready_at = field("ready") + 0 } }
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
    if (onlines != 1) { print "the start owner went online " onlines + 0 " time(s), not exactly once" }
    else {
      if (online_status != "Proven") { print "the start went online with its lead " online_status ", not Proven" }
      if (!online_evidence) { print "the start went online naming no evidence" }
      else if (online_unproven) { print "the start went online with a step'"'"'s evidence unproven" }
      if (online_proven == 0) { print "the start went online with no proven lead before it" }
      else {
        if (online_misaligned != "0") { print "the proven lead was misaligned by " online_misaligned " frames, not 0" }
        if (online_scheduled == "" && online_waited == "" && online_through == "") {
          if (online_boundary - online_heard != online_received) {
            print "the boundary frame " online_boundary " is " online_boundary - online_heard " frames after the lead was heard from (" online_heard "), not the " online_received " frames it received"
          }
        }
        else if (online_scheduled !~ /^[0-9]+$/ || (online_waited != "true" && online_waited != "false") || online_through == "") {
          print "the start went online naming its wait for the turn incompletely: scheduled-frame=" online_scheduled " waited-for-turn=" online_waited " waited-through-frame=" online_through
        }
        else {
          if (online_scheduled - online_heard != online_received) {
            print "the scheduled boundary frame " online_scheduled " is " online_scheduled - online_heard " frames after the lead was heard from (" online_heard "), not the " online_received " frames it received"
          }
          if (online_waited == "false") {
            if (online_through != "none") { print "the start did not wait for its turn but names a wait through frame " online_through }
            if (online_boundary != online_scheduled) { print "the boundary frame " online_boundary " is not its scheduled frame " online_scheduled ", and the start did not wait for its turn" }
          }
          else if (online_through !~ /^[0-9]+$/) { print "the start waited for its turn with no unbroken run of cycles proving the wait (waited-through-frame=" online_through ")" }
          else if (online_through + 0 <= online_scheduled + 0) { print "the wait for the turn ended at frame " online_through ", not after the scheduled frame " online_scheduled }
          else if (online_boundary != online_through) { print "the boundary frame " online_boundary " is not the first frame after the last cycle that waited for the turn (" online_through ")" }
        }
      }
      if (online_evidence && !online_mixer) { print "the start went online naming no mixer output evidence" }
      if (online_turned != "true") { print "the start went online without its final animation'"'"'s turn shown finished" }
      if (online_behind == "" || online_allowed == "") { print "the start went online naming no final animation" }
      if (online_transition == "") { print "the start went online naming no transition moment" }
      if (readies != 1) { print "the start was ready " readies + 0 " time(s), not exactly once" }
      else if (online_transition != "" && ready_ms != online_transition + 0) { print "the start was ready at " ready_ms " ms, not at its transition (" online_transition " ms)" }
      if (thumps != 1) { print "the start thumped " thumps + 0 " time(s), not exactly once" }
      else if (online_transition != "" && thump_ms != online_transition + 0) { print "the start thumped at " thump_ms " ms, not at its transition (" online_transition " ms)" }
    }
    if (owner_ends > 0) { print "the start owner ended " owner_ends " attempt(s)" }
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
      if (ready_at < up_ms || (waits == 1 && ready_at > wait_end)) { print part " recovered ready at " ready_at " ms, not between " part "'"'"'s up (" up_ms " ms) and the end of its wait (" wait_end " ms)" }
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
