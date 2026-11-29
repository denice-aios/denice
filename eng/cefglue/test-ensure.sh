#!/usr/bin/env bash
# Checks the patched CefGlue restore prerequisite (eng/cefglue/cefglue.targets) through a normal entry point,
# `dotnet restore`: a clean output is built, a stale input record and a tampered package are rebuilt, and a valid
# output is kept, and a stale NuGet-extracted copy of the same version is replaced. Existence alone never counts as valid. Runs in the windows CI job under Git Bash; works anywhere.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd -P); repo=$(cd "$here/../.." && pwd -P)
out="$repo/eng/obj/cefglue"
package="$out/CefGlue.Next.Core.156.8078.80-denice.3.nupkg"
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
cached="$(dotnet nuget locals global-packages --list | sed -n 's/^global-packages: //p')"
cached="${cached%/}/cefglue.next.core/156.8078.80-denice.3/lib/net10.0/Xilium.CefGlue.dll"
[[ -f "$cached" ]] || fail "no extracted NuGet copy at $cached"
printf x >> "$cached"
restore stale-cache
grep -q 'removed a stale NuGet copy' "$log" || fail "stale NuGet copy: not replaced"
[[ "$(bash "$here/build.sh" --output "$out" --verify-output | grep -c verified)" == 1 ]] || fail "stale NuGet copy: output does not verify"
cmp -s "$cached" <("$(command -v python3 || command -v python)" -c 'import sys,zipfile; sys.stdout.buffer.write(zipfile.ZipFile(sys.argv[1]).read("lib/net10.0/Xilium.CefGlue.dll"))' "$package") \
  || fail "stale NuGet copy: the re-extracted assembly differs from the package"
echo "test-ensure.sh: ok  stale NuGet copy of the same version: replaced"
