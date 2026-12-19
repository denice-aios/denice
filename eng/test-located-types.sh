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
#     4. Every project must load for every OS it is for. A per-OS project for another OS (eng/desktop-native.targets' RID
#        check, marked (DeniceNotThisOs)), and a project that depends on one, are not for that OS: exit code 0. Any other
#        failure on one OS fails the pass even though another OS loads the project: a load that fails, and a registration
#        file that does not bind.
#     5. The pass restores what it loads: project B, never restored, references project A only through project C (a
#        transitive project reference, which only the restore output carries, as Denice.Engine reaches
#        Denice.Composition), and B's Registration.cs uses A's Registrar; starting with no obj folders, B binds and its
#        registration is listed.
#   The build step:
#     6. Every project loads: the build succeeds, gives the list's SHA-256 hash, and stamps the pass as current.
#     7. A project loads for no target OS: the build fails naming it, and the stamp of the earlier run is gone.
#     8. The next build runs the pass again and fails again; a failed pass is never taken as current.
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

# The fixtures' own intermediate folders per target RID for a source-only load, as the repository's Directory.Build.props
# gives its projects, so the pass's loads for the target OSes, which run at once, never write the same file.
cat > "$work/Directory.Build.props" <<'XML'
<Project>
  <PropertyGroup Condition="'$(DeniceSourceOnlyLoad)' == 'true'">
    <BaseIntermediateOutputPath>obj/located/$(DenicePlatformRid)/</BaseIntermediateOutputPath>
    <DefaultItemExcludes>$(DefaultItemExcludes);obj/**</DefaultItemExcludes>
  </PropertyGroup>
</Project>
XML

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
# A per-OS project for macOS only, failing as eng/desktop-native.targets' RID check fails it for another OS, and a project
# that depends on it: neither is for linux-x64, and both load for osx-arm64.
macos_only='<Target Name="RidCheck" BeforeTargets="PrepareForBuild"><Error Condition="'"'"'$(DenicePlatformRid)'"'"' != '"'"'osx-arm64'"'"'" Text="Desktop RID $(DenicePlatformRid) does not match the osx platform assembly or its supported x64/arm64 architectures. (DeniceNotThisOs)" /></Target>'
project "$work/perOs/MacOnly" "$macos_only"
# A project for every OS that fails to load on linux-x64 only, for another reason than the RID check.
project "$work/oneOs/FailsOnLinux" '<Target Name="LinuxOnly" BeforeTargets="PrepareForBuild"><Error Condition="'"'"'$(DenicePlatformRid)'"'"' == '"'"'linux-x64'"'"'" Text="This project fails on linux-x64." /></Target>'
# composition <folder> [<more>]: a project with a Registrar of its own, as Denice.Composition's, and a package reference,
# as every repository project has.
composition() {
  project "$1" '<ItemGroup><PackageReference Include="System.CommandLine" Version="2.0.0" /></ItemGroup>'"${2:-}"
  cat > "$1/Registrar.cs" <<'CS'
namespace Denice.Composition;

public sealed class Registrar
{
    public void Shared<T>(System.Func<Registrar, T> factory) => _ = factory;
}
CS
}
# registers <folder> <reference condition> [<referenced project> [<more>]]: a project whose Registration.cs registers
# through ../Composition's Registrar, referencing ../Composition (or the given project, which reaches it).
registers() {
  project "$1" '<ItemGroup Condition="'"$2"'"><ProjectReference Include="'"${3:-../Composition/Composition.csproj}"'" /></ItemGroup><ItemGroup><PackageReference Include="System.CommandLine" Version="2.0.0" /></ItemGroup>'"${4:-}"
  cat > "$1/Registration.cs" <<'CS'
using Denice.Composition;

internal interface IThing;

internal sealed class Thing : IThing;

internal static class Registration
{
    internal static void Register(Registrar registrar) => registrar.Shared<IThing>(_ => new Thing());
}
CS
}
# The project depending on the per-OS MacOnly (for every OS) registers through a Registrar it references for osx-arm64
# only: on linux-x64 its Registration.cs does not bind, so it passes only if dependents of a per-OS project are skipped.
composition "$work/perOs/Composition"
registers "$work/perOs/OnMacOnly" "'\$(DenicePlatformRid)' == 'osx-arm64'" "../Composition/Composition.csproj" '<ItemGroup><ProjectReference Include="../MacOnly/MacOnly.csproj" /></ItemGroup>'
# A project whose Registration.cs binds on osx-arm64 only: its reference to the Registrar is there for that OS only.
composition "$work/bindsOneOs/Composition"
registers "$work/bindsOneOs/BindsOnMac" "'\$(DenicePlatformRid)' == 'osx-arm64'"
# Project B (Registers) reaching project A (Composition) only through project C (Between), never restored.
composition "$work/restores/Composition"
project "$work/restores/Between" '<ItemGroup><ProjectReference Include="../Composition/Composition.csproj" /></ItemGroup>'
registers "$work/restores/Registers" "true" "../Between/Between.csproj"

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
grep -q 'did not load for every target OS they are for (Broken.csproj)' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the project it could not load"; }
grep -q 'This project is broken' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not say why the project did not load"; }
ok "a project loads for no OS: exit code 3, the unresolved load in the file and on the error output"
! grep -q 'a line from an earlier run' "$work/out/located.tsv" || fail "the earlier file was not replaced"
[ "$(identity "$work/out/located.tsv")" != "$earlier" ] || fail "the earlier file was rewritten in place, not replaced by a whole new file"
no_temporary "a project loads for no OS"
ok "the earlier file is replaced by a whole new file moved into place, no temporary file left"

code="$(pass "$work/unbound" "$work/out/unbound.tsv")"
[ "$code" = 3 ] || { cat "$work/pass.log" >&2; fail "a project's registration file does not bind, yet the exit code is $code, not 3"; }
grep -q 'did not load for every target OS they are for (Unbound.csproj)' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the project whose registration file does not bind"; }
grep -q 'registration files do not bind: .*error CS0246' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not give the unresolved reference's error"; }
ok "a project whose registration file does not bind (an unresolved reference): exit code 3, named with its first errors"

code="$(pass "$work/perOs" "$work/out/perOs.tsv")"
[ "$code" = 0 ] || { cat "$work/pass.log" >&2; fail "a per-OS project and a project depending on it, for macOS only, yet the exit code is $code"; }
! grep -q unresolved "$work/out/perOs.tsv" || { cat "$work/out/perOs.tsv" >&2; fail "a per-OS project's other OS was reported"; }
ok "a per-OS project and a project depending on it are not for another OS: exit code 0, nothing unresolved"

code="$(pass "$work/oneOs" "$work/out/oneOs.tsv")"
[ "$code" = 3 ] || { cat "$work/pass.log" >&2; fail "a project fails to load on linux-x64 only, yet the exit code is $code, not 3"; }
grep -q 'FailsOnLinux.csproj: linux-x64: .*This project fails on linux-x64' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the load that failed on one OS"; }
ok "a project that fails to load on one OS fails the pass though another OS loads it"

code="$(pass "$work/bindsOneOs" "$work/out/bindsOneOs.tsv")"
[ "$code" = 3 ] || { cat "$work/pass.log" >&2; fail "a registration file does not bind on linux-x64 only, yet the exit code is $code, not 3"; }
grep -q 'BindsOnMac.csproj: linux-x64: its registration files do not bind: .*error CS0246' "$work/pass.log" || { cat "$work/pass.log" >&2; fail "the pass did not name the registration file that does not bind on one OS"; }
ok "a registration file that does not bind on one OS fails the pass though another OS binds it"

! find "$work/restores" -name obj | grep -q . || fail "the restore fixture has an obj folder before the pass"
code="$(pass "$work/restores" "$work/out/restores.tsv")"
[ "$code" = 0 ] || { cat "$work/pass.log" >&2; fail "a project never restored did not load through the pass's restore (exit code $code)"; }
grep -q $'^Registers\tlocated\tIThing$' "$work/out/restores.tsv" || { cat "$work/out/restores.tsv" >&2; fail "the registration of a project never restored is not listed"; }
ok "the pass restores what it loads: project B, never restored, binds through C to A, its registration listed"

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
grep -Eq 'error.*did not load for every target OS they are for \(Broken\.csproj\)' "$work/step-broken.log" || { cat "$work/step-broken.log" >&2; fail "the build failed without an error naming the project it could not load"; }
[ ! -e "$stamp" ] || fail "a project loads for no OS, yet the stamp of the earlier run is still there"
ok "build step, a project loads for no OS: the build fails naming it, and the earlier stamp is gone"

code="$(step "$work/broken" "$work/step-again.log")"
[ "$code" != 0 ] && grep -q 'did not load for every target OS they are for (Broken.csproj)' "$work/step-again.log" \
  || { cat "$work/step-again.log" >&2; fail "the next build did not run the failed pass again"; }
[ ! -e "$stamp" ] || fail "the next build stamped a failed pass as current"
ok "build step, the next build runs the failed pass again and fails again"
