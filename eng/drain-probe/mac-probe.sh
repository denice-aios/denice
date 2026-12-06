#!/usr/bin/env bash
# THROWAWAY (branch probe/cef-drain, no pull request, never merged): the #189 shutdown-crash probe on the CI Mac. Runs the
# real diagnostics run (eng/run-diagnostics.sh: the real loader, recording, crash reports kept) N times for each layout,
# alternating the fix (layouts/fix) and working (layouts/base), and writes one row per run.
# Usage: eng/drain-probe/mac-probe.sh <N> <out-dir>
set -uo pipefail
N=$1 OUT=$2
mkdir -p "$OUT"
SUMMARY="$OUT/runs.tsv"
printf 'mode\trun\texit\tresult\tcrash_reports\tcrash_signature\n' > "$SUMMARY"

one() {
  local mode=$1 run=$2 dir code exit result crashes sig f
  dir="$OUT/$mode-$run"; mkdir -p "$dir"
  bash eng/run-diagnostics.sh "layouts/$mode" osx-arm64 "$dir" > "$dir/run.out" 2>&1
  code=$?
  rm -f "$dir/diagnostics-macos.mp4"
  exit=$(sed -n 's/^exit: //p' "$dir/diagnostics-macos.txt" 2> /dev/null); exit=${exit:-script$code}
  result=$(sed -n 's/^RESULT: //p' "$dir/diagnostics-macos.txt" 2> /dev/null)
  crashes=$(sed -n 's/^crash report: //p' "$dir/diagnostics-macos.txt" | paste -sd, -)
  sig=""
  for f in "$dir"/crash-*.ips; do
    [ -f "$f" ] || continue
    sig+=$(python3 -I - "$f" <<'PY'
import json, sys
j = json.loads(open(sys.argv[1]).read().split('\n', 1)[1])
t = j['threads'][j.get('faultingThread', 0)]
e = j.get('exception', {})
print(f"{e.get('signal')} {(e.get('subtype') or '')[:40]} in {t.get('name') or t.get('queue') or '?'}", end=';')
PY
)
  done
  printf '%s\t%s\t%s\t%s\t%s\t%s\n' "$mode" "$run" "$exit" "$result" "${crashes:-}" "$sig" >> "$SUMMARY"
  tail -1 "$SUMMARY"
}

for run in $(seq 1 "$N"); do
  one fix "$run"
  one base "$run"
done

{
  echo "## #189 shutdown-crash probe (Mac, osx-arm64)"
  for mode in fix base; do
    awk -F'\t' -v m="$mode" 'NR > 1 && $1 == m {
      n++; if ($3 == 0) ok++; if ($3 == 139) c139++; if ($4 == "PASS") pass++; if ($6 ~ /InProcGpuThread/) gpu++
    } END { printf "%s: runs %d, exit 0 %d, exit 139 %d (in Chrome_InProcGpuThread %d), PASS %d\n", m, n, ok, c139, gpu, pass }' "$SUMMARY"
  done
  echo
  echo "Every run: runs.tsv in the artifact."
} | tee "$OUT/summary.md"
