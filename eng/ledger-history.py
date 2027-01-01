#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""The test ledger's history for one CI run, worked out before the build: what Prepare runs
(docs/feature-release-tracking-spec.html, "Prepare and Archive" and 8.2, the Ledger):

  "Prepare retrieves the previous test history before the build needs it. It can read the Azure archive. It passes
  only the history needed for this run to the build and test jobs. Those jobs receive no Azure credentials."
  "eng/test-ledger.py compares this build's catalogs with the nearest verified ancestor ledger on this branch. If the
  history has a gap, recover it once in CI before assigning an introduction date. Never take a newer ledger from an
  unrelated branch."

This file is self-contained: the standard library and git, gh and az, nothing else from eng/, so Prepare can run it from
working before the rest of the ledger exists there. eng/test-ledger.py (the ledger) and eng/release-archive.py (the
archive) import it; the logic below exists only here, the archive's settings (Archive) included. It also owns four small
helpers others import: the ancestry check (eng/check-recording.py), the GitHub read
(.github/actions/ci-proof-plan/proofs.py), the JSON writer (eng/coverage_record.py) and origin.json's shape and reader
(origin, read_origin: proofs.py, eng/coverage_record.py, eng/work/release.py and the ledger's first runs).

Commands:

  base-branch
      Prints the branch whose push runs hold this run's history (base_branch): a pull request's GITHUB_BASE_REF, a
      merge queue group's target branch (the event file's merge_group.base_ref without refs/heads/), else
      GITHUB_REF_NAME. Exit 2, printing nothing, when it cannot be decided or is not a plain branch name (only
      A-Z a-z 0-9 . _ / -, no "..", no leading "-"), since Prepare fetches refs/heads/<branch> with it.

  count-gaps --kind attempt|commits|history|unfinished <gaps.json>
      Prints how many gaps of that kind the file holds (0 for none), after fetch's shape check; exit 2 for a file
      that is not a gaps file. Prepare signs in to the archive only when the count of attempts is not 0.

  history --repository <owner/name> [--branch <branch>] --head <sha> --run <id> --attempt <n> --out <folder>
          [--git <checkout>] [--work <folder>]
      Lists the ledgers this run may compare with and works out its history, writing into --out:
        candidates.json  every push run of .github/workflows/ci.yml on the branch in this repository (event,
                         head_branch, path and repository: provenance), in any state, newest first, every attempt of
                         each but this one, read only through GitHub's API (gh api, gh run download) by its
                         ci-record-<attempt> artifact, until the first readable ledger whose commit is an ancestor of
                         --head and that records no unresolved gap. Each candidate carries GitHub's status and
                         conclusion for the run's latest attempt ("github-status", "github-conclusion"; null for an
                         earlier attempt) and "unfinished": "running" for the latest attempt of a run GitHub has not
                         finished, "cancelled" for an attempt cancelled before it left a ledger (both with the status
                         "lost"), else null; "lists-unfinished": true says the file is written so. The commit of
                         each run is
                         GitHub's head_sha for it, never the artifact's word. "oldest" names the oldest of those push
                         runs GitHub still lists. The branch is by default base_branch: a
                         pull request's GITHUB_BASE_REF, a merge queue group's target branch, else the run's own branch.
                         "run-numbers" {"from", "to", "missing"} (run_numbers): ci.yml's run numbers between the
                         nearest ancestor's run (else the oldest listed) and this run that GitHub does not list, each a
                         deleted run; null when that cannot be told. The listing counts as complete from "oldest" only
                         when "missing" is empty.
        ledgers/         each readable ledger it lists, as ledgers/<run>-<attempt>.json; candidates.json names them by
                         that path, relative to itself, so the folder can travel as one artifact.
        gaps.json        {"branch", "head", "history", "nearest", "gaps", "schema"}: the nearest verified ancestor and
                         each gap to recover (choose), with "history" "ancestor", "existing-working-history" or
                         "history-gap" as the ledger would read it before any recovery.
      Exit 0 when the files are written, whether or not there is a gap; 2 when GitHub does not answer.

  reread --gaps <gaps.json> --repository <owner/name> --out <file> [--work <folder>]
      The ledger job's one second read (reread), after the build: each ancestor attempt Prepare's gaps.json names as an
      unfinished gap GitHub had "in_progress" is read once more from GitHub (that attempt alone, gh api and gh run
      download), with no wait and no loop. --out is written only when there is such an attempt: a candidates file
      holding each one GitHub now reports completed and not cancelled, on the same commit, as a trusted push run, with a
      readable ledger (copied to reread-ledgers/ beside it). With no such gap nothing is read and nothing written. A
      queued or cancelled attempt, any other gap, and an attempt still running or not readable keep their gap. Exit 0;
      2 when the gaps file cannot be read.

  fetch (--gaps <gaps.json> | --attempt <run>:<attempt>...) --out <file> --repository <owner/name>
        --account <account> --container <container> [--branch <branch>] [--head <sha>] [--commit-index]
        [--git <checkout>] [--az <az>] [--tries <n>] [--retry-delay <s>]
      The one recovery from the archive (Prepare's; eng/release-archive.py only writes the archive).
      Recovers only the attempts named, each --attempt and then the gaps file's, in order, reading and never writing:
      <repository>/runs/<run>/<attempt>/ is listed for its blobs' Content-MD5 and only its attempt.json and
      test-ledger.json are downloaded beside --out (archive/<run>/<attempt>/) and checked against it. attempt.json
      (GitHub's answer for the attempt, archived beside its ledger) must be that run and attempt's and a push run of
      ci.yml on the branch in this repository (each provenance field required); the ledger must have the ledger's
      shape. It stops after the first ledger recovered whose commit is an ancestor of HEAD. Each recovered ledger is a
      candidate with attempt.json's run, attempt and commit. The file it writes (--out) is a candidates file, "source":
      "archive", with what it could not give: "refused" (not a trusted push run on the branch) and "unrecoverable"
      (missing or damaged); those stay gaps. The branch and HEAD come from the gaps file unless given. A setting missing
      or az failing after the tries is UNRECOVERABLE: no file, exit 2 (1 for a missing setting), never an empty answer.
      Gaps of commits (ancestors GitHub lists no run for) stay gaps, unless --commit-index (PENDING approval; nothing in
      CI passes it): then each commit of the gaps file, nearest first, is looked up by its own prefix,
      <repository>/commits/<sha>/<branch>/, and the attempts it indexes are fetched the same way, newest first, with
      the same stop; "unindexed" lists each commit the index holds nothing for.

The ancestor. A candidate is verified when its ledger can be read, names the run, attempt and commit the candidate
names, and git says its commit is an ancestor of this build's commit (git merge-base --is-ancestor). A commit that is not
an ancestor is refused however new it is. The nearest is the verified candidate whose commit every other verified
commit is an ancestor of, the newest attempt on that commit.

The gap and the first ledger (choose). A run whose commit does not hold eng/test-ledger.py (git ls-tree <sha> -- <path>), the
script that writes ledgers, never wrote one. A lost ledger is a gap only between the nearest ancestor and HEAD. With no
nearest, a listed ancestor run that holds the script and left no readable ledger is a gap of its attempt, and HEAD's
first-parent ancestors that hold the script and that no candidate names are a gap of commits when they are older than
the oldest push run GitHub still lists (at or after it, GitHub's listing is complete, so no run means no build ran:
no gap; unless a run number is missing since the nearest ancestor's run, a run deleted on its own, which could have
built any of them: then all of them are a gap), with a nearest or without; when no gap exists and there is no nearest, the run is the first to keep a ledger,
existing-working-history. A commit the clone does not hold is a gap, never "no script".

The unfinished build. An ancestor's push run that is still queued or running when this run lists its history, or whose
latest attempt was cancelled after a job of it started (its jobs listing shows a step or a runner; one GitHub shows
never started built nothing, as no run), between the nearest ancestor and HEAD, makes its commit a gap of
kind "unfinished" naming the run, its number, the attempt and GitHub's status and conclusion: never "no build ran" there,
and never this build's date for what that commit added. Nothing waits for it or fetches it from the archive: the
ledger job reads an attempt Prepare found in progress once more after the build (reread), and its ledger fills the gap
when that attempt has finished with one; a build that lists the history after the run has finished reads it as any
other.

The incomplete ledger. A ledger that records a gap it never resolved ("history": "history-gap") is not evidence that
the history before it was complete, so it is never the nearest ancestor: the walk goes on past it to an older ledger,
and when it lies between that ledger and HEAD it is a gap of kind "incomplete" naming its run and attempt, which fails
the build (no date for anything added since the older ledger) until a successful rerun of that build writes a ledger on
the same commit that records no gap. A rerun of the incomplete build itself (HEAD's own commit) is not stopped by it.

Rollout. Prepare runs working's copy of this file and the ledger job its own run's, so the two may differ. An
unfinished attempt is written with the status "lost", which an older ledger job reads as a gap too; and GitHub's
candidates file from a Prepare without "lists-unfinished" is never taken as a complete listing, and its attempts that
left no ledger are taken as possibly cancelled (read_candidates), so a run it missed is a gap, never "no build ran".
"""
import argparse
import base64
from dataclasses import dataclass
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time

SCHEMA = 1
LEDGER = "test-ledger.json"
ATTEMPT_INFO = "attempt.json"
# The script that writes ledgers, by its path in the repository: a commit without it never wrote a ledger.
TOOL = "eng/test-ledger.py"
COMMIT = re.compile(r"[0-9a-f]{40}")
# How the ledger reads a run's history (test-ledger.json "history").
ANCESTOR, EXISTING, GAP = "ancestor", "existing-working-history", "history-gap"
# A candidate's status (the candidates file).
READABLE, NO_LEDGER, NO_RECORD, LOST = "ledger", "no-ledger", "no-record", "lost"
STATUSES = (READABLE, NO_LEDGER, NO_RECORD, LOST)
# GitHub's words for a run (its status and conclusion, which describe the run's latest attempt): a finished run, one
# running now, and an attempt cancelled before it finished.
COMPLETED, IN_PROGRESS, CANCELLED = "completed", "in_progress", "cancelled"
# A candidate's "unfinished" (null for an attempt that finished): why its attempt gave its commit no build. RUNNING:
# GitHub's status for it is not "completed" (queued, in_progress, waiting, requested, pending, or none given), so it has
# no ledger yet; CANCELLED: GitHub's conclusion for it is "cancelled" and it left no ledger; UNRECORDED: it left no
# ledger and its candidates file comes from a Prepare that recorded neither (one without LISTS_UNFINISHED), so it may
# have been cancelled. An unfinished attempt's status is "lost", so a ledger job that predates "unfinished" reads it
# as a gap too, never as an attempt that built nothing.
RUNNING, UNRECORDED = "running", "unrecorded"
UNFINISHED = (RUNNING, CANCELLED, UNRECORDED)
# GitHub's candidates file says with this key (true) that it lists runs in any state and marks unfinished attempts; a
# file without it lists completed runs only, so its listing is never taken as complete (read_candidates).
LISTS_UNFINISHED = "lists-unfinished"
# Where a candidates file comes from: GitHub's artifacts (history) or the Azure archive (fetch).
GITHUB, ARCHIVE = "github", "archive"
# The kinds of gap, by how CI recovers each: "attempt", an attempt GitHub lists whose ledger cannot be read, fetched
# directly from the archive's runs/<run>/<attempt>/; "commits", ancestor commits that hold the script and that GitHub
# lists no run for; "history", what only a deeper fetch of the history can settle, or two lines of history, which the
# archive cannot recover; "unfinished", an ancestor's attempt that has not finished (queued or running) or was
# cancelled before it left a ledger: no archive holds a ledger it never wrote, so it is never fetched; only an attempt
# in progress is read once more, by the ledger job after the build (reread), and a later build reads it once finished; "incomplete", an ancestor's ledger that
# records a gap it never resolved (its "history" is "history-gap"), which is no baseline: only a successful rerun of
# that build replaces it. PROVISIONAL names.
GAP_ATTEMPT, GAP_COMMITS, GAP_HISTORY, GAP_UNFINISHED, GAP_INCOMPLETE = ("attempt", "commits", "history", "unfinished",
                                                                         "incomplete")
GAP_KINDS = (GAP_ATTEMPT, GAP_COMMITS, GAP_HISTORY, GAP_UNFINISHED, GAP_INCOMPLETE)
# How many first-parent ancestors of HEAD the commit walk looks at, at most (PROVISIONAL): past it, nothing is looked up,
# and what it could not reach stays a gap, never a first ledger.
WALK_CAP = 500
# A trusted push run of ci.yml in this repository (provenance): the fields GitHub gives a run, and the archived
# attempt.json carries, that say which workflow file, branch, event and repository it ran from.
CI_WORKFLOW = ".github/workflows/ci.yml"
# A base branch Prepare may fetch as refs/heads/<branch> (base_branch also refuses ".." and a leading "-").
PLAIN_BRANCH = re.compile(r"[A-Za-z0-9._/-]+")
PROVENANCE = ("event", "head_branch", "path", "repository")
# The archive's settings (Archive).
TIERS = ("Hot", "Cool", "Cold", "Archive")
REPOSITORY = re.compile(r"[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+")
# The commit index (PENDING approval; only with --commit-index, here and in eng/release-archive.py run):
# <repository>/commits/<head_sha>/<branch>/<run>-<attempt>/attempt.json, a copy of GitHub's answer for each archived push
# attempt whose record lists a ledger, so recovery can look an ancestor commit up by its own prefix, never by listing the
# container. A branch with "/" in its name is not indexed: its prefix would hold other branches'.
INDEX_ENTRY = re.compile(r"(?P<run>[1-9][0-9]*)-(?P<attempt>[1-9][0-9]*)/attempt\.json")
INDEX_BRANCH = re.compile(r"[A-Za-z0-9._-]+")


class Refused(Exception):
    """An input cannot be read, or GitHub does not answer."""


class ArchiveError(Exception):
    """The copy cannot be made or does not verify; each line is one problem."""

    def __init__(self, problems, code=1):
        super().__init__("\n".join(problems))
        self.problems = list(problems)
        self.code = code


@dataclass
class Archive:
    """Where the archive is and how it is reached, for reading here and for writing (eng/release-archive.py): every
    value comes from the caller, none has a default; the tier only matters to a command that writes."""
    repository: str
    account: str
    container: str
    tier: str = ""
    az: str = "az"

    def problems(self, writing=False):
        """What is missing or wrong."""
        needed = ("repository", "account", "container") + (("tier",) if writing else ())
        found = [f"--{name} is not set." for name in needed if not getattr(self, name)]
        if self.repository and not REPOSITORY.fullmatch(self.repository):
            found.append(f"--repository {self.repository!r} is not <owner>/<name>.")
        if self.tier and self.tier not in TIERS:
            found.append(f"--tier {self.tier!r} is not one of Azure's access tiers {', '.join(TIERS)}.")
        return found


# --- files ------------------------------------------------------------------------------------------------------------

def read_json(path, what):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise Refused(f"{path} cannot be read as {what}: {error}") from error


def write_json(path, document):
    """The document as JSON, two-space indented with a final newline, its folder made; eng/coverage_record.py writes
    through this too. The bytes are the same on every OS (UTF-8, LF line endings): the test ledger compares the Rust gate
    legs' rust-monikers.json byte for byte, and a file Windows writes in text mode would end its lines with CR LF."""
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as out:
        json.dump(document, out, indent=2)
        out.write("\n")


def origin(run, attempt, sha):
    """{run, attempt, sha}: the run, attempt and commit that produced a result, the shape origin.json keeps (written by
    .github/actions/ci-test-reuse and ci-proof-restore, read by the coverage record, the test results, the release
    record and the test ledger). The run is a positive whole number; an attempt or commit not recorded is None."""
    if isinstance(run, str) and run.isdigit():
        run = int(run)
    if type(run) is not int or run <= 0:
        raise Refused(f"an origin names no run: {run!r}")
    attempt = int(attempt) if isinstance(attempt, str) and attempt.isdigit() else attempt
    if attempt is not None and (type(attempt) is not int or attempt <= 0):
        raise Refused(f"an origin names no attempt: {attempt!r}")
    if sha is not None and not isinstance(sha, str):
        raise Refused(f"an origin names no commit: {sha!r}")
    return {"run": run, "attempt": attempt, "sha": sha}


def verified_origin(found):
    """The origin a published record may carry: a run, an attempt and a full commit, each recorded. A release refuses
    any result whose producer it cannot name exactly ("If signing or verification fails, or any required file is
    missing, fail the run"); origin() keeps reading an attempt or commit that was not recorded, for history only."""
    found = origin(found.get("run"), found.get("attempt"), found.get("sha"))
    if found["attempt"] is None:
        raise Refused(f"an origin of run {found['run']} names no attempt")
    if not isinstance(found["sha"], str) or not COMMIT.fullmatch(found["sha"]):
        raise Refused(f"an origin of run {found['run']} attempt {found['attempt']} names no full commit: {found['sha']!r}")
    return found


def artifact_root(folder, path):
    """The artifact a downloaded file belongs to: the folder directly under `folder`, the folder the artifacts were
    downloaded into, each into a folder of its own (actions/download-artifact with a pattern). Refused for a file
    outside it."""
    try:
        return Path(folder) / Path(path).resolve().relative_to(Path(folder).resolve()).parts[0]
    except (ValueError, IndexError) as error:
        raise Refused(f"{path} is not inside an artifact folder of {folder}") from error


def artifact_origin(folder, path):
    """Who produced a downloaded file: the origin.json at its artifact's root (artifact_root), where the restore step
    writes it (.github/actions/ci-proof-restore), or None for a file this run made. The one reading of that place, for
    the release record (eng/work/release.py) and the ledger's first runs (eng/test-ledger.py)."""
    return read_origin(artifact_root(folder, path))


def read_origin(folder):
    """The origin.json in the folder (an artifact restored from an earlier run, or a reused test project), or None when
    there is none; Refused when it is not {run, attempt, sha}."""
    path = Path(folder) / "origin.json"
    if not path.is_file():
        return None
    found = read_json(path, "an origin.json")
    if not isinstance(found, dict) or any(name not in found for name in ("run", "attempt", "sha")):
        raise Refused(f"{path} is not an origin.json of run, attempt and sha")
    try:
        return origin(found["run"], found["attempt"], found["sha"])
    except Refused as error:
        raise Refused(f"{path}: {error}") from error


def write_candidates(path, document):
    """A candidates file, each ledger under its folder named by its path relative to it, so the folder travels whole."""
    folder = Path(path).resolve().parent
    runs = []
    for found in document["runs"]:
        ledger = found.get("ledger")
        if ledger is not None and Path(ledger).resolve().is_relative_to(folder):
            found = dict(found, ledger=Path(ledger).resolve().relative_to(folder).as_posix())
        runs.append(found)
    write_json(path, dict(document, runs=runs))


def known_status(candidate, where):
    """Refused for a candidate whose status is not one of STATUSES, or whose "unfinished" is neither null nor one of
    UNFINISHED or is set on a readable ledger: a misspelt status is never read as a ledger that was not read, nor a
    misspelt unfinished as a finished build."""
    if candidate.get("status") not in STATUSES:
        raise Refused(f"{where}: run {candidate.get('run')} attempt {candidate.get('attempt')} has the status "
                      f"{candidate.get('status')!r}, not one of {', '.join(STATUSES)}")
    unfinished = candidate.get("unfinished")
    if unfinished is not None and (unfinished not in UNFINISHED or candidate["status"] == READABLE):
        raise Refused(f"{where}: run {candidate.get('run')} attempt {candidate.get('attempt')} has the status "
                      f"{candidate['status']!r} and unfinished {unfinished!r}, not null or one of "
                      f"{', '.join(UNFINISHED)} on an attempt without a readable ledger")


def as_listed(found, lists_unfinished):
    """A candidate of GitHub's candidates file as this ledger reads it. A file from a Prepare that predates
    LISTS_UNFINISHED did not say whether an attempt that left no ledger was cancelled: such an attempt is UNRECORDED, a
    gap between the nearest ancestor and HEAD, never a build."""
    if lists_unfinished or found.get("status") not in (NO_RECORD, NO_LEDGER) or found.get("unfinished") is not None:
        return found
    return dict(found, unfinished=UNRECORDED)


def read_candidates(paths):
    """(every candidate of the candidates files, GitHub's and the archive's alike, each relative ledger path read
    against its file's folder; the commit of the oldest push run GitHub still lists, from GitHub's file, when its run
    numbers show no deleted run since (run_numbers), or None). GitHub's file ("source" "github") without
    LISTS_UNFINISHED comes from a Prepare that listed completed runs only: a run still running is missing from it, so
    its listing is never complete (no oldest), and its attempts that left no ledger are read through as_listed."""
    runs, oldest = [], None
    for path in paths:
        document = read_json(path, "the candidate ledgers")
        try:
            lists_unfinished = document.get("source") != GITHUB or document.get(LISTS_UNFINISHED) is True
            numbers = document.get("run-numbers")
            if (isinstance(document.get("oldest"), dict) and oldest is None and isinstance(numbers, dict)
                    and numbers.get("missing") == [] and lists_unfinished):
                oldest = document["oldest"]["commit"]
            for found in document["runs"]:
                found = as_listed(found, lists_unfinished)
                known_status(found, path)
                ledger = found.get("ledger")
                if ledger is not None and not Path(ledger).is_absolute():
                    found = dict(found, ledger=str(Path(path).resolve().parent / ledger))
                runs.append(found)
        except (KeyError, TypeError, AttributeError) as error:
            raise Refused(f"{path} is not a candidates file: {error!r}") from error
    return runs, oldest


# --- gaps -------------------------------------------------------------------------------------------------------------

def gap(kind, text, **where):
    """One piece of a gap: its kind (GAP_ATTEMPT with run, attempt and commit; GAP_COMMITS with commits, nearest first;
    GAP_HISTORY; GAP_UNFINISHED with run, number, attempt, commit and GitHub's status and conclusion; GAP_INCOMPLETE
    with run, attempt and commit) and its sentence."""
    return {"kind": kind, "text": text, **where}


def gap_line(piece):
    """A gap's GAP line, machine-readable up to " :: ": its kind and what to recover, then the sentence.
      GAP attempt run=<id> attempt=<n> commit=<sha> :: <sentence>
      GAP commits count=<n> nearest=<sha> :: <sentence>      (the commits are in the --gaps file)
      GAP history :: <sentence>
      GAP unfinished run=<id> number=<n> attempt=<n> status=<status> conclusion=<conclusion> commit=<sha> :: <sentence>
      GAP incomplete run=<id> attempt=<n> commit=<sha> :: <sentence>"""
    if piece["kind"] in (GAP_ATTEMPT, GAP_INCOMPLETE):
        where = f" run={piece['run']} attempt={piece['attempt']} commit={piece['commit']}"
    elif piece["kind"] == GAP_UNFINISHED:
        where = (f" run={piece['run']} number={piece['number']} attempt={piece['attempt']} status={piece['status']} "
                 f"conclusion={piece['conclusion']} commit={piece['commit']}")
    elif piece["kind"] == GAP_COMMITS:
        where = f" count={len(piece['commits'])} nearest={piece['commits'][0]}"
    else:
        where = ""
    return f"GAP {piece['kind']}{where} :: {piece['text']}"


def read_gaps(path, limit=WALK_CAP):
    """(attempts [(run, attempt)], commits [sha]) to recover, in order, from a --gaps file. The file may come from a
    pull request's own run, so nothing in it is trusted beyond its shape: positive whole run and attempt numbers, full
    commit hashes, and no more than `limit` of each; what the archive then holds is checked as always. A history or
    unfinished piece names nothing to recover."""
    document = read_json(path, "a gaps file")
    attempts, commits = [], []
    try:
        if document["schema"] != SCHEMA:
            raise ValueError(f"schema {document['schema']!r}")
        for piece in document["gaps"]:
            if piece["kind"] == GAP_ATTEMPT:
                run, attempt = piece["run"], piece["attempt"]
                if not all(type(n) is int and n > 0 for n in (run, attempt)):
                    raise ValueError(f"run {run!r} attempt {attempt!r}")
                attempts.append((run, attempt))
            elif piece["kind"] == GAP_COMMITS:
                if not all(isinstance(c, str) and COMMIT.fullmatch(c) for c in piece["commits"]):
                    raise ValueError("a commit that is not a full hash")
                commits += [c for c in piece["commits"] if c not in commits]
            elif piece["kind"] not in GAP_KINDS:
                raise ValueError(f"kind {piece['kind']!r}")
    except (KeyError, TypeError, ValueError) as error:
        raise Refused(f"{path} is not a gaps file: {error!r}") from error
    if len(attempts) > limit or len(commits) > limit:
        raise Refused(f"{path} names more than {limit} attempts or commits")
    return list(dict.fromkeys(attempts)), commits


# --- git --------------------------------------------------------------------------------------------------------------

def git_answer(git, *arguments):
    """git's (exit code, output) in the checkout, never raising."""
    answer = subprocess.run(["git", "-C", str(git), *arguments], capture_output=True, text=True, check=False)
    return answer.returncode, answer.stdout.strip()


def shallow(git):
    return git_answer(git, "rev-parse", "--is-shallow-repository")[1] == "true"


def tool_check(git):
    """has_tool(commit): whether the commit holds this script, eng/test-ledger.py, so its run could have written a ledger;
    None when the clone does not hold the commit at all, which is a gap, never "no tool". The path is resolved through
    the commit's trees only (git ls-tree --name-only <sha> -- <path>), never the file's contents, so a clone made without
    file contents (--filter=blob:none) answers locally and never fetches anything lazily (git rev-parse --verify and
    git cat-file -e both need the file's contents there)."""
    def has_tool(commit):
        if git_answer(git, "cat-file", "-e", f"{commit}^{{commit}}")[0] != 0:
            return None
        code, listed = git_answer(git, "ls-tree", "--name-only", commit, "--", TOOL)
        return code == 0 and listed == TOOL
    return has_tool


def ancestor_answer(git, ancestor, descendant):
    """(whether descendant is ancestor or a descendant of it, ""), from git merge-base --is-ancestor; (None, git's
    error) when git cannot tell (a commit it does not hold). eng/check-recording.py's `contains` asks this too."""
    answer = subprocess.run(["git", "-C", str(git), "merge-base", "--is-ancestor", ancestor, descendant],
                            capture_output=True, text=True, check=False)
    if answer.returncode in (0, 1):
        return answer.returncode == 0, ""
    return None, answer.stderr.strip()


def ancestry(git):
    """is_ancestor(ancestor, descendant): ancestor_answer; None when a shallow clone cannot tell. In a full clone a
    commit git does not hold is no ancestor of anything it holds."""
    is_shallow = shallow(git)

    def is_ancestor(ancestor, descendant):
        found, _ = ancestor_answer(git, ancestor, descendant)
        if found is not None:
            return found
        return None if is_shallow else False
    return is_ancestor


def first_parent_walk(git, cap=None):
    """first_parents(head): (HEAD's first-parent ancestors, nearest first, without HEAD, at most `cap`, and why the
    list ends: "root", "shallow" (the clone's boundary) or "cap")."""
    cap = WALK_CAP if cap is None else cap
    code, boundary = git_answer(git, "rev-parse", "--git-path", "shallow")
    path = Path(boundary) if Path(boundary).is_absolute() else Path(git) / boundary
    shallow_ends = set(path.read_text().split()) if code == 0 and path.is_file() else set()

    def first_parents(head):
        code, out = git_answer(git, "rev-list", "--first-parent", f"--max-count={cap + 2}", head)
        found = out.split()[1:] if code == 0 else []
        if len(found) > cap:
            return found[:cap], "cap"
        last = found[-1] if found else head
        return found, "shallow" if last in shallow_ends else "root"
    return first_parents


# --- the nearest ancestor and the gaps --------------------------------------------------------------------------------

def shape_problems(document, where=LEDGER):
    """What is wrong with a ledger's shape: a schema 1 object naming its commit and run, with a test list of methods."""
    if not isinstance(document, dict) or document.get("schema") != SCHEMA:
        return [f"{where} is not a schema {SCHEMA} test ledger."]
    problems = []
    if not isinstance(document.get("commit"), str) or not COMMIT.fullmatch(document["commit"]):
        problems.append(f"{where} names no commit.")
    run = document.get("run")
    if not isinstance(run, dict) or not isinstance(run.get("id"), int) or not isinstance(run.get("attempt"), int):
        problems.append(f"{where} names no run and attempt.")
    tests = document.get("tests")
    if not isinstance(tests, list) or any(not isinstance(test, dict) or not isinstance(test.get("method"), str)
                                          or not isinstance(test.get("project"), str) for test in tests):
        problems.append(f"{where} has no list of tests, each with its project and method.")
    return problems


def verified_ledger(candidate):
    """The candidate's ledger once it reads and names the candidate's run, attempt and commit; else why not."""
    try:
        ledger = json.loads(Path(candidate["ledger"]).read_text(encoding="utf-8"))
    except (OSError, ValueError, TypeError) as error:
        return None, f"its ledger cannot be read: {error}"
    problems = shape_problems(ledger)
    if problems:
        return None, " ".join(problems)
    named = (ledger["commit"], ledger["run"]["id"], ledger["run"]["attempt"])
    if named != (candidate["commit"], candidate["run"], candidate["attempt"]):
        return None, f"its ledger names commit {named[0]} run {named[1]} attempt {named[2]}"
    return ledger, None


def note(candidate, reason):
    return {"attempt": candidate["attempt"], "commit": candidate["commit"], "reason": reason, "run": candidate["run"]}


def unfinished_gap(candidate):
    """The GAP_UNFINISHED piece for an attempt whose "unfinished" is set, naming its run, number, attempt and GitHub's
    status and conclusion for it."""
    run, attempt, commit = candidate["run"], candidate["attempt"], candidate["commit"]
    number, status, conclusion = (candidate.get("number"), candidate.get("github-status"),
                                  candidate.get("github-conclusion"))
    which = f"run {run} (number {number}) attempt {attempt} on {commit}, an ancestor of this build,"
    why = {RUNNING: f"has not finished (GitHub's status: {status}): what that commit added has no build yet to date it",
           CANCELLED: f"was cancelled before it left a ledger ({candidate.get('reason') or 'no reason given'}): it is "
                      "no build of that commit, so what that commit added cannot be dated",
           UNRECORDED: f"left no ledger ({candidate.get('reason') or 'no reason given'}) and the Prepare that listed it "
                       "does not record whether it was cancelled: it is no build of that commit, so what that commit "
                       "added cannot be dated"}[candidate["unfinished"]]
    return gap(GAP_UNFINISHED, f"{which} {why}", run=run, number=number, attempt=attempt, commit=commit, status=status,
               conclusion=conclusion)


def incomplete_gap(candidate):
    """The GAP_INCOMPLETE piece for an ancestor's verified ledger that records a gap it never resolved."""
    run, attempt, commit = candidate["run"], candidate["attempt"], candidate["commit"]
    return gap(GAP_INCOMPLETE, f"the ledger of run {run} attempt {attempt} ({commit}) records a gap it never resolved "
                               f"({GAP}), so it is no baseline and what that build added cannot be dated from it: a "
                               f"successful rerun of run {run} is required", run=run, attempt=attempt, commit=commit)


def choose(candidates, head, current, is_ancestor, has_tool, first_parents, complete_from=None):
    """(nearest {candidate, ledger} or None, refused, lost, gap pieces): every candidate checked against HEAD. A
    candidate whose commit does not hold this script (has_tool False) never wrote a ledger: whatever became of its
    artifacts, it is no gap. A lost ledger is a gap only between the nearest ancestor and HEAD: the nearest ancestor's
    ledger carries everything before it. With no nearest, every ancestor candidate whose commit holds the script and has
    no verified ledger is a gap (its run wrote a ledger, or should have). A verified ledger that records an unresolved
    gap is never the nearest. An unfinished attempt ("unfinished" set: queued or running, or cancelled or possibly
    cancelled before it left a ledger) on an ancestor whose commit holds the script is a GAP_UNFINISHED gap between the
    nearest ancestor and HEAD, and such an incomplete ledger a GAP_INCOMPLETE gap, with a nearest or without, unless it
    is on HEAD's commit or the nearest's. With a nearest or without, the first-parent ancestors of HEAD since it that
    hold the script, that no candidate names, and that are older than the oldest push run GitHub still lists
    (complete_from, its commit; unlisted_commits) are a gap too."""
    verified, incomplete, refused, lost, unknown, unread, unfinished = [], [], [], [], [], [], []
    for candidate in candidates:
        known_status(candidate, "a candidate")
        if (candidate["run"], candidate["attempt"]) == current:
            continue
        answer = is_ancestor(candidate["commit"], head)
        if answer is None:
            unknown.append(candidate)
            continue
        if not answer:
            refused.append(note(candidate, f"{candidate['commit']} is not an ancestor of {head}"))
            continue
        if candidate["status"] == READABLE:
            ledger, why = verified_ledger(candidate)
            if ledger is None:
                lost.append(dict(candidate, reason=why))
            else:
                (incomplete if ledger.get("history") == GAP else verified).append({"candidate": candidate,
                                                                                    "ledger": ledger})
        elif candidate.get("unfinished") is not None:
            unfinished.append(candidate)
        elif candidate["status"] == LOST:
            lost.append(candidate)
        else:
            unread.append(candidate)
    gaps = [gap(GAP_HISTORY, f"the shallow clone cannot tell whether {c['commit']} (run {c['run']} attempt "
                             f"{c['attempt']}) is an ancestor: fetch the history") for c in unknown]
    nearest = None
    if verified:
        tops = [v for v in verified if all(is_ancestor(o["candidate"]["commit"], v["candidate"]["commit"]) for o in verified)]
        if tops:
            nearest = max(tops, key=lambda v: (v["candidate"]["run"], v["candidate"]["attempt"]))
        else:
            gaps.append(gap(GAP_HISTORY, "the verified ancestor ledgers are on different lines of history ("
                            + ", ".join(sorted({v["candidate"]["commit"] for v in verified})) + "), so none is nearest"))
    # An archived copy of an attempt's ledger that verifies stands in for its lost listing, whether complete or not.
    recovered = {(v["candidate"]["run"], v["candidate"]["attempt"]) for v in verified + incomplete}

    def wrote_one(candidate):
        """Whether the candidate's commit holds the script; False adds nothing, None (not in the clone) is a gap."""
        tool = has_tool(candidate["commit"])
        if tool is None:
            gaps.append(gap(GAP_HISTORY, f"the clone does not hold {candidate['commit']} (run {candidate['run']} attempt "
                                         f"{candidate['attempt']}), so it cannot tell whether that run wrote a ledger: "
                                         "fetch the history"))
        return bool(tool)

    def attempt_gap(candidate, text):
        gaps.append(gap(GAP_ATTEMPT, text, run=candidate["run"], attempt=candidate["attempt"],
                        commit=candidate["commit"]))

    def since_nearest(candidate):
        """Whether the candidate's attempt comes after the nearest ancestor (True when there is none), so the nearest's
        ledger does not carry it; False when it is older, whose history the nearest's ledger carries; None, with a gap
        of history, when the shallow clone cannot place it."""
        if nearest is None:
            return True
        near = nearest["candidate"]
        later = is_ancestor(near["commit"], candidate["commit"])
        if later is None:
            gaps.append(gap(GAP_HISTORY, f"the shallow clone cannot place {candidate['commit']} against "
                                         f"{near['commit']}: fetch the history"))
            return None
        same = candidate["commit"] == near["commit"]
        return later and not (same and (candidate["run"], candidate["attempt"]) < (near["run"], near["attempt"]))

    # Nearest first: recovery fetches them in this order and may stop at the first one it recovers.
    for candidate in sorted(lost, key=lambda c: (c["run"], c["attempt"]), reverse=True):
        if (candidate["run"], candidate["attempt"]) in recovered:
            continue  # an archived copy of the same attempt's ledger was added and verified
        if not since_nearest(candidate) or not wrote_one(candidate):
            continue
        attempt_gap(candidate, f"the ledger of run {candidate['run']} attempt {candidate['attempt']} "
                               f"({candidate['commit']}) is lost: {candidate.get('reason') or 'unreadable'}; recover it "
                               "from the archive")

    def undated(candidate):
        """Whether what the candidate's commit added is undated for this build: it is between the nearest ancestor and
        HEAD and holds the script. One on HEAD's commit or the nearest's builds the same tests as they do, and hides
        nothing."""
        if candidate["commit"] == head or (nearest is not None and candidate["commit"] == nearest["candidate"]["commit"]):
            return False
        return bool(since_nearest(candidate)) and wrote_one(candidate)

    # An ancestor's attempt that is still queued or running, or left no ledger and was (or may have been) cancelled:
    # what its commit added is undated, never "no build ran" and never this build's date.
    for candidate in sorted(unfinished, key=lambda c: (c["run"], c["attempt"]), reverse=True):
        if (candidate["run"], candidate["attempt"]) not in recovered and undated(candidate):
            gaps.append(unfinished_gap(candidate))
    # An ancestor's ledger that records an unresolved gap is no baseline (never nearest): it carries no evidence that
    # the history before it was complete, and walking past it to an older ledger would give HEAD's date to what it
    # added. So it is a gap naming its run and attempt, and only a successful rerun of that build (a ledger on the same
    # commit that records no gap) replaces it.
    for found in sorted(incomplete, key=lambda v: (v["candidate"]["run"], v["candidate"]["attempt"]), reverse=True):
        if undated(found["candidate"]):
            gaps.append(incomplete_gap(found["candidate"]))
    if nearest is None and not verified:
        for candidate in sorted(unread, key=lambda c: (c["run"], c["attempt"]), reverse=True):
            # An earlier attempt of this very commit that left no ledger hides no history: it built the same tests.
            if candidate["commit"] == head or (candidate["run"], candidate["attempt"]) in recovered:
                continue
            if wrote_one(candidate):
                attempt_gap(candidate, f"run {candidate['run']} attempt {candidate['attempt']} ({candidate['commit']}) "
                                       f"holds {TOOL} but left no ledger ({candidate['status']}: "
                                       f"{candidate.get('reason') or 'no reason given'}), so this build cannot be the "
                                       "first to keep one")
    gaps += unlisted_commits(head, {c["commit"] for c in candidates}, has_tool, first_parents, complete_from, is_ancestor,
                             nearest["candidate"]["commit"] if nearest else None)
    refused.sort(key=lambda item: (item["run"], item["attempt"]))
    return nearest, refused, lost, gaps


def unlisted_commits(head, listed, has_tool, first_parents, complete_from, is_ancestor, nearest=None):
    """The gap pieces of the history no candidate names, between the nearest ancestor and HEAD: HEAD's first-parent
    ancestors, nearest first, from its parent until a commit the nearest ancestor's commit holds (its ledger carries
    everything before), a commit that does not hold the script (no ledger before it), the root, or WALK_CAP commits.
    A commit a candidate names is left to that candidate (a lost ledger is its attempt's gap). Any other commit that
    holds the script either had no build or had one whose run GitHub no longer lists. GitHub lists a branch's push runs
    newest first without holes, so at or after the commit of the oldest push run it still lists (complete_from, by git
    ancestry) its listing is complete: no run listed means no build ran there, which is no gap, and the next build is
    rightly the first to hold what it added. Older than that, or with no run listed at all, the commit is unknown: one
    GAP_COMMITS piece, nearest first, never read as "no build" or as a first ledger. A walk that reaches the end of a
    shallow clone, or WALK_CAP, on a commit that holds the script is a gap too."""
    commits, end = first_parents(head)
    walk = []
    for commit in commits:
        if nearest is not None and is_ancestor(commit, nearest) is True:
            return gaps_of(walk, None)
        tool = has_tool(commit)
        if tool is None:
            return gaps_of(walk, f"the clone does not hold {commit}, a first-parent ancestor of {head}, so it cannot tell "
                                 "whether a ledger was written there: fetch the history")
        if not tool:
            return gaps_of(walk, None)
        if commit in listed or (complete_from is not None and is_ancestor(complete_from, commit) is True):
            continue
        walk.append(commit)
    last = commits[-1] if commits else head
    if end == "shallow" and has_tool(last):
        return gaps_of(walk, f"the shallow clone ends at {last}, which holds {TOOL}, so it cannot tell what was built "
                             "before it: fetch the history")
    if end == "cap":
        return gaps_of(walk, f"the {WALK_CAP} nearest first-parent ancestors of {head} all hold {TOOL} and the nearest "
                             "ancestor is not among them, so the history beyond them is not looked up")
    return gaps_of(walk, None)


def gaps_of(walk, history):
    pieces = []
    if walk:
        pieces.append(gap(GAP_COMMITS, f"{len(walk)} first-parent ancestors of this build hold {TOOL}, GitHub lists no "
                                       f"run for them and they are older than the oldest push run it still lists "
                                       f"(nearest {walk[0]}): whether a build ran there is unknown", commits=walk))
    if history:
        pieces.append(gap(GAP_HISTORY, history))
    return pieces


def provenance(run, repository, branch, workflow=CI_WORKFLOW, event="push"):
    """None when a run, as GitHub describes it (a run of its API, or an archived attempt.json), is a run of `workflow`
    for `event` on `branch` in `repository`; otherwise why it is refused. `event` may instead be a tuple of the events
    accepted, and `branch` None accepts any branch GitHub names. A field missing is refused, never trusted. The
    repository is GitHub's repository.full_name: a string in attempt.json, the repository object in the API's run."""
    if not isinstance(run, dict):
        return "it is not GitHub's description of a run"
    missing = [name for name in PROVENANCE if run.get(name) in (None, "")]
    if missing:
        return f"it does not say its {', '.join(missing)}"
    owner = run["repository"]
    owner = owner.get("full_name") if isinstance(owner, dict) else owner
    events = event if isinstance(event, tuple) else (event,)
    for name, have, want in (("event", run["event"], events), ("head_branch", run["head_branch"], (branch,)),
                             ("path", run["path"], (workflow,)), ("repository", owner, (repository,))):
        if name == "head_branch" and branch is None:
            continue
        if have not in want:
            return f"its {name} is {have!r}, not " + (repr(want[0]) if len(want) == 1 else f"one of {', '.join(want)}")
    return None


# --- GitHub -----------------------------------------------------------------------------------------------------------

def gh_api(path):
    """Every page of a GitHub REST answer (`gh api --paginate --slurp`), or None when GitHub did not answer readably.
    .github/actions/ci-proof-plan/proofs.py reads GitHub through this too."""
    answer = subprocess.run(["gh", "api", "--paginate", "--slurp", path], capture_output=True, text=True)
    if answer.returncode:
        return None
    try:
        return json.loads(answer.stdout)
    except ValueError:
        return None


class GitHub:
    """The reads the candidates need, for one repository: the branch's push runs of ci.yml, a run's artifacts with
    whether each expired, and an artifact's download. Each returns None when GitHub cannot answer."""

    def __init__(self, repo, work):
        self.repo, self.work = repo, Path(work)

    def runs(self, branch):
        """Every push run of ci.yml on the branch, in any state: finished, queued or running."""
        pages = gh_api(f"repos/{self.repo}/actions/workflows/{Path(CI_WORKFLOW).name}/runs"
                       f"?branch={branch}&event=push&per_page=100")
        return None if pages is None else [run for page in pages for run in page["workflow_runs"]]

    def runs_since(self, created):
        """Every run of ci.yml created at or after `created`, of any event and branch, in any state."""
        pages = gh_api(f"repos/{self.repo}/actions/workflows/{Path(CI_WORKFLOW).name}/runs"
                       f"?created=%3E%3D{created}&per_page=100")
        return None if pages is None else [run for page in pages for run in page["workflow_runs"]]

    def attempt(self, run_id, attempt):
        """GitHub's description of one attempt of a run (its status, conclusion and head_sha are that attempt's), or
        None when GitHub does not answer."""
        pages = gh_api(f"repos/{self.repo}/actions/runs/{run_id}/attempts/{attempt}")
        return pages[0] if isinstance(pages, list) and pages and isinstance(pages[0], dict) else None

    def attempt_job_pages(self, run_id, attempt):
        """Every page of GitHub's jobs listing for one attempt of a run, or None when GitHub does not answer."""
        return gh_api(f"repos/{self.repo}/actions/runs/{run_id}/attempts/{attempt}/jobs?per_page=100")

    def artifact_entries(self, run_id):
        pages = gh_api(f"repos/{self.repo}/actions/runs/{run_id}/artifacts?per_page=100")
        return None if pages is None else [a for page in pages for a in page["artifacts"]]

    def download(self, run_id, name):
        """The folder the artifact was downloaded into, or None."""
        destination = self.work / str(run_id) / name
        answer = subprocess.run(["gh", "run", "download", str(run_id), "--repo", self.repo, "-n", name, "-D",
                                 str(destination)], capture_output=True, text=True)
        return destination if answer.returncode == 0 else None


def artifact_json(folder, name):
    """A downloaded artifact's JSON file, or None when it cannot be read."""
    try:
        return json.loads(Path(folder, name).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def candidate(run, status, ledger_path=None, reason=None, attempt=None, unfinished=None):
    """One candidate: an attempt of a run as GitHub describes it (its id, run_number, head_sha and created_at; the
    attempt is the run's run_attempt unless given), with what became of its ledger, and why it gave its commit no build
    when it did not finish (unfinished, one of UNFINISHED, or None). GitHub's status and conclusion describe the run's
    latest attempt only, so an earlier attempt has neither (None)."""
    attempt = int(attempt or run["run_attempt"])
    latest = attempt == int(run.get("run_attempt") or 1)
    return {"attempt": attempt, "commit": run["head_sha"], "created": run.get("created_at"),
            "github-conclusion": run.get("conclusion") if latest else None,
            "github-status": run.get("status") if latest else None,
            "ledger": None if ledger_path is None else str(ledger_path), "number": run.get("run_number"),
            "reason": reason, "run": run["id"], "status": status, "unfinished": unfinished}


def complete_jobs(pages):
    """The jobs of a jobs listing GitHub answered completely: every page a mapping with the same total_count and a list
    of jobs, and as many jobs in all as that count. None for anything else (no answer, a page that cannot be read, or
    fewer or more jobs than GitHub counts): a listing that may be missing a job tells nothing about that job."""
    if not isinstance(pages, list) or not pages or not all(isinstance(page, dict) for page in pages):
        return None
    counts = [page.get("total_count") for page in pages]
    if any(type(count) is not int for count in counts) or len(set(counts)) != 1 \
            or not all(isinstance(page.get("jobs"), list) for page in pages):
        return None
    jobs = [job for page in pages for job in page["jobs"]]
    return jobs if len(jobs) == counts[0] else None


def never_started(github, run_id, attempt):
    """Whether GitHub's jobs listing for that attempt shows that no job of it ever started, the same as no run: GitHub
    answers it completely (complete_jobs), and every job in it is a mapping whose steps are an empty list and that names
    no runner (a job that reached a runner always has its first step, Set up job). False for anything else: a read
    failure, a partial listing, a job with a step or a runner, or a job that cannot be read. An attempt not shown never
    to have started is never taken as no build; it stays a gap, so no false date is given."""
    jobs = complete_jobs(github.attempt_job_pages(run_id, attempt))
    if jobs is None:
        return False
    return all(isinstance(job, dict) and job.get("steps") == [] and "runner_id" in job and job["runner_id"] is None
               and "runner_name" in job and job["runner_name"] is None for job in jobs)


def finished_or_cancelled(found, github):
    """The candidate as listed: one that left no ledger (no record, or a record that lists none) on an attempt GitHub
    concludes "cancelled" becomes lost and CANCELLED, keeping why in its reason, unless GitHub's jobs listing shows that
    no job of it ever started (never_started): such an attempt was cancelled while queued, built nothing, and stays an
    attempt that left no ledger, read as any other (no gap past the nearest ancestor). Any other stays as it is."""
    if found["status"] not in (NO_RECORD, NO_LEDGER) or found["github-conclusion"] != CANCELLED:
        return found
    if never_started(github, found["run"], found["attempt"]):
        return dict(found, reason=f"cancelled before any job started ({found['status']}: {found['reason']})")
    return dict(found, reason=f"cancelled ({found['status']}: {found['reason']})", status=LOST, unfinished=CANCELLED)


def records_gap(path):
    """Whether the ledger at path reads as one that records a gap it never resolved ("history" "history-gap"); a
    ledger that does not read is left to choose, which finds it lost."""
    try:
        document = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return False
    return isinstance(document, dict) and document.get("history") == GAP


def attempt_candidate(github, run, attempt, entries):
    """One attempt's candidate from its ci-record-<attempt> artifact."""
    base = candidate(run, None, attempt=attempt)
    name = f"ci-record-{attempt}"
    found = [entry for entry in entries if entry.get("name") == name]
    if not found:
        return dict(base, status=NO_RECORD, reason=f"GitHub lists no {name} artifact")
    if any(entry.get("expired") for entry in found):
        return dict(base, status=LOST, reason=f"{name} has expired")
    folder = github.download(run["id"], name)
    if folder is None:
        return dict(base, status=LOST, reason=f"{name} could not be downloaded")
    record = artifact_json(folder, "ci-record.json")
    own = record.get("run") if isinstance(record, dict) else None
    if not isinstance(own, dict) or (own.get("id"), own.get("attempt")) != (run["id"], attempt):
        return dict(base, status=LOST, reason=f"{name} holds no ci-record.json for run {run['id']} attempt {attempt}")
    if record.get("ledger") is None:
        return dict(base, status=NO_LEDGER, reason="its record lists no ledger")
    path = Path(folder) / "results" / LEDGER
    if record.get("ledger") != LEDGER or not path.is_file():
        return dict(base, status=LOST, reason=f"its record lists {record.get('ledger')!r}, which {name} does not hold")
    return candidate(run, READABLE, path, attempt=attempt)


def base_branch(environ=os.environ):
    """The branch whose push runs hold this build's candidate ledgers, from the run's own GitHub variables: a pull
    request's base branch (GITHUB_BASE_REF), a merge queue group's target branch (the event's merge_group.base_ref,
    refs/heads/ removed: GitHub sets no GITHUB_BASE_REF for merge_group, and its GITHUB_REF_NAME is the queue's
    temporary gh-readonly-queue/... branch), and for a push or any other run the branch it ran on (GITHUB_REF_NAME). A
    short-lived branch has no push runs of its own (ci.yml runs on pushes to working, fast, dev and main only), so its
    pull request's history is its base branch's."""
    event = environ.get("GITHUB_EVENT_NAME")
    if event in ("pull_request", "pull_request_target"):
        branch = environ.get("GITHUB_BASE_REF")
    elif event == "merge_group":
        try:
            payload = json.loads(Path(environ["GITHUB_EVENT_PATH"]).read_text(encoding="utf-8"))
            branch = payload["merge_group"]["base_ref"].removeprefix("refs/heads/")
        except (KeyError, OSError, ValueError, TypeError, AttributeError) as error:
            raise Refused(f"the merge_group event does not name its target branch: {error!r}") from error
    else:
        branch = environ.get("GITHUB_REF_NAME")
    if not branch:
        raise Refused(f"the {event or 'unknown'} run names no branch whose push runs hold its candidate ledgers")
    if not PLAIN_BRANCH.fullmatch(branch) or ".." in branch or branch.startswith("-"):
        raise Refused(f"the base branch {branch!r} is not a plain branch name (only A-Z a-z 0-9 . _ / -, no '..', no "
                      "leading '-')")
    return branch


def list_candidates(github, branch, head, current, is_ancestor):
    """The candidates file: the branch's push runs of ci.yml in this repository (provenance), in any state, newest
    first, every attempt of each but this one (`current`), until the first readable ledger whose commit is an ancestor
    of HEAD and records no unresolved gap (records_gap: a ledger that does is no baseline, so the walk goes on past it);
    and the oldest of those push runs GitHub still lists ("oldest": its commit and run), from which on its listing is
    complete. A run GitHub has not finished (its status is not "completed") gives its latest attempt as lost and
    RUNNING, read no further: it has no ledger yet; its earlier attempts finished and are read as any other. An attempt
    GitHub concludes "cancelled" that left no ledger is lost and CANCELLED unless its complete jobs listing shows that no
    job of it ever started (finished_or_cancelled)."""
    runs = github.runs(branch)
    if runs is None:
        raise Refused(f"GitHub did not list the push runs of {branch}")
    trusted = [run for run in runs if provenance(run, github.repo, branch) is None]
    oldest = min(trusted, key=lambda r: r["id"]) if trusted else None
    found = []
    for run in sorted(trusted, key=lambda r: r["id"], reverse=True):
        latest = int(run.get("run_attempt") or 1)
        attempts = [n for n in range(latest, 0, -1) if (run["id"], n) != current]
        if attempts[:1] == [latest] and run.get("status") != COMPLETED:
            found.append(candidate(run, LOST, reason=f"GitHub's status for it is {run.get('status')}, not {COMPLETED}",
                                   attempt=latest, unfinished=RUNNING))
            attempts = attempts[1:]
        if not attempts:
            continue
        entries = github.artifact_entries(run["id"])
        if entries is None:
            found += [candidate(run, LOST, reason="GitHub did not list the run's artifacts", attempt=n) for n in attempts]
            continue
        stop = False
        for attempt in attempts:
            read = finished_or_cancelled(attempt_candidate(github, run, attempt, entries), github)
            found.append(read)
            stop = stop or (read["status"] == READABLE and is_ancestor(read["commit"], head) is True
                            and not records_gap(read["ledger"]))
        if stop:
            break
    return {"branch": branch, "head": head,
            "oldest": {"commit": oldest["head_sha"], "created": oldest.get("created_at"), "number": oldest.get("run_number"),
                       "run": oldest["id"]} if oldest else None,
            "runs": found, "schema": SCHEMA, "source": GITHUB, LISTS_UNFINISHED: True}


def run_numbers(github, start, run_id):
    """{"from", "to", "missing"}: the run numbers of ci.yml between `start` (the nearest ancestor's run, else the oldest
    push run GitHub lists) and this run (run_id) that GitHub does not list, or None when that cannot be told.

    A completed run can be deleted on its own, so B still listed says nothing about a C built after it. A workflow's
    run_number counts every run of it, of any event and branch; a re-run is a new attempt of the same run, keeping its
    id and number. So every run created since `start` is listed, by creation time only (GitHub's created filter), and a
    number missing between start's and this run's is a deleted run, which could have built any commit. Not confirmed
    here from GitHub's documentation: that a run which failed to start keeps a listed number, and that no number is
    ever skipped. Any missing number is therefore taken as a deleted run (a gap), never as nothing; a listing GitHub
    does not give, a start without its number or time, or this run missing from the listing is None (not complete)."""
    if not start or not isinstance(start.get("number"), int) or not start.get("created"):
        return None
    runs = github.runs_since(start["created"])
    numbers = {run.get("run_number") for run in runs or ()}
    own = [run.get("run_number") for run in runs or () if run.get("id") == run_id]
    if runs is None or not own or not isinstance(own[0], int):
        return None
    return {"from": start["number"], "missing": [n for n in range(start["number"] + 1, own[0]) if n not in numbers],
            "to": own[0]}


def history(github, branch, head, current, git, out):
    """The history command: candidates.json, ledgers/ and gaps.json in `out`; the gaps document."""
    out = Path(out)
    document = list_candidates(github, branch, head, current, ancestry(git))
    for found in document["runs"]:
        if found["status"] == READABLE:
            copy = out / "ledgers" / f"{found['run']}-{found['attempt']}.json"
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(found["ledger"], copy)
            found["ledger"] = str(copy)
    nearest, _, _, _ = choose(document["runs"], head, current, ancestry(git), tool_check(git), first_parent_walk(git))
    document["run-numbers"] = run_numbers(github, nearest["candidate"] if nearest else document["oldest"], current[0])
    complete = document["run-numbers"] is not None and document["run-numbers"]["missing"] == []
    nearest, refused, _lost, gaps = choose(document["runs"], head, current, ancestry(git), tool_check(git),
                                           first_parent_walk(git),
                                           (document["oldest"] or {}).get("commit") if complete else None)
    write_candidates(out / "candidates.json", document)
    near = nearest["candidate"] if nearest else None
    summary = {"branch": branch, "gaps": gaps, "head": head,
               "history": GAP if gaps else (ANCESTOR if near else EXISTING),
               "nearest": {"attempt": near["attempt"], "commit": near["commit"], "run": near["run"]} if near else None,
               "refused": refused, "schema": SCHEMA}
    write_json(out / "gaps.json", summary)
    return summary


# --- the second read --------------------------------------------------------------------------------------------------

def in_progress_gaps(pieces):
    """[(run, attempt, commit)] of each unfinished gap piece whose attempt GitHub had in progress ("status"
    "in_progress") when Prepare listed the history: the only gap a second read may fill. A queued attempt, a cancelled
    one, one a Prepare could not describe (no status) and every other kind of gap are never re-read. Refused for such a
    piece without a positive whole run and attempt and a full commit hash."""
    found = []
    for piece in pieces:
        if piece.get("kind") != GAP_UNFINISHED or piece.get("status") != IN_PROGRESS:
            continue
        run, attempt, commit = piece.get("run"), piece.get("attempt"), piece.get("commit")
        if not (all(type(n) is int and n > 0 for n in (run, attempt)) and isinstance(commit, str)
                and COMMIT.fullmatch(commit)):
            raise Refused(f"an unfinished gap names run {run!r} attempt {attempt!r} commit {commit!r}")
        found.append((run, attempt, commit))
    return list(dict.fromkeys(found))


def reread_attempt(github, branch, run_id, attempt, commit):
    """(candidate or None, why): one attempt read again from GitHub, once. A candidate only when GitHub now reports that
    very attempt completed and not cancelled, on the same commit, as a push run of ci.yml on the branch in this
    repository (provenance), and its ci-record-<attempt> artifact holds its ledger (READABLE); choose then verifies the
    ledger as any other. Anything else leaves the gap."""
    answer = github.attempt(run_id, attempt)
    if not isinstance(answer, dict):
        return None, "GitHub did not describe the attempt"
    refused = provenance(answer, github.repo, branch)
    if refused is not None:
        return None, f"refused: {refused}"
    if (answer.get("id"), answer.get("run_attempt"), answer.get("head_sha")) != (run_id, attempt, commit):
        return None, (f"GitHub's answer names run {answer.get('id')} attempt {answer.get('run_attempt')} commit "
                      f"{answer.get('head_sha')}")
    if answer.get("status") != COMPLETED:
        return None, f"it has still not finished (GitHub's status: {answer.get('status')})"
    if answer.get("conclusion") == CANCELLED:
        return None, "it was cancelled, which is never a build"
    entries = github.artifact_entries(run_id)
    if entries is None:
        return None, "GitHub did not list the run's artifacts"
    found = attempt_candidate(github, answer, attempt, entries)
    if found["status"] != READABLE:
        return None, found["reason"]
    return found, "it has finished and its ledger is readable"


def reread(github, gaps_path, out, printed=sys.stdout):
    """The reread command: the ledger job's one second read, after the build, of each ancestor attempt Prepare's
    history (gaps.json) found in progress (in_progress_gaps), each read once (reread_attempt), with no wait and no
    loop. With no such gap it reads nothing from GitHub, writes nothing and returns None. Otherwise it writes the
    candidates file `out` with each attempt that has since finished with a readable ledger (its ledger copied to
    reread-ledgers/<run>-<attempt>.json beside it), and returns it. Passed to eng/test-ledger.py build with Prepare's
    candidates, such a ledger closes that attempt's gap when it verifies; an attempt not in it keeps its gap."""
    read_gaps(gaps_path)
    document = read_json(gaps_path, "a gaps file")
    wanted = in_progress_gaps(document["gaps"])
    if not wanted:
        return None
    branch = document.get("branch")
    if not isinstance(branch, str) or not branch:
        raise Refused(f"{gaps_path} names no branch, so no attempt can be checked against it")
    found = []
    for run_id, attempt, commit in wanted:
        candidate_, why = reread_attempt(github, branch, run_id, attempt, commit)
        print(f"{'REREAD' if candidate_ else 'STILL A GAP'} run {run_id} attempt {attempt} ({commit}): {why}", file=printed)
        if candidate_ is not None:
            copy = Path(out).resolve().parent / "reread-ledgers" / f"{run_id}-{attempt}.json"
            copy.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(candidate_["ledger"], copy)
            found.append(dict(candidate_, ledger=str(copy)))
    reread_document = {"branch": branch, "head": document.get("head"), "runs": found, "schema": SCHEMA, "source": GITHUB,
                       LISTS_UNFINISHED: True}
    write_candidates(out, reread_document)
    return reread_document


# --- the archive ------------------------------------------------------------------------------------------------------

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
    info = artifact_json(path.parent, path.name)
    if (not isinstance(info, dict) or (info.get("id"), info.get("run_attempt")) != (run, attempt)
            or not isinstance(info.get("head_sha"), str) or not COMMIT.fullmatch(info["head_sha"])):
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} is not GitHub's answer for run {run} attempt {attempt} with its commit")
    return info


def fetch_attempt(settings, run, attempt, branch, work, commit=None):
    """One archived attempt's ledger, fetched directly: its folder <repository>/runs/<run>/<attempt>/ is the only one
    listed (for each blob's Content-MD5), and only its attempt.json and test-ledger.json are downloaded, each checked
    against its Content-MD5. attempt.json must be GitHub's answer for that run and attempt (on `commit`, when given),
    with the provenance of a push run of ci.yml on the branch in this repository (provenance; a
    field missing is refused); the ledger must have the ledger's shape. (info, the ledger's path), or NotRecovered."""
    folder = f"{settings.repository}/runs/{run}/{attempt}/"
    files = {name: md5 for name, (_size, md5, _tier) in stored(settings, folder).items()}
    missing = [name for name in (ATTEMPT_INFO, LEDGER) if name not in files]
    if missing:
        raise NotRecovered(f"{folder} holds no {' and no '.join(missing)}")
    info = archived_attempt(settings, folder, files, run, attempt, work)
    if commit is not None and info["head_sha"] != commit:
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} ran on {info['head_sha']}, not {commit}", refused=True)
    why = provenance(info, settings.repository, branch)
    if why is not None:
        raise NotRecovered(f"{folder}{ATTEMPT_INFO} is refused: {why}", refused=True)
    path = Path(work) / str(run) / str(attempt) / LEDGER
    download(settings, folder + LEDGER, path)
    if content_md5(path) != files[LEDGER]:
        raise NotRecovered(f"{folder}{LEDGER} does not match its Content-MD5 {files[LEDGER]}")
    try:
        problems = shape_problems(json.loads(path.read_text(encoding="utf-8")), f"{folder}{LEDGER}")
    except (OSError, ValueError) as error:
        problems = [f"{folder}{LEDGER} cannot be read as JSON: {error}"]
    if problems:
        raise NotRecovered(" ".join(problems))
    return info, path


def index_prefix(repository, commit, branch):
    """The commit index's prefix for one commit on one branch (PENDING)."""
    return f"{repository}/commits/{commit}/{branch}/"


def indexed_attempts(settings, commit, branch):
    """The attempts the commit index holds for one commit on one branch, newest first: one listing, of
    <repository>/commits/<commit>/<branch>/ only (PENDING)."""
    found = [INDEX_ENTRY.fullmatch(name) for name in stored(settings, index_prefix(settings.repository, commit, branch))]
    return sorted(((int(m["run"]), int(m["attempt"])) for m in found if m), reverse=True)


def fetch(settings, attempts, branch, head, git, work, out=sys.stdout, commits=None):
    """The archive's candidates file for the named attempts, in order (fetch_attempt), until the first ledger that is
    recovered and whose commit is an ancestor of HEAD (with no HEAD, the first recovered). Then, only when the commit
    index is enabled (`commits` given, PENDING), the named commits nearest first, each looked up in the index by its own
    prefix and its attempts fetched directly, newest first, until the same stop. Every attempt it could not give is
    listed, "refused" or "unrecoverable", and, with the index, every commit it holds nothing for, "unindexed". An az
    failure is an ArchiveError for the caller."""
    is_ancestor = ancestry(git) if head else None
    runs, refused, unrecoverable_ = [], [], []

    def recovered(run, attempt, commit=None):
        """Whether this attempt's ledger was recovered on an ancestor of HEAD (or, with no HEAD, at all)."""
        try:
            info, path = fetch_attempt(settings, run, attempt, branch, work, commit)
        except NotRecovered as failure:
            (refused if failure.refused else unrecoverable_).append({"attempt": attempt, "reason": failure.reason,
                                                                     "run": run})
            print(f"{'REFUSED' if failure.refused else 'UNRECOVERABLE'} run {run} attempt {attempt}: {failure.reason}",
                  file=out)
            return False
        runs.append(candidate(info, READABLE, path.resolve(), attempt=attempt))
        print(f"RECOVERED run {run} attempt {attempt} ({info['head_sha']})", file=out)
        return head is None or is_ancestor(info["head_sha"], head) is True

    done = any(recovered(run, attempt) for run, attempt in attempts)
    document = {"branch": branch, "head": head, "refused": refused, "runs": runs, "schema": SCHEMA, "source": ARCHIVE,
                "unrecoverable": unrecoverable_}
    if commits is None:
        return document
    document["unindexed"] = []
    if not INDEX_BRANCH.fullmatch(branch):
        print(f"NOTE the branch {branch!r} holds \"/\", so the commit index holds nothing for it.", file=out)
        document["unindexed"] = list(commits)
        return document
    for commit in commits:
        if done:
            break
        found = indexed_attempts(settings, commit, branch)
        if not found:
            document["unindexed"].append(commit)
        done = any(recovered(run, attempt, commit) for run, attempt in found)
    return document


def unrecoverable(settings):
    return (f"UNRECOVERABLE the archive {settings.account or '(no account)'}/{settings.container or '(no container)'} "
            f"could not be read for {settings.repository or '(no repository)'}'s test ledgers, so a gap in the test "
            "history cannot be recovered; this is not an answer of no history.")


# --- the command line -------------------------------------------------------------------------------------------------

def named(args):
    """fetch's (attempts, commits, branch, head): each --attempt RUN:ATTEMPT in order, then the gaps file's attempts;
    the gaps file's commits (only used with --commit-index); the branch and HEAD as given, else the gaps file's. An
    ArchiveError when nothing is named or the branch or HEAD is missing."""
    attempts, commits, document = [], [], {}
    for text in args.attempt:
        match = re.fullmatch(r"([1-9][0-9]*):([1-9][0-9]*)", text)
        if not match:
            raise ArchiveError([f"--attempt {text!r} is not RUN:ATTEMPT."])
        attempts.append((int(match[1]), int(match[2])))
    if args.gaps:
        try:
            document = read_json(args.gaps, "a gaps file")
            more, commits = read_gaps(args.gaps)
        except Refused as error:
            raise ArchiveError([str(error)]) from error
        attempts += more
    if not attempts and not (args.commit_index and commits):
        raise ArchiveError(["Name the attempts to recover (--attempt RUN:ATTEMPT or --gaps); nothing is listed."])
    branch, head = args.branch or document.get("branch"), args.head or document.get("head")
    if not isinstance(branch, str) or not branch or not isinstance(head, str) or not COMMIT.fullmatch(head):
        raise ArchiveError([f"{args.gaps or 'The command'} names no branch and head commit, and none was given."])
    return list(dict.fromkeys(attempts)), commits, branch, head


def count_gaps(path, kind):
    """How many gaps of the kind a gaps file holds, after read_gaps' shape check (fetch's)."""
    read_gaps(path)
    return sum(1 for piece in read_json(path, "a gaps file")["gaps"] if piece["kind"] == kind)


def main(argv=None, github=None, out=sys.stdout):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("base-branch", help="print the branch whose push runs hold this run's history")
    counting = commands.add_parser("count-gaps", help="print how many gaps of a kind a gaps file holds")
    counting.add_argument("--kind", required=True, choices=GAP_KINDS)
    counting.add_argument("gaps", help="history's gaps.json")
    listing = commands.add_parser("history", help="list the candidate ledgers and work out the history")
    listing.add_argument("--repository", required=True, help="the GitHub repository, owner/name")
    listing.add_argument("--branch", help="the branch whose push runs to list (default: base_branch, from the run's "
                                          "GITHUB_EVENT_NAME, GITHUB_BASE_REF, GITHUB_EVENT_PATH and GITHUB_REF_NAME)")
    listing.add_argument("--head", required=True, help="this run's commit")
    listing.add_argument("--run", required=True, type=int)
    listing.add_argument("--attempt", required=True, type=int)
    listing.add_argument("--out", required=True, help="the folder to write candidates.json, ledgers/ and gaps.json into")
    listing.add_argument("--work", help="where the ci-record artifacts are downloaded (default: a new folder)")
    rereading = commands.add_parser("reread", help="read once more each ancestor attempt the history found in progress")
    rereading.add_argument("--gaps", required=True, help="Prepare's gaps.json (history's)")
    rereading.add_argument("--repository", required=True, help="the GitHub repository, owner/name")
    rereading.add_argument("--out", required=True, help="the candidates file to write, only when there is such an attempt")
    rereading.add_argument("--work", help="where the ci-record artifacts are downloaded (default: a new folder)")
    fetching = commands.add_parser("fetch", help="recover the attempts the gaps name from the archive")
    fetching.add_argument("--gaps", help="history's (or eng/test-ledger.py build's) gaps file: its attempts, after each "
                                         "--attempt, and, with --commit-index, its commits")
    fetching.add_argument("--attempt", action="append", default=[], help="RUN:ATTEMPT to fetch, in order")
    fetching.add_argument("--commit-index", action="store_true",
                          help="also look the gaps' commits up in the commit index (PENDING approval; CI does not pass it)")
    fetching.add_argument("--out", required=True, help="the candidates file to write")
    fetching.add_argument("--repository", default="")
    fetching.add_argument("--account", default="")
    fetching.add_argument("--container", default="")
    fetching.add_argument("--az", default="az")
    fetching.add_argument("--branch", help="the branch (default: the gaps file's)")
    fetching.add_argument("--head", help="this run's commit (default: the gaps file's)")
    fetching.add_argument("--tries", type=int, default=3)
    fetching.add_argument("--retry-delay", type=float, default=30)
    for command in (listing, fetching):
        command.add_argument("--git", default=".", help="the checkout whose history decides ancestry")
    args = parser.parse_args(argv)
    if args.command in ("base-branch", "count-gaps"):
        try:
            print(base_branch() if args.command == "base-branch" else count_gaps(args.gaps, args.kind), file=out)
        except Refused as error:
            print(f"::error::ledger-history: {error}", file=sys.stderr)
            return 2
        return 0
    if args.command == "history":
        try:
            work = args.work or tempfile.mkdtemp(prefix="ledger-history-")
            summary = history(github or GitHub(args.repository, work), args.branch or base_branch(), args.head,
                              (args.run, args.attempt), args.git, args.out)
        except Refused as error:
            print(f"::error::ledger-history: {error}", file=sys.stderr)
            return 2
        for piece in summary["gaps"]:
            print(gap_line(piece), file=out)
        print(f"ledger-history: wrote {args.out}: history {summary['history']}, {len(summary['gaps'])} gaps", file=out)
        return 0
    if args.command == "reread":
        try:
            work = args.work or tempfile.mkdtemp(prefix="ledger-reread-")
            found = reread(github or GitHub(args.repository, work), args.gaps, args.out, out)
        except Refused as error:
            print(f"::error::ledger-history: {error}", file=sys.stderr)
            return 2
        print("ledger-history: no ancestor attempt was in progress, nothing read again" if found is None else
              f"ledger-history: wrote {args.out}: {len(found['runs'])} attempts read again with a readable ledger",
              file=out)
        return 0
    settings = Archive(args.repository, args.account, args.container, az=args.az)
    try:
        if settings.problems():
            raise ArchiveError([*settings.problems(), unrecoverable(settings)])
        attempts, commits, branch, head = named(args)
        work = Path(args.out).resolve().parent / "archive"
        try:
            found = retrying(lambda: fetch(settings, attempts, branch, head, args.git, work, out,
                                           commits if args.commit_index else None), args.tries, args.retry_delay, out)
        except ArchiveError as error:
            error.problems.append(unrecoverable(settings))
            raise
    except ArchiveError as error:
        for line in error.problems:
            print(f"PROBLEM {line}", file=out)
        return error.code
    write_candidates(args.out, found)
    print(f"{args.out}: {len(found['runs'])} ledgers recovered from the archive.", file=out)
    return 0


if __name__ == "__main__":
    sys.exit(main())
