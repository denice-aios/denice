#!/usr/bin/env bash
# The located-types pass (eng/located-types) on a fixture of two projects, outside the repository:
#   1. Every project loads: exit code 0, and the output file is written whole (no temporary file is left beside it).
#   2. A project loads for no target OS (it fails to evaluate, as a per-OS project does on a fresh checkout before its
#      pinned native payload is restored): exit code 3, the file is still written whole and names the unresolved load,
#      so eng/binary-categories.targets does not stamp the pass as current and the next build runs it again.
#   3. A file left from an earlier run is replaced whole, not appended to.
#
#   eng/test-located-types.sh
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-located-types.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-located-types.sh: ok  $*"; }

dotnet build "$repo/eng/located-types/LocatedTypes.csproj" -c Release -o "$work/tool" -nologo -v q > "$work/build.log" 2>&1 \
  || { cat "$work/build.log" >&2; fail "the pass did not build"; }

mkdir -p "$work/good" "$work/broken"
cat > "$work/good/Good.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
</Project>
XML
cat > "$work/broken/Broken.csproj" <<'XML'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  <!-- As eng/desktop-native.targets fails a per-OS project whose pinned native payload is not restored yet. -->
  <Target Name="PayloadCheck" BeforeTargets="PrepareForBuild">
    <Error Text="The pinned native payload is missing. Restore the target RID before building." />
  </Target>
</Project>
XML

run() { # run <project list file> <output>; prints the exit code
  local code=0
  (cd "$work" && dotnet "$work/tool/LocatedTypes.dll" "$2" "osx-arm64;linux-x64" "$1" > "$work/run.log" 2>&1) || code=$?
  echo "$code"
}
no_temporary() { ! ls "$work"/out/*.tmp > /dev/null 2>&1 || fail "$1: a temporary file was left: $(ls "$work"/out/*.tmp)"; }
mkdir -p "$work/out"

printf '%s\n' "$work/good/Good.csproj" > "$work/good.txt"
code="$(run "$work/good.txt" "$work/out/located.tsv")"
[ "$code" = 0 ] || { cat "$work/run.log" >&2; fail "every project loads, yet the exit code is $code"; }
[ -f "$work/out/located.tsv" ] || fail "every project loads, yet no file was written"
no_temporary "every project loads"
ok "every project loads: exit code 0, the file written whole"

printf 'a line from an earlier run\n' > "$work/out/located.tsv"
printf '%s\n%s\n' "$work/good/Good.csproj" "$work/broken/Broken.csproj" > "$work/both.txt"
code="$(run "$work/both.txt" "$work/out/located.tsv")"
[ "$code" = 3 ] || { cat "$work/run.log" >&2; fail "a project loads for no OS, yet the exit code is $code, not 3"; }
grep -q $'\tunresolved\tload at .*Broken.csproj' "$work/out/located.tsv" || { cat "$work/out/located.tsv" >&2; fail "the unresolved load is not in the file"; }
grep -q 'a line from an earlier run' "$work/out/located.tsv" && fail "the earlier file was not replaced whole"
grep -q 'loaded for no target OS' "$work/run.log" || { cat "$work/run.log" >&2; fail "the pass did not say why it exits 3"; }
no_temporary "a project loads for no OS"
ok "a project loads for no OS: exit code 3, the file written whole with the unresolved load"
