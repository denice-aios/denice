#!/usr/bin/env bash
# Builds DENICE's patched CefGlue managed binding (Xilium.CefGlue.dll, package CefGlue.Next.Core 156.8078.80-denice.1)
# from the exact upstream commit plus one reviewed patch (Tim approved 2026-11-29; handoff/linux-cef-paint/AMENDMENT.md).
# Only the managed C# binding is built. Native CEF and Chromium are not built or changed (cef.runtime.* 156.0.15 stays).
# Runs the patch's native-layout regression tests, packs deterministically, and records the package's SHA-256.
# --verify-output checks an existing output (from a cache or an earlier run) without rebuilding.
# --ensure keeps a verified output as it is and otherwise builds it (the MSBuild restore prerequisite and CI use it).
# Replace with an upstream fixed release: see eng/cefglue/README.md.
set -euo pipefail
usage() { echo 'Usage: build.sh --output DIR [--verify-output | --ensure]'; }
die() { echo "build.sh: $*" >&2; exit 1; }
output=""; verify_only=false; ensure=false
while (($#)); do
  case "$1" in
    --output) (($# >= 2)) || { usage >&2; exit 2; }; output="$2"; shift 2;;
    --verify-output) verify_only=true; shift;;
    --ensure) ensure=true; shift;;
    --help) usage; exit 0;; *) usage >&2; exit 2;;
  esac
done
[[ -n "$output" ]] || { usage >&2; exit 2; }
DOTNET="${DOTNET:-dotnet}"   # the pinned SDK (global.json); a job that installs .NET elsewhere passes its path
here=$(cd "$(dirname "$0")" && pwd -P)
repo=$(cd "$here/../.." && pwd -P)
UPSTREAM_URL=https://github.com/Deon-Berlin/CefGlue
UPSTREAM_COMMIT=7b75d2f3cb1da982bad84daceb7cdad8e72219d5
PATCH="$here/0001-linux-accelerated-paint-planes-inline.patch"
VERSION_PREFIX=156.8078.80
VERSION_SUFFIX=denice.1
PACKAGE="CefGlue.Next.Core.$VERSION_PREFIX-$VERSION_SUFFIX.nupkg"
# The reproducible identity is the binding assembly: Roslyn's deterministic build gives the same bytes on every run
# (the .nupkg zip itself carries timestamps). A different hash means the inputs or the pinned SDK changed.
EXPECTED_DLL_SHA256=38697b700b6344995be8dc84baa56d950a8c601b2cf5ea3e048948489571aec1
# The inputs that define the package; the record binds the output to them.
if command -v sha256sum > /dev/null; then SUM=(sha256sum); else SUM=(shasum -a 256); fi
inputs() { printf '%s\n%s\n' "$UPSTREAM_URL" "$UPSTREAM_COMMIT"; "${SUM[@]}" "$PATCH" "$here/build.sh" | awk '{print $1}'; }

verify() {
  [[ -f "$output/$PACKAGE" && -f "$output/$PACKAGE.sha256" && -f "$output/inputs.txt" ]] || die "$output has no complete patched CefGlue package; run eng/cefglue/build.sh --output $output"
  diff -q <(inputs) "$output/inputs.txt" > /dev/null || die "$output was built from different inputs (upstream commit, patch or build.sh changed); rebuild"
  ( cd "$output" && "${SUM[@]}" -c "$PACKAGE.sha256" > /dev/null ) || die "$output/$PACKAGE does not match its recorded SHA-256"
  local dll
  dll=$("$(command -v python3 || command -v python)" -c 'import sys,zipfile,hashlib; print(hashlib.sha256(zipfile.ZipFile(sys.argv[1]).read("lib/net10.0/Xilium.CefGlue.dll")).hexdigest())' "$output/$PACKAGE") \
    || die "cannot read Xilium.CefGlue.dll from $output/$PACKAGE"
  [[ "$dll" == "$EXPECTED_DLL_SHA256" ]] || die "Xilium.CefGlue.dll is $dll, not the reproducible $EXPECTED_DLL_SHA256"
  echo "build.sh: verified $output/$PACKAGE (package $(cut -d' ' -f1 "$output/$PACKAGE.sha256"), Xilium.CefGlue.dll $dll)"
}
if $verify_only; then verify; exit 0; fi
if $ensure && ( verify ) 2> /dev/null; then exit 0; fi
# The binding's own build must not re-enter DENICE's restore prerequisite (eng/cefglue/cefglue.targets).
export DENICE_CEFGLUE_BUILD=1

# The work folder sits inside the repository (ignored eng/obj/), so the pinned .NET SDK (global.json) builds it.
work="$repo/eng/obj/cefglue-src"
[[ ! -e "$work" ]] || rm -rf -- "$work"
mkdir -p "$work" "$output"
git -C "$work" init -q
git -C "$work" fetch -q --depth 1 "$UPSTREAM_URL" "$UPSTREAM_COMMIT"
git -C "$work" checkout -q FETCH_HEAD
[[ "$(git -C "$work" rev-parse HEAD)" == "$UPSTREAM_COMMIT" ]] || die "upstream commit mismatch"
git -C "$work" apply --check "$PATCH" && git -C "$work" apply "$PATCH"
"$DOTNET" test "$work/CefGlue.Interop.Tests/CefGlue.Interop.Tests.csproj" -c Release --nologo
"$DOTNET" pack "$work/CefGlue/CefGlue.csproj" -c Release --nologo -o "$output" \
  -p:VersionPrefix="$VERSION_PREFIX" -p:VersionSuffix="$VERSION_SUFFIX" \
  -p:ContinuousIntegrationBuild=true -p:Deterministic=true -p:PathMap="$work=/_/"
cp "$here/LICENSE.txt" "$output/CefGlue-LICENSE.txt"
( cd "$output" && "${SUM[@]}" "$PACKAGE" > "$PACKAGE.sha256" )
inputs > "$output/inputs.txt"
verify
