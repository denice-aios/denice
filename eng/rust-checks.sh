#!/usr/bin/env bash
# The Rust quality gate, the counterpart of the .NET build+test+coverage legs (rust/REQUIREMENTS.md F4, F7, F8), run
# identically in CI and locally:
#   1. formatting (rustfmt --check);
#   2. lint with warnings as errors (clippy, workspace lints in rust/Cargo.toml: pedantic, no unwrap/expect/panic);
#   3. every test (unit, rule and real-process integration tests) with coverage, failing under the same 75% line
#      threshold as the .NET gate (decision threshold-75-hard-gate). Test files are excluded from the measured set,
#      as the .NET gate excludes *.Tests assemblies. The per-crate covered and testable lines go to
#      rust-coverage-<rid>.json beside the LCOV (docs/feature-release-tracking-spec.html "How much code ran on each
#      system?"), for the target DENICE_EXPECT_RID names; without it (a local run) no per-crate record is written;
#   4. Denice's custom rules R1-R12 (rust/RULES.md; dylint per pkg-697310396f74): the rules' own tests, then the rules
#      over every product and test target, failing on any finding (the counterpart of the C# analyzers in the build).
# Usage: eng/rust-checks.sh [<lcov-output-path>]
# Environment: CARGO (default: cargo); DENICE_EXPECT_RID (the target this run tests, for the per-crate record).
# Requires cargo-llvm-cov, cargo-dylint and dylint-link (CI pins the versions) and the rules' nightly
# (rust/lints/denice_rules/rust-toolchain.toml, installed by rustup on first use).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CARGO="${CARGO:-cargo}"
# Test files are not product lines: the one filter of the measured set, for the threshold and every report.
IGNORE='(_tests\.rs|/tests/)'
LCOV="${1:-$REPO_ROOT/evidence/rust-coverage.lcov}"
case "$LCOV" in /*) ;; *) LCOV="$PWD/$LCOV" ;; esac   # absolute: the checks run from rust/
mkdir -p "$(dirname "$LCOV")"
cd "$REPO_ROOT/rust"

# The per-crate record: rust-coverage-<rid>.json beside the LCOV, from the same measured set (cargo llvm-cov's JSON
# summary): the target, the source tree, each crate's covered and testable lines (the crate is the rust/crates/<crate>/
# directory a file sits in), the workspace total cargo llvm-cov's threshold reads, and the GitHub run, attempt and job.
write_crate_coverage() {
  if [ -z "${DENICE_EXPECT_RID:-}" ]; then
    echo "rust-checks: DENICE_EXPECT_RID is not set, so no per-crate coverage record is written"
    return
  fi
  local summary record python=python3
  command -v python3 >/dev/null 2>&1 || python=python
  summary="$(mktemp)"
  record="$(dirname "$LCOV")/rust-coverage-$DENICE_EXPECT_RID.json"
  "$CARGO" llvm-cov report --ignore-filename-regex "$IGNORE" --json --summary-only --output-path "$summary"
  "$python" - "$summary" "$record" "$DENICE_EXPECT_RID" "$(git -C "$REPO_ROOT" rev-parse 'HEAD^{tree}')" <<'PY'
import json, os, re, sys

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

def number(value):
    """A GitHub run id or attempt as a number; None where it is not set (a local run)."""
    return int(value) if value else None

record = {
    "target": target,
    "tree": tree,
    "covered": total["covered"],
    "testable": total["count"],
    "crates": dict(sorted(crates.items())),
    "run": {"id": number(os.environ.get("GITHUB_RUN_ID")), "attempt": number(os.environ.get("GITHUB_RUN_ATTEMPT")),
            "job": os.environ.get("GITHUB_JOB") or None},
}
with open(record_path, "w") as out:
    json.dump(record, out, indent=2)
    out.write("\n")
print("rust-checks: wrote the per-crate coverage record %s (%d/%d lines)" % (record_path, total["covered"], total["count"]))
PY
  rm -f "$summary"
}

echo "rust-checks: formatting"
"$CARGO" fmt --all -- --check

echo "rust-checks: lint (warnings are errors)"
RUSTFLAGS="-D warnings" "$CARGO" clippy --workspace --all-targets --locked

echo "rust-checks: tests with coverage (min 75% of product lines)"
"$CARGO" llvm-cov clean --workspace
"$CARGO" llvm-cov --workspace --locked --ignore-filename-regex "$IGNORE" \
  --fail-under-lines 75 --lcov --output-path "$LCOV"
"$CARGO" llvm-cov report --ignore-filename-regex "$IGNORE" --summary-only
write_crate_coverage
echo "rust-checks: custom rules R1-R12 — their own tests, then the product code"
( cd lints/denice_rules && "$CARGO" test --locked )
"$CARGO" dylint --path lints/denice_rules --all -- --all-targets --locked
echo "rust-checks: PASS"
