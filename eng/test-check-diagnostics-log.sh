#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Tests eng/check-diagnostics-log.sh, the rules eng/run-diagnostics.sh holds a diagnostics run's log to, on logs written
# here: a real recorded run, and a one-crash run made to the shape of diagnostics/graphics-crash.yaml (Tim's script:
# force a crash of the web engine's graphics once, wait for its recovery, then 1 s, the CPU card, 1 s, the application's
# stop) with each rule broken in turn.
#   1. The real run (graphics-crash-everything, macOS, 001): a branch's script that forced the crash twice with fixed
#      pauses. Every step Passed, so it meets the rules every run has, and FAILS the graphics-crash rules.
#   2. The one-crash run passes; with each rule broken it fails, naming what broke.
#   3. The part is data: the same run with another part's name passes for that part and fails for webengine.graphics.
#
# Usage: eng/test-check-diagnostics-log.sh
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
check="$here/check-diagnostics-log.sh"
passed=0
fail() { echo "test-check-diagnostics-log.sh: FAIL $*" >&2; exit 1; }

# expect <pass|fail> <what> <problem, or "" for a pass> <log> [--part-crash <part>]: runs the check and requires its
# verdict; a failure must print the given problem as one of its lines.
expect() {
  local want="$1" what="$2" problem="$3" log="$4" out code; shift 4
  if out="$(bash "$check" "$log" "$@")"; then code=0; else code=$?; fi
  case "$want" in
    pass) [ "$code" -eq 0 ] && [ -z "$out" ] || fail "$what: expected a pass, got exit $code: $out" ;;
    fail) [ "$code" -eq 1 ] || fail "$what: expected exit 1, got $code: $out"
          grep -qxF -- "$problem" <<< "$out" || fail "$what: expected the problem '$problem', got: $out" ;;
  esac
  passed=$((passed + 1))
  echo "test-check-diagnostics-log.sh: ok  $what"
}

# The real run: diagnostics-macos.log lines 3 to 83 (after the two settings lines, before the frame statistics).
cat > "$work/two-crashes.log" <<'EOF'
startup event=main ms=0
startup event=first-frame ms=3338
IOServiceMatchingfailed for: AppleM2ScalerParavirtDriver
browser load ms=117
webengine.graphics process=31215 started ms=4360
probe graphics process #1 announced, paints=0 browser-ms=2244
probe page probe script run browser-ms=2771
probe page timer=1 raf=2 browser-ms=3799
probe page timer=2 raf=9 browser-ms=4800
DENICE interface: http://127.0.0.1:49581/
status part=webengine.graphics state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274
probe page timer=3 raf=41 browser-ms=5817
probe page probe script run browser-ms=6143
startup owner lead status=Proven received=109440 first-stream=100 first-frame=2000 heard-from=2000 misaligned-by=0 cycle-frames=0 reanchors=0 largest-drift=0 ms=9700
startup owner waiting="online" ms=9753
startup event=ready ms=9754
startup event=thump ms=9754
startup owner online attempt=1 boundary-frame=111440 boundary-ns=2321666666 transition-ms=9754 animation-turn-shown=true animation-behind-ms=8.3 animation-allowed-ms=33.3 animation-longest-gap-ms=50.0 lead-received=109440 lead-status=Proven run=00000000-0000-0000-0000-000000000001 evidence="webengine.graphics: gpu process 31215 after 0 loss(es); webserver.application: server revision 1 with a ready address; webengine.page: page revision 1; browser audio: lead stream 100 heard from frame 2000, 109440 frames; mixer output: 812 cycles rendered, no output failure since the mixer started" ms=9755
probe page timer=1 raf=0 browser-ms=8211
probe page timer=2 raf=0 browser-ms=8212
probe page timer=3 raf=4 browser-ms=9248
probe page timer=4 raf=34 browser-ms=10227
probe page timer=5 raf=80 browser-ms=11212
startup event=show-finished ms=14926
probe page timer=6 raf=111 browser-ms=12202
probe page timer=7 raf=116 browser-ms=13190
probe page timer=8 raf=156 browser-ms=14210
probe page timer=9 raf=191 browser-ms=15180
probe page timer=10 raf=251 browser-ms=16178
probe page timer=11 raf=309 browser-ms=17185
status part=webengine.graphics state=down reason="gpu process 31215 exited" ms=21168
orb state=degraded ms=21262
[30939:98463:1209/015245.022682:ERROR:content/browser/gpu/gpu_process_host.cc:1044] GPU process exited unexpectedly: exit_code=11
webengine.graphics process=31584 started ms=21350
probe graphics process #2 announced, paints=339 browser-ms=17764
probe page probe script run browser-ms=18119
probe first picture after graphics process #2: 1230 ms after it announced browser-ms=18994
probe mouse moved to 960 540 browser-ms=18999
probe page mouse 960 540 browser-ms=19033
probe page timer=1 raf=8 browser-ms=19140
status part=webengine.graphics state=up reason="gpu process 31584 drawing the page for 1 s" ms=23689
page check state=asked ms=23690
probe page mouse 960 540 browser-ms=20113
page check state=answered pointer=960,540 ms=23729
probe page timer=2 raf=61 browser-ms=20136
orb state=normal ms=24252
probe page timer=3 raf=118 browser-ms=21125
probe page timer=4 raf=175 browser-ms=22124
probe page timer=5 raf=231 browser-ms=23143
probe page timer=6 raf=281 browser-ms=24130
probe page timer=7 raf=334 browser-ms=25129
probe page timer=8 raf=392 browser-ms=26137
status part=webengine.graphics state=down reason="gpu process 31584 exited" ms=30006
[30939:98463:1209/015253.709748:ERROR:content/browser/gpu/gpu_process_host.cc:1044] GPU process exited unexpectedly: exit_code=11
webengine.graphics process=31875 started ms=30062
probe graphics process #3 announced, paints=691 browser-ms=26501
orb state=degraded ms=30295
probe page probe script run browser-ms=26765
probe first picture after graphics process #3: 1180 ms after it announced browser-ms=27681
probe mouse moved to 960 540 browser-ms=27689
probe page mouse 960 540 browser-ms=27788
probe page timer=1 raf=5 browser-ms=27831
probe page timer=2 raf=39 browser-ms=28786
status part=webengine.graphics state=up reason="gpu process 31875 drawing the page for 1 s" ms=32429
page check state=asked ms=32429
probe page mouse 960 540 browser-ms=28849
page check state=answered pointer=960,540 ms=32460
orb state=normal ms=32936
probe page timer=3 raf=91 browser-ms=29787
probe page timer=4 raf=132 browser-ms=30791
probe page timer=5 raf=181 browser-ms=31781
probe page timer=6 raf=234 browser-ms=32782
probe page timer=7 raf=288 browser-ms=33778
probe page timer=8 raf=345 browser-ms=34786
probe page timer=9 raf=394 browser-ms=35785
probe page timer=10 raf=444 browser-ms=36795
diagnostics step line=3 turn=1 state=Passed start-ms=15550 end-ms=17119 command="diagnostics.show card: message message: Display Graphics System Crash"
diagnostics step line=4 turn=1 state=Passed start-ms=17119 end-ms=17754 command="diagnostics.show card: os"
diagnostics step line=5 turn=1 state=Passed start-ms=17754 end-ms=21087 command="pause seconds: 3"
diagnostics step line=6 turn=1 state=Passed start-ms=21088 end-ms=21121 command="webengine.graphics.crash"
diagnostics step line=7 turn=1 state=Passed start-ms=21121 end-ms=29951 command="pause seconds: 8"
diagnostics step line=8 turn=1 state=Passed start-ms=29951 end-ms=29989 command="webengine.graphics.crash"
diagnostics step line=9 turn=1 state=Passed start-ms=29989 end-ms=40536 command="pause seconds: 10"
diagnostics step line=10 turn=1 state=Passed start-ms=40537 end-ms=41223 command="end"
diagnostics run state=Passed stage="Run ended; the recording stopped"
EOF
# The recorded run predates the shutdown line, which comes after the frame statistics; the line Denice now writes there
# is added, so the excerpt meets the rules every run has.
echo "shutdown disposed=23 kept=0 failed=0 duration-ms=4" >> "$work/two-crashes.log"

# One crash, as diagnostics/graphics-crash.yaml runs it: the message, the OS, 1 s, the crash, the wait for the graphics'
# recovery (timeout 30 s), 1 s, the CPU, 1 s, the application's stop, the end. The first application page has its own page
# check at the start, before the crash; the recovered page's check answers after the graphics are up again, before the
# wait ends with its recovery result. Times on the run's clock.
cat > "$work/one-crash.log" <<'EOF'
startup event=main ms=0
startup event=first-frame ms=3338
webengine.graphics process=31215 started ms=4360
status part=webengine.graphics state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274
page check state=asked ms=9275
page check state=answered pointer=960,540 ms=9310
status part=webengine.page state=up reason="page revision 1 loaded, connected, drawing and answering" ms=9311
startup owner lead status=Proven received=109440 first-stream=100 first-frame=2000 heard-from=2000 misaligned-by=0 cycle-frames=0 reanchors=0 largest-drift=0 ms=9700
startup owner waiting="online" ms=9753
startup event=ready ms=9754
startup event=thump ms=9754
startup owner online attempt=1 boundary-frame=111440 boundary-ns=2321666666 transition-ms=9754 animation-turn-shown=true animation-behind-ms=8.3 animation-allowed-ms=33.3 animation-longest-gap-ms=50.0 lead-received=109440 lead-status=Proven run=00000000-0000-0000-0000-000000000001 evidence="webengine.graphics: gpu process 31215 after 0 loss(es); webserver.application: server revision 1 with a ready address; webengine.page: page revision 1; browser audio: lead stream 100 heard from frame 2000, 109440 frames; mixer output: 812 cycles rendered, no output failure since the mixer started" ms=9755
startup event=show-finished ms=14926
status part=webengine.graphics state=down reason="gpu process 31215 exited" ms=18840
orb state=degraded ms=18930
webengine.graphics process=31584 started ms=19010
status part=webengine.graphics state=up reason="gpu process 31584 drawing the page for 1 s" ms=21360
page check state=asked ms=21361
page check state=answered pointer=960,540 ms=21390
webengine.graphics recovered revision=1 failed=18838 ready=21390
orb state=normal ms=21900
diagnostics step line=3 turn=1 state=Passed start-ms=15550 end-ms=17119 command="diagnostics.show card: message message: Display Graphics System Crash"
diagnostics step line=8 turn=1 state=Passed start-ms=17119 end-ms=17754 command="diagnostics.show card: os"
diagnostics step line=12 turn=1 state=Passed start-ms=17754 end-ms=18760 command="pause seconds: 1"
diagnostics step line=16 turn=1 state=Passed start-ms=18761 end-ms=18790 command="webengine.graphics.crash"
diagnostics step line=18 turn=1 state=Passed start-ms=18790 end-ms=21401 command="webengine.graphics.wait timeout: 30"
diagnostics step line=22 turn=1 state=Passed start-ms=21401 end-ms=22402 command="pause seconds: 1"
diagnostics step line=26 turn=1 state=Passed start-ms=22402 end-ms=23000 command="diagnostics.show card: cpu"
diagnostics step line=30 turn=1 state=Passed start-ms=23000 end-ms=24000 command="pause seconds: 1"
diagnostics step line=34 turn=1 state=Passed start-ms=24000 end-ms=24001 command="application.stop"
diagnostics step line=36 turn=1 state=Passed start-ms=24001 end-ms=24700 command="end"
diagnostics run state=Passed stage="Run ended; the recording stopped"
shutdown disposed=23 kept=0 failed=0 duration-ms=4
EOF

# broken <name> <sed program>: the one-crash run with one rule broken.
broken() { sed -e "$2" "$work/one-crash.log" > "$work/$1.log"; printf '%s' "$work/$1.log"; }
part=(--part-crash webengine.graphics --after-up "diagnostics.show card: cpu")

expect pass "the two-crash run meets the rules every run has" "" "$work/two-crashes.log"
expect fail "the two-crash run fails the graphics-crash rules: two crashes" \
  "the run forced 2 crash(es) of webengine.graphics, not exactly one" "$work/two-crashes.log" "${part[@]}"
expect fail "the two-crash run fails the graphics-crash rules: two downs and ups" \
  "after the forced crash webengine.graphics reported down, up, down, up, not down then up" "$work/two-crashes.log" "${part[@]}"

expect pass "the one-crash run passes" "" "$work/one-crash.log" "${part[@]}"
expect fail "a step that did not pass fails" "1 step(s) did not pass" \
  "$(broken step-failed 's/line=30 turn=1 state=Passed/line=30 turn=1 state=Failed/')" "${part[@]}"
expect fail "a run with no steps fails" "the run lists no steps" "$(broken no-steps '/^diagnostics step /d')"
expect fail "no forced crash fails" "the run forced 0 crash(es) of webengine.graphics, not exactly one" \
  "$(broken no-crash '/command="webengine.graphics.crash"/d')" "${part[@]}"
expect fail "no end step fails" "the run has no end step" "$(broken no-end '/command="end"/d')" "${part[@]}"
expect fail "a down before the forced crash fails" "webengine.graphics went down 1 time(s) before the forced crash" \
  "$(broken down-before '/state=up reason="gpu process 31215/a\
status part=webengine.graphics state=down reason="gpu process 31215 exited" ms=10000')" "${part[@]}"
expect fail "no up after the down fails" "after the forced crash webengine.graphics reported down, not down then up" \
  "$(broken no-up '/state=up reason="gpu process 31584/d')" "${part[@]}"
expect fail "no down after the crash fails" "after the forced crash webengine.graphics reported up, not down then up" \
  "$(broken no-down '/state=down/d')" "${part[@]}"
expect fail "an orb that never degrades fails" "the orb went degraded 0 time(s), not exactly once" \
  "$(broken no-degraded '/^orb state=degraded/d')" "${part[@]}"
expect fail "an orb that degrades after the up fails" \
  "the orb went degraded at 21500 ms, not between webengine.graphics's down (18840 ms) and up (21360 ms)" \
  "$(broken late-degraded 's/^orb state=degraded ms=18930/orb state=degraded ms=21500/')" "${part[@]}"
expect pass "an orb that degrades in the same millisecond the graphics go down passes" "" \
  "$(broken same-ms-degraded 's/^orb state=degraded ms=18930/orb state=degraded ms=18840/')" "${part[@]}"
expect fail "an orb that never goes back to normal fails" "the orb went back to normal 0 time(s), not exactly once" \
  "$(broken no-normal '/^orb state=normal/d')" "${part[@]}"
expect fail "an orb back to normal before the up fails" \
  "the orb went back to normal at 20000 ms, not between webengine.graphics's up (21360 ms) and the end step (24001 ms)" \
  "$(broken early-normal 's/^orb state=normal ms=21900/orb state=normal ms=20000/')" "${part[@]}"
expect fail "an orb back to normal after the end step starts fails" \
  "the orb went back to normal at 25000 ms, not between webengine.graphics's up (21360 ms) and the end step (24001 ms)" \
  "$(broken late-normal 's/^orb state=normal ms=21900/orb state=normal ms=25000/')" "${part[@]}"

expect fail "no wait for the recovery fails" "the run waited for webengine.graphics's recovery 0 time(s), not exactly once" \
  "$(broken no-wait '/command="webengine.graphics.wait /d')" "${part[@]}"
expect fail "two waits for the recovery fail" "the run waited for webengine.graphics's recovery 2 time(s), not exactly once" \
  "$(broken two-waits '/command="webengine.graphics.wait /p')" "${part[@]}"
expect fail "a wait that starts before the crash fails" \
  "the wait for webengine.graphics's recovery started at 18700 ms, before the forced crash (18761 ms)" \
  "$(broken early-wait 's/start-ms=18790 end-ms=21401/start-ms=18700 end-ms=21401/')" "${part[@]}"
expect fail "a wait that ends before the up fails" \
  "the wait for webengine.graphics's recovery ended at 21000 ms, before webengine.graphics's up (21360 ms)" \
  "$(broken short-wait 's/start-ms=18790 end-ms=21401/start-ms=18790 end-ms=21000/')" "${part[@]}"
expect fail "no page check answered after the up fails" \
  "no page check answered between webengine.graphics's up (21360 ms) and the end of its wait (21401 ms)" \
  "$(broken no-recovered-check '/^page check state=answered pointer=960,540 ms=21390$/d')" "${part[@]}"
expect fail "a page check answered only after the wait ended fails" \
  "no page check answered between webengine.graphics's up (21360 ms) and the end of its wait (21401 ms)" \
  "$(broken late-check '/^page check state=answered pointer=960,540 ms=21390$/s/ms=21390$/ms=21500/')" "${part[@]}"
expect fail "no recovery result fails" "webengine.graphics recovered 0 time(s), not exactly once" \
  "$(broken no-result '/^webengine.graphics recovered /d')" "${part[@]}"
expect fail "two recovery results fail" "webengine.graphics recovered 2 time(s), not exactly once" \
  "$(broken two-results '/^webengine.graphics recovered /p')" "${part[@]}"
expect fail "a recovery result without the observed loss fails" \
  "webengine.graphics recovered from a loss at failed=none, not between the forced crash (18761 ms) and webengine.graphics's up (21360 ms)" \
  "$(broken no-loss 's/failed=18838/failed=none/')" "${part[@]}"
expect fail "a recovery result from a loss before the crash fails" \
  "webengine.graphics recovered from a loss at failed=18000, not between the forced crash (18761 ms) and webengine.graphics's up (21360 ms)" \
  "$(broken early-loss 's/failed=18838/failed=18000/')" "${part[@]}"
expect fail "a recovery result ready before the up fails" \
  "webengine.graphics recovered ready at 21300 ms, not between webengine.graphics's up (21360 ms) and the end of its wait (21401 ms)" \
  "$(broken early-ready 's/ready=21390/ready=21300/')" "${part[@]}"
expect fail "a recovery result ready after the wait ended fails" \
  "webengine.graphics recovered ready at 21500 ms, not between webengine.graphics's up (21360 ms) and the end of its wait (21401 ms)" \
  "$(broken late-ready 's/ready=21390/ready=21500/')" "${part[@]}"

expect fail "a CPU card that never shows fails" "the step diagnostics.show card: cpu ran 0 time(s), not exactly once" \
  "$(broken no-cpu '/command="diagnostics.show card: cpu"/d')" "${part[@]}"
expect fail "a CPU card shown before the up fails" \
  "the step diagnostics.show card: cpu started at 20000 ms, not after webengine.graphics's up (21360 ms)" \
  "$(broken early-cpu 's/start-ms=22402 end-ms=23000/start-ms=20000 end-ms=20600/')" "${part[@]}"

expect fail "a run that never ended its services fails" "the run ended its services 0 time(s) at shutdown, not exactly once" \
  "$(broken no-shutdown '/^shutdown disposed=/d')"
expect fail "a run that ended its services twice fails" "the run ended its services 2 time(s) at shutdown, not exactly once" \
  "$(broken two-shutdowns '/^shutdown disposed=/p')"
expect fail "a Dispose that failed at shutdown fails" "1 service(s) failed to dispose at shutdown" \
  "$(broken dispose-failed 's/^shutdown disposed=23 kept=0 failed=0/shutdown disposed=23 kept=0 failed=1/')"
expect fail "a service kept undisposed at shutdown fails" "1 service(s) kept undisposed at shutdown" \
  "$(broken kept-shutdown 's/^shutdown disposed=23 kept=0/shutdown disposed=22 kept=1/')"
expect fail "a disposal over 1000 ms fails" "disposing the services at shutdown took 1001 ms, over 1000 ms" \
  "$(broken slow-shutdown 's/duration-ms=4$/duration-ms=1001/')"
expect pass "a disposal of exactly 1000 ms passes" "" "$(broken edge-shutdown 's/duration-ms=4$/duration-ms=1000/')"

# The start's own proof, which a log from before the start had an owner lacks.
expect fail "a log with no owner lines, as an older Alpha's or pull request's, fails" \
  "the start owner went online 0 time(s), not exactly once" "$(broken no-owner '/^startup owner /d')"
expect fail "a start that went online twice fails" "the start owner went online 2 time(s), not exactly once" \
  "$(broken two-onlines '/^startup owner online /p')"
expect fail "a start online with its lead not proven fails" "the start went online with its lead Arriving, not Proven" \
  "$(broken lead-arriving 's/lead-status=Proven/lead-status=Arriving/')"
expect fail "a start online with no proven lead before it fails" "the start went online with no proven lead before it" \
  "$(broken no-proven '/^startup owner lead status=Proven /d')"
expect fail "a misaligned lead fails" "the proven lead was misaligned by 3 frames, not 0" \
  "$(broken misaligned 's/misaligned-by=0/misaligned-by=3/')"
expect fail "a boundary not the lead's length after it was heard fails" \
  "the boundary frame 111441 is 109441 frames after the lead was heard from (2000), not the 109440 frames it received" \
  "$(broken boundary-off 's/boundary-frame=111440/boundary-frame=111441/')"
expect fail "a lead that received fewer frames than its length fails" \
  "the boundary frame 111440 is 109440 frames after the lead was heard from (2000), not the 109439 frames it received" \
  "$(broken short-lead 's/lead-received=109440/lead-received=109439/')"

# The coordinator's wait for a late turn (#335): the online line names its scheduled frame, whether it waited, and the frame
# just after the last cycle that found the turn lacking. These lines are made by hand for each rule; DesktopRunTests.MacOS.cs
# runs the genuine late turn's own lines through this checker.
wait_fields() { printf 's/boundary-frame=111440 boundary-ns=/boundary-frame=%s scheduled-frame=%s waited-for-turn=%s waited-through-frame=%s boundary-ns=/' "$@"; }
expect pass "a start that did not wait, naming its scheduled frame, passes" "" \
  "$(broken no-wait "$(wait_fields 111440 111440 false none)")"
expect fail "a start that did not wait, released a frame after its scheduled frame, fails" \
  "the boundary frame 111441 is not its scheduled frame 111440, and the start did not wait for its turn" \
  "$(broken no-wait-late "$(wait_fields 111441 111440 false none)")"
expect fail "a start that did not wait but names a wait's last frame fails" \
  "the start did not wait for its turn but names a wait through frame 111936" \
  "$(broken no-wait-mixed "$(wait_fields 111440 111440 false 111936)")"
expect pass "a late turn released at the frame just after its unbroken wait passes" "" \
  "$(broken late-turn "$(wait_fields 111936 111440 true 111936)")"
expect fail "a late turn released a frame after its wait ended fails" \
  "the boundary frame 111937 is not the first frame after the last cycle that waited for the turn (111936)" \
  "$(broken late-turn-after "$(wait_fields 111937 111440 true 111936)")"
expect fail "a late turn released a frame before its wait ended fails" \
  "the boundary frame 111935 is not the first frame after the last cycle that waited for the turn (111936)" \
  "$(broken late-turn-before "$(wait_fields 111935 111440 true 111936)")"
expect fail "a late turn whose wait had a cycle gap or overlap fails" \
  "the start waited for its turn with no unbroken run of cycles proving the wait (waited-through-frame=invalid)" \
  "$(broken late-turn-broken "$(wait_fields 111936 111440 true invalid)")"
expect fail "a late turn whose wait names no cycle fails" \
  "the start waited for its turn with no unbroken run of cycles proving the wait (waited-through-frame=none)" \
  "$(broken late-turn-none "$(wait_fields 111936 111440 true none)")"
expect fail "a wait that ended at its scheduled frame fails" \
  "the wait for the turn ended at frame 111440, not after the scheduled frame 111440" \
  "$(broken late-turn-empty "$(wait_fields 111440 111440 true 111440)")"
expect fail "a late turn scheduled a frame after the lead's end fails" \
  "the scheduled boundary frame 111441 is 109441 frames after the lead was heard from (2000), not the 109440 frames it received" \
  "$(broken late-turn-scheduled "$(wait_fields 111937 111441 true 111937)")"
expect fail "a late turn whose lead received fewer frames than its length fails" \
  "the scheduled boundary frame 111440 is 109440 frames after the lead was heard from (2000), not the 109439 frames it received" \
  "$(broken late-turn-short-lead "$(wait_fields 111936 111440 true 111936); s/lead-received=109440/lead-received=109439/")"
expect fail "a late turn naming only some of its wait fails" \
  "the start went online naming its wait for the turn incompletely: scheduled-frame=111440 waited-for-turn=true waited-through-frame=" \
  "$(broken late-turn-partial "$(wait_fields 111936 111440 true 111936); s/ waited-through-frame=111936//")"
expect fail "a late turn naming its wait malformed fails" \
  "the start went online naming its wait for the turn incompletely: scheduled-frame=111440 waited-for-turn=yes waited-through-frame=111936" \
  "$(broken late-turn-malformed "$(wait_fields 111936 111440 yes 111936)")"
expect fail "an older line released late, naming no wait, keeps the exact rule and fails" \
  "the boundary frame 111936 is 109936 frames after the lead was heard from (2000), not the 109440 frames it received" \
  "$(broken legacy-late 's/boundary-frame=111440/boundary-frame=111936/')"
expect fail "an online line naming no evidence fails" "the start went online naming no evidence" \
  "$(broken no-evidence 's/ run=.* ms=9755$/ ms=9755/')"
expect fail "an online line naming no mixer output evidence fails" "the start went online naming no mixer output evidence" \
  "$(broken no-mixer 's/; mixer output: [^"]*"/"/')"
expect fail "an online line with a step's evidence unproven fails" "the start went online with a step's evidence unproven" \
  "$(broken unproven 's/webengine.page: page revision 1/webengine.page: unproven/')"
expect fail "a ready away from the transition's moment fails" "the start was ready at 9756 ms, not at its transition (9754 ms)" \
  "$(broken late-ready 's/^startup event=ready ms=9754$/startup event=ready ms=9756/')"
expect fail "a thump away from the transition's moment fails" "the start thumped at 9760 ms, not at its transition (9754 ms)" \
  "$(broken late-thump 's/^startup event=thump ms=9754$/startup event=thump ms=9760/')"
expect fail "a run with no thump fails" "the start thumped 0 time(s), not exactly once" \
  "$(broken no-thump '/^startup event=thump /d')"
expect fail "an online line naming no transition moment fails" "the start went online naming no transition moment" \
  "$(broken no-transition 's/ transition-ms=9754//')"
expect fail "an online line without the coin's turn shown finished fails" "the start went online without its final animation's turn shown finished" \
  "$(broken no-turn 's/ animation-turn-shown=true//')"
expect fail "an online line naming no final animation fails" "the start went online naming no final animation" \
  "$(broken no-animation 's/ animation-behind-ms=8.3//')"
expect fail "an ended attempt fails" "the start owner ended 1 attempt(s)" \
  "$(broken ended 's/^startup owner waiting="online" ms=9753$/startup owner attempt=1 state=lost cause=timeout step="browser audio" lead=unplanned ms=9753/')"

# The part is data.
sed -e 's/webengine\.graphics/audio.output/g' "$work/one-crash.log" > "$work/other-part.log"
expect pass "another part's one-crash run passes for that part" "" "$work/other-part.log" --part-crash audio.output
expect fail "another part's crash is not webengine.graphics's" \
  "the run forced 0 crash(es) of webengine.graphics, not exactly one" "$work/other-part.log" "${part[@]}"

if bash "$check" "$work/one-crash.log" --part-crash 2> /dev/null; then fail "a usage error passed"; fi
if bash "$check" "$work/one-crash.log" --after-up "diagnostics.show card: cpu" 2> /dev/null; then fail "--after-up without a part passed"; fi
passed=$((passed + 1))
echo "test-check-diagnostics-log.sh: ok  usage errors do not pass"

echo "test-check-diagnostics-log.sh: all $passed passed"
