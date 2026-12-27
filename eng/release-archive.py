#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""The long-term build archive in Azure Blob Storage: every CI attempt's compact record, and a second copy of every
published version's metadata.

docs/feature-release-tracking-spec.html:
  "For long-term history, the Azure archive receives a compact record after the run closes. Index by repository, run and
  attempt. Verify readability before temporary cleanup. If this write fails, retry from the original evidence and report
  the missing attempt. Do not upload media. Release results stay with their signed version."
  "For every published version, the Denice CI server keeps a second copy in the existing Azure archive. Copy the compact
  release metadata, test results, coverage, signed release list, signed release record and the files needed to verify
  them. Keep binaries and videos out of Azure. Denice.ai can use either verified copy."
  "Verify the archived copy against the published files. Check that the results include the original run and attempt for
  reused tests and coverage."
  "Keep one compressed record per run and attempt, plus enough information to find it by work item, pull request and
  date."

Layout (provisional), in one container:
  <repository>/runs/<run>/<attempt>/   ci-record.json (eng/ci-record.py), attempt.json (GitHub's completed attempt) and
                                       the attempt's tests-<rid>.json, rust-tests-<rid>.json, coverage-<rid>.json,
                                       rust-coverage-<rid>.json and diagnostics-<os>.json recording sidecars and the
                                       test-ledger.json that the record names; or, for an attempt GitHub closed
                                       without a record, attempt.json and no-ci-record.json. Each is gzip-compressed
                                       under its name and .gz (ci-record.json.gz), but for attempt.json and
                                       test-ledger.json, which eng/ledger-history.py fetch downloads by these names and
                                       reads as plain JSON (PLAIN). A folder archived before compression keeps its
                                       plain names (in_layout)
  <repository>/find/<key>/<value>/<run>-<attempt>/attempt.json
                                       the finding index (PROVISIONAL names): for every archived attempt, a copy of its
                                       attempt.json under each work item (work-item/<issue>) and pull request
                                       (pull-request/<number>) its ci-record.json's source names, and under the day
                                       GitHub started it (date/<YYYY-MM-DD>, attempt.json run_started_at, else
                                       created_at, as GitHub gives it in UTC), written after the attempt's folder
  <repository>/releases/<tag>/         release-record.json and releases.json with their cosign bundles, and the tests,
                                       test ledger, coverage and recording sidecars the release record lists, each
                                       matching the hash it lists (the record's other files stay out: a listed
                                       binary, installer, video or log by NEVER, and a checksum, setup cosign bundle,
                                       install.sh, test certificate or trust script as not release metadata)
  <repository>/commits/<sha>/<branch>/<run>-<attempt>/attempt.json
                                       the commit index, only with --commit-index (PENDING): for each archived push
                                       attempt whose record lists a ledger, a copy of its attempt.json under the commit
                                       it ran on (head_sha) and its branch, written after the attempt's folder
  <repository>/preflight/<name>        an empty blob: the preflight's proof that this identity can write
The identity may create and read blobs; nothing here deletes, overwrites or re-tiers one.
Only those JSON names, their gzip-compressed copies and the cosign bundles are ever uploaded: never a binary, video, log
or install layout. Nothing is overwritten: a blob already there that is the same file is kept, as is a compressed one
that opens to the same content, and one that differs stops the write before anything is uploaded. After each write the folder is listed back, and every name, size,
Content-MD5 and tier must match.

Commands (every one takes --repository <owner/name> --account <storage account> --container <container> --tier
<Hot|Cool|Cold|Archive>, with no default tier, and signs in with `az --auth-mode login`, the job's azure/login session):
  preflight [--probe <name>]   the settings are all given and the identity can list the container; with --probe, it can
                               also create a new empty blob, <repository>/preflight/<name>-<random>/probe, every time
  gather --from <folder> --to <folder> --attempt <n>
                               copies the result files found anywhere under --from (downloaded artifacts) into --to, flat
                               but for a probe script's sidecar, which keeps its numbered folder (001/, 002/, ...); of an
                               artifact each attempt uploads as <name>-<attempt>, only attempt <n>'s newest up to it
  run --run <id> --attempt <n> --artifact <folder> --attempt-info <file> --artifact-list <file>
                               archives one closed attempt from its downloaded ci-record artifact: ci-record.json at its
                               root and the result files in results/. The artifact is untrusted (a pull request's own code
                               writes it): every file must be an allowed name, within the size caps, the shape its name
                               says, and named by the record, whose run and attempt must be the ones given. The folder is
                               named by --run and --attempt only, which the caller takes from GitHub's workflow_run event;
                               --attempt-info is GitHub's answer for that attempt, which must be completed and a run
                               of .github/workflows/ci.yml (its path), and
                               --artifact-list is GitHub's list of the run's artifacts named ci-record-<attempt>. Both come
                               from GitHub's API and are trusted. They tell a missing record from an attempt that has none:
                                 ci-record-<attempt> listed and not expired: the record must be in --artifact; when it was
                                   not downloaded, the attempt is missing and the run fails;
                                 not listed, and GitHub's conclusion is cancelled or startup_failure (the attempt was
                                   cancelled before its record job uploaded the record, or never started its jobs): the
                                   attempt is archived as attempt.json and no-ci-record.json, which says why;
                                 not listed with any other conclusion, or listed but expired: the record job should have
                                   left a record that cannot be read, so the attempt is missing and the run fails.
                               With --commit-index (PENDING approval: nothing in CI passes it), a push attempt whose
                               record lists a ledger is also indexed, last, after its folder is written and read back,
                               under the commit it ran on:
                               <repository>/commits/<head_sha>/<head_branch>/<run>-<attempt>/attempt.json, a copy of
                               --attempt-info, written and read back the same way (create only); a re-run keeps the
                               identical blobs and creates a missing entry. A branch whose name holds "/" is not
                               indexed (its prefix would hold other branches').
                               Every archived attempt is then entered in the finding index (find_attempt), last, after
                               its folder is written and read back: by each work item and pull request its record's
                               source names and by the day GitHub started it; a re-run keeps the identical blobs and
                               creates a missing entry.
  release --tag <tag> --dist <folder> --list <folder>
                               archives a published version from the release job's dist folder and the published signed
                               list
run and release retry a failed az call from the original files (--tries, --retry-delay); when run or release
still cannot make the copy, they print the attempt or version that is missing from the archive.
Exit 0 when done and verified, 1 when a file or setting is missing or wrong, a blob would be overwritten or the listing
does not match, 2 when a file cannot be read or az still fails.
The archive is read back only by eng/ledger-history.py fetch, the one recovery of the test ledger's history (Prepare's),
which also owns the archive's settings (Archive), its az calls and the commit index's layout.
"""
import argparse
from dataclasses import dataclass, field
import gzip
import importlib
import json
from pathlib import Path
import re
import shutil
import sys
import tempfile
import uuid
import zlib

# Python started with -I does not search the script's folder; the release record's own code sits in eng/work.
sys.path.insert(0, str(Path(__file__).resolve().parent / "work"))
release = importlib.import_module("release")
# The archive's reads and the ledger history's fetch, shared with Prepare (eng/ledger-history.py), the same module the
# release record's ledger uses.
history = release.test_ledger.history
ArchiveError, Settings = history.ArchiveError, history.Archive
content_md5, az, stored, retrying = history.content_md5, history.az, history.stored, history.retrying

TAG = re.compile(r"[0-9A-Za-z][0-9A-Za-z.+-]*")
RUN_RECORD = "ci-record.json"
ATTEMPT_INFO = "attempt.json"
NO_RECORD = "no-ci-record.json"
# GitHub conclusions of an attempt that can end without the record job's artifact: cancelled before the record job
# uploaded it, or failed to start any job (ci.yml's record job runs `if: always()` in every attempt that runs jobs).
WITHOUT_RECORD = ("cancelled", "startup_failure")
LIST = "releases.json"
LIST_BUNDLE = f"{LIST}.cosign.bundle"
# The result files: a target's .NET and Rust tests (eng/test-results.py, eng/rust-test-results.py), its .NET and Rust
# coverage records, and a system's recording sidecar (eng/write-diagnostics-sidecar.sh), each naming its target or
# system in the field the file name gives; and the build's test ledger (eng/test-ledger.py), checked by its own shape. A
# sidecar keeps its probe script's numbered folder (NNN/diagnostics-<os>.json, validate.SIDECAR): the one folder a result
# file may sit in. A release also publishes each delivered Feature's approved recording with its sidecar,
# diagnostics-<os>-<12 hex>.json (eng/work/release.py UAT_ASSET), beside this build's own diagnostics-<os>.json.
RESULT = re.compile(r"(?P<kind>tests|rust-tests|coverage|rust-coverage)-(?P<target>[a-z0-9]+-[a-z0-9]+)\.json"
                    rf"|{release.validate.SIDECAR.pattern}|(?P<ledger>test-ledger)\.json"
                    r"|diagnostics-(?P<take_os>macos|windows|linux)-[0-9a-f]{12}\.json")
SCRIPT_FOLDER = re.compile(r"\d{3}")
# Binaries, installers, videos and logs: never in Azure, whatever the selection says.
NEVER = (".zip", ".exe", ".mp4", ".txt")
# The caps on an attempt's untrusted files (provisional): one file, and the whole attempt.
MAX_FILE = 8 * 1024 * 1024
MAX_ATTEMPT = 32 * 1024 * 1024
UNAVAILABLE = "unavailable"
# One compressed record per run and attempt: each file of an attempt's folder is uploaded gzip-compressed under its name
# and COMPRESSED, but for PLAIN, the files eng/ledger-history.py fetch downloads by these names and reads as plain JSON.
COMPRESSED = ".gz"
PLAIN = (ATTEMPT_INFO, release.test_ledger.LEDGER)
# The finding index (PROVISIONAL names): <repository>/find/<key>/<value>/<run>-<attempt>/attempt.json, by work item,
# pull request and the day GitHub started the attempt. A record is untrusted, so it may name at most MAX_FOUND work
# items and pull requests (provisional): past it, the attempt is found by its day alone. A work item or pull request
# number is a positive whole number below MAX_NUMBER (provisional), which keeps every entry's name short.
FIND = "find"
WORK_ITEM, PULL_REQUEST, DATE = "work-item", "pull-request", "date"
DAY = re.compile(r"(?P<day>\d{4}-\d{2}-\d{2})T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z")
MAX_FOUND = 100
MAX_NUMBER = 10 ** 9


@dataclass
class Selection:
    """The files to copy, by the name they keep in Azure; what was refused, with why; and notes."""
    files: dict = field(default_factory=dict)
    refused: list = field(default_factory=list)
    notes: list = field(default_factory=list)


def read_json(path):
    try:
        return release.read_json(path)
    except release.validate.Unreadable as error:
        raise ArchiveError([str(error)], code=2) from error


def shape_problems(path, name):
    """What is wrong with a result file's shape: a JSON object naming the target or system its file name gives, or, for
    the test ledger, the ledger's shape (eng/test-ledger.py shape_problems)."""
    match = RESULT.fullmatch(name)
    if match is None:
        return [f"{name} is not a result file name."]
    try:
        document = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        return [f"{name} is not readable JSON: {error}"]
    if match["ledger"]:
        return release.test_ledger.shape_problems(document, name)
    system = match["os"] or match["take_os"]
    key, want = ("os", system) if system else ("target", match["target"])
    if not isinstance(document, dict) or document.get(key) != want:
        return [f"{name} does not record {key} {want}."]
    return []


def required(folder, name, selection, problems):
    """Adds folder/name to the selection, or the problem when it is missing."""
    path = Path(folder) / name
    if path.is_file():
        selection.files[name] = path
    else:
        problems.append(f"{name} is not in {folder}; nothing is uploaded.")


def unlisted_sidecar(recording):
    """The problem when a recording entry of the release record does not list its sidecar, the .json beside its video,
    by hash (eng/work/release.py SIDECAR_FIELD); none when it does. A listed sidecar is copied, like every result file,
    only by the record's own listing (release.listed_files) and only when it matches the hash listed there."""
    entry = recording if isinstance(recording, dict) else {}
    name = Path(str(entry.get("asset"))).with_suffix(".json").name
    sidecar = entry.get(release.SIDECAR_FIELD)
    if isinstance(sidecar, dict) and sidecar.get("asset") == name and sidecar.get("sha256"):
        return []
    return [f"The record's recording {entry.get('asset')} does not list its sidecar {name} by hash; nothing is uploaded."]


def select_release(dist, listing, tag):
    """A published version's files, all required; an ArchiveError naming every missing or wrong one. Of the files the
    record lists (release.listed_files), the result files (RESULT) are copied, each only when it matches the hash the
    record gives it, and the record and the signed list are copied with their cosign bundles. Every other listed file
    stays out and is named as refused (finish), never as a problem: a binary, installer, video or log (an install zip, a
    setup .exe, a recording's video, its result log diagnostics-<os>.txt, release.LOG_FIELD) by the never list
    (NEVER), and a file that is not release metadata (a .sha256 checksum, a setup .exe's cosign bundle, install.sh, a
    test certificate or its trust script: release.CHECKSUM_FIELD, BUNDLE_FIELD, SETUP_FIELD, INSTALL, TEST_CERTIFICATES)
    because no selection rule takes it."""
    selection, problems = Selection(), []
    for folder, name in ((dist, release.RECORD), (dist, release.BUNDLE), (listing, LIST), (listing, LIST_BUNDLE)):
        required(folder, name, selection, problems)
    if problems:
        raise ArchiveError(problems)
    record = read_json(selection.files[release.RECORD])
    if record.get("tag") != tag:
        problems.append(f"{release.RECORD} is for {record.get('tag')!r}, not {tag}.")
    published = read_json(selection.files[LIST])
    if not isinstance(published, list) or tag not in {entry.get("tag_name") for entry in published if isinstance(entry, dict)}:
        problems.append(f"The signed release list {LIST} does not hold {tag}.")
    for section in ("tests", "rust_tests", "coverage", "rust_coverage"):
        for target, entry in sorted((record.get(section) or {}).items()):
            source = entry.get("origin") if isinstance(entry, dict) else None
            if not isinstance(source, dict) or source.get("run") is None or source.get("attempt") is None:
                problems.append(f"The record's {section} for {target} does not name the run and attempt that produced it.")
    ledger = record.get("test_ledger")
    if not isinstance(ledger, dict) or ledger.get("file") != release.test_ledger.LEDGER:
        problems.append(f"The record lists no {release.test_ledger.LEDGER}.")
    elif not isinstance(ledger.get("origin"), dict) or None in (ledger["origin"].get("run"), ledger["origin"].get("attempt")):
        problems.append("The record's test_ledger does not name the run and attempt that produced it.")
    for name, digest in release.listed_files(record):
        if RESULT.fullmatch(name) is None:
            continue
        path = Path(dist) / name
        if not path.is_file():
            problems.append(f"{name}, which the record lists, is not in {dist}; nothing is uploaded.")
        elif release.file_sha256(path) != digest:
            problems.append(f"{name} does not match the record: sha256 {release.file_sha256(path)}, recorded {digest}.")
        else:
            selection.files[name] = path
    for recording in record.get("recordings") or []:
        problems += unlisted_sidecar(recording)
    for name, path in selection.files.items():
        if RESULT.fullmatch(name):
            problems += shape_problems(path, name)
    select_hardware(record, dist, selection, problems)
    return finish(selection, problems, dist, "the signed release record")



# A GPU hardware run's results as a release publishes them (eng/work/release.py hardware_entries): one file per run and
# attempt, named for its target and that run and attempt.
HARDWARE_RESULT = re.compile(r"hardware-tests-(?P<target>[a-z0-9]+-[a-z0-9]+)-(?P<run>\d+)-(?P<attempt>\d+)\.json")


def select_hardware(record, dist, selection, problems):
    """Adds each GPU hardware run's results the record lists (hardware_tests: {rid: [{file, sha256, origin, ...}]}) to
    the selection, media-free JSON under the name the record gives it: the target and the run and attempt its name, its
    origin and its own run block give must agree, and the file must match the record's hash."""
    for target, runs in sorted((record.get("hardware_tests") or {}).items()):
        for entry in runs if isinstance(runs, list) else [runs]:
            entry = entry if isinstance(entry, dict) else {}
            name, source = str(entry.get("file")), entry.get("origin") if isinstance(entry.get("origin"), dict) else {}
            match = HARDWARE_RESULT.fullmatch(name)
            if (match is None or match["target"] != target
                    or (source.get("run"), source.get("attempt")) != (int(match["run"]), int(match["attempt"]))):
                problems.append(f"The record's hardware_tests for {target} lists {name}, which does not name its target and "
                                "the run and attempt that produced it.")
                continue
            path = Path(dist) / name
            if not path.is_file():
                problems.append(f"{name}, which the record lists, is not in {dist}; nothing is uploaded.")
                continue
            if release.file_sha256(path) != entry.get("sha256"):
                problems.append(f"{name} does not match the record: sha256 {release.file_sha256(path)}, recorded "
                                f"{entry.get('sha256')}.")
                continue
            document = read_json(path)
            run = document.get("run") if isinstance(document, dict) and isinstance(document.get("run"), dict) else {}
            if (not isinstance(document, dict) or document.get("target") != target
                    or (run.get("id"), run.get("attempt")) != (source["run"], source["attempt"])):
                problems.append(f"{name} does not record target {target} and run {source['run']} attempt {source['attempt']}.")
                continue
            selection.files[name] = path

def listed_results(record):
    """Every result file the attempt's record names (eng/ci-record.py results_part); a part it could not read is
    "unavailable" and names nothing."""
    names = [name for section in ("tests", "rust_tests") for name in (record.get(section) or {}).values()
             if isinstance(name, str) and name != UNAVAILABLE]
    for section in ("coverage", "rust_coverage"):
        part = record.get(section)
        if isinstance(part, dict):
            names += [entry["file"] for entry in part.values() if isinstance(entry, dict) and isinstance(entry.get("file"), str)]
    recordings = record.get("recordings")
    if isinstance(recordings, dict):
        names += [name for name in recordings.values() if isinstance(name, str) and name != UNAVAILABLE]
    if isinstance(record.get("ledger"), str) and record["ledger"] != UNAVAILABLE:
        names.append(record["ledger"])
    return names


def closed_attempt(attempt_info, artifact_list, run, attempt):
    """GitHub's completed answer for the attempt and its ci-record artifact's entry in GitHub's artifact list (None when
    GitHub lists none); an ArchiveError when the answer is for another attempt, the attempt is not a run of CI's own
    workflow file (its path, history.CI_WORKFLOW: the workflow_run event matches a workflow by its name, which another
    workflow file can share), or the attempt has not closed."""
    info, listing = read_json(attempt_info), read_json(artifact_list)
    if not isinstance(info, dict) or (info.get("id"), info.get("run_attempt")) != (run, attempt):
        raise ArchiveError([f"{attempt_info} is not GitHub's answer for run {run} attempt {attempt}."])
    if info.get("path") != history.CI_WORKFLOW:
        raise ArchiveError([f"Run {run} attempt {attempt} is a run of {info.get('path')!r}, not of "
                            f"{history.CI_WORKFLOW}, so it is not archived as a CI attempt."])
    if info.get("status") != "completed":
        raise ArchiveError([f"Run {run} attempt {attempt} has not closed: GitHub reports it {info.get('status')!r}."])
    artifacts = listing.get("artifacts") if isinstance(listing, dict) else None
    if not isinstance(artifacts, list):
        raise ArchiveError([f"{artifact_list} is not GitHub's artifact list."], code=2)
    found = [entry for entry in artifacts if isinstance(entry, dict) and entry.get("name") == f"ci-record-{attempt}"]
    return info, max(found, key=lambda entry: entry.get("created_at") or "") if found else None


def without_record(info, attempt_info, run, attempt, work):
    """The archive of an attempt GitHub closed without a ci-record artifact: GitHub's own answer, and why there is no
    record. The same attempt always gives the same bytes, so a replayed event finds the same files."""
    reason = (f"GitHub lists no ci-record-{attempt} artifact for run {run} attempt {attempt}, which GitHub concluded "
              f"{info['conclusion']}: the attempt ended before CI's record job uploaded its record.")
    note = Path(work) / NO_RECORD
    note.write_text(json.dumps({"schema": 1, "run": run, "attempt": attempt, "ci_record": None,
                                "conclusion": info["conclusion"], "reason": reason}, sort_keys=True, indent=1) + "\n",
                    encoding="utf-8")
    selection = Selection(files={ATTEMPT_INFO: Path(attempt_info), NO_RECORD: note})
    selection.notes.append(reason)
    return selection


def select_run(artifact, attempt_info, artifact_list, run, attempt, work):
    """One closed attempt's files: from its untrusted ci-record artifact after every check, or, when GitHub closed it
    without one, GitHub's answer and why; an ArchiveError naming every problem, before anything in the artifact is read
    as JSON when a file is not allowed or too large."""
    info, entry = closed_attempt(attempt_info, artifact_list, run, attempt)
    name = f"ci-record-{attempt}"
    if entry is None:
        if info.get("conclusion") in WITHOUT_RECORD:
            return without_record(info, attempt_info, run, attempt, work)
        raise ArchiveError([f"GitHub lists no {name} artifact for run {run} attempt {attempt}, which GitHub concluded "
                            f"{info.get('conclusion')!r}: CI's record job should have uploaded it."])
    if entry.get("expired"):
        raise ArchiveError([f"{name} of run {run} has expired, so the attempt's record can no longer be read."])
    if not (Path(artifact) / RUN_RECORD).is_file():
        raise ArchiveError([f"GitHub lists {name}, but it was not downloaded into {artifact} (see the download step's "
                            "tries)."])
    artifact, selection, problems, hardware = Path(artifact), Selection(), [], {}
    results = artifact / "results"
    for path in sorted(artifact.rglob("*")):
        relative = path.relative_to(artifact).as_posix()
        if path.is_symlink():
            problems.append(f"{relative} is a link; the artifact may hold only files.")
        elif path.is_dir():
            if path != results and not (path.parent == results and SCRIPT_FOLDER.fullmatch(path.name)):
                problems.append(f"{relative}/ is not an allowed folder.")
        elif path == artifact / RUN_RECORD:
            selection.files[path.name] = path
        elif path.is_relative_to(results) and RESULT.fullmatch(path.relative_to(results).as_posix()):
            selection.files[path.relative_to(results).as_posix()] = path
        elif path.parent == results and HARDWARE_RESULT.fullmatch(path.name):
            hardware[path.name] = path  # a GPU hardware run's results: taken only as the record lists it (below)
        else:
            problems.append(f"{relative} is not an allowed file.")
    if RUN_RECORD not in selection.files:
        problems.append(f"{RUN_RECORD} is not in {artifact}; nothing is uploaded.")
    sizes = {name: path.stat().st_size for name, path in {**selection.files, **hardware}.items()}
    problems += [f"{name} is {size} bytes, over the {MAX_FILE}-byte cap." for name, size in sizes.items() if size > MAX_FILE]
    if sum(sizes.values()) > MAX_ATTEMPT:
        problems.append(f"The attempt's files are {sum(sizes.values())} bytes, over the {MAX_ATTEMPT}-byte cap.")
    if problems:
        raise ArchiveError(problems)
    record = read_json(selection.files[RUN_RECORD])
    own = record.get("run") if isinstance(record, dict) else None
    if not isinstance(own, dict) or record.get("schema") != 1:
        raise ArchiveError([f"{RUN_RECORD} is not a schema 1 run record."])
    if (own.get("id"), own.get("attempt")) != (run, attempt):
        problems.append(f"{RUN_RECORD} is for run {own.get('id')!r} attempt {own.get('attempt')!r}, not the closed "
                        f"run {run} attempt {attempt} GitHub reported.")
    listed = listed_results(record)
    problems += [f"{name}, which the record names, is not in {results}; nothing is uploaded."
                 for name in listed if name not in selection.files]
    problems += [f"{name} is not named by {RUN_RECORD}." for name in selection.files
                 if name != RUN_RECORD and name not in listed]
    for name, path in selection.files.items():
        if name != RUN_RECORD:
            problems += shape_problems(path, name)
    # Each GPU hardware run's results the record lists (eng/ci-record.py hardware_part), checked as a release's are
    # (select_hardware: its name, origin, run block and hash), and none it does not list.
    listed_hardware, part = Selection(), record.get("hardware_tests")
    select_hardware({"hardware_tests": {target: runs for target, runs in part.items() if runs != UNAVAILABLE}
                     if isinstance(part, dict) else {}}, results, listed_hardware, problems)
    selection.files.update(listed_hardware.files)
    problems += [f"{name} is not named by {RUN_RECORD}." for name in hardware if name not in listed_hardware.files]
    selection.files[ATTEMPT_INFO] = Path(attempt_info)
    units = record.get("units")
    for uid, unit in sorted(units.items()) if isinstance(units, dict) else ():
        if isinstance(unit, dict) and unit.get("result") == "reused" and (
                not isinstance(unit.get("from"), dict) or unit["from"].get("attempt") is None):
            selection.notes.append(f"{uid} is reused without the attempt that produced it.")
    return finish(selection, problems, None, RUN_RECORD)


def compressed(selection, work):
    """The selection to upload for an attempt's folder: each file gzip-compressed under its name and COMPRESSED, but for
    PLAIN, which stays as it is. The same file always gives the same bytes (no file name, modification time 0), so a
    replayed event finds the blobs it archived."""
    files = {}
    for name, path in selection.files.items():
        if name in PLAIN:
            files[name] = path
            continue
        packed = Path(work) / "compressed" / (name + COMPRESSED)
        packed.parent.mkdir(parents=True, exist_ok=True)
        packed.write_bytes(gzip.compress(Path(path).read_bytes(), mtime=0))
        files[name + COMPRESSED] = packed
    return Selection(files=dict(sorted(files.items())), refused=selection.refused, notes=selection.notes)


def in_layout(selection, settings, folder, work, out):
    """The selection to upload for an attempt's folder: compressed, unless the folder was archived before compression
    and holds a file under its plain name (one compressed would rename). Then the folder keeps that earlier layout and
    the plain files are written as before: the same files are kept, never rewritten, a missing one is created, and one
    that differs stops the write (write)."""
    earlier = [name for name in stored(settings, folder) if name in selection.files and name not in PLAIN]
    if not earlier:
        return compressed(selection, work)
    print(f"NOTE {folder} was archived before compression (it holds {', '.join(sorted(earlier))}), so it keeps its "
          "plain names.", file=out)
    return selection


def finish(selection, problems, folder, record_name):
    """The selection sorted, refused against the never list, with every other file in the folder named as refused."""
    selection.files = dict(sorted(selection.files.items()))
    problems += [f"{name} is a binary, video or log and never goes to Azure." for name in selection.files
                 if name.endswith(NEVER)]
    if problems:
        raise ArchiveError(problems)
    for path in sorted(Path(folder).iterdir()) if folder else ():
        if path.name in selection.files:
            continue
        if path.is_dir():
            reason = "a folder, such as an install layout"
        elif path.name.endswith(NEVER):
            reason = "a binary, video or log, kept out of Azure"
        elif RESULT.fullmatch(path.name):
            reason = f"not named by {record_name}"
        else:
            reason = "not release metadata"
        selection.refused.append((path.name, reason))
    return selection


def result_name(path):
    """A downloaded file's name among the results, or None when it is not a result file: its own name, or, for a probe
    script's sidecar, its numbered folder and name (001/diagnostics-linux.json), so several scripts' sidecars of one
    system stay apart."""
    numbered = f"{path.parent.name}/{path.name}"
    if SCRIPT_FOLDER.fullmatch(path.parent.name) and RESULT.fullmatch(numbered):
        return numbered
    return path.name if RESULT.fullmatch(path.name) else None


def gather(source, target, out, attempt):
    """Copies every result file found under the source folder into the target folder, flat but for a probe script's
    numbered folder (result_name), within the file cap; two different files of one name stop it. A file in a folder
    attempt `attempt` does not read (eng/ci-record.py entries_read: an earlier upload of a job rerun since, or a later
    attempt's <name>-<n>) is not gathered."""
    problems, target, source, read = [], Path(target), Path(source), {}

    def unread(path):
        for folder in path.relative_to(source).parents[:-1]:
            parent = (source / folder).parent
            if parent not in read:
                read[parent] = release.test_ledger.ci_record.entries_read([entry.name for entry in parent.iterdir()],
                                                                          attempt)
            if folder.name not in read[parent]:
                return True
        return False
    target.mkdir(parents=True, exist_ok=True)
    for path in sorted(source.rglob("*")):
        name = None if path.is_symlink() or not path.is_file() else result_name(path)
        if name is None or unread(path):
            continue
        copy = target / name
        if path.stat().st_size > MAX_FILE:
            problems.append(f"{path} is {path.stat().st_size} bytes, over the {MAX_FILE}-byte cap.")
        elif copy.exists() and copy.read_bytes() != path.read_bytes():
            problems.append(f"{path} differs from another {name} already gathered.")
        elif not copy.exists():
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(path, copy)
            print(f"GATHERED {name}", file=out)
    if problems:
        raise ArchiveError(problems)


def differences(expected, found):
    """Each way the blobs found differ from the files expected: missing, extra, or another size, MD5 or tier."""
    problems = [f"{name} is in Azure but is not one of these files." for name in sorted(set(found) - set(expected))]
    for name, want in expected.items():
        have = found.get(name)
        if have is None:
            problems.append(f"{name} is not in Azure.")
        elif have != want:
            problems.append(f"{name} in Azure is {have[0]} bytes, MD5 {have[1]}, tier {have[2]}; "
                            f"the file is {want[0]} bytes, MD5 {want[1]}, tier {want[2]}.")
    return problems


def same_content(settings, blob, path, have, want, work):
    """Whether a compressed blob whose bytes differ from the compressed file (have, want: size, Content-MD5, tier) holds
    the same content in the same tier: gzip's bytes can change with the zlib a runner has, the content never. The blob
    is downloaded (the identity may read) and must match its own Content-MD5 before it is opened."""
    if not blob.endswith(COMPRESSED) or have[2] != want[2]:
        return False
    copy = Path(work) / "stored" / Path(blob).name
    history.download(settings, blob, copy)
    if content_md5(copy) != have[1]:
        return False
    try:
        return gzip.decompress(copy.read_bytes()) == gzip.decompress(Path(path).read_bytes())
    except (OSError, EOFError, zlib.error):
        return False


def write(selection, settings, folder, out):
    """Uploads the selection under the folder without overwriting any blob, then lists it back and compares. A
    compressed blob already there whose content is the file's (same_content) is kept as it is."""
    expected = {name: (path.stat().st_size, content_md5(path), settings.tier) for name, path in selection.files.items()}
    before = stored(settings, folder)
    with tempfile.TemporaryDirectory() as work:
        for name in [name for name in before if name in expected and before[name] != expected[name]]:
            if same_content(settings, folder + name, selection.files[name], before[name], expected[name], work):
                expected[name] = before[name]
                print(f"NOTE {folder}{name} holds the same content compressed differently.", file=out)
    problems = differences({name: expected[name] for name in before if name in expected}, before)
    if problems:
        raise ArchiveError([f"{folder} already holds a different copy, which is never overwritten; nothing is "
                            "uploaded.", *problems])
    for name, path in selection.files.items():
        if name in before:
            print(f"KEPT {folder}{name} (already archived, the same file)", file=out)
            continue
        az(settings, "storage", "blob", "upload", "--auth-mode", "login", "--account-name", settings.account,
           "--container-name", settings.container, "--name", folder + name, "--file", str(path), "--tier", settings.tier,
           "--content-md5", expected[name][1], "--validate-content", "--overwrite", "false", "--if-none-match", "*",
           "--no-progress", "--only-show-errors", "--output", "none")
        print(f"ARCHIVED {folder}{name} ({expected[name][0]} bytes)", file=out)
    problems = differences(expected, stored(settings, folder))
    if problems:
        raise ArchiveError([f"The archived copy in {folder} does not match the files it copies.", *problems])
    print(f"{len(expected)} files in {settings.account}/{settings.container}/{folder} read back: names, sizes, "
          f"Content-MD5 and the {settings.tier} tier match.", file=out)


def with_retries(make, settings, folder, missing, tries, delay, out):
    """Selects from the original files and writes, again after a failed az call, up to `tries` times; a failure that
    remains names what is missing from the archive."""
    def action():
        selection = make()
        for line in selection.notes:
            print(f"NOTE {line}", file=out)
        for name, reason in selection.refused:
            print(f"REFUSED {name}: {reason}", file=out)
        return write(selection, settings, folder, out)
    try:
        return retrying(action, tries, delay, out)
    except ArchiveError as error:
        error.problems.append(f"MISSING {missing} is not in the archive {settings.account}/{settings.container}/{folder}.")
        raise


def index_attempt(settings, run, attempt, artifact, attempt_info, tries, delay, out):
    """After `run` archived a push attempt whose record lists a ledger, and read its folder back, its entry in the
    commit index: a copy of GitHub's answer (attempt.json) at
    <repository>/commits/<head_sha>/<branch>/<run>-<attempt>/attempt.json, created and read back like every write.
    Written last, so an entry always means a complete runs/<run>/<attempt>/ folder; a re-run of the archive attempt
    keeps the identical blobs and creates a missing entry. Nothing for any other attempt. Only with --commit-index
    (PENDING approval; nothing in CI passes it)."""
    info = read_json(attempt_info)
    record = read_json(Path(artifact) / RUN_RECORD) if (Path(artifact) / RUN_RECORD).is_file() else None
    if not isinstance(record, dict) or record.get("ledger") != release.test_ledger.LEDGER or info.get("event") != "push":
        return
    sha, branch = info.get("head_sha"), info.get("head_branch")
    if not isinstance(sha, str) or not release.test_ledger.COMMIT.fullmatch(sha):
        raise ArchiveError([f"{ATTEMPT_INFO} names no commit for run {run} attempt {attempt}, so it cannot be indexed."])
    if not isinstance(branch, str) or not history.INDEX_BRANCH.fullmatch(branch):
        print(f"NOTE run {run} attempt {attempt} is not indexed: its branch {branch!r} is not a plain name.", file=out)
        return
    write_entry(settings, f"{history.index_prefix(settings.repository, sha, branch)}{run}-{attempt}/", attempt_info,
                f"the commit index entry of {settings.repository} run {run} attempt {attempt}", tries, delay, out)


def write_entry(settings, folder, attempt_info, what, tries, delay, out):
    """One index entry: a copy of GitHub's answer for the attempt (attempt.json) alone in its folder, created and read
    back like every write."""
    with_retries(lambda: Selection(files={ATTEMPT_INFO: Path(attempt_info)}), settings, folder, what, tries, delay, out)


def positive(value):
    """Whether a value is a work item or pull request number: a whole number from 1 to below MAX_NUMBER."""
    return isinstance(value, int) and not isinstance(value, bool) and 0 < value < MAX_NUMBER


def finding_keys(record, info, run, attempt, out):
    """[(key, value)] an attempt is found by, from what its files already hold: each work item and pull request its
    record's source names (source.pr, source.pull_requests, and each source.work line's issue and pr), and the day
    GitHub started it (attempt.json run_started_at, else created_at). A record naming more than MAX_FOUND work items
    and pull requests gives none (a NOTE says so). An ArchiveError when GitHub's answer gives no day."""
    source = record.get("source") if isinstance(record, dict) and isinstance(record.get("source"), dict) else {}
    work = source.get("work") if isinstance(source.get("work"), list) else []
    lines = [line for line in work if isinstance(line, dict)]
    pulls = source.get("pull_requests") if isinstance(source.get("pull_requests"), list) else []
    named = [(WORK_ITEM, line.get("issue")) for line in lines]
    named += [(PULL_REQUEST, number) for number in [source.get("pr"), *pulls, *(line.get("pr") for line in lines)]]
    found = sorted({(key, str(value)) for key, value in named if positive(value)})
    if len(found) > MAX_FOUND:
        print(f"NOTE {RUN_RECORD} of run {run} attempt {attempt} names {len(found)} work items and pull requests, over "
              f"the {MAX_FOUND} the finding index takes, so it is found by its day alone.", file=out)
        found = []
    started = info.get("run_started_at") or info.get("created_at")
    day = DAY.fullmatch(started) if isinstance(started, str) else None
    if day is None:
        raise ArchiveError([f"{ATTEMPT_INFO} gives no start time for run {run} attempt {attempt}, so it cannot be "
                            "found by date."])
    return [*found, (DATE, day["day"])]


def find_attempt(settings, run, attempt, record_path, attempt_info, tries, delay, out):
    """After `run` archived an attempt and read its folder back, its entries in the finding index: a copy of GitHub's
    answer (attempt.json) at <repository>/find/<key>/<value>/<run>-<attempt>/attempt.json for each work item, pull
    request and the day (finding_keys), each created and read back like every write. Written last, so an entry always
    means a complete runs/<run>/<attempt>/ folder; a re-run keeps the identical blobs and creates a missing entry.
    record_path is the ci-record.json the folder archived, after select_run's checks; an attempt GitHub closed without
    a record (None) is found by its day alone."""
    try:
        record = read_json(record_path) if record_path is not None else None
        keys = finding_keys(record, read_json(attempt_info), run, attempt, out)
    except ArchiveError as error:
        error.problems.append(f"MISSING the finding index entries of {settings.repository} run {run} attempt {attempt} "
                              "are not in the archive.")
        raise
    for key, value in keys:
        write_entry(settings, f"{settings.repository}/{FIND}/{key}/{value}/{run}-{attempt}/", attempt_info,
                    f"the finding index entry {key} {value} of {settings.repository} run {run} attempt {attempt}",
                    tries, delay, out)


def preflight(settings, probe, out):
    """The identity can list the container and, with a probe name, create and read back a new empty blob: the name
    gains a random suffix, so every preflight creates a blob that did not exist (the identity may only create)."""
    stored(settings, f"{settings.repository}/", limit="1")
    print(f"{settings.account}/{settings.container} lists for {settings.repository}.", file=out)
    if probe is not None:
        if not TAG.fullmatch(probe):
            raise ArchiveError([f"--probe {probe!r} is not a plain name."])
        probe = f"{probe}-{uuid.uuid4().hex}"
        with tempfile.TemporaryDirectory() as work:
            empty = Path(work) / "probe"
            empty.write_bytes(b"")
            write(Selection(files={"probe": empty}), settings, f"{settings.repository}/preflight/{probe}/", out)


def main(argv=None, out=sys.stdout):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repository", default="")
    parser.add_argument("--account", default="")
    parser.add_argument("--container", default="")
    parser.add_argument("--tier", default="")
    parser.add_argument("--az", default="az")
    commands = parser.add_subparsers(dest="command", required=True)
    check = commands.add_parser("preflight")
    check.add_argument("--probe")
    collect = commands.add_parser("gather")
    collect.add_argument("--from", dest="source", required=True)
    collect.add_argument("--to", dest="target", required=True)
    collect.add_argument("--attempt", required=True, type=int,
                         help="the attempt whose artifacts are gathered: of a <name>-<attempt> one, the newest up to it")
    attempt = commands.add_parser("run")
    attempt.add_argument("--run", required=True, type=int)
    attempt.add_argument("--attempt", required=True, type=int)
    attempt.add_argument("--artifact", required=True)
    attempt.add_argument("--attempt-info", required=True)
    attempt.add_argument("--artifact-list", required=True)
    version = commands.add_parser("release")
    version.add_argument("--tag", required=True)
    version.add_argument("--dist", required=True)
    version.add_argument("--list", required=True)
    attempt.add_argument("--commit-index", action="store_true",
                         help="also write the commit index entry (PENDING approval; CI does not pass it)")
    for command in (attempt, version):
        command.add_argument("--tries", type=int, default=3)
        command.add_argument("--retry-delay", type=float, default=30)
    args = parser.parse_args(argv)
    settings = Settings(args.repository, args.account, args.container, args.tier, args.az)
    missing = {"run": lambda: f"{settings.repository} run {args.run} attempt {args.attempt}",
               "release": lambda: f"{settings.repository} release {args.tag}"}.get(args.command, lambda: None)()
    try:
        if args.command == "gather":
            return gather(args.source, args.target, out, args.attempt) or 0
        problems = settings.problems(writing=True)
        if args.command == "release" and not TAG.fullmatch(args.tag):
            problems.append(f"--tag {args.tag!r} is not a release tag.")
        if problems:
            raise ArchiveError([*problems, "Every archive setting is required; none has a default.",
                                *([f"MISSING {missing} is not in the archive."] if missing else [])])
        if args.command == "preflight":
            preflight(settings, args.probe, out)
        elif args.command == "run":
            archived, folder = {}, f"{settings.repository}/runs/{args.run}/{args.attempt}/"

            def select(work):
                """The attempt's checked selection, kept for the finding index, as its folder's layout keeps it."""
                archived["selection"] = select_run(args.artifact, args.attempt_info, args.artifact_list, args.run,
                                                   args.attempt, work)
                return in_layout(archived["selection"], settings, folder, work, out)
            with tempfile.TemporaryDirectory() as work:
                with_retries(lambda: select(work), settings, folder, missing, args.tries, args.retry_delay, out)
            if args.commit_index:
                index_attempt(settings, args.run, args.attempt, args.artifact, args.attempt_info, args.tries,
                              args.retry_delay, out)
            find_attempt(settings, args.run, args.attempt, archived["selection"].files.get(RUN_RECORD),
                         args.attempt_info, args.tries, args.retry_delay, out)
        else:
            with_retries(lambda: select_release(args.dist, args.list, args.tag), settings,
                         f"{settings.repository}/releases/{args.tag}/", missing, args.tries, args.retry_delay, out)
    except ArchiveError as error:
        for line in error.problems:
            print(f"PROBLEM {line}", file=out)
        return error.code
    return 0


if __name__ == "__main__":
    sys.exit(main())
