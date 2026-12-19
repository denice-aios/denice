#!/usr/bin/env bash
# Copyright (c) Denice.ai. All rights reserved.
# Run the actual install-layout entry; inventory results cannot substitute for application execution.
set -euo pipefail
# Validation uses the same Python standard-library XML pattern as coverage-gate.sh.
# It may run on the build host without opening a display or loading native libraries.
fixture_validation() {
  command -v python3 >/dev/null || { echo 'Fixture validation requires the existing Python 3 tooling.' >&2; return 2; }
  DENICE_GPU_COVERAGE_BATCHES="$(dirname "${BASH_SOURCE[0]}")/gpu-coverage-batches.json" python3 - "$@" <<'PYTHON'
import collections
import hashlib
import io
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import sys
import tarfile
import tempfile
import xml.etree.ElementTree as ET

EXPECTED = {
    'Denice.CrossPlatform.Tests.DesktopGpuTests.ADesktopRecordingThatCannotStart_EndsBeforeTheBrowserStarts_AndKeepsTheExistingFile',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.APlatformRegisteredFreshAfterGStreamerStartedInTheProcessCreatesPackagedElements',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.ASharedContextOnItsOwnThreadWritesPicturesTheWindowContextReadsAndFencesPassBothWays',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.CefDmaBufFramesImportThroughLinuxSharedFrameAndKeepTheirColors',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.CudaMapOnAStreamOrdersEachRecordingCopyAfterTheWindowsGlWorkWithoutAGlFinish',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.DesktopRecordingCarriesVideoAndBrowserAudioFromTheFirstSample',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.HardwareEncoderFinalizesGpuFramesWithOriginalTimestamps',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.HardwareEncoderKeepsUnevenFrameTimes',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.HardwareWindowRendersDistinctFramebuffersAndPresents',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.PageSpeechDuringAnUtteranceRecoversThroughTheSupervisorsNewAttemptAndTheFollowersNavigation',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.RecordingDestinationCreatesExclusivelyAndPreservesExistingBytes',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.SecondBrowserInstanceRunsInItsOwnRequestContext',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.TheCoreOpensDiagnosticsAndShowsTheOsAndCpuCardsWithTheRunner',
    'Denice.CrossPlatform.Tests.DesktopGpuTests.TheScreenStartsInNoneAndDiagnosticsOpensAndClosesTheEmptyDisplayInGoldenRight',
    'Denice.CrossPlatform.Tests.OrbCostTests.ADegradedFrame_CostsLittleMoreThanAnIdleOne',
    'Denice.CrossPlatform.Tests.OrbCostTests.TheOrbsCostIsMeasuredPartByPart',
}
# The classes whose Category=GpuHardware tests run here: the fixtures, and the orb's cost measured on the real clock.
CLASSES = tuple(sorted({name.rsplit('.', 1)[0] + '.' for name in EXPECTED}))
NS = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}

def require(ok, message):
    if not ok:
        raise ValueError(message)

def names(actual):
    require(collections.Counter(actual) == collections.Counter(EXPECTED), 'Expected exactly the Linux renderer, recording-destination, hardware encoder, uneven frame times, CEF DMA-BUF import, desktop recording start-failure, fresh-platform GStreamer, desktop recording, page speech recovery, second browser instance, screen and Diagnostics cases, the frame-ownership probes (shared import context, CUDA stream ordering), and the two orb cost measures.')

def discovery(path):
    text = Path(path).read_text()
    require(not re.search(r'Test Run Aborted|TestPlatformException|fatal error|No test matches|^\s*Error\b|exited with error', text, re.I | re.M), 'Discovery reported an error regardless of process exit status.')
    names(line.strip() for line in text.splitlines() if line.strip().startswith(CLASSES))

def results(directory, filtered=""):
    path = Path(directory) / 'hardware.trx'
    require(path.is_file() and not path.is_symlink(), 'Missing regular hardware.trx.')
    video = Path(directory) / 'hardware-fixtures/linux-hardware.mp4'
    if not filtered:
        require(video.is_file() and not video.is_symlink() and video.stat().st_size > 0, 'Missing retained Linux hardware encoder MP4; decoding remains separate.')
    report = ET.parse(path).getroot()
    summary = report.find('t:ResultSummary', NS)
    require(summary is not None and summary.get('outcome') == 'Completed', 'Hardware test run did not complete.')
    rows = report.findall('t:Results/t:UnitTestResult', NS)
    actual = [row.get('testName') for row in rows]
    if filtered:
        require(actual and len(actual) == len(set(actual)) and set(actual) <= EXPECTED,
                'No matching hardware fixtures or unexpected/duplicate fixtures.')
    else:
        names(actual)
    require(all(row.get('outcome') == 'Passed' for row in rows), 'A required Linux case failed or was skipped.')
    counters = summary.find('t:Counters', NS)
    require(counters is not None and all(int(counters.get(key, '-1')) == len(actual) for key in ('total', 'executed', 'passed')), 'Linux execution counters are incomplete.')
    # The hardware coverage, when present: one report for each batch of the coverage pass (eng/gpu-coverage-batches.json).
    coverage = Path(directory) / 'hardware-coverage'
    if coverage.exists():
        require(coverage.is_dir() and not coverage.is_symlink(), 'Hardware coverage must be a regular directory.')
        reports = sorted(coverage.rglob('coverage.cobertura.xml'))
        require(reports, 'Hardware coverage holds no report.')
        for report in reports:
            require(report.is_file() and not report.is_symlink(), 'Hardware coverage must be regular files.')
            packages = [p for p in ET.parse(report).getroot().iter('package') if p.get('name') == 'Denice.CrossPlatform.Linux']
            if not filtered:
                require(len(packages) == 1 and any(True for _ in packages[0].iter('line')), 'Hardware coverage does not instrument Denice.CrossPlatform.Linux.')

def coverage_batches():
    # The coverage pass's batches (eng/gpu-coverage-batches.json, beside this script): every fixture of its class in
    # exactly one batch, and nothing else; the orb cost measures are left out. Each batch's names in full.
    data = json.loads(Path(os.environ['DENICE_GPU_COVERAGE_BATCHES']).read_text())
    prefix = data['class'] + '.'
    batches = [[prefix + name for name in batch] for batch in data['linux-x64']]
    named = [name for batch in batches for name in batch]
    require(all(batches) and len(named) == len(set(named)), 'A coverage batch is empty, or a fixture is in more than one batch.')
    require(set(named) == {name for name in EXPECTED if name.startswith(prefix)}, 'The coverage batches must hold exactly the Linux hardware fixtures.')
    return batches

def coverage_filters():
    # One VSTest filter for each batch, one a line.
    for batch in coverage_batches():
        print('|'.join('FullyQualifiedName=' + name for name in batch))

def coverage_results(directory):
    # Each batch ran exactly its fixtures, every one passed, and wrote one coverage report (vstest's attachment copy under
    # In/ is the same report), moved to hardware-coverage/batch-<n>/.
    directory = Path(directory)
    for number, batch in enumerate(coverage_batches(), start=1):
        run = directory / 'coverage-batches' / str(number)
        report = ET.parse(run / 'coverage.trx').getroot()
        summary = report.find('t:ResultSummary', NS)
        require(summary is not None and summary.get('outcome') == 'Completed', 'Coverage batch %d did not complete.' % number)
        rows = report.findall('t:Results/t:UnitTestResult', NS)
        require(sorted(row.get('testName') for row in rows) == sorted(batch), 'Coverage batch %d did not run exactly its fixtures.' % number)
        require(all(row.get('outcome') == 'Passed' for row in rows), 'A fixture of coverage batch %d failed or was skipped.' % number)
        reports = [found for found in run.rglob('coverage.cobertura.xml') if 'In' not in found.relative_to(run).parts]
        require(len(reports) == 1, 'Coverage batch %d expected one coverage report, found %d.' % (number, len(reports)))
        target = directory / 'hardware-coverage' / ('batch-%d' % number) / 'coverage.cobertura.xml'
        target.parent.mkdir(parents=True)
        shutil.move(str(reports[0]), target)

def selection(directory):
    # 'empty' only when VSTest completed and reported that the requested filter matches no test on this machine; a probe's
    # filter chosen for other systems can select no GpuHardware test here, which is not a fixture failure.
    report = ET.parse(Path(directory) / 'hardware.trx').getroot()
    summary = report.find('t:ResultSummary', NS)
    counters = summary.find('t:Counters', NS) if summary is not None else None
    notices = [info.findtext('t:Text', '', NS) for info in report.findall('t:ResultSummary/t:RunInfos/t:RunInfo', NS)]
    empty = (summary is not None and summary.get('outcome') == 'Completed' and counters is not None
             and int(counters.get('total', '-1')) == 0 and int(counters.get('executed', '-1')) == 0
             and not report.findall('t:Results/t:UnitTestResult', NS)
             and any(text.startswith('No test matches the given testcase filter') for text in notices))
    print('empty' if empty else 'tests')

def unstable(directory):
    # The step summary's list of failed cases. The TRX carries no xUnit traits, so the Stability=Unstable flags and their
    # causes come from the test assembly itself (its 'unstable-tests' listing, written before the run). A flag never
    # changes the gate: results() still requires every case to pass.
    report, listing = Path(directory) / 'hardware.trx', Path(directory) / 'unstable-tests.txt'
    if not report.is_file():
        print('No hardware.trx: the Linux GPU fixtures did not produce results.')
        return
    require(listing.is_file(), 'Missing unstable-tests.txt beside hardware.trx.')
    # Each line: name, cause, and the signature (the text the test's own output carries when that cause is what failed it).
    causes = {}
    for line in listing.read_text().splitlines():
        fields = line.split('\t')
        require(len(fields) == 3 and fields[0] in EXPECTED and all(fields) and fields[0] not in causes, 'Invalid Unstable test listing line: ' + line)
        causes[fields[0]] = (fields[1], fields[2])
    rows = ET.parse(report).getroot().findall('t:Results/t:UnitTestResult', NS)
    failed = sorted((row for row in rows if row.get('outcome') != 'Passed'), key=lambda row: row.get('testName'))
    if not failed:
        print('Linux GPU fixtures: no failed tests.')
        return
    print('Linux GPU fixtures failed:')
    print()
    for row in failed:
        name = row.get('testName')
        # The cause is named only when the failed test's own output (its StdOut and error) carries the cause's signature;
        # any other failure of a flagged test is read from its own evidence.
        cause, signature = causes.get(name, (None, None))
        flag = ' - Unstable: ' + cause if cause and signature in ''.join(row.itertext()) else ''
        print('- `' + name.rsplit('.', 1)[-1] + '`' + flag)

def inventory(root):
    root = Path(root)
    require(root.is_dir() and not root.is_symlink(), 'Fixture root must be a regular directory.')
    files = {}
    for directory, dirs, leaves in os.walk(root, followlinks=False):
        for name in dirs + leaves:
            path = Path(directory) / name
            mode = path.lstat().st_mode
            require(stat.S_ISDIR(mode) or stat.S_ISREG(mode), 'Fixture contains a link or special file: ' + str(path))
        for name in leaves:
            path = Path(directory) / name
            files[path.relative_to(root).as_posix()] = path
    return files

def digest(path):
    result = hashlib.sha256()
    with path.open('rb') as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b''):
            result.update(chunk)
    return result.hexdigest()

def seal(root):
    files = inventory(root)
    entries = [{'path': name, 'sha256': digest(path)} for name, path in sorted(files.items()) if name != 'payload-sha256.json']
    (Path(root) / 'payload-sha256.json').write_text(json.dumps(entries, indent=2) + '\n')

def verify(root, commit):
    require(re.fullmatch('[0-9a-fA-F]{40}', commit) is not None, 'Expected a full source commit.')
    files = inventory(root)
    require('payload-sha256.json' in files, 'Missing fixture hash manifest.')
    entries = json.loads(files['payload-sha256.json'].read_text())
    require(isinstance(entries, list) and entries, 'Fixture manifest must be a nonempty array.')
    listed = set()
    for entry in entries:
        require(isinstance(entry, dict), 'Invalid fixture manifest entry.')
        name, sha = entry.get('path'), entry.get('sha256')
        require(isinstance(name, str) and name and not name.startswith('/') and '\\' not in name and ':' not in name and all(part not in ('', '.', '..') for part in name.split('/')), 'Invalid relative fixture path.')
        require(name != 'payload-sha256.json' and name not in listed, 'Duplicate/self-referencing fixture path.')
        require(isinstance(sha, str) and re.fullmatch('[0-9a-fA-F]{64}', sha) is not None, 'Invalid fixture SHA256.')
        require(name in files and digest(files[name]) == sha.lower(), 'Fixture file absent or hash differs: ' + name)
        listed.add(name)
    require(listed == set(files) - {'payload-sha256.json'}, 'Fixture hash manifest must cover the exact file set.')
    source = files['fixture-source.txt'].read_text().splitlines()
    require([line for line in source if line.startswith('fixture_commit=')] == ['fixture_commit=' + commit], 'Fixture source commit mismatch.')
    require([line for line in source if line.startswith('media_commit=')] == ['media_commit=' + commit], 'Native media source commit mismatch.')
    require('rid=linux-x64' in source, 'Fixture architecture is not linux-x64.')
    version = json.loads(files['global.json'].read_text())['sdk']['version']
    require(isinstance(version, str) and re.fullmatch(r'\d+\.\d+\.\d+', version) is not None, 'Invalid SDK pin.')
    required = {'fixture-source.txt', 'global.json', 'dotnet/dotnet', 'dotnet/sdk/' + version + '/vstest.console.dll',
        'tests/Denice.CrossPlatform.Tests.dll', 'tests/Denice.CrossPlatform.Tests.runtimeconfig.json', 'tests/testhost.dll',
        'tests/xunit.runner.visualstudio.testadapter.dll', 'tests/libSkiaSharp.so', 'tests/libhostfxr.so',
        'tests/libhostpolicy.so', 'tests/libcoreclr.so', 'tests/media/build-manifest.json',
        'tests/coverage.runsettings', 'tests/coverlet.collector.dll', 'tests/coverlet.core.dll', 'dotnet/sdk/' + version + '/datacollector.dll'}
    require(required <= listed, 'Required SDK, test adapter, runtime, or media files are missing.')
    require(os.access(files['dotnet/dotnet'], os.X_OK), 'Staged dotnet lost executable permissions.')

def extract(archive, destination):
    destination = Path(destination)
    require(not destination.exists(), 'Fixture extraction destination must be new.')
    with tarfile.open(archive, 'r:gz') as package:
        members, paths = package.getmembers(), set()
        for member in members:
            path = PurePosixPath(member.name)
            require(not path.is_absolute() and '..' not in path.parts and '\\' not in member.name, 'Archive path escapes payload.')
            require(member.isdir() or member.isfile(), 'Archive links and special files are rejected.')
            if str(path) == '.':
                require(member.isdir(), 'Archive root must be a directory.')
                continue
            require(str(path) not in paths, 'Duplicate archive path.')
            paths.add(str(path))
        destination.mkdir(parents=True)
        for member in members:
            target = destination / member.name
            if member.isdir():
                target.mkdir(parents=True, exist_ok=True)
            else:
                target.parent.mkdir(parents=True, exist_ok=True)
                with package.extractfile(member) as source, target.open('xb') as output:
                    shutil.copyfileobj(source, output)
                target.chmod(member.mode & 0o777)

def self_test():
    with tempfile.TemporaryDirectory(prefix='denice-linux-fixtures-') as temp:
        root = Path(temp)
        report = root / 'hardware.trx'
        video = root / 'hardware-fixtures/linux-hardware.mp4'
        video.parent.mkdir()
        video.write_bytes(b'synthetic fixture, not video evidence')
        require(len(coverage_batches()) > 1, 'The coverage pass has no batches.')
        coverage = root / 'hardware-coverage/batch-1/coverage.cobertura.xml'
        cases = ''.join('<UnitTestResult testName="' + name + '" outcome="Passed" />' for name in sorted(EXPECTED))
        valid = '<TestRun xmlns="' + NS['t'] + '"><Results>' + cases + '</Results><ResultSummary outcome="Completed"><Counters total="' + str(len(EXPECTED)) + '" executed="' + str(len(EXPECTED)) + '" passed="' + str(len(EXPECTED)) + '" /></ResultSummary></TestRun>'
        report.write_text(valid)
        results(root)
        def rejected(action):
            try:
                action()
            except (ValueError, KeyError, ET.ParseError, FileNotFoundError):
                return
            raise AssertionError('Invalid fixture evidence was accepted.')
        coverage.parent.mkdir(parents=True)
        coverage.write_text('<coverage><packages><package name="Denice.CrossPlatform.Linux"><classes><class filename="a.cs"><lines><line number="1" hits="1" /></lines></class></classes></package></packages></coverage>')
        results(root)
        coverage.write_text('<coverage><packages><package name="Denice.Engine" /></packages></coverage>')
        rejected(lambda: results(root))
        coverage.unlink()
        rejected(lambda: results(root))
        coverage.parent.rmdir()
        coverage.parent.parent.rmdir()
        video.unlink()
        rejected(lambda: results(root))
        video.write_bytes(b'synthetic fixture, not video evidence')
        for invalid in ('broken XML', valid.replace('outcome="Passed"', 'outcome="NotExecuted"'), valid.replace('executed="' + str(len(EXPECTED)) + '"', 'executed="0"'), valid.replace(sorted(EXPECTED)[0], 'UnknownTest'), valid.replace(sorted(EXPECTED)[0], sorted(EXPECTED)[1]), valid.replace(cases, '')):
            report.write_text(invalid)
            rejected(lambda: results(root))
        listing = root / 'unstable-tests.txt'
        listing.write_text(sorted(EXPECTED)[0] + '\tcef#0 synthetic cause\tsynthetic abort\n')
        def summary():
            captured, stdout = io.StringIO(), sys.stdout
            sys.stdout = captured
            try:
                unstable(root)
            finally:
                sys.stdout = stdout
            return captured.getvalue()
        first = '<UnitTestResult testName="' + sorted(EXPECTED)[0] + '" outcome="Passed" />'
        # A flagged test that failed for another reason is listed without the cause; one whose output carries the signature names it.
        report.write_text(valid.replace(first, first.replace('Passed', 'Failed').replace(' />', '><Output><StdOut>assertion failed</StdOut></Output></UnitTestResult>')))
        require('cef#0' not in summary(), 'The Unstable cause was named for a failure whose output lacks its signature.')
        report.write_text(valid.replace(first, first.replace('Passed', 'Failed').replace(' />', '><Output><StdOut>synthetic abort</StdOut></Output></UnitTestResult>')))
        require('Unstable: cef#0 synthetic cause' in summary(), 'The Unstable cause was not named for a failure whose output carries its signature.')
        listing.write_text('UnknownTest\tcause\tsignature\n')
        rejected(lambda: unstable(root))
        listing.write_text(sorted(EXPECTED)[0] + '\tcause\n')
        rejected(lambda: unstable(root))
        listing.write_text(sorted(EXPECTED)[0] + '\n')
        rejected(lambda: unstable(root))
        listing.unlink()
        rejected(lambda: unstable(root))
        report.write_text(valid)
        def selected():
            captured, stdout = io.StringIO(), sys.stdout
            sys.stdout = captured
            try:
                selection(root)
            finally:
                sys.stdout = stdout
            return captured.getvalue().strip()
        require(selected() == 'tests', 'A run with passing fixtures was read as an empty selection.')
        # VSTest's report when a probe's filter matches no GpuHardware test on this machine (run 48199233412).
        empty = ('<TestRun xmlns="' + NS['t'] + '"><ResultSummary outcome="Completed"><Counters total="0" executed="0" passed="0" />'
                 '<RunInfos><RunInfo outcome="Warning"><Text>No test matches the given testcase filter `(Category=GpuHardware)&amp;(FullyQualifiedName~Elsewhere)`'
                 '</Text></RunInfo></RunInfos></ResultSummary></TestRun>')
        report.write_text(empty)
        require(selected() == 'empty', 'An empty filtered selection was not recognised.')
        rejected(lambda: results(root, 'true'))
        for invalid in (empty.replace('No test matches', 'Test Run Aborted:'), empty.replace('outcome="Completed"', 'outcome="Failed"'),
                        empty.replace('total="0"', 'total="1"')):
            report.write_text(invalid)
            require(selected() == 'tests', 'A failed or incomplete run was read as an empty selection.')
        report.write_text(valid)
        log = root / 'discovery.txt'
        log.write_text('\n'.join('    ' + name for name in sorted(EXPECTED)))
        discovery(log)
        log.write_text(log.read_text() + '\nTest Run Aborted')
        rejected(lambda: discovery(log))
        commit = 'a' * 40
        payload = root / 'payload'
        payload.mkdir()
        files = ['dotnet/dotnet', 'dotnet/sdk/10.0.400/vstest.console.dll', 'tests/Denice.CrossPlatform.Tests.dll',
            'tests/Denice.CrossPlatform.Tests.runtimeconfig.json', 'tests/testhost.dll', 'tests/xunit.runner.visualstudio.testadapter.dll',
            'tests/libSkiaSharp.so', 'tests/libhostfxr.so', 'tests/libhostpolicy.so', 'tests/libcoreclr.so', 'tests/media/build-manifest.json',
            'tests/coverage.runsettings', 'tests/coverlet.collector.dll', 'tests/coverlet.core.dll', 'dotnet/sdk/10.0.400/datacollector.dll']
        for name in files:
            path = payload / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text('fixture')
        (payload / 'dotnet/dotnet').chmod(0o755)
        (payload / 'fixture-source.txt').write_text('fixture_commit=' + commit + '\nmedia_commit=' + commit + '\nrid=linux-x64\n')
        (payload / 'global.json').write_text('{"sdk":{"version":"10.0.400"}}')
        seal(payload)
        verify(payload, commit)
        rejected(lambda: verify(payload, 'b' * 40))
        original = (payload / 'fixture-source.txt').read_text()
        (payload / 'fixture-source.txt').write_text(original.replace('media_commit=' + commit, 'media_commit=' + 'b' * 40))
        seal(payload)
        rejected(lambda: verify(payload, commit))
        (payload / 'fixture-source.txt').write_text(original)
        seal(payload)
        (payload / 'tests/testhost.dll').write_text('changed bytes')
        rejected(lambda: verify(payload, commit))
        (payload / 'tests/testhost.dll').unlink()
        rejected(lambda: verify(payload, commit))
        (payload / 'tests/testhost.dll').write_text('fixture')
        extra = payload / 'unlisted'
        extra.write_text('extra')
        rejected(lambda: verify(payload, commit))
        extra.unlink()
        extra.symlink_to(root)
        rejected(lambda: verify(payload, commit))
        extra.unlink()
        manifest = payload / 'payload-sha256.json'
        entries = json.loads(manifest.read_text())
        manifest.write_text(json.dumps(entries + entries[:1]))
        rejected(lambda: verify(payload, commit))
        manifest.write_text('[]')
        rejected(lambda: verify(payload, commit))
        archive = root / 'bad.tar.gz'
        with tarfile.open(archive, 'w:gz') as package:
            item = tarfile.TarInfo('../outside')
            item.size = 1
            package.addfile(item, io.BytesIO(b'x'))
        rejected(lambda: extract(archive, root / 'out'))
        with tarfile.open(archive, 'w:gz') as package:
            item = tarfile.TarInfo('linked')
            item.type, item.linkname = tarfile.SYMTYPE, '/tmp'
            package.addfile(item)
        rejected(lambda: extract(archive, root / 'linked-out'))
        seal(payload)
        with tarfile.open(archive, 'w:gz') as package:
            package.add(payload, arcname='.')
        extract(archive, root / 'extracted')
        verify(root / 'extracted', commit)
    print('Linux fixture validation checks passed; synthetic data does not exercise a GPU or encoder.')

mode, args = sys.argv[1], sys.argv[2:]
try:
    {'--fixture-seal': seal, '--fixture-verify': verify, '--fixture-extract': extract,
     '--fixture-discovery': discovery, '--fixture-results': results, '--fixture-coverage-filters': coverage_filters,
     '--fixture-coverage-results': coverage_results, '--fixture-selection': selection, '--fixture-unstable': unstable,
     '--fixture-self-test': self_test}[mode](*args)
except (ValueError, KeyError, OSError, ET.ParseError, TypeError) as error:
    sys.exit('Linux fixture validation failed: ' + str(error))
PYTHON
}
case "${1:-}" in
  --fixture-*) fixture_validation "$@"; exit $? ;;
esac
if [[ $# -lt 2 || $# -gt 3 || ( $# -eq 3 && $3 != --hardware-fixtures && $3 != --hardware-coverage ) ]]; then
  echo 'usage: run-linux-desktop-smoke.sh PAYLOAD_DIRECTORY OUTPUT_DIRECTORY [--hardware-fixtures | --hardware-coverage]' >&2
  exit 2
fi
if [[ $(uname -s) != Linux ]]; then echo 'Linux is required.' >&2; exit 2; fi
payload=$1
output=$2
mkdir -p "$output"
output=$(cd "$output" && pwd)
# One run of the payload's hardware fixtures through VSTest, under the 300 s limit, its output kept in a results directory:
# run_fixtures <filter> <results directory> <trx name> [more VSTest arguments]. Its exit status is VSTest's (124 past the limit).
run_fixtures() {
  local filter=$1 results=$2 trx=$3
  shift 3
  (cd "$payload/tests" && timeout --kill-after=5s 300s env GST_PLUGIN_SYSTEM_PATH_1_0= GST_PLUGIN_PATH_1_0="$payload/tests/media/lib/gstreamer-1.0" "$payload/dotnet/dotnet" vstest Denice.CrossPlatform.Tests.dll \
    "--TestCaseFilter:$filter" --TestAdapterPath:. "--ResultsDirectory:$results" "$@" \
    "--Logger:trx;LogFileName=$trx")
}
# The hardware coverage pass, after the fixtures' timing pass (--hardware-fixtures) in the same output directory: the hardware
# fixtures again, with coverage, in the batches eng/gpu-coverage-batches.json names, each its own run under the 300 s limit;
# then each batch's report into hardware-coverage/batch-<n>/. Real-time limits are not enforced with coverage (CoverageRun).
if [[ ${3:-} == --hardware-coverage ]]; then
  payload=$(cd "$payload" && pwd)
  [[ -f "$output/hardware.trx" ]] || { echo 'The coverage pass follows the fixtures timing pass.' >&2; exit 2; }
  [[ ! -e "$output/hardware-coverage" && ! -e "$output/coverage-batches" ]] || { echo 'Coverage output must be fresh.' >&2; exit 2; }
  command -v timeout >/dev/null
  mapfile -t filters < <(fixture_validation --fixture-coverage-filters)
  (( ${#filters[@]} > 0 )) || { echo 'The coverage pass has no batches.' >&2; exit 2; }
  for index in "${!filters[@]}"; do
    batch="$output/coverage-batches/$((index + 1))"
    mkdir -p "$batch"
    # The timing pass's fixture output is already kept in the evidence; each batch's fixtures create theirs afresh.
    rm -rf "$payload/tests/hardware-fixture-output"
    if run_fixtures "${filters[$index]}" "$batch" coverage.trx "--Settings:$payload/tests/coverage.runsettings" > "$batch/stdout.txt" 2> "$batch/stderr.txt"; then
      echo "Coverage batch $((index + 1)) of ${#filters[@]} passed."
    else
      status=$?
      echo "Coverage batch $((index + 1)) of ${#filters[@]} exited $status (124: past 300 s); its output is in $batch." >&2
      exit "$status"
    fi
  done
  fixture_validation --fixture-coverage-results "$output"
  echo "linux-x64 hardware coverage: ${#filters[@]} batches, every fixture passed with coverage."
  exit 0
fi
if [[ ${3:-} == --hardware-fixtures ]]; then
  [[ $(uname -m) == x86_64 ]] || { echo 'Isolated Linux fixture execution requires x64; ARM64 builds are separate.' >&2; exit 2; }
  payload=$(cd "$payload" && pwd)
  [[ ! -e "$output/hardware.trx" ]] || { echo 'Fixture output must be fresh.' >&2; exit 2; }
  command -v timeout >/dev/null
  cp "$payload/fixture-source.txt" "$payload/payload-sha256.json" "$output/"
  preserve_fixture_output() {
    status=$?
    trap - EXIT
    printf 'exit_code=%s\n' "$status" > "$output/hardware-fixture-exit.txt"
    if [[ -d "$payload/tests/hardware-fixture-output" ]]; then
      mkdir -p "$output/hardware-fixtures"
      cp -R "$payload/tests/hardware-fixture-output/." "$output/hardware-fixtures/" || status=1
    fi
    exit "$status"
  }
  trap preserve_fixture_output EXIT
  hardware_filter="${DENICE_GPU_TEST_FILTER:-Category=GpuHardware}"
  printf '%s\n' 'Scope: X11/EGL/Skia renderer/presentation, exclusive recording destination, hardware encoder EOS/artifact creation, CEF DMA-BUF import, desktop recording start failure, desktop recording with browser audio (decoded ramps: lead, silence, after-silence and tail), page speech recovery during an utterance (supervisor restart, follower navigation, extension reconnection; verdicts in speech-recovery.json), the screen (None, Diagnostics into Golden Right and back, pressed through the debugging port; screen-linux.mp4), and Diagnostics driven by the core (the OS and CPU cards with the runner; diagnostics-linux.mp4).' \
    'Displayed scanout and a sound device: NOT_TESTED. Independent decoded MP4 colors/timestamps: PENDING.' > "$output/linux-fixture-scope.txt"
  # The Stability=Unstable tests and their causes, from the test assembly's own traits, for the step summary (--fixture-unstable).
  "$payload/tests/Denice.CrossPlatform.Tests" unstable-tests > "$output/unstable-tests.txt"
  # The timing pass, without coverage collection: these fixtures measure real time (frame pacing, sound and picture in sync,
  # the orb's cost), and coverage slows the code many times over (Tim, 2026-12-10). The hardware coverage comes from the
  # coverage pass that follows (--hardware-coverage).
  if run_fixtures "$hardware_filter" "$output" hardware.trx > >(tee "$output/hardware-fixtures.stdout.txt") 2> >(tee "$output/hardware-fixtures.stderr.txt" >&2); then
    fixture_status=0
  else
    fixture_status=$?
  fi
  # Drain both tee processes before the EXIT trap preserves evidence or the job uploads it.
  wait
  if (( fixture_status != 0 )); then exit "$fixture_status"; fi
  if [[ -d "$payload/tests/hardware-fixture-output" ]]; then
    mkdir -p "$output/hardware-fixtures"
    cp -R "$payload/tests/hardware-fixture-output/." "$output/hardware-fixtures/"
  fi
  if [[ -n "${DENICE_GPU_FILTERED:-}" && $(fixture_validation --fixture-selection "$output") == empty ]]; then
    printf 'The requested test filters select no GpuHardware test on linux-x64 (%s).\n' "$hardware_filter" | tee "$output/hardware-selection-empty.txt"
    exit 0
  fi
  fixture_validation --fixture-results "$output" "${DENICE_GPU_FILTERED:-}"
  if [[ -n "${DENICE_GPU_FILTERED:-}" ]]; then
    printf 'Selected Linux hardware fixtures passed (%s).\n' "$DENICE_GPU_TEST_FILTER"
    exit 0
  fi
  echo 'Isolated linux-x64 graphics, destination, encoder finalization, CEF import, desktop recording and page speech recovery fixtures passed. Decoded video colors and timestamps remain pending.'
  exit 0
fi
video="$output/denice-orb.mp4"
if [[ -e "$video" ]]; then echo 'The recording destination already exists.' >&2; exit 2; fi
shopt -s nullglob
# Denice starts the way a user starts it: the loader `denice` at the root of the install layout starts the versioned Rust
# entry (the host), which loads Denice Runtime into its own process with the loader handshake.
loader="$payload/denice"
if [[ ! -x $loader ]]; then echo 'Expected the executable loader denice at the root of the linux-x64 install layout.' >&2; exit 2; fi
entries=("$payload"/versions/*/denice-v*-linux-x64)
if [[ ${#entries[@]} -ne 1 || ! -x ${entries[0]} ]]; then echo 'Expected exactly one executable linux-x64 versioned entry.' >&2; exit 2; fi
version_dir=$(dirname "${entries[0]}")
if [[ ! -f $version_dir/Denice.Runtime.dll ]]; then echo 'Packaged Runtime is missing beside Rust entry.' >&2; exit 2; fi
if [[ -e $version_dir/.started ]]; then echo 'The install layout must be fresh: its version already records a start.' >&2; exit 2; fi
command -v timeout >/dev/null
# Denice runs with a temporary home, with its background update check switched off through its own Settings, so the run
# never reaches the network or the runner's own settings (as eng/loader-e2e-test.sh does).
home=$(mktemp -d)
trap 'rm -rf "$home"' EXIT
mkdir -p "$home/.config/denice" && printf 'updates.enabled: false\n' > "$home/.config/denice/settings.yaml"
HOME="$home" XDG_CONFIG_HOME="$home/.config" XDG_CACHE_HOME="$home/.cache" XDG_DATA_HOME="$home/.local/share" \
  timeout --kill-after=5s 120s "$loader" gui --run.duration 2.5 --run.record "$video" > "$output/application.stdout.txt" 2> "$output/application.stderr.txt"
if [[ ! -s "$video" ]]; then echo 'DENICE did not produce a nonempty MP4.' >&2; exit 1; fi
# Denice Runtime writes .started only when the loader handshake reached it, so its presence proves the loader path.
if [[ ! -f $version_dir/.started ]]; then echo 'Denice Runtime did not record a start through the loader (no .started marker).' >&2; exit 1; fi
echo "The loader $loader started $(basename "${entries[0]}"), and Denice Runtime recorded the loader handshake in $(basename "$version_dir")/.started." | tee "$output/loader-launch.txt"
echo 'DENICE exited zero and produced an MP4. Playback, GPU use, native-buffer import, frame rate and audio synchronization still require validation.'
