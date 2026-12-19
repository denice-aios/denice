#!/usr/bin/env bash
# The located-types pass (eng/located-types) and its build step (DeniceWriteLocatedTypes in eng/binary-categories.targets)
# on fixture projects outside the repository, on this machine's OS (macOS, Linux, or Windows under Git Bash):
#   The pass on its own:
#     1. A project that needs a native payload this machine lacks (as eng/desktop-native.targets asks of a per-OS project)
#        loads all the same, because the pass loads source only: exit code 0, no unresolved load, the file written whole.
#     2. A project that loads for no target OS: exit code 3, its unresolved load in the file and on the error output.
#        So is a project whose registration file does not bind (a reference that does not resolve, as in a project never
#        restored, where the registration calls would silently read as none): the pass names it and its first errors.
#     3. The file is replaced whole: written beside the earlier file and moved over it (a new file, not the earlier one
#        rewritten in place), so a reader never sees a partial file, and no temporary file is left.
#   The build step:
#     4. Every project loads: the build succeeds, gives the list's SHA-256 hash, and stamps the pass as current.
#     5. A project loads for no target OS: the build fails naming it, and the stamp of the earlier run is gone.
#     6. The next build runs the pass again and fails again; a failed pass is never taken as current.
#
#   eng/test-located-types.sh
set -euo pipefail

repo="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
fail() { echo "test-located-types.sh: FAIL $*" >&2; exit 1; }
ok() { echo "test-located-types.sh: ok  $*"; }

windows=false
case "$(uname -s)" in MINGW* | MSYS* | CYGWIN*) windows=true ;; esac
# A path as dotnet (a native program) reads it.
native() { if $windows; then cygpath -m "$1"; else printf '%s\n' "$1"; fi; }
# A file's identity (inode, or file ID on Windows): a file moved into place has a new one; a file rewritten in place keeps
# its own.
identity() { stat -c %i "$1" 2> /dev/null || stat -f %i "$1"; }

dotnet build "$(native "$repo/eng/located-types/LocatedTypes.csproj")" -c Release -o "$(native "$work/tool")" -nologo -v q > "$work/build.log" 2>&1 \
  || { cat "$work/build.log" >&2; fail "the pass did not build"; }

project() { # project <folder> [<target>]: a library project, with the given target in it
  mkdir -p "$1"
  cat > "$1/$(basename "$1").csproj" <<XML
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
  </PropertyGroup>
  ${2:-}
</Project>
XML
}
# Two fixture repositories: one whose every project loads, one with a project that loads for no target OS.
project "$work/loads/Good"
# As eng/desktop-native.targets fails a per-OS project whose native payload is not on this machine, but not a source-only
# load (eng/located-types/ProjectScan.cs, DeniceSourceOnlyLoad).
project "$work/loads/NeedsPayload" '<Target Name="PayloadCheck" BeforeTargets="PrepareForBuild"><Error Condition="'"'"'$(DeniceSourceOnlyLoad)'"'"' != '"'"'true'"'"'" Text="The pinned native payload is missing. Restore the target RID before building." /></Target>'
project "$work/broken/Good"
# A project broken for every OS: it fails before PrepareForBuild even for a source-only load.
project "$work/broken/Broken" '<Target Name="Broken" BeforeTargets="PrepareForBuild"><Error Text="This project is broken." /></Target>'
# A project that loads but whose registration file does not bind: Denice.Composition is not referenced.
project "$work/unbound/Unbound"
cat > "$work/unbound/Unbound/Registration.cs" <<'CS'
using Denice.Composition;

internal static class Registration
{
    internal static void Register(Registrar registrar) => registrar.Shared<object>(_ => new object());
}
CS

list() { # list <fixture repository>: its project list file, as the build step writes it
  find "$1" -name '*.csproj' | sort | while read -r file; do native "$file"; done > "$1.txt"
  native "$1.txt"
}
pass() { # pass <fixture repository> <output>; prints the exit code
  local code=0 projects
  projects="$(list "$1")"
  (cd "$1" && dotnet "$(native "$work/tool/LocatedTypes.dll")" "$(native "$2")" "osx-arm64;linux-x64" "$projects" > "$work/pass.log" 2>&1) || code=$?
  echo "$code"
}
no_temporary() { ! ls "$work"/out/*.tmp > /dev/null 2>&1 || fail "$1: a temporary file was left: $(ls "$work"/out/*.tmp)"; }
mkdir -p "$work/out"

code="$(pass "$work/loads" "$work/out/located.tsv")"
[ "$code" = 0 ] || { cat "$work/pass.log" >&2; fail "every project loads from source, yet the exit code is $code"; }
[ -f "$work/out/located.tsv" ] || fail "every project loads, yet no file was written"
! grep -q unresolved "$work/out/located.tsv" || { cat "$work/out/located.tsv" >&2; fail "a project that needs a payload did not load from source"; }
no_temporary "every project loads"
ok "a project that needs a native payload this machine lacks loads from source: exit code 0, nothing unresolved"

printf 'a line from an earlier run\n' > "$work/out/located.tsv"
earlier="$(identity "$work/out/located.tsv")"
code="$(pass "$work/broken" "$work/out/located.tsv")"
[ "$code" = 3 ] || { cat "$work/pass.log" >&2; fail "a project loads for no OS, yet the exit code is $code, not 3"; }
grep -q $'\tunresolved\tload at .*Broken.csproj' "$work/out/located.tsv" || { cat "$work/out/located.tsv" >&2; fail "the unresolved load is not in the file"; }
grep -q 'loaded for no target OS (Broken.csproj)' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the project it could not load"; }
grep -q 'This project is broken' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not say why the project did not load"; }
ok "a project loads for no OS: exit code 3, the unresolved load in the file and on the error output"
! grep -q 'a line from an earlier run' "$work/out/located.tsv" || fail "the earlier file was not replaced"
[ "$(identity "$work/out/located.tsv")" != "$earlier" ] || fail "the earlier file was rewritten in place, not replaced by a whole new file"
no_temporary "a project loads for no OS"
ok "the earlier file is replaced by a whole new file moved into place, no temporary file left"

code="$(pass "$work/unbound" "$work/out/unbound.tsv")"
[ "$code" = 3 ] || { cat "$work/pass.log" >&2; fail "a project's registration file does not bind, yet the exit code is $code, not 3"; }
grep -q 'loaded for no target OS (Unbound.csproj)' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the project whose registration file does not bind"; }
grep -q 'registration files do not bind: .*error CS0246' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not give the unresolved reference's error"; }
ok "a project whose registration file does not bind (an unresolved reference): exit code 3, named with its first errors"

step() { # step <fixture repository> <log>; prints the build's exit code
  local code=0
  dotnet msbuild "$(native "$repo/eng/binary-categories.proj")" -t:DeniceWriteLocatedTypes -nologo \
    "-p:DeniceRepoRoot=$(native "$1")/" "-p:_DeniceShippedOsRids=linux-x64" \
    "-p:_DeniceLocatedTypesToolDir=$(native "$work/tool")/" "-p:_DeniceLocatedTypesProjects=$(native "$work/step/projects.txt")" \
    "-p:_DeniceLocatedTypesFile=$(native "$work/step/located.tsv")" "-p:_DeniceLocatedTypesStamp=$(native "$work/step/located.stamp")" \
    > "$2" 2>&1 || code=$?
  echo "$code"
}
mkdir -p "$work/step"
stamp="$work/step/located.stamp"

code="$(step "$work/loads" "$work/step-loads.log")"
[ "$code" = 0 ] || { cat "$work/step-loads.log" >&2; fail "every project loads, yet the build step failed ($code)"; }
[ -f "$stamp" ] || { cat "$work/step-loads.log" >&2; fail "every project loads, yet the pass was not stamped as current"; }
grep -Eq 'Located types: .*located\.tsv SHA-256 [0-9A-Fa-f]{64}' "$work/step-loads.log" || { cat "$work/step-loads.log" >&2; fail "the build did not give the list's hash"; }
ok "build step, every project loads: the build succeeds, gives the list's hash, and stamps the pass"

touch -t 200001010000 "$stamp" # an earlier run's stamp, older than every fixture project, so the step runs
code="$(step "$work/broken" "$work/step-broken.log")"
[ "$code" != 0 ] || { cat "$work/step-broken.log" >&2; fail "a project loads for no OS, yet the build succeeded"; }
grep -Eq 'error.*loaded for no target OS \(Broken\.csproj\)' "$work/step-broken.log" || { cat "$work/step-broken.log" >&2; fail "the build failed without an error naming the project it could not load"; }
[ ! -e "$stamp" ] || fail "a project loads for no OS, yet the stamp of the earlier run is still there"
ok "build step, a project loads for no OS: the build fails naming it, and the earlier stamp is gone"

code="$(step "$work/broken" "$work/step-again.log")"
[ "$code" != 0 ] && grep -q 'loaded for no target OS (Broken.csproj)' "$work/step-again.log" \
  || { cat "$work/step-again.log" >&2; fail "the next build did not run the failed pass again"; }
[ ! -e "$stamp" ] || fail "the next build stamped a failed pass as current"
ok "build step, the next build runs the failed pass again and fails again"
