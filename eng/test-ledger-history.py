#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests for eng/ledger-history.py, what Prepare runs, against a real git history with GitHub and Azure replaced by
stand-ins: an in-process GitHub, and fake `gh` and `az` executables first on PATH that keep their answers in files, so
nothing reaches GitHub or Azure. Like the script, this file needs only the standard library, git and the script itself,
so it runs on a checkout of working that holds nothing else of the ledger.

The story: P on working (before eng/test-ledger.py existed), then A (where it lands), B, C and D, each the child of the
one before, E a child of D, and X on a branch that left at A. Each build's ledger is a small ledger naming its own run,
attempt and commit.

Usage: python3 -IB eng/test-ledger-history.py
"""
import base64
import contextlib
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import unittest.mock

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "ledger-history.py"
_spec = importlib.util.spec_from_file_location("ledger_history", SCRIPT)
history = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(history)

# GitHub's answers for a cancelled attempt: queued-* never started (its jobs listing holds no job with a step or a
# runner), started-* ran jobs before it was cancelled. Each is a run as the runs API gives it and that attempt's jobs
# listing; the commit is filled in by the test.
CANCELLED_FIXTURES = HERE / "fixtures" / "ledger-history" / "cancelled"
RUNS = {"P": 50, "A": 100, "B": 200, "C": 300, "D": 400, "E": 500, "X": 999}
DATES = {"P": "2026-12-20T09:00:00Z", "A": "2026-12-21T09:00:00Z", "B": "2026-12-22T09:00:00Z", "C": "2026-12-23T09:00:00Z",
         "D": "2026-12-25T09:00:00Z", "E": "2026-12-26T15:00:00Z", "X": "2026-12-26T09:00:00Z"}
REPO = "denice-aios/denice"

# The fake az. storage blob list prints the blobs under --prefix as az does (name, contentLength, Content-MD5, tier), at
# most --num-results of them; storage blob upload stores the blob and its bytes and refuses one that exists unless
# --overwrite true; storage blob download writes a blob's bytes to --file.
# FAKE_AZ_DENY fails every call, as a missing role would; FAKE_AZ_FAIL fails that many calls first, as a passing outage
# would; FAKE_AZ_CORRUPT names a blob stored one byte longer than its file, as a damaged upload would; FAKE_AZ_REFUSE
# fails every upload whose name holds it, as a write cut off part way would.
FAKE_AZ = """\
import base64, json, os, sys
arguments = sys.argv[1:]
with open(os.environ["FAKE_AZ_LOG"], "a", encoding="utf-8") as log:
    log.write(json.dumps(arguments) + "\\n")
option = lambda name: arguments[arguments.index(name) + 1] if name in arguments else None
path = os.environ["FAKE_AZ_STATE"]
state = json.load(open(path, encoding="utf-8")) if os.path.exists(path) else {"blobs": {}, "failed": 0}
def save():
    json.dump(state, open(path, "w", encoding="utf-8"))
if os.environ.get("FAKE_AZ_DENY"):
    sys.exit("ERROR: This request is not authorized to perform this operation using this permission.")
if state["failed"] < int(os.environ.get("FAKE_AZ_FAIL") or 0):
    state["failed"] += 1
    save()
    sys.exit("ERROR: The operation timed out.")
blobs = state["blobs"]
if arguments[:3] == ["storage", "blob", "list"]:
    found = [{"name": name, "properties": {"contentLength": blob["size"], "blobTier": blob["tier"],
                                           "contentSettings": {"contentMd5": blob["md5"]}}}
             for name, blob in sorted(blobs.items()) if name.startswith(option("--prefix"))]
    limit = option("--num-results")
    print(json.dumps(found if limit == "*" else found[:int(limit)]))
elif arguments[:3] == ["storage", "blob", "upload"]:
    name = option("--name")
    if os.environ.get("FAKE_AZ_REFUSE") and os.environ["FAKE_AZ_REFUSE"] in name:
        sys.exit("ERROR: The connection was closed.")
    if name in blobs and option("--overwrite") != "true":
        sys.exit("ERROR: The specified blob already exists. ErrorCode:BlobAlreadyExists")
    size = os.path.getsize(option("--file")) + (1 if name == os.environ.get("FAKE_AZ_CORRUPT") else 0)
    blobs[name] = {"size": size, "md5": option("--content-md5"), "tier": option("--tier") or "Hot"}
    state.setdefault("contents", {})[name] = base64.b64encode(open(option("--file"), "rb").read()).decode()
    save()
elif arguments[:3] == ["storage", "blob", "download"]:
    name = option("--name")
    if name not in state.get("contents", {}):
        sys.exit("ERROR: The specified blob does not exist. ErrorCode:BlobNotFound")
    open(option("--file"), "wb").write(base64.b64decode(state["contents"][name]))
else:
    sys.exit("fake az: unsupported command: " + " ".join(arguments))
"""

# The fake gh. `gh api --paginate --slurp <path>` prints the pages FAKE_GH_DATA holds for the path (its query left
# out), or fails as an unknown path does; `gh run download <run> -n <name> -D <folder>` copies the folder FAKE_GH_DATA
# holds for "<run>/<name>", or fails as an expired artifact does.
FAKE_GH = """\
import json, os, shutil, sys
arguments = sys.argv[1:]
with open(os.environ["FAKE_GH_LOG"], "a", encoding="utf-8") as log:
    log.write(json.dumps(arguments) + "\\n")
data = json.load(open(os.environ["FAKE_GH_DATA"], encoding="utf-8"))
if arguments[:1] == ["api"]:
    pages = data["api"].get(arguments[-1].split("?")[0])
    if pages is None:
        sys.exit("gh: Not Found (HTTP 404)")
    print(json.dumps(pages))
elif arguments[:2] == ["run", "download"]:
    source = data["artifacts"].get(arguments[2] + "/" + arguments[arguments.index("-n") + 1])
    if source is None:
        sys.exit("no valid artifacts found to download")
    shutil.copytree(source, arguments[arguments.index("-D") + 1])
else:
    sys.exit("fake gh: unsupported command: " + " ".join(arguments))
"""


def fake_tools(folder):
    """A folder holding the fake gh and az, for the front of PATH."""
    tools = Path(folder) / "bin"
    tools.mkdir(parents=True, exist_ok=True)
    for name, text in (("az", FAKE_AZ), ("gh", FAKE_GH)):
        (tools / name).write_text(f"#!{sys.executable} -IB\n{text}", encoding="utf-8")
        (tools / name).chmod(0o755)
    return tools


def github_run(run_id, sha, attempts=1, event="push", branch="working", path=history.CI_WORKFLOW, repository=REPO,
               number=None, status="completed", conclusion="success"):
    """A run as GitHub's API describes it; status and conclusion are its latest attempt's."""
    return {"id": run_id, "head_sha": sha * 40 if len(sha) == 1 else sha, "run_attempt": attempts, "event": event,
            "head_branch": branch, "path": path, "repository": {"full_name": repository},
            "created_at": f"2026-12-2{run_id % 10}T00:00:00Z", "run_number": number, "status": status,
            "conclusion": conclusion}


class Story:
    """A git repository holding the story's commits, each made at a fixed time so its hash never changes."""

    def __init__(self):
        self.root = Path(tempfile.mkdtemp())
        self.git_dir = self.root / "repo"
        self.git_dir.mkdir()
        self.git("init", "-q", "-b", "working")
        self.commits = {}
        # P is the history before the ledger existed; A is where eng/test-ledger.py lands.
        self.commit("P", {"tests/Denice.Tests/Denice.Tests.csproj": "<Project />\n",
                          "tests/Denice.Runtime.Tests/Denice.Runtime.Tests.csproj": "<Project />\n"})
        self.commit("A", {history.TOOL: "# the test ledger\n"})
        for name in "BCD":
            self.commit(name, {f"{name}.txt": name})
        self.git("checkout", "-q", "-b", "side", self.commits["A"])
        self.commit("X", {"X.txt": "X"})
        self.git("checkout", "-q", "working")
        self.commit("E", {"E.txt": "E"})
        self.work = self.root / "work"
        self.work.mkdir()

    def git(self, *arguments):
        env = dict(os.environ, GIT_AUTHOR_NAME="Ledger Test", GIT_AUTHOR_EMAIL="ledger@example.invalid",
                   GIT_COMMITTER_NAME="Ledger Test", GIT_COMMITTER_EMAIL="ledger@example.invalid",
                   GIT_AUTHOR_DATE="2026-12-20T00:00:00Z", GIT_COMMITTER_DATE="2026-12-20T00:00:00Z", GIT_CONFIG_GLOBAL="/dev/null")
        return subprocess.run(["git", "-C", str(self.git_dir), *arguments], capture_output=True, text=True, check=True,
                              env=env).stdout.strip()

    def commit(self, name, files):
        for path, text in files.items():
            (self.git_dir / path).parent.mkdir(parents=True, exist_ok=True)
            (self.git_dir / path).write_text(text)
        self.git("add", "-A")
        self.git("commit", "-q", "-m", name)
        self.commits[name] = self.git("rev-parse", "HEAD")

    def candidate(self, name, attempt=1, status=history.READABLE, path=None, reason=None):
        return {"attempt": attempt, "commit": self.commits[name], "created": DATES[name],
                "ledger": str(path or self.work / f"ledger-{name}-{attempt}.json") if status == history.READABLE else None,
                "reason": reason, "run": RUNS[name], "status": status}

    def unfinished(self, name, why=history.RUNNING, github_status="in_progress", conclusion=None, attempt=1):
        """Build `name`'s attempt as list_candidates gives one that gave its commit no build: lost, with `why`
        (history.UNFINISHED: running, cancelled, unrecorded) and GitHub's status and conclusion. Its run number is its
        place in the story."""
        reason = {history.RUNNING: f"GitHub's status for it is {github_status}, not completed",
                  history.CANCELLED: f"cancelled (no-record: GitHub lists no ci-record-{attempt} artifact)",
                  history.UNRECORDED: f"GitHub lists no ci-record-{attempt} artifact"}[why]
        return dict(self.candidate(name, attempt, history.LOST, reason=reason), number=list(RUNS).index(name) + 1,
                    unfinished=why, **{"github-status": github_status, "github-conclusion": conclusion})

    def ledger(self, name, run=None, attempt=1, recorded=history.ANCESTOR):
        """A small ledger of build `name`, naming its run, attempt and commit, with its "history" (`recorded`; GAP for
        one that records an unresolved gap); its path."""
        path = self.work / f"ledger-{name}-{attempt}.json"
        history.write_json(path, {"commit": self.commits[name], "history": recorded, "run": {"attempt": attempt,
                                  "id": run or RUNS[name]}, "schema": 1, "tests": []})
        return path

    def choose(self, head, candidates, complete_from=None, current=(1, 1)):
        return history.choose(candidates, self.commits[head], current, history.ancestry(self.git_dir),
                              history.tool_check(self.git_dir), history.first_parent_walk(self.git_dir), complete_from)

    def __enter__(self):
        return self

    def __exit__(self, *failure):
        shutil.rmtree(self.root)


class FakeGitHub:
    """GitHub's answers for the branch's runs: {run id: {"run": run, "artifacts": [...], "folders": {name: folder}}},
    and for one attempt of a run ({(run id, attempt): run as that attempt}). Every call is kept in `calls`."""

    def __init__(self, runs, since=None, attempts=None, jobs=None):
        self.data, self.downloads, self.repo, self.since, self.asked_since = runs, [], REPO, since, []
        self.attempts, self.jobs, self.calls = attempts or {}, jobs or {}, []

    def attempt_job_pages(self, run_id, attempt):
        self.calls.append(("jobs", run_id, attempt))
        return self.jobs.get((run_id, attempt))

    def runs(self, branch):
        self.calls.append(("runs", branch))
        return [entry["run"] for entry in self.data.values()]

    def runs_since(self, created):
        self.calls.append(("runs_since", created))
        self.asked_since.append(created)
        return self.since

    def attempt(self, run_id, attempt):
        self.calls.append(("attempt", run_id, attempt))
        return self.attempts.get((run_id, attempt))

    def artifact_entries(self, run_id):
        self.calls.append(("artifacts", run_id))
        return self.data[run_id]["artifacts"]

    def download(self, run_id, name):
        self.calls.append(("download", run_id, name))
        self.downloads.append((run_id, name))
        return self.data[run_id]["folders"].get(name)


def record_artifact(folder, run, attempt, ledger=None, record_run=None):
    """A ci-record-<attempt> artifact as the record job uploads it: ci-record.json and the ledger (a path to copy, True
    for an empty file, None for a record that lists none)."""
    folder = Path(folder)
    (folder / "results").mkdir(parents=True, exist_ok=True)
    (folder / "ci-record.json").write_text(json.dumps({"schema": 1, "run": {"id": record_run or run, "attempt": attempt},
                                                       "ledger": "test-ledger.json" if ledger is not None else None}))
    if ledger is True:
        (folder / "results" / "test-ledger.json").write_text("{}")
    elif ledger is not None:
        shutil.copyfile(ledger, folder / "results" / "test-ledger.json")
    return folder


class Candidates(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())

    def tearDown(self):
        shutil.rmtree(self.root)

    def artifact(self, run, attempt, ledger_file=True, record_run=None):
        return record_artifact(self.root / f"{run}-{attempt}", run, attempt, True if ledger_file else None, record_run)

    def test_push_runs_of_ci_on_the_branch_newest_first_until_the_nearest_ancestors_ledger(self):
        run = github_run
        github = FakeGitHub({
            60: {"run": run(60, "6", attempts=2), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(60, 1)}},
            58: {"run": run(58, "7", path=".github/workflows/other.yml"), "artifacts": [], "folders": {}},
            57: {"run": run(57, "7", repository="fork/r"), "artifacts": [], "folders": {}},
            56: {"run": dict(run(56, "7"), path=None), "artifacts": [], "folders": {}},
            55: {"run": run(55, "5", event="pull_request"), "artifacts": [], "folders": {}},
            54: {"run": run(54, "4", branch="fast"), "artifacts": [], "folders": {}},
            50: {"run": run(50, "e"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(50, 1)}},
            40: {"run": run(40, "d"), "artifacts": [{"name": "ci-record-1", "expired": True}], "folders": {}},
            35: {"run": run(35, "c"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(35, 1, ledger_file=False)}},
            33: {"run": run(33, "f"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(33, 1, record_run=34)}},
            32: {"run": run(32, "9"), "artifacts": [{"name": "ci-record-1", "expired": False}], "folders": {}},
            31: {"run": run(31, "8"), "artifacts": [], "folders": {}},
            30: {"run": run(30, "b"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(30, 1)}},
            20: {"run": run(20, "a"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(20, 1)}},
        })
        # e (run 50) was force-pushed away: not an ancestor. b (run 30) is.
        ancestors = {"b" * 40, "a" * 40, "c" * 40, "d" * 40, "f" * 40, "9" * 40, "8" * 40}
        document = history.list_candidates(github, "working", "h" * 40, (60, 2),
                                           lambda ancestor, head: ancestor in ancestors)
        self.assertEqual([(c["run"], c["attempt"], c["status"]) for c in document["runs"]], [
            (60, 1, history.READABLE), (50, 1, history.READABLE), (40, 1, history.LOST), (35, 1, history.NO_LEDGER),
            (33, 1, history.LOST), (32, 1, history.LOST), (31, 1, history.NO_RECORD), (30, 1, history.READABLE)])
        self.assertNotIn(20, [run_id for run_id, _ in github.downloads], "it stops at the nearest ancestor's ledger")
        self.assertEqual(document["oldest"], {"commit": "a" * 40, "created": "2026-12-20T00:00:00Z", "number": None,
                                              "run": 20},
                         "the oldest push run of ci.yml on the branch GitHub lists, read or not")
        by_run = {c["run"]: c for c in document["runs"]}
        self.assertEqual(by_run[60]["commit"], "6" * 40, "the commit is GitHub's head_sha")
        self.assertEqual(by_run[40]["reason"], "ci-record-1 has expired")
        self.assertEqual(by_run[33]["reason"], "ci-record-1 holds no ci-record.json for run 33 attempt 1")
        self.assertEqual(by_run[32]["reason"], "ci-record-1 could not be downloaded")

    def test_a_run_github_has_not_finished_gives_its_latest_attempt_as_running(self):
        """Run 70's second attempt is running and run 65 is queued: each latest attempt is a running candidate with
        GitHub's status, never read for a record; run 70's first attempt finished and is read as any other. This run
        (80) is listed too, as it is while it runs, and its own attempt is no candidate."""
        run = github_run
        github = FakeGitHub({
            80: {"run": run(80, "8", status="in_progress", conclusion=None)},
            70: {"run": run(70, "7", attempts=2, number=7, status="in_progress", conclusion=None), "artifacts": [],
                 "folders": {}},
            65: {"run": run(65, "6", number=6, status="queued", conclusion=None)},
            60: {"run": run(60, "5", number=5, conclusion="cancelled"), "artifacts": [], "folders": {}},
            50: {"run": run(50, "b", number=4), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(50, 1)}},
        })
        document = history.list_candidates(github, "working", "h" * 40, (80, 1), lambda ancestor, head: True)
        self.assertEqual([(c["run"], c["attempt"], c["status"], c["unfinished"], c["github-status"],
                           c["github-conclusion"]) for c in document["runs"]], [
            (70, 2, history.LOST, history.RUNNING, "in_progress", None), (70, 1, history.NO_RECORD, None, None, None),
            (65, 1, history.LOST, history.RUNNING, "queued", None),
            (60, 1, history.LOST, history.CANCELLED, "completed", "cancelled"),
            (50, 1, history.READABLE, None, "completed", "success")])
        running, cancelled = document["runs"][0], document["runs"][3]
        self.assertEqual((running["number"], running["ledger"], running["reason"]),
                         (7, None, "GitHub's status for it is in_progress, not completed"))
        self.assertEqual(cancelled["reason"], "cancelled (no-record: GitHub lists no ci-record-1 artifact)")
        self.assertEqual(github.downloads, [(50, "ci-record-1")], "nothing is downloaded for an unfinished attempt")
        self.assertIs(document[history.LISTS_UNFINISHED], True)

    def test_the_walk_goes_on_past_a_ledger_that_records_a_gap(self):
        """Run 60's ledger records an unresolved gap: no baseline, so the walk goes on to run 50's complete ledger."""
        gap_ledger = self.root / "gap-ledger.json"
        gap_ledger.write_text(json.dumps({"history": history.GAP}))
        github = FakeGitHub({
            60: {"run": github_run(60, "6"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": record_artifact(self.root / "60-1", 60, 1, gap_ledger)}},
            50: {"run": github_run(50, "5"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(50, 1)}},
            40: {"run": github_run(40, "4"), "artifacts": [{"name": "ci-record-1", "expired": False}],
                 "folders": {"ci-record-1": self.artifact(40, 1)}},
        })
        document = history.list_candidates(github, "working", "h" * 40, (90, 1), lambda ancestor, head: True)
        self.assertEqual([(c["run"], c["status"]) for c in document["runs"]], [(60, history.READABLE),
                                                                               (50, history.READABLE)])

    def test_a_run_whose_artifacts_github_does_not_list_is_lost_in_every_attempt(self):
        github = FakeGitHub({60: {"run": github_run(60, "6", attempts=2), "artifacts": None, "folders": {}}})
        document = history.list_candidates(github, "working", "h" * 40, (90, 1), lambda ancestor, head: True)
        self.assertEqual([(c["run"], c["attempt"], c["status"], c["reason"]) for c in document["runs"]],
                         [(60, 2, history.LOST, "GitHub did not list the run's artifacts"),
                          (60, 1, history.LOST, "GitHub did not list the run's artifacts")])

    def test_provenance_needs_every_field_and_refuses_another_branch_workflow_event_or_repository(self):
        good = {"event": "push", "head_branch": "working", "path": history.CI_WORKFLOW, "repository": REPO}
        self.assertIsNone(history.provenance(good, REPO, "working"))
        self.assertIsNone(history.provenance(dict(good, repository={"full_name": REPO}), REPO, "working"))
        for change, why in (({"event": "pull_request"}, "its event is 'pull_request', not 'push'"),
                            ({"head_branch": "side"}, "its head_branch is 'side', not 'working'"),
                            ({"path": ".github/workflows/x.yml"}, "its path is '.github/workflows/x.yml', not "
                                                                  "'.github/workflows/ci.yml'"),
                            ({"repository": "fork/r"}, f"its repository is 'fork/r', not '{REPO}'"),
                            ({"repository": None}, "it does not say its repository"),
                            ({"head_branch": ""}, "it does not say its head_branch")):
            self.assertEqual(history.provenance(dict(good, **change), REPO, "working"), why, change)
        self.assertEqual(history.provenance({"event": "push"}, REPO, "working"),
                         "it does not say its head_branch, path, repository")

    def test_provenance_can_accept_several_events_and_any_branch(self):
        """#328: the release accepts evidence from a run of ci.yml for any event CI runs on, on whatever branch GitHub
        names (a pull request's own branch, a merge queue branch); the repository and workflow still must match, and the
        branch must still be named."""
        events = ("push", "pull_request", "merge_group")
        good = {"event": "pull_request", "head_branch": "promote/fast-a004310", "path": history.CI_WORKFLOW,
                "repository": {"full_name": REPO}}
        self.assertIsNone(history.provenance(good, REPO, None, event=events))
        for change, why in (({"event": "schedule"}, "its event is 'schedule', not one of push, pull_request, merge_group"),
                            ({"path": ".github/workflows/x.yml"}, "its path is '.github/workflows/x.yml', not "
                                                                  "'.github/workflows/ci.yml'"),
                            ({"repository": {"full_name": "fork/r"}}, f"its repository is 'fork/r', not '{REPO}'"),
                            ({"head_branch": ""}, "it does not say its head_branch")):
            self.assertEqual(history.provenance(dict(good, **change), REPO, None, event=events), why, change)
        self.assertEqual(history.provenance(good, None, None, event=events), f"its repository is '{REPO}', not None",
                         "only the branch may be left open")

    def test_the_branch_is_the_pull_requests_base_or_the_merge_queues_target(self):
        event = self.root / "event.json"
        event.write_text(json.dumps({"merge_group": {"base_ref": "refs/heads/dev",
                                                     "head_ref": "refs/heads/gh-readonly-queue/dev/pr-5-abc"}}))
        for environ, wanted in (
                ({"GITHUB_EVENT_NAME": "pull_request", "GITHUB_BASE_REF": "working", "GITHUB_REF_NAME": "5/merge"}, "working"),
                ({"GITHUB_EVENT_NAME": "merge_group", "GITHUB_EVENT_PATH": str(event),
                  "GITHUB_REF_NAME": "gh-readonly-queue/dev/pr-5-abc"}, "dev"),
                ({"GITHUB_EVENT_NAME": "push", "GITHUB_REF_NAME": "fast"}, "fast")):
            self.assertEqual(history.base_branch(environ), wanted, environ)
        with self.assertRaises(history.Refused):
            history.base_branch({"GITHUB_EVENT_NAME": "pull_request"})

    def test_a_base_branch_that_is_not_a_plain_name_is_refused(self):
        for branch in ("../main", "-x", "a..b", "feature branch", "dev;rm", ""):
            with self.subTest(branch=branch), self.assertRaises(history.Refused):
                history.base_branch({"GITHUB_EVENT_NAME": "push", "GITHUB_REF_NAME": branch})
        self.assertEqual(history.base_branch({"GITHUB_EVENT_NAME": "push", "GITHUB_REF_NAME": "release/0.2_x-1"}),
                         "release/0.2_x-1")

    def test_the_base_branch_command_prints_it_or_fails_clearly(self):
        event = self.root / "event.json"
        event.write_text(json.dumps({"merge_group": {"base_ref": "refs/heads/dev"}}))
        for environ, code, printed in (
                ({"GITHUB_EVENT_NAME": "pull_request", "GITHUB_BASE_REF": "working"}, 0, "working\n"),
                ({"GITHUB_EVENT_NAME": "merge_group", "GITHUB_EVENT_PATH": str(event)}, 0, "dev\n"),
                ({"GITHUB_EVENT_NAME": "push", "GITHUB_REF_NAME": "fast"}, 0, "fast\n"),
                ({"GITHUB_EVENT_NAME": "pull_request"}, 2, ""),
                ({"GITHUB_EVENT_NAME": "push", "GITHUB_REF_NAME": "--upload-pack=x"}, 2, "")):
            environment = {key: value for key, value in os.environ.items() if not key.startswith("GITHUB_")}
            result = subprocess.run([sys.executable, "-IB", str(SCRIPT), "base-branch"], capture_output=True, text=True,
                                    env={**environment, **environ})
            self.assertEqual((result.returncode, result.stdout), (code, printed), (environ, result.stderr))
            if code:
                self.assertIn("::error::ledger-history:", result.stderr)

    def test_count_gaps_counts_one_kind_after_the_shape_check(self):
        path = self.root / "gaps.json"
        run = lambda *arguments: subprocess.run([sys.executable, "-IB", str(SCRIPT), "count-gaps", *arguments],
                                                capture_output=True, text=True)
        path.write_text(json.dumps({"schema": 1, "gaps": [
            {"kind": "attempt", "run": 300, "attempt": 1, "commit": "c" * 40, "text": "x"},
            {"kind": "attempt", "run": 200, "attempt": 1, "commit": "b" * 40, "text": "x"},
            {"kind": "commits", "commits": ["d" * 40], "text": "x"}, {"kind": "history", "text": "x"},
            {"kind": "unfinished", "run": 400, "number": 4, "attempt": 1, "commit": "e" * 40, "status": "queued",
             "conclusion": None, "text": "x"}]}))
        for kind, count in (("attempt", "2"), ("commits", "1"), ("history", "1"), ("unfinished", "1")):
            result = run("--kind", kind, str(path))
            self.assertEqual((result.returncode, result.stdout), (0, count + "\n"), result.stderr)
        self.assertEqual(history.read_gaps(path), ([(300, 1), (200, 1)], ["d" * 40]),
                         "an unfinished piece names nothing to recover")
        path.write_text(json.dumps({"schema": 1, "gaps": []}))
        self.assertEqual(run("--kind", "attempt", str(path)).stdout, "0\n")
        path.write_text(json.dumps({"schema": 1, "gaps": [{"kind": "attempt", "run": "300", "attempt": 1}]}))
        result = run("--kind", "attempt", str(path))
        self.assertEqual((result.returncode, result.stdout), (2, ""))
        self.assertIn("is not a gaps file", result.stderr)

    def test_a_pull_request_lists_its_base_branchs_push_runs(self):
        asked = []

        class Recording(FakeGitHub):
            def runs(self, branch):
                asked.append(branch)
                return []
        with Story() as story, unittest.mock.patch.dict(os.environ, {
                "GITHUB_EVENT_NAME": "pull_request", "GITHUB_BASE_REF": "working", "GITHUB_REF_NAME": "5/merge"}):
            out = self.root / "history"
            code = history.main(["history", "--repository", REPO, "--head", story.commits["A"], "--run", "1",
                                 "--attempt", "1", "--out", str(out), "--git", str(story.git_dir)],
                                github=Recording({}), out=io.StringIO())
        self.assertEqual((code, asked), (0, ["working"]))
        self.assertEqual(json.loads((out / "candidates.json").read_text())["branch"], "working")

    def test_github_that_does_not_answer_gives_no_files(self):
        class Silent(FakeGitHub):
            def runs(self, branch):
                return None
        out = self.root / "history"
        error = io.StringIO()
        with contextlib.redirect_stderr(error):
            code = history.main(["history", "--repository", REPO, "--branch", "working", "--head", "a" * 40, "--run", "1",
                                 "--attempt", "1", "--out", str(out)], github=Silent({}), out=io.StringIO())
        self.assertEqual(code, 2)
        self.assertFalse(out.exists())
        self.assertIn("GitHub did not list the push runs of working", error.getvalue())


class Statuses(unittest.TestCase):
    """A candidate's status is one of history.STATUSES; a misspelt one is refused, never read as a ledger not read."""

    def test_an_unknown_status_is_refused_where_candidates_are_read_and_chosen(self):
        with Story() as story:
            misspelt = dict(story.candidate("B"), status="readable")
            listing = story.work / "candidates.json"
            history.write_json(listing, {"runs": [story.candidate("A"), misspelt], "schema": 1})
            with self.assertRaisesRegex(history.Refused, "run 200 attempt 1 has the status 'readable', not one of "
                                                         "ledger, no-ledger, no-record, lost"):
                history.read_candidates([listing])
            with self.assertRaisesRegex(history.Refused, "has the status 'readable'"):
                story.choose("D", [misspelt])
            history.write_json(listing, {"runs": [story.candidate("A")], "schema": 1})
            self.assertEqual(len(history.read_candidates([listing])[0]), 1)


class Choose(unittest.TestCase):
    """The nearest ancestor and the gaps, from git alone: no catalog is needed."""

    def test_a_shallow_clone_that_cannot_place_a_candidate_is_a_gap(self):
        candidates = [{"attempt": 1, "commit": "a" * 40, "ledger": None, "run": 1, "status": history.LOST},
                      {"attempt": 1, "commit": "b" * 40, "ledger": None, "run": 2, "status": history.NO_LEDGER}]
        nearest, refused, _, gaps = history.choose(candidates, "c" * 40, (3, 1), lambda ancestor, descendant: None,
                                                   lambda commit: True, lambda head: ([], "root"))
        self.assertEqual((nearest, refused), (None, []))
        self.assertEqual([piece["kind"] for piece in gaps], [history.GAP_HISTORY] * 2)
        self.assertIn("the shallow clone cannot tell whether", gaps[0]["text"])

    def test_a_commit_missing_from_a_shallow_clone_is_a_gap_never_no_tool(self):
        with Story() as story:
            clone = story.root / "shallow"
            story.git("clone", "-q", "--depth", "1", "--branch", "working", f"file://{story.git_dir}", str(clone))
            has_tool = history.tool_check(clone)
            self.assertIsNone(has_tool(story.commits["C"]), "not in the clone: unknown, never False")
            self.assertTrue(has_tool(story.commits["E"]))
            nearest, _, _, gaps = history.choose([story.candidate("D", status=history.LOST, reason="expired")],
                                                 story.commits["E"], (9, 1), history.ancestry(clone), has_tool,
                                                 history.first_parent_walk(clone))
        self.assertIsNone(nearest)
        self.assertEqual([piece["kind"] for piece in gaps], [history.GAP_HISTORY, history.GAP_HISTORY])
        self.assertIn("the shallow clone cannot tell whether", gaps[0]["text"])
        self.assertIn("the shallow clone ends at", gaps[1]["text"])
        nearest, _, _, gaps = history.choose([{"attempt": 1, "commit": "c" * 40, "ledger": None, "run": 1,
                                               "status": history.LOST}], "d" * 40, (2, 1),
                                             lambda ancestor, descendant: True, lambda commit: None,
                                             lambda head: (["c" * 40], "root"))
        self.assertEqual(gaps[0], history.gap(history.GAP_HISTORY, f"the clone does not hold {'c' * 40} (run 1 attempt "
                                              "1), so it cannot tell whether that run wrote a ledger: fetch the history"))

    def test_the_walk_follows_first_parents_and_is_bounded(self):
        with Story() as story:
            commits = [story.commits[name] for name in "CBAP"]
            self.assertEqual(history.first_parent_walk(story.git_dir)(story.commits["D"]), (commits, "root"))
            self.assertEqual(history.first_parent_walk(story.git_dir, cap=2)(story.commits["D"]), (commits[:2], "cap"))
        pieces = history.unlisted_commits("d" * 40, set(), lambda commit: True, lambda head: (["c" * 40, "b" * 40], "cap"),
                                          None, lambda ancestor, descendant: False)
        self.assertEqual([(piece["kind"], piece.get("commits")) for piece in pieces],
                         [(history.GAP_COMMITS, ["c" * 40, "b" * 40]), (history.GAP_HISTORY, None)])
        self.assertIn(f"the {history.WALK_CAP} nearest first-parent ancestors", pieces[1]["text"])

    def test_a_newer_run_on_an_older_commit_does_not_displace_the_nearer_ancestor(self):
        with Story() as story:
            story.ledger("C")
            again = story.ledger("B", run=600)
            nearest, _, _, gaps = story.choose("D", [dict(story.candidate("B", path=again), run=600), story.candidate("C")])
        self.assertEqual((nearest["candidate"]["run"], gaps), (300, []))

    def test_the_first_runs_after_the_tool_lands_are_existing_working_history(self):
        with Story() as story:
            nearest, _, _, gaps = story.choose("A", [story.candidate("P", status=history.LOST, reason="expired")])
        self.assertEqual((nearest, gaps), (None, []))

    def test_a_gaps_file_is_read_by_its_shape_alone(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "gaps.json"
            for gaps in ([{"kind": "attempt", "run": "1", "attempt": 1}], [{"kind": "commits", "commits": ["abc"]}],
                         [{"kind": "shell", "text": "x"}], [{"kind": "attempt", "run": 0, "attempt": 1}]):
                path.write_text(json.dumps({"schema": 1, "head": "a" * 40, "gaps": gaps}))
                with self.assertRaises(history.Refused, msg=gaps):
                    history.read_gaps(path)
            path.write_text(json.dumps({"schema": 1, "gaps": [{"kind": "commits", "commits": ["c" * 40] * 3}]}))
            with self.assertRaises(history.Refused):
                history.read_gaps(path, limit=2)


class DeletedRuns(unittest.TestCase):
    """A completed run can be deleted on its own: B still listed says nothing about C. A workflow's run numbers count
    every run, so a number missing between the nearest ancestor's run and this run is a deleted run."""
    START = {"number": 10, "created": "2026-12-22T09:00:00Z"}

    def test_every_number_listed_is_no_hole_and_a_missing_one_is(self):
        runs = [github_run(1000 + n, "a", number=n) for n in range(10, 14)] + [github_run(2000, "b", number=14)]
        github = FakeGitHub({}, since=runs)
        self.assertEqual(history.run_numbers(github, self.START, 2000), {"from": 10, "missing": [], "to": 14})
        self.assertEqual(github.asked_since, ["2026-12-22T09:00:00Z"], "listed by creation time since the start alone")
        github = FakeGitHub({}, since=[run for run in runs if run["run_number"] != 12])
        self.assertEqual(history.run_numbers(github, self.START, 2000)["missing"], [12])

    def test_a_rerun_or_a_run_that_failed_to_start_keeps_its_number(self):
        """A re-run is a later attempt of the same run, one listed entry with one number; a run that failed to start
        is listed with its number and conclusion. Neither leaves a hole."""
        runs = [github_run(1010, "a", number=10), dict(github_run(1011, "b", attempts=3, number=11)),
                dict(github_run(1012, "c", number=12), conclusion="startup_failure"), github_run(2000, "d", number=13)]
        self.assertEqual(history.run_numbers(FakeGitHub({}, since=runs), self.START, 2000)["missing"], [])

    def test_what_cannot_be_told_is_never_complete(self):
        runs = [github_run(1010, "a", number=10)]
        self.assertIsNone(history.run_numbers(FakeGitHub({}, since=runs), self.START, 2000), "this run not listed")
        self.assertIsNone(history.run_numbers(FakeGitHub({}, since=None), self.START, 2000), "GitHub did not answer")
        self.assertIsNone(history.run_numbers(FakeGitHub({}, since=runs), {"created": "x"}, 1010), "no start number")
        self.assertIsNone(history.run_numbers(FakeGitHub({}, since=runs), None, 1010), "no start")


class MissingRunHistory(unittest.TestCase):
    """Ancestor B has a ledger, C none, and D builds: whether C's absence is a gap (a test C added would get D's date if
    C had a build whose ledger was lost)."""

    def test_a_run_github_still_lists_whose_artifact_is_gone_is_a_gap_of_its_attempt(self):
        with Story() as story:
            story.ledger("B")
            lost = story.candidate("C", status=history.LOST, reason="ci-record-1 has expired")
            nearest, _, _, gaps = story.choose("D", [lost, story.candidate("B")], complete_from=story.commits["A"])
        self.assertEqual(nearest["candidate"]["run"], 200)
        self.assertEqual([(piece["kind"], piece.get("run")) for piece in gaps], [(history.GAP_ATTEMPT, 300)])

    def test_no_run_listed_at_or_after_the_oldest_listed_run_means_no_build_ran(self):
        """GitHub lists push runs back to A's: its listing is complete from there, so no run at C means no build ran at
        C, and D is rightly the first build to hold what C added."""
        with Story() as story:
            story.ledger("B")
            nearest, _, _, gaps = story.choose("D", [story.candidate("B")], complete_from=story.commits["A"])
        self.assertEqual((nearest["candidate"]["run"], gaps), (200, []))

    def test_no_run_listed_older_than_the_oldest_listed_run_is_unknown(self):
        """B's ledger came from the archive; GitHub lists only D's run (no ledger in it), so C is older than everything
        GitHub still lists: a build may have run there."""
        with Story() as story:
            story.ledger("B")
            listed_d = story.candidate("D", status=history.NO_LEDGER, reason="its record lists no ledger")
            nearest, _, _, gaps = story.choose("E", [listed_d, story.candidate("B")], complete_from=story.commits["D"])
            self.assertEqual(nearest["candidate"]["run"], 200)
            self.assertEqual([(piece["kind"], piece.get("commits")) for piece in gaps],
                             [(history.GAP_COMMITS, [story.commits["C"]])])
            nearest, _, _, gaps = story.choose("D", [story.candidate("B")], complete_from=None)
        self.assertEqual([piece.get("commits") for piece in gaps], [[story.commits["C"]]],
                         "GitHub lists no run at all: nothing is known to be complete")


class UnfinishedRuns(unittest.TestCase):
    """Ancestor B has a ledger and D builds while C's push run has not finished, or after C's attempt was cancelled
    before it left a ledger: C had no build to date what it added, so it is a gap naming that run, never "no build ran"
    (which would give D's date to C's tests) and never a build."""

    def unfinished_gaps(self, gaps):
        return [(piece["kind"], piece.get("run"), piece.get("number"), piece.get("attempt"), piece.get("status"),
                 piece.get("conclusion")) for piece in gaps]

    def test_overlap_an_ancestors_run_still_running_is_a_gap_naming_it(self):
        with Story() as story:
            story.ledger("B")
            for state in ("in_progress", "queued"):
                running = story.unfinished("C", github_status=state)
                nearest, _, _, gaps = story.choose("D", [running, story.candidate("B")], complete_from=story.commits["A"])
                self.assertEqual(nearest["candidate"]["run"], 200)
                self.assertEqual(self.unfinished_gaps(gaps), [(history.GAP_UNFINISHED, 300, 4, 1, state, None)], state)
                self.assertEqual(gaps[0]["commit"], story.commits["C"])
                self.assertEqual(history.gap_line(gaps[0]).split(" :: ")[0],
                                 f"GAP unfinished run=300 number=4 attempt=1 status={state} conclusion=None "
                                 f"commit={story.commits['C']}")
                self.assertIn(f"has not finished (GitHub's status: {state})", gaps[0]["text"])
            nearest, _, _, gaps = story.choose("D", [story.candidate("B")], complete_from=story.commits["A"])
        self.assertEqual(gaps, [], "without the running candidate C reads as unbuilt: the case this gap closes")

    def test_completion_once_the_earlier_run_finishes_the_next_listing_takes_its_ledger(self):
        with Story() as story:
            story.ledger("B")
            story.ledger("C")
            nearest, _, _, gaps = story.choose("D", [story.candidate("C"), story.candidate("B")],
                                               complete_from=story.commits["A"])
        self.assertEqual((nearest["candidate"]["run"], gaps), (300, []))

    def test_cancellation_an_attempt_cancelled_before_its_ledger_is_a_gap_never_a_build(self):
        with Story() as story:
            story.ledger("B")
            cancelled = story.unfinished("C", why=history.CANCELLED, github_status="completed", conclusion="cancelled")
            nearest, _, _, gaps = story.choose("D", [cancelled, story.candidate("B")], complete_from=story.commits["A"])
            self.assertEqual(nearest["candidate"]["run"], 200)
            self.assertEqual(self.unfinished_gaps(gaps), [(history.GAP_UNFINISHED, 300, 4, 1, "completed", "cancelled")])
            self.assertIn("was cancelled before it left a ledger", gaps[0]["text"])
            failed = dict(story.candidate("C", status=history.NO_LEDGER, reason="its record lists no ledger"),
                          **{"github-status": "completed", "github-conclusion": "failure"})
            _, _, _, gaps = story.choose("D", [failed, story.candidate("B")], complete_from=story.commits["A"])
            self.assertEqual(gaps, [], "a finished attempt that left no ledger stays as it was: only cancelled is a gap")
            cancelled = story.unfinished("A", why=history.CANCELLED, github_status="completed", conclusion="cancelled")
            nearest, _, _, gaps = story.choose("B", [cancelled])
        self.assertIsNone(nearest)
        self.assertEqual(self.unfinished_gaps(gaps), [(history.GAP_UNFINISHED, 100, 2, 1, "completed", "cancelled")],
                         "with no nearest too, and never an attempt for the archive: it holds no ledger it never wrote")

    def test_what_the_nearest_or_head_carries_or_never_had_the_tool_is_no_gap(self):
        with Story() as story:
            story.ledger("C")
            nearest, _, _, gaps = story.choose("D", [story.candidate("C"), story.unfinished("B")])
            self.assertEqual((nearest["candidate"]["run"], gaps), (300, []), "older than the nearest ancestor")
            again = story.unfinished("C", attempt=2)
            _, _, _, gaps = story.choose("D", [again, story.candidate("C")])
            self.assertEqual(gaps, [], "a later attempt of the nearest's own commit builds the same tests")
            _, _, _, gaps = story.choose("D", [story.unfinished("D"), story.candidate("C")], current=(401, 1))
            self.assertEqual(gaps, [], "another run of this build's own commit builds the same tests")
            nearest, _, _, gaps = story.choose("A", [story.unfinished("P")])
        self.assertEqual((nearest, gaps), (None, []), "P predates eng/test-ledger.py: it never writes a ledger")

    def test_a_misspelt_unfinished_is_refused_never_read_as_finished(self):
        with Story() as story:
            for change in ({"unfinished": "runing"}, {"unfinished": history.RUNNING, "status": history.READABLE}):
                with self.assertRaisesRegex(history.Refused, "unfinished"):
                    story.choose("D", [dict(story.unfinished("C"), **change), story.candidate("B")])


class IncompleteLedgers(unittest.TestCase):
    """B's ledger records an unresolved gap (A's run was still running when B built): it is no evidence that the history
    before B was complete, so it is never the nearest ancestor."""

    def test_a_ledger_that_records_a_gap_is_never_the_nearest(self):
        with Story() as story:
            story.ledger("A")
            story.ledger("B", recorded=history.GAP)
            nearest, _, _, gaps = story.choose("C", [story.candidate("B"), story.candidate("A")],
                                               complete_from=story.commits["A"])
            self.assertEqual(nearest["candidate"]["run"], 100, "the walk goes on past it to A's complete ledger")
            self.assertEqual([(piece["kind"], piece["run"], piece["attempt"], piece["commit"]) for piece in gaps],
                             [(history.GAP_INCOMPLETE, 200, 1, story.commits["B"])],
                             "skipping B never makes B's commit 'no build ran': a gap naming B's run and attempt")
            self.assertIn("a successful rerun of run 200 is required", gaps[0]["text"])
            self.assertEqual(history.gap_line(gaps[0]).split(" :: ")[0],
                             f"GAP incomplete run=200 attempt=1 commit={story.commits['B']}")
            nearest, _, _, gaps = story.choose("C", [story.candidate("B")], complete_from=story.commits["A"])
        self.assertIsNone(nearest, "with only the incomplete ledger there is no baseline at all")
        self.assertEqual([piece["kind"] for piece in gaps], [history.GAP_INCOMPLETE])

    def test_a_rerun_of_the_incomplete_build_is_not_stopped_by_it_and_its_ledger_replaces_it(self):
        with Story() as story:
            story.ledger("A")
            story.ledger("B", recorded=history.GAP)
            nearest, _, _, gaps = story.choose("B", [story.candidate("B"), story.candidate("A")], current=(200, 2),
                                               complete_from=story.commits["A"])
            self.assertEqual((nearest["candidate"]["run"], gaps), (100, []), "B's rerun takes A as its baseline")
            rerun = story.ledger("B", attempt=2)
            candidates = [story.candidate("B", attempt=2, path=rerun), story.candidate("B"), story.candidate("A")]
            nearest, _, _, gaps = story.choose("C", candidates, complete_from=story.commits["A"])
        self.assertEqual(((nearest["candidate"]["run"], nearest["candidate"]["attempt"]), gaps), ((200, 2), []),
                         "the successful rerun is the baseline; the incomplete attempt on its commit is no gap")

    def test_an_incomplete_ledger_older_than_a_complete_nearest_is_no_gap(self):
        with Story() as story:
            story.ledger("B", recorded=history.GAP)
            story.ledger("C")
            nearest, _, _, gaps = story.choose("D", [story.candidate("C"), story.candidate("B")])
        self.assertEqual((nearest["candidate"]["run"], gaps), (300, []))


class OlderPrepare(unittest.TestCase):
    """The ledger job reads GitHub's candidates file from working's Prepare, which may predate "lists-unfinished": it
    listed completed runs only and did not say which attempts were cancelled."""

    def listing(self, story, runs):
        path = story.work / "old-candidates.json"
        history.write_json(path, {"branch": "working", "head": story.commits["D"], "oldest": {"commit": story.commits["A"],
                                  "run": RUNS["A"]}, "run-numbers": {"from": 2, "missing": [], "to": 9}, "runs": runs,
                                  "schema": 1, "source": history.GITHUB})
        return path

    def test_its_listing_is_never_complete_so_a_run_it_missed_is_a_gap(self):
        """C's run was still running, so the old Prepare did not list it: with the listing taken as complete, C would
        read as unbuilt and its test would get D's date."""
        with Story() as story:
            story.ledger("B")
            runs, oldest = history.read_candidates([self.listing(story, [story.candidate("B")])])
            self.assertIsNone(oldest)
            nearest, _, _, gaps = story.choose("D", runs, complete_from=oldest)
            self.assertEqual((nearest["candidate"]["run"], [(p["kind"], p.get("commits")) for p in gaps]),
                             (200, [(history.GAP_COMMITS, [story.commits["C"]])]))
            path = self.listing(story, [story.candidate("B")])
            history.write_json(path, dict(json.loads(path.read_text()), **{history.LISTS_UNFINISHED: True}))
            self.assertEqual(history.read_candidates([path])[1], story.commits["A"], "a new Prepare's listing is complete")

    def test_an_attempt_it_lists_without_a_ledger_may_have_been_cancelled(self):
        with Story() as story:
            story.ledger("B")
            no_record = story.candidate("C", status=history.NO_RECORD, reason="GitHub lists no ci-record-1 artifact")
            runs, oldest = history.read_candidates([self.listing(story, [no_record, story.candidate("B")])])
            self.assertEqual([c.get("unfinished") for c in runs], [history.UNRECORDED, None])
            _, _, _, gaps = story.choose("D", runs, complete_from=oldest)
        self.assertEqual([(p["kind"], p["run"]) for p in gaps], [(history.GAP_UNFINISHED, 300)])
        self.assertIn("does not record whether it was cancelled", gaps[0]["text"])

class CancelledQueuedOrStarted(unittest.TestCase):
    """An attempt cancelled while still queued built nothing; one cancelled after its jobs ran may have built and tested
    its commit (fixtures/ledger-history/cancelled). Only GitHub's jobs listing for the attempt tells them apart: no job
    with a step or a runner, in a listing GitHub answers completely, is no build (as no run); anything else, a partial
    listing or no answer, a gap."""

    @staticmethod
    def pages(kind):
        """The fixture's jobs listing for `kind` (queued or started), as GitHub's pages."""
        return [json.loads((CANCELLED_FIXTURES / f"{kind}-jobs.json").read_text())]

    def listed(self, story, kind, jobs):
        """D's candidates with C's run 300 attempt 1 as the fixture `kind` has it and its jobs listing `jobs` (GitHub's
        pages, or None when GitHub does not answer); (candidates, gh calls)."""
        run = dict(json.loads((CANCELLED_FIXTURES / f"{kind}-run.json").read_text()), head_sha=story.commits["C"])
        b = github_run(RUNS["B"], story.commits["B"], number=3)
        github = FakeGitHub({RUNS["C"]: {"run": run, "artifacts": [], "folders": {}},
                             RUNS["B"]: {"run": b, "artifacts": [{"name": "ci-record-1", "expired": False}],
                                         "folders": {"ci-record-1": record_artifact(story.work / "B-1", RUNS["B"], 1,
                                                                                    story.ledger("B"))}}},
                            jobs={(RUNS["C"], 1): jobs})
        document = history.list_candidates(github, "working", story.commits["D"], (401, 1),
                                           history.ancestry(story.git_dir))
        return document["runs"], github.calls

    def gaps(self, story, runs):
        nearest, _, _, gaps = story.choose("D", runs, complete_from=story.commits["A"], current=(401, 1))
        return nearest["candidate"]["run"], [(p["kind"], p.get("run")) for p in gaps]

    def test_cancelled_while_queued_is_no_build(self):
        with Story() as story:
            for listing in (self.pages("queued"), [{"total_count": 0, "jobs": []}]):
                runs, calls = self.listed(story, "queued", listing)
                self.assertEqual([(c["run"], c["status"], c["unfinished"]) for c in runs],
                                 [(300, history.NO_RECORD, None), (200, history.READABLE, None)])
                self.assertIn("cancelled before any job started", runs[0]["reason"])
                self.assertIn(("jobs", 300, 1), calls)
                self.assertEqual(self.gaps(story, runs), (200, []), "no job started: as no run at C")

    def test_cancelled_after_a_job_started_or_unknown_is_a_gap(self):
        with Story() as story:
            queued = self.pages("queued")[0]["jobs"][0]
            for kind, listing in (
                    ("started", self.pages("started")), ("queued", None), ("queued", []),
                    ("queued", [{"total_count": 2, "jobs": [queued]}]),
                    ("queued", [{"total_count": 1, "jobs": [queued]}, {"total_count": 2, "jobs": [queued]}]),
                    ("queued", [{"total_count": 1, "jobs": [dict(queued, steps="unreadable")]}]),
                    ("queued", [{"total_count": 1, "jobs": [dict(queued, steps=None)]}]),
                    ("queued", [{"total_count": 1, "jobs": [{key: value for key, value in queued.items()
                                                             if key != "runner_name"}]}]),
                    ("queued", [{"total_count": 1, "jobs": [dict(queued, runner_name="GitHub Actions 7")]}]),
                    ("queued", [{"total_count": 1, "jobs": ["not a job"]}]), ("queued", [{"jobs": [queued]}])):
                with self.subTest(kind=kind, listing=listing):
                    runs, _ = self.listed(story, kind, listing)
                    self.assertEqual((runs[0]["status"], runs[0]["unfinished"]), (history.LOST, history.CANCELLED))
                    self.assertEqual(self.gaps(story, runs), (200, [(history.GAP_UNFINISHED, 300)]))

    def test_only_a_cancelled_attempt_without_a_ledger_reads_its_jobs(self):
        with Story() as story:
            b = github_run(RUNS["B"], story.commits["B"], number=3)
            github = FakeGitHub({RUNS["B"]: {"run": b, "artifacts": [{"name": "ci-record-1", "expired": False}],
                                             "folders": {"ci-record-1": record_artifact(story.work / "B-1", RUNS["B"],
                                                                                        1, story.ledger("B"))}}})
            history.list_candidates(github, "working", story.commits["D"], (401, 1), history.ancestry(story.git_dir))
        self.assertFalse([call for call in github.calls if call[0] == "jobs"])


class Reread(unittest.TestCase):
    """The ledger job's one second read: an ancestor attempt Prepare's history found in progress is read once more after
    the build, and its ledger fills the gap only when that attempt has since finished with one. Nothing else is read."""

    def setUp(self):
        self.story = Story()
        self.addCleanup(self.story.__exit__)
        self.story.ledger("B")

    def gaps(self, candidate):
        """Prepare's gaps.json for D with the one unfinished gap `candidate` makes, and Prepare's candidates beside it."""
        story = self.story
        path = story.work / "gaps.json"
        history.write_json(path, {"branch": "working", "gaps": [history.unfinished_gap(candidate)],
                                  "head": story.commits["D"], "history": history.GAP, "schema": 1})
        listing = story.work / "candidates.json"
        history.write_json(listing, {"branch": "working", "head": story.commits["D"], "runs": [candidate, story.candidate("B")],
                                     "oldest": {"commit": story.commits["A"], "run": RUNS["A"]},
                                     "run-numbers": {"from": 2, "missing": [], "to": 5}, "schema": 1,
                                     "source": history.GITHUB, history.LISTS_UNFINISHED: True})
        return path, listing

    def github(self, status, conclusion):
        """GitHub now: C's run 300 attempt 1 with that status and conclusion, its ci-record-1 holding C's ledger."""
        story = self.story
        run = github_run(RUNS["C"], story.commits["C"], number=4, status=status, conclusion=conclusion)
        folder = record_artifact(story.work / "artifact-C-1", RUNS["C"], 1, story.ledger("C"))
        return FakeGitHub({RUNS["C"]: {"run": run, "artifacts": [{"name": "ci-record-1", "expired": False}],
                                       "folders": {"ci-record-1": folder}}}, attempts={(RUNS["C"], 1): run})

    def chosen(self, *files):
        runs, oldest = history.read_candidates(files)
        nearest, _, _, gaps = self.story.choose("D", runs, complete_from=oldest, current=(401, 1))
        return nearest["candidate"]["run"], [piece["kind"] for piece in gaps]

    def test_an_attempt_in_progress_that_has_since_finished_fills_the_gap(self):
        gaps, listing = self.gaps(self.story.unfinished("C"))
        out = self.story.work / "reread" / "reread.json"
        self.assertEqual(self.chosen(listing), (200, [history.GAP_UNFINISHED]), "Prepare's history alone")
        github = self.github("completed", "success")
        document = history.reread(github, gaps, out, io.StringIO())
        self.assertEqual([(c["run"], c["attempt"], c["status"]) for c in document["runs"]], [(300, 1, history.READABLE)])
        self.assertEqual(github.calls, [("attempt", 300, 1), ("artifacts", 300), ("download", 300, "ci-record-1")],
                         "that attempt alone, once")
        self.assertEqual(self.chosen(listing, out), (300, []), "C's ledger is now the nearest: no gap")

    def test_an_attempt_still_running_or_finished_without_a_build_keeps_the_gap(self):
        gaps, listing = self.gaps(self.story.unfinished("C"))
        out = self.story.work / "reread.json"
        for status, conclusion in (("in_progress", None), ("queued", None), ("completed", "cancelled")):
            with self.subTest(status=status, conclusion=conclusion):
                github = self.github(status, conclusion)
                printed = io.StringIO()
                self.assertEqual(history.reread(github, gaps, out, printed)["runs"], [])
                self.assertIn("STILL A GAP run 300 attempt 1", printed.getvalue())
                self.assertEqual(github.calls, [("attempt", 300, 1)], "read once, no artifact read, no retry")
                self.assertEqual(self.chosen(listing, out), (200, [history.GAP_UNFINISHED]))
        github = FakeGitHub({}, attempts={})
        self.assertEqual(history.reread(github, gaps, out, io.StringIO())["runs"], [], "GitHub did not answer")
        self.assertEqual(self.chosen(listing, out), (200, [history.GAP_UNFINISHED]))

    def test_a_queued_or_cancelled_attempt_or_any_other_gap_is_never_read_again(self):
        story = self.story
        out = story.work / "reread.json"
        for candidate in (story.unfinished("C", github_status="queued"),
                          story.unfinished("C", why=history.CANCELLED, github_status="completed", conclusion="cancelled"),
                          story.unfinished("C", why=history.UNRECORDED, github_status=None)):
            with self.subTest(why=candidate["unfinished"], status=candidate["github-status"]):
                gaps, _ = self.gaps(candidate)
                github = self.github("completed", "success")
                self.assertIsNone(history.reread(github, gaps, out, io.StringIO()))
                self.assertEqual((github.calls, out.exists()), ([], False))
        path = story.work / "other-gaps.json"
        history.write_json(path, {"branch": "working", "head": story.commits["D"], "schema": 1, "gaps": [
            history.gap(history.GAP_ATTEMPT, "lost", run=300, attempt=1, commit=story.commits["C"]),
            history.incomplete_gap(story.candidate("C")), history.gap(history.GAP_HISTORY, "shallow")]})
        github = self.github("completed", "success")
        self.assertIsNone(history.reread(github, path, out, io.StringIO()))
        self.assertEqual(github.calls, [])


class BloblessClone(unittest.TestCase):
    """Prepare and the ledger job check out without file contents (filter: blob:none): whether a commit holds the ledger
    tool is read from its trees, so git never fetches a file's contents lazily (GIT_NO_LAZY_FETCH refuses any)."""

    def test_the_tools_presence_is_read_from_trees_without_fetching_contents(self):
        with tempfile.TemporaryDirectory() as root:
            source, clone = Path(root, "source"), Path(root, "clone")
            git = lambda where, *args: subprocess.run(["git", "-C", str(where), *args], check=True, capture_output=True,
                                                      text=True).stdout.strip()
            subprocess.run(["git", "init", "-q", str(source)], check=True)
            git(source, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "--allow-empty", "-m", "before")
            before = git(source, "rev-parse", "HEAD")
            (source / "eng").mkdir()
            (source / history.TOOL).write_text("# the tool\n")
            git(source, "add", ".")
            git(source, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "tool")
            after = git(source, "rev-parse", "HEAD")
            git(source, "config", "uploadpack.allowFilter", "true")
            subprocess.run(["git", "clone", "-q", "--no-checkout", "--filter=blob:none", source.as_uri(), str(clone)],
                           check=True)
            with unittest.mock.patch.dict(os.environ, {"GIT_NO_LAZY_FETCH": "1"}):
                has_tool = history.tool_check(clone)
                self.assertIs(has_tool(after), True)
                self.assertIs(has_tool(before), False)
                self.assertIsNone(has_tool("1" * 40), "a commit the clone does not hold is a gap, never 'no tool'")
            self.assertEqual(git(clone, "cat-file", "--batch-all-objects", "--batch-check=%(objecttype)").split().count("blob"),
                             0, "no file contents were fetched")


class WriteJson(unittest.TestCase):
    def test_the_bytes_are_the_same_where_text_files_end_their_lines_with_crlf(self):
        # Windows' text mode writes each newline as os.linesep, CR LF; the Rust gate legs' rust-monikers.json, written
        # on Linux and on Windows, must still be byte for byte the same file (eng/test-ledger.py compares them).
        def windows_open(file, mode="r", *args, newline=None, **kwargs):
            return open(file, mode, *args, newline="\r\n" if newline is None else newline, **kwargs)
        with tempfile.TemporaryDirectory() as root:
            path = Path(root, "made", "record.json")
            with unittest.mock.patch.object(history, "open", windows_open, create=True):
                history.write_json(path, {"tests": {"a": ["b-r1"]}, "schema": 1})
            self.assertEqual(path.read_bytes(),
                             b'{\n  "tests": {\n    "a": [\n      "b-r1"\n    ]\n  },\n  "schema": 1\n}\n')


class Commands(unittest.TestCase):
    """history and fetch as Prepare runs them: separate processes, with the fake gh and az first on PATH."""

    def setUp(self):
        self.story = Story()
        self.addCleanup(self.story.__exit__)
        self.root = self.story.root
        tools = fake_tools(self.root)
        self.gh_data, self.gh_log = self.root / "gh.json", self.root / "gh.log"
        self.az_state, self.az_log = self.root / "az.json", self.root / "az.log"
        self.environment = {**os.environ, "PATH": f"{tools}{os.pathsep}{os.environ['PATH']}",
                            "FAKE_GH_DATA": str(self.gh_data), "FAKE_GH_LOG": str(self.gh_log),
                            "FAKE_AZ_STATE": str(self.az_state), "FAKE_AZ_LOG": str(self.az_log)}
        self.github({})

    def github(self, runs, deleted=(), current=("D", 401), states=None):
        """GitHub's answers: {name: (attempt artifacts, {attempt: ledger path or None for a record without one})} for
        push runs of ci.yml on working, by the story's build names; an artifact missing from the dict has expired.
        states gives a run's GitHub status and conclusion ({name: (status, conclusion)}; by default completed, success).
        Run numbers count every run in the story's order, the deleted ones too (they are not listed), and this run
        (`current`: the commit it builds and its id) comes last. The fake gh answers the branch's listing and the
        listing since a creation time alike, with every run."""
        numbered = [name for name in RUNS if name in runs or name in deleted]
        states = states or {}
        listed = [github_run(RUNS[name], self.story.commits[name], number=numbered.index(name) + 1,
                             **dict(zip(("status", "conclusion"), states.get(name, ("completed", "success")))))
                  for name in runs]
        listed.append(github_run(current[1], self.story.commits[current[0]], number=len(numbered) + 1,
                                 status="in_progress", conclusion=None))
        api = {f"repos/{REPO}/actions/workflows/ci.yml/runs": [{"workflow_runs": listed}],
               f"repos/{REPO}/actions/runs/{current[1]}/artifacts": [{"artifacts": []}]}
        artifacts = {}
        for run in listed:
            api[f"repos/{REPO}/actions/runs/{run['id']}/attempts/{run['run_attempt']}"] = [run]
        for name, (listed, kept) in runs.items():
            api[f"repos/{REPO}/actions/runs/{RUNS[name]}/artifacts"] = [{"artifacts": [
                {"name": f"ci-record-{attempt}", "expired": attempt not in kept} for attempt in listed]}]
            for attempt, ledger in kept.items():
                artifacts[f"{RUNS[name]}/ci-record-{attempt}"] = str(record_artifact(
                    self.root / "artifacts" / f"{name}-{attempt}", RUNS[name], attempt, ledger))
        self.gh_data.write_text(json.dumps({"api": api, "artifacts": artifacts}))

    def archive(self, name, damage=None, **change):
        """Build `name`'s attempt in the fake archive: attempt.json (GitHub's answer with its provenance) and ledger."""
        info = {"id": RUNS[name], "run_attempt": 1, "head_sha": self.story.commits[name], "event": "push",
                "head_branch": "side" if name == "X" else "working", "path": history.CI_WORKFLOW, "repository": REPO,
                "status": "completed", "conclusion": "success"}
        info = {key: value for key, value in {**info, **change}.items() if value is not None}
        state = json.loads(self.az_state.read_text()) if self.az_state.exists() else {"blobs": {}, "failed": 0,
                                                                                      "contents": {}}
        files = {"attempt.json": (json.dumps(info) + "\n").encode(), "test-ledger.json": self.story.ledger(name).read_bytes()}
        for file, data in files.items():
            blob = f"{REPO}/runs/{RUNS[name]}/1/{file}"
            md5 = base64.b64encode(hashlib.md5(data).digest()).decode()
            data = data + b" " if damage == file else data
            state["blobs"][blob] = {"size": len(data), "md5": md5, "tier": "Cold"}
            state["contents"][blob] = base64.b64encode(data).decode()
        self.az_state.write_text(json.dumps(state))

    def run_script(self, *arguments, **environment):
        result = subprocess.run([sys.executable, "-IB", str(SCRIPT), *arguments], capture_output=True, text=True,
                                env={**self.environment, **environment})
        return result.returncode, result.stdout + result.stderr

    def history(self, head="D", run=401):
        """history for this run (its id `run`, building `head`); (folder, gaps.json, output)."""
        out = self.root / f"history-{head}-{run}"
        code, output = self.run_script("history", "--repository", REPO, "--branch", "working", "--head",
                                       self.story.commits[head], "--run", str(run), "--attempt", "1", "--out", str(out),
                                       "--git", str(self.story.git_dir), "--work", str(self.root / f"work-{run}"))
        self.assertEqual(code, 0, output)
        return out, json.loads((out / "gaps.json").read_text()), output

    def fetch(self, *named, gaps=None, out=None, **environment):
        out = out or self.root / "fetched" / "archive-candidates.json"
        if out.exists():
            out.unlink()
        self.az_log.unlink(missing_ok=True)
        if named:
            gaps = self.root / "named-gaps.json"
            history.write_json(gaps, {"branch": "working", "head": self.story.commits["D"], "schema": 1, "gaps": [
                {"kind": "attempt", "run": int(text.split(":")[0]), "attempt": int(text.split(":")[1]), "commit": "0" * 40,
                 "text": "named"} for text in named]})
        code, output = self.run_script("fetch", "--gaps", str(gaps), "--out", str(out), "--repository", REPO,
                                       "--account", "testaccount", "--container", "testcontainer", "--git",
                                       str(self.story.git_dir), "--retry-delay", "0", **environment)
        return code, output, json.loads(out.read_text()) if out.exists() else None

    def calls(self, command):
        lines = self.az_log.read_text().splitlines() if self.az_log.exists() else []
        return [a for a in map(json.loads, lines) if a[:3] == ["storage", "blob", command]]

    def listed(self):
        return [a[a.index("--prefix") + 1][len(REPO) + 1:] for a in self.calls("list")]

    def downloaded(self):
        return [a[a.index("--name") + 1][len(REPO) + 1:] for a in self.calls("download")]

    def history_of(self, *files):
        """How the ledger reads the history from these candidates files, before any build."""
        runs, oldest = history.read_candidates(files)
        nearest, _, _, gaps = self.story.choose("D", runs, complete_from=oldest, current=(401, 1))
        return nearest["candidate"]["run"] if nearest else None, gaps

    def test_a_run_deleted_since_the_nearest_ancestor_makes_the_unlisted_commits_a_gap(self):
        """B listed with its ledger; C was built and its run deleted; D builds. Run number 3 is missing, so C, which no
        listed run names, may be what the deleted run built: a gap, never D's date for what C added."""
        self.github({"A": ([1], {1: self.story.ledger("A")}), "B": ([1], {1: self.story.ledger("B")})}, deleted=["C"])
        out, summary, output = self.history()
        self.assertEqual(json.loads((out / "candidates.json").read_text())["run-numbers"],
                         {"from": 2, "missing": [3], "to": 4})
        self.assertEqual((summary["history"], summary["nearest"]["run"]), (history.GAP, 200))
        self.assertEqual([(piece["kind"], piece.get("commits")) for piece in summary["gaps"]],
                         [(history.GAP_COMMITS, [self.story.commits["C"]])])
        self.assertIn(f"GAP commits count=1 nearest={self.story.commits['C']} :: ", output)

    def test_an_ancestors_run_still_running_is_a_gap_naming_it_and_its_finished_ledger_is_taken_next(self):
        """Overlap, then completion: D's run lists its history while C's push run is still running. GitHub's listing is
        complete (no run number missing), yet C is a gap naming C's run, never "no build ran", and Prepare signs in to
        no archive for it. Once C's run has finished with its ledger, the next run's listing takes it as nearest."""
        a, b = ([1], {1: self.story.ledger("A")}), ([1], {1: self.story.ledger("B")})
        self.github({"A": a, "B": b, "C": ([], {})}, states={"C": ("in_progress", None)})
        out, summary, output = self.history()
        self.assertEqual(json.loads((out / "candidates.json").read_text())["run-numbers"],
                         {"from": 2, "missing": [], "to": 4})
        self.assertEqual((summary["history"], summary["nearest"]["run"]), (history.GAP, 200))
        self.assertEqual([(piece["kind"], piece["run"], piece["number"], piece["attempt"], piece["status"])
                          for piece in summary["gaps"]], [(history.GAP_UNFINISHED, 300, 3, 1, "in_progress")])
        self.assertIn(f"GAP unfinished run=300 number=3 attempt=1 status=in_progress conclusion=None "
                      f"commit={self.story.commits['C']} :: ", output)
        self.assertEqual(self.run_script("count-gaps", "--kind", "attempt", str(out / "gaps.json")), (0, "0\n"),
                         "no attempt to recover: Prepare's archive sign-in stays skipped")
        self.github({"A": a, "B": b, "C": ([1], {1: self.story.ledger("C")})}, current=("D", 402))
        _, summary, _ = self.history(run=402)
        self.assertEqual((summary["history"], summary["nearest"]["run"], summary["gaps"]), ("ancestor", 300, []))

    def test_an_ancestors_attempt_cancelled_before_its_ledger_is_a_gap_never_a_build(self):
        self.github({"A": ([1], {1: self.story.ledger("A")}), "B": ([1], {1: self.story.ledger("B")}), "C": ([], {})},
                    states={"C": ("completed", "cancelled")})
        _, summary, output = self.history()
        self.assertEqual((summary["history"], summary["nearest"]["run"]), (history.GAP, 200))
        self.assertEqual([(piece["kind"], piece["run"], piece["status"], piece["conclusion"]) for piece in summary["gaps"]],
                         [(history.GAP_UNFINISHED, 300, "completed", "cancelled")])
        self.assertIn("GAP unfinished run=300 number=3 attempt=1 status=completed conclusion=cancelled", output)

    def reread(self, out):
        """The reread command on history's gaps.json in `out`; (exit code, output, gh calls it made, its file or None)."""
        before = len(self.gh_log.read_text().splitlines()) if self.gh_log.exists() else 0
        reread = out / "reread" / "reread.json"
        code, output = self.run_script("reread", "--gaps", str(out / "gaps.json"), "--repository", REPO, "--out",
                                       str(reread), "--work", str(self.root / "work-reread"))
        calls = [json.loads(line) for line in self.gh_log.read_text().splitlines()[before:]] if self.gh_log.exists() else []
        return code, output, calls, reread if reread.exists() else None

    def test_an_ordinary_complete_run_makes_no_added_github_call(self):
        """No unfinished gap: the reread step reads gaps.json only, so the run's GitHub calls are Prepare's alone."""
        self.github({"A": ([1], {1: self.story.ledger("A")}), "B": ([1], {1: self.story.ledger("B")}),
                     "C": ([1], {1: self.story.ledger("C")})})
        out, summary, _ = self.history()
        self.assertEqual(summary["gaps"], [])
        prepare = len(self.gh_log.read_text().splitlines())
        code, output, calls, reread = self.reread(out)
        self.assertEqual((code, calls, reread), (0, [], None), output)
        self.assertEqual(len(self.gh_log.read_text().splitlines()), prepare, "with the reread as without it")
        self.assertIn("no ancestor attempt was in progress, nothing read again", output)

    def test_the_reread_step_fills_a_gap_whose_run_has_since_finished(self):
        a, b = ([1], {1: self.story.ledger("A")}), ([1], {1: self.story.ledger("B")})
        self.github({"A": a, "B": b, "C": ([], {})}, states={"C": ("in_progress", None)})
        out, summary, _ = self.history()
        self.assertEqual([piece["kind"] for piece in summary["gaps"]], [history.GAP_UNFINISHED])
        self.github({"A": a, "B": b, "C": ([1], {1: self.story.ledger("C")})})  # C's run finishes during D's build
        code, output, calls, reread = self.reread(out)
        self.assertEqual(code, 0, output)
        self.assertEqual([call[:2] + [call[-1].split("?")[0]] if call[0] == "api" else call[:2] for call in calls],
                         [["api", "--paginate", f"repos/{REPO}/actions/runs/300/attempts/1"],
                          ["api", "--paginate", f"repos/{REPO}/actions/runs/300/artifacts"], ["run", "download"]],
                         "one read of that attempt, its artifacts, its record")
        self.assertIn(f"REREAD run 300 attempt 1 ({self.story.commits['C']})", output)
        self.assertEqual(self.history_of(out / "candidates.json", reread), (300, []))

    def test_with_no_run_deleted_an_unlisted_commit_is_unbuilt(self):
        self.github({"A": ([1], {1: self.story.ledger("A")}), "B": ([1], {1: self.story.ledger("B")})})
        out, summary, _ = self.history()
        self.assertEqual(json.loads((out / "candidates.json").read_text())["run-numbers"],
                         {"from": 2, "missing": [], "to": 3})
        self.assertEqual((summary["history"], summary["nearest"]["run"], summary["gaps"]), ("ancestor", 200, []))

    def test_a_tree_where_no_run_holds_the_tool_is_existing_working_history(self):
        """Working before the ledger: P's runs wrote no ledger, whatever became of their artifacts."""
        self.github({"P": ([1], {1: None})}, current=("P", 51))
        out, summary, output = self.history(head="P", run=51)
        self.assertEqual((summary["history"], summary["nearest"], summary["gaps"]), (history.EXISTING, None, []))
        self.assertEqual([c["status"] for c in json.loads((out / "candidates.json").read_text())["runs"]],
                         [history.NO_LEDGER])
        self.assertIn("history existing-working-history, 0 gaps", output)

    def test_the_history_folder_travels_whole(self):
        self.github({"C": ([1], {1: self.story.ledger("C")}), "B": ([1], {1: self.story.ledger("B")})})
        out, summary, _ = self.history()
        moved = self.root / "moved"
        shutil.copytree(out, moved)
        shutil.rmtree(out)
        listing = json.loads((moved / "candidates.json").read_text())
        self.assertEqual([c["ledger"] for c in listing["runs"]], ["ledgers/300-1.json"], "it stops at C, the nearest")
        self.assertEqual((summary["history"], summary["nearest"]["run"]), ("ancestor", 300))
        self.assertEqual(self.history_of(moved / "candidates.json"), (300, []))

    def test_a_run_github_lists_whose_artifact_expired_is_recovered_from_its_own_folder_alone(self):
        self.github({"C": ([1], {}), "B": ([1], {1: self.story.ledger("B")}), "A": ([1], {1: self.story.ledger("A")})})
        for name in ("A", "B", "C"):
            self.archive(name)
        out, summary, output = self.history()
        self.assertEqual(summary["history"], history.GAP)
        self.assertIn(f"GAP attempt run=300 attempt=1 commit={self.story.commits['C']} :: ", output)
        code, output, answer = self.fetch(gaps=out / "gaps.json", out=out / "archive-candidates.json")
        self.assertEqual(code, 0, output)
        self.assertEqual(self.listed(), ["runs/300/1/"], "no list call spans more than the named attempt's folder")
        self.assertEqual(self.downloaded(), ["runs/300/1/attempt.json", "runs/300/1/test-ledger.json"])
        self.assertEqual({tuple(a[:3]) for a in map(json.loads, self.az_log.read_text().splitlines())},
                         {("storage", "blob", "list"), ("storage", "blob", "download")}, "read only")
        self.assertEqual([(c["run"], c["ledger"]) for c in answer["runs"]], [(300, "archive/300/1/test-ledger.json")])
        self.assertEqual(sorted(path.relative_to(out).as_posix() for path in out.rglob("*") if path.is_file()), [
            "archive-candidates.json", "archive/300/1/attempt.json", "archive/300/1/test-ledger.json", "candidates.json",
            "gaps.json", "ledgers/200-1.json"], "the folder the workflow uploads as ledger-history")
        moved = self.root / "downloaded" / "ledger-history"  # the ledger job downloads it somewhere else
        shutil.copytree(out, moved)
        shutil.rmtree(out)
        self.assertEqual(self.history_of(moved / "candidates.json", moved / "archive-candidates.json"), (300, []))

    def test_two_named_attempts_are_fetched_in_order_until_one_is_recovered(self):
        for name in ("B", "C"):
            self.archive(name)
        code, output, answer = self.fetch("300:1", "200:1")
        self.assertEqual((code, [c["run"] for c in answer["runs"]], self.listed()), (0, [300], ["runs/300/1/"]), output)
        self.az_state.unlink()
        self.archive("B")
        code, output, answer = self.fetch("300:1", "200:1")
        self.assertEqual((code, self.listed()), (0, ["runs/300/1/", "runs/200/1/"]), output)
        self.assertEqual([c["run"] for c in answer["runs"]], [200])
        self.assertEqual(answer["unrecoverable"], [{"attempt": 1, "reason": f"{REPO}/runs/300/1/ holds no attempt.json "
                                                    "and no test-ledger.json", "run": 300}])
        self.assertIn("UNRECOVERABLE run 300 attempt 1", output)

    def test_a_named_attempt_missing_from_the_archive_stays_a_gap(self):
        self.github({"C": ([1], {}), "B": ([1], {1: self.story.ledger("B")})})
        out, summary, _ = self.history()
        code, output, answer = self.fetch(gaps=out / "gaps.json")
        self.assertEqual((code, answer["runs"], len(answer["unrecoverable"])), (0, [], 1), output)
        nearest, gaps = self.history_of(out / "candidates.json", self.root / "fetched" / "archive-candidates.json")
        self.assertEqual((nearest, [piece["kind"] for piece in gaps]), (200, [history.GAP_ATTEMPT]),
                         "the ledger reads it as history-gap")

    def test_an_archived_attempt_is_refused_unless_it_is_a_push_run_of_ci_on_the_branch(self):
        self.archive("X")
        self.archive("C", path=None)
        self.archive("B", event="pull_request")
        self.archive("A", repository="fork/denice")
        code, output, answer = self.fetch("999:1", "300:1", "200:1", "100:1")
        self.assertEqual((code, answer["runs"]), (0, []), output)
        self.assertEqual([(r["run"], r["reason"].split(" is refused: ")[1]) for r in answer["refused"]], [
            (999, "its head_branch is 'side', not 'working'"), (300, "it does not say its path"),
            (200, "its event is 'pull_request', not 'push'"), (100, f"its repository is 'fork/denice', not '{REPO}'")])
        self.assertNotIn("runs/300/1/test-ledger.json", self.downloaded(), "a refused attempt's ledger is never read")

    def test_damage_is_never_read_as_history(self):
        self.archive("C", damage="test-ledger.json")
        self.archive("B", damage="attempt.json")
        code, output, answer = self.fetch("300:1", "200:1")
        self.assertEqual((code, answer["runs"]), (0, []), output)
        self.assertEqual([r["run"] for r in answer["unrecoverable"]], [300, 200])
        self.assertIn("does not match its Content-MD5", answer["unrecoverable"][0]["reason"])

    def test_a_missing_setting_or_a_failing_az_is_unrecoverable_never_no_history(self):
        self.archive("C")
        code, output, answer = self.fetch("300:1", FAKE_AZ_DENY="1")
        self.assertEqual((code, answer), (2, None), output)
        self.assertEqual(output.count("RETRY "), 2)
        self.assertIn("PROBLEM UNRECOVERABLE the archive testaccount/testcontainer could not be read", output)
        code, output, answer = self.fetch("300:1", FAKE_AZ_FAIL="1")
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), "a passing outage is retried")
        self.az_log.unlink()
        code, output = self.run_script("fetch", "--gaps", str(self.root / "named-gaps.json"), "--out",
                                       str(self.root / "unset.json"), "--repository", REPO, "--container", "c")
        self.assertEqual(code, 1, output)
        self.assertIn("PROBLEM --account is not set.", output)
        self.assertIn("PROBLEM UNRECOVERABLE", output)
        self.assertFalse((self.root / "unset.json").exists())
        self.assertNotIn("--tier is not set", output, "reading needs no tier")
        self.assertFalse(self.az_log.exists(), "nothing is asked of Azure")


if __name__ == "__main__":
    unittest.main()
