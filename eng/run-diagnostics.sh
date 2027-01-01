#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# The one diagnostics test step (Tim: "we need a final test that will run the given "diagnostics test script" for that
# build and output the result"): launches Denice through its REAL loader from an install layout, recording, with this
# build's diagnostics script, and checks the run.
#
# Usage: eng/run-diagnostics.sh <install-layout> <rid> <out-dir> [repository-script]
#   <install-layout>  a layout built by eng/build-install-layout.sh (the loader, versions/<version>/...)
#   <rid>             osx-arm64 | osx-x64 | win-x64 | win-arm64 | linux-x64 | linux-arm64
#   <out-dir>         receives diagnostics-<os>.mp4, diagnostics-<os>.txt (the run's result), diagnostics-<os>.json (its
#                     identity sidecar, eng/write-diagnostics-sidecar.sh) and diagnostics-<os>.log
#
# This build's script: diagnostics/this-build names ONE script in diagnostics/ (Tim: "only one can run with a build
# that's what we are "proving" for that build. BUT it would be the same "test" or action in teh build to run it it just
# get's a different istruciton."). Run as `denice gui --recording.outputPath <mp4> --recording.size <size> --run.diagnosticsScript <script> --updates.enabled false`, so the script's
# application.stop and end close Denice, which finishes the recording. Passes when Denice exits 0, the MP4 is over 1 KB, the start's timeline has
# first-frame, ready and show-finished, the run Passed, the log meets eng/check-diagnostics-log.sh's rules (every step
# Passed, and Denice ended its services at
# shutdown once with no Dispose failing, within 1000 ms; for diagnostics/graphics-crash.yaml also one forced crash of webengine.graphics, its one down and then up, its
# one wait with its recovery result and the recovered page's answered check, the orb degraded between them and normal again before the end, and the CPU card shown
# after the up), and the video was recorded at RECORDING_SIZE.
# The .txt and the .json are written whether it passes or not.
# Every OS records at one size (Tim, #149: "Once they are the same size (and from now on they should stay so) we can then
# merge the together and make a composit showing denice on every OS."): the run's command line gives the Setting
# recording.size as RECORDING_SIZE (it is kept for one run only, never saved), so Denice draws and records the run at that
# size off-screen whatever the runner's screen, and its window shows the recording fitted.
# A run that does not end in time is stopped with everything it started: the loader runs the version (the host and .NET)
# as its child, so Denice gets its own process group (job control) and the whole group is stopped, TERM and then KILL
# after DENICE_DIAGNOSTICS_GRACE seconds; on Windows taskkill ends the loader's process tree.
# A run that fails keeps what Denice and Chromium wrote in the throwaway user's home: every chromium.log,
# last-update-check.txt and settings.yaml* there is copied into <out-dir> as home-<its path under the home, / as _>, and
# the .txt names each one. Denice's own output, the loader's included (the version runs as its child on the same
# output), is the .log in full.
# On macOS a run that fails also keeps the crash reports macOS wrote during it: every report ReportCrash adds to the
# runner user's ~/Library/Logs/DiagnosticReports after the start is copied into <out-dir> as crash-<name>, and the .txt
# names each one. Denice ended by a signal (exit over 128, such as 133 for SIGTRAP) waits up to
# DENICE_DIAGNOSTICS_CRASH_WAIT seconds for the report, since ReportCrash writes it after the process has gone.
# On macOS a start that hangs keeps its stacks while it hangs: at each of DENICE_DIAGNOSTICS_STALL_SAMPLES seconds after the
# launch at which Denice has printed no "DENICE interface:" line yet, the versioned entry (the loader's child, where .NET
# and CEF run) is sampled with /usr/bin/sample for 2 s (every thread's native stack) into stall-sample-<s>s.txt, and its
# managed threads are listed with dotnet-stack (pinned in .config/dotnet-tools.json, restored before the launch; given
# 10 s) into stall-managed-<s>s.txt. A passing start prints that line about 4 to 8 s after the launch. The files are kept
# whether the run passes or not, and the .txt names each one.
# On macOS a run whose teardown hangs keeps its stacks the same way: at each of DENICE_DIAGNOSTICS_TEARDOWN_SAMPLES seconds
# after the run's "diagnostics run state=" line at which Denice is still running, the versioned entry is sampled into
# teardown-sample-<s>s.txt and teardown-managed-<s>s.txt. On every OS the log says how long after the run ended Denice
# ended, to a tenth of a second (the run is watched every 0.2 s).
# Chromium's own teardown watchdog ends Denice with exit code 2 when CEF's shutdown takes over ten seconds ("Teardown
# watchdog expired", chrome/browser/shutdown_watchdog_mac.cc; see 84fcabd5; once in run 50405506177), so both marks are
# before it. Each stack tool gets STACK_WAIT seconds after Denice ends: one still running then is stopped and its unfinished
# file removed, so every file the .txt names is complete.
# Environment: DENICE_DIAGNOSTICS_TIMEOUT (seconds, default 180), DENICE_DIAGNOSTICS_GRACE (seconds, default 10),
# DENICE_DIAGNOSTICS_CRASH_WAIT (seconds, default 30), DENICE_DIAGNOSTICS_STACK_WAIT (seconds the stack tools get after
# Denice ends, default 20), DENICE_DIAGNOSTICS_STALL_SAMPLES (seconds after the launch, default
# "12 18"; empty for none), DENICE_DIAGNOSTICS_TEARDOWN_SAMPLES (seconds after the run ended, default "3 7"; empty for
# none), GITHUB_SHA (the commit the .txt names; otherwise git names HEAD,
# and the step fails when it cannot), GITHUB_RUN_ID, GITHUB_RUN_ATTEMPT, GITHUB_EVENT_NAME and GITHUB_EVENT_PATH (the
# .json's run, attempt, event and pull request head; see eng/write-diagnostics-sidecar.sh).
set -euo pipefail

[ $# -eq 3 ] || [ $# -eq 4 ] || { echo "usage: $0 <install-layout> <rid> <out-dir> [repository-script]" >&2; exit 2; }
LAYOUT="$(cd "$1" && pwd)"
RID="$2"
mkdir -p "$3"
OUT="$(cd "$3" && pwd)"
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TIMEOUT="${DENICE_DIAGNOSTICS_TIMEOUT:-180}"
GRACE="${DENICE_DIAGNOSTICS_GRACE:-10}"
CRASH_WAIT="${DENICE_DIAGNOSTICS_CRASH_WAIT:-30}"
STACK_WAIT="${DENICE_DIAGNOSTICS_STACK_WAIT:-20}"

# Now, in seconds with a fraction, on every OS the script runs on (macOS's date has no fraction).
now() { perl -MTime::HiRes=time -e 'printf "%.3f", time'; }
STALL_SAMPLES="${DENICE_DIAGNOSTICS_STALL_SAMPLES-12 18}"
TEARDOWN_SAMPLES="${DENICE_DIAGNOSTICS_TEARDOWN_SAMPLES-3 7}"
COMMIT="${GITHUB_SHA:-}"
[ -n "$COMMIT" ] || COMMIT="$(git -C "$REPO_ROOT" rev-parse HEAD)"

case "$RID" in
  osx-*) OS=macos; LOADER="$LAYOUT/Denice.app/Contents/MacOS/denice" ;;
  win-*) OS=windows; LOADER="$LAYOUT/denice.exe" ;;
  linux-*) OS=linux; LOADER="$LAYOUT/denice" ;;
  *) echo "run-diagnostics: unknown rid '$RID'" >&2; exit 2 ;;
esac
[ -x "$LOADER" ] || { echo "run-diagnostics: no loader at $LOADER" >&2; exit 2; }

if [ $# -eq 3 ] && [ -n "${DIAGNOSTICS_SCRIPTS:-}" ]; then
  # The plan supplies sorted repository paths, one per line.
  status=0
  index=0
  while IFS= read -r path; do
    index=$((index + 1))
    directory="$(printf '%03d' "$index")"
    printf 'Recording %s into %s/%s\n' "$path" "$OUT" "$directory"
    if ! bash "$REPO_ROOT/eng/run-diagnostics.sh" "$LAYOUT" "$RID" "$OUT/$directory" "$path"; then
      status=1
    fi
  done <<< "$DIAGNOSTICS_SCRIPTS"
  printf '%s\n' "$DIAGNOSTICS_SCRIPTS" > "$OUT/scripts.txt"
  exit "$status"
fi
NAME="${4:-diagnostics/$(tr -d '[:space:]' < "$REPO_ROOT/diagnostics/this-build")}"
case "$NAME" in /*|../*|*/../*|*/..) echo "run-diagnostics: invalid repository script path '$NAME'" >&2; exit 2;; esac
SCRIPT="$REPO_ROOT/$NAME"
[ -f "$SCRIPT" ] || { echo "run-diagnostics: no repository script at '$NAME'" >&2; exit 2; }
RECORDING_SIZE=1920x1080
VIDEO="$OUT/diagnostics-$OS.mp4"
RESULT="$OUT/diagnostics-$OS.txt"
LOG="$OUT/diagnostics-$OS.log"
SIDECAR="$OUT/diagnostics-$OS.json"
rm -f "$VIDEO" "$RESULT" "$LOG" "$SIDECAR" "$OUT"/stall-sample-*s.txt "$OUT"/stall-managed-*s.txt "$OUT"/teardown-sample-*s.txt \
  "$OUT"/teardown-managed-*s.txt

# A throwaway user: Denice's settings and versions never touch the runner's own. On macOS the loader finds versions in
# ~/Library/Application Support/Denice/versions (pkg-494745156d56 macos-versions); elsewhere beside itself.
HOME_DIR="$(mktemp -d)"
# The start's mark: crash reports newer than it were written during this run. ReportCrash writes to the real user's
# reports folder, not the throwaway HOME's.
START_MARK="$(mktemp)"
REPORTS="$HOME/Library/Logs/DiagnosticReports"
trap 'rm -rf "$HOME_DIR" "$START_MARK"' EXIT
if [ "$OS" = macos ]; then
  mkdir -p "$HOME_DIR/Library/Application Support/Denice/versions"
  cp -R "$LAYOUT/versions/." "$HOME_DIR/Library/Application Support/Denice/versions/"
elif [ $# -eq 4 ]; then
  # The loader writes beside the non-Mac layout. Each script starts from the same clean build.
  mkdir -p "$HOME_DIR/layout"
  cp -R "$LAYOUT/." "$HOME_DIR/layout/"
  LOADER="$HOME_DIR/layout/${LOADER##*/}"
fi

# Git Bash on Windows: the loader takes Windows paths (native).
# shellcheck source=eng/windows-paths.sh
source "$(dirname "${BASH_SOURCE[0]}")/windows-paths.sh"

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

# The stall and teardown stacks (macOS). dotnet-stack is restored before the launch, so the restore never runs beside
# Denice; when it cannot be restored, the native stacks are still taken and the reason is written to the run output.
stall_marks=()
teardown_marks=()
stall_note=""
if [ "$OS" = macos ] && [ -n "$STALL_SAMPLES$TEARDOWN_SAMPLES" ]; then
  read -r -a stall_marks <<< "$STALL_SAMPLES"
  read -r -a teardown_marks <<< "$TEARDOWN_SAMPLES"
  restore_output="$(cd "$REPO_ROOT" && dotnet tool restore --tool-manifest .config/dotnet-tools.json 2>&1)" \
    || stall_note="run-diagnostics: dotnet-stack could not be restored, so a stall or hung teardown keeps only native stacks: $restore_output"
fi

# Samples the versioned entry's native stacks for 2 s, and lists its managed ones, into <kind>-sample-<mark>s.txt and
# <kind>-managed-<mark>s.txt. Both run in the background, so the next mark is taken on time however long sample takes to
# symbolicate (a hung teardown's 3 s sample held the loop until Denice had ended); finish_stacks waits for them. Each
# tool is its own job (exec, not a subshell), so stopping the job stops the tool itself.
stack_jobs=()
stack_files=()
take_stacks() {
  local kind="$1" mark="$2" entry
  entry="$(pgrep -P "$pid" | head -1 || true)"
  [ -n "$entry" ] || return 0
  if [ -z "$stall_note" ]; then
    (cd "$REPO_ROOT" && exec dotnet tool run dotnet-stack report -p "$entry") > "$OUT/$kind-managed-${mark}s.txt" 2>&1 &
    stack_jobs+=("$!")
    stack_files+=("$OUT/$kind-managed-${mark}s.txt")
  fi
  /usr/bin/sample "$entry" 2 -mayDie -file "$OUT/$kind-sample-${mark}s.txt" > /dev/null 2>&1 &
  stack_jobs+=("$!")
  stack_files+=("$OUT/$kind-sample-${mark}s.txt")
}

# Waits up to STACK_WAIT seconds for the stack tools still running, then stops each one left, with what it started, and
# removes its unfinished file (dotnet-stack keeps waiting on a process that has ended); a tool that ended in failure is
# named in the log with the start of its error, and its file is removed.
finish_stacks() {
  local waited=0 at job file
  while [ "$waited" -lt "$STACK_WAIT" ] && jobs -pr | grep -q .; do
    sleep 1
    waited=$(( waited + 1 ))
  done
  for at in ${stack_jobs[@]+"${!stack_jobs[@]}"}; do
    job="${stack_jobs[$at]}"
    file="${stack_files[$at]}"
    if kill -0 "$job" 2> /dev/null; then
      # Job control makes each tool's job its own process group: stopping the group stops the tool and what it started
      # (dotnet tool run starts dotnet-stack).
      kill -- "-$job" 2> /dev/null || kill "$job" 2> /dev/null || true
      wait "$job" 2> /dev/null || true
      rm -f "$file"
      echo "run-diagnostics: $(basename "$file") was not finished ${STACK_WAIT} s after Denice ended; the tool was stopped and the file removed" >> "$LOG"
    elif ! wait "$job" 2> /dev/null; then
      # A failed tool's output is its error, not stacks: it is said in the log and its file removed, so the .txt names none.
      echo "run-diagnostics: the tool writing $(basename "$file") ended in failure: $(head -c 300 "$file" 2> /dev/null | tr '\n' ' ')" >> "$LOG"
      rm -f "$file"
    fi
  done
}

# Takes the stacks when the start has no interface line by the next stall mark (see the header).
next_stall=0
sample_stall() {
  [ "$next_stall" -lt "${#stall_marks[@]}" ] || return 0
  local mark="${stall_marks[$next_stall]}"
  [ $(( $(date +%s) - started )) -ge "$mark" ] || return 0
  next_stall=$(( next_stall + 1 ))
  ! grep -q '^DENICE interface:' "$LOG" || return 0
  take_stacks stall "$mark"
}

# Takes the stacks when Denice is still running at the next teardown mark after the run ended (see the header).
next_teardown=0
ended=""
sample_teardown() {
  if [ -z "$ended" ]; then
    grep -q '^diagnostics run state=' "$LOG" || return 0
    ended="$(now)"
  fi
  [ "$next_teardown" -lt "${#teardown_marks[@]}" ] || return 0
  local mark="${teardown_marks[$next_teardown]}"
  awk -v now="$(now)" -v ended="$ended" -v mark="$mark" 'BEGIN { exit !(now - ended >= mark) }' || return 0
  next_teardown=$(( next_teardown + 1 ))
  take_stacks teardown "$mark"
}

: > "$LOG"
# Job control: the background job below is its own process group, whose id is the loader's pid.
set -m
started="$(date +%s)"
killed=""
# The run proves this build alone: its background update check is off by Denice's Setting updates.enabled on its command
# line (kept for this run only, as the loader tests and the desktop smoke runs do), so it never downloads a published
# release beside the layout it runs from, whose one version the sidecar names.
HOME="$HOME_DIR" LOCALAPPDATA="$(native "$HOME_DIR")" \
  "$LOADER" gui --recording.outputPath "$(native "$VIDEO")" --recording.size "$RECORDING_SIZE" \
    --run.diagnosticsScript "$(native "$SCRIPT")" --updates.enabled false < /dev/null >> "$LOG" 2>&1 &
pid=$!
[ -z "$stall_note" ] || echo "$stall_note" >> "$LOG"
while kill -0 "$pid" 2> /dev/null; do
  sample_stall
  sample_teardown
  if [ $(( $(date +%s) - started )) -ge "$TIMEOUT" ]; then
    killed="Denice did not end within $TIMEOUT seconds; the run stopped Denice and every process it started"
    echo "run-diagnostics: $killed" >> "$LOG"
    stop_denice
    break
  fi
  sleep 0.2
done
if wait "$pid"; then exit_code=0; else exit_code=$?; fi
gone="$(now)"
# A run that ended between two looks at the log: its teardown took under the 0.2 s between them.
if [ -z "$ended" ] && grep -q '^diagnostics run state=' "$LOG"; then ended="$gone"; fi
[ -z "$ended" ] || awk -v gone="$gone" -v ended="$ended" 'BEGIN { printf "run-diagnostics: Denice ended %.1f s after the run ended\n", gone - ended }' >> "$LOG"
finish_stacks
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
# The log's own rules (eng/check-diagnostics-log.sh): every run lists its steps and every step passed; a script that
# forces a crash of a part also has the part's crash, its down and up, its wait and recovery result, the recovered page's
# check, and the orb's degraded and normal checked.
log_check=()
case "$NAME" in
  diagnostics/graphics-crash.yaml) log_check=(--part-crash webengine.graphics --after-up "diagnostics.show card: cpu") ;;
esac
if ! log_problems="$(bash "$REPO_ROOT/eng/check-diagnostics-log.sh" "$LOG" ${log_check[@]+"${log_check[@]}"})"; then
  [ -n "$log_problems" ] || log_problems="eng/check-diagnostics-log.sh could not check the log"
  while IFS= read -r problem; do problems+=("$problem"); done <<< "$log_problems"
fi
grep -q " captured frames into the video at $RECORDING_SIZE;" "$LOG" || problems+=("the recording is not $RECORDING_SIZE")

# What Denice and Chromium wrote in the throwaway home during a failed run, copied beside the result.
home_files=()
if [ ${#problems[@]} -gt 0 ]; then
  while IFS= read -r written; do
    [ -n "$written" ] || continue
    copy="home-$(printf '%s' "${written#"$HOME_DIR"/}" | tr '/' '_')"
    cp "$written" "$OUT/$copy"
    home_files+=("$copy")
  done <<< "$(find "$HOME_DIR" -type f \( -name chromium.log -o -name last-update-check.txt -o -name 'settings.yaml*' \) | sort)"
  [ ${#home_files[@]} -gt 0 ] || echo "run-diagnostics: Denice wrote no chromium.log, last-update-check.txt or settings.yaml in its home" >> "$LOG"
fi

# The crash reports macOS wrote during a failed run, copied beside the result.
new_reports() { [ -d "$REPORTS" ] && find "$REPORTS" -type f -newer "$START_MARK" | sort; }
crash_reports=()
if [ "$OS" = macos ] && [ ${#problems[@]} -gt 0 ]; then
  waited=0
  if [ "$exit_code" -gt 128 ]; then
    while [ "$waited" -lt "$CRASH_WAIT" ] && [ -z "$(new_reports)" ]; do
      sleep 1
      waited=$(( waited + 1 ))
    done
  fi
  while IFS= read -r report; do
    [ -n "$report" ] || continue
    copy="crash-$(basename "$report")"
    cp "$report" "$OUT/$copy"
    crash_reports+=("$copy")
  done <<< "$(new_reports)"
  [ ${#crash_reports[@]} -gt 0 ] || echo "run-diagnostics: macOS wrote no crash report in $REPORTS (waited ${waited}s)" >> "$LOG"
fi

{
  echo "Denice diagnostics on $OS ($RID)"
  echo "script: $NAME"
  echo "commit: $COMMIT"
  echo "exit: $exit_code"
  [ -z "$killed" ] || echo "killed: $killed"
  echo "recording: diagnostics-$OS.mp4, $size bytes"
  awk '/^(startup event=|browser load ms=|diagnostics (run|step) )/' "$LOG"
  awk '/^DENICE (diagnostics|recording|audio|could|kept)/' "$LOG"
  # The run's frame statistics: totals, each second's browser and recorded frames, and the recording's drop trace.
  awk '/^(Renderer: |Recording drop )/' "$LOG"
  # Production's end: how many services Denice disposed at shutdown, how many failed and how long it took.
  awk '/^shutdown disposed=/' "$LOG"
  [ ${#home_files[@]} -eq 0 ] || printf 'home file: %s\n' "${home_files[@]}"
  [ ${#crash_reports[@]} -eq 0 ] || printf 'crash report: %s\n' "${crash_reports[@]}"
  for kind in stall teardown; do
    for stacks in "$OUT/$kind"-sample-*s.txt "$OUT/$kind"-managed-*s.txt; do
      [ ! -f "$stacks" ] || echo "$kind stacks: $(basename "$stacks")"
    done
  done
  if [ ${#problems[@]} -eq 0 ]; then
    echo "RESULT: PASS"
  else
    printf 'problem: %s\n' "${problems[@]}"
    echo "RESULT: FAIL"
  fi
} > "$RESULT"
cat "$RESULT"
bash "$REPO_ROOT/eng/write-diagnostics-sidecar.sh" "$SIDECAR" "$OS" "$RID" "$REPO_ROOT" "$NAME" "$LAYOUT" "$VIDEO" \
  "$(sed -n 's/^RESULT: //p' "$RESULT")"
[ ${#problems[@]} -eq 0 ]
