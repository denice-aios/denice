#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Tests eng/check-diagnostics-log.sh, the rules eng/run-diagnostics.sh holds a diagnostics run's log to, on logs written
# here: two real recorded runs, and a one-crash run made to the shape of diagnostics/graphics-crash.yaml (Tim's script:
# wait for the web engine's graphics to be ready (#333), 1 s, force a crash of them once, wait for their recovery, then
# 1 s, the CPU card, 1 s, the application's stop) with each rule broken in turn.
#   1. The real run (graphics-crash-everything, macOS, 001): a branch's script that forced the crash twice with fixed
#      pauses. Every step Passed, so it meets the rules every run has, and FAILS the graphics-crash rules.
#   2. The one-crash run passes; with each rule broken it fails, naming what broke.
#   3. The part is data: the same run with another part's name passes for that part and fails for webengine.graphics.
#   4. The real run that stopped Alpha 0.2.40-internal (#333: CI run 52407925087 attempt 1, macOS osx-arm64): the script
#      before #333 crashed the graphics on a fixed schedule, and their first up after the start came 26 ms after the
#      crash step started. Every step Passed, so it meets the rules every run has, and FAILS the graphics-crash rules:
#      it never waited for the graphics to be ready, and they were not up before the crash.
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
startup event=ready ms=9754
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

# One crash, as diagnostics/graphics-crash.yaml runs it: the message, the OS, the wait for the graphics to be ready
# (timeout 30 s), 1 s, the crash, the wait for the graphics' recovery (timeout 30 s), 1 s, the CPU, 1 s, the application's
# stop, the end. The first application page has its own page check at the start, before the crash: the graphics are up and
# the page ready before the readiness wait starts, so it ends at once with its result (no loss, ready at that check). The
# recovered page's check answers after the graphics are up again, before the recovery wait ends with its recovery result.
# Times on the run's clock.
cat > "$work/one-crash.log" <<'EOF'
startup event=main ms=0
startup event=first-frame ms=3338
webengine.graphics process=31215 started ms=4360
status part=webengine.graphics state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274
page check state=asked ms=9275
page check state=answered pointer=960,540 ms=9310
status part=webengine.page state=up reason="page revision 1 loaded, connected, drawing and answering" ms=9311
startup event=ready ms=9754
startup event=show-finished ms=14926
webengine.graphics recovered revision=1 failed=none ready=9310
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
diagnostics step line=12 turn=1 state=Passed start-ms=17754 end-ms=17760 command="webengine.graphics.wait timeout: 30"
diagnostics step line=16 turn=1 state=Passed start-ms=17760 end-ms=18760 command="pause seconds: 1"
diagnostics step line=20 turn=1 state=Passed start-ms=18761 end-ms=18790 command="webengine.graphics.crash"
diagnostics step line=22 turn=1 state=Passed start-ms=18790 end-ms=21401 command="webengine.graphics.wait timeout: 30"
diagnostics step line=26 turn=1 state=Passed start-ms=21401 end-ms=22402 command="pause seconds: 1"
diagnostics step line=30 turn=1 state=Passed start-ms=22402 end-ms=23000 command="diagnostics.show card: cpu"
diagnostics step line=34 turn=1 state=Passed start-ms=23000 end-ms=24000 command="pause seconds: 1"
diagnostics step line=38 turn=1 state=Passed start-ms=24000 end-ms=24001 command="application.stop"
diagnostics step line=40 turn=1 state=Passed start-ms=24001 end-ms=24700 command="end"
diagnostics run state=Passed stage="Run ended; the recording stopped"
shutdown disposed=23 kept=0 failed=0 duration-ms=4
EOF

# The run that stopped Alpha 0.2.40-internal: diagnostics-macos.log of CI run 52407925087 attempt 1 (macOS osx-arm64), only
# the lines this check reads (startup, graphics processes, statuses, page checks, results, orb states, steps, the run
# and shutdown), as the run wrote them.
cat > "$work/first-up-after-crash.log" <<'EOF'
startup event=main ms=0
startup event=first-frame ms=4484
webengine.graphics process=11615 started ms=5734
startup event=ready ms=9654
startup event=thump ms=12147
startup event=show-finished ms=14845
status part=webengine.graphics state=up reason="gpu process 11615 drawing the page for 1 s" ms=16387
page check state=asked ms=16388
page check state=answered pointer=960,540 ms=16451
status part=webengine.page state=up reason="page revision 2 loaded, connected, drawing and answering" ms=16460
status part=webserver.application state=up reason="attempt 1 serves page revision 2, and the page is ready" ms=16469
status part=webengine.graphics state=down reason="gpu process 11615 exited" ms=16502
orb state=degraded ms=16524
webengine.graphics process=12043 started ms=16777
status part=webengine.graphics state=up reason="gpu process 12043 drawing the page for 1 s" ms=19614
page check state=asked ms=19614
page check state=answered pointer=960,540 ms=19630
webengine.graphics recovered revision=2 failed=16499 ready=19630
orb state=normal ms=19967
diagnostics step line=3 turn=1 state=Passed start-ms=12171 end-ms=14193 command="diagnostics.show card: message message: Display Graphics System Crash"
diagnostics step line=8 turn=1 state=Passed start-ms=14193 end-ms=14822 command="diagnostics.show card: os"
diagnostics step line=12 turn=1 state=Passed start-ms=14822 end-ms=16360 command="pause seconds: 1"
diagnostics step line=16 turn=1 state=Passed start-ms=16361 end-ms=16469 command="webengine.graphics.crash"
diagnostics step line=18 turn=1 state=Passed start-ms=16469 end-ms=19631 command="webengine.graphics.wait timeout: 30"
diagnostics step line=22 turn=1 state=Passed start-ms=19631 end-ms=20659 command="pause seconds: 1"
diagnostics step line=26 turn=1 state=Passed start-ms=20660 end-ms=21232 command="diagnostics.show card: cpu"
diagnostics step line=30 turn=1 state=Passed start-ms=21232 end-ms=22362 command="pause seconds: 1"
diagnostics step line=34 turn=1 state=Passed start-ms=22374 end-ms=22464 command="application.stop"
diagnostics step line=36 turn=1 state=Passed start-ms=22464 end-ms=22610 command="end"
diagnostics run state=Passed stage="Run ended; the recording stopped"
shutdown disposed=8 kept=0 failed=0 duration-ms=5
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
  "$(broken no-wait '/line=22 .*command="webengine.graphics.wait /d')" "${part[@]}"
expect fail "two waits for the recovery fail" "the run waited for webengine.graphics's recovery 2 time(s), not exactly once" \
  "$(broken two-waits '/line=22 .*command="webengine.graphics.wait /p')" "${part[@]}"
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
  "$(broken no-result '/^webengine.graphics recovered revision=1 failed=18838 /d')" "${part[@]}"
expect fail "two recovery results fail" "webengine.graphics recovered 2 time(s), not exactly once" \
  "$(broken two-results '/^webengine.graphics recovered revision=1 failed=18838 /p')" "${part[@]}"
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

# The readiness before the crash (#333): the crash lands only on graphics that were up.
expect fail "no wait for the readiness before the crash fails" \
  "the run waited for webengine.graphics's readiness 0 time(s) before the forced crash, not exactly once" \
  "$(broken no-ready-wait '/line=12 .*command="webengine.graphics.wait /d')" "${part[@]}"
expect fail "two waits for the readiness fail" \
  "the run waited for webengine.graphics's readiness 2 time(s) before the forced crash, not exactly once" \
  "$(broken two-ready-waits '/line=12 .*command="webengine.graphics.wait /p')" "${part[@]}"
expect fail "a readiness wait that ends after the crash fails" \
  "the wait for webengine.graphics's readiness ended at 18800 ms, after the forced crash (18761 ms)" \
  "$(broken late-ready-wait 's/start-ms=17754 end-ms=17760/start-ms=17754 end-ms=18800/')" "${part[@]}"
expect fail "graphics whose first up comes after the crash fail" \
  "webengine.graphics reported no up before the forced crash (18761 ms)" \
  "$(broken up-after-crash 's/state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274/state=up reason="gpu process 31215 drawing the page for 1 s" ms=18770/')" "${part[@]}"
expect fail "graphics whose first up comes after the readiness wait ended fail" \
  "webengine.graphics's first up (18000 ms) came after the wait for its readiness ended (17760 ms)" \
  "$(broken up-after-ready-wait 's/state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274/state=up reason="gpu process 31215 drawing the page for 1 s" ms=18000/')" "${part[@]}"
expect fail "no readiness result fails" "webengine.graphics was ready 0 time(s) before the forced crash, not exactly once" \
  "$(broken no-readiness '/^webengine.graphics recovered revision=1 failed=none /d')" "${part[@]}"
expect fail "two readiness results fail" "webengine.graphics was ready 2 time(s) before the forced crash, not exactly once" \
  "$(broken two-readiness '/^webengine.graphics recovered revision=1 failed=none /p')" "${part[@]}"
expect fail "a readiness result with a loss fails" \
  "webengine.graphics's readiness before the forced crash names a loss at failed=9000, not none" \
  "$(broken readiness-loss 's/failed=none ready=9310/failed=9000 ready=9310/')" "${part[@]}"
expect fail "a readiness result ready after its wait ended fails" \
  "webengine.graphics was ready at 17800 ms, after the wait for its readiness ended (17760 ms)" \
  "$(broken late-readiness 's/failed=none ready=9310/failed=none ready=17800/')" "${part[@]}"
expect fail "a readiness result with no ready time fails" \
  "webengine.graphics's readiness before the forced crash has no valid ready time (ready=)" \
  "$(broken readiness-untimed 's/failed=none ready=9310/failed=none/')" "${part[@]}"
expect fail "a readiness result with a ready time that is not a number fails" \
  "webengine.graphics's readiness before the forced crash has no valid ready time (ready=soon)" \
  "$(broken readiness-not-a-time 's/failed=none ready=9310/failed=none ready=soon/')" "${part[@]}"
expect fail "a readiness result ready before the graphics' first up fails" \
  "webengine.graphics was ready at 9000 ms, before its first up (9274 ms)" \
  "$(broken ready-before-up 's/failed=none ready=9310/failed=none ready=9000/')" "${part[@]}"
expect fail "an up with no valid time is not an up before the crash" \
  "webengine.graphics reported no up before the forced crash (18761 ms)" \
  "$(broken up-untimed 's/state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274/state=up reason="gpu process 31215 drawing the page for 1 s" ms=abc/')" "${part[@]}"
expect fail "a status line with no valid time fails" \
  "webengine.graphics reported 1 status line(s) with no valid time (ms=)" \
  "$(broken status-untimed 's/state=up reason="gpu process 31215 drawing the page for 1 s" ms=9274/state=up reason="gpu process 31215 drawing the page for 1 s" ms=abc/')" "${part[@]}"
expect pass "the run that stopped Alpha 0.2.40-internal meets the rules every run has" "" "$work/first-up-after-crash.log"
expect fail "the run that stopped Alpha 0.2.40-internal never waited for the readiness" \
  "the run waited for webengine.graphics's readiness 0 time(s) before the forced crash, not exactly once" \
  "$work/first-up-after-crash.log" "${part[@]}"
expect fail "the run that stopped Alpha 0.2.40-internal had no up before the crash" \
  "webengine.graphics reported no up before the forced crash (16361 ms)" "$work/first-up-after-crash.log" "${part[@]}"
expect fail "the run that stopped Alpha 0.2.40-internal still fails the recovery order" \
  "after the forced crash webengine.graphics reported up, down, up, not down then up" "$work/first-up-after-crash.log" "${part[@]}"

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
