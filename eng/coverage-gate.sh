#!/usr/bin/env bash
#
# The coverage gate (decisions threshold-75-hard-gate, covered-assemblies), evaluated independently per target.
#
# Approved rule (Tim, 2026-11-28): "75% is independently per OS AND CPU across macOS-x64, macOS-arm64, Windows-x64,
# Windows-arm64, Linux-x64, Linux-arm64. Multiple runs may combine only within the same target and matching source/build
# evidence. Intel Mac coverage cannot raise Windows or Apple Silicon coverage; no cross-architecture pooling."
#
# For ONE target (--target) the gate merges only that target's ordinary cobertura reports with ReportGenerator and
# enforces, on every branch and every stage (there are no branch-dependent exemptions):
#   aggregate                          Engine + Denice.Runtime + Denice.Updates + Denice.CrossPlatform + Denice.Boundaries
#                                      + Denice.Desktop (the shared desktop core) + Denice.Desktop.Native (its CEF library
#                                      owner) + Denice.Yaml (the strict YAML reader)
#                                      + Denice.Scripting (the diagnostics script language) + Denice.Settings (the settings
#                                      door, catalog and providers),
#                                      at 75% line coverage.
#   the per-OS implementation          Denice.CrossPlatform.MacOS at a locked 65% floor (osx-arm64, issue #116) and at 75%
#                                      (osx-x64); Denice.CrossPlatform.Windows (win-*) and Denice.CrossPlatform.Linux
#                                      (linux-*) at 75%.
#   the per-OS native owners            Denice.CrossPlatform.Windows.Native (the Win32 window, COM runtime and loaded-module
#                                      owners: user32, shcore, ole32, kernel32 GetModuleHandleW; and, since the Windows
#                                      hardware assembly merged into it, the D3D11, ANGLE, Skia GPU and Media Foundation
#                                      adapters) at 75% on win-x64 (NOT COUNTED on win-arm64, which has no GPU run), merged with the same-target, same-tree
#                                      Azure T4 GPU run's hardware coverage on win-x64 when it is supplied (--hardware).
#   the per-OS device-backed assemblies Denice.CrossPlatform.MacOS.Native (the Objective-C runtime, Core Foundation and
#                                      native-memory owners, and the GPU, GPU-window and video-encode adapters, Option A,
#                                      merged from the macOS hardware assembly) at 75% on osx-arm64, whose run has a GPU
#                                      and runs the GPU tests. On osx-x64 (no GPU hardware, Category!=GpuHardware) it is
#                                      NOT COUNTED: the gate prints its name and coverable line count and leaves it out.
#                                      Denice.CrossPlatform.Linux.Native (the X11 display, PulseAudio and ALSA owners, and
#                                      the EGL/GLES, CUDA and GStreamer owners merged from the Linux hardware assembly) at
#                                      75% (raised from the locked 50% floor of issue #103) on linux-x64 ONLY when the same-target, same-tree T4
#                                      GPU run's hardware coverage is merged (--hardware): its calls need the display,
#                                      audio server and GPU only the GPU run has. A linux-x64 gate without it, and every
#                                      linux-arm64 gate (no GPU runner), report it as NOT COUNTED.
#   the shared POSIX implementation    Denice.CrossPlatform.Posix and its native owner assembly Denice.CrossPlatform.Posix.Native
#                                      (the libc file calls), each at 75% on the four POSIX targets (osx-*, linux-*), from
#                                      the ordinary reports (core-layering design, step 13). Windows builds neither.
#   the central service lookup         Denice.Composition at 75% on its own, on every target, from the ordinary reports
#                                      (Tim, 2026-12-01: "Require 75% for the lookup"; "Keep the existing shared-library
#                                      minimum as well."). It is not part of the aggregate, which stays as it was.
# Temporary floors (Tim, 2026-11-29, approved as written): "enforce platform coverage floors Linux 40% both
# architectures, Windows 55% both architectures; Mac and aggregate remain 75%. Remove branch-dependent NOT EVALUATED
# exemptions so numeric gates are enforced." Restoring 75% per architecture is tracked in issue #19 (Linux) and
# issue #20 (Windows); each floor returns to 75% when its issue is resolved. osx-x64 (Tim, 2026-11-29): "Set osx-x64 to
# 50.61% until we can fix the other problem": it runs on GitHub's hosted Intel Mac without the GPU tests, which measured
# 50.61% (CI 46332182807); restoring 75% is issue #25. Raised to 60.47%, the measured value once the GPU and encoder
# native calls moved to Denice.CrossPlatform.MacOS.Hardware and the logic got unit tests (CI 46343285115; Tim,
# 2026-11-30: "WE can move the floor with it").
# osx-x64 at 49.30% (issue #25): the value CI measured, rounded down (run 46492769918), once step 11's proof and diagnostics seams
# moved out of Denice.CrossPlatform.MacOS.
# osx-arm64 at 72.63% (issue #81): the value CI measured, rounded down (run 46575350241), once the real-time audio
# scenarios (browser-audio, recovery-audio) were skipped on the hosted runner; it returns to 75% when they run on real
# Mac hardware.
# LOCKED (Tim, 2026-12-01): "I WANT them set and LOCKED now and if we misS THE code must get fixed." Set by Tim: osx-arm64
# MacOS 65% (issue #116; measured 65.58%) and linux-x64 Linux.Native 50% with GPU coverage (issue #103; measured 52.21%).
# Floors are never lowered; a miss means fixing the code or tests. The history below is how they got here.
# osx-arm64 at 65.39% (issues #81 and #25): the value CI measured, rounded down (run 46585116822), once steps 10-11 part 2
# moved the macOS audio redirection's native code out of Denice.CrossPlatform.MacOS into Denice.CrossPlatform.MacOS.Native.
# Linux (issue #19) and osx-x64 (issue #25) back at 75%, each floor returning "to 75% when its issue is resolved": CI
# measured Denice.CrossPlatform.Linux at 77.94% (1569/2013) on linux-x64 and linux-arm64 and Denice.CrossPlatform.MacOS
# at 85.43% (809/947) on osx-x64 (run 46603059099), once the CEF desktop fixtures ran with software graphics on the
# hosted runners (PR #63).
# Windows (issue #20): 75% on win-x64 when the Azure T4 GPU run's same-tree hardware coverage is merged; otherwise (the
# hosted runners have no GPU) the value CI measured, rounded down: 74.96% on win-x64 and win-arm64 (1782/2377 = 74.968%,
# run 46603059099; Tim, 2026-11-30: "WE can move the floor with it"). Lowered to 74.92% on both, the value merge-queue
# run 46609546338 measured on win-arm64, rounded down (1781/2377 = 74.926%; its only failure; issue #20).
# Windows back at 75% on win-x64 and win-arm64, with or without GPU coverage (issue #20; Tim, 2026-12-01: "I WANT them
# set and LOCKED now and if we misS THE code must get fixed"): run 46754037229 measured Denice.CrossPlatform.Windows at
# 86.03% (2044/2376) on both, the same lines on both, once the mixer output's Stop exit and full-buffer path stopped
# depending on thread timing (run 46750334831: 1781/2376 on both) and the COM-facing classes were tested through their
# vtables.
# Denice.CrossPlatform.Linux.Native on linux-x64 with the T4 GPU run's hardware coverage merged (issue #19): the value CI
# measured, rounded down (342/655 = 52.213%, run 46687020736 with GPU proof 46687338860; its only failure; Tim,
# 2026-11-30: "WE can move the floor with it"), the first linux-x64 run whose hardware coverage merged, once the gate
# resolved the GPU report's /_/src/ source root (PR #102). Ordinary tests alone measured 255/655 = 38.93%.
#
# Target tag: every ordinary report must sit under TestResults/<rid>/ (Directory.Build.props puts each `dotnet test`
# run there when DENICE_COVERAGE_TARGET=<rid> is set). A report with no such tag, or tagged with another target, is
# REFUSED (exit 1) — reports of different targets are never pooled. vstest's TRX attachment copies
# (<deployment>/In/<host>/coverage.cobertura.xml, byte-identical to the <guid>/ report) are skipped, so each run counts
# once; of several runs of one test project, only the newest (the current run) is merged.
#
# Hardware coverage (optional, --hardware): the reports of a GPU run's coverage pass (one for each batch of fixtures,
# eng/gpu-coverage-batches.json) for the SAME target and the SAME source tree (one binding.json: target, tree_sha ==
# `git rev-parse HEAD^{tree}`) are merged into the per-OS number; anything else is refused. Every report's file paths are resolved against its <source> roots, then normalized to repo-relative before
# merging (checkout roots differ between machines; the source-less hardware payload's root is `/_/src/` and its file
# names carry no `src/`; generated files live under `obj/<cfg>/<tfm>[/<rid>]/`), so one
# source line is one coverable line whichever machine measured it. A hardware report whose coverable line set for the
# per-OS assembly differs from the ordinary one is a FAIL (it measured different code).
#
# The gate FAILS loudly when a required assembly is absent from the merged report, so an un-instrumented assembly can
# never be silently dropped from the number.
#
# Coverage record (optional, --json <file>): once the numbers exist, the gate also writes them to <file>
# (coverage-<rid>.json, docs/feature-release-tracking-spec.html "How much code ran on each system?"), whatever the
# verdict, so a failed build's coverage is still kept. It changes no floor, line or verdict. The file holds the target and
# source tree; each module's covered and testable lines as the gate counted them, its set, whether it counts, its floor
# and its result; the total of the counted modules; the .runsettings Exclude filters; the production .NET assemblies
# (eng/obj/binary-categories.yaml, written by the build) that the .runsettings Include does not instrument, or null when
# that file is absent; the hardware binding when hardware coverage was merged; the GitHub run, attempt and job that
# wrote it; and, per test project, the origin.json a reused result or a restored artifact carries (null: produced in its
# own test job).
#
# Exit codes: 0 every check passed; 1 a check failed, an input was refused or the coverage record could not be written;
# 2 usage.
#
# Usage: eng/coverage-gate.sh --target <rid> [--hardware <dir>] [--json <file>] <report-dir>
set -euo pipefail

# The floors are HARD, with NO environment override (decisions threshold-75-hard-gate,
# coverage-threshold-hard-no-override): a failing coverage run has the same standing as a failing test and cannot be
# knobbed down for a green build. 75% everywhere except the temporary per-OS floors below (issues #20, #25, #81).
MIN=75

usage() {
  echo "usage: eng/coverage-gate.sh --target <osx-arm64|osx-x64|win-x64|win-arm64|linux-x64|linux-arm64> [--hardware <dir>] [--json <file>] <report-dir>" >&2
  exit 2
}

TARGET="" HARDWARE_DIR="" JSON_OUT="" REPORT_ARG=""
while [ "$#" -gt 0 ]; do
  case "$1" in
    --target) [ "$#" -ge 2 ] || usage; TARGET="$2"; shift 2 ;;
    --hardware) [ "$#" -ge 2 ] && [ -z "$HARDWARE_DIR" ] || usage; HARDWARE_DIR="$2"; shift 2 ;;
    --json) [ "$#" -ge 2 ] && [ -z "$JSON_OUT" ] || usage; JSON_OUT="$2"; shift 2 ;;
    -*) usage ;;
    *) [ -z "$REPORT_ARG" ] || usage; REPORT_ARG="$1"; shift ;;
  esac
done
[ -n "$TARGET" ] && [ -n "$REPORT_ARG" ] || usage

# The shared POSIX implementation the macOS and Linux libraries both reference, and its native owner assembly — each
# gated on its own at $MIN on the four POSIX targets only (Windows builds neither). A space-separated list.
POSIX_SHARED="Denice.CrossPlatform.Posix Denice.CrossPlatform.Posix.Native"

# The central service lookup: gated on its own at $MIN on every target (not pooled into the aggregate).
LOOKUP=Denice.Composition

# The six targets: each one's per-OS implementation and its floor (PER_OS_MIN), its OS's hardware assembly with whether this target's run has GPU hardware to count it (HARDWARE_COUNTED), and the
# shared POSIX implementation where the target builds it.
# HARDWARE is a space-separated list: the OS's device-backed assemblies, each gated on its own. HARDWARE_COUNTED is yes,
# no, or with-hardware-report (counted only when a GPU run's hardware coverage is merged).
MAC_DEVICE_BACKED=(Denice.CrossPlatform.MacOS.Native)
LINUX_DEVICE_BACKED=(Denice.CrossPlatform.Linux.Native)
# The Windows native-owner assembly: counted at 75% on win-x64 (OWNER_NATIVE), merged with the GPU run's hardware
# coverage when it is supplied; on win-arm64 (no GPU run) it is gated as device-backed and reported NOT COUNTED.
WINDOWS_OWNER_NATIVE=Denice.CrossPlatform.Windows.Native
# HARDWARE_FLOORS: space-separated name=floor pairs for device-backed assemblies held below HARDWARE_MIN (issue #19).
HARDWARE="" HARDWARE_MIN=$MIN HARDWARE_FLOORS="" HARDWARE_COUNTED=no OWNER_NATIVE="" OWNER_NATIVE_NO_GPU_MIN=$MIN
case "$TARGET" in
  osx-arm64) PER_OS=Denice.CrossPlatform.MacOS; PER_OS_MIN=65; HARDWARE="${MAC_DEVICE_BACKED[*]}"; HARDWARE_COUNTED=yes; POSIX=$POSIX_SHARED ;;
  osx-x64) PER_OS=Denice.CrossPlatform.MacOS; PER_OS_MIN=$MIN; HARDWARE="${MAC_DEVICE_BACKED[*]}"; POSIX=$POSIX_SHARED ;;
  # Windows.Native on win-x64: 75% when this run's same-tree Windows GPU coverage is merged; 70% on a run without it
  # (runs into working do not run the Windows GPU job), so every PR passes, until its GPU and Media Foundation code is
  # behind testable interfaces (issue #237; approved by Tim, 2026-12-14).
  win-x64) PER_OS=Denice.CrossPlatform.Windows; PER_OS_MIN=$MIN; OWNER_NATIVE=$WINDOWS_OWNER_NATIVE; OWNER_NATIVE_NO_GPU_MIN=70; POSIX="" ;;
  # win-arm64 has no GPU runner: since the Windows hardware assembly merged into Windows.Native, its GPU code is never
  # exercised there, so Windows.Native is NOT COUNTED on win-arm64, the same rule as Linux.Native on linux-arm64. It is
  # still counted at 75% on win-x64 (approved by Tim, 2026-12-14).
  win-arm64) PER_OS=Denice.CrossPlatform.Windows; PER_OS_MIN=$MIN; HARDWARE=$WINDOWS_OWNER_NATIVE; POSIX="" ;;
  # Linux.Native on linux-x64 back at 75% (issue #103): CI measured 79.65% (2086/2619, run 49438223850) with the GPU
  # run's coverage merged; every assembly measuring over 75% is held at 75% (approved by Tim, 2026-12-14).
  linux-x64) PER_OS=Denice.CrossPlatform.Linux; PER_OS_MIN=$MIN; HARDWARE="${LINUX_DEVICE_BACKED[*]}"; HARDWARE_COUNTED=with-hardware-report; POSIX=$POSIX_SHARED ;;
  linux-arm64) PER_OS=Denice.CrossPlatform.Linux; PER_OS_MIN=$MIN; HARDWARE="${LINUX_DEVICE_BACKED[*]}"; POSIX=$POSIX_SHARED ;;
  *) echo "::error::coverage-gate: unknown target '$TARGET'." >&2; usage ;;
esac

# Every .Hardware or .Native assembly the gate reports: each device-backed one counted on a target whose run has GPU
# hardware and otherwise named NOT COUNTED with its coverable line count, and the Windows native owners counted on every
# Windows target. The counted-set self-check requires the instrumented .Hardware/.Native assemblies to be exactly these,
# so a new one is never measured and then silently ignored.
HARDWARE_GATED=("${MAC_DEVICE_BACKED[@]}" "${LINUX_DEVICE_BACKED[@]}" "$WINDOWS_OWNER_NATIVE")

# Resolve the report directory to an absolute path so report paths survive the ReportGenerator run below regardless of
# the working directory.
REPORT_DIR="$(cd "$REPORT_ARG" && pwd)"
[ -z "$HARDWARE_DIR" ] || HARDWARE_DIR="$(cd "$HARDWARE_DIR" && pwd)"
[ -z "$JSON_OUT" ] || JSON_OUT="$(mkdir -p "$(dirname "$JSON_OUT")" && cd "$(dirname "$JSON_OUT")" && pwd)/$(basename "$JSON_OUT")"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(dirname "$SCRIPT_DIR")"
# The exact source tree this gate runs on: hardware coverage is accepted only when bound to the same tree.
TREE="$(git -C "$REPO_ROOT" rev-parse 'HEAD^{tree}' 2>/dev/null || echo unknown)"

# The aggregate counted set — the single source of truth, shared by the counted-set self-check below and the gate math
# at the end. Denice Runtime builds as `Denice.Runtime.dll` (assembly `Denice.Runtime`).
AGGREGATE=(Denice.Engine Denice.Runtime Denice.Updates Denice.CrossPlatform Denice.Boundaries Denice.Desktop Denice.Desktop.Native Denice.Yaml Denice.Scripting Denice.Settings)

# Resolve the Python used for the self-check, report selection, and the gate math below.
PYTHON="python3"
command -v python3 >/dev/null 2>&1 || PYTHON="python"

# Working files: the normalized reports, ReportGenerator's summaries and what the coverage record (--json) is made from.
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# Counted-set consistency self-check (decision counted-set-consistency-check). Every instrumented product assembly must
# be gated SOMEWHERE, or it is measured and then silently ignored (under-measured). Parse the .runsettings <Include>
# set, split it into the per-OS implementations (the .MacOS/.Linux/.Windows suffix, each gated on its own targets), the
# shared POSIX implementation (gated on the POSIX targets) and everything else, and assert "everything else" is exactly
# the AGGREGATE list and the shared POSIX implementation is instrumented — so the instrumented set equals the union of
# the aggregate-gated set, the per-OS-gated set and the POSIX-gated set. Runs before any report work so a drift fails the gate fast, with
# no coverage run needed. This is the direction the report-presence check does NOT catch (that one fails on a gated but
# un-instrumented assembly; this fails on an instrumented but un-gated one).
RUNSETTINGS="$REPO_ROOT/.runsettings"
"$PYTHON" - "$RUNSETTINGS" "${AGGREGATE[*]}" "${HARDWARE_GATED[*]}" "$POSIX_SHARED" "$LOOKUP" "$WORK/runsettings.json" <<'PY'
import json, re, sys

runsettings_path, aggregate_joined, hardware_joined, posix_joined, lookup, filters_path = sys.argv[1:7]
aggregate = set(aggregate_joined.split())
hardware_gated = set(hardware_joined.split())
posix_shared = set(posix_joined.split())

text = open(runsettings_path).read()

def assemblies(element):
    """The assemblies one coverlet filter element names, each as `[Name]*`; None when the element is absent."""
    found = re.search(r"<%s>(.*?)</%s>" % (element, element), text, re.DOTALL)
    return set(re.findall(r"\[([^\]]+)\]\*", found.group(1))) if found else None

included = assemblies("Include")
if included is None:
    sys.stderr.write("::error::counted-set: could not find <Include> in %s.\n" % runsettings_path)
    sys.exit(1)
# The filters, for the coverage record (--json): which assemblies are instrumented, and which are excluded on purpose.
with open(filters_path, "w") as out:
    json.dump({"include": sorted(included), "exclude": sorted(assemblies("Exclude") or set())}, out)

# The shared desktop core's native owner (Denice.Desktop.Native) is the same on every OS, so it is aggregate, not
# device-backed.
hardware = {name for name in included if name.endswith((".Hardware", ".Native"))} - posix_shared - aggregate
per_os = {name for name in included if name.endswith((".MacOS", ".Linux", ".Windows"))}
everything_else = included - per_os - hardware - posix_shared - {lookup}

if hardware != hardware_gated:
    sys.stderr.write(
        "::error::counted-set consistency: the instrumented device-backed assemblies %s are not the device-backed assemblies "
        "the gate reports %s (an instrumented assembly would be measured but reported nowhere).\n"
        % (sorted(hardware), sorted(hardware_gated)))
    sys.exit(1)
if lookup not in included:
    sys.stderr.write(
        "::error::counted-set consistency: the central service lookup %s is gated on every target but is not in the "
        ".runsettings Include set (it would be gated but never measured).\n" % lookup)
    sys.exit(1)
if not posix_shared <= included:
    sys.stderr.write(
        "::error::counted-set consistency: the shared POSIX assemblies %s are gated on the POSIX targets but %s are not "
        "in the .runsettings Include set (they would be gated but never measured).\n"
        % (sorted(posix_shared), sorted(posix_shared - included)))
    sys.exit(1)

if everything_else != aggregate:
    sys.stderr.write(
        "::error::counted-set consistency: the non-per-OS Include set %s does not equal the AGGREGATE set %s "
        "(an instrumented assembly would be measured but gated nowhere).\n"
        % (sorted(everything_else), sorted(aggregate)))
    sys.exit(1)

sys.stderr.write(
    "coverage-gate: counted-set consistency OK (non-per-OS Include == AGGREGATE == %s; per-OS == %s; hardware == %s; POSIX == %s; lookup == %s).\n"
    % (sorted(aggregate), sorted(per_os), sorted(hardware), sorted(posix_shared), lookup))
PY

# Select this target's ordinary reports; refuse untagged and other-target reports. Every test project
# (tests/*/*.Tests.csproj) must have contributed one: a test run that passed but wrote no coverage report (seen on
# win-arm64, CI 46339799816: Denice.Tests passed 349 tests and produced no report) fails here by name, instead of
# showing up as a misleading low percentage.
EXPECTED_PROJECTS="$(cd "$REPO_ROOT" && ls tests/*/*.Tests.csproj | xargs -n1 basename | sed 's/\.csproj$//' | sort | tr '\n' ' ')"
"$PYTHON" - "$REPORT_DIR" "$TARGET" "$WORK/reports.txt" "$EXPECTED_PROJECTS" <<'PY'
import os, sys

report_dir, target, out_path, expected_projects = sys.argv[1], sys.argv[2], sys.argv[3], sys.argv[4].split()
TARGETS = {"osx-arm64", "osx-x64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"}
newest = {}   # TestResults/RID/PROJECT directory: (mtime, path) of its latest report
stale, refused = [], []
for root, _dirs, files in os.walk(report_dir):
    if "coverage.cobertura.xml" not in files:
        continue
    path = os.path.join(root, "coverage.cobertura.xml")
    parts = os.path.normpath(path).split(os.sep)
    # The vstest TRX logger copies each attachment to RESULTS/DEPLOYMENT/In/HOST/; the GUID/ report is the original.
    if len(parts) >= 3 and parts[-3] == "In":
        sys.stderr.write("coverage-gate: skipping TRX attachment copy %s\n" % path)
        continue
    tag = None
    if "TestResults" in parts:
        i = len(parts) - 1 - parts[::-1].index("TestResults")
        tag = parts[i + 1] if i + 1 < len(parts) - 1 else None
    if tag not in TARGETS:
        refused.append("untagged report %s (not under TestResults/RID/; run dotnet test with DENICE_COVERAGE_TARGET=RID)" % path)
        continue
    if tag != target:
        refused.append("report %s is tagged %s, not %s (no cross-target pooling)" % (path, tag, target))
        continue
    # .../TestResults/RID/PROJECT/GUID/coverage.cobertura.xml: group on the project's results directory, so each
    # test project contributes exactly its latest run and re-runs of one project never double-count.
    group = os.path.dirname(os.path.dirname(path))
    mtime = os.path.getmtime(path)
    if group not in newest:
        newest[group] = (mtime, path)
    elif mtime > newest[group][0]:
        stale.append(newest[group][1])
        newest[group] = (mtime, path)
    else:
        stale.append(path)

if refused:
    for r in refused:
        sys.stderr.write("::error::coverage-gate %s: refused %s.\n" % (target, r))
    sys.exit(1)
present = {os.path.basename(group) for group in newest}
missing = [p for p in expected_projects if p not in present]
if missing:
    for p in missing:
        sys.stderr.write("::error::coverage-gate %s: report missing for %s: its tests ran without writing a coverage report (or did not run), so this target's coverage cannot be measured. The test job's evidence artifact holds that run's VSTest diagnostic logs (TestResults/%s/%s/diag/) and its console log the collector's error.\n" % (target, p, target, p))
        print("FAIL per-target %s: report missing for %s" % (target, p))
    sys.exit(1)
selected = sorted(p for _m, p in newest.values())
for p in sorted(stale):
    sys.stderr.write("coverage-gate: skipping stale report %s\n" % p)
sys.stderr.write("coverage-gate: merging %d current %s cobertura report(s):\n" % (len(selected), target))
with open(out_path, "w") as out:
    for p in selected:
        sys.stderr.write("  %s\n" % p)
        out.write(p + "\n")
PY
REPORTS=()
while IFS= read -r file; do
  [ -n "$file" ] && REPORTS+=("$file")
done < "$WORK/reports.txt"
if [ "${#REPORTS[@]}" -eq 0 ]; then
  echo "::error::no $TARGET cobertura reports found under '$REPORT_DIR' — coverage was not collected for this target." >&2
  exit 1
fi

# Hardware input: one downloaded, already-validated artifact holding its coverage pass's reports (one for each batch) and
# one binding.json, which must name this target and this exact source tree.
HW_REPORTS=()
USE_HARDWARE=no
if [ -n "$HARDWARE_DIR" ]; then
  found=()
  while IFS= read -r f; do [ -n "$f" ] && found+=("$f"); done < <(find "$HARDWARE_DIR" -type f -name coverage.cobertura.xml | sort)
  if [ "${#found[@]}" -eq 0 ] || [ ! -f "$HARDWARE_DIR/binding.json" ]; then
    echo "::error::hardware coverage dir '$HARDWARE_DIR' must hold at least one coverage.cobertura.xml (found ${#found[@]}) and binding.json." >&2
    exit 1
  fi
  "$PYTHON" - "$HARDWARE_DIR/binding.json" "$TARGET" "$TREE" <<'PY'
import json, sys
path, target, tree = sys.argv[1:]
b = json.load(open(path))
if b.get("target") != target:
    sys.exit("::error::hardware coverage refused: binding target %r is not %s (no cross-target pooling)." % (b.get("target"), target))
if b.get("tree_sha") != tree:
    sys.exit("::error::hardware coverage refused: binding tree %r is not this source tree %s." % (b.get("tree_sha"), tree))
sys.stderr.write("coverage-gate: hardware coverage for %s bound to tree %s (GPU run %s).\n" % (target, tree, b.get("gpu_run_id")))
PY
  HW_REPORTS=("${found[@]}")
  USE_HARDWARE=yes
fi

# Normalize every report into $WORK/n (ordinary) and $WORK/h (hardware); ReportGenerator merges only normalized copies.
HW_ARGS=()
[ "$USE_HARDWARE" = no ] || HW_ARGS=("${HW_REPORTS[@]}")
"$PYTHON" - "$WORK" "${#REPORTS[@]}" "${REPORTS[@]}" ${HW_ARGS[@]+"${HW_ARGS[@]}"} <<'PY'
import os, re, sys, xml.etree.ElementTree as ET
work, n_ord, paths = sys.argv[1], int(sys.argv[2]), sys.argv[3:]
REPO_PATH = re.compile(r'((?:src|tests)/Denice\.[^/]+/.*)$')
def resolve(name, sources, report):
    # A cobertura filename is relative to one of the report's <source> roots unless it is absolute. coverlet strips the
    # common root: the ordinary reports say <source>/</source> and home/runner/..., but the deterministic (/_/) GPU
    # payload says <source>/_/src/</source> and Denice.CrossPlatform.Linux/..., with no src/ left in the filename.
    p = name.replace('\\', '/')
    if p.startswith('/') or re.match(r'^[A-Za-z]:/', p) or not sources:
        return p
    joined = [s.rstrip('/') + '/' + p for s in sources]
    if len(joined) == 1:
        return joined[0]
    matched = [j for j in joined if REPO_PATH.search(j)]
    if len(matched) != 1:
        sys.exit("::error::coverage-gate: %s: relative filename %r resolves to %d repository paths under sources %r."
                 % (report, name, len(matched), sources))
    return matched[0]
def normalize(p):
    m = REPO_PATH.search(p)
    p = m.group(1) if m else p
    return re.sub(r'/obj/[^/]+/[^/]+/(?:(?:win|linux|osx)-(?:x64|arm64)/)?', '/obj/', p)
for i, path in enumerate(paths):
    tree = ET.parse(path)
    root = tree.getroot()
    sources = [(s.text or '').strip().replace('\\', '/') for s in root.iter('source') if (s.text or '').strip()]
    for source in root.iter('source'):
        source.text = '/'
    for cls in root.iter('class'):
        cls.set('filename', normalize(resolve(cls.get('filename', ''), sources, path)))
    kind = 'n' if i < n_ord else 'h'
    os.makedirs(os.path.join(work, kind), exist_ok=True)
    tree.write(os.path.join(work, kind, '%03d.xml' % i), encoding='utf-8', xml_declaration=True)
PY

# Restore ReportGenerator at the single pinned version from the committed tool manifest (.config/dotnet-tools.json,
# decision reportgenerator-pinned) — one pin, no drift, and no on-demand global install. Every run uses the identical
# version the manifest names, and CI needs no separate install step.
echo "coverage-gate: restoring pinned tools from .config/dotnet-tools.json" >&2
dotnet tool restore --tool-manifest "$REPO_ROOT/.config/dotnet-tools.json" >&2

# Run the pinned local tool from the manifest root so `dotnet tool run` finds .config/dotnet-tools.json regardless of
# the caller's working directory; the report paths and $WORK are absolute, so the subshell cd is safe.
summarize() { # <out-dir> <report-glob-dirs...>
  local out="$1" joined
  shift
  joined="$(printf '%s;' "$@")"
  (cd "$REPO_ROOT" && dotnet tool run reportgenerator "-reports:${joined%;}" "-targetdir:$out" "-reporttypes:JsonSummary") >/dev/null
}
summarize "$WORK/ordinary" "$WORK/n/*.xml"
[ "$USE_HARDWARE" = no ] || summarize "$WORK/merged" "$WORK/n/*.xml" "$WORK/h/*.xml"

# The verdict's exit code, kept so the coverage record below is written whatever the verdict; the script exits with it.
GATE_EXIT=0
"$PYTHON" - "$WORK" "$MIN" "${AGGREGATE[*]}" "$TARGET" "$PER_OS" "$PER_OS_MIN" "$USE_HARDWARE" "$HARDWARE" "$HARDWARE_MIN" "$HARDWARE_FLOORS" "$HARDWARE_COUNTED" "$OWNER_NATIVE" "$OWNER_NATIVE_NO_GPU_MIN" "$POSIX" "$LOOKUP" <<'PY' || GATE_EXIT=$?
import glob, json, os, sys, xml.etree.ElementTree as ET
from decimal import Decimal

work, min_pct, aggregate, target, per_os, per_os_min, use_hardware, hardware, hardware_min, hardware_floors, hardware_counted, owner_native, owner_native_no_gpu_min, posix, lookup = sys.argv[1:]
min_pct, per_os_min, AGGREGATE = int(min_pct), Decimal(per_os_min), aggregate.split()  # exact: a floor may be fractional (49.30)
hardware_min = Decimal(hardware_min)
hardware_floors = {name: Decimal(floor) for name, floor in (pair.split('=') for pair in hardware_floors.split())}

def load(name):
    data = json.load(open(os.path.join(work, name, 'Summary.json')))
    return {a["name"]: (a["coveredlines"], a["coverablelines"]) for a in data["coverage"]["assemblies"]}

ordinary = load('ordinary')
failed = False

def numbers(asm, names):
    return sum(asm.get(n, (0, 0))[0] for n in names), sum(asm.get(n, (0, 0))[1] for n in names)

def pct(c, t):
    return f"{c}/{t} = {100.0 * c / t:.2f}%" if t else f"{c}/{t}"

# The coverage record (--json): each module as the gate counted it. It only records; no verdict reads it.
modules = {}

def record(names, set_name, asm, floor, result, counted=True, hardware=False):
    """Records each of names with its lines in asm (the report the gate used for it), its set, floor and result."""
    for n in names:
        covered, testable = asm.get(n, (0, 0))
        modules[n] = {"covered": covered, "testable": testable, "set": set_name, "counted": counted,
                      "floor": None if floor is None else (int(floor) if floor == int(floor) else float(floor)),
                      "result": result, "hardware": hardware}

def gate(label, asm, names, floor, set_name, hardware=False):
    global failed
    covered, coverable = numbers(asm, names)
    if coverable == 0:
        print(f"::error::per-target {target} {label}: no coverable lines (assemblies {names} absent from the report).")
        record(names, set_name, asm, floor, "fail", hardware=hardware)
        failed = True
        return
    # Exact comparison for ">= min%" (integers, or Decimal for a fractional floor): covered/coverable >= min/100.
    ok = covered * 100 >= floor * coverable
    print(f"{'PASS' if ok else 'FAIL'} per-target {target} {label}: {pct(covered, coverable)} (min {floor}%)")
    record(names, set_name, asm, floor, "pass" if ok else "fail", hardware=hardware)
    if not ok:
        print(f"::error::per-target {target} {label} is below {floor}% line coverage.")
        failed = True

def lines(paths, name):
    """Coverable (file, line) pairs of one assembly, excluding generated obj/ sources."""
    out = set()
    for p in paths:
        for pkg in ET.parse(p).getroot().iter('package'):
            if pkg.get('name') != name:
                continue
            for cls in pkg.iter('class'):
                f = cls.get('filename')
                if '/obj/' in f:
                    continue
                out |= {(f, int(l.get('number'))) for l in cls.iter('line')}
    return out

# Aggregate: never hardware-dependent.
missing = [n for n in AGGREGATE if n not in ordinary]
if missing:
    # No PASS line for a set that was not fully measured.
    print(f"FAIL per-target {target} aggregate: required assemblies absent from the merged report: {missing}.")
    print(f"::error::per-target {target} aggregate: required assemblies absent from the merged report: {missing}.")
    record(AGGREGATE, "aggregate", ordinary, min_pct, "fail")
    failed = True
else:
    gate("aggregate(Engine+Runtime+Updates+CrossPlatform+Boundaries+Desktop+Yaml+Scripting)", ordinary, AGGREGATE, min_pct, "aggregate")

def gate_per_os(name, floor, set_name):
    """One per-OS assembly at its floor: from the ordinary reports, or merged with the same-target, same-tree hardware
    report when one was supplied (which must have measured the same coverable lines)."""
    global failed
    if name not in ordinary:
        print(f"::error::per-target {target} {name}: absent from the merged report (it was not instrumented).")
        record([name], set_name, ordinary, floor, "fail")
        failed = True
    elif use_hardware != 'yes':
        gate(name, ordinary, [name], floor, set_name)
    else:
        n = sorted(glob.glob(os.path.join(work, 'n', '*.xml')))
        h = sorted(glob.glob(os.path.join(work, 'h', '*.xml')))
        base, hw = lines(n, name), lines(h, name)
        if not hw:
            print(f"::error::per-target {target} {name}: the hardware report does not contain it (not instrumented on the GPU run).")
            record([name], set_name, ordinary, floor, "fail")
            failed = True
        elif hw != base:
            print(f"::error::per-target {target} {name}: hardware coverage was measured on different code "
                  f"(coverable lines differ: {len(hw - base)} only in hardware, {len(base - hw)} only in ordinary).")
            record([name], set_name, ordinary, floor, "fail")
            failed = True
        else:
            print(f"coverage-gate: {name} ordinary tests alone: {pct(*numbers(ordinary, [name]))}; merging the same-target, same-tree hardware report.")
            gate(f"{name} (ordinary + hardware)", load('merged'), [name], floor, set_name, hardware=True)

# The per-OS implementation, at its floor on every branch.
gate_per_os(per_os, per_os_min, "per-os")

# The OS's native owners that are not device-backed (Windows), at 75% on every run of the target.
for native_owner in owner_native.split():
    gate_per_os(native_owner, min_pct if use_hardware == 'yes' else Decimal(owner_native_no_gpu_min), "native-owner")

# The OS's device-backed assemblies: each counted only where the run has GPU hardware; otherwise named, measured, and
# left out.
counted = hardware_counted == 'yes' or (hardware_counted == 'with-hardware-report' and use_hardware == 'yes')
reason = "no GPU hardware coverage merged for this target and tree" if hardware_counted == 'with-hardware-report' else "no GPU hardware on this target"
for device_backed in hardware.split():
    if counted:
        gate_per_os(device_backed, hardware_floors.get(device_backed, hardware_min), "device-backed")
    else:
        covered, coverable = numbers(ordinary, [device_backed])
        measured = f"{coverable} coverable lines ({pct(covered, coverable)} by the tests this target runs)" if coverable else "absent from this target's reports"
        print(f"NOT COUNTED ({reason}) per-target {target} {device_backed}: {measured}")
        record([device_backed], "device-backed", ordinary, None, "not-counted", counted=False)

def gate_own(name, set_name):
    """One assembly gated on its own at the minimum, from the ordinary reports; absent means it was not measured."""
    global failed
    if name not in ordinary:
        print(f"FAIL per-target {target} {name}: absent from the merged report (it was not instrumented).")
        print(f"::error::per-target {target} {name}: absent from the merged report (it was not instrumented).")
        record([name], set_name, ordinary, min_pct, "fail")
        failed = True
    else:
        gate(name, ordinary, [name], min_pct, set_name)

# The shared POSIX implementation and its native owner assembly, on the POSIX targets, from the ordinary reports.
for name in posix.split():
    gate_own(name, "posix")

# The central service lookup, on every target, from the ordinary reports.
gate_own(lookup, "lookup")

# Measured on this target but in no set the gate checks here: kept visible, never counted.
record(sorted(set(ordinary) - set(modules)), None, ordinary, None, "not-gated", counted=False)
# The total: every counted module's lines as the gate counted them (each line once: ReportGenerator merged by file and
# line, and no file belongs to two assemblies). Modules not counted on this target stay out of it.
total_covered = sum(m["covered"] for m in modules.values() if m["counted"])
total_testable = sum(m["testable"] for m in modules.values() if m["counted"])
sys.stderr.write(f"coverage-gate: {target} counted modules: {pct(total_covered, total_testable)}\n")
with open(os.path.join(work, 'modules.json'), 'w') as out:
    json.dump({"covered": total_covered, "testable": total_testable, "modules": modules}, out)

sys.exit(1 if failed else 0)
PY

# The coverage record (--json), once the gate has counted every module (see the header).
if [ -n "$JSON_OUT" ] && [ -f "$WORK/modules.json" ]; then
  PYTHONPATH="$REPO_ROOT/eng" "$PYTHON" -B - "$WORK" "$JSON_OUT" "$TARGET" "$TREE" "${HARDWARE_DIR:+$HARDWARE_DIR/binding.json}" "$REPO_ROOT/eng/obj/binary-categories.yaml" <<'PY'
import json, os, re, sys
from coverage_record import number, run_block, write

work, out_path, target, tree, binding_path, categories_path = sys.argv[1:7]
counted = json.load(open(os.path.join(work, 'modules.json')))
filters = json.load(open(os.path.join(work, 'runsettings.json')))

def not_instrumented():
    """The production .NET assemblies the build lists that the .runsettings Include does not instrument; None (unknown,
    never 'none') when the build's categories file is absent."""
    if not os.path.isfile(categories_path):
        sys.stderr.write("coverage-gate: %s is absent (the build writes it), so the coverage record cannot list the "
                         "production assemblies that are not instrumented: not-instrumented is null.\n" % categories_path)
        return None
    # eng/binary-categories.targets writes each binary as `  - name: N`, then `    type: T`, then `    language: L`.
    binaries = re.findall(r"^  - name: (\S+)\n    type: (\S+)\n    language: (\S+)$", open(categories_path).read(), re.M)
    if not binaries:
        sys.exit("::error::coverage-gate: %s lists no binaries in the shape eng/binary-categories.targets writes." % categories_path)
    include = set(filters["include"])
    return sorted(name for name, kind, language in binaries
                  if kind == "production" and language == "dotnet" and name not in include)

def hardware():
    if not binding_path:
        return {"merged": False}
    b = json.load(open(binding_path))
    return {"merged": True, "gpu_run": number(b["gpu_run_id"]), "attempt": number(b["run_attempt"]),
            "tree_sha": b["tree_sha"], "build_run": number(b["build_run_id"]), "checkout_sha": b["checkout_sha"],
            "event": b["event"]}

def project_dir(report):
    """A merged report's test project results directory: TestResults/RID/PROJECT/GUID/coverage.cobertura.xml."""
    return os.path.dirname(os.path.dirname(report))

def origin(report):
    """Where a test project's results were produced, as written; None when this run's test job produced them. A project
    reused by its test job carries origin.json beside its results (TestResults/RID/PROJECT/origin.json, ci-test-reuse);
    a coverage artifact restored whole from an earlier run carries one at its root, three levels up (ci-proof-restore),
    which covers each project without its own."""
    for path in (os.path.join(project_dir(report), "origin.json"),
                 os.path.join(project_dir(report), os.pardir, os.pardir, os.pardir, "origin.json")):
        if os.path.isfile(path):
            return json.load(open(path))
    return None

reports = [line for line in open(os.path.join(work, 'reports.txt')).read().splitlines() if line]
document = {
    "target": target,
    "tree": tree,
    "covered": counted["covered"],
    "testable": counted["testable"],
    "modules": dict(sorted(counted["modules"].items())),
    "excluded": filters["exclude"],
    "not-instrumented": not_instrumented(),
    "hardware": hardware(),
    "run": run_block(),
    "reports": {os.path.basename(project_dir(r)): origin(r) for r in reports},
}
write(out_path, document)
sys.stderr.write("coverage-gate: wrote the coverage record %s.\n" % out_path)
PY
fi
exit "$GATE_EXIT"
