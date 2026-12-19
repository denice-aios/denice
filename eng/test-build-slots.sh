#!/usr/bin/env bash
# The build slots end to end (eng/build-slots/build-slots.targets), with real builds on this machine's OS (macOS, Linux,
# or Windows under Git Bash), in a scratch slot folder with count 1, so the machine's own slots are never touched:
#   1. Two builds at once: the first takes the slot; the second says "Waiting for a build slot (1 in use)", does not
#      finish while the first holds the slot, and takes it and finishes once the first exits.
#   2. A build started by a build (the first build's own `dotnet msbuild`) runs inside its slot and does not hang.
#   3. A killed holder frees its slot: the waiting build takes it and finishes.
# Each fixture build holds until the test creates its gate file, so the order never depends on how fast a build is.
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
pids=()
cleanup() {
  local pid
  for pid in "${pids[@]}"; do kill "$pid" 2> /dev/null || true; done
  rm -rf "$work"
}
trap cleanup EXIT
fail() { echo "test-build-slots.sh: FAIL $*" >&2; for log in "$work"/*.log; do echo "--- $log" >&2; cat "$log" >&2; done; exit 1; }
ok() { echo "test-build-slots.sh: ok  $*"; }

windows=false
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) windows=true ;; esac
# A path as the build (a native program) reads it.
native() { if $windows; then cygpath -w "$1"; else printf '%s\n' "$1"; fi; }

# The scratch slot folder, where build-slots.targets looks for it on this OS, with count 1.
if $windows; then
  export LOCALAPPDATA; LOCALAPPDATA="$(native "$work/state")"
  slots="$work/state/Denice/build-slots"
else
  export XDG_STATE_HOME="$work/state"
  slots="$work/state/denice/build-slots"
fi
mkdir -p "$slots"
echo 1 > "$slots/count"

# The fixtures: hold.proj takes a slot, optionally runs inner.proj in a `dotnet msbuild` of its own, and holds until its
# gate file exists; inner.proj takes a slot (or runs inside its parent's) and says so.
fixture="$work/fixture"
mkdir -p "$fixture"
cp "$repo/global.json" "$fixture/"
targets="$(native "$repo/eng/build-slots/build-slots.targets")"
cat > "$fixture/inner.proj" <<EOF
<Project DefaultTargets="Inner">
  <Import Project="$targets" />
  <Target Name="Inner"><Message Importance="high" Text="INNER BUILD RAN" /></Target>
</Project>
EOF
cat > "$fixture/hold.proj" <<EOF
<Project DefaultTargets="Hold">
  <Import Project="$targets" />
  <UsingTask TaskName="WaitForGate" TaskFactory="RoslynCodeTaskFactory" AssemblyFile="\$(MSBuildToolsPath)/Microsoft.Build.Tasks.Core.dll">
    <ParameterGroup><Gate ParameterType="System.String" Required="true" /></ParameterGroup>
    <Task><Code Type="Fragment" Language="cs"><![CDATA[
      while (!System.IO.File.Exists(Gate)) { System.Threading.Thread.Sleep(100); }
    ]]></Code></Task>
  </UsingTask>
  <Target Name="Hold">
    <Exec Condition="'\$(Nested)' == 'true'" Command="&quot;\$(DOTNET_HOST_PATH)&quot; msbuild &quot;\$(MSBuildThisFileDirectory)inner.proj&quot; -nologo -v:n" />
    <Message Importance="high" Text="HOLDING" />
    <WaitForGate Gate="\$(Gate)" />
    <Message Importance="high" Text="RELEASED" />
  </Target>
</Project>
EOF

# build <name> [msbuild args...]: starts `dotnet msbuild hold.proj` in the background, its log in <name>.log.
build() {
  local name="$1"
  shift
  (cd "$fixture" && exec dotnet msbuild hold.proj -nologo -v:n "-p:Gate=$(native "$work/$name.gate")" "$@") > "$work/$name.log" 2>&1 &
  pids+=("$!")
  eval "${name}_pid=$!"
}
# until_seen <name> <text>: waits up to 3 minutes for <text> in <name>.log.
until_seen() {
  local tries=0
  until grep -qF "$2" "$work/$1.log" 2> /dev/null; do
    tries=$((tries + 1))
    [ "$tries" -le 1800 ] || fail "$1 never printed '$2'"
    sleep 0.1
  done
}
# finished <name>: waits up to 3 minutes for <name>'s build to exit, and requires exit 0.
finished() {
  local pid code=0
  pid="$(eval "echo \$${1}_pid")"
  wait "$pid" || code=$?
  [ "$code" -eq 0 ] || fail "$1 exited $code"
}
running() { kill -0 "$(eval "echo \$${1}_pid")" 2> /dev/null; }
slot_holder() { tr -d '[:space:]' < "$slots/slot-0.pid"; }

# 1 and 2. first holds the slot and runs a nested build first; second waits until first exits.
build first -p:Nested=true
until_seen first "Build slot 0 taken"
until_seen first "INNER BUILD RAN"
until_seen first "HOLDING"
grep -qF "Build started by a build: it runs inside that build's slot." "$work/first.log" \
  || fail "the nested build did not run inside its parent's slot"
ok "a build started by a build runs inside its slot and does not hang"
touch "$work/second.gate"
build second
until_seen second "Waiting for a build slot (1 in use)"
running second || fail "second finished while first held the only slot"
grep -qF "Build slot 0 taken" "$work/second.log" && fail "second took the slot first holds"
touch "$work/first.gate"
finished first
finished second
grep -qF "Build slot 0 taken" "$work/second.log" || fail "second never took the slot"
ok "with one slot, a second build waits, then takes the slot once the first exits"

# 3. A killed holder frees its slot.
build holder
until_seen holder "HOLDING"
touch "$work/waiter.gate"
build waiter
until_seen waiter "Waiting for a build slot (1 in use)"
victim="$(slot_holder)"
if $windows; then taskkill //F //PID "$victim" > /dev/null; else kill -9 "$victim"; fi
finished waiter
grep -qF "Build slot 0 taken" "$work/waiter.log" || fail "the waiting build never took the killed holder's slot"
ok "killing the build that holds the slot frees it: the waiting build takes it and finishes"
echo "test-build-slots.sh: PASS"
