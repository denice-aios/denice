#!/usr/bin/env bash
# THROWAWAY (branch mp-proof, never merged): the multi-process proof on the Mac CI runner. Runs the real diagnostics run
# (eng/run-diagnostics.sh: the real loader, the version copied into a throwaway home, recording, crash reports kept) N times for each layout, alternating
# multi-process (mp) and single-process (sp), sampling every Denice process (ps) every 2 s; then K multi-process runs in
# which one page (renderer) process is killed 3 s after Denice's interface is up.
# Usage: eng/mp-proof/mac-proof.sh <N> <K> <out-dir>   (layouts in layouts/mp and layouts/sp)
set -uo pipefail
N=$1 K=$2 OUT=$3
mkdir -p "$OUT"
ROOT="$(pwd)"
SUMMARY="$OUT/runs.tsv"
printf 'mode\trun\texit\tresult\tready_ms\tpeak_rss_mb\tprocesses\tkilled\trecording\tcrash_reports\n' > "$SUMMARY"

# sample <layout> <log> <file> <kill: yes|no>: every 2 s, each process under the layout; optionally kills one renderer.
sample() {
  local layout=$1 log=$2 file=$3 kill=$4 t0 now pid=""
  t0=$(date +%s)
  while :; do
    now=$(( $(date +%s) - t0 ))
    ps -axo pid=,ppid=,rss=,command= | grep -e "$layout/" -e "Application Support/Denice/versions/" | grep -v -e grep -e mac-proof.sh | sed "s/^/$now /" >> "$file"
    if [ "$kill" = yes ] && [ -z "$pid" ] && [ -f "$log" ] && grep -q '^DENICE interface:' "$log"; then
      sleep 3
      pid=$(ps -axo pid=,command= | grep "Application Support/Denice/versions/" | grep -e '--type=renderer' | grep -v grep | head -1 | awk '{print $1}')
      if [ -n "$pid" ]; then
        ps -o command= -p "$pid" | sed "s/^/KILLED $pid at $(( $(date +%s) - t0 ))s: /" >> "$file"
        kill -9 "$pid"
      else
        pid=none; echo "KILLED none: no renderer found" >> "$file"
      fi
    fi
    sleep 2
  done
}

# one <mode> <run> <kill>: one diagnostics run with the sampler beside it, then one summary row.
one() {
  local mode=$1 run=$2 kill=$3 dir code sampler
  dir="$OUT/$mode-$run"; mkdir -p "$dir"
  sample "$ROOT/layouts/$mode" "$dir/diagnostics-macos.log" "$dir/ps.txt" "$kill" &
  sampler=$!
  bash eng/run-diagnostics.sh "layouts/$mode" osx-arm64 "$dir" > "$dir/run.out" 2>&1
  code=$?
  kill "$sampler" 2> /dev/null; wait "$sampler" 2> /dev/null
  rm -f "$dir/diagnostics-macos.mp4"
  local exit result ready peak procs killed rec crashes
  exit=$(sed -n 's/^exit: //p' "$dir/diagnostics-macos.txt" 2> /dev/null); exit=${exit:-script$code}
  result=$(sed -n 's/^RESULT: //p' "$dir/diagnostics-macos.txt" 2> /dev/null)
  ready=$(sed -n 's/^startup event=ready ms=//p' "$dir/diagnostics-macos.log" 2> /dev/null | head -1)
  # Peak of the summed resident memory of every process under the layout at one sample.
  peak=$(awk '$1 ~ /^[0-9]+$/ && NF > 4 { s[$1] += $4 } END { m = 0; for (t in s) if (s[t] > m) m = s[t]; printf "%.0f", m / 1024 }' "$dir/ps.txt")
  # The kinds of process seen (program name and --type), each with how many distinct processes of it ran.
  procs=$(awk '$1 ~ /^[0-9]+$/ && NF > 4 { line = $0; sub(/^[0-9]+ +[0-9]+ +[0-9]+ +[0-9]+ +/, "", line); cmd = line
    k = index(cmd, " --"); if (k) cmd = substr(cmd, 1, k - 1); n = cmd; sub(/.*\//, "", n); t = "main"
    if (match(line, /--type=[^ ]+/)) t = substr(line, RSTART + 7, RLENGTH - 7)
    if (match(line, /--utility-sub-type=[^ ]+/)) t = t ":" substr(line, RSTART + 19, RLENGTH - 19)
    print $2 "\t" n "[" t "]" }' "$dir/ps.txt" | sort -u | cut -f2 | sort | uniq -c | awk '{ c = $1; $1 = ""; sub(/^ /, ""); print $0 "x" c }' | paste -sd, -)
  killed=$(grep -c '^KILLED [0-9]' "$dir/ps.txt")
  rec=$(grep -ohE 'recording failed[^.]*|AVFoundationErrorDomain -?[0-9]+' "$dir/diagnostics-macos.log" | head -2 | paste -sd';' -)
  crashes=$(sed -n 's/^crash report: //p' "$dir/diagnostics-macos.txt" | paste -sd, -)
  printf '%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\t%s\n' "$mode" "$run" "$exit" "$result" "${ready:-}" "$peak" "$procs" "$killed" "${rec:-ok}" "${crashes:-}" >> "$SUMMARY"
  tail -1 "$SUMMARY"
}

for run in $(seq 1 "$N"); do
  one mp "$run" no
  one sp "$run" no
done
for run in $(seq 1 "$K"); do
  one mp "kill$run" yes
done

{
  echo "## Multi-process proof (Mac, osx-arm64)"
  for mode in mp sp; do
    awk -F'\t' -v m="$mode" 'NR > 1 && $1 == m && $2 !~ /^kill/ {
      n++; if ($3 == 0) ok++; if ($3 == 139) c139++; if ($4 == "PASS") pass++; if ($9 != "ok") recfail++
      if ($5 != "") { r += $5; rn++ }; p += $6
    } END { printf "%s: runs %d, exit 0 %d, exit 139 %d, PASS %d, recording failed %d, mean ready %.0f ms, mean peak memory %.0f MB\n", m, n, ok, c139, pass, recfail, (rn ? r / rn : 0), (n ? p / n : 0) }' "$SUMMARY"
  done
  awk -F'\t' 'NR > 1 && $2 ~ /^kill/ { printf "renderer killed (%s): killed %s, exit %s, %s, recording %s\n", $2, $8, $3, $4, $9 }' "$SUMMARY"
  echo
  echo "Every run: runs.tsv in the artifact."
} | tee "$OUT/summary.md"
