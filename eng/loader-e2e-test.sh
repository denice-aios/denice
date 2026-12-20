#!/usr/bin/env bash
# End-to-end test of the Denice loader with real builds (rust/REQUIREMENTS.md E1). Runs on macOS, Linux and Windows
# (Git Bash). Each step uses the real loader, real versioned entries and real Denice Runtime:
#   1. install version A and run it through the loader: it starts and records that it started;
#   2. add a higher version B (as a finished download leaves it): the loader picks B, B replaces the older loader in
#      Tim's order (denice.ver, then denice.old, then rename), the old loader hands over at once, B runs, A is removed;
#   3. add a higher version C that cannot start: the loader marks C bad and falls back to B;
#   4. run again: C is never chosen again, and the previous loader file is gone.
# Each build's output is shown as it runs and kept in <work-dir>/<A|B>.log. Each build and each loader run has a time limit
# (BUILD_LIMIT, RUN_LIMIT): a part that runs over it is recorded while it is stuck, into <work-dir>/hang-<part>-*: every
# process (pid, parent, run time, command line), and for each process under the part its native stacks (macOS sample),
# its kernel wait (Linux) and, for .NET processes, its managed stacks (dotnet-stack, pinned in .config/dotnet-tools.json);
# then it is stopped with everything it started, and the test fails naming the part. A normal pass takes about 1 to 5 min.
# Usage: eng/loader-e2e-test.sh <rid> <work-dir> [<evidence-dir>]
#   <evidence-dir>  on exit, passed or failed, receives the builds' logs, the runs' error output and any hang records.
set -euo pipefail

RID="$1"
WORK="$2"
EVIDENCE="${3:-}"
BUILD_LIMIT=480 # seconds for one build of the install layout
RUN_LIMIT=60    # seconds for one run through the loader
REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
case "$RID" in win-*) EXE=".exe"; OS=windows ;; osx-*) EXE=""; OS=macos ;; *) EXE=""; OS=linux ;; esac
case "$RID" in osx-*) LOADER="Denice.app"; PROGRAM="Denice.app/Contents/MacOS/denice" ;; *) LOADER="denice$EXE"; PROGRAM="denice$EXE" ;; esac

# fd 3 is the test's own error output, so its failures and hang records are seen even where a run's errors go to a file.
exec 3>&2
fail() { echo "loader-e2e: FAIL: $*" >&3; exit 1; }
pass() { echo "loader-e2e: ok: $*"; }

# finished_within <seconds> <pid>...: waits until every one of the processes has ended; false if any still runs then.
finished_within() {
  local deadline=$(( SECONDS + $1 )) pid
  shift
  for pid in "$@"; do
    while kill -0 "$pid" 2> /dev/null; do
      [ "$SECONDS" -lt "$deadline" ] || return 1
      sleep 0.2
    done
  done
}
# The process id the system's process table uses: on Windows (Git Bash) the Windows one.
os_pid() { if [ "$OS" = windows ]; then cat "/proc/$1/winpid"; else echo "$1"; fi; }
# Every process, one per line: pid, parent pid, run time, command line.
process_table() {
  if [ "$OS" = windows ]; then
    powershell -NoProfile -Command '$now = Get-Date; Get-CimInstance Win32_Process | ForEach-Object {
      $age = if ($_.CreationDate) { ($now - $_.CreationDate).ToString("d\.hh\:mm\:ss") } else { "-" }
      $command = if ($_.CommandLine) { $_.CommandLine } else { $_.Name }
      "{0} {1} {2} {3}" -f $_.ProcessId, $_.ParentProcessId, $age, $command }'
  else
    ps -A -o pid=,ppid=,etime=,command=
  fi
}
# descendants <pid> < process_table: the pid of every process under <pid>.
descendants() {
  awk -v root="$1" '{ kids[$2] = kids[$2] " " $1 }
    END { n = split(kids[root], queue, " ")
          for (i = 1; i <= n; i++) { p = queue[i]; if (seen[p]++) continue; print p
                                     m = split(kids[p], k, " "); for (j = 1; j <= m; j++) queue[++n] = k[j] } }'
}
# Stops a process and every process under it.
stop_tree() {
  if [ "$OS" = windows ]; then
    [ ! -r "/proc/$1/winpid" ] || taskkill //T //F //PID "$(cat "/proc/$1/winpid")" > /dev/null 2>&1 || true
  else
    # shellcheck disable=SC2046 # one pid per word
    kill -9 $(process_table | descendants "$1") 2> /dev/null || true
  fi
  kill -9 "$1" 2> /dev/null || true
}
# record_stuck <part> <pid>: records what the part's processes are doing (see the header) into $WORK/hang-<part>-*.
record_stuck() {
  local dump="$WORK/hang-$1" root pid stuck tools=()
  root="$(os_pid "$2")"
  process_table > "$dump-processes.txt" 2>&1 || true
  stuck=" $(descendants "$root" < "$dump-processes.txt" | tr '\n' ' ')"
  {
    echo "loader-e2e: $1 ran over its time limit; its processes (pid, parent pid, run time, command line):"
    awk -v pids=" $root$stuck" 'index(pids, " " $1 " ")' "$dump-processes.txt"
  } >&3
  for pid in $stuck; do
    case "$OS" in
      macos) /usr/bin/sample "$pid" 3 -mayDie -file "$dump-sample-$pid.txt" > /dev/null 2>&1 & tools+=("$!") ;;
      linux) echo "$pid wchan=$(cat "/proc/$pid/wchan" 2>&1) $(grep '^State:' "/proc/$pid/status" 2>&1)" >> "$dump-kernel-wait.txt" ;;
    esac
  done
  # The managed stacks of every .NET process under the part: dotnet, and Denice's versioned entry, which hosts .NET.
  if (cd "$REPO_ROOT" && dotnet tool restore --tool-manifest .config/dotnet-tools.json) > "$dump-managed-restore.txt" 2>&1; then
    for pid in $(awk -v pids="$stuck" 'index(pids, " " $1 " ") && /dotnet|denice-v/ { print $1 }' "$dump-processes.txt"); do
      (cd "$REPO_ROOT" && exec dotnet tool run dotnet-stack report -p "$pid") > "$dump-managed-$pid.txt" 2>&1 & tools+=("$!")
    done
  fi
  if ! finished_within 60 ${tools[@]+"${tools[@]}"}; then
    echo "loader-e2e: a stack tool was still running 60 s later and was stopped; its file may be incomplete" >&3
    for pid in "${tools[@]}"; do stop_tree "$pid"; done
  fi
  echo "loader-e2e: the processes and their stacks are in $WORK: $(cd "$WORK" && echo "hang-$1"-*)" >&3
}
# limited <seconds> <part> <command...>: runs the command; past the time limit, records it, stops it and fails naming it.
limited() {
  local limit="$1" part="$2" pid
  shift 2
  "$@" 3>&- &
  pid=$!
  if ! finished_within "$limit" "$pid"; then
    record_stuck "$part" "$pid"
    stop_tree "$pid"
    fail "$part ran over its time limit of $limit s"
  fi
  wait "$pid"
}
# The commit's height and hash: the job's (DENICE_HEIGHT, DENICE_HASH from the CI version job), otherwise computed. A is
# built at that height and B at the next one, so B is genuinely newer than A (the same commit always computes the same
# version); eng/compute-build-id.sh makes each version from its height and hash on the dev channel.
if [ -z "${DENICE_HEIGHT:-}" ] || [ -z "${DENICE_HASH:-}" ]; then
  id="$(GITHUB_OUTPUT='' "$REPO_ROOT/eng/compute-build-id.sh" dev)"
  DENICE_HEIGHT="$(sed -n 's/^height=//p' <<< "$id")"; DENICE_HASH="$(sed -n 's/^hash=//p' <<< "$id")"
fi
HEIGHT="$DENICE_HEIGHT"; HASH="$DENICE_HASH"
unset DENICE_HEIGHT DENICE_PATCH DENICE_HASH DENICE_CHANNEL DENICE_TAG DENICE_VERSION
build_layout() { # build_layout <out> <height>: its output shown as it runs and kept in <out>.log
  DENICE_HEIGHT="$2" DENICE_HASH="$HASH" "$REPO_ROOT/eng/build-install-layout.sh" "$RID" "$1" dev 2>&1 | tee "$1.log"
}
build() { # build <out> <height>  -> prints the version it built
  limited "$BUILD_LIMIT" "build-$(basename "$1")" build_layout "$@" >&3 || fail "the build of $1 (its output is above and in $1.log)"
  sed -n 's/^version=//p' "$1.log" | tail -1
}
semver_of_run() { sed -n 's/^SemVer: //p' <<< "$1" | tr -d '\r'; }
hash_of() { sha256sum "$1" 2>/dev/null | cut -d' ' -f1 || shasum -a 256 "$1" | cut -d' ' -f1; }

rm -rf "$WORK"
mkdir -p "$WORK"
keep_evidence() { mkdir -p "$EVIDENCE" && cp "$WORK"/*.log "$WORK"/*.err "$WORK"/hang-* "$EVIDENCE/" 2> /dev/null || true; }
[ -z "$EVIDENCE" ] || trap keep_evidence EXIT
# The loader lives in INSTALL; the versions live in VROOT. On macOS they differ (pkg-494745156d56 macos-versions:
# "Application Support"), under a temporary HOME so the real one is never touched.
INSTALL="$WORK/install"
TEST_HOME="$WORK/home"
TEST_LOCALAPPDATA="$WORK/localappdata"
case "$RID" in osx-*) VROOT="$TEST_HOME/Library/Application Support/Denice" ;; *) VROOT="$INSTALL" ;; esac
# Denice runs with the temporary home (and Windows' per-user data folder), with its background update check switched off
# through its own Settings, so the test never reaches the network.
for settings in "$TEST_HOME/Library/Application Support/Denice" "$TEST_HOME/.config/denice" "$TEST_LOCALAPPDATA/Denice"; do
  mkdir -p "$settings" && printf 'updates.enabled: false\n' > "$settings/settings.yaml"
done
run_denice() { HOME="$TEST_HOME" LOCALAPPDATA="$TEST_LOCALAPPDATA" "$INSTALL/$PROGRAM" "$@"; }
install_from() { # install_from <layout>: the loader into INSTALL, its versions into VROOT
  mkdir -p "$INSTALL" "$VROOT/versions"
  cp -R "$1/$LOADER" "$INSTALL/"
  cp -R "$1/versions/." "$VROOT/versions/"
}

# 1. Version A.
A=$(build "$WORK/A" "$HEIGHT")
install_from "$WORK/A"
out=$(limited "$RUN_LIMIT" run-1-A run_denice version) || fail "A did not run"
[ "$(semver_of_run "$out")" = "$A" ] || fail "expected A ($A), got: $out"
[ -f "$VROOT/versions/$A/.started" ] || fail "A did not record that it started"
pass "1: the loader started A ($A) and A recorded that it started"

# 2. Version B arrives (the next height, so its version is higher).
B=$(build "$WORK/B" "$(( HEIGHT + 1 ))")
cp -R "$WORK/B/versions/$B" "$VROOT/versions/$B"
out=$(limited "$RUN_LIMIT" run-2-B run_denice version) || fail "B did not run"
[ "$(semver_of_run "$out")" = "$B" ] || fail "expected B ($B), got: $out"
[ "$(hash_of "$INSTALL/$PROGRAM")" = "$(hash_of "$WORK/B/$PROGRAM")" ] || fail "the loader was not replaced by B's loader"
[ ! -e "$INSTALL/$LOADER.ver" ] || fail "$LOADER.ver was left behind"
[ ! -e "$VROOT/versions/$A" ] || fail "A was not removed after B started"
pass "2: B ($B) replaced the loader, the new loader took over at once, B ran, A was removed"

# 3. Version C cannot start (its Denice Runtime is missing).
C="${B%%+*}"; C="${C%%-*}"; C="${C%.*}.$(( ${C##*.} + 1 ))-pre-release+0000000"
cp -R "$VROOT/versions/$B" "$VROOT/versions/$C"
rm -f "$VROOT/versions/$C/.started" "$VROOT/versions/$C/Denice.Runtime.dll"
mv "$VROOT/versions/$C/denice-v$B-$RID$EXE" "$VROOT/versions/$C/denice-v$C-$RID$EXE"
out=$(limited "$RUN_LIMIT" run-3-fallback run_denice version 2> "$WORK/fallback.err") || fail "the fallback run failed"
[ "$(semver_of_run "$out")" = "$B" ] || fail "expected the fallback to B, got: $out"
[ -f "$VROOT/versions/$C/.bad" ] || fail "C was not marked bad"
grep -q "failed to start" "$WORK/fallback.err" || fail "the fallback was not reported"
pass "3: C ($C) failed to start, was marked bad, and the loader fell back to B"

# 4. Again: C is skipped, B runs, and the previous loader is gone.
out=$(limited "$RUN_LIMIT" run-4-again run_denice version 2> "$WORK/again.err") || fail "the run after the fallback failed"
[ "$(semver_of_run "$out")" = "$B" ] || fail "expected B again, got: $out"
! grep -q "failed to start" "$WORK/again.err" || fail "C was tried again"
[ ! -e "$INSTALL/$LOADER.old" ] || fail "$LOADER.old was not deleted"
pass "4: C is never chosen again; $LOADER.old is gone"
echo "loader-e2e: all steps passed on $RID"
