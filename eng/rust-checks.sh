#!/usr/bin/env bash
# The Rust quality gate, the counterpart of the .NET build+test+coverage legs (rust/REQUIREMENTS.md F4, F7, F8), run
# identically in CI and locally:
#   1. formatting (rustfmt --check);
#   2. lint with warnings as errors (clippy, workspace lints in rust/Cargo.toml: pedantic, no unwrap/expect/panic);
#   3. every test (unit, rule and real-process integration tests) under cargo-nextest with coverage, failing under the
#      same 75% line threshold as the .NET gate (decision threshold-75-hard-gate). Test files are excluded from the
#      measured set, as the .NET gate excludes *.Tests assemblies. Each test run (a pass) leaves two files beside the
#      LCOV, the raw evidence of each test's result: <pass>.nextest-list.json (cargo nextest list, every test the run
#      selects or skips) and <pass>.junit.xml (the run's JUnit report, rust/.config/nextest.toml). One pass, coverage,
#      on every target but Windows ARM64, which runs two, both required: msvc (the default MSVC linker, no coverage),
#      then rust-lld (coverage, linked with rust-lld). A failing test never hides the later ones (--no-fail-fast): the
#      files are saved and the gate then fails with the run's exit status. For the target DENICE_EXPECT_RID names
#      (without it, a local run, none of these is written), beside the LCOV: the per-crate covered and testable lines,
#      rust-coverage-<rid>.json, when the coverage pass passed; the Checks and RenamedFrom lines of the test sources,
#      rust-monikers.json (eng/rust-test-monikers.py, read again by the test ledger); and each listed test's result in
#      each pass, rust-tests-<rid>.json (eng/rust-test-results.py), also when a test failed;
#   4. Denice's custom rules R1-R13 (rust/RULES.md; dylint per pkg-697310396f74): the rules' own tests, then the rules
#      over every product and test target, failing on any finding (the counterpart of the C# analyzers in the build).
# Usage: eng/rust-checks.sh [<lcov-output-path>]
# Environment: CARGO (default: cargo); DENICE_EXPECT_RID (the target this run tests; win-arm64 runs its two passes).
# Requires cargo-llvm-cov, cargo-nextest, cargo-dylint and dylint-link (eng/dev-tools.json pins the versions)
# and the rules' nightly (rust/lints/denice_rules/rust-toolchain.toml, installed by rustup on first use).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CARGO="${CARGO:-cargo}"
PYTHON=python3
command -v python3 >/dev/null 2>&1 || PYTHON=python
# Test files are not product lines: the one filter of the measured set, for the threshold and every report.
IGNORE='(_tests\.rs|/tests/)'
LCOV="${1:-$REPO_ROOT/evidence/rust-coverage.lcov}"
case "$LCOV" in /*) ;; *) LCOV="$PWD/$LCOV" ;; esac   # absolute: the checks run from rust/
EVIDENCE="$(dirname "$LCOV")"
mkdir -p "$EVIDENCE"
cd "$REPO_ROOT/rust"
# cargo-llvm-cov builds the coverage run in its own folder.
COVERAGE_TARGET="${CARGO_TARGET_DIR:-target}/llvm-cov-target"
# Where every run writes its JUnit report (rust/.config/nextest.toml: the store folder and the default profile's path).
JUNIT=target/nextest/default/junit.xml
SCRATCH="$(mktemp -d)"
trap 'rm -rf "$SCRATCH"' EXIT

# start_pass <pass>: forgets the pass's earlier files, so none is taken for this run's.
start_pass() { rm -f "$JUNIT" "$EVIDENCE/$1.nextest-list.json" "$EVIDENCE/$1.junit.xml"; }

# list_pass <pass>: lists the tests of the build the run just used (the same target, test selection and build
# configuration, so nothing is rebuilt) into <pass>.nextest-list.json: every test the run selected or skipped.
list_pass() {
  echo "rust-checks: $1 pass — the test list"
  "$CARGO" nextest list --workspace --locked --message-format json > "$EVIDENCE/$1.nextest-list.json"
}

# end_pass <pass> <run status>: saves the JUnit report the run left as <pass>.junit.xml, before the next run replaces it.
# Returns the run's status; a run that left no report fails.
end_pass() {
  if [ ! -f "$JUNIT" ]; then
    echo "::error::rust-checks: the $1 pass wrote no JUnit report ($JUNIT), so its results are unavailable" >&2
    return 1
  fi
  cp "$JUNIT" "$EVIDENCE/$1.junit.xml"
  if [ "$2" -ne 0 ]; then echo "::error::rust-checks: the $1 pass failed (exit $2); its list and JUnit report are saved" >&2; fi
  return "$2"
}

# The per-crate record: rust-coverage-<rid>.json beside the LCOV, from the same measured set (cargo llvm-cov's JSON
# summary): the target, the source tree, each crate's covered and testable lines (the crate is the rust/crates/<crate>/
# directory a file sits in), the workspace total cargo llvm-cov's threshold reads, and the GitHub run, attempt and job.
write_crate_coverage() {
  if [ -z "${DENICE_EXPECT_RID:-}" ]; then
    echo "rust-checks: DENICE_EXPECT_RID is not set, so no per-crate coverage record is written"
    return
  fi
  # Each step's failure is the function's status: it is called where `set -e` does not stop it.
  local summary record status
  summary="$(mktemp)"
  record="$(dirname "$LCOV")/rust-coverage-$DENICE_EXPECT_RID.json"
  "$CARGO" llvm-cov report --ignore-filename-regex "$IGNORE" --json --summary-only --output-path "$summary" &&
  PYTHONPATH="$REPO_ROOT/eng" "$PYTHON" -B - "$summary" "$record" "$DENICE_EXPECT_RID" "$(git -C "$REPO_ROOT" rev-parse 'HEAD^{tree}')" <<'PY'
import json, re, sys
from coverage_record import run_block, write

summary_path, record_path, target, tree = sys.argv[1:5]
export = json.load(open(summary_path))["data"][0]
crates = {}
for entry in export["files"]:
    path = entry["filename"].replace("\\", "/")
    crate = re.search(r"/rust/crates/([^/]+)/", path)
    if not crate:
        sys.exit("::error::rust-checks: measured file %s is in no rust/crates/<crate>/ directory." % path)
    lines = crates.setdefault(crate.group(1), {"covered": 0, "testable": 0})
    lines["covered"] += entry["summary"]["lines"]["covered"]
    lines["testable"] += entry["summary"]["lines"]["count"]
total = export["totals"]["lines"]

record = {
    "target": target,
    "tree": tree,
    "covered": total["covered"],
    "testable": total["count"],
    "crates": dict(sorted(crates.items())),
    "run": run_block(),
}
write(record_path, record)
print("rust-checks: wrote the per-crate coverage record %s (%d/%d lines)" % (record_path, total["covered"], total["count"]))
PY
  status=$?
  rm -f "$summary"
  return "$status"
}

# write_test_results <pass>...: the monikers report, rust-monikers.json, then rust-tests-<rid>.json, each listed test's
# result in each pass, joined from the passes' lists and JUnit reports and that report, all beside the LCOV. A report with
# a malformed line or an unread module is still written; rust-test-results.py then marks the tests it cannot vouch for
# unavailable and fails, so the monikers script's own exit status adds nothing. Returns rust-test-results.py's status.
write_test_results() {
  if [ -z "${DENICE_EXPECT_RID:-}" ]; then
    echo "rust-checks: DENICE_EXPECT_RID is not set, so no monikers report or per-test results file is written"
    return
  fi
  local pass passes=()
  for pass in "$@"; do passes+=(--pass "$pass" "$EVIDENCE/$pass.nextest-list.json" "$EVIDENCE/$pass.junit.xml"); done
  rm -f "$EVIDENCE/rust-monikers.json" "$EVIDENCE/rust-tests-$DENICE_EXPECT_RID.json"
  "$PYTHON" -IB "$REPO_ROOT/eng/rust-test-monikers.py" --rust "$REPO_ROOT/rust" --out "$EVIDENCE/rust-monikers.json" || true
  "$PYTHON" -IB "$REPO_ROOT/eng/rust-test-results.py" "$DENICE_EXPECT_RID" "$EVIDENCE/rust-tests-$DENICE_EXPECT_RID.json" \
    --monikers "$EVIDENCE/rust-monikers.json" "${passes[@]}"
}

echo "rust-checks: formatting"
"$CARGO" fmt --all -- --check

echo "rust-checks: lint (warnings are errors)"
RUSTFLAGS="-D warnings" "$CARGO" clippy --workspace --all-targets --locked

# MSVC's linker can produce unreadable LLVM profiles on Windows ARM64 (rust-lang/rust#150123).
# First exercise the normal linker. Limit rust-lld to the coverage commands in this subshell.
(
  failed=0
  coverage_pass=coverage
  if [[ ${DENICE_EXPECT_RID:-} == win-arm64 ]]; then
    echo "rust-checks: Windows ARM64 tests with the default MSVC linker"
    start_pass msvc
    status=0
    "$CARGO" nextest run --workspace --locked --no-fail-fast || status=$?
    list_pass msvc
    end_pass msvc "$status" || failed=$?
    echo "rust-checks: Windows ARM64 coverage with rust-lld"
    export CARGO_TARGET_AARCH64_PC_WINDOWS_MSVC_LINKER=rust-lld
    coverage_pass=rust-lld
  fi
  echo "rust-checks: tests with coverage (min 75% of product lines)"
  "$CARGO" llvm-cov clean --workspace
  start_pass "$coverage_pass"
  status=0
  "$CARGO" llvm-cov nextest --workspace --locked --no-fail-fast --ignore-filename-regex "$IGNORE" \
    --fail-under-lines 75 --lcov --output-path "$LCOV" || status=$?
  # The list reads the run's own test programs: cargo-llvm-cov's build settings (show-env) and folder. Listing starts
  # each test program, so its coverage profiles go to a scratch folder, never into the measured set.
  (
    eval "$("$CARGO" llvm-cov show-env --sh)"
    export CARGO_TARGET_DIR="$COVERAGE_TARGET" LLVM_PROFILE_FILE="$SCRATCH/list-%p-%m.profraw"
    list_pass "$coverage_pass"
  )
  end_pass "$coverage_pass" "$status" || failed=$?
  # A failing per-crate record fails the gate but still leaves the per-test results below to be written.
  if [ "$status" -eq 0 ]; then
    "$CARGO" llvm-cov report --ignore-filename-regex "$IGNORE" --summary-only
    write_crate_coverage || failed=$((failed ? failed : 1))
  fi
  passes=("$coverage_pass")
  if [[ $coverage_pass == rust-lld ]]; then passes=(msvc rust-lld); fi
  write_test_results "${passes[@]}" || failed=$((failed ? failed : 1))
  exit "$failed"
)
echo "rust-checks: custom rules R1-R13 — their own tests, then the product code"
( cd lints/denice_rules && "$CARGO" test --locked )
"$CARGO" dylint --path lints/denice_rules --all -- --all-targets --locked
echo "rust-checks: PASS"
