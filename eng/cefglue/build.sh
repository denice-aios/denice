#!/usr/bin/env bash
# Builds DENICE's patched CefGlue managed binding (Xilium.CefGlue.dll, package CefGlue.Next.Core 156.8078.80-denice.3)
# from the exact upstream commit plus one reviewed patch (Tim approved 2026-11-29; handoff/linux-cef-paint/AMENDMENT.md).
# Only the managed C# binding is built. Native CEF and Chromium are not built or changed (cef.runtime.* 156.0.15 stays).
# Runs the patch's native-layout regression tests, packs deterministically, and records the package's SHA-256.
# --verify-output checks an existing output (from a cache or an earlier run) without rebuilding.
# --ensure keeps a verified output as it is and otherwise builds it (the MSBuild restore prerequisite and CI use it).
# Replace with an upstream fixed release: see eng/cefglue/README.md.
set -euo pipefail
usage() { echo 'Usage: build.sh --output DIR [--verify-output | --ensure] | build.sh --nuget-copy'; }
die() { echo "build.sh: $*" >&2; exit 1; }
output=""; verify_only=false; ensure=false; print_nuget_copy=false
while (($#)); do
  case "$1" in
    --output) (($# >= 2)) || { usage >&2; exit 2; }; output="$2"; shift 2;;
    --verify-output) verify_only=true; shift;;
    --ensure) ensure=true; shift;;
    --nuget-copy) print_nuget_copy=true; shift;;
    --help) usage; exit 0;; *) usage >&2; exit 2;;
  esac
done
[[ -n "$output" ]] || $print_nuget_copy || { usage >&2; exit 2; }
DOTNET="${DOTNET:-dotnet}"   # the pinned SDK (global.json); a job that installs .NET elsewhere passes its path
here=$(cd "$(dirname "$0")" && pwd -P)
repo=$(cd "$here/../.." && pwd -P)
UPSTREAM_URL=https://github.com/Deon-Berlin/CefGlue
UPSTREAM_COMMIT=7b75d2f3cb1da982bad84daceb7cdad8e72219d5
PATCH="$here/0001-linux-accelerated-paint-planes-inline.patch"
VERSION_PREFIX=156.8078.80
# Bump the suffix whenever the built bytes change (patch, build.sh or EXPECTED_DLL_SHA256): NuGet never re-extracts a
# version it already holds in its global packages folder. Directory.Packages.props pins the same version (checked below).
VERSION_SUFFIX=denice.3
PACKAGE="CefGlue.Next.Core.$VERSION_PREFIX-$VERSION_SUFFIX.nupkg"
# The reproducible identity is the binding assembly: Roslyn's deterministic build, with the work folder mapped to /_/,
# gives the same bytes on every host and run (the .nupkg zip itself carries timestamps). A different hash means the
# inputs or the pinned SDK changed. (ContinuousIntegrationBuild is not set: it replaces PathMap and leaves the absolute
# PDB path in the assembly. CI run 46209453362 got a different hash on each host; see also the targeting pack below.)
EXPECTED_DLL_SHA256=e4e23d5399587483f795946152a0e14135b7764b2a441d7cb2498cde15018e12
# The inputs that define the package; the record binds the output to them.
if command -v sha256sum > /dev/null; then SUM=(sha256sum); else SUM=(shasum -a 256); fi
inputs() { printf '%s\n%s\n' "$UPSTREAM_URL" "$UPSTREAM_COMMIT"; "${SUM[@]}" "$PATCH" "$here/build.sh" | awk '{print $1}'; }

# The folder NuGet extracts this package version to, as a path this shell can test (on Windows, `dotnet nuget locals`
# prints C:\...; run 46216571741 job 141202209975: Git Bash could not see it). Empty when NuGet reports no folder.
nuget_copy() {
  local root
  root="$("$DOTNET" nuget locals global-packages --list 2> /dev/null | sed -n 's/^global-packages: //p' | tr -d '\r')"
  [[ -n "$root" ]] || return 0
  if command -v cygpath > /dev/null; then root="$(cygpath -u "$root")"; fi
  echo "${root%/}/cefglue.next.core/$VERSION_PREFIX-$VERSION_SUFFIX"
}

verify() {
  [[ -f "$output/$PACKAGE" && -f "$output/$PACKAGE.sha256" && -f "$output/inputs.txt" ]] || die "$output has no complete patched CefGlue package; run eng/cefglue/build.sh --output $output"
  diff -q <(inputs) "$output/inputs.txt" > /dev/null || die "$output was built from different inputs (upstream commit, patch or build.sh changed); rebuild"
  ( cd "$output" && "${SUM[@]}" -c "$PACKAGE.sha256" > /dev/null ) || die "$output/$PACKAGE does not match its recorded SHA-256"
  local dll
  dll=$("$(command -v python3 || command -v python)" -c 'import sys,zipfile,hashlib; print(hashlib.sha256(zipfile.ZipFile(sys.argv[1]).read("lib/net10.0/Xilium.CefGlue.dll")).hexdigest())' "$output/$PACKAGE") \
    || die "cannot read Xilium.CefGlue.dll from $output/$PACKAGE"
  [[ "$dll" == "$EXPECTED_DLL_SHA256" ]] || die "Xilium.CefGlue.dll is $dll, not the reproducible $EXPECTED_DLL_SHA256"
  grep -q "<PackageVersion Include=\"CefGlue.Next.Core\" Version=\"$VERSION_PREFIX-$VERSION_SUFFIX\"" "$repo/Directory.Packages.props" \
    || die "Directory.Packages.props does not pin CefGlue.Next.Core $VERSION_PREFIX-$VERSION_SUFFIX"
  # A copy of this exact package already extracted by NuGet must hold the same assembly; NuGet would otherwise keep using
  # stale bytes under the same version. Replace only that one package folder.
  local cached
  cached="$(nuget_copy)"
  if [[ -n "$cached" && -f "$cached/lib/net10.0/Xilium.CefGlue.dll" ]]; then
    if [[ "$("${SUM[@]}" "$cached/lib/net10.0/Xilium.CefGlue.dll" | cut -d' ' -f1)" != "$EXPECTED_DLL_SHA256" ]]; then
      rm -rf -- "$cached"
      echo "build.sh: removed a stale NuGet copy of CefGlue.Next.Core $VERSION_PREFIX-$VERSION_SUFFIX at $cached"
    fi
  fi
  echo "build.sh: verified $output/$PACKAGE (package $(cut -d' ' -f1 "$output/$PACKAGE.sha256"), Xilium.CefGlue.dll $dll)"
}
if $print_nuget_copy; then nuget_copy; exit 0; fi
if $verify_only; then verify; exit 0; fi
if $ensure && ( verify ) 2> /dev/null; then exit 0; fi
# The binding's own build must not re-enter DENICE's restore prerequisite (eng/cefglue/cefglue.targets).
export DENICE_CEFGLUE_BUILD=1

# The work folder sits inside the repository (ignored eng/obj/), so the pinned .NET SDK (global.json) builds it.
work="$repo/eng/obj/cefglue-src"
[[ ! -e "$work" ]] || rm -rf -- "$work"
mkdir -p "$work" "$output"
git -C "$work" init -q
# Upstream's bytes exactly, on every host: Git for Windows converts line endings by default, which would change the
# sources (and the assembly's PDB checksum).
git -C "$work" config core.autocrlf false
git -C "$work" config core.eol lf
git -C "$work" fetch -q --depth 1 "$UPSTREAM_URL" "$UPSTREAM_COMMIT"
git -C "$work" checkout -q FETCH_HEAD
[[ "$(git -C "$work" rev-parse HEAD)" == "$UPSTREAM_COMMIT" ]] || die "upstream commit mismatch"
git -C "$work" apply --check "$PATCH" || die "the patch does not apply to upstream $UPSTREAM_COMMIT"
git -C "$work" apply "$PATCH"
# The same deterministic properties for the test build and the pack, so the tested assembly is the packed one.
# The compiler sees native paths: under Git Bash on Windows `pwd` gives /d/a/..., the compiler D:\a\... (run 46214671772:
# the D: and C: Windows runners each produced their own hash), so the map also names the Windows form.
pathmap="$work=/_/"
# (%2C is an escaped comma: on the command line MSBuild would read a bare comma as the next property.)
if command -v cygpath > /dev/null; then pathmap="$(cygpath -w "$work")=/_/%2C$pathmap"; fi
packs="$work/.nuget-targeting-packs"
if command -v cygpath > /dev/null; then packs="$(cygpath -w "$packs")"; fi
# Each OS's SDK installs its own build of the reference pack, so compiling against it gives a different assembly per host
# (the PDB id records each reference's MVID). An empty targeting-pack root makes the SDK restore the official
# Microsoft.NETCore.App.Ref package of the same pinned version from nuget.org, byte-identical everywhere. (Package-
# pruning data ships in that installed pack, so restore proceeds without it; the binding has no package references.)
# No PDB (upstream's package ships none either): MSBuild writes its generated AssemblyInfo/AssemblyAttributes sources with
# the host's line endings, and the PDB's checksums of them, through the PDB id, changed the assembly on Windows only
# (run 46215946362: both Windows runners e83537be..., macOS and Linux 3cc9ad5a...).
deterministic=(-p:Deterministic=true -p:DebugType=none -p:PathMap="$pathmap" -p:NetCoreTargetingPackRoot="$packs" -p:AllowMissingPrunePackageData=true)
"$DOTNET" test "$work/CefGlue.Interop.Tests/CefGlue.Interop.Tests.csproj" -c Release --nologo "${deterministic[@]}"
"$DOTNET" pack "$work/CefGlue/CefGlue.csproj" -c Release --nologo -o "$output" \
  -p:VersionPrefix="$VERSION_PREFIX" -p:VersionSuffix="$VERSION_SUFFIX" \
  "${deterministic[@]}"
cp "$here/LICENSE.txt" "$output/CefGlue-LICENSE.txt"
( cd "$output" && "${SUM[@]}" "$PACKAGE" > "$PACKAGE.sha256" )
inputs > "$output/inputs.txt"
verify
