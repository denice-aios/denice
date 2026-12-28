#!/usr/bin/env bash
# Tests eng/rust-checks.sh's records with a stand-in cargo (CARGO): every check passes at once unless a case makes a test
# pass fail. The stand-in acts as cargo-nextest does for each pass (coverage; msvc, then rust-lld on win-arm64): `nextest
# list` prints the pass's test list, and a run (`nextest run`, `llvm-cov nextest`) leaves its JUnit report where
# rust/.config/nextest.toml puts it (target/nextest/default/junit.xml) and exits 100 when the case fails that pass;
# a passing `llvm-cov nextest` writes the LCOV, and `cargo llvm-cov report --json --summary-only` writes the fixture
# summary (eng/fixtures/coverage-record/rust/llvm-cov-summary.json: two denice-core files under a Linux runner path and
# one denice-loader file under a Windows runner path). Each pass's list and report are two tests of denice-core.
#   1. With DENICE_EXPECT_RID=win-arm64: both passes run, msvc first, and only the rust-lld pass links with rust-lld;
#      each pass's list and JUnit report sit beside the LCOV with the monikers report and rust-tests-win-arm64.json,
#      which holds each test once with both passes under it. The per-crate record names the target, this source tree
#      and the run, sums each crate's files, carries cargo llvm-cov's total, and was asked for with the gate's own
#      ignore filter.
#   2. Without DENICE_EXPECT_RID (a local run): the checks pass, the pass's list and report are kept, and no per-crate
#      record, monikers report or per-test results file is written.
#   3. A measured file outside rust/crates/<crate>/ fails the checks by name instead of being dropped; the per-test
#      results are still written.
#   4. A failing test (linux-x64): the gate exits with the run's status, after writing rust-tests-linux-x64.json with the
#      failure; no LCOV and no per-crate record; the custom rules do not run.
#   5. win-arm64 with only the msvc pass failing: the rust-lld pass still runs and its coverage record is written, and
#      the test fails in msvc and passes in rust-lld.
#
# Usage: eng/test-rust-coverage-record.sh
set -euo pipefail
unset BASH_ENV

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
fixture="$here/fixtures/coverage-record/rust/llvm-cov-summary.json"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
passed=0
fail() { echo "test-rust-coverage-record.sh: FAIL $*" >&2; exit 1; }
ok() { passed=$((passed + 1)); echo "test-rust-coverage-record.sh: ok  $*"; }

# Each pass's test list, its JUnit report, and the report of a run in which the first test fails.
mkdir -p "$work/passes"
python3 -I - "$work/passes" <<'PY'
import json, sys
from pathlib import Path
folder = Path(sys.argv[1])
names = ["version::tests::higher_height_wins", "version::tests::release_outranks_its_own_pre_release"]
listing = {"test-count": len(names), "rust-suites": {"denice-core": {
    "binary-id": "denice-core", "status": "listed",
    "testcases": {name: {"kind": "test", "ignored": False, "filter-match": {"status": "matches"}} for name in names}}}}
def report(failing):
    cases = "".join(f'<testcase name="{name}" classname="denice-core" time="0.001">'
                    + ('<failure type="test failure with exit code 101"/>' if name in failing else "") + "</testcase>"
                    for name in names)
    return f'<testsuites name="nextest-run"><testsuite name="denice-core">{cases}</testsuite></testsuites>\n'
for name in ("coverage", "msvc", "rust-lld"):
    (folder / f"{name}.nextest-list.json").write_text(json.dumps(listing))
    (folder / f"{name}.junit.xml").write_text(report(set()))
    (folder / f"{name}.failed.junit.xml").write_text(report({names[0]}))
PY

# The stand-in cargo: logs each call to $CALLS as "<pass>: <arguments>"; FAIL names the passes whose tests fail.
cat > "$work/cargo" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
pass=coverage
if [ "${DENICE_EXPECT_RID:-}" = win-arm64 ]; then
  pass=msvc
  [ "${CARGO_TARGET_AARCH64_PC_WINDOWS_MSVC_LINKER:-}" = rust-lld ] && pass=rust-lld
fi
echo "$pass: $*" >> "$CALLS"
out=""
previous=""
for arg in "$@"; do [ "$previous" = --output-path ] && out="$arg"; previous="$arg"; done
failing=false
case " ${FAIL:-} " in *" $pass "*) failing=true ;; esac
case " $* " in
  " nextest list "*) cat "$PASSES/$pass.nextest-list.json" ;;
  " nextest run "* | " llvm-cov nextest "*)
    mkdir -p target/nextest/default
    if $failing; then
      cp "$PASSES/$pass.failed.junit.xml" target/nextest/default/junit.xml
      exit 100
    fi
    cp "$PASSES/$pass.junit.xml" target/nextest/default/junit.xml
    if [ -n "$out" ]; then echo "SF:stand-in" > "$out"; fi ;;
  " llvm-cov show-env "*) ;;
  *" --json "*) cp "$SUMMARY" "$out" ;;
esac
EOF
chmod +x "$work/cargo"

# checks <case> <expected exit> [VAR=value...]: runs eng/rust-checks.sh with the stand-in, writing $work/<case>/rust.lcov.
checks() {
  local name="$1" want="$2" code; shift 2
  mkdir -p "$work/$name"
  if env CARGO="$work/cargo" CALLS="$work/$name/calls" SUMMARY="$fixture" PASSES="$work/passes" GITHUB_RUN_ID=51090000200 \
       GITHUB_RUN_ATTEMPT=1 GITHUB_JOB=rust-gate "$@" bash "$here/rust-checks.sh" "$work/$name/rust.lcov" > "$work/$name/log" 2>&1; then
    code=0
  else
    code=$?
  fi
  [ "$code" -eq "$want" ] || fail "$name: expected exit $want, got $code: $(cat "$work/$name/log")"
}

# results <case> <rid> <pass:outcome,...>: rust-tests-<rid>.json has the two tests once each, the first with these
# outcomes by pass and the second passing in every pass.
results() {
  python3 -I - "$work/$1/rust-tests-$2.json" "$2" "$3" <<'PY' || fail "$1: rust-tests-$2.json is wrong: $(cat "$work/$1/log")"
import json, sys
document = json.load(open(sys.argv[1]))
first = dict(item.split(":") for item in sys.argv[3].split(","))
got = {test["method"]: {name: run["outcome"] for name, run in test["runs"].items()} for test in document["tests"]}
want = {"version::tests::higher_height_wins": first,
        "version::tests::release_outranks_its_own_pre_release": {name: "passed" for name in first}}
if document["target"] != sys.argv[2] or got != want or len(document["tests"]) != 2:
    sys.exit(f"target {document['target']}, results {got}\nwanted {want}")
PY
}

# 1. With the target: win-arm64's two passes.
checks target 0 DENICE_EXPECT_RID=win-arm64
python3 -I - "$work/target/rust-coverage-win-arm64.json" "$(git -C "$here/.." rev-parse 'HEAD^{tree}')" <<'PY' || fail "the per-crate record is wrong"
import json, sys
record = json.load(open(sys.argv[1]))
want = {"target": "win-arm64", "tree": sys.argv[2], "covered": 210, "testable": 260,
        "crates": {"denice-core": {"covered": 170, "testable": 200}, "denice-loader": {"covered": 40, "testable": 60}},
        "run": {"id": 51090000200, "attempt": 1, "job": "rust-gate"}}
if record != want:
    sys.exit(f"record {record}\nwanted {want}")
PY
# The record is asked for with the same filter as the threshold run.
threshold_filter="$(grep -- '--fail-under-lines' "$work/target/calls" | grep -o -- "--ignore-filename-regex [^ ]*")"
grep -- '--json --summary-only' "$work/target/calls" | grep -qF -- "$threshold_filter" \
  || fail "the JSON summary was not asked for with the threshold run's filter ($threshold_filter): $(cat "$work/target/calls")"
ok "with DENICE_EXPECT_RID: per-crate sums, cargo llvm-cov's total, target, tree and run; the threshold's filter"
[ "$(grep -E ': (nextest run|llvm-cov nextest) ' "$work/target/calls" | cut -d: -f1 | tr '\n' ' ')" = "msvc rust-lld " ] \
  || fail "win-arm64 did not run msvc, then rust-lld (the coverage run): $(cat "$work/target/calls")"
for file in msvc.nextest-list.json msvc.junit.xml rust-lld.nextest-list.json rust-lld.junit.xml rust-monikers.json; do
  [ -f "$work/target/$file" ] || fail "win-arm64 left no $file beside the LCOV"
done
results target win-arm64 "msvc:passed,rust-lld:passed"
ok "win-arm64: msvc then rust-lld, each pass's list and report kept, the monikers report, each test once with both passes"

# 2. A local run.
checks local 0
[ -z "$(find "$work/local" -name 'rust-coverage-*.json' -o -name 'rust-tests-*.json' -o -name 'rust-monikers.json')" ] \
  || fail "a local run wrote a record, a monikers report or a per-test results file"
[ -f "$work/local/coverage.nextest-list.json" ] && [ -f "$work/local/coverage.junit.xml" ] || fail "a local run kept no list or report"
grep -q 'no per-crate coverage record is written' "$work/local/log" || fail "a local run did not say it wrote no record"
ok "without DENICE_EXPECT_RID: passes, keeps the list and report, writes no record, monikers report or per-test results"

# 3. A file outside the crates.
python3 -I - "$fixture" "$work/outside.json" <<'PY'
import json, sys
summary = json.load(open(sys.argv[1]))
summary["data"][0]["files"][0]["filename"] = "/home/runner/work/denice/denice/rust/build.rs"
json.dump(summary, open(sys.argv[2], "w"))
PY
outside="$work/outside.json"
fixture_before="$fixture"
fixture="$outside"
checks outside 1 DENICE_EXPECT_RID=linux-x64
fixture="$fixture_before"
grep -qF 'measured file /home/runner/work/denice/denice/rust/build.rs is in no rust/crates/<crate>/ directory' "$work/outside/log" \
  || fail "a file outside the crates did not fail by name: $(cat "$work/outside/log")"
results outside linux-x64 "coverage:passed"
ok "a measured file outside rust/crates fails by name; the per-test results are still written"

# 4. A failing test.
checks failed 100 DENICE_EXPECT_RID=linux-x64 FAIL=coverage
results failed linux-x64 "coverage:failed"
[ ! -e "$work/failed/rust.lcov" ] && [ ! -e "$work/failed/rust-coverage-linux-x64.json" ] \
  || fail "a failing run wrote an LCOV or a per-crate record"
[ -f "$work/failed/coverage.junit.xml" ] && [ -f "$work/failed/rust-monikers.json" ] || fail "a failing run kept no report"
! grep -q ': dylint ' "$work/failed/calls" || fail "the custom rules ran after a failing test"
ok "a failing test: exit 100, rust-tests-linux-x64.json with the failure, no LCOV or per-crate record, no custom rules"

# 5. Only win-arm64's msvc pass fails.
checks msvc-failed 100 DENICE_EXPECT_RID=win-arm64 FAIL=msvc
results msvc-failed win-arm64 "msvc:failed,rust-lld:passed"
[ -f "$work/msvc-failed/rust-coverage-win-arm64.json" ] || fail "the passing rust-lld pass wrote no per-crate record"
ok "win-arm64 with msvc failing: rust-lld still runs and records coverage; the test fails in msvc, passes in rust-lld"

echo "test-rust-coverage-record.sh: all $passed passed"
