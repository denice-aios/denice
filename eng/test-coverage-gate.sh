#!/usr/bin/env bash
# Tests eng/coverage-gate.sh's coverage record (--json, coverage-<rid>.json) on fixtures (eng/fixtures/coverage-record),
# in a repository of its own: the gate, the real .runsettings, two test projects and, where a case needs it, the build's
# categories file. ReportGenerator is the one stand-in: a fake `dotnet` writes the fixture Summary.json for the report set
# the gate asks for (ordinary, or merged with the hardware coverage); everything else is the gate's own code.
#   1. linux-arm64, ordinary reports only, one set below its floor and Linux.Native NOT COUNTED: the gate's lines are
#      byte for byte the fixture's (they were made by the gate before the record existed) and it exits 1; the record
#      holds every module with the numbers, floor and result the gate printed, the counted total the gate prints,
#      Denice.Abstractions under not-instrumented, Denice.Analyzers under excluded, the reused project's origin and the
#      run that wrote it.
#   2. linux-x64 with the same-tree GPU run's hardware coverage: the per-OS assemblies carry the merged numbers, the
#      aggregate the ordinary ones, and the record carries the hardware binding.
#   3. Without the build's categories file, not-instrumented is null (unknown), never an empty list.
#   4. Without --json the gate writes no record and prints the same lines.
#
# Usage: eng/test-coverage-gate.sh
set -euo pipefail
# The gate's output is compared line for line: a shell start-up file (BASH_ENV) must not print into it.
unset BASH_ENV

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
fixtures="$here/fixtures/coverage-record"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
passed=0
fail() { echo "test-coverage-gate.sh: FAIL $*" >&2; exit 1; }
ok() { passed=$((passed + 1)); echo "test-coverage-gate.sh: ok  $*"; }

# ReportGenerator's stand-in. `tool restore` does nothing; `tool run reportgenerator ... -targetdir:<dir>` writes
# $SUMMARIES/<basename of dir>.json as <dir>/Summary.json.
mkdir -p "$work/bin"
cat > "$work/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
[ "$1 $2" = "tool restore" ] && exit 0
[ "$1 $2 $3" = "tool run reportgenerator" ] || { echo "fake dotnet: unexpected arguments: $*" >&2; exit 2; }
for arg in "$@"; do case "$arg" in -targetdir:*) dir="${arg#-targetdir:}" ;; esac; done
mkdir -p "$dir"
cp "$SUMMARIES/$(basename "$dir").json" "$dir/Summary.json"
EOF
chmod +x "$work/bin/dotnet"

# make_repo <dir> <categories: yes|no>: the gate's repository, committed so it has a source tree.
make_repo() {
  local repo="$1" project
  mkdir -p "$repo/eng"
  cp "$here/coverage-gate.sh" "$here/coverage_record.py" "$here/ledger-history.py" "$repo/eng/"
  cp "$here/../.runsettings" "$repo/"
  for project in Denice.Tests Denice.CrossPlatform.Tests; do
    mkdir -p "$repo/tests/$project" && : > "$repo/tests/$project/$project.csproj"
  done
  if [ "$2" = yes ]; then mkdir -p "$repo/eng/obj" && cp "$fixtures/binary-categories.yaml" "$repo/eng/obj/"; fi
  git -C "$repo" init -q
  git -C "$repo" add -A
  git -C "$repo" -c user.name=test -c user.email=test@example.invalid commit -qm fixture
}

# reports <dir> <rid>: each test project's current report, vstest's In/ copy and an older run (both skipped by the
# gate); Denice.Tests' results were restored from another run, so they carry origin.json.
reports() {
  local dir="$1/TestResults/$2" project
  for project in Denice.Tests Denice.CrossPlatform.Tests; do
    mkdir -p "$dir/$project/old" "$dir/$project/current" "$dir/$project/deploy/In/host"
    cp "$fixtures/report.cobertura.xml" "$dir/$project/old/coverage.cobertura.xml"
    touch -t 202601010000 "$dir/$project/old/coverage.cobertura.xml"
    cp "$fixtures/report.cobertura.xml" "$dir/$project/current/coverage.cobertura.xml"
    cp "$fixtures/report.cobertura.xml" "$dir/$project/deploy/In/host/coverage.cobertura.xml"
  done
  printf '{"run": 51090000000, "attempt": 2, "sha": "%s"}\n' "$(printf 'a%.0s' {1..40})" > "$dir/Denice.Tests/origin.json"
}

# gate <case> <repo> <rid> <expected exit> [gate arguments...]: runs the gate as the coverage job does, in a GitHub
# run's environment; its stdout goes to $work/<case>.out and its stderr to $work/<case>.err.
gate() {
  local name="$1" repo="$2" rid="$3" want="$4" code; shift 4
  if PATH="$work/bin:$PATH" SUMMARIES="$fixtures/$rid" GITHUB_RUN_ID=51090000123 GITHUB_RUN_ATTEMPT=3 GITHUB_JOB=coverage \
       bash "$repo/eng/coverage-gate.sh" --target "$rid" "$@" "$work/reports-$rid" > "$work/$name.out" 2> "$work/$name.err"; then
    code=0
  else
    code=$?
  fi
  [ "$code" -eq "$want" ] || fail "$name: expected exit $want, got $code: $(cat "$work/$name.err" "$work/$name.out")"
}

# check <case> <record> <expected not-instrumented JSON> [<binding.json>]: the record against the gate's printed lines.
check() {
  python3 -I - "$work/$1.out" "$work/$1.err" "$2" "$3" "${4:-}" <<'PY'
import json, re, sys
out_path, err_path, record_path, want_not_instrumented, binding_path = sys.argv[1:6]
out, err, record = open(out_path).read(), open(err_path).read(), json.load(open(record_path))
modules = record["modules"]
problems = []
def expect(condition, message):
    if not condition:
        problems.append(message)

printed = set()
for kind, label, covered, testable, floor in re.findall(
        r"^(PASS|FAIL) per-target \S+ (.+?): (\d+)/(\d+) = [\d.]+% \(min ([\d.]+)%\)$", out, re.M):
    names = ([n for n, m in modules.items() if m["set"] == "aggregate"] if label.startswith("aggregate(")
             else [label.removesuffix(" (ordinary + hardware)")])
    printed |= set(names)
    expect(all(n in modules for n in names), f"{label}: printed but missing from the record")
    rows = [modules[n] for n in names if n in modules]
    expect((sum(r["covered"] for r in rows), sum(r["testable"] for r in rows)) == (int(covered), int(testable)),
           f"{label}: the record's lines differ from the printed {covered}/{testable}")
    expect(all(r["result"] == kind.lower() and r["counted"] and float(r["floor"]) == float(floor) for r in rows),
           f"{label}: the record's result, counted or floor differ from the printed {kind} (min {floor}%): {rows}")
    expect(all(r["hardware"] == label.endswith("(ordinary + hardware)") for r in rows),
           f"{label}: the record's hardware flag differs from the printed label")
for name, testable in re.findall(r"^NOT COUNTED \([^)]*\) per-target \S+ (\S+): (\d+) coverable lines", out, re.M):
    printed.add(name)
    m = modules.get(name, {})
    expect(m.get("counted") is False and m.get("result") == "not-counted" and m.get("testable") == int(testable),
           f"{name}: printed NOT COUNTED with {testable} lines, recorded {m}")
expect(printed == set(modules), f"recorded but never printed: {sorted(set(modules) - printed)}")

counted = [m for m in modules.values() if m["counted"]]
total = (sum(m["covered"] for m in counted), sum(m["testable"] for m in counted))
expect((record["covered"], record["testable"]) == total, f"the total {record['covered']}/{record['testable']} is not the counted modules' {total}")
line = f"coverage-gate: {record['target']} counted modules: {total[0]}/{total[1]} = {100.0 * total[0] / total[1]:.2f}%"
expect(line in err.splitlines(), f"the gate did not print the record's total: {line!r}")

expect(record["not-instrumented"] == json.loads(want_not_instrumented),
       f"not-instrumented is {record['not-instrumented']}, expected {want_not_instrumented}")
expect("Denice.Analyzers" in record["excluded"], f"excluded {record['excluded']} lacks Denice.Analyzers")
expect(record["run"] == {"id": 51090000123, "attempt": 3, "job": "coverage"}, f"run {record['run']}")
expect(record["reports"] == {"Denice.CrossPlatform.Tests": None,
                             "Denice.Tests": {"run": 51090000000, "attempt": 2, "sha": "a" * 40}},
       f"reports {record['reports']}")
if binding_path:
    b = json.load(open(binding_path))
    expect(record["hardware"] == {"merged": True, "gpu_run": int(b["gpu_run_id"]), "attempt": int(b["run_attempt"]),
                                  "tree_sha": b["tree_sha"], "build_run": int(b["build_run_id"]),
                                  "checkout_sha": b["checkout_sha"], "event": b["event"]}, f"hardware {record['hardware']}")
    expect(record["tree"] == b["tree_sha"], f"tree {record['tree']} is not the bound tree")
else:
    expect(record["hardware"] == {"merged": False}, f"hardware {record['hardware']}")
if problems:
    sys.exit("\n".join(problems))
PY
}

reports "$work/reports-linux-arm64" linux-arm64
reports "$work/reports-linux-x64" linux-x64
make_repo "$work/repo" yes
make_repo "$work/repo-uncategorized" no

# 1. linux-arm64.
gate arm64 "$work/repo" linux-arm64 1 --json "$work/records/coverage-linux-arm64.json"
diff "$fixtures/linux-arm64/gate.out" "$work/arm64.out" || fail "linux-arm64: the gate's lines changed"
check arm64 "$work/records/coverage-linux-arm64.json" '["Denice.Abstractions"]' || fail "linux-arm64: the record disagrees with the gate"
ok "linux-arm64: same lines and exit 1; the record matches every printed number, lists Denice.Abstractions as not instrumented"

# 2. linux-x64 with the hardware coverage, bound to this source tree.
mkdir -p "$work/hardware/batch-1"
cp "$fixtures/report.cobertura.xml" "$work/hardware/batch-1/coverage.cobertura.xml"
printf '{"target":"linux-x64","tree_sha":"%s","checkout_sha":"%s","build_run_id":"51090000100","gpu_run_id":"51090000001","run_attempt":"1","event":"pull_request"}\n' \
  "$(git -C "$work/repo" rev-parse 'HEAD^{tree}')" "$(git -C "$work/repo" rev-parse HEAD)" > "$work/hardware/binding.json"
gate x64 "$work/repo" linux-x64 0 --hardware "$work/hardware" --json "$work/records/coverage-linux-x64.json"
diff "$fixtures/linux-x64/gate.out" "$work/x64.out" || fail "linux-x64: the gate's lines changed"
check x64 "$work/records/coverage-linux-x64.json" '["Denice.Abstractions"]' "$work/hardware/binding.json" || fail "linux-x64: the record disagrees with the gate"
ok "linux-x64 with hardware: same lines and exit 0; merged per-OS numbers, ordinary aggregate, the hardware binding"

# 3. No categories file.
gate uncategorized "$work/repo-uncategorized" linux-arm64 1 --json "$work/records/uncategorized.json"
diff "$fixtures/linux-arm64/gate.out" "$work/uncategorized.out" || fail "uncategorized: the gate's lines changed"
check uncategorized "$work/records/uncategorized.json" null || fail "uncategorized: the record disagrees with the gate"
ok "without the build's categories file: not-instrumented is null"

# 4. A coverage artifact restored whole from an earlier run: its root origin.json covers each project without its own.
cp -R "$work/reports-linux-arm64" "$work/reports-restored"
printf '{"run": 51080000000, "attempt": 1, "sha": "%s"}\n' "$(printf 'b%.0s' {1..40})" > "$work/reports-restored/origin.json"
if PATH="$work/bin:$PATH" SUMMARIES="$fixtures/linux-arm64" GITHUB_RUN_ID=51090000123 GITHUB_RUN_ATTEMPT=3 GITHUB_JOB=coverage \
     bash "$work/repo/eng/coverage-gate.sh" --target linux-arm64 --json "$work/records/restored.json" "$work/reports-restored" \
     > "$work/restored.out" 2> "$work/restored.err"; then fail "restored: expected the linux-arm64 gate's exit 1"; fi
python3 -I - "$work/records/restored.json" <<'PY' || fail "restored: the record does not name each project's origin"
import json, sys
reports = json.load(open(sys.argv[1]))["reports"]
want = {"Denice.CrossPlatform.Tests": {"run": 51080000000, "attempt": 1, "sha": "b" * 40},
        "Denice.Tests": {"run": 51090000000, "attempt": 2, "sha": "a" * 40}}
if reports != want:
    sys.exit(f"reports {reports}")
PY
ok "a restored coverage artifact: each project without its own origin.json takes the artifact's"

# 5. No --json.
records_before="$(ls "$work/records")"
gate plain "$work/repo" linux-arm64 1
diff "$fixtures/linux-arm64/gate.out" "$work/plain.out" || fail "without --json: the gate's lines changed"
[ "$(ls "$work/records")" = "$records_before" ] && ! grep -q 'wrote the coverage record' "$work/plain.err" \
  || fail "without --json: the gate wrote a record"
ok "without --json: same lines and exit 1, no record"

echo "test-coverage-gate.sh: all $passed passed"
