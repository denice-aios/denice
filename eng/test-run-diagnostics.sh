#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Tests eng/run-diagnostics.sh's teardown evidence on macOS with a fake loader in a fake install layout. The loader's child,
# the versioned entry's stand-in, is a real .NET program built here, so its managed stacks are real; no Denice runs.
#   1. A run whose teardown hangs: the child says the run ended, then stays 8 s in HoldTheTeardown. At teardown marks 1 s
#      and 2 s its native and managed stacks are kept (the managed ones show HoldTheTeardown), every file the .txt names
#      is there, and the log says how long after the run ended Denice ended, to a tenth of a second.
#   2. A run whose teardown is quick: no teardown stacks, and the log still says how long teardown took, under a second.
#   3. A stack tool still running when its wait is over is stopped with all it started: the child serves a diagnostics
#      socket and never answers, so the real dotnet-stack waits on it for good. Its unfinished files are removed, the log
#      says so, the .txt names only finished files, and no dotnet-stack is left running, dotnet tool run's own child
#      (dotnet-stack.dll) included.
#   4. A stack tool that fails (dotnet-stack on a child that is not .NET) leaves no file and is not named as stacks; the
#      log says it failed.
#
# Usage: eng/test-run-diagnostics.sh
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
# Ends any child a case stopped, then removes the work folder.
finish() {
  local held
  for held in $(cat "$work"/*/held 2> /dev/null); do
    kill -CONT "$held" 2> /dev/null || true
    kill -9 "$held" 2> /dev/null || true
  done
  rm -rf "$work"
}
trap finish EXIT
passed=0
fail() { echo "test-run-diagnostics.sh: FAIL $*" >&2; exit 1; }
ok() { passed=$((passed + 1)); echo "test-run-diagnostics.sh: ok  $*"; }

# The child: a .NET program that waits the seconds it is given in a method its managed stack names.
mkdir -p "$work/hold"
cat > "$work/hold/hold.csproj" <<'EOF'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
EOF
cat > "$work/hold/Program.cs" <<'EOF'
internal static class Program
{
    private static void Main(string[] args) => HoldTheTeardown(double.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture));

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static void HoldTheTeardown(double seconds) => System.Threading.Thread.Sleep(System.TimeSpan.FromSeconds(seconds));
}
EOF
dotnet build "$work/hold/hold.csproj" -c Release -o "$work/hold/out" -nologo -v q > "$work/hold/build.log" 2>&1 \
  || { cat "$work/hold/build.log" >&2; fail "the .NET child could not be built"; }
child="$work/hold/out/hold.dll"

# The mute child: it serves a .NET diagnostics socket under its own id, as a .NET process does, and never answers on it,
# so the real dotnet-stack waits on it for good. (A stopped .NET process refuses the connection and one that has ended
# fails dotnet-stack at once, so neither keeps it waiting.) It prints the started run and its end itself, only once the
# socket listens, so no teardown mark comes before dotnet-stack can reach it; given the loader's fifo and stay, it lets
# the loader end that long after the run's end by writing to the fifo.
cat > "$work/mute.py" <<'EOF'
import os, socket, sys, tempfile, time
path = os.path.join(tempfile.gettempdir(), f"dotnet-diagnostic-{os.getpid()}-0-socket")
server = socket.socket(socket.AF_UNIX)
server.bind(path)
server.listen(8)
server.settimeout(0.2)
print("DENICE interface: fake")
print('diagnostics run state=Passed stage="Run ended"', flush=True)
fifo, release = (sys.argv[2], time.time() + float(sys.argv[3])) if len(sys.argv) > 3 else (None, None)
held = []
try:
    end = time.time() + float(sys.argv[1])
    while time.time() < end:
        if fifo is not None and time.time() >= release:
            with open(fifo, "w") as loader:
                loader.write("stay over\n")
            fifo = None
        try:
            held.append(server.accept()[0])
        except socket.timeout:
            pass
finally:
    os.unlink(path)
EOF

# layout <name> <seconds the child stays after the run ended> [seconds the loader stays] [child command] [held]: a fake
# layout whose loader starts the child, which prints a
# started run and its end, then holds (the .NET child, or the command given); the loader waits for it, or with a stay of
# its own ends then, leaving the child running. With held, the loader notes the child's id for the cleanup to end it.
# With a stay the child is the mute child, which prints the run's lines itself and tells the loader through a fifo when
# the stay after the run's end is over; the loader waits on it with the shell's own read, so the child is its only child.
layout() {
  local dir="$work/$1/layout" announce='echo "DENICE interface: fake"; echo "diagnostics run state=Passed stage=\"Run ended\""; ' stay=""
  mkdir -p "$dir/Denice.app/Contents/MacOS" "$dir/versions/0"
  if [ -n "${3:-}" ]; then
    mkfifo "$work/$1/stay"
    announce=""
    stay=" $work/$1/stay $3"
  fi
  cat > "$dir/Denice.app/Contents/MacOS/denice" <<EOF
#!/bin/bash
/bin/bash -c '${announce}exec ${4:-dotnet "$child"} $2$stay' &
${5:+echo \$! > "$work/$1/held"}
${3:+read -r < "$work/$1/stay"; exit 0}
wait
EOF
  chmod +x "$dir/Denice.app/Contents/MacOS/denice"
  echo "$dir"
}

# run <name> <stay> [stack wait] [loader's stay] [child command] [held]: runs the diagnostics step on the fake,
# with teardown marks 1 and 2 and no stall marks.
run() {
  local dir out
  dir="$(layout "$1" "$2" "${4:-}" "${5:-}" "${6:-}")"
  out="$work/$1/out"
  DENICE_DIAGNOSTICS_STALL_SAMPLES="" DENICE_DIAGNOSTICS_TEARDOWN_SAMPLES="1 2" DENICE_DIAGNOSTICS_STACK_WAIT="${3:-20}" GITHUB_SHA=test \
    bash "$here/run-diagnostics.sh" "$dir" osx-arm64 "$out" diagnostics/graphics-crash.yaml > /dev/null 2>&1 || true
  echo "$out"
}

# no_tool_left <case>: no stack tool the step started is still running.
no_tool_left() {
  ! pgrep -f "dotnet-stack(\.dll)? report" > /dev/null || fail "$1: a dotnet-stack is still running: $(pgrep -fl "dotnet-stack(\.dll)? report")"
  ! pgrep -f "sample .*teardown-sample" > /dev/null || fail "$1: a sample is still running"
}

out="$(run hung 8)"
for file in teardown-sample-1s.txt teardown-sample-2s.txt teardown-managed-1s.txt teardown-managed-2s.txt; do
  [ -s "$out/$file" ] || fail "a hung teardown kept no $file: $(grep 'run-diagnostics:' "$out/diagnostics-macos.log" || true)"
  grep -qxF "teardown stacks: $file" "$out/diagnostics-macos.txt" || fail "the .txt does not name $file"
done
grep -q "^Call graph:" "$out/teardown-sample-1s.txt" || fail "teardown-sample-1s.txt is not a finished sample"
grep -q "HoldTheTeardown" "$out/teardown-managed-1s.txt" || fail "teardown-managed-1s.txt does not show the child's managed frame: $(head -5 "$out/teardown-managed-1s.txt")"
ok "a hung teardown keeps native stacks and real managed stacks at each mark, and the .txt names them"
while IFS= read -r named; do
  [ -s "$out/$named" ] || fail "the .txt names $named, which is not there"
done < <(sed -n 's/^teardown stacks: //p; s/^stall stacks: //p' "$out/diagnostics-macos.txt")
ok "every stack file the .txt names is there"
grep -Eq '^run-diagnostics: Denice ended [7-9]\.[0-9] s after the run ended$' "$out/diagnostics-macos.log" \
  || fail "the log does not say the hung teardown took about 8 s: $(grep 'Denice ended' "$out/diagnostics-macos.log" || true)"
ok "the log says how long the hung teardown took"
no_tool_left "the hung teardown"

out="$(run quick 0)"
ls "$out"/teardown-* > /dev/null 2>&1 && fail "a quick teardown kept teardown stacks"
grep -Eq '^run-diagnostics: Denice ended 0\.[0-9] s after the run ended$' "$out/diagnostics-macos.log" \
  || fail "the log does not say the quick teardown took under a second: $(grep 'Denice ended' "$out/diagnostics-macos.log" || true)"
ok "a quick teardown keeps no stacks, and the log says it took under a second"

# The mute child stays and the loader ends 2.3 s after the run ended: at each mark dotnet-stack waits on the child, and the 1 s mark's
# sample, 2 s long, is still running, when the wait of 0 s is over (the loader ends before the 2 s mark).
out="$(run stopped 30 0 2.3 "python3 -I $work/mute.py" held)"
for file in teardown-managed-1s.txt teardown-sample-1s.txt; do
  grep -q "^run-diagnostics: $file was not finished 0 s after Denice ended; the tool was stopped and the file removed$" "$out/diagnostics-macos.log" \
    || fail "the unfinished $file was not stopped and named: $(grep 'run-diagnostics:' "$out/diagnostics-macos.log" || true)"
  [ ! -e "$out/$file" ] || fail "the unfinished $file was kept"
  grep -qxF "teardown stacks: $file" "$out/diagnostics-macos.txt" && fail "the .txt names the unfinished $file"
done
no_tool_left "the stopped tools"
ok "a stack tool still running after its wait is stopped with all it started, its file removed and not named"

out="$(run native 8 20 "" sleep)"
grep -q '^run-diagnostics: the tool writing teardown-managed-1s.txt ended in failure: ' "$out/diagnostics-macos.log" \
  || fail "the failed dotnet-stack was not named in the log: $(grep 'run-diagnostics:' "$out/diagnostics-macos.log" || true)"
[ ! -e "$out/teardown-managed-1s.txt" ] || fail "the failed tool's file was kept"
grep -q "teardown stacks: teardown-managed" "$out/diagnostics-macos.txt" && fail "the .txt names a failed tool's file as stacks"
[ -s "$out/teardown-sample-1s.txt" ] || fail "the native stacks were not kept beside the failed managed ones"
no_tool_left "the failed tool"
ok "a failed stack tool leaves no file, is not named as stacks, and the log says it failed"

echo "test-run-diagnostics.sh: all $passed passed"
