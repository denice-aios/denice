#!/usr/bin/env bash
# Tests eng/rust-checks.sh's per-crate coverage record (rust-coverage-<rid>.json) with a stand-in cargo (CARGO): every
# check passes at once, and `cargo llvm-cov report --json --summary-only` writes the fixture summary
# (eng/fixtures/coverage-record/rust/llvm-cov-summary.json: two denice-core files under a Linux runner path and one
# denice-loader file under a Windows runner path).
#   1. With DENICE_EXPECT_RID: the record sits beside the LCOV, names the target, this source tree and the run, sums each
#      crate's files, carries cargo llvm-cov's total, and was asked for with the gate's own ignore filter.
#   2. Without DENICE_EXPECT_RID (a local run): the checks pass and no record is written.
#   3. A measured file outside rust/crates/<crate>/ fails the checks by name instead of being dropped.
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

# The stand-in cargo: logs each call to $CALLS; writes an LCOV for `llvm-cov ... --output-path`, and $SUMMARY for
# `llvm-cov report ... --json ... --output-path`.
cat > "$work/cargo" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >> "$CALLS"
out=""
previous=""
for arg in "$@"; do [ "$previous" = --output-path ] && out="$arg"; previous="$arg"; done
case " $* " in
  *" --json "*) cp "$SUMMARY" "$out" ;;
  *" --lcov "*) echo "SF:stand-in" > "$out" ;;
esac
EOF
chmod +x "$work/cargo"

# checks <case> <expected exit> [VAR=value...]: runs eng/rust-checks.sh with the stand-in, writing $work/<case>/rust.lcov.
checks() {
  local name="$1" want="$2" code; shift 2
  mkdir -p "$work/$name"
  if env CARGO="$work/cargo" CALLS="$work/$name/calls" SUMMARY="$fixture" GITHUB_RUN_ID=51090000200 GITHUB_RUN_ATTEMPT=1 \
       GITHUB_JOB=rust-gate "$@" bash "$here/rust-checks.sh" "$work/$name/rust.lcov" > "$work/$name/log" 2>&1; then
    code=0
  else
    code=$?
  fi
  [ "$code" -eq "$want" ] || fail "$name: expected exit $want, got $code: $(cat "$work/$name/log")"
}

# 1. With the target.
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

# 2. A local run.
checks local 0
[ -z "$(find "$work/local" -name 'rust-coverage-*.json')" ] || fail "a local run wrote a per-crate record"
grep -q 'no per-crate coverage record is written' "$work/local/log" || fail "a local run did not say it wrote no record"
ok "without DENICE_EXPECT_RID: passes, says so, writes no record"

# 3. A file outside the crates.
python3 -I - "$fixture" "$work/outside.json" <<'PY'
import json, sys
summary = json.load(open(sys.argv[1]))
summary["data"][0]["files"][0]["filename"] = "/home/runner/work/denice/denice/rust/build.rs"
json.dump(summary, open(sys.argv[2], "w"))
PY
fixture="$work/outside.json"
checks outside 1 DENICE_EXPECT_RID=linux-x64
grep -qF 'measured file /home/runner/work/denice/denice/rust/build.rs is in no rust/crates/<crate>/ directory' "$work/outside/log" \
  || fail "a file outside the crates did not fail by name: $(cat "$work/outside/log")"
ok "a measured file outside rust/crates fails by name"

echo "test-rust-coverage-record.sh: all $passed passed"
