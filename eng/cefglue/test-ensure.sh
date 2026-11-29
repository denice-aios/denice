#!/usr/bin/env bash
# Checks the patched CefGlue restore prerequisite (eng/cefglue/cefglue.targets) through a normal entry point,
# `dotnet restore`: a clean output is built, a stale input record and a tampered package are rebuilt, and a valid
# output is kept. Existence alone must never count as valid. Runs in the windows CI job under Git Bash; works anywhere.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd -P); repo=$(cd "$here/../.." && pwd -P)
out="$repo/eng/obj/cefglue"
package="$out/CefGlue.Next.Core.156.8078.80-denice.1.nupkg"
project="${1:-$repo/src/Denice.Runtime/Denice.Runtime.csproj}"
log=$(mktemp)
fail() { echo "test-ensure.sh: FAIL $*" >&2; sed 's/^/  /' "$log" >&2; exit 1; }
restore() { dotnet restore "$project" -v n > "$log" 2>&1 || fail "restore failed ($1)"; }
rebuilt() { grep -q 'CefGlue.Interop.Tests.dll' "$log"; }
check() { bash "$here/build.sh" --output "$out" --verify-output > /dev/null || fail "$1: output does not verify afterwards"; echo "test-ensure.sh: ok  $1"; }

rm -rf -- "$out"
restore clean;     rebuilt || fail "clean: the package was not built";                 check "clean checkout: built"
echo stale >> "$out/inputs.txt"
restore stale;     rebuilt || fail "stale inputs: the package was not rebuilt";        check "stale input record: rebuilt"
printf x >> "$package"
restore tampered;  rebuilt || fail "tampered package: the package was not rebuilt";    check "tampered package: rebuilt"
restore valid;     ! rebuilt || fail "valid package: rebuilt although it was valid";   check "valid package: kept"
