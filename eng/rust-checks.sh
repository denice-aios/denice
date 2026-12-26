#!/usr/bin/env bash
# The Rust quality gate, the counterpart of the .NET build+test+coverage legs (rust/REQUIREMENTS.md F4, F7, F8), run
# identically in CI and locally:
#   1. formatting (rustfmt --check);
#   2. lint with warnings as errors (clippy, workspace lints in rust/Cargo.toml: pedantic, no unwrap/expect/panic);
#   3. every test (unit, rule and real-process integration tests) with coverage, failing under the same 75% line
#      threshold as the .NET gate (decision threshold-75-hard-gate). Test files are excluded from the measured set,
#      as the .NET gate excludes *.Tests assemblies;
#   4. Denice's custom rules R1-R12 (rust/RULES.md; dylint per pkg-697310396f74): the rules' own tests, then the rules
#      over every product and test target, failing on any finding (the counterpart of the C# analyzers in the build).
# Usage: eng/rust-checks.sh [<lcov-output-path>]
# Environment: CARGO (default: cargo). Requires cargo-llvm-cov, cargo-dylint and dylint-link (CI pins the versions)
# and the rules' nightly (rust/lints/denice_rules/rust-toolchain.toml, installed by rustup on first use).
set -euo pipefail

REPO_ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
CARGO="${CARGO:-cargo}"
LCOV="${1:-$REPO_ROOT/evidence/rust-coverage.lcov}"
case "$LCOV" in /*) ;; *) LCOV="$PWD/$LCOV" ;; esac   # absolute: the checks run from rust/
mkdir -p "$(dirname "$LCOV")"
cd "$REPO_ROOT/rust"

echo "rust-checks: formatting"
"$CARGO" fmt --all -- --check

echo "rust-checks: lint (warnings are errors)"
RUSTFLAGS="-D warnings" "$CARGO" clippy --workspace --all-targets --locked

# MSVC's linker can produce unreadable LLVM profiles on Windows ARM64 (rust-lang/rust#150123).
# First exercise the normal linker. Limit rust-lld to the coverage commands in this subshell.
(
  if [[ ${DENICE_EXPECT_RID:-} == win-arm64 ]]; then
    echo "rust-checks: Windows ARM64 tests with the default MSVC linker"
    "$CARGO" test --workspace --locked
    echo "rust-checks: Windows ARM64 coverage with rust-lld"
    export CARGO_TARGET_AARCH64_PC_WINDOWS_MSVC_LINKER=rust-lld
  fi
  echo "rust-checks: tests with coverage (min 75% of product lines)"
  "$CARGO" llvm-cov clean --workspace
  "$CARGO" llvm-cov --workspace --locked --ignore-filename-regex '(_tests\.rs|/tests/)' \
    --fail-under-lines 75 --lcov --output-path "$LCOV"
  "$CARGO" llvm-cov report --ignore-filename-regex '(_tests\.rs|/tests/)' --summary-only
)
echo "rust-checks: custom rules R1-R12 — their own tests, then the product code"
( cd lints/denice_rules && "$CARGO" test --locked )
"$CARGO" dylint --path lints/denice_rules --all -- --all-targets --locked
echo "rust-checks: PASS"
