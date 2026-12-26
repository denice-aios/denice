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
  <repository>/commits/<sha>/<branch>/<run>-<attempt>/attempt.json
                                       the commit index: for each archived push attempt whose record lists a ledger, a
                                       copy of its attempt.json under the commit it ran on (head_sha) and its branch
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
                               A push attempt whose record lists a ledger is also indexed under the commit it ran
                               on: <repository>/commits/<head_sha>/<head_branch>/<run>-<attempt>/attempt.json, a
                               copy of --attempt-info, written and read back the same way (create only). A branch
                               whose name holds "/" is not indexed (its prefix would hold other branches').
  ledgers --head <sha> --branch <branch> (--attempt <run>:<attempt>... | --gaps <file>) --to <folder> --out <file>
          [--git <checkout>]
                               reads, never writes, only what eng/test-ledger.py's gaps name, for it to recover a gap
                               in its history; it never lists the container. Each named attempt, in order (each
                               --attempt, then the gaps file's), is fetched directly: <repository>/runs/<run>/<attempt>/
                               is listed for its blobs' Content-MD5 and only its attempt.json and test-ledger.json are
                               downloaded into --to and checked against it. attempt.json (GitHub's own answer for the
                               attempt, archived beside it) must be that run and attempt's, and a push run of
                               .github/workflows/ci.yml on --branch in --repository (event, head_branch, path and
                               repository, each required); the ledger must have the ledger's shape. Then each commit of
                               the gaps file, nearest first: <repository>/commits/<sha>/<branch>/ alone is listed and
                               the attempts it indexes are fetched the same way, newest first. It stops after the first
                               ledger recovered whose commit is an ancestor of --head (git merge-base --is-ancestor in
                               --git). Each recovered ledger is a candidate with the run, attempt and commit (head_sha)
                               of attempt.json, never the ledger's word. The candidates file it writes (--out) says
                               "source": "archive" and lists what it could not give: "refused" (attempt.json is not a
                               trusted push run on the branch), "unrecoverable" (missing or damaged) and "unindexed"
                               (commits the index holds nothing for); those stay gaps. Only --repository, --account and
                               --container are needed; a setting missing or az failing after the tries is
                               UNRECOVERABLE: no file is written, never an empty answer that would read as no history.
  baseline --branch <branch> (--attempt <run>:<attempt>... | --gaps <file>) --out <folder>
                               the same narrow fetch for ci-archive.yml, which a pull request cannot make itself: the
                               first named attempt the archive gives, after the same checks, is copied into
                               <out>/ledger-baseline-<run>-<attempt>/ (attempt.json and test-ledger.json) for the
                               workflow to upload as an artifact of that name; eng/test-ledger.py candidates reads it
                               back on the pull request's next attempt and believes only the archived attempt.json in
                               it. When the archive gives none of them, nothing is written.
run, release, ledgers and baseline retry a failed az call from the original files (--tries, --retry-delay); when run or release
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
# The commit index: <repository>/commits/<head_sha>/<branch>/<run>-<attempt>/attempt.json, a copy of GitHub's answer for
# each archived push attempt whose record lists a ledger, so recovery can look an ancestor commit up by its own prefix,
# never by listing the container. A branch with "/" in its name is not indexed: its prefix would hold other branches'.
INDEX_ENTRY = re.compile(r"(?P<run>[1-9][0-9]*)-(?P<attempt>[1-9][0-9]*)/attempt\.json")
BRANCH = re.compile(r"[A-Za-z0-9._-]+")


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


class NotRecovered(Exception):
    """One named attempt that the archive cannot give: `refused` when it is there but is not a push run of ci.yml on the
    branch in this repository, otherwise missing or damaged."""

    def __init__(self, reason, refused=False):
        super().__init__(reason)
        self.reason, self.refused = reason, refused


def archived_attempt(settings, folder, files, run, attempt, work):
    """GitHub's archived answer for one attempt, downloaded and checked: it must match its Content-MD5 and be the
    answer for that run and attempt, with the commit it ran on."""
    path = Path(work) / str(run) / str(attempt) / ATTEMPT_INFO
    download(settings, folder + ATTEMPT_INFO, path)
    if content_md5(path) != files[ATTEMPT_INFO]:
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} does not match its Content-MD5 {files[ATTEMPT_INFO]}")
    info = read_json(path)
    if (not isinstance(info, dict) or (info.get("id"), info.get("run_attempt")) != (run, attempt)
            or not isinstance(info.get("head_sha"), str) or not release.test_ledger.COMMIT.fullmatch(info["head_sha"])):
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} is not GitHub's answer for run {run} attempt {attempt} with its commit")
    return info


def fetch_attempt(settings, run, attempt, branch, work, commit=None):
    """One archived attempt's ledger, fetched directly: its folder <repository>/runs/<run>/<attempt>/ is the only one
    listed (for each blob's Content-MD5), and only its attempt.json and test-ledger.json are downloaded, each checked
    against its Content-MD5. attempt.json must be GitHub's answer for that run and attempt (on `commit`, when given),
    with the provenance of a push run of ci.yml on the branch in this repository (eng/test-ledger.py provenance; a
    field missing is refused); the ledger must have the ledger's shape. (info, the ledger's path), or NotRecovered."""
    test_ledger = release.test_ledger
    folder = f"{settings.repository}/runs/{run}/{attempt}/"
    files = {name: md5 for name, (_size, md5, _tier) in stored(settings, folder).items()}
    missing = [name for name in (ATTEMPT_INFO, test_ledger.LEDGER) if name not in files]
    if missing:
        raise NotRecovered(f"{folder} holds no {' and no '.join(missing)}")
    info = archived_attempt(settings, folder, files, run, attempt, work)
    if commit is not None and info["head_sha"] != commit:
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} ran on {info['head_sha']}, not {commit}", refused=True)
    why = test_ledger.provenance(info, settings.repository, branch)
    if why is not None:
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} is refused: {why}", refused=True)
    path = Path(work) / str(run) / str(attempt) / test_ledger.LEDGER
    download(settings, folder + test_ledger.LEDGER, path)
    if content_md5(path) != files[test_ledger.LEDGER]:
        raise NotRecovered(f"{folder}{test_ledger.LEDGER} does not match its Content-MD5 {files[test_ledger.LEDGER]}")
    problems = shape_problems(path, test_ledger.LEDGER)
    if problems:
        raise NotRecovered(" ".join(problems))
    return info, path


def indexed_attempts(settings, commit, branch):
    """The attempts the commit index holds for one commit on one branch, newest first: one listing, of
    <repository>/commits/<commit>/<branch>/ only."""
    prefix = f"{settings.repository}/commits/{commit}/{branch}/"
    found = [INDEX_ENTRY.fullmatch(name) for name in stored(settings, prefix)]
    return sorted(((int(m["run"]), int(m["attempt"])) for m in found if m), reverse=True)


def recover(settings, attempts, commits, branch, head, git, work, out):
    """The archive's candidates file for eng/test-ledger.py, fetched narrowly: the named attempts in their order
    (fetch_attempt), then the named commits nearest first, each looked up in the commit index by its own prefix and its
    attempts fetched directly, until the first ledger that is recovered and whose commit is an ancestor of HEAD. Every
    attempt it could not give is listed: "refused" (not a trusted push run on the branch) or "unrecoverable" (missing
    or damaged), and so is every commit the index holds nothing for. With no HEAD, it stops at the first ledger
    recovered. An az failure is an ArchiveError for the caller."""
    test_ledger = release.test_ledger
    is_ancestor = test_ledger.ancestry(git) if head else None
    runs, refused, unrecoverable, unindexed = [], [], [], []

    def attempt_found(run, attempt, commit=None):
        try:
            info, path = fetch_attempt(settings, run, attempt, branch, work, commit)
        except NotRecovered as failure:
            (refused if failure.refused else unrecoverable).append({"attempt": attempt, "reason": failure.reason, "run": run})
            print(f"{'REFUSED' if failure.refused else 'UNRECOVERABLE'} run {run} attempt {attempt}: {failure.reason}",
                  file=out)
            return False
        runs.append(test_ledger.candidate(info, test_ledger.READABLE, path.resolve(), attempt=attempt))
        print(f"RECOVERED run {run} attempt {attempt} ({info['head_sha']})", file=out)
        return head is None or is_ancestor(info["head_sha"], head) is True

    def search():
        for run, attempt in attempts:
            if attempt_found(run, attempt):
                return
        for commit in commits:
            found = indexed_attempts(settings, commit, branch)
            if not found:
                unindexed.append(commit)
            for run, attempt in found:
                if attempt_found(run, attempt, commit):
                    return
    search()
    return {"branch": branch, "head": head, "refused": refused, "runs": runs, "schema": test_ledger.SCHEMA,
            "source": test_ledger.ARCHIVE, "unindexed": unindexed, "unrecoverable": unrecoverable}


def index_attempt(settings, run, attempt, artifact, attempt_info, tries, delay, out):
    """After `run` archived a push attempt whose record lists a ledger, its entry in the commit index: a copy of
    GitHub's answer (attempt.json) at <repository>/commits/<head_sha>/<branch>/<run>-<attempt>/attempt.json, created
    and read back like every write. Nothing for any other attempt."""
    info = read_json(attempt_info)
    record = read_json(Path(artifact) / RUN_RECORD) if (Path(artifact) / RUN_RECORD).is_file() else None
    if not isinstance(record, dict) or record.get("ledger") != release.test_ledger.LEDGER or info.get("event") != "push":
        return
    sha, branch = info.get("head_sha"), info.get("head_branch")
    if not isinstance(sha, str) or not release.test_ledger.COMMIT.fullmatch(sha):
        raise ArchiveError([f"{ATTEMPT_INFO} names no commit for run {run} attempt {attempt}, so it cannot be indexed."])
    if not isinstance(branch, str) or not BRANCH.fullmatch(branch):
        print(f"NOTE run {run} attempt {attempt} is not indexed: its branch {branch!r} is not a plain name.", file=out)
        return
    folder = f"{settings.repository}/commits/{sha}/{branch}/{run}-{attempt}/"
    with_retries(lambda: Selection(files={ATTEMPT_INFO: Path(attempt_info)}), settings, folder,
                 f"the commit index entry of {settings.repository} run {run} attempt {attempt}", tries, delay, out)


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


def named(args):
    """(attempts, commits) to recover: each --attempt RUN:ATTEMPT in order, then those of the --gaps file
    (eng/test-ledger.py build --gaps; its commits come only from there)."""
    attempts, commits = [], []
    for text in args.attempt:
        match = re.fullmatch(r"([1-9][0-9]*):([1-9][0-9]*)", text)
        if not match:
            raise ArchiveError([f"--attempt {text!r} is not RUN:ATTEMPT."])
        attempts.append((int(match[1]), int(match[2])))
    if args.gaps:
        try:
            more, commits = release.test_ledger.read_gaps(args.gaps)
        except release.test_ledger.Refused as error:
            raise ArchiveError([str(error)]) from error
        attempts += more
    if not BRANCH.fullmatch(args.branch):
        raise ArchiveError([f"--branch {args.branch!r} is not a plain branch name."])
    if not attempts and not commits:
        raise ArchiveError(["Name the attempts to recover (--attempt RUN:ATTEMPT or --gaps); nothing is listed."])
    return list(dict.fromkeys(attempts)), commits


def read_ledgers(settings, args, out):
    """The ledgers command: the archive's candidates file for what was named, or UNRECOVERABLE and no file."""
    attempts, commits = named(args)
    try:
        document = retrying(lambda: recover(settings, attempts, commits, args.branch, args.head, args.git, args.to, out),
                            args.tries, args.retry_delay, out)
    except ArchiveError as error:
        error.problems.append(unrecoverable(settings))
        raise
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    Path(args.out).write_text(json.dumps(document, sort_keys=True, indent=1) + "\n", encoding="utf-8")
    print(f"{args.out}: {len(document['runs'])} ledgers recovered from the archive.", file=out)
    return 0


def write_baseline(settings, args, out):
    """The baseline command: the first named attempt the archive gives (recover, with no ancestry to check: ci-archive.yml
    checks out its own branch, not the pull request's commit, and the pull request's run checks ancestry), copied as
    <out>/ledger-baseline-<run>-<attempt>/ holding the archived attempt.json and test-ledger.json, for ci-archive.yml to
    upload as an artifact of that name. Nothing found writes nothing."""
    attempts, commits = named(args)
    with tempfile.TemporaryDirectory() as work:
        document = retrying(lambda: recover(settings, attempts, commits, args.branch, None, args.git, work, out),
                            args.tries, args.retry_delay, out)
        if not document["runs"]:
            print("No baseline: the archive gives none of the named attempts.", file=out)
            return 0
        found = document["runs"][0]
        folder = Path(args.out) / release.test_ledger.BASELINE.format(run=found["run"], attempt=found["attempt"])
        folder.mkdir(parents=True, exist_ok=True)
        source = Path(found["ledger"]).parent
        for name in (ATTEMPT_INFO, release.test_ledger.LEDGER):
            shutil.copyfile(source / name, folder / name)
    print(f"{folder}: the archived baseline of run {found['run']} attempt {found['attempt']} ({found['commit']}).",
          file=out)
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
    baseline = commands.add_parser("baseline")
    baseline.add_argument("--out", required=True, help="the folder to write ledger-baseline-<run>-<attempt>/ into")
    for command in (ledgers, baseline):
        command.add_argument("--branch", required=True, help="the branch whose push runs' ledgers may be recovered")
        command.add_argument("--attempt", action="append", default=[], help="RUN:ATTEMPT to fetch, in order")
        command.add_argument("--gaps", help="eng/test-ledger.py's gaps file: its attempts, then its commits")
        command.add_argument("--git", default=str(Path(__file__).resolve().parents[1]),
                             help="the checkout whose history decides ancestry")
    for command in (attempt, version, ledgers, baseline):
        command.add_argument("--tries", type=int, default=3)
        command.add_argument("--retry-delay", type=float, default=30)
    args = parser.parse_args(argv)
    settings = Settings(args.repository, args.account, args.container, args.tier, args.az)
    missing = {"run": lambda: f"{settings.repository} run {args.run} attempt {args.attempt}",
               "release": lambda: f"{settings.repository} release {args.tag}"}.get(args.command, lambda: None)()
    try:
        if args.command == "gather":
            return gather(args.source, args.target, out) or 0
        reading = args.command in ("ledgers", "baseline")
        problems = settings.problems(writing=not reading)
        if args.command == "release" and not TAG.fullmatch(args.tag):
            problems.append(f"--tag {args.tag!r} is not a release tag.")
        if problems:
            raise ArchiveError([*problems, "Every archive setting is required; none has a default.",
                                *([f"MISSING {missing} is not in the archive."] if missing else []),
                                *([unrecoverable(settings)] if reading else [])])
        if args.command == "ledgers":
            return read_ledgers(settings, args, out)
        if args.command == "baseline":
            return write_baseline(settings, args, out)
        if args.command == "preflight":
            preflight(settings, args.probe, out)
        elif args.command == "run":
            with tempfile.TemporaryDirectory() as work:
                with_retries(lambda: select_run(args.artifact, args.attempt_info, args.artifact_list, args.run,
                                                args.attempt, work),
                             settings, f"{settings.repository}/runs/{args.run}/{args.attempt}/", missing, args.tries,
                             args.retry_delay, out)
            index_attempt(settings, args.run, args.attempt, args.artifact, args.attempt_info, args.tries,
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
