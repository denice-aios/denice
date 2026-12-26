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

Layout (provisional), in one container:
  <repository>/runs/<run>/<attempt>/   ci-record.json (eng/ci-record.py), attempt.json (GitHub's completed attempt) and
                                       the attempt's tests-<rid>.json, rust-tests-<rid>.json, coverage-<rid>.json,
                                       rust-coverage-<rid>.json and diagnostics-<os>.json recording sidecars and the
                                       test-ledger.json that the record names; or, for an attempt GitHub closed
                                       without a record, attempt.json and no-ci-record.json
  <repository>/releases/<tag>/         release-record.json and releases.json with their cosign bundles, and the tests,
                                       test ledger, coverage and recording sidecars the release record lists
  <repository>/preflight/<name>        an empty blob: the preflight's proof that this identity can write
The identity may create and read blobs; nothing here deletes, overwrites or re-tiers one.
Only those JSON names and the cosign bundles are ever uploaded: never a binary, video, log or install layout. Nothing is
overwritten: a blob already there that is the same file is kept, and one that differs stops the write before anything
is uploaded. After each write the folder is listed back, and every name, size, Content-MD5 and tier must match.

Commands (every one takes --repository <owner/name> --account <storage account> --container <container> --tier
<Hot|Cool|Cold|Archive>, with no default tier, and signs in with `az --auth-mode login`, the job's azure/login session):
  preflight [--probe <name>]   the settings are all given and the identity can list the container; with --probe, it can
                               also create a new empty blob, <repository>/preflight/<name>-<random>/probe, every time
  gather --from <folder> --to <folder>
                               copies the result files found anywhere under --from (downloaded artifacts) into --to, flat
  run --run <id> --attempt <n> --artifact <folder> --attempt-info <file> --artifact-list <file>
                               archives one closed attempt from its downloaded ci-record artifact: ci-record.json at its
                               root and the result files in results/. The artifact is untrusted (a pull request's own code
                               writes it): every file must be an allowed name, within the size caps, the shape its name
                               says, and named by the record, whose run and attempt must be the ones given. The folder is
                               named by --run and --attempt only, which the caller takes from GitHub's workflow_run event;
                               --attempt-info is GitHub's answer for that attempt, which must be completed, and
                               --artifact-list is GitHub's list of the run's artifacts named ci-record-<attempt>. Both come
                               from GitHub's API and are trusted. They tell a missing record from an attempt that has none:
                                 ci-record-<attempt> listed and not expired: the record must be in --artifact; when it was
                                   not downloaded, the attempt is missing and the run fails;
                                 not listed, and GitHub's conclusion is cancelled or startup_failure (the attempt was
                                   cancelled before its record job uploaded the record, or never started its jobs): the
                                   attempt is archived as attempt.json and no-ci-record.json, which says why;
                                 not listed with any other conclusion, or listed but expired: the record job should have
                                   left a record that cannot be read, so the attempt is missing and the run fails.
  release --tag <tag> --dist <folder> --list <folder>
                               archives a published version from the release job's dist folder and the published signed
                               list
  ledgers --head <sha> --to <folder> --out <file> [--git <checkout>]
                               reads, never writes, the test ledgers archived for this repository's earlier attempts,
                               <repository>/runs/<run>/<attempt>/test-ledger.json, for eng/test-ledger.py to recover a
                               gap in its history: each attempt holding a ledger, newest first, with its attempt.json
                               (GitHub's own answer for the attempt, archived beside it), each downloaded into --to and
                               checked against its Content-MD5. Only push runs' ledgers are candidates (a pull request
                               run's ledger is of its merge checkout and its own code). Each is a candidate with the
                               run, attempt and commit (head_sha) of attempt.json, never the ledger's word: "ledger"
                               when it reads and has the ledger's shape, "lost" when it does not match its Content-MD5
                               or has no ledger's shape. It stops after the first readable ledger whose commit is an
                               ancestor of --head (git merge-base --is-ancestor in --git). The candidates file it writes
                               (--out) says "source": "archive" and "archived": how many push runs' ledgers it read, so
                               0 means the archive holds none. Only --repository, --account and --container are needed;
                               a setting missing, az failing after the tries, or an archived attempt.json that is
                               missing, damaged or names another attempt is UNRECOVERABLE: no file is written, never an
                               empty answer that would read as "no history".
run, release and ledgers retry a failed az call from the original files (--tries, --retry-delay); when run or release
still cannot make the copy, they print the attempt or version that is missing from the archive.
Exit 0 when done and verified, 1 when a file or setting is missing or wrong, a blob would be overwritten or the listing
does not match, 2 when a file cannot be read or az still fails.
"""
import argparse
import base64
from dataclasses import dataclass, field
import hashlib
import importlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import uuid
import time

# Python started with -I does not search the script's folder; the release record's own code sits in eng/work.
sys.path.insert(0, str(Path(__file__).resolve().parent / "work"))
release = importlib.import_module("release")

TIERS = ("Hot", "Cool", "Cold", "Archive")
REPOSITORY = re.compile(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+")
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
# system in the field the file name gives; and the build's test ledger (eng/test-ledger.py), checked by its own shape.
RESULT = re.compile(r"(?P<kind>tests|rust-tests|coverage|rust-coverage)-(?P<target>[a-z0-9]+-[a-z0-9]+)\.json"
                    r"|diagnostics-(?P<os>macos|linux|windows)\.json|(?P<ledger>test-ledger)\.json")
# Binaries, installers, videos and logs: never in Azure, whatever the selection says.
NEVER = (".zip", ".exe", ".mp4", ".txt")
# The caps on an attempt's untrusted files (provisional): one file, and the whole attempt.
MAX_FILE = 8 * 1024 * 1024
MAX_ATTEMPT = 32 * 1024 * 1024
UNAVAILABLE = "unavailable"


class ArchiveError(Exception):
    """The copy cannot be made or does not verify; each line is one problem."""

    def __init__(self, problems, code=1):
        super().__init__("\n".join(problems))
        self.problems = list(problems)
        self.code = code


@dataclass
class Settings:
    """Where the archive is and how it is reached; every value comes from the caller, none has a default."""
    repository: str
    account: str
    container: str
    tier: str
    az: str = "az"

    def problems(self, writing=True):
        """What is missing or wrong; the tier only matters to a command that writes."""
        needed = ("repository", "account", "container") + (("tier",) if writing else ())
        found = [f"--{name} is not set." for name in needed if not getattr(self, name)]
        if self.repository and not REPOSITORY.fullmatch(self.repository):
            found.append(f"--repository {self.repository!r} is not <owner>/<name>.")
        if self.tier and self.tier not in TIERS:
            found.append(f"--tier {self.tier!r} is not one of Azure's access tiers {', '.join(TIERS)}.")
        return found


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
    key, want = ("os", match["os"]) if match["os"] else ("target", match["target"])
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


def select_release(dist, listing, tag):
    """A published version's files, all required; an ArchiveError naming every missing or wrong one."""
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
        required(dist, Path(recording["asset"]).with_suffix(".json").name, selection, problems)
    for name, path in selection.files.items():
        if RESULT.fullmatch(name):
            problems += shape_problems(path, name)
    return finish(selection, problems, dist, "the signed release record")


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
    GitHub lists none); an ArchiveError when the answer is for another attempt or the attempt has not closed."""
    info, listing = read_json(attempt_info), read_json(artifact_list)
    if not isinstance(info, dict) or (info.get("id"), info.get("run_attempt")) != (run, attempt):
        raise ArchiveError([f"{attempt_info} is not GitHub's answer for run {run} attempt {attempt}."])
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
    artifact, selection, problems = Path(artifact), Selection(), []
    results = artifact / "results"
    for path in sorted(artifact.rglob("*")):
        relative = path.relative_to(artifact).as_posix()
        if path.is_symlink():
            problems.append(f"{relative} is a link; the artifact may hold only files.")
        elif path.is_dir():
            if path != results:
                problems.append(f"{relative}/ is not an allowed folder.")
        elif path == artifact / RUN_RECORD or (path.parent == results and RESULT.fullmatch(path.name)):
            selection.files[path.name] = path
        else:
            problems.append(f"{relative} is not an allowed file.")
    if RUN_RECORD not in selection.files:
        problems.append(f"{RUN_RECORD} is not in {artifact}; nothing is uploaded.")
    sizes = {name: path.stat().st_size for name, path in selection.files.items()}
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
    selection.files[ATTEMPT_INFO] = Path(attempt_info)
    units = record.get("units")
    for uid, unit in sorted(units.items()) if isinstance(units, dict) else ():
        if isinstance(unit, dict) and unit.get("result") == "reused" and (
                not isinstance(unit.get("from"), dict) or unit["from"].get("attempt") is None):
            selection.notes.append(f"{uid} is reused without the attempt that produced it.")
    return finish(selection, problems, None, RUN_RECORD)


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


def gather(source, target, out):
    """Copies every result file found under the source folder into the target folder, flat, within the file cap; two
    different files of one name stop it."""
    problems, target = [], Path(target)
    target.mkdir(parents=True, exist_ok=True)
    for path in sorted(Path(source).rglob("*")):
        if path.is_symlink() or not path.is_file() or RESULT.fullmatch(path.name) is None:
            continue
        copy = target / path.name
        if path.stat().st_size > MAX_FILE:
            problems.append(f"{path} is {path.stat().st_size} bytes, over the {MAX_FILE}-byte cap.")
        elif copy.exists() and copy.read_bytes() != path.read_bytes():
            problems.append(f"{path} differs from another {path.name} already gathered.")
        elif not copy.exists():
            shutil.copyfile(path, copy)
            print(f"GATHERED {path.name}", file=out)
    if problems:
        raise ArchiveError(problems)


def content_md5(path):
    """The file's MD5 as Azure keeps it in Content-MD5: base64 of the digest."""
    return base64.b64encode(hashlib.md5(Path(path).read_bytes()).digest()).decode("ascii")


def az(settings, *arguments):
    """Runs az and returns what it printed; an ArchiveError with its message when it fails."""
    try:
        result = subprocess.run([settings.az, *arguments], capture_output=True, text=True)
    except OSError as error:
        raise ArchiveError([f"could not run {settings.az}: {error}"], code=2) from error
    if result.returncode != 0:
        raise ArchiveError([f"az {' '.join(arguments[:3])} failed (exit {result.returncode}): "
                            f"{(result.stderr or result.stdout).strip()}"], code=2)
    return result.stdout


def stored(settings, prefix, limit="*"):
    """{name after the prefix: (size, Content-MD5, tier)} for the blobs under the prefix."""
    output = az(settings, "storage", "blob", "list", "--auth-mode", "login", "--account-name", settings.account,
                "--container-name", settings.container, "--prefix", prefix, "--num-results", limit, "--output", "json")
    try:
        return {blob["name"][len(prefix):]: (blob["properties"]["contentLength"],
                                             blob["properties"]["contentSettings"]["contentMd5"],
                                             blob["properties"]["blobTier"]) for blob in json.loads(output or "[]")}
    except (ValueError, KeyError, TypeError) as error:
        raise ArchiveError([f"could not read az storage blob list's answer for {prefix}: {error}"], code=2) from error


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


def write(selection, settings, folder, out):
    """Uploads the selection under the folder without overwriting any blob, then lists it back and compares."""
    expected = {name: (path.stat().st_size, content_md5(path), settings.tier) for name, path in selection.files.items()}
    before = stored(settings, folder)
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


def retrying(action, tries, delay, out):
    """The action's result, run again after a failed az call (an ArchiveError with code 2) up to `tries` times."""
    for attempt in range(1, tries + 1):
        try:
            return action()
        except ArchiveError as error:
            if error.code != 2 or attempt == tries:
                raise
            print(f"RETRY {attempt} of {tries - 1}: {error.problems[0]}", file=out)
            time.sleep(delay)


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


def download(settings, name, path):
    """Downloads one blob to the path; an ArchiveError (code 2) when az fails."""
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    az(settings, "storage", "blob", "download", "--auth-mode", "login", "--account-name", settings.account,
       "--container-name", settings.container, "--name", name, "--file", str(path), "--no-progress", "--only-show-errors",
       "--output", "none")


def archived_attempt(settings, folder, files, run, attempt, work):
    """GitHub's archived answer for one attempt, downloaded and checked: it must match its Content-MD5 and be the
    answer for that run and attempt, with the commit it ran on."""
    if ATTEMPT_INFO not in files:
        raise ArchiveError([f"{folder}{ATTEMPT_INFO} is not in the archive beside the attempt's ledger."], code=2)
    path = Path(work) / str(run) / str(attempt) / ATTEMPT_INFO
    download(settings, folder + ATTEMPT_INFO, path)
    if content_md5(path) != files[ATTEMPT_INFO]:
        raise ArchiveError([f"{folder}{ATTEMPT_INFO} does not match its Content-MD5 {files[ATTEMPT_INFO]}."], code=2)
    info = read_json(path)
    if (not isinstance(info, dict) or (info.get("id"), info.get("run_attempt")) != (run, attempt)
            or not isinstance(info.get("head_sha"), str) or not release.test_ledger.COMMIT.fullmatch(info["head_sha"])):
        raise ArchiveError([f"{folder}{ATTEMPT_INFO} is not GitHub's answer for run {run} attempt {attempt} with its "
                            "commit."], code=2)
    return info


def archived_ledgers(settings, head, git, work):
    """The archive's candidates file for eng/test-ledger.py: each archived attempt's ledger, newest first, until the
    first readable one whose commit is an ancestor of HEAD."""
    test_ledger = release.test_ledger
    prefix = f"{settings.repository}/runs/"
    attempts = {}
    for name, (_size, md5, _tier) in stored(settings, prefix).items():
        parts = name.split("/")
        if len(parts) == 3 and parts[0].isdigit() and parts[1].isdigit() and parts[2] in (test_ledger.LEDGER, ATTEMPT_INFO):
            attempts.setdefault((int(parts[0]), int(parts[1])), {})[parts[2]] = md5
    is_ancestor = test_ledger.ancestry(git)
    runs, archived = [], 0
    for (run, attempt), files in sorted(attempts.items(), reverse=True):
        if test_ledger.LEDGER not in files:
            continue  # an attempt that never wrote a ledger leaves no gap
        folder = f"{prefix}{run}/{attempt}/"
        info = archived_attempt(settings, folder, files, run, attempt, work)
        if not test_ledger.trusted_run(info):
            continue
        archived += 1
        path = Path(work) / str(run) / str(attempt) / test_ledger.LEDGER
        download(settings, folder + test_ledger.LEDGER, path)
        if content_md5(path) != files[test_ledger.LEDGER]:
            runs.append(test_ledger.candidate(info, test_ledger.LOST, reason=f"the archived ledger does not match its "
                                              f"Content-MD5 {files[test_ledger.LEDGER]}", attempt=attempt))
            continue
        problems = shape_problems(path, test_ledger.LEDGER)
        if problems:
            runs.append(test_ledger.candidate(info, test_ledger.LOST, reason=" ".join(problems), attempt=attempt))
            continue
        runs.append(test_ledger.candidate(info, test_ledger.READABLE, path.resolve(), attempt=attempt))
        if is_ancestor(info["head_sha"], head) is True:
            break
    return {"archived": archived, "head": head, "runs": runs, "schema": test_ledger.SCHEMA, "source": test_ledger.ARCHIVE}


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


def unrecoverable(settings):
    return (f"UNRECOVERABLE the archive {settings.account or '(no account)'}/{settings.container or '(no container)'} "
            f"could not be read for {settings.repository or '(no repository)'}'s test ledgers, so a gap in the test "
            "history cannot be recovered; this is not an answer of no history.")


def read_ledgers(settings, args, out):
    """The ledgers command: the archive's candidates file, or UNRECOVERABLE and no file."""
    try:
        document = retrying(lambda: archived_ledgers(settings, args.head, args.git, args.to), args.tries, args.retry_delay,
                            out)
    except ArchiveError as error:
        error.problems.append(unrecoverable(settings))
        raise
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    Path(args.out).write_text(json.dumps(document, sort_keys=True, indent=1) + "\n", encoding="utf-8")
    print(f"{args.out}: {len(document['runs'])} candidates from the archive; {document['archived']} push runs' ledgers "
          "read.", file=out)
    return 0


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
    ledgers = commands.add_parser("ledgers")
    ledgers.add_argument("--head", required=True, help="this build's commit")
    ledgers.add_argument("--to", required=True, help="where the archived ledgers are downloaded")
    ledgers.add_argument("--out", required=True, help="the candidates file to write")
    ledgers.add_argument("--git", default=str(Path(__file__).resolve().parents[1]),
                         help="the checkout whose history decides ancestry")
    for command in (attempt, version, ledgers):
        command.add_argument("--tries", type=int, default=3)
        command.add_argument("--retry-delay", type=float, default=30)
    args = parser.parse_args(argv)
    settings = Settings(args.repository, args.account, args.container, args.tier, args.az)
    missing = {"run": lambda: f"{settings.repository} run {args.run} attempt {args.attempt}",
               "release": lambda: f"{settings.repository} release {args.tag}"}.get(args.command, lambda: None)()
    try:
        if args.command == "gather":
            return gather(args.source, args.target, out) or 0
        problems = settings.problems(writing=args.command != "ledgers")
        if args.command == "release" and not TAG.fullmatch(args.tag):
            problems.append(f"--tag {args.tag!r} is not a release tag.")
        if problems:
            raise ArchiveError([*problems, "Every archive setting is required; none has a default.",
                                *([f"MISSING {missing} is not in the archive."] if missing else []),
                                *([unrecoverable(settings)] if args.command == "ledgers" else [])])
        if args.command == "ledgers":
            return read_ledgers(settings, args, out)
        if args.command == "preflight":
            preflight(settings, args.probe, out)
        elif args.command == "run":
            with tempfile.TemporaryDirectory() as work:
                with_retries(lambda: select_run(args.artifact, args.attempt_info, args.artifact_list, args.run,
                                                args.attempt, work),
                             settings, f"{settings.repository}/runs/{args.run}/{args.attempt}/", missing, args.tries,
                             args.retry_delay, out)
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
