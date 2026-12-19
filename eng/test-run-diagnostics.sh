#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Tests eng/run-diagnostics.sh's teardown evidence on macOS with a fake loader in a fake install layout, so no Denice runs:
#   1. A run whose teardown hangs: the fake's child says the run ended, then stays 4 s. At teardown marks 1 s and 2 s the
#      native and managed stacks are kept as teardown-sample-<s>s.txt and teardown-managed-<s>s.txt, every file the .txt
#      names is there and complete, and the log says how long after the run ended Denice ended, to a tenth of a second.
#   2. A run whose teardown is quick: no teardown stacks, and the log still says how long teardown took, under a second.
#   3. Stack tools still running when their wait is over are stopped: their unfinished files are removed, the log says
#      so, and the .txt names only finished files.
#
# Usage: eng/test-run-diagnostics.sh
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
passed=0
fail() { echo "test-run-diagnostics.sh: FAIL $*" >&2; exit 1; }
ok() { passed=$((passed + 1)); echo "test-run-diagnostics.sh: ok  $*"; }

# layout <name> <seconds the child stays after the run ended> [seconds the loader stays]: a fake layout whose loader
# starts a child (the versioned entry's stand-in) that prints a started run, its end, and stays; the loader waits for it,
# or with a stay of its own ends then, leaving the child running.
layout() {
  local dir="$work/$1/layout"
  mkdir -p "$dir/Denice.app/Contents/MacOS" "$dir/versions/0"
  cat > "$dir/Denice.app/Contents/MacOS/denice" <<EOF
#!/bin/bash
[ "\$1" = settings ] && exit 0
/bin/bash -c 'echo "DENICE interface: fake"; echo "diagnostics run state=Passed stage=\"Run ended\""; sleep $2' &
${3:+sleep $3; exit 0}
wait
EOF
  chmod +x "$dir/Denice.app/Contents/MacOS/denice"
  echo "$dir"
}

# run <name> <stay> [stack wait] [loader's stay]: runs the diagnostics step on the fake, with teardown marks 1 and 2 and
# no stall marks.
run() {
  local dir out
  dir="$(layout "$1" "$2" "${4:-}")"
  out="$work/$1/out"
  DENICE_DIAGNOSTICS_STALL_SAMPLES="" DENICE_DIAGNOSTICS_TEARDOWN_SAMPLES="1 2" DENICE_DIAGNOSTICS_STACK_WAIT="${3:-20}" GITHUB_SHA=test \
    bash "$here/run-diagnostics.sh" "$dir" osx-arm64 "$out" diagnostics/graphics-crash.yaml > /dev/null 2>&1 || true
  echo "$out"
}

out="$(run hung 4)"
for file in teardown-sample-1s.txt teardown-sample-2s.txt teardown-managed-1s.txt teardown-managed-2s.txt; do
  [ -s "$out/$file" ] || fail "a hung teardown kept no $file"
  grep -qxF "teardown stacks: $file" "$out/diagnostics-macos.txt" || fail "the .txt does not name $file"
done
grep -q "^Call graph:" "$out/teardown-sample-1s.txt" || fail "teardown-sample-1s.txt is not a finished sample"
ok "a hung teardown keeps native and managed stacks at each mark, and the .txt names them"
while IFS= read -r named; do
  [ -s "$out/$named" ] || fail "the .txt names $named, which is not there"
done < <(sed -n 's/^teardown stacks: //p; s/^stall stacks: //p' "$out/diagnostics-macos.txt")
ok "every stack file the .txt names is there"
grep -Eq '^run-diagnostics: Denice ended [3-5]\.[0-9] s after the run ended$' "$out/diagnostics-macos.log" \
  || fail "the log does not say the hung teardown took about 4 s: $(grep 'Denice ended' "$out/diagnostics-macos.log" || true)"
ok "the log says how long the hung teardown took"

out="$(run quick 0)"
ls "$out"/teardown-* > /dev/null 2>&1 && fail "a quick teardown kept teardown stacks"
grep -Eq '^run-diagnostics: Denice ended 0\.[0-9] s after the run ended$' "$out/diagnostics-macos.log" \
  || fail "the log does not say the quick teardown took under a second: $(grep 'Denice ended' "$out/diagnostics-macos.log" || true)"
ok "a quick teardown keeps no stacks, and the log says it took under a second"

# The loader ends at 2.3 s and its child stays: the 1 s mark's sample, 2 s from about 1 s on the living child, is still
# running when the wait of 0 s is over.
out="$(run stopped 5 0 2.3)"
grep -q '^run-diagnostics: teardown-sample-1s.txt was not finished 0 s after Denice ended; the tool was stopped and the file removed$' "$out/diagnostics-macos.log" \
  || fail "the unfinished sample was not stopped and named: $(grep 'run-diagnostics:' "$out/diagnostics-macos.log" || true)"
[ ! -e "$out/teardown-sample-1s.txt" ] || fail "the unfinished sample's file was kept"
grep -qxF "teardown stacks: teardown-sample-1s.txt" "$out/diagnostics-macos.txt" && fail "the .txt names the unfinished sample"
! pgrep -f "teardown-sample-1s.txt" > /dev/null || fail "the stopped sample is still running"
ok "a stack tool still running after its wait is stopped, its file removed and not named"

echo "test-run-diagnostics.sh: all $passed passed"
