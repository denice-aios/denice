#!/usr/bin/env python3
"""Tests for eng/work/validate.py with GitHub replaced by GraphQL-shaped issue nodes (the shape ISSUE_QUERY returns).
Run: python3 -IB eng/work/test_validate.py (needs the pinned yq, eng/devsetup.sh install probe)."""
import contextlib
import functools
import hashlib
import importlib
import io
import json
import os
import re
import shutil
import subprocess
import tempfile
from pathlib import Path
import sys
import unittest
import zipfile
from unittest.mock import call, patch

HERE = Path(__file__).resolve().parent
# Python started with -I does not search the script's folder.
sys.path.insert(0, str(HERE))
pullrequest = importlib.import_module("pullrequest")
validate = importlib.import_module("validate")
workitem = importlib.import_module("workitem")
test_workitem = importlib.import_module("test_workitem")
DEVELOPER, OBVIOUS, TABS, TASK, BUG, body = (test_workitem.DEVELOPER, test_workitem.OBVIOUS, test_workitem.TABS,
                                              test_workitem.TASK, test_workitem.BUG, test_workitem.body)
ACCOUNT_IDS = {DEVELOPER: 5_100_001}  # the account id GitHub gives each fake account, as its comments carry it

VOCABULARY_TEXT = (HERE / "vocabulary.yaml").read_text(encoding="utf-8")


def node(number, kind, block, title="A title", parent=None, children=(), comments=(), work_approval=None, **extra):
    """An issue as GitHub's GraphQL API returns it for ISSUE_QUERY."""
    return {
        "number": number, "title": title, "body": body(block), "state": extra.get("state", "OPEN"),
        "stateReason": extra.get("stateReason"),
        "issueType": {"name": kind} if kind else None,
        "parent": {"number": parent[0], "issueType": {"name": parent[1]}} if parent else None,
        "subIssues": {"pageInfo": {"hasNextPage": False},
                      "nodes": [{"number": n, "issueType": {"name": t}} for n, t in children]},
        "blockedBy": {"pageInfo": {"hasNextPage": False}, "nodes": []},
        "issueFieldValues": {"pageInfo": {"hasNextPage": False},
                             "nodes": ([{"__typename": "IssueFieldSingleSelectValue", "name": work_approval,
                                         "field": {"name": "Work approval"}}] if work_approval else [])
                             + [{"__typename": "IssueFieldDateValue", "field": {"name": "Start date"}},
                                {"__typename": "IssueFieldSingleSelectValue", "name": "High", "field": {"name": "Priority"}}]},
        "comments": {"pageInfo": {"hasNextPage": False, "endCursor": None},
                     "nodes": [{"databaseId": i, "author": {"login": a}, "body": b, "createdAt": t, "lastEditedAt": None}
                               for i, (a, b, t) in enumerate(comments, 1)]},
    }


def zipped(members):
    """An artifact's zip, as GitHub serves it: {member name: text}."""
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as archive:
        for name, text in members.items():
            archive.writestr(name, text)
    return data.getvalue()


def uploaded(os_name, run, attempt=1):
    """Where an attempt's diagnostics artifact sits, as GitHub.recordings gives it: the system and run, and an upload
    time that grows with the run and the attempt."""
    return {"run_id": run, "artifact_os": os_name, "created_at": f"2026-12-26T{10 + run % 10:02d}:{attempt:02d}:00Z"}


class FakeGitHub:
    owner, name = validate.REPOSITORY

    def __init__(self, *nodes, pulls=None):
        self.nodes = {n["number"]: n for n in nodes}
        self.pulls = pulls or {}
        self.commits = {}
        self.foreign_runs = set()   # runs that are not CI push runs on working
        self.unreadable = set()     # issue numbers GitHub fails to return
        self.unchecked = set()      # pull request heads without a passing work-check
        self.queue = {}             # branch -> the pull requests in its merge queue
        self.recorded = {}          # head commit -> the sidecars of the recordings CI made of it
        self.maintainers = {DEVELOPER}  # the accounts with Maintain or Admin access
        self.details = {}           # pull request number -> the pull request as GitHub's REST API gives it
        self.review_list = {}       # pull request number -> its reviews, oldest first
        self.approvals_required = 1  # main's required approving reviews; an Unreadable here is GitHub's failure
        self.queue_passed = set()   # (branch, commit) a successful merge-queue CI run tested
        self.pushes = {}            # (branch, commit) -> GitHub's activity entry for the push that moved the branch there
        self.push_reads = []        # (branch, commit, history) for each read of a push
        self.history = []           # every pull request of the repository, as GitHub's REST listing gives them
        self.listings = []          # listings GitHub gives in turn before the history (a read that was incomplete)
        self.counts = []            # pull request totals GitHub gives in turn before the history's own size
        self.repositories = {None: DESKTOP_ID}  # <owner>/<name> (None: this one) -> GitHub's numeric id

    def pull_details(self, number):
        return self.details[number]

    def reviews(self, number):
        return self.review_list.get(number, [])

    def required_approvals(self, branch):
        if isinstance(self.approvals_required, Exception):
            raise self.approvals_required
        return self.approvals_required

    def queue_run_passed(self, branch, sha):
        return (branch, sha) in self.queue_passed

    def all_pulls(self):
        if self.listings:
            listing = self.listings.pop(0)
            if isinstance(listing, Exception):
                raise listing
            return list(listing)
        return list(self.history)

    def pull_count(self):
        return self.counts.pop(0) if self.counts else len(self.history)

    def repository_id(self, named=None):
        return self.repositories[named]

    def branch_push(self, branch, sha, history=False):
        self.push_reads.append((branch, sha, history))
        return self.pushes.get((branch, sha))

    def recordings(self, head, since):
        return self.recorded.get(head, [])

    def may_decide(self, login):
        return login in self.maintainers

    def evidence_file(self, named, head):
        """The agreed evidence files CI made, as (artifact, path, run) -> SHA-256 in self.evidence_files."""
        found = getattr(self, "evidence_files", {}).get((named.artifact, named.path, named.run))
        return (found, None) if found else (None, f"run {named.run} has no live artifact {named.artifact}")

    def issue(self, number):
        if number in self.unreadable:
            raise validate.Unreadable(f"could not read #{number} from GitHub: HTTP 502")
        if number not in self.nodes:
            raise validate.NoSuchIssue(f"#{number} is not an issue in denice-aios/denice")
        return validate.issue_from_graphql(self.nodes[number])

    def ci_push_run(self, run, commit, attempt):
        return run not in self.foreign_runs

    def queued_pulls(self, branch):
        return self.queue.get(branch, [])

    def work_check_passed(self, sha):
        return sha not in self.unchecked

    def all_issues(self):
        return [validate.issue_from_graphql(n) for n in self.nodes.values()]

    def released_requirements(self):
        """The requirement ids verified published release records delivered, {issue: [ids]} in self.released (none by
        default), and the records that did not verify, as problems in self.release_problems."""
        return getattr(self, "released", {}), getattr(self, "release_problems", [])

    def unjudged(self):
        return []

    def pull_request(self, number):
        return self.pulls[number]

    def record(self, head, feature=410, result="PASS", digest=None, os_name="linux", run=51200000001, attempt=1,
               script="diagnostics/restore-tabs.yaml"):
        """A recording CI made of `head` on `os_name` with `script` (by default #410's declared script) naming
        `feature`, in the diagnostics-<os> artifact of `run`'s `attempt` (a later run or attempt uploads later); returns
        its sha256."""
        digest = digest or {"macos": "a", "windows": "b", "linux": "d"}[os_name] * 64
        self.recorded.setdefault(head, []).append({"os": os_name, "script": script, "features": [feature],
                                                   "head_sha": head, "result": result,
                                                   "recording_sha256": digest, "run_id": run, "run_attempt": attempt,
                                                   **uploaded(os_name, run, attempt)})
        return digest

    def decide(self, feature, digest, decision="approved", author=None, reason="", edited=False):
        """A UAT decision Denice.ai posted on the Feature under the reviewer's account."""
        text = f"/denice demonstration {decision} sha256:{digest}" + (f": {reason}" if reason else "")
        self.nodes[feature]["comments"]["nodes"].append({
            "databaseId": 900 + len(self.nodes[feature]["comments"]["nodes"]), "author": {"login": author or DEVELOPER, "databaseId": ACCOUNT_IDS.get(author or DEVELOPER, 0)},
            "body": text, "createdAt": f"2026-12-25T1{len(self.nodes[feature]['comments']['nodes']) % 10}:00:00Z",
            "lastEditedAt": "2026-12-25T23:00:00Z" if edited else None})

    def accept(self, head, feature=410, systems=("macos", "windows", "linux")):
        """The Feature's recording of `head` on each system, each approved by a maintainer: UAT passes."""
        if feature in self.nodes:
            for system in systems:
                self.decide(feature, self.record(head, feature, os_name=system))

    def pulls_for_commit(self, sha):
        return self.commits.get(sha, [])

    def queue_runs(self, sha):
        """The merge-queue CI runs of `sha`, in self.queue_run_list ({sha: [run]}; none by default), or GitHub's failure."""
        listed = getattr(self, "queue_run_list", {}).get(sha, [])
        if isinstance(listed, Exception):
            raise listed
        return list(listed)

    def gate_jobs(self, run, attempt):
        """The gate jobs of a run's attempt, in self.attempt_gates ({(run, attempt): [job]}; none by default)."""
        return list(getattr(self, "attempt_gates", {}).get((run, attempt), []))

    def pages(self, path, what, key=None):
        """The listings completion recovery reads, one page each: the branch's push runs, newest first, in
        self.push_runs (none by default) and each run's jobs of every attempt in self.run_jobs ({run: [job]}; no job
        by default). An Unreadable in a listing's place is raised as GitHub's failure to read it."""
        if path.startswith("actions/workflows/"):
            listed = getattr(self, "push_runs", [])
        else:
            listed = getattr(self, "run_jobs", {}).get(int(path.split("/")[2]), [])
        if isinstance(listed, Exception):
            raise listed
        yield listed

    # Completion recovery's walk is the real one, over the listings above.
    work_complete_conclusions = validate.GitHub.work_complete_conclusions
    completion_start = validate.GitHub.completion_start


def push_run(run, commit, status="completed", conclusion="success"):
    """A CI push run on working as GitHub lists it."""
    return {"id": run, "head_branch": "working", "head_sha": commit, "status": status, "conclusion": conclusion}


def work_complete(conclusion):
    """A run's jobs with its work-complete job concluded `conclusion`."""
    return [{"name": "gate", "conclusion": "success" if conclusion != "skipped" else "failure"},
            {"name": "work-complete", "conclusion": conclusion}]


# A run's jobs from before the work-complete job existed.
PREDATING_JOBS = [{"name": "gate", "conclusion": "success"}, {"name": "linux", "conclusion": "success"}]


def approved(raw):
    """The node with an approval request for its current text and the developer's approval of it."""
    item = validate.issue_from_graphql(raw)
    block = workitem.read_block(item)
    digest = workitem.fingerprint(workitem.public_text(item, block))
    raw["comments"]["nodes"] = node(0, None, "", comments=[
        (DEVELOPER, workitem.approval_request(item, block), "2026-12-20T10:00:00Z"),
        (DEVELOPER, f"/denice approve public sha256:{digest}", "2026-12-20T11:00:00Z")])["comments"]["nodes"]
    return raw


def run(github, *argv):
    out = io.StringIO()
    code = validate.main(list(argv), github=github, out=out)
    return code, out.getvalue()


class Graphql(unittest.TestCase):
    def test_reads_type_relations_comments_and_work_approval(self):
        item = validate.issue_from_graphql(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="In review",
                                                comments=[("someone", "hello", "2026-12-20T10:00:00Z")]))
        self.assertEqual((item.type, item.parent.number, item.parent.type, item.work_approval), ("Task", 410, "Feature", "In review"))
        self.assertEqual((item.comments[0].author, item.comments[0].edited), ("someone", False))

    def test_an_issue_without_type_or_fields(self):
        item = validate.issue_from_graphql(node(30, None, TASK))
        self.assertIsNone(item.type)
        self.assertIsNone(item.work_approval)


class IssueCommand(unittest.TestCase):
    def test_valid_feature_passes_and_reports_its_approval_state(self):
        code, out = run(FakeGitHub(node(410, "Feature", TABS)), "issue", "410")
        self.assertEqual(code, 0, out)
        self.assertIn("NOTE #410: no approval yet", out)

    def test_task_is_checked_against_its_parent(self):
        github = FakeGitHub(node(410, "Feature", TABS, children=[(412, "Task")]),
                            node(412, "Task", TASK.replace("tabs-r1", "tabs-r9"), parent=(410, "Feature")))
        code, out = run(github, "issue", "412")
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #412: tabs-r9 is not a requirement of #410.", out)

    def test_duplicate_name_in_another_issue(self):
        github = FakeGitHub(node(410, "Feature", TABS), node(440, "Feature", OBVIOUS.replace("search-r1", "tabs-r3")))
        code, out = run(github, "issue", "440")
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #440: tabs-r3 is already used by #410. Choose an unused moniker.", out)

    def test_a_name_another_issue_s_approval_held_is_refused(self):
        """#410's approved text held tabs-r3, which its current block dropped: #440 listing it is refused, read from
        every issue's comments as work-check reads them."""
        tabs = approved(node(410, "Feature", TABS))
        tabs["body"] = body(TABS[:TABS.index("  - id: tabs-r3")] + TABS[TABS.index("demonstration:"):])
        github = FakeGitHub(tabs, node(440, "Feature", OBVIOUS.replace("search-r1", "tabs-r3")))
        code, out = run(github, "issue", "440")
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #440: tabs-r3 is already used by #410. Choose an unused moniker.", out)

    def test_a_name_a_release_delivered_stays_reserved_after_its_issue_is_gone(self):
        """#405 is gone from GitHub, but a published release record delivered it with gone-r1: #440 listing gone-r1 is
        refused."""
        github = FakeGitHub(node(440, "Feature", OBVIOUS.replace("search-r1", "gone-r1")))
        self.assertEqual(run(github, "issue", "440")[0], 0, "without the release records the name is free")
        github.released = {405: ["gone-r1"]}
        code, out = run(github, "issue", "440")
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #440: gone-r1 is already used by #405. Choose an unused moniker.", out)

    def test_require_approval(self):
        github = FakeGitHub(node(410, "Feature", TABS))
        code, out = run(github, "issue", "410", "--require-approval")
        self.assertEqual(code, 1)
        self.assertIn("Work approval is unset", out)
        github = FakeGitHub(approved(node(410, "Feature", TABS, work_approval="Approved")))
        self.assertEqual(run(github, "issue", "410", "--require-approval")[0], 0)

    def test_field_set_to_approved_without_an_approval_is_rejected(self):
        code, out = run(FakeGitHub(node(410, "Feature", TABS, work_approval="Approved")), "issue", "410", "--require-approval")
        self.assertEqual(code, 1)
        self.assertIn("the public text has no approval", out)

    def test_approved_issue_renamed_after_review(self):
        raw = approved(node(410, "Feature", TABS, work_approval="Approved"))
        raw["title"] = "Restore the last tab"
        code, out = run(FakeGitHub(raw), "issue", "410", "--require-approval")
        self.assertEqual(code, 1)
        self.assertIn("the public text changed after it was approved", out)

    def test_unreadable_github_never_passes(self):
        github = FakeGitHub()
        github.unreadable.add(999)
        code, out = run(github, "issue", "999")
        self.assertEqual(code, 2)
        self.assertIn("could not read #999 from GitHub", out)

    def test_an_issue_that_does_not_exist_is_named(self):
        code, out = run(FakeGitHub(), "issue", "999")
        self.assertEqual(code, 2)
        self.assertIn("#999 is not an issue in denice-aios/denice", out)

    def test_a_new_task_under_a_locked_feature_is_refused(self):
        """Section 6, requirement revert-work: once #410 has its Development record, new work on it is a new top-level
        Feature that corrects #410, never a new Task under it (workitem.correction_problems)."""
        feature = node(410, "Feature", TABS, children=[(411, "Task"), (412, "Task")])
        item = validate.issue_from_graphql(feature)
        ci_record(feature, workitem.completion_record(item, workitem.read_block(item), "abc1234", 51234567890, 1))
        github = FakeGitHub(feature, node(412, "Task", TASK, parent=(410, "Feature")))
        code, out = run(github, "issue", "412")
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #412: its parent Feature #410 is locked (it has its Development record), so new work on it "
                      "is a new top-level Feature that corrects #410, never a new Task under it.", out)
        unlocked = FakeGitHub(node(410, "Feature", TABS, children=[(412, "Task")]),
                              node(412, "Task", TASK, parent=(410, "Feature")))
        self.assertNotIn("is locked", run(unlocked, "issue", "412")[1])

    def test_the_issues_correcting_an_issue_are_noted(self):
        """Section 6, links in both directions: the check finds the issues whose "corrects:" names the issue by
        searching the blocks it already reads (workitem.corrected_by), and notes them without passing or failing
        anything."""
        corrected = [node(410, "Feature", TABS, children=[(411, "Task"), (412, "Task")]),
                     node(411, "Task", TASK, parent=(410, "Feature"))]
        correcting = [node(412, "Task", TASK.replace("tabs-r1", "tabs-r3") + "corrects: [411]\n", parent=(410, "Feature")),
                      node(490, "Feature", OBVIOUS + "corrects: [410]\n")]
        github = FakeGitHub(*corrected, *correcting)
        for number, forward in ((410, 490), (411, 412)):
            with self.subTest(number=number):
                code, out = run(github, "issue", str(number))
                self.assertIn(f"NOTE #{number} is corrected by #{forward} (\"corrects:\" names #{number}).", out)
                self.assertEqual(code, run(FakeGitHub(*corrected), "issue", str(number))[0],
                                 "the note passes or fails nothing")
        self.assertNotIn("is corrected by", run(github, "issue", "490")[1])

    def test_missing_block(self):
        raw = node(410, "Feature", TABS)
        raw["body"] = "Just prose."
        code, out = run(FakeGitHub(raw), "issue", "410")
        self.assertEqual(code, 1)
        self.assertIn("#410: the issue has no denice-work block", out)
        # Every required field counts as missing (section 1.5).
        self.assertIn("PROBLEM #410 has no public summary. Add \"summary:\" to its denice-work block and approve it.", out)
        self.assertGreater(out.count("PROBLEM #410"), 3, out)


class MergingPulls(unittest.TestCase):
    """Which pull requests brought a commit to a branch: each condition on its own."""

    def setUp(self):
        self.github = FakeGitHub()

    def found(self, pr, second="h2", queue=False, branch="working"):
        self.github.commits = {"m": [pr]}
        self.github.queue = {"working": [pr]}
        return [p["number"] for p in validate.merging_pulls(self.github, "m", second, branch, queue)]

    def test_the_pull_request_that_merged_the_commit_into_the_branch(self):
        self.assertEqual(self.found(merged(482, GOOD_BODY) | {"head_sha": "h2"}), [482])
        self.assertEqual(self.found(merged(482, GOOD_BODY), second=None), [482], "a commit that is not a merge")

    def test_not_an_open_pull_request(self):
        self.assertEqual(self.found(merged(482, GOOD_BODY, merged_at=None) | {"head_sha": "h2"}), [])

    def test_not_one_merged_into_another_branch(self):
        self.assertEqual(self.found(merged(482, GOOD_BODY, base="fast") | {"head_sha": "h2"}), [])

    def test_not_one_whose_head_is_not_the_merge_s_second_parent(self):
        self.assertEqual(self.found(merged(482, GOOD_BODY) | {"head_sha": "other"}), [])

    def test_in_the_queue_only_the_entry_whose_head_is_the_second_parent(self):
        self.assertEqual(self.found(merged(482, GOOD_BODY, merged_at=None) | {"head_sha": "h2"}, queue=True), [482])
        self.assertEqual(self.found(merged(482, GOOD_BODY, merged_at=None) | {"head_sha": "other"}, queue=True), [])
        self.assertEqual(self.found(merged(482, GOOD_BODY, merged_at=None) | {"head_sha": "h2"}, second=None, queue=True), [])


class PullsCommand(unittest.TestCase):
    def test_prints_every_pull_request_a_push_brought(self):
        # A merge-queue push lands several merges at once; an open pull request whose head is the pushed commit is not
        # one of them.
        with History() as history:
            before = history.tip("working")
            working_with(history, merged(482, GOOD_BODY), merged(483, GOOD_BODY))
            github = history.github()
            pushed = history.tip("working")
            github.commits[pushed] += [merged(600, GOOD_BODY, merged_at=None) | {"head_sha": pushed}]
            with history.published():
                self.assertEqual(run(github, "pulls", "--base-sha", before, "--head-sha", pushed, "--branch", "working"),
                                 (0, "[482, 483]\n"))
                self.assertEqual(run(github, "pulls", "--base-sha", before, "--head-sha", pushed, "--branch", "fast"),
                                 (0, "[]\n"))


class RequestCommand(unittest.TestCase):
    def test_prints_the_exact_request(self):
        github = FakeGitHub(node(410, "Feature", TABS))
        code, out = run(github, "request", "410")
        self.assertEqual(code, 0)
        item = github.issue(410)
        self.assertEqual(out.rstrip("\n"), workitem.approval_request(item, workitem.read_block(item)))


class TaskRequestCommand(unittest.TestCase):
    def test_prints_a_request_the_pull_request_check_accepts(self):
        github = FakeGitHub(node(411, "Task", TASK, parent=(410, "Feature")))
        code, out = run(github, "task-request", "411", "--justification", "Needed by session sync first.")
        self.assertEqual(code, 0)
        self.assertTrue(pullrequest.TASK_REQUEST.match(out.strip()))
        self.assertIn('"parent":410', out)

    def test_refuses_a_feature(self):
        self.assertEqual(run(FakeGitHub(node(410, "Feature", TABS)), "task-request", "410", "--justification", "x")[0], 1)


class Vocabulary(unittest.TestCase):
    def test_a_name_added_in_the_same_change_does_not_count_against_the_base(self):
        """Adding an element to the vocabulary and using it in an issue in one change cannot pass: CI reads the
        vocabulary from the base branch."""
        changed = VOCABULARY_TEXT.replace("    - Saves time\n", "    - Saves time\n    - Feels nice\n")
        github = FakeGitHub(node(410, "Feature", TABS.replace("Saves time", "Feels nice")))

        def files(name, base):
            if name == "vocabulary.yaml":
                return VOCABULARY_TEXT if base else changed
            return (HERE / name).read_text(encoding="utf-8")

        with patch.object(validate, "read_file", side_effect=files):
            self.assertEqual(run(github, "issue", "410")[0], 0)
            code, out = run(github, "issue", "410", "--base", "origin/working")
        self.assertEqual(code, 1)
        self.assertIn("\"Feels nice\" is not one of Bain's consumer Elements of Value", out)

    def test_unreadable_base(self):
        code, out = run(FakeGitHub(node(410, "Feature", TABS)), "issue", "410", "--base", "no-such-ref-xyz")
        self.assertEqual(code, 2)
        self.assertIn("could not read eng/work/enforcement.json at no-such-ref-xyz", out)

    def test_a_base_without_the_rules_reads_them_from_the_change_before_enforcement(self):
        # The change that adds eng/work, and each branch's first promotion after it: the base has no rule files and no
        # eng/work/enforcement.json, so the rules are read from the change and nothing blocks.
        with History() as history:
            Path(history.root, "eng/work").mkdir(parents=True)
            for name in ("vocabulary.yaml", "people.yaml"):
                shutil.copy(HERE / name, Path(history.root, "eng/work", name))
            history.git("checkout", "-q", "working")
            history.git("add", "eng")
            history.commit("Add the work rules")
            with history.published():
                code, out = run(FakeGitHub(node(410, "Feature", TABS)), "issue", "410", "--base", history.base)
                history.head(history.tip("working"), "start enforcement")
                Path(history.root, "eng/work/enforcement.json").write_text('{"start": "2026-12-01T00:00:00Z"}')
                history.git("add", "eng")
                history.commit("Start enforcement without the rule files")
                history.git("rm", "-q", "eng/work/vocabulary.yaml")
                started = history.commit("remove the vocabulary")
                refused, said = run(FakeGitHub(node(410, "Feature", TABS)), "issue", "410", "--base", started)
        self.assertEqual(code, 0, out)
        self.assertIn(f"NOTE eng/work/vocabulary.yaml is not at {history.base}", out)
        self.assertEqual(refused, 2, "once enforcement starts at the base, its rule files are required")
        self.assertIn("could not read eng/work/vocabulary.yaml", said)


OPENED = "2026-12-22T09:00:00Z"
GOOD_BODY = """Restore all browser tabs

Work:
- #410 completes  tabs-r1 tabs-r3
- #411 completes

Impact: Every tab, including duplicates, reopens after a crash.
Verification: RestoreTabsTests on all targets.
"""


def feature_and_task(task_state="OPEN", task_reason=None, approve_task=True):
    feature = approved(node(410, "Feature", TABS, children=[(411, "Task")], work_approval="Approved"))
    task = node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved", state=task_state, stateReason=task_reason)
    return feature, (approved(task) if approve_task else task)


def ci_record(raw, text, run=51234567890, edited=False):
    """Adds a completion record posted as github-actions, naming `run`."""
    raw["comments"]["nodes"].append({"databaseId": 77, "author": {"login": "github-actions"},
                                     "body": text.replace("run 51234567890", f"run {run}"),
                                     "createdAt": "2026-12-24T10:00:00Z", "lastEditedAt": "2026-12-24T11:00:00Z" if edited else None})


def task_pr_comments(raw, approved_at, request_for=None, approve_id=None):
    """Adds a separate-Task-PR request (for issue `request_for`, default the Task itself) and the developer's approval."""
    item = validate.issue_from_graphql(raw)
    text = pullrequest.task_pr_request(item, "The tab list format is needed by the session sync work first.")
    if request_for is not None:
        text = text.replace(f'"issue":{item.number}', f'"issue":{request_for}')
    digest = workitem.fingerprint(pullrequest.TASK_REQUEST.match(text).group(1))
    nodes = raw["comments"]["nodes"]
    nodes.append({"databaseId": 900, "author": {"login": DEVELOPER}, "body": text, "createdAt": "2026-12-21T08:00:00Z", "lastEditedAt": None})
    nodes.append({"databaseId": 901, "author": {"login": DEVELOPER}, "body": f"/denice approve task-pr {approve_id or 900} sha256:{digest}",
                  "createdAt": approved_at, "lastEditedAt": None})
    return raw


DESKTOP_ID, WEBSITE_ID, FORK_ID = 1440253693, 1502684422, 1777777777


def listed(number, ref, repository=DESKTOP_ID, base="working", state="closed", destination=DESKTOP_ID):
    """A pull request as GitHub's REST listing and pulls/{number} give it: number, state, base and head (ref and
    repository id; None for a deleted head repository)."""
    return {"number": number, "state": state, "base": {"ref": base, "repo": {"id": destination}},
            "head": {"ref": ref, "repo": None if repository is None else {"id": repository}}}


QUEUE_RUN, GATE_JOB = 52824853436, 163539859728


def queue_run(merge, number, base, run=QUEUE_RUN):
    """The merge-queue CI run of pull request #number's entry on `base`, as GitHub's REST API lists it, that tested
    `merge` and succeeded in its first attempt."""
    return {"id": run, "path": validate.CI_WORKFLOW, "event": "merge_group", "head_sha": merge,
            "head_branch": f"gh-readonly-queue/working/pr-{number}-{base}", "status": "completed",
            "conclusion": "success", "run_attempt": 1}


def gate_job(merge, run=QUEUE_RUN, attempt=1):
    """The gate job of a run's attempt on `merge`, passed, as GitHub's REST API lists it."""
    return {"id": GATE_JOB, "name": "gate", "run_id": run, "run_attempt": attempt, "head_sha": merge,
            "status": "completed", "conclusion": "success"}


def carry_change(history, github, number, start, message="the change", ref="x"):
    """Pull request #number's head on top of `start`: open from branch `ref` of this repository in GitHub's history,
    adding the change record its number needs (the change identifier its earlier pull requests from `ref` give)."""
    entry = listed(number, ref, state="open")
    github.history.append(entry)
    github.details.setdefault(number, entry)
    previous = validate.previous_pull(github.history, number, DESKTOP_ID, ref)[0]
    history.git("checkout", "-q", "--detach", start)
    add_record(history, *validate.change_record(DESKTOP_ID, DESKTOP_ID, ref, previous))
    return history.commit(message)


def add_record(history, path, text):
    """Writes and stages a change record (or any file) at `path` in the history's checkout."""
    target = Path(history.root) / path
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(text, encoding="utf-8")
    history.git("add", path)


def pr(github, body, number=482, enforcement={"start": "2026-12-01T00:00:00Z", "exempt-prs": [266]}, base="origin/working",
       uat=True, setup=None, record=None, change=True):
    """Checks pull request #number, opened from a feature branch (named x) on the base branch's tip. With `uat`, Feature
    #410's recording of the change is approved, so tests about other rules pass UAT; `setup(github, history, head)`
    arranges anything else before the check; with `record`, the work record is written there (--record)."""
    branch = base.split("/", 1)[1]
    with History() as history:
        head = carry_change(history, github, number, history.tip(branch)) if change else \
            history.head(history.tip(branch), "the change")
        if change is False:
            github.history.append(listed(number, "x", state="open"))
            github.details.setdefault(number, github.history[-1])
        if uat:
            github.accept(head)
        if setup:
            setup(github, history, head)
        github.pulls[number] = {"number": number, "body": body, "createdAt": OPENED, "baseRefName": branch,
                                "headRefName": "x", "baseRefOid": history.tip(branch), "headRefOid": head}
        with history.published(), patch.object(validate, "read_enforcement", return_value=enforcement), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            return run(github, "pr", "--number", str(number), "--base", base, *(("--record", str(record)) if record else ()))


class Enforcement(unittest.TestCase):
    def test_absent_at_an_existing_base_means_report_only(self):
        self.assertIsNone(validate.read_enforcement("HEAD"))

    def test_unknown_base_cannot_be_read(self):
        with self.assertRaises(validate.Unreadable):
            validate.read_enforcement("no-such-ref-xyz")

    def test_a_change_adds_enforcement_only_when_its_head_holds_the_file_and_its_base_does_not(self):
        with History() as history:
            folder = Path(history.root, "eng", "work")
            folder.mkdir(parents=True)
            (folder / "enforcement.json").write_text('{"start": "2026-12-28T00:00:00Z", "exempt-prs": []}\n')
            history.git("add", "-A")
            head = history.commit("start enforcement")
            with history.published():
                self.assertTrue(validate.adds_enforcement(None, head))
                self.assertFalse(validate.adds_enforcement(None, history.base), "a head without the file")
                self.assertFalse(validate.adds_enforcement({"start": "2026-12-01T00:00:00Z"}, head), "already started")


class StartingEnforcement(unittest.TestCase):
    """Requirement review-open-issues: "CI starts enforcing the new rules only when every open issue meets them."
    The change that adds eng/work/enforcement.json fails work-check, even in report mode, while any open issue fails
    (validate.py activation_problems); validate.py all-open runs the same check on its own."""

    BROKEN = dict(node(500, "Feature", TABS), body="Just prose.")

    def starting(self, *extra):
        github = FakeGitHub(*feature_and_task(), *extra)
        with patch.object(validate, "adds_enforcement", lambda enforcement, head: enforcement is None):
            return pr(github, GOOD_BODY, enforcement=None)

    def test_the_change_that_starts_enforcement_fails_while_an_open_issue_fails(self):
        code, out = self.starting(self.BROKEN)
        self.assertEqual(code, 1, out)
        self.assertIn("- Enforcement cannot start yet: #500: the issue has no denice-work block", out)
        self.assertIn("BLOCKED: this change adds eng/work/enforcement.json", out)
        self.assertNotIn("REPORT ONLY", out)

    def test_it_passes_once_every_open_issue_passes_and_a_closed_issue_does_not_count(self):
        code, out = self.starting(dict(self.BROKEN, state="CLOSED", stateReason="COMPLETED"))
        self.assertEqual(code, 0, out)
        self.assertNotIn("Enforcement cannot start yet", out)

    def test_any_other_change_before_enforcement_stays_report_only(self):
        code, out = pr(FakeGitHub(*feature_and_task(), self.BROKEN), GOOD_BODY, enforcement=None)
        self.assertEqual(code, 0, out)
        self.assertNotIn("Enforcement cannot start yet", out)

    def test_all_open_lists_each_open_issue_s_problems(self):
        code, out = run(FakeGitHub(*feature_and_task(), self.BROKEN), "all-open")
        self.assertEqual(code, 1, out)
        self.assertIn("PROBLEM #500: the issue has no denice-work block", out)
        self.assertIn("enforcement cannot start until every open issue passes", out)
        github = FakeGitHub(*feature_and_task(), node(501, "Feature", TABS.replace("tabs-r", "pins-r")))
        before = json.dumps(github.nodes, sort_keys=True)
        code, out = run(github, "all-open")
        self.assertEqual(code, 0, out)
        self.assertIn("every open issue passes the issue rules (this approves no issue)", out)
        self.assertEqual(json.dumps(github.nodes, sort_keys=True), before, "nothing is written: no comment, no field")
        self.assertIsNone(github.issue(501).work_approval, "an unapproved open issue passes without being approved")


class PullRequestCommand(unittest.TestCase):
    """One fixture per step of the validation order (section 5). Titles name nothing, branches are "x", and no closing
    keywords are used: the Work: block alone links the work."""

    def test_feature_pull_request_with_its_tasks_passes(self):
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY)
        self.assertEqual(code, 0, out)
        self.assertIn("work-check passed for PR #482", out)

    def test_exempt_pull_request(self):
        code, out = pr(FakeGitHub(), "no work block", number=266)
        self.assertEqual(code, 0)
        self.assertIn("is exempt", out)

    def test_report_only_before_enforcement(self):
        code, out = pr(FakeGitHub(), "no work block", enforcement=None)
        self.assertEqual(code, 0)
        self.assertIn("REPORT ONLY", out)
        self.assertIn("has no \"Work:\" block", out)

    def test_work_block_lines(self):
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY.replace("- #411 completes", "- #411 fixes"))
        self.assertEqual(code, 1)
        self.assertIn('Work: line "#411 fixes" must read "- #<issue> completes" or "- #<issue> contributes"', out)

    def test_issue_that_does_not_exist(self):
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY.replace("- #411 completes", "- #4100 completes"))
        self.assertEqual(code, 1)
        self.assertIn('- Work: line "#4100 completes" names an issue that does not exist. Correct the number.', out)

    def test_issue_without_type_and_failing_rules(self):
        feature, task = feature_and_task()
        task["issueType"] = None
        code, out = pr(FakeGitHub(feature, task), GOOD_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#411: the issue has no work type.", out)

    def test_task_without_parent_and_summary(self):
        feature, task = feature_and_task()
        task["parent"] = None
        task["body"] = body(TASK.replace("summary: Save the order of the open tabs so they can be restored.\n", ""))
        code, out = pr(FakeGitHub(feature, task), GOOD_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#411 (Task) has no parent Feature.", out)
        self.assertIn("#411 has no public summary. Add \"summary:\" to its denice-work block and approve it.", out)

    def test_unapproved_issue(self):
        feature, task = feature_and_task(approve_task=False)
        code, out = pr(FakeGitHub(feature, task), GOOD_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#411: the public text has no approval.", out)

    def test_requirement_name_not_in_the_issue(self):
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY.replace("tabs-r1 tabs-r3", "tabs-r1 tabs-r9"))
        self.assertEqual(code, 1)
        self.assertIn("names tabs-r9, which is not one of #410's requirements", out)

    def test_separate_task_pull_request(self):
        body_ = GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n", "")
        feature, task = feature_and_task()
        code, out = pr(FakeGitHub(feature, task), body_)
        self.assertEqual(code, 1)
        self.assertIn("#411 is a Task delivered in its own pull request, and #411 has no approval of a separate Task "
                      "pull request from a human developer dated before the pull request opened.", out)
        feature, task = feature_and_task()
        self.assertEqual(pr(FakeGitHub(feature, task_pr_comments(task, "2026-12-21T09:00:00Z")), body_)[0], 0)
        feature, task = feature_and_task()
        code, out = pr(FakeGitHub(feature, task_pr_comments(task, "2026-12-23T09:00:00Z")), body_)
        self.assertIn("was posted after the pull request opened", out)
        feature, task = feature_and_task()
        code, out = pr(FakeGitHub(feature, task_pr_comments(task, "2026-12-21T09:00:00Z", request_for=412)), body_)
        self.assertEqual(code, 1, "an approval of another Task's request never covers this one")

    def test_task_included_in_its_completed_feature_needs_no_separate_approval(self):
        self.assertEqual(pr(FakeGitHub(*feature_and_task()), GOOD_BODY)[0], 0)

    def test_completed_feature_needs_every_task(self):
        body_ = GOOD_BODY.replace("- #411 completes\n", "")
        code, out = pr(FakeGitHub(*feature_and_task()), body_)
        self.assertEqual(code, 1)
        self.assertIn("#410: this pull request completes the Feature, but its Task #411 is neither completed by this "
                      "pull request nor already completed on working.", out)
        # A manual close proves nothing; CI's completion record from a CI push run on working does.
        self.assertEqual(pr(FakeGitHub(*feature_and_task("CLOSED", "COMPLETED")), body_)[0], 1)
        feature, task = feature_and_task()
        ci_record(task, "/denice completed #411\ncommit abc1234  run 51234567890  attempt 1")
        self.assertEqual(pr(FakeGitHub(feature, task), body_)[0], 0)
        foreign = FakeGitHub(feature, task)
        foreign.foreign_runs.add(51234567890)
        self.assertEqual(pr(foreign, body_)[0], 1, "a record naming another workflow's run proves nothing")
        feature, task = feature_and_task()
        ci_record(task, "/denice completed #411\ncommit abc1234  run 51234567890  attempt 1", edited=True)
        self.assertEqual(pr(FakeGitHub(feature, task), body_)[0], 1, "an edited record proves nothing")
        # A cancelled Task is not required.
        self.assertEqual(pr(FakeGitHub(*feature_and_task("CLOSED", "NOT_PLANNED")), body_)[0], 1,
                         "closed as not planned without an approved cancellation reason is still required")

    def test_an_issue_github_cannot_return_stops_the_check(self):
        github = FakeGitHub(*feature_and_task())
        github.unreadable.add(411)
        code, out = pr(github, GOOD_BODY)
        self.assertEqual(code, 2)
        self.assertIn("could not read #411 from GitHub", out)

    def test_a_fix_into_main_must_name_a_bug_or_feature(self):
        feature, task = feature_and_task()
        only_task = GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n", "")
        task_pr_comments(task, "2026-12-22T08:00:00Z")
        code, out = pr(FakeGitHub(feature, task), only_task, base="origin/main")
        self.assertEqual(code, 1)
        self.assertIn("A fix straight into main must name a Bug or a Feature in its Work: block.", out)
        self.assertEqual(pr(FakeGitHub(*feature_and_task()), GOOD_BODY, base="origin/main")[0], 0)

    def test_impact_and_verification_are_required(self):
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY.replace("Impact:", "Effect:"))
        self.assertEqual(code, 1)
        self.assertIn('needs an "Impact:" line', out)


# An urgent fix into main: a pull request naming a Bug, which completes it.
URGENT_BODY = """Start the Windows ARM64 installer again

Work:
- #450 completes

Impact: The Windows ARM64 installer starts and installs Denice.
Verification: The release-proof job runs the installer on win-arm64; it exits 0.
"""


def urgent_bug(approve=True):
    raw = node(450, "Bug", BUG, work_approval="Approved")
    return approved(raw) if approve else raw


def urgent_fix(body_=URGENT_BODY, nodes=None, setup=None):
    """validate.py arrival --kind urgent-fix on pull request #490 merged into main as the merge queue merges it: from a branch made
    on main's tip, its head approved by the developer, work-check passed on that head, a merge-queue CI run of main
    passed on the merge, and GitHub recording the push of the merge from main's previous tip. `setup(github, history,
    head, sha)` changes any of that first. Returns (exit code, output)."""
    github = FakeGitHub(*(nodes if nodes is not None else (urgent_bug(),)))
    with History() as history:
        before = history.tip("main")
        head = history.head(before, "the fix")
        sha = history.merge("main", head, merged(490, body_, base="main"))
        github.commits = history.commits
        github.details[490] = {"number": 490, "merged": True, "merge_commit_sha": sha, "body": body_, "created_at": OPENED,
                               "base": {"ref": "main"}, "head": {"sha": head, "repo": {"full_name": "denice-aios/denice"}}}
        github.review_list[490] = [{"user": {"login": DEVELOPER}, "state": "APPROVED", "commit_id": head}]
        github.queue_passed.add(("main", sha))
        github.pushes[("main", sha)] = {"activity_type": "merge_queue_merge", "before": before, "after": sha}
        if setup:
            setup(github, history, head, sha)
        enforcement, read_file = rules(enforcement=None)
        with history.published(), enforcement, read_file:
            return run(github, "arrival", "--branch", "main", "--sha", sha, "--kind", "urgent-fix")


class UrgentFix(unittest.TestCase):
    """The emergency's eligibility (validate.py arrival --kind urgent-fix): positive evidence of every point, failing closed. Before
    enforcement starts (no eng/work/enforcement.json, as here) the work check only reports, so its green result is never
    taken as evidence: the rules are applied here, and any problem refuses."""

    def refused(self, why, expected, **case):
        code, out = urgent_fix(**case)
        self.assertNotEqual(code, 0, f"{why}: {out}")
        self.assertIn("not shown to be urgent-fix" if code == 1 else "", out, why)
        self.assertIn(expected, out, why)

    def test_an_approved_queue_tested_fix_naming_a_valid_bug_is_eligible(self):
        code, out = urgent_fix()
        self.assertEqual(code, 0, out)
        self.assertIn("shown to be urgent-fix", out)

    def test_a_green_report_only_work_check_is_no_evidence(self):
        # work-check passed on the head (report only), but the Work: line names a requirement #450 does not have.
        self.refused("a problem the report-only work check let through", "which is not one of #450's requirements",
                     body_=URGENT_BODY.replace("- #450 completes", "- #450 completes  tabs-r1"))

    def test_a_missing_work_check_refuses(self):
        self.refused("no work-check on the head", "no work-check succeeded on its head",
                     setup=lambda github, history, head, sha: github.unchecked.add(head))

    def test_a_pull_request_without_a_work_block_refuses(self):
        self.refused("no Work: block", 'has no "Work:" block', body_="Start the installer again.\n")

    def test_a_work_block_naming_only_a_task_refuses(self):
        feature, task = feature_and_task()
        task_pr_comments(task, "2026-12-22T08:00:00Z")
        self.refused("only a Task", "A fix straight into main must name a Bug or a Feature in its Work: block.",
                     body_=URGENT_BODY.replace("- #450 completes", "- #411 completes"), nodes=(feature, task))

    def test_a_bug_that_does_not_exist_or_does_not_validate_refuses(self):
        self.refused("a Bug that does not exist", "names an issue that does not exist",
                     body_=URGENT_BODY.replace("#450", "#4500"))
        self.refused("an unapproved Bug", "#450: the public text has no approval.", nodes=(urgent_bug(approve=False),))

    def test_approvals_on_another_head_refuse(self):
        def elsewhere(github, history, head, sha):
            github.review_list[490] = [{"user": {"login": DEVELOPER}, "state": "APPROVED", "commit_id": "f" * 40}]
        self.refused("approved on another head", "0 approving review(s) on its head", setup=elsewhere)

    def test_a_later_request_for_changes_withdraws_an_approval(self):
        def withdrawn(github, history, head, sha):
            github.review_list[490].append({"user": {"login": DEVELOPER}, "state": "CHANGES_REQUESTED", "commit_id": head})
        self.refused("approval withdrawn", "0 approving review(s) on its head", setup=withdrawn)

    def test_main_s_required_approvals_count(self):
        def two(github, history, head, sha):
            github.approvals_required = 2
        self.refused("one approval of two", "1 approving review(s) on its head", setup=two)

    def test_unreadable_rules_refuse(self):
        def unreadable(github, history, head, sha):
            github.approvals_required = validate.Unreadable("could not read main's rules from GitHub: HTTP 403")
        code, out = urgent_fix(setup=unreadable)
        self.assertEqual(code, 2, out)
        self.assertIn("could not read main's rules", out)

    def test_no_merge_queue_run_refuses(self):
        self.refused("no queue run", "no successful merge-queue CI run of main tested",
                     setup=lambda github, history, head, sha: github.queue_passed.clear())

    def test_main_s_history_must_be_the_recorded_push_from_the_previous_tip(self):
        def forced(github, history, head, sha):
            github.pushes[("main", sha)]["activity_type"] = "force_push"
        self.refused("a force push", "was force-pushed to main", setup=forced)
        def unrecorded(github, history, head, sha):
            github.pushes.clear()
        self.refused("no recorded push", "GitHub records no push of", setup=unrecorded)
        def moved(github, history, head, sha):
            github.pushes[("main", sha)]["before"] = "e" * 40
        self.refused("another previous tip", "the merge's first parent", setup=moved)
        def behind(github, history, head, sha):
            history.git("checkout", "-q", "main")
            history.commit("a later push to main")
        self.refused("not main's tip", "is not main's tip", setup=behind)

    def test_the_merge_must_be_the_pull_request_s_own(self):
        def other_merge(github, history, head, sha):
            github.details[490]["merge_commit_sha"] = "d" * 40
        self.refused("another merge commit", "is not this repository's change merged into main", setup=other_merge)
        def fork(github, history, head, sha):
            github.details[490]["head"]["repo"]["full_name"] = "someone/denice"
        self.refused("a fork's head", "is not this repository's change merged into main", setup=fork)

    def test_a_promotion_is_no_urgent_fix(self):
        def promotion(github, history, head, sha):
            # The head was made on dev: the merge brings a promotion.
            history.git("update-ref", "refs/heads/dev", head)
        self.refused("a promotion", "a promotion or back-merge, not an urgent fix", setup=promotion)


def arrival(kind, branch, make):
    """validate.py arrival for a merge into `branch` made by make(history) -> (pull request head, the branch's tip
    before), merged as pull request #491 as the queue merges, with GitHub recording its push. Returns (code, output)."""
    github = FakeGitHub()
    with History() as history:
        head, before = make(history)
        sha = history.merge(branch, head, merged(491, "", base=branch))
        github.commits = history.commits
        github.details[491] = {"number": 491, "merged": True, "merge_commit_sha": sha, "body": "", "created_at": OPENED,
                               "base": {"ref": branch}, "head": {"sha": head, "repo": {"full_name": "denice-aios/denice"}}}
        github.pushes[(branch, sha)] = {"activity_type": "merge_queue_merge", "before": before, "after": sha}
        # The rules are the trusted checkout's own (this tree's eng/work), as the release-number job reads them, never the
        # pushed commit's.
        with history.published(), patch.object(validate, "read_file",
                                               side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            return run(github, "arrival", "--branch", branch, "--sha", sha, "--kind", kind)


def promoted_dev(history):
    """dev's tip, made on dev, and main's tip: the head and base of a promotion into main."""
    history.git("checkout", "-q", "dev")
    return history.commit("a change promoted to dev"), history.tip("main")


def back_merge(history):
    """A back-merge of main into dev (main's tip first merged by a change made on main, then dev's tip with it), as
    eng/backmerge.sh makes it: the head and base of its pull request into dev."""
    fix = history.head(history.tip("main"), "the fix")
    history.merge("main", fix, merged(490, URGENT_BODY, base="main"))
    dev = history.tip("dev")
    tree = history.git("merge-tree", "--write-tree", dev, history.tip("main")).splitlines()[0]
    return history.git("commit-tree", tree, "-p", dev, "-p", history.tip("main"), "-m", "Back-merge main into dev"), dev


class Arrivals(unittest.TestCase):
    """validate.py arrival for the pushes the release-number workflow takes no number for: a promotion and a
    back-merge are shown as such from GitHub's evidence and git, never because an urgent fix's check refused them."""

    def test_a_promotion_merged_by_the_queue_is_shown(self):
        code, out = arrival("promotion", "main", promoted_dev)
        self.assertEqual(code, 0, out)
        self.assertIn("shown to be promotion", out)

    def test_the_queue_run_a_promotion_or_urgent_fix_needs_is_awaited_while_it_still_runs(self):
        """Reader.queue_run_passed, which a promotion's receipt and an urgent fix need: the branch's one queue run of the
        commit still running is read again, 30 seconds apart, until it finishes; anything else answers at once."""
        sha = "5" * 40
        def run(**fields):
            return {"id": QUEUE_RUN, "path": validate.CI_WORKFLOW, "event": "merge_group", "head_sha": sha,
                    "head_branch": "gh-readonly-queue/fast/pr-500-" + "6" * 40, "status": "completed",
                    "conclusion": "success", "run_attempt": 1, **fields}
        running = {"status": "in_progress", "conclusion": None}
        for shapes, passed, reads, pauses in (
                ([[run()]], True, 1, 0),
                ([[run(**running)], [run(**running)], [run()]], True, 3, 2),
                ([[run(**running)], [run(conclusion="failure")]], False, 2, 1),
                ([[run(**running)]], False, validate.QUEUE_RUN_READS, validate.QUEUE_RUN_READS - 1),
                ([[run(conclusion="cancelled")]], False, 1, 0),
                ([[run(**running, head_branch="gh-readonly-queue/dev/pr-500-" + "6" * 40)]], False, 1, 0),
                ([[run(**running), run(**running, id=QUEUE_RUN + 1)]], False, 1, 0),
                ([[run(**running)], [run(id=QUEUE_RUN + 1)]], False, 2, 1),
                ([[]], False, 1, 0)):
            with self.subTest(shapes=shapes), patch.object(validate, "_pause") as pause:
                github, read = FakeGitHub(), []
                def queue_runs(asked):
                    read.append(asked)
                    return shapes[min(len(read), len(shapes)) - 1]
                github.queue_runs = queue_runs
                self.assertEqual(validate.Reader.queue_run_passed(github, "fast", sha), passed)
                self.assertEqual((read, pause.call_count), ([sha] * reads, pauses))
                self.assertTrue(all(args == call(validate.QUEUE_RUN_PAUSE) for args in pause.call_args_list))

    def test_a_promotion_looking_push_that_github_does_not_show_is_refused(self):
        def moved_before(history):
            head, _ = promoted_dev(history)
            return head, "e" * 40
        code, out = arrival("promotion", "main", moved_before)
        self.assertEqual(code, 1, out)
        self.assertIn("the merge's first parent", out)
        code, out = arrival("promotion", "main", lambda history: (history.head(history.tip("main"), "not dev's"),
                                                                     history.tip("main")))
        self.assertEqual(code, 1, out)
        self.assertIn("is not dev's, promoted to main", out)

    def test_a_back_merge_merged_by_the_queue_is_shown(self):
        code, out = arrival("sync", "dev", back_merge)
        self.assertEqual(code, 0, out)
        self.assertIn("shown to be sync", out)
        code, out = arrival("sync", "dev", lambda history: (history.head(history.tip("dev"), "a change"), history.tip("dev")))
        self.assertEqual(code, 1, out)
        self.assertIn("no back-merge into dev", out)

    def test_a_landed_promotion_followed_by_later_pushes_is_shown_from_all_of_its_evidence(self):
        code, out, github = landed("promotion", "main", promoted_dev, later=promoted_again)
        self.assertEqual(code, 0, out)
        self.assertIn("shown to be promotion", out)
        self.assertEqual([read[2] for read in github.push_reads], [True], "the push is looked for in all of GitHub's activity")
        code, out, _ = landed("promotion", "main", promoted_dev, later=promoted_again, flag=False)
        self.assertEqual(code, 1, out)
        self.assertIn("is not main's tip", out)

    def test_a_landed_promotion_needs_its_merge_queue_run_its_push_and_the_branch_s_history(self):
        code, out, _ = landed("promotion", "main", promoted_dev, later=promoted_again, queued=False)
        self.assertEqual(code, 1, out)
        self.assertIn("no successful merge-queue CI run of main tested", out)
        code, out, _ = landed("promotion", "main", promoted_dev, push="force_push")
        self.assertEqual(code, 1, out)
        self.assertIn("was force-pushed to main", out)

        def rewritten(history, sha):
            history.git("checkout", "-q", "main")
            history.git("reset", "-q", "--hard", f"{sha}^1")
            history.commit("main rewritten without the merge")
        code, out, _ = landed("promotion", "main", promoted_dev, later=rewritten)
        self.assertEqual(code, 1, out)
        self.assertIn("is not on main's first-parent line", out)

    def test_only_a_promotion_is_checked_as_landed_history(self):
        code, out, github = landed("sync", "dev", back_merge)
        self.assertEqual(code, 1, out)
        self.assertIn("only a promotion's receipt is checked as landed history; sync is checked as dev's tip", out)
        self.assertEqual(github.push_reads, [])
        code, out, _ = landed("urgent-fix", "main", lambda history: (history.head(history.tip("main"), "a fix"),
                                                                       history.tip("main")))
        self.assertEqual(code, 1, out)
        self.assertIn("urgent-fix is checked as main's tip", out)

    def test_an_urgent_fix_goes_only_into_main(self):
        code, out = arrival("urgent-fix", "dev", lambda history: (history.head(history.tip("dev"), "a fix"), history.tip("dev")))
        self.assertEqual(code, 1, out)
        self.assertIn("an urgent fix merges straight into main, not dev", out)


def landed(kind, branch, make, later=None, queued=True, push="merge_queue_merge", flag=True):
    """validate.py arrival [--landed] for a merge into `branch` made as arrival() makes it, the merge-queue run of the
    branch that tested it succeeding when `queued`, and then later(history, sha) run on the branch (later pushes, or
    a history the merge is no longer on). Returns (code, output, the GitHub fake)."""
    github = FakeGitHub()
    with History() as history:
        head, before = make(history)
        sha = history.merge(branch, head, merged(491, "", base=branch))
        github.details[491] = {"number": 491, "merged": True, "merge_commit_sha": sha, "body": "", "created_at": OPENED,
                               "base": {"ref": branch}, "head": {"sha": head, "repo": {"full_name": "denice-aios/denice"}}}
        github.pushes[(branch, sha)] = {"activity_type": push, "before": before, "after": sha}
        if queued:
            github.queue_passed.add((branch, sha))
        if later:
            later(history, sha)
        github.commits = history.commits
        with history.published(), patch.object(validate, "read_file",
                                               side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            code, out = run(github, "arrival", "--branch", branch, "--sha", sha, "--kind", kind, *(["--landed"] if flag else []))
    return code, out, github


def promoted_again(history, sha):
    """A later promotion into main on top of the merge: the merge is no longer main's tip."""
    history.git("checkout", "-q", "dev")
    head = history.commit("a later change promoted to dev")
    history.merge("main", head, merged(492, "", base="main"))


def merged(number, body_, merged_at="2026-12-23T09:00:00Z", head="x", base="working"):
    return validate.pull(number, body_, "2026-12-22T09:00:00Z", merged_at, head, base, f"head-{number}")


class History:
    """A real repository with the protected branches as origin/<branch>, its merges made as GitHub's merge queue makes
    them (the base first, the pull request's head second), and the pull requests GitHub's commits/{sha}/pulls returns
    for each merge commit: the merged pull request whose merge commit it is, and nothing for a pull request's head
    (GitHub does not return a promotion for the working commit it promotes). Branches are named x."""

    def __init__(self):
        self.root = tempfile.mkdtemp()
        self.commits = {}
        self.git("init", "-q", "-b", "working")
        self.base = self.commit("base")
        for branch in validate.PROTECTED_BRANCHES[1:]:
            self.git("branch", branch)

    def git(self, *args, answers=(0,)):
        """Runs git in the repository as the test's own author and committer, failing on an exit code outside
        `answers` (a merge expected to conflict passes (0, 1))."""
        env = dict(os.environ, GIT_AUTHOR_NAME="t", GIT_AUTHOR_EMAIL="t@example.com", GIT_COMMITTER_NAME="t",
                   GIT_COMMITTER_EMAIL="t@example.com")
        done = subprocess.run(["git", "-C", self.root, *args], capture_output=True, text=True, env=env)
        if done.returncode not in answers:
            raise subprocess.CalledProcessError(done.returncode, done.args, done.stdout, done.stderr)
        return done.stdout.strip()

    def commit(self, message):
        self.git("commit", "-q", "--allow-empty", "-m", message)
        return self.git("rev-parse", "HEAD")

    def head(self, start, message):
        """A pull request's head: a new commit on top of `start`, on a branch named x."""
        self.git("checkout", "-q", "--detach", start)
        return self.commit(message)

    def merge(self, branch, head, pr):
        """Merges a pull request's head into the branch; returns the merge commit."""
        self.git("checkout", "-q", branch)
        self.git("merge", "-q", "--no-ff", "-m", f"Merge pull request #{pr['number']}", head)
        merge = self.git("rev-parse", "HEAD")
        self.commits[merge] = [{**pr, "head_sha": head, "base": branch}]
        return merge

    def tip(self, branch):
        return self.git("rev-parse", branch)

    def github(self, *nodes):
        github = FakeGitHub(*nodes)
        github.commits = self.commits
        return github

    @contextlib.contextmanager
    def published(self):
        """The branches as a CI checkout sees them (origin/<branch>), with the validator reading this repository."""
        for branch in validate.PROTECTED_BRANCHES:
            self.git("update-ref", f"refs/remotes/origin/{branch}", self.tip(branch))
        validate.first_parent_line.cache_clear()
        with patch.object(validate.workitem, "ROOT", Path(self.root)):
            yield
        validate.first_parent_line.cache_clear()

    def __enter__(self):
        return self

    def __exit__(self, *failure):
        shutil.rmtree(self.root)


def rules(enforcement={"start": "2026-12-01T00:00:00Z", "exempt-prs": [266]}):
    """The rule files from this folder, with the given enforcement."""
    return (patch.object(validate, "read_enforcement", return_value=enforcement),
            patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")))


def working_with(history, *pulls):
    """Merges each pull request into working, each from its own head on working's tip; returns the heads."""
    heads = []
    for pr in pulls:
        heads.append(history.head(history.tip("working"), f"change for #{pr['number']}"))
        history.merge("working", heads[-1], pr)
    return heads


# A one-crate Rust workspace whose library tests check a listed requirement (tabs-r1), an unknown one (tabs-r9), one #410
# retired (tabs-r2) and a malformed name, as eng/rust-test-monikers.py reads them.
RUST_TESTS = """#[cfg(test)]
mod tests {
    /// Checks: tabs-r1
    #[test]
    fn restores() {}

    /// Checks: tabs-r9
    /// Checks: tabs-r2
    #[test]
    fn keeps_order() {}

    /// Checks: Tabs_R3
    #[test]
    fn duplicates() {}
}
"""
RETIRED_R2 = TABS + "retired:\n  - id: tabs-r2\n    text: Restore the window size.\n"


# check_test_monikers as work-check calls it, before setUpModule points every other test at a Rust workspace with no
# member: no test of this file depends on the repository's own Rust tests.
CHECK_TEST_MONIKERS = validate.check_test_monikers


def setUpModule():
    no_rust_tests = Path(tempfile.mkdtemp())
    unittest.addModuleCleanup(shutil.rmtree, no_rust_tests)
    (no_rust_tests / "Cargo.toml").write_text("[workspace]\nmembers = []\n")
    patcher = patch.object(validate, "check_test_monikers", functools.partial(CHECK_TEST_MONIKERS, rust=no_rust_tests))
    patcher.start()
    unittest.addModuleCleanup(patcher.stop)


def rust_workspace(root, lib=RUST_TESTS):
    """rust/ under the checkout `root`: the workspace denice-core, its library's source `lib`."""
    crate = Path(root) / "rust" / "crates" / "denice-core"
    (crate / "src").mkdir(parents=True)
    (Path(root) / "rust" / "Cargo.toml").write_text('[workspace]\nmembers = ["crates/denice-core"]\n')
    (crate / "Cargo.toml").write_text('[package]\nname = "denice-core"\nversion = "0.0.0"\n')
    (crate / "src" / "lib.rs").write_text(lib)


class TestMonikers(unittest.TestCase):
    """Work-check refuses a Rust test whose `/// Checks:` line names a requirement no issue lists, a retired one or no
    valid moniker, naming the test, its binary, file and line; on a pull request (an exempt one too) and on a push."""

    WHERE = "Rust test tests::{test} (test binary denice-core, rust/crates/denice-core/src/lib.rs line {line})"
    EXPECTED = [
        WHERE.format(test="duplicates", line=12) + ' checks "Tabs_R3", which is not a valid moniker. Use lower-case '
        "letters, digits and hyphens ending in -r<number>, e.g. tabs-r3.",
        WHERE.format(test="keeps_order", line=7) + " checks tabs-r9, which no issue lists as a requirement. Check an "
        "existing requirement's moniker, or add the requirement to its issue first.",
        WHERE.format(test="keeps_order", line=8) + " checks tabs-r2, which was retired in #410 and can never be reused. "
        "Check the requirement that replaced it."]

    @staticmethod
    def feature():
        return approved(node(410, "Feature", RETIRED_R2, children=[(411, "Task")], work_approval="Approved"))

    def owner(self):
        """The names the issues hold, as work-check reads them (requirement_owners over every issue)."""
        return validate.requirement_owners(FakeGitHub(self.feature()), test_workitem.PEOPLE)[0]

    def test_each_unknown_retired_or_malformed_moniker_is_refused_with_where_the_test_is(self):
        with tempfile.TemporaryDirectory() as root:
            rust_workspace(root)
            self.assertEqual(CHECK_TEST_MONIKERS(self.owner(), Path(root) / "rust"), self.EXPECTED)

    def test_listed_requirements_pass_and_a_checkout_without_rust_has_none_to_check(self):
        with tempfile.TemporaryDirectory() as root:
            self.assertEqual(CHECK_TEST_MONIKERS(self.owner(), Path(root) / "rust"), [])
            rust_workspace(root, RUST_TESTS[:RUST_TESTS.index("\n\n    /// Checks: tabs-r9")] + "\n}\n")
            self.assertEqual(CHECK_TEST_MONIKERS(self.owner(), Path(root) / "rust"), [])

    def test_the_checkout_s_rust_folder_is_the_default(self):
        with tempfile.TemporaryDirectory() as root:
            rust_workspace(root)
            with patch.object(validate.workitem, "ROOT", Path(root)):
                self.assertEqual(CHECK_TEST_MONIKERS(self.owner()), self.EXPECTED)

    def test_an_unreadable_module_is_a_problem_not_a_skipped_test(self):
        with tempfile.TemporaryDirectory() as root:
            rust_workspace(root, "mod missing;\n")
            problems = CHECK_TEST_MONIKERS(self.owner(), Path(root) / "rust")
        self.assertEqual(len(problems), 1, problems)
        self.assertTrue(problems[0].startswith("The Rust tests' Checks lines cannot all be read: "), problems)

    def test_an_exempt_pull_request_is_still_refused(self):
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        def setup(github, history, head):
            rust_workspace(history.root)
            # Work-check's own call, reading this checkout's rust/ (History.published makes it the checkout).
            self.enterContext(patch.object(validate, "check_test_monikers", CHECK_TEST_MONIKERS))
        code, out = pr(FakeGitHub(self.feature(), task), "no work block", number=266, setup=setup)
        self.assertEqual(code, 1, out)
        self.assertIn("is exempt", out)
        for problem in self.EXPECTED:
            self.assertIn(f"- {problem}", out)

    def test_a_push_is_refused(self):
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        with History() as history:
            before = history.tip("working")
            working_with(history, merged(482, GOOD_BODY))
            rust_workspace(history.root)
            github = history.github(self.feature(), task)
            with history.published(), rules()[0], rules()[1], \
                    patch.object(validate, "check_test_monikers", CHECK_TEST_MONIKERS):
                code, out = run(github, "range", "--base-sha", before, "--head-sha", history.tip("working"),
                                "--base", "origin/working", "--branch", "working")
        self.assertEqual(code, 1, out)
        self.assertIn("brought: PR #482 completes #410", out)
        for problem in self.EXPECTED:
            self.assertIn(f"- {problem}", out)

    def test_the_record_lists_every_name_the_issues_hold(self):
        """work.json keeps requirement_names: every issue's active and retired names with the issue that keeps it, the
        map the ledger checks C# monikers against; ci-record copies none of it."""
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        with tempfile.TemporaryDirectory() as folder:
            record = Path(folder) / "work.json"
            with History() as history:
                github = FakeGitHub(self.feature(), task)
                head = carry_change(history, github, 266, history.tip("working"))
                github.pulls[266] = {"number": 266, "body": "no work block", "createdAt": OPENED, "baseRefName": "working",
                                     "headRefName": "x", "baseRefOid": history.tip("working"), "headRefOid": head}
                with history.published(), rules()[0], rules()[1]:
                    code, out = run(github, "pr", "--number", "266", "--base", "origin/working", "--record", str(record))
            written = json.loads(record.read_text())
        self.assertEqual(code, 0, out)
        self.assertEqual(written["requirement_names"], {"tabs-r1": {"issue": 410, "kind": "active"},
                                                        "tabs-r2": {"issue": 410, "kind": "retired"},
                                                        "tabs-r3": {"issue": 410, "kind": "active"}})

    DOWNLOAD = "https://github.com/denice-aios/denice/releases/download"

    RELEASES = [  # GitHub's release list: two versions with their release records and bundles, and the release list
        {"tag_name": "0.2.104-internal", "assets": [
            {"id": 71, "name": "release-record.json",
             "browser_download_url": f"{DOWNLOAD}/0.2.104-internal/release-record.json"},
            {"id": 81, "name": "release-record.json.cosign.bundle",
             "browser_download_url": f"{DOWNLOAD}/0.2.104-internal/release-record.json.cosign.bundle"},
            {"id": 73, "name": "denice-v0.2.104-linux-x64.zip",
             "browser_download_url": f"{DOWNLOAD}/0.2.104-internal/denice-v0.2.104-linux-x64.zip"}]},
        {"tag_name": "release-list", "assets": [
            {"id": 74, "name": "releases.json", "browser_download_url": f"{DOWNLOAD}/release-list/releases.json"}]},
        {"tag_name": "0.2.100-internal", "assets": [
            {"id": 72, "name": "release-record.json",
             "browser_download_url": f"{DOWNLOAD}/0.2.100-internal/release-record.json"},
            {"id": 82, "name": "release-record.json.cosign.bundle",
             "browser_download_url": f"{DOWNLOAD}/0.2.100-internal/release-record.json.cosign.bundle"}]}]
    TAGS = {"0.2.104-internal": 71, "0.2.100-internal": 72, "0.2.105": 75, "nightly-1": 76}
    RECORDS = {
        71: {"build": {"commit": "a" * 40, "run": 1, "attempt": 1},
             "delivered": [{"issue": 410, "type": "Feature", "requirements": [
                 {"id": "tabs-r1", "text": "Reopen every tab."}, {"id": "tabs-r3", "text": "Keep duplicates."}]}],
             "history": [{"issue": 411, "type": "Task", "parent": 410}]},
        72: {"build": {"commit": "b" * 40, "run": 2, "attempt": 1},
             "delivered": [{"issue": 405, "type": "Bug", "requirements": [{"id": "gone-r1", "text": "Gone."}]},
                           {"issue": 410, "type": "Feature", "requirements": [{"id": "tabs-r1", "text": "Reopen."}]}]}}

    def released(self, records, releases=None, refuse=()):
        """GitHub.released_requirements with the release list, the asset downloads and cosign answered as they answer:
        each bundle (asset 8x) is the record 7x's, and cosign refuses the records in `refuse`. (The result of two
        calls, the gh calls made, the cosign calls made as (record, identity arguments).)"""
        calls, signed = [], []

        def fake(args, capture_output, text=False):
            if args[0] == "curl":
                calls.append(args)
                tag, name = args[-1].removeprefix(self.DOWNLOAD + "/").split("/")
                record = records[self.TAGS[tag]]
                body = record if name == "release-record.json" else {"bundle-of": tag}
                return subprocess.CompletedProcess(args, 0, json.dumps(body).encode(), b"")
            if args[0] == "cosign":
                record = json.loads(Path(args[-1]).read_text())
                signed.append((record["build"]["commit"], args[4:-1]))
                # A record may name the identity its certificate carries ("signer"): cosign refuses it when the
                # identity pattern it was given does not match.
                identity = args[args.index("--certificate-identity-regexp") + 1]
                mismatch = "signer" in record and not re.search(identity, record["signer"])
                code = 1 if record["build"]["commit"] in refuse or mismatch else 0
                return subprocess.CompletedProcess(args, code, "" if code == 0 else "", "Verified OK" if code == 0
                                                   else "Error: none of the expected identities matched")
            calls.append(args)
            path = args[-1].split("/", 3)[3]
            assert path == "releases?per_page=100&page=1", f"no other API call: {args}"
            return subprocess.CompletedProcess(args, 0, json.dumps(releases or self.RELEASES), "")
        with patch.object(validate.subprocess, "run", side_effect=fake):
            github = validate.GitHub()
            return (github.released_requirements(), github.released_requirements()), calls, signed

    def test_the_release_records_are_read_and_verified_once_per_run(self):
        (first, again), calls, signed = self.released(self.RECORDS)
        self.assertEqual(first, ({410: ["tabs-r1", "tabs-r3"], 405: ["gone-r1"]}, []))
        self.assertIs(again, first)
        self.assertEqual([call[:2] for call in calls if call[0] == "gh"], [["gh", "api"]],
                         "one API call, the release list's one page: no API call per record")
        self.assertEqual([call[-1] for call in calls if call[0] == "curl"],
                         [f"{self.DOWNLOAD}/{tag}/{name}" for tag in ("0.2.104-internal", "0.2.100-internal")
                          for name in ("release-record.json", "release-record.json.cosign.bundle")],
                         "each record and its bundle from its published download address, no token")
        pattern = r"^https://github\.com/denice-aios/denice/\.github/workflows/ci\.yml@refs/heads/fast$"
        self.assertEqual(signed, [(commit, ["--certificate-identity-regexp", pattern, "--certificate-oidc-issuer",
                                            "https://token.actions.githubusercontent.com",
                                            "--certificate-github-workflow-sha", commit])
                                  for commit in ("a" * 40, "b" * 40)],
                         "the identity src/Denice.Updates/ReleaseSignature.cs names, at the record's own build commit")

    def test_a_record_listing_every_published_file_reserves_the_same_names(self):
        """A release record lists by hash every file its release publishes (eng/work/release.py target_entry, INSTALL,
        certificate_entries): each install zip with its .sha256, a Windows target's setup .exe with its .sha256 and
        cosign bundle, install.sh and each test certificate with its trust script. The record's names are read from its
        delivered list alone, so those sections change nothing."""
        listed = lambda name: {"asset": name, "sha256": "e" * 64}
        published = {
            "targets": {"linux-x64": {**listed("denice-v0.2.104-linux-x64.zip"),
                                      "checksum": listed("denice-v0.2.104-linux-x64.zip.sha256")},
                        "win-x64": {**listed("denice-v0.2.104-win-x64.zip"),
                                    "checksum": listed("denice-v0.2.104-win-x64.zip.sha256"),
                                    "setup": {**listed("denice-setup-v0.2.104-win-x64.exe"),
                                              "checksum": listed("denice-setup-v0.2.104-win-x64.exe.sha256"),
                                              "bundle": listed("denice-setup-v0.2.104-win-x64.exe.cosign.bundle")}}},
            "install": listed("install.sh"),
            "test_certificates": {"macos": {**listed("denice-macos-public.cer"), "trust": listed("trust-cert.sh")},
                                  "windows": {**listed("denice-windows-public.cer"),
                                              "trust": listed("trust-cert.ps1")}}}
        records = {number: {**record, **published} for number, record in self.RECORDS.items()}
        (found, _), _, signed = self.released(records)
        self.assertEqual(found, ({410: ["tabs-r1", "tabs-r3"], 405: ["gone-r1"]}, []))
        self.assertEqual([commit for commit, _ in signed], ["a" * 40, "b" * 40], "each record is still verified")

    def main_release(self, tag, signer):
        """The release list with one release, `tag`, whose record (asset 75 or 76) carries a certificate for `signer`."""
        asset = self.TAGS[tag]
        releases = [{"tag_name": tag, "assets": [
            {"id": asset, "name": "release-record.json", "browser_download_url": f"{self.DOWNLOAD}/{tag}/release-record.json"},
            {"id": asset + 10, "name": "release-record.json.cosign.bundle",
             "browser_download_url": f"{self.DOWNLOAD}/{tag}/release-record.json.cosign.bundle"}]}]
        record = {"build": {"commit": "c" * 40, "run": 3, "attempt": 1}, "signer": signer,
                  "delivered": [{"issue": 410, "type": "Feature", "requirements": [{"id": "tabs-r1", "text": "Reopen."}]}]}
        return self.released({asset: record}, releases=releases)

    def test_a_record_is_verified_for_its_own_tags_branch_only(self):
        workflow = "https://github.com/denice-aios/denice/.github/workflows/ci.yml@refs/heads/"
        (found, _), _, signed = self.main_release("0.2.105", workflow + "main")
        self.assertEqual(found, ({410: ["tabs-r1"]}, []))
        self.assertEqual(signed[0][1][:2], ["--certificate-identity-regexp", r"^https://github\.com/denice-aios/denice/"
                                            r"\.github/workflows/ci\.yml@refs/heads/main$"],
                         "a main tag's record is pinned to main's release workflow (release.TAG_FORMS)")
        (found, _), _, _ = self.main_release("0.2.105", workflow + "dev")
        self.assertEqual(found[0], {}, "a main tag's record signed from dev reserves nothing")
        self.assertEqual(found[1], ["release-record.json of release 0.2.105 does not verify (cosign verify-blob exit 1: "
                                    "Error: none of the expected identities matched), so the requirement names it "
                                    "delivered are not trusted."])

    def test_a_tag_of_no_release_form_is_a_problem(self):
        workflow = "https://github.com/denice-aios/denice/.github/workflows/ci.yml@refs/heads/"
        (found, _), _, signed = self.main_release("nightly-1", workflow + "main")
        self.assertEqual(signed, [], "no branch can have signed it, so cosign is not asked")
        self.assertEqual(found, ({}, ["release-record.json of release nightly-1 does not verify (its tag 'nightly-1' has "
                                      "no release tag form of fast, dev, main, so no branch can have signed it), so the "
                                      "requirement names it delivered are not trusted."]))

    def test_only_denice_s_reader_verifies_release_records(self):
        """Denice's reader still reads and verifies its release records and refuses one whose signature does not
        verify; another repository's reader reads no release and never reaches the signature check."""
        (found, _), _, signed = self.released(self.RECORDS, refuse=("b" * 40,))
        self.assertEqual([commit for commit, _ in signed], ["a" * 40, "b" * 40])
        self.assertEqual(found[0], {410: ["tabs-r1", "tabs-r3"]})
        self.assertTrue(found[1][0].startswith("release-record.json of release 0.2.100-internal does not verify"), found)
        with patch.object(validate.subprocess, "run", side_effect=AssertionError("no release is read")), \
                patch.object(validate, "verify_release_record", side_effect=AssertionError("no signature is checked")):
            self.assertEqual(validate.Reader(*EXAMPLE).released_requirements(), ({}, []))

    def test_a_record_that_does_not_verify_or_has_no_bundle_is_a_problem_and_reserves_nothing(self):
        (found, _), _, _ = self.released(self.RECORDS, refuse=("b" * 40,))
        self.assertEqual(found[0], {410: ["tabs-r1", "tabs-r3"]}, "0.2.100-internal's gone-r1 is not trusted")
        self.assertEqual(len(found[1]), 1, found[1])
        self.assertTrue(found[1][0].startswith("release-record.json of release 0.2.100-internal does not verify (cosign "
                                               "verify-blob exit 1: Error: none of the expected identities matched)"),
                        found[1])
        unbundled = [dict(self.RELEASES[0], assets=self.RELEASES[0]["assets"][:1])] + self.RELEASES[1:]
        (found, _), _, _ = self.released(self.RECORDS, releases=unbundled)
        self.assertEqual(found[0], {410: ["tabs-r1"], 405: ["gone-r1"]})
        self.assertEqual(found[1], ["release-record.json of release 0.2.104-internal has no "
                                    "release-record.json.cosign.bundle beside it, so the requirement names it delivered "
                                    "are not trusted."])
        (found, _), _, _ = self.released({**self.RECORDS, 72: {"delivered": []}})
        self.assertIn("names no build commit to check its signature against", found[1][0])

    def test_a_record_whose_download_address_is_outside_this_repository_is_not_read(self):
        elsewhere = [dict(self.RELEASES[0], assets=[dict(self.RELEASES[0]["assets"][0],
                                                         browser_download_url="https://example.com/release-record.json"),
                                                    *self.RELEASES[0]["assets"][1:]])]
        with self.assertRaisesRegex(validate.Unreadable, "has no download address in this repository's releases"):
            self.released(self.RECORDS, releases=elsewhere)

    def test_an_unreadable_release_record_fails_rather_than_free_its_names(self):
        with self.assertRaisesRegex(validate.Unreadable, "the release record of 0.2.100-internal has no readable "
                                                         "delivered list"):
            self.released({**self.RECORDS, 72: dict(self.RECORDS[72], delivered="not a list")})

    def test_a_record_that_does_not_verify_fails_every_change(self):
        github = FakeGitHub(self.feature())
        github.release_problems = ["release-record.json of release 0.2.100-internal does not verify (…)."]
        with History() as history:
            head = carry_change(history, github, 266, history.tip("working"))
            github.pulls[266] = {"number": 266, "body": "no work block", "createdAt": OPENED, "baseRefName": "working",
                                 "headRefName": "x", "baseRefOid": history.tip("working"), "headRefOid": head}
            with history.published(), rules()[0], rules()[1]:
                code, out = run(github, "pr", "--number", "266", "--base", "origin/working")
        self.assertEqual(code, 1, out)
        self.assertIn("- release-record.json of release 0.2.100-internal does not verify (…).", out)

    def test_github_reads_every_issue_once_per_run(self):
        answer = {"repository": {"issues": {"pageInfo": {"hasNextPage": False, "endCursor": None},
                                            "nodes": [{"number": 410, "title": "t", "body": "", "issueType": None,
                                                       "comments": {"pageInfo": {"hasNextPage": False}, "nodes": []}}]}}}
        with patch.object(validate.GitHub, "graphql", return_value=answer) as graphql:
            github = validate.GitHub()
            self.assertEqual([i.number for i in github.all_issues()], [410])
            self.assertEqual([i.number for i in github.all_issues()], [410])
        self.assertEqual(graphql.call_count, 1)


class Promotions(unittest.TestCase):
    """Step 9 and the merge queue: work is found through the commits a change brings, never through titles or branch
    names. Promotions and back-merges are recognized by their commits."""

    def promotion_pr(self, history, github, body_="Promote working to fast"):
        """The open promotion pull request #500 from working's tip into fast (its branch is named x)."""
        github.pulls[500] = {"number": 500, "body": body_, "createdAt": OPENED, "baseRefName": "fast", "headRefName": "x",
                             "baseRefOid": history.tip("fast"), "headRefOid": history.tip("working")}
        with rules()[0], rules()[1]:
            return run(github, "pr", "--number", "500", "--base", "origin/fast")

    def test_promotion_without_its_own_work_block_passes_when_the_brought_work_is_linked(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY), merged(266, "an exempt pull request"))
            github = history.github()
            with history.published():
                code, out = self.promotion_pr(history, github)
        self.assertEqual(code, 0, out)

    def test_promotion_bringing_a_pull_request_merged_without_a_passing_work_check_fails(self):
        with History() as history:
            heads = working_with(history, merged(482, GOOD_BODY))
            github = history.github()
            github.unchecked.add(heads[0])
            with history.published():
                code, out = self.promotion_pr(history, github)
        self.assertEqual(code, 1)
        self.assertIn("PR #482: it merged without a passing work-check.", out)

    def test_promotion_bringing_an_unlinked_pull_request_fails_and_an_old_one_is_carried(self):
        with History() as history:
            working_with(history, merged(100, "old", merged_at="2026-11-01T00:00:00Z"), merged(483, "no block"))
            with history.published():
                code, out = self.promotion_pr(history, history.github())
        self.assertEqual(code, 1)
        self.assertIn('- PR #483: The description has no "Work:" block', out)
        self.assertNotIn("PR #100:", out, "merged before enforcement started")
        self.assertNotIn("PR #500:", out, "the promotion needs its own block only for a change made during the move")

    def test_change_made_during_the_promotion_is_checked_in_full(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            github = history.github(*feature_and_task(approve_task=False))
            with history.published():
                code, out = self.promotion_pr(history, github, body_=GOOD_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#411: the public text has no approval.", out)

    def test_a_feature_pull_request_is_never_taken_for_a_move(self):
        with History() as history:
            # The feature branch merged working into itself before its pull request merged.
            history.head(history.tip("working"), "feature work")
            history.git("merge", "-q", "--no-ff", "-m", "Merge working", history.tip("working"))
            history.commit("more feature work")
            head = history.git("rev-parse", "HEAD")
            history.merge("working", head, merged(482, GOOD_BODY))
            with history.published():
                self.assertIsNone(validate.moved_from(head, "working", history.base))

    def test_a_promotion_with_a_commit_of_its_own_is_a_move_that_needs_its_own_block(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            fix = history.head(history.tip("working"), "a fix made during the promotion")
            github = history.github()
            github.pulls[500] = {"number": 500, "body": "Promote working to fast", "createdAt": OPENED,
                                 "baseRefName": "fast", "headRefName": "x", "baseRefOid": history.tip("fast"), "headRefOid": fix}
            with history.published(), rules()[0], rules()[1]:
                self.assertEqual(validate.moved_from(fix, "fast", history.tip("fast"))[0::3], ("working", True))
                code, out = run(github, "pr", "--number", "500", "--base", "origin/fast")
        self.assertEqual(code, 1)
        self.assertIn('The description has no "Work:" block', out)

    def test_a_back_merge_a_person_finished_is_a_move_that_needs_its_own_block(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            history.merge("fast", history.head(history.tip("fast"), "urgent fix"), merged(600, GOOD_BODY, base="fast"))
            working_with(history, merged(483, GOOD_BODY))
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", "-m", "Back-merge fast into working", history.tip("fast"))
            finished = history.commit("resolve what the back-merge could not")
            before = history.tip("working")
            history.merge("working", finished, merged(700, "Back-merge fast into working"))
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                self.assertEqual(validate.moved_from(finished, "working", before)[0::3], ("fast", True))
                code, out = run(history.github(), "range", "--base-sha", before, "--head-sha", history.tip("working"),
                                "--base", "origin/working", "--branch", "working")
        self.assertEqual(code, 1)
        self.assertIn('PR #700: The description has no "Work:" block', out)
        self.assertIn("brought: PR #600 completes #410", out)

    def test_a_back_merge_resolved_inside_its_merge_commit_has_changes_of_its_own(self):
        with History() as history:
            Path(history.root, "file.txt").write_text("base\n")
            history.git("checkout", "-q", "working")
            history.git("add", "file.txt")
            history.commit("a file")
            for branch in validate.PROTECTED_BRANCHES[1:]:
                history.git("branch", "-f", branch, "working")
            for branch, text in (("working", "working\n"), ("fast", "fast\n")):
                history.git("checkout", "-q", branch)
                Path(history.root, "file.txt").write_text(text)
                history.git("commit", "-q", "-am", f"change on {branch}")
            # The conflict, resolved by a person inside the back-merge's merge commit, with new content.
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", history.tip("fast"), answers=(0, 1))
            Path(history.root, "file.txt").write_text("resolved, with a new line\n")
            history.git("add", "file.txt")
            history.git("commit", "-q", "-m", "Back-merge fast into working")
            resolved = history.git("rev-parse", "HEAD")
            # A merge that keeps only this branch's side (-s ours) is not git's merge of the two either.
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", "-s", "ours", "-m", "ours", history.tip("fast"))
            altered = history.git("rev-parse", "HEAD")
            with history.published():
                self.assertEqual(validate.moved_from(resolved, "working", history.tip("working"))[0::3], ("fast", True))
                self.assertEqual(validate.moved_from(altered, "working", history.tip("working"))[0::3], ("fast", True),
                                 "a merge that drops the other side's change is not git's merge either")

    def test_a_clean_back_merge_has_no_changes_of_its_own(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            history.merge("fast", history.head(history.tip("fast"), "urgent fix"), merged(600, GOOD_BODY, base="fast"))
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", "-m", "Back-merge fast into working", history.tip("fast"))
            back = history.git("rev-parse", "HEAD")
            with history.published():
                self.assertEqual(validate.moved_from(back, "working", history.tip("working"))[0::3], ("fast", False))

    def test_the_merge_queue_rechecks_a_move_with_changes_of_its_own_in_full(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            fix = history.head(history.tip("working"), "a fix made during the promotion")
            github = history.github(*feature_and_task(approve_task=False))
            github.queue["fast"] = [merged(500, GOOD_BODY, merged_at=None, base="fast") | {"head_sha": fix}]
            history.git("checkout", "-q", "fast")
            history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #500 (queue)", fix)
            group = history.git("rev-parse", "HEAD")
            history.git("reset", "-q", "--hard", "HEAD^")
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", history.tip("fast"), "--head-sha", group,
                                "--base", "origin/fast", "--branch", "fast", "--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #500: #411: the public text has no approval.", out)
        self.assertNotIn("PR #482: #411", out, "the carried pull request passed when it merged into working")

    def test_a_promotion_reports_a_commit_pushed_without_a_pull_request_after_enforcement_started(self):
        with History() as history:
            history.git("checkout", "-q", "working")
            old = history.commit("pushed straight to working before the rules")
            Path(history.root, "eng/work").mkdir(parents=True)
            Path(history.root, "eng/work/enforcement.json").write_text('{"start": "2026-12-01T00:00:00Z"}')
            history.git("add", "eng")
            history.commit("Start enforcement")
            history.merge("fast", history.tip("working"), merged(499, "Promote working to fast", base="fast"))
            history.git("checkout", "-q", "working")
            late = history.commit("pushed straight to working after the rules started")
            github = history.github()
            github.pulls[500] = {"number": 500, "body": "Promote working to fast", "createdAt": OPENED, "baseRefName": "fast",
                                 "headRefName": "x", "baseRefOid": history.tip("fast"), "headRefOid": history.tip("working")}
            with history.published(), patch.object(validate, "read_enforcement", return_value={"start": "2026-12-01T00:00:00Z"}), \
                    rules()[1]:
                code, out = run(github, "pr", "--number", "500", "--base", "origin/fast")
        self.assertEqual(code, 1)
        self.assertIn(f"Commit {late[:12]} reached a protected branch without a pull request", out)
        self.assertNotIn(old[:12], out, "fast already holds it from the promotion that brought the rules")

    def test_a_clean_back_merge_that_changes_content_in_its_merge_commit_has_changes_of_its_own(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            history.merge("fast", history.head(history.tip("fast"), "urgent fix"), merged(600, GOOD_BODY, base="fast"))
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", "--no-commit", history.tip("fast"))
            Path(history.root, "added-in-the-merge.txt").write_text("a change no pull request names\n")
            history.git("add", "added-in-the-merge.txt")
            history.git("commit", "-q", "-m", "Back-merge fast into working")
            back = history.git("rev-parse", "HEAD")
            with history.published():
                self.assertFalse(validate.clean_merge(back, history.git("rev-parse", f"{back}^1"),
                                                      history.git("rev-parse", f"{back}^2")))
                self.assertEqual(validate.moved_from(back, "working", history.tip("working"))[0::3], ("fast", True))

    def test_the_merge_queue_rechecks_a_move_that_names_work_in_its_own_block(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            github = history.github(*feature_and_task(approve_task=False))
            github.queue["fast"] = [merged(500, GOOD_BODY, merged_at=None, base="fast") | {"head_sha": history.tip("working")}]
            history.git("checkout", "-q", "fast")
            history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #500 (queue)", history.tip("working"))
            group = history.git("rev-parse", "HEAD")
            history.git("reset", "-q", "--hard", "HEAD^")
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", history.tip("fast"), "--head-sha", group,
                                "--base", "origin/fast", "--branch", "fast", "--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #500: #411: the public text has no approval.", out)

    def test_a_push_is_not_hidden_by_an_open_pull_request_whose_head_it_is(self):
        with History() as history:
            feature, task = feature_and_task(approve_task=False)
            before = history.tip("fast")
            pushed = history.head(before, "pushed straight to fast")
            history.git("update-ref", "refs/heads/fast", pushed)
            github = history.github(feature, task)
            # GitHub associates the commit with the open pull request #600 into working, whose head it is.
            github.commits[pushed] = [{**merged(600, GOOD_BODY, merged_at=None), "head_sha": pushed}]
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", before, "--head-sha", pushed, "--base", "origin/fast",
                                "--branch", "fast")
        self.assertEqual(code, 1)
        self.assertIn(f"Commit {pushed[:12]} reached a protected branch without a pull request", out)
        self.assertNotIn("PR #600", out)

    def test_a_push_to_working_earns_no_completion_record_from_an_open_pull_request_into_working(self):
        # work-complete runs on a push to working: the pushed commit is the head of open PR #600 into working.
        with History() as history:
            before = history.tip("working")
            pushed = history.head(before, "pushed straight to working")
            history.git("update-ref", "refs/heads/working", pushed)
            github = history.github(*feature_and_task())
            github.commits[pushed] = [{**merged(600, GOOD_BODY, merged_at=None), "head_sha": pushed}]
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "complete", "--base-sha", before, "--head-sha", pushed, "--base", before,
                                "--branch", "working", "--run", "1", "--attempt", "1")
        self.assertEqual(code, 0, out)
        self.assertNotIn("/denice", out, "an open pull request delivered nothing")

    def test_a_merge_pushed_straight_to_a_branch_is_not_taken_for_its_queue_entry(self):
        with History() as history:
            github = history.github(*feature_and_task(approve_task=False))
            head = carry_change(history, github, 482, history.tip("working"), "change")
            github.queue["working"] = [{**merged(482, GOOD_BODY, merged_at=None), "head_sha": head}]
            before = history.tip("working")
            history.git("checkout", "-q", "working")
            history.git("merge", "-q", "--no-ff", "-m", "merged by hand", head)
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", before, "--head-sha", history.tip("working"),
                                "--base", "origin/working", "--branch", "working")
        self.assertEqual(code, 1)
        self.assertIn("reached a protected branch without a pull request", out)
        self.assertNotIn("PR #482", out)

    def test_a_commit_no_pull_request_brought_is_reported(self):
        with History() as history:
            before = history.tip("working")
            history.git("checkout", "-q", "working")
            direct = history.commit("pushed straight to working")
            with history.published(), rules()[0], rules()[1]:
                code, out = run(history.github(), "range", "--base-sha", before, "--head-sha", direct,
                                "--base", "origin/working", "--branch", "working", "--record", f"{history.root}/work.json")
                record = json.loads(Path(history.root, "work.json").read_text())
        self.assertEqual(code, 1)
        self.assertIn(f"Commit {direct[:12]} reached a protected branch without a pull request", out)
        self.assertEqual(record["pull_requests"], [])

    def test_merge_queue_rechecks_each_pull_request(self):
        with History() as history:
            github = history.github(*feature_and_task(approve_task=False))
            head = carry_change(history, github, 482, history.tip("working"), "change")
            github.queue["working"] = [{**merged(482, GOOD_BODY, merged_at=None), "head_sha": head}]
            # The queue's group commit: working's tip and the pull request's head, which GitHub associates with nothing.
            history.git("checkout", "-q", "working")
            history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #482 (queue)", head)
            group = history.git("rev-parse", "HEAD")
            history.git("reset", "-q", "--hard", "HEAD^")
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", history.tip("working"), "--head-sha", group,
                                "--base", "origin/working", "--branch", "working", "--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #482: #411: the public text has no approval.", out)

    def promoted(self, *extra_args):
        """fast gains one merge, the promotion #500 from working (its branch is named x), which brought #100 (merged
        before enforcement started), #482 (linked) and #483 (merged after the start with no Work: block)."""
        with History() as history:
            working_with(history, merged(100, "old", merged_at="2026-11-01T00:00:00Z"), merged(482, GOOD_BODY),
                         merged(483, "no block"))
            before = history.tip("fast")
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            github = history.github(*feature_and_task(approve_task=False))
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                return run(github, "range", "--base-sha", before, "--head-sha", history.tip("fast"), "--base", "origin/fast",
                           "--branch", "fast", *extra_args)

    def test_a_merged_promotion_brings_every_pull_request_it_carried(self):
        code, out = self.promoted()
        self.assertEqual(code, 1)
        self.assertIn("brought: PR #482 completes #410", out)
        self.assertIn("PR #483: The description has no \"Work:\" block", out)
        self.assertNotIn("PR #500:", out, "the promotion needs its own block only for a change made during the move")
        self.assertNotIn("PR #100:", out, "merged before enforcement started")
        self.assertIn("the 4 pull request(s)", out)

    def test_a_promotion_in_the_merge_queue_checks_its_carried_work_as_carried(self):
        code, out = self.promoted("--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #483: The description has no \"Work:\" block", out)
        # #482 passed when it merged into working; the queue does not recheck its Task approval in full.
        self.assertNotIn("PR #482: #411: the public text has no approval.", out)
        self.assertNotIn("PR #100:", out)

    def test_a_back_merge_brings_the_urgent_fix_it_carries_down(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            fix = history.head(history.tip("fast"), "urgent fix")
            history.merge("fast", fix, merged(600, "no block", base="fast"))
            # eng/backmerge.sh: a merge commit of working's tip and fast's tip, merged into working through a pull request.
            history.git("checkout", "-q", "--detach", history.tip("working"))
            history.git("merge", "-q", "--no-ff", "-m", "Back-merge fast into working", history.tip("fast"))
            back = history.git("rev-parse", "HEAD")
            before = history.tip("working")
            history.merge("working", back, merged(700, "Back-merge fast into working"))
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                self.assertEqual(validate.moved_from(back, "working", before)[0], "fast")
                code, out = run(history.github(), "range", "--base-sha", before, "--head-sha", history.tip("working"),
                                "--base", "origin/working", "--branch", "working")
        self.assertEqual(code, 1)
        self.assertIn("PR #600: The description has no \"Work:\" block", out)
        self.assertNotIn("PR #700:", out, "the back-merge needs its own block only for a change made during the move")
        self.assertNotIn("PR #482", out, "working already holds the work the promotion carried")


class CompleteCommand(unittest.TestCase):
    """Section 6: records written after the required checks pass on working."""

    def test_the_completion_job_runs_on_every_working_and_main_push_whose_gate_passed(self):
        """work-complete needs only the gate, but GitHub adds the implicit success() to a job condition that names no
        status function, and success() needs every transitive need to have succeeded: a skipped need of the gate
        skipped the completion job though the gate passed (push run 52265384311). So its condition starts with
        !cancelled() and checks the gate's result by name, on pushes to working and main only."""
        ci = HERE.parents[1] / ".github/workflows/ci.yml"
        job = workitem.yaml_tool.read_yaml(ci.read_text(encoding="utf-8"), str(ci), validate.Unreadable)["jobs"]["work-complete"]
        condition = job["if"].strip()
        self.assertEqual(job["needs"], ["gate"])
        self.assertTrue(condition.startswith("${{ !cancelled() && ") and condition.endswith("}}"), condition)
        for part in ("github.event_name == 'push'", "github.ref == 'refs/heads/working'",
                     "github.ref == 'refs/heads/main'", "needs.gate.result == 'success'"):
            self.assertIn(part, condition)

    def complete(self, github, *pulls):
        """Merges the pull requests into working and runs the completion job for the push."""
        with History() as history:
            working_with(history, *pulls)
            github.commits = history.commits
            self.tip = history.tip("working")
            with history.published(), \
                    patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
                code, out = run(github, "complete", "--base-sha", history.base, "--head-sha", self.tip,
                                "--base", "origin/working", "--branch", "working", "--run", "51234567890", "--attempt", "1")
        self.assertEqual(code, 0, out)
        return out

    def test_feature_pull_request_records_its_tasks_first_then_development(self):
        out = self.complete(FakeGitHub(*feature_and_task()), merged(482, GOOD_BODY))
        self.assertLess(out.index("/denice completed #411"), out.index("/denice development #410"))
        self.assertIn(f"commit {self.tip}  run 51234567890  attempt 1", out)

    def test_running_again_adds_nothing(self):
        feature, task = feature_and_task()
        for raw, text in ((task, "/denice completed #411\ncommit abc1234  run 51234567890  attempt 1"),
                          (feature, workitem.completion_record(validate.issue_from_graphql(feature),
                                                               workitem.read_block(validate.issue_from_graphql(feature)),
                                                               "abc1234", 51234567890, 1))):
            raw["comments"]["nodes"].append({"databaseId": 77, "author": {"login": "github-actions"}, "body": text,
                                             "createdAt": "2026-12-24T10:00:00Z", "lastEditedAt": None})
        self.assertIn("No new completion records.", self.complete(FakeGitHub(feature, task), merged(482, GOOD_BODY)))

    def test_task_delivered_separately_leaves_its_feature_in_progress(self):
        feature = approved(node(410, "Feature", TABS, children=[(411, "Task"), (412, "Task")], work_approval="Approved"))
        tasks = [approved(node(n, "Task", TASK, parent=(410, "Feature"), work_approval="Approved")) for n in (411, 412)]
        body_ = GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n", "")
        out = self.complete(FakeGitHub(feature, *tasks), merged(470, body_))
        self.assertIn("/denice completed #411", out)
        self.assertNotIn("/denice development #410", out)
        out = self.complete(FakeGitHub(feature, *tasks), merged(470, body_), merged(471, body_.replace("#411", "#412")))
        self.assertIn("/denice development #410", out, "the last required Task completes the Feature")

    def test_cancelled_task_is_not_required(self):
        feature = approved(node(410, "Feature", TABS, children=[(411, "Task"), (413, "Task")], work_approval="Approved"))
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        # Closed as not planned without an approved cancellation reason: still required (a close alone proves nothing).
        closed = node(413, "Task", TASK, parent=(410, "Feature"), state="CLOSED", stateReason="NOT_PLANNED")
        out = self.complete(FakeGitHub(feature, task, closed), merged(482, GOOD_BODY))
        self.assertNotIn("/denice development #410", out)
        cancelled = approved(node(413, "Task", TASK + "cancellation: Session sync covers this need.\n",
                                  parent=(410, "Feature"), state="CLOSED", stateReason="NOT_PLANNED"))
        out = self.complete(FakeGitHub(feature, task, cancelled), merged(482, GOOD_BODY))
        self.assertIn("/denice development #410", out)

    def test_a_feature_whose_last_task_merges_with_a_failing_gate_is_recorded_once_a_later_gate_passes(self):
        """Section 6's fixture: "a Feature whose last Task merges with a failing gate. Observable result: no Development
        comment until the gate passes." Push 1 merges #482, which completes #410 and its last Task #411; its gate fails,
        so its completion job never runs (ci.yml: work-complete needs the gate's success) and nothing is recorded. Push
        2 merges an unrelated pull request and passes: read from the last push whose completion job succeeded (the
        base), it records #411 and #410 under its own run and commit, never the failed run's."""
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            failed = history.tip("working")
            working_with(history, merged(483, "No work: a dependency bump.\n"))
            tip = history.tip("working")
            github.commits = history.commits
            with history.published(), \
                    patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
                def complete(*more):
                    return run(github, "complete", "--base-sha", failed, "--head-sha", tip, "--base", "origin/working",
                               "--branch", "working", "--run", "51234567899", "--attempt", "1", *more)
                code, out = complete()
                self.assertEqual(code, 0, out)
                self.assertIn("No new completion records.", out, "push 2's own range never holds #482")
                code, out = complete("--since-last-complete")
                self.assertEqual(code, 0, out)
                self.assertIn("No new completion records.", out, "GitHub lists no earlier push run: its own range")
                self.assertIn("NOTE this is the first push to working that can write completion records (GitHub lists no "
                              "earlier push run on working)", out)
                github.push_runs = [push_run(51234567500, failed, conclusion="failure"),
                                    push_run(51234567000, history.base)]
                github.run_jobs = {51234567500: work_complete("skipped"), 51234567000: work_complete("success")}
                code, out = complete("--since-last-complete")
        self.assertEqual(code, 0, out)
        self.assertIn(f"NOTE reading from {history.base[:12]} (run 51234567000", out)
        self.assertLess(out.index("/denice completed #411"), out.index("/denice development #410"))
        self.assertIn(f"commit {tip}  run 51234567899  attempt 1", out)
        self.assertNotIn(f"commit {failed}", out, "the failed push is never credited")

    def recover(self, github, history, base, tip):
        """The completion job for a push from `base` to `tip` on working, reading from the last completed push."""
        github.commits = history.commits
        with history.published(), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            return run(github, "complete", "--base-sha", base, "--head-sha", tip, "--base", "origin/working",
                       "--branch", "working", "--run", "51234567899", "--attempt", "1", "--since-last-complete")

    def test_the_nearest_successful_completion_is_found_past_pushes_that_wrote_no_records(self):
        """Push 1 merges #482 and every later push until this one wrote no completion records: a cancelled
        work-complete, a cancelled run that lists no work-complete, a run a later push replaced in the queue (no job),
        jobs GitHub cannot read, a failed work-complete. None stops the walk; the nearest successful completion, run
        51234567500 on the base, does, and its older predating run is never read."""
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            failed = history.tip("working")
            working_with(history, merged(483, "No work: a dependency bump.\n"))
            tip = history.tip("working")
            github.push_runs = [push_run(51234567800, failed, conclusion="cancelled"),
                                push_run(51234567750, failed, conclusion="cancelled"),
                                push_run(51234567700, failed, conclusion="cancelled"),
                                push_run(51234567650, failed, conclusion="failure"),
                                push_run(51234567600, failed, conclusion="failure"),
                                push_run(51234567500, history.base),
                                push_run(51234567400, history.base)]
            github.run_jobs = {51234567800: work_complete("cancelled"), 51234567750: PREDATING_JOBS,
                               51234567650: validate.Unreadable("could not read the jobs of run 51234567650 from GitHub: "
                                                                "HTTP 502"),
                               51234567600: work_complete("failure"), 51234567500: work_complete("success"),
                               51234567400: PREDATING_JOBS}
            code, out = self.recover(github, history, failed, tip)
        self.assertEqual(code, 0, out)
        self.assertIn(f"NOTE reading from {history.base[:12]} (run 51234567500, the last push to working whose "
                      "completion records were written)", out)
        for passed, why in ((51234567800, "its work-complete job did not succeed (cancelled)"),
                            (51234567750, "it was cancelled before a work-complete job was listed"),
                            (51234567700, "it lists no job (it never started)"),
                            (51234567650, "its jobs could not be read (could not read the jobs of run 51234567650 from "
                                          "GitHub: HTTP 502)"),
                            (51234567600, "its work-complete job did not succeed (failure)")):
            self.assertIn(f"run {passed}: {why}", out)
        self.assertLess(out.index("/denice completed #411"), out.index("/denice development #410"))
        self.assertIn(f"commit {tip}  run 51234567899  attempt 1", out)

    def test_the_first_push_after_one_from_before_the_completion_job_reads_its_own_range(self):
        """The run just before this push lists jobs and none is work-complete: it predates the job, this push is the
        first that can write completion records, and it reads from its own base, saying so."""
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            github.push_runs = [push_run(51234567500, history.base, conclusion="failure")]
            github.run_jobs = {51234567500: PREDATING_JOBS}
            code, out = self.recover(github, history, history.base, history.tip("working"))
        self.assertEqual(code, 0, out)
        self.assertIn(f"NOTE this is the first push to working that can write completion records (run 51234567500, the "
                      f"push before it, predates the completion job); reading from this push's base "
                      f"{history.base[:12]}.", out)
        self.assertIn("/denice development #410", out)

    def test_work_since_a_push_from_before_the_completion_job_is_recovered_past_pushes_that_wrote_no_records(self):
        """Push 1 merges #482 and its gate fails (work-complete skipped); the push before it predates the job. This push
        is not the first that can write completion records: it reads from the predating push's commit, so #482's work
        is never dropped."""
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            failed = history.tip("working")
            working_with(history, merged(483, "No work: a dependency bump.\n"))
            tip = history.tip("working")
            github.push_runs = [push_run(51234567500, failed, conclusion="failure"), push_run(51234567400, history.base)]
            github.run_jobs = {51234567500: work_complete("skipped"), 51234567400: PREDATING_JOBS}
            code, out = self.recover(github, history, failed, tip)
        self.assertEqual(code, 0, out)
        self.assertIn(f"NOTE reading from {history.base[:12]} (run 51234567400, the last push to working from before "
                      f"the completion job existed), not this push's base {failed[:12]}: the pushes since then wrote no "
                      "completion records (run 51234567500: its work-complete job did not succeed (skipped))", out)
        self.assertLess(out.index("/denice completed #411"), out.index("/denice development #410"))
        self.assertNotIn("first push", out)

    def test_a_start_off_this_push_s_history_fails_and_never_reads_this_push_s_own_range(self):
        """The nearest successful completion, and in turn a predating push reached past a failed one, is on a commit
        that is not an ancestor of this push: the work after it cannot be placed, so the job fails naming that run and
        commit, never falling back to this push's base."""
        for kind, runs, jobs in (
                ("whose completion records were written", lambda stray, failed: [push_run(51234567000, stray)],
                 {51234567000: work_complete("success")}),
                ("from before the completion job existed",
                 lambda stray, failed: [push_run(51234567500, failed, conclusion="failure"), push_run(51234567000, stray)],
                 {51234567500: work_complete("skipped"), 51234567000: PREDATING_JOBS})):
            with self.subTest(kind):
                github = FakeGitHub(*feature_and_task())
                with History() as history:
                    working_with(history, merged(482, GOOD_BODY))
                    tip = history.tip("working")
                    stray = history.head(history.base, "a commit not on working")
                    github.push_runs, github.run_jobs = runs(stray, tip), jobs
                    code, out = self.recover(github, history, history.base, tip)
                self.assertEqual(code, 2, out)
                self.assertIn(f"run 51234567899 cannot recover the work its completion records cover: the last push to "
                              f"working {kind}, run 51234567000 at {stray}, is not an ancestor of this push ({tip}), so "
                              "the work after it cannot be placed", out)
                self.assertNotIn("/denice", out, "never this push's own range")
                self.assertNotIn("No new completion records.", out)

    def test_an_unreadable_history_fails_and_never_reads_this_push_s_own_range(self):
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            github.push_runs = validate.Unreadable("could not read the push runs of working from GitHub: HTTP 502")
            code, out = self.recover(github, history, history.base, history.tip("working"))
        self.assertEqual(code, 2, out)
        self.assertIn("run 51234567899 cannot recover the work its completion records cover: page 1 of the push runs of "
                      "working could not be read (could not read the push runs of working from GitHub: HTTP 502)", out)
        self.assertNotIn("/denice", out)
        self.assertNotIn("No new completion records.", out)

    def test_pushes_still_to_recover_with_nothing_older_listed_fail(self):
        """A push whose jobs GitHub cannot read and an older one whose gate failed, and GitHub lists nothing before
        them: where their work begins cannot be recovered, so the job fails naming them, never reading its own range."""
        github = FakeGitHub(*feature_and_task())
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            failed = history.tip("working")
            working_with(history, merged(483, "No work: a dependency bump.\n"))
            github.push_runs = [push_run(51234567600, failed, conclusion="failure"),
                                push_run(51234567500, history.base, conclusion="failure")]
            github.run_jobs = {51234567600: validate.Unreadable("could not read the jobs of run 51234567600 from GitHub: "
                                                                "HTTP 502"),
                               51234567500: work_complete("skipped")}
            code, out = self.recover(github, history, failed, history.tip("working"))
        self.assertEqual(code, 2, out)
        self.assertIn("run 51234567899 cannot recover the work its completion records cover: GitHub lists no push run on "
                      "working before run 51234567500 whose completion job succeeded or that predates that job", out)
        self.assertIn("run 51234567600: its jobs could not be read (could not read the jobs of run 51234567600 from "
                      "GitHub: HTTP 502); run 51234567500: its work-complete job did not succeed (skipped)", out)
        self.assertNotIn("/denice", out)


class Mainline(unittest.TestCase):
    def test_merge_commits_give_the_brought_head_and_direct_commits_give_themselves(self):
        with tempfile.TemporaryDirectory() as repo:
            def git(*args):
                return subprocess.run(["git", "-C", repo, *args], check=True, capture_output=True, text=True).stdout.strip()
            git("init", "-q", "-b", "working")
            git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "base")
            base = git("rev-parse", "HEAD")
            git("checkout", "-q", "-b", "x")
            git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "change")
            head = git("rev-parse", "HEAD")
            git("checkout", "-q", "working")
            git("-c", "user.name=t", "-c", "user.email=t@example.com", "merge", "-q", "--no-ff", "-m", "merge", "x")
            git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "direct")
            direct = git("rev-parse", "HEAD")
            with patch.object(validate.workitem, "ROOT", Path(repo)):
                merge = git("rev-parse", "HEAD^")
                self.assertEqual(validate.mainline(base, direct), [(direct, merge, None), (merge, base, head)])


TASK_ONLY_BODY = GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n", "")
EXCEPTION = TABS[:TABS.index("demonstration:")] + """demonstration:
  kind: exception
  limitation: No visible behavior changes.
  evidence: The release record's per-target Rust coverage table.
""" + TABS[TABS.index("release-needed:"):]


LINUX_TABS = TABS.replace("systems: [macOS, Windows, Linux]", "systems: [Linux]")
DECLARED = "  script: diagnostics/restore-tabs.yaml\n"
# A sidecar's script as it may be missing or blank: no key, null, empty, spaces.
NO_SCRIPTS = {"missing": KeyError, "null": None, "empty": "", "spaces": "  "}


def without_script(sidecar_json, how):
    """The sidecar with its script missing or blank, as NO_SCRIPTS names it."""
    sidecar = json.loads(sidecar_json)
    if NO_SCRIPTS[how] is KeyError:
        del sidecar["script"]
    else:
        sidecar["script"] = NO_SCRIPTS[how]
    return json.dumps(sidecar)


class Uat(unittest.TestCase):
    """Section 10: the merge that finishes a Feature on working needs, on every system the Feature supports, a passing
    current recording of the change approved for that exact file by a maintainer or administrator, read from GitHub;
    an approved exception stands in for the recordings."""

    def check(self, setup, github=None, body=GOOD_BODY, **options):
        return pr(github or FakeGitHub(*feature_and_task()), body, uat=False, setup=setup, **options)

    def test_every_supported_system_approved_passes(self):
        code, out = self.check(lambda github, history, head: github.accept(head))
        self.assertEqual(code, 0, out)

    def test_no_recording_blocks_on_each_system(self):
        code, out = self.check(None)
        self.assertEqual(code, 1)
        for system in ("macOS", "Windows", "Linux"):
            self.assertIn(f"#410: UAT needs a {system} recording of this change. Run diagnostics/restore-tabs.yaml on "
                          f"{system} in pull request #482's runs or a probe on its head", out)

    def test_a_missing_system_blocks_even_when_the_others_pass(self):
        code, out = self.check(lambda github, history, head: github.accept(head, systems=("macos", "linux")))
        self.assertEqual(code, 1)
        self.assertIn("#410: UAT needs a Windows recording of this change.", out)
        self.assertNotIn("macOS recording", out)

    def test_a_pending_system_blocks_even_when_the_others_pass(self):
        def setup(github, history, head):
            github.accept(head, systems=("macos", "windows"))
            github.record(head, os_name="linux")
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn(f"#410: UAT is waiting for a maintainer or administrator to approve the Linux recording "
                      f"sha256:{'d' * 12}… (Linux, run 51200000001) on Denice.ai.", out)

    def test_a_rejected_system_blocks_with_its_reason_even_when_the_others_pass(self):
        def setup(github, history, head):
            github.accept(head, systems=("macos", "linux"))
            github.decide(410, github.record(head, os_name="windows"), "rejected", reason="the duplicate tab did not reopen")
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn("UAT rejected the Windows recording sha256:bbbbbbbbbbbb… (Windows, run 51200000001): the duplicate "
                      "tab did not reopen.", out)

    def test_a_rejection_overrides_an_earlier_approval_of_the_same_recording(self):
        def setup(github, history, head):
            github.accept(head)
            github.decide(410, "d" * 64, "rejected", reason="seen again: the order is wrong")
        self.assertEqual(self.check(setup)[0], 1)

    def test_only_the_current_recording_counts(self):
        def setup(github, history, head):
            github.accept(head)                                             # run 51200000001 on every system
            github.record(head, os_name="linux", digest="c" * 64, run=51200000009)   # a later Linux run: pending
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn("approve the Linux recording sha256:cccccccccccc… (Linux, run 51200000009)", out)
        def rerun(github, history, head):
            github.accept(head)
            github.record(head, os_name="linux", digest="c" * 64, attempt=2)        # a rerun attempt of the same run
        self.assertEqual(self.check(rerun)[0], 1)

    def test_a_current_recording_that_failed_blocks(self):
        def setup(github, history, head):
            github.accept(head)
            github.decide(410, github.record(head, os_name="macos", digest="e" * 64, run=51200000009, result="FAIL"))
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn("#410: the current macOS recording of this change (macOS, run 51200000009) did not pass.", out)

    def test_a_replacement_recording_needs_its_own_approval(self):
        def setup(github, history, head):
            github.accept(head, systems=("macos", "windows"))
            github.decide(410, "f" * 64)                         # the approved Linux recording was of an earlier head
            github.record(head, os_name="linux", digest="9" * 64)
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn("approve the Linux recording sha256:999999999999…", out)

    def test_recordings_of_another_feature_or_build_do_not_count(self):
        def setup(github, history, head):
            github.accept(head, systems=("macos", "windows"))
            base = history.tip("working")
            github.decide(410, github.record(head, os_name="linux", feature=999, digest="1" * 64))     # another Feature
            github.recorded[head].append({"os": "linux", "script": "diagnostics/restore-tabs.yaml", "features": [410],
                                          "head_sha": base, "result": "PASS",
                                          "recording_sha256": "2" * 64, "run_attempt": 1,
                                          **uploaded("linux", 51200000002)})                          # an older build
            github.decide(410, "2" * 64)
        code, out = self.check(setup)
        self.assertEqual(code, 1)
        self.assertIn("#410: UAT needs a Linux recording of this change.", out)

    def test_a_later_failed_or_videoless_attempt_replaces_an_earlier_approval(self):
        for result, digest, what in (("FAIL", None, "did not pass"), ("PASS", None, "produced no video"),
                                     ("FAIL", "e" * 64, "did not pass")):
            with self.subTest(result=result, digest=digest):
                def setup(github, history, head, result=result, digest=digest):
                    github.accept(head)
                    github.record(head, os_name="linux", result=result, run=51200000009)
                    github.recorded[head][-1]["recording_sha256"] = digest
                code, out = self.check(setup)
                self.assertEqual(code, 1)
                self.assertIn(f"#410: the current Linux recording of this change (Linux, run 51200000009) {what}.", out)
        def unrelated(github, history, head):
            github.accept(head)
            github.record(head, os_name="linux", result="FAIL", run=51200000009, feature=999)
            github.recorded[head][-1]["recording_sha256"] = None
        self.assertEqual(self.check(unrelated)[0], 0, "another Feature's failed attempt does not replace this one's")

    CI, OTHER = ".github/workflows/ci.yml", ".github/workflows/desktop-capability.yml"

    @staticmethod
    def sidecar_json(head, digest, features=(410,), os_name="linux", script="diagnostics/restore-tabs.yaml"):
        return json.dumps({"os": os_name, "script": script, "features": list(features), "head_sha": head,
                           "result": "PASS", "recording_sha256": digest, "run_attempt": 1})

    def check_with_artifacts(self, attempts, block=None):
        """Runs work-check for a Linux-only #410 (`block` when given) whose diagnostics-linux artifacts GitHub.recordings
        itself reads, in GitHub's listing and zip shapes: `attempts(head)` gives (run, hour, zip members, workflow path,
        commit or None for the head) per artifact, oldest first. Recordings d…d and 9…9 are approved."""
        linux = block or LINUX_TABS
        feature = approved(node(410, "Feature", linux, children=[(411, "Task")], work_approval="Approved"))
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        real = subprocess.run

        def setup(github, history, head):
            artifacts, zips, runs = [], {}, {}
            for number, (run, hour, members, path, commit) in enumerate(attempts(head), 1):
                artifacts.insert(0, {"id": number, "name": "diagnostics-linux", "expired": False,
                                     "created_at": f"2026-12-26T{hour}:00:00Z",
                                     "workflow_run": {"id": run, "head_sha": commit or head}})
                zips[number], runs[run] = zipped(members), {"path": path}

            def fake(args, *rest, **options):
                if args[0] != "gh":
                    return real(args, *rest, **options)
                path = args[2].split("/", 3)[3]
                if path.startswith("actions/artifacts?name=diagnostics-linux&"):
                    body = json.dumps({"artifacts": artifacts if path.endswith("page=1") else []})
                elif path.startswith("actions/artifacts?"):
                    body = json.dumps({"artifacts": []})
                elif path.endswith("/zip"):
                    return subprocess.CompletedProcess(args, 0, zips[int(path.split("/")[2])], b"")
                else:
                    body = json.dumps(runs[int(path.split("/")[2])])
                return subprocess.CompletedProcess(args, 0, body, "")
            patcher = patch.object(validate.subprocess, "run", side_effect=fake)
            patcher.start()
            self.addCleanup(patcher.stop)
            github.recordings = validate.GitHub().recordings
            for digest in ("d" * 64, "9" * 64):
                github.decide(410, digest)
        return pr(FakeGitHub(feature, task), GOOD_BODY, uat=False, setup=setup)

    def test_a_partial_upload_after_an_approval_blocks_until_a_later_approved_attempt(self):
        """A failed run still uploads diagnostics-out/ (the text is written before the sidecar), so a later artifact
        with no sidecar is an attempt that cannot be identified. It keeps an earlier approval from passing; another
        workflow's artifact or another commit's does not; a later attempt that is approved recovers."""
        def sidecar(head, digest):
            return {"diagnostics-linux.json": self.sidecar_json(head, digest), "diagnostics-linux.txt": "PASS",
                    "diagnostics-linux.mp4": "video"}
        partial = {"diagnostics-linux.txt": "the recording stopped"}
        ci, other = self.CI, self.OTHER
        self.assertEqual(self.check_with_artifacts(lambda head: [(501, 11, sidecar(head, "d" * 64), ci, None)])[0], 0)
        code, out = self.check_with_artifacts(lambda head: [(501, 11, sidecar(head, "d" * 64), ci, None),
                                                            (502, 12, partial, ci, None)])
        self.assertEqual(code, 1)
        self.assertIn("#410: the current Linux recording attempt of this change (Linux, run 502) cannot be identified "
                      "(artifact 2 holds 0 diagnostics-linux.json sidecars for 1 scripts), so UAT cannot pass on Linux.", out)
        self.assertEqual(self.check_with_artifacts(lambda head: [
            (501, 11, sidecar(head, "d" * 64), ci, None), (502, 12, partial, other, None),
            (503, 13, partial, ci, "e" * 40)])[0], 0, "another workflow's or another commit's partial upload does not count")
        self.assertEqual(self.check_with_artifacts(lambda head: [
            (501, 11, sidecar(head, "d" * 64), ci, None), (502, 12, partial, ci, None),
            (503, 13, sidecar(head, "9" * 64), ci, None)])[0], 0, "a later approved attempt recovers")

    def test_a_probe_s_numbered_script_folders_are_read_and_a_missing_script_blocks(self):
        """A probe running several scripts puts each script's results in 001/, 002/, ... and lists them in scripts.txt
        (eng/run-diagnostics.sh). Each sidecar there is an attempt; a listed script with no sidecar cannot be
        identified."""
        self.assertEqual(self.check_with_artifacts(lambda head: [
            (501, 11, {"scripts.txt": "diagnostics/other.yaml\ndiagnostics/restore-tabs.yaml\n",
                       "001/diagnostics-linux.json": self.sidecar_json(head, "1" * 64, features=[999],
                                                                       script="diagnostics/other.yaml"),
                       "002/diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None)])[0], 0)
        code, out = self.check_with_artifacts(lambda head: [
            (501, 11, {"diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None),
            (502, 12, {"scripts.txt": "diagnostics/other.yaml\ndiagnostics/restore-tabs.yaml\n",
                       "001/diagnostics-linux.json": self.sidecar_json(head, "1" * 64, features=[999]),
                       "002/diagnostics-linux.txt": "the recording stopped"}, self.CI, None)])
        self.assertEqual(code, 1)
        self.assertIn("cannot be identified (artifact 2 holds 1 diagnostics-linux.json sidecars for 2 scripts)", out)

    def test_only_the_declared_script_s_recording_is_the_feature_s_uat(self):
        """#410 declares diagnostics/restore-tabs.yaml. In one probe artifact, another script that also names #410
        (tabs-extra.yaml, in 001/) is never its UAT: (2a) its approved take alone does not satisfy #410; (2b) the
        declared script's approved take passes beside its unapproved take; (2c) the declared script's unapproved take
        fails although its take is approved. (1) A probe whose scripts are for different Features still passes.
        Recordings d…d and 9…9 are approved; e…e is not."""
        scripts = "diagnostics/tabs-extra.yaml\ndiagnostics/restore-tabs.yaml\n"
        extra = lambda head, digest: self.sidecar_json(head, digest, script="diagnostics/tabs-extra.yaml")
        code, out = self.check_with_artifacts(lambda head: [
            (501, 11, {"diagnostics-linux.json": extra(head, "d" * 64)}, self.CI, None)])
        self.assertEqual(code, 1, "(2a)")
        self.assertIn("#410: UAT needs a Linux recording of this change. Run diagnostics/restore-tabs.yaml on Linux", out)
        self.assertEqual(self.check_with_artifacts(lambda head: [
            (501, 11, {"scripts.txt": scripts, "001/diagnostics-linux.json": extra(head, "e" * 64),
                       "002/diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None)])[0], 0, "(2b)")
        code, out = self.check_with_artifacts(lambda head: [
            (501, 11, {"scripts.txt": scripts, "001/diagnostics-linux.json": extra(head, "d" * 64),
                       "002/diagnostics-linux.json": self.sidecar_json(head, "e" * 64)}, self.CI, None)])
        self.assertEqual(code, 1, "(2c)")
        self.assertIn(f"#410: UAT is waiting for a maintainer or administrator to approve the Linux recording "
                      f"sha256:{'e' * 12}…", out)
        self.assertEqual(self.check_with_artifacts(lambda head: [
            (501, 11, {"scripts.txt": "diagnostics/keep-scroll.yaml\ndiagnostics/restore-tabs.yaml\n",
                       "001/diagnostics-linux.json": self.sidecar_json(head, "1" * 64, features=[420],
                                                                       script="diagnostics/keep-scroll.yaml"),
                       "002/diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None)])[0], 0, "(1)")

    AMBIGUOUS = ("#410: the current Linux recording attempt of this change (Linux, run 501) cannot be identified (2 "
                 "recording attempts of run 501 uploaded at 2026-12-26T11:00:00Z may each be Feature #410's, so which "
                 "is its UAT is ambiguous), so UAT cannot pass on Linux.")

    def probe(self, *sidecars):
        """One probe artifact of run 501 holding each sidecar in its numbered folder (001/, 002/, ...), in that order."""
        members = {"scripts.txt": "".join(f"diagnostics/script-{n}.yaml\n" for n in range(len(sidecars)))}
        members.update({f"{n:03d}/diagnostics-linux.json": sidecar for n, sidecar in enumerate(sidecars, 1)})
        return [(501, 11, members, self.CI, None)]

    def test_a_sidecar_naming_the_feature_without_a_script_is_unidentified_never_another_script_s(self):
        """A sidecar that names #410 but no script (missing or blank) is never read as another script's: newer than an
        approved take, it is the current attempt and blocks, and the older approval never stands behind it, though its
        own recording 9…9 is approved; beside the declared script's approved take in one probe it makes the two
        ambiguous, in either folder order."""
        for how in NO_SCRIPTS:
            with self.subTest(how):
                code, out = self.check_with_artifacts(lambda head: [
                    (501, 11, {"diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None),
                    (502, 12, {"diagnostics-linux.json": without_script(self.sidecar_json(head, "9" * 64), how)},
                     self.CI, None)])
                self.assertEqual(code, 1, out)
                self.assertIn("#410: the current Linux recording attempt of this change (Linux, run 502) cannot be "
                              "identified (its sidecar names Feature #410 but no script, so which script made it is "
                              "unknown), so UAT cannot pass on Linux.", out)
                for first in (True, False):
                    def attempts(head, how=how, first=first):
                        unknown = without_script(self.sidecar_json(head, "9" * 64), how)
                        declared = self.sidecar_json(head, "d" * 64)
                        return self.probe(*((unknown, declared) if first else (declared, unknown)))
                    code, out = self.check_with_artifacts(attempts)
                    self.assertEqual(code, 1, f"{how}, unknown first: {first}")
                    self.assertIn(self.AMBIGUOUS, out)

    def test_a_plan_without_a_script_authorizes_no_recording(self):
        """#410's demonstration with its script missing or blank: no recording, approved or not and whatever its own
        script, is its UAT, in either folder order."""
        for name, plan in (("missing", ""), ("empty", '  script: ""\n'), ("spaces", '  script: "  "\n')):
            for first in (True, False):
                with self.subTest(name, first=first):
                    def attempts(head, first=first):
                        unknown = without_script(self.sidecar_json(head, "d" * 64), "missing")
                        declared = self.sidecar_json(head, "9" * 64)
                        return self.probe(*((unknown, declared) if first else (declared, unknown)))
                    code, out = self.check_with_artifacts(attempts, LINUX_TABS.replace(DECLARED, plan))
                    self.assertEqual(code, 1, out)
                    self.assertIn("#410: its demonstration names no script, so no recording can be its UAT. Add the "
                                  "agreed Diagnostics script as demonstration.script and approve it.", out)

    def test_two_recordings_of_the_declared_script_in_one_attempt_are_ambiguous(self):
        """Two numbered folders of one probe both hold #410's declared script, each recording approved: neither the
        folder order nor the shared upload time picks one, in either order."""
        for first in ("d", "9"):
            with self.subTest(first=first):
                second = "9" if first == "d" else "d"
                code, out = self.check_with_artifacts(lambda head: self.probe(
                    self.sidecar_json(head, first * 64), self.sidecar_json(head, second * 64)))
                self.assertEqual(code, 1, out)
                self.assertIn(self.AMBIGUOUS, out)

    def test_one_declared_recording_among_unrelated_scripts_passes_in_any_folder(self):
        """The declared script's approved take beside recordings of other scripts (one naming another Feature, one
        naming #410 with another script) is #410's UAT wherever its folder is."""
        def unrelated(head):
            return [self.sidecar_json(head, "1" * 64, features=[420], script="diagnostics/keep-scroll.yaml"),
                    self.sidecar_json(head, "e" * 64, script="diagnostics/tabs-extra.yaml")]
        for place in range(3):
            with self.subTest(folder=place + 1):
                def attempts(head, place=place):
                    sidecars = unrelated(head)
                    sidecars.insert(place, self.sidecar_json(head, "d" * 64))
                    return self.probe(*sidecars)
                code, out = self.check_with_artifacts(attempts)
                self.assertEqual(code, 0, out)

    def test_an_unreadable_sidecar_beside_the_declared_take_is_ambiguous_in_either_folder(self):
        """An unreadable sidecar is an attempt of unknown script and Features, current for every Feature on its system:
        beside the declared script's approved take in one probe, the two are ambiguous, whichever folder comes first
        (before, the declared take won when its folder came first)."""
        for first in (True, False):
            with self.subTest(unreadable_first=first):
                def attempts(head, first=first):
                    declared = self.sidecar_json(head, "d" * 64)
                    return self.probe(*(("{not json", declared) if first else (declared, "{not json")))
                code, out = self.check_with_artifacts(attempts)
                self.assertEqual(code, 1, out)
                self.assertIn(self.AMBIGUOUS, out)

    def test_a_sidecar_naming_another_system_blocks_instead_of_being_skipped(self):
        code, out = self.check_with_artifacts(lambda head: [
            (501, 11, {"diagnostics-linux.json": self.sidecar_json(head, "d" * 64)}, self.CI, None),
            (502, 12, {"diagnostics-linux.json": self.sidecar_json(head, "9" * 64, os_name="windows")}, self.CI, None)])
        self.assertEqual(code, 1)
        self.assertIn("cannot be identified (its sidecar names system 'windows', not 'linux')", out)

    def test_only_valid_decisions_by_maintainers_and_administrators_count(self):
        for decide in (lambda github, digest: github.decide(410, digest, author="writer"),
                       lambda github, digest: github.decide(410, digest, edited=True),
                       lambda github, digest: github.decide(410, digest, "rejected")):
            with self.subTest(decide=decide):
                def setup(github, history, head, decide=decide):
                    github.accept(head, systems=("macos", "windows"))
                    decide(github, github.record(head, os_name="linux"))
                self.assertEqual(self.check(setup)[0], 1)
        # A rejection without a reason is ignored, so an earlier approval stands.
        def setup(github, history, head):
            github.accept(head)
            github.decide(410, "d" * 64, "rejected")
        self.assertEqual(self.check(setup)[0], 0)

    def test_a_feature_supported_on_fewer_systems_needs_only_those(self):
        one = TABS.replace("systems: [macOS, Windows, Linux]", "systems: [Linux]")
        feature = approved(node(410, "Feature", one, children=[(411, "Task")], work_approval="Approved"))
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        code, out = self.check(lambda github, history, head: github.accept(head, systems=("linux",)), FakeGitHub(feature, task))
        self.assertEqual(code, 0, out)

    def exception_check(self, line, files=None):
        feature = approved(node(410, "Feature", EXCEPTION, children=[(411, "Task")], work_approval="Approved"))
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        github = FakeGitHub(feature, task)
        github.evidence_files = files or {}
        body = GOOD_BODY.replace("Impact:", (line + "\n\n" if line else "") + "Impact:")
        return self.check(None, github, body)

    def test_an_approved_exception_stands_in_for_the_recordings_with_its_agreed_evidence(self):
        line = f"Evidence: #410 run 51200000007 attempt 1 file evidence-rust-linux-arm64/rust-coverage-linux-arm64.json sha256:{'7' * 64}"
        code, out = self.exception_check(line, {("evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", 51200000007): "7" * 64})
        self.assertEqual(code, 0, out)

    def test_an_exception_without_its_evidence_or_with_another_file_blocks(self):
        code, out = self.exception_check(None)
        self.assertEqual(code, 1)
        self.assertIn("#410: the approved exception needs its agreed evidence (The release record's per-target Rust coverage "
                      "table.). Name it in the description: \"Evidence: #410 run <run> attempt <attempt> file "
                      "<artifact>/<file> sha256:<hash>\".", out)
        line = f"Evidence: #410 run 51200000007 attempt 1 file evidence-rust-linux-arm64/rust-coverage-linux-arm64.json sha256:{'7' * 64}"
        code, out = self.exception_check(line)
        self.assertEqual(code, 1)
        self.assertIn("cannot be used: run 51200000007 has no live artifact evidence-rust-linux-arm64.", out)
        code, out = self.exception_check(line, {("evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", 51200000007): "8" * 64})
        self.assertEqual(code, 1)
        self.assertIn("has sha256:888888888888…, not the named sha256:777777777777…. Name the file CI made.", out)
        code, out = self.exception_check("Evidence: #410 run 51200000007 the coverage table")
        self.assertEqual(code, 1)
        self.assertIn("\"Evidence: #410 run 51200000007 the coverage table\" must read \"Evidence: #<Feature> run <run> "
                      "attempt <attempt> file <artifact>/<file> sha256:<64 hex digits>\".", out)

    def test_the_task_that_finishes_its_feature_needs_the_feature_s_uat(self):
        feature, task = feature_and_task()
        github = FakeGitHub(feature, task_pr_comments(task, "2026-12-21T09:00:00Z"))
        code, out = self.check(None, github, TASK_ONLY_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#410: UAT needs a macOS recording of this change.", out)

    def test_a_task_that_leaves_its_feature_unfinished_needs_no_uat(self):
        feature = approved(node(410, "Feature", TABS, children=[(411, "Task"), (412, "Task")], work_approval="Approved"))
        task = node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved")
        other = approved(node(412, "Task", TASK.replace("tabs-r1", "tabs-r3"), parent=(410, "Feature"), work_approval="Approved"))
        code, out = self.check(None, FakeGitHub(feature, task_pr_comments(approved(task), "2026-12-21T09:00:00Z"), other),
                               TASK_ONLY_BODY)
        self.assertEqual(code, 0, out)

    def test_a_feature_already_in_development_needs_no_new_uat(self):
        feature, task = feature_and_task()
        item = validate.issue_from_graphql(feature)
        ci_record(feature, workitem.completion_record(item, workitem.read_block(item), "a" * 40, 51234567890, 1))
        code, out = self.check(None, FakeGitHub(feature, task), GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n",
                                                                                 "- #410 contributes\n"))
        self.assertNotIn("UAT", out)

    def test_a_fix_into_main_that_finishes_a_feature_needs_its_uat(self):
        code, out = self.check(None, base="origin/main")
        self.assertEqual(code, 1)
        self.assertIn("#410: UAT needs a macOS recording of this change.", out)

    def test_a_promotion_carries_the_accepted_evidence_and_needs_no_new_uat(self):
        with History() as history:
            working_with(history, merged(482, GOOD_BODY))
            fix = history.head(history.tip("working"), "a fix made during the promotion")
            github = history.github(*feature_and_task())
            github.pulls[500] = {"number": 500, "body": GOOD_BODY, "createdAt": OPENED, "baseRefName": "main",
                                 "headRefName": "x", "baseRefOid": history.tip("main"), "headRefOid": fix}
            with history.published(), rules()[0], rules()[1]:
                code, out = run(github, "pr", "--number", "500", "--base", "origin/main")
        self.assertNotIn("UAT", out)

    def test_the_merge_queue_rechecks_uat(self):
        with History() as history:
            github = history.github(*feature_and_task())
            head = carry_change(history, github, 482, history.tip("working"), "change")
            github.queue["working"] = [{**merged(482, GOOD_BODY, merged_at=None), "head_sha": head}]
            before = history.tip("working")
            history.git("checkout", "-q", "working")
            history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #482 (queue)", head)
            group = history.git("rev-parse", "HEAD")
            history.git("reset", "-q", "--hard", "HEAD^")
            with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                code, out = run(github, "range", "--base-sha", before, "--head-sha", group, "--base", "origin/working",
                                "--branch", "working", "--queue")
                self.assertIn("PR #482: #410: UAT needs a macOS recording of this change.", out)
                github.accept(head)
                self.assertEqual(run(github, "range", "--base-sha", before, "--head-sha", group, "--base",
                                     "origin/working", "--branch", "working", "--queue")[0], 0)


class LinkedChecks(unittest.TestCase):
    """Section 8.1: "a Feature pull request that completes a Feature fails step 8 of the merge check if a requirement has
    no linked check and no approved alternative evidence." Work-check records each Feature the change finishes with the
    requirement ids of its approved public text and the ids exempt from a linked check; the ledger job, which holds the
    C# catalogs and the Rust Checks lines, compares them (eng/test-test-ledger.py LinkedChecks). DeniceCloud's ruling:
    "Approved alternative evidence exempts only the exact requirements explicitly identified and covered by the approved
    evidence, never all by default. A demonstration exception does not waive required tests." """
    EVIDENCE_LINE = ("Evidence: #410 run 51200000007 attempt 1 file evidence-rust-linux-arm64/rust-coverage-linux-arm64.json "
                     f"sha256:{'7' * 64}")
    EVIDENCE_FILE = {("evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", 51200000007): "7" * 64}

    def finishing(self, github, body=GOOD_BODY, uat=True):
        with tempfile.TemporaryDirectory() as folder:
            record = Path(folder) / "work.json"
            pr(github, body, uat=uat, record=record)
            return json.loads(record.read_text(encoding="utf-8"))["finishing"]

    def exception(self, evidence, edited=None, line=EVIDENCE_LINE):
        """The finishing entry of #410 approved with an exception whose evidence text is `evidence` (`edited`, when
        given, replaces it after the approval), its Evidence: line `line` naming a file CI made."""
        text = EXCEPTION.replace("The release record's per-target Rust coverage table.", evidence)
        feature = approved(node(410, "Feature", text, children=[(411, "Task")], work_approval="Approved"))
        if edited is not None:
            feature["body"] = body(EXCEPTION.replace("The release record's per-target Rust coverage table.", edited))
        task = approved(node(411, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
        github = FakeGitHub(feature, task)
        github.evidence_files = dict(self.EVIDENCE_FILE)
        return self.finishing(github, GOOD_BODY.replace("Impact:", (line + "\n\n" if line else "") + "Impact:"),
                              uat=False)[0]

    def test_the_record_names_each_feature_the_change_finishes_with_its_approved_requirements(self):
        entries = self.finishing(FakeGitHub(*feature_and_task()))
        self.assertEqual([{key: value for key, value in entry.items() if key != "accepted"} for entry in entries],
                         [{"feature": 410, "pr": 482, "requirements": ["tabs-r1", "tabs-r3"], "exempt": []}])

    def test_a_passing_uat_records_exactly_the_takes_it_accepted_with_the_comment_that_approved_each(self):
        # Bug #316: what the gate accepted is kept as it was judged, so completion and promotion never re-read live
        # artifacts, the reviewer's access now, or the pull request's body.
        github = FakeGitHub(*feature_and_task())
        accepted = self.finishing(github)[0]["accepted"]
        self.assertEqual(accepted["head"], github.pulls[482]["headRefOid"])
        self.assertEqual(sorted(accepted["takes"]), ["linux", "macos", "windows"])
        self.assertEqual(accepted["takes"]["windows"],
                         {"recording_sha256": "b" * 64, "run_id": 51200000001, "run_attempt": 1,
                          "decision": {"by": DEVELOPER, "by_id": 5_100_001, "comment": 903,
                                       "at": "2026-12-25T13:00:00Z"}})

    def test_a_uat_that_does_not_pass_records_no_acceptance(self):
        def pending(github, history, head):
            github.record(head, os_name="linux", digest="c" * 64, run=51200000009)   # a later Linux take, not approved
        github = FakeGitHub(*feature_and_task())
        with tempfile.TemporaryDirectory() as folder:
            record = Path(folder) / "work.json"
            pr(github, GOOD_BODY, setup=pending, record=record)
            entries = json.loads(record.read_text(encoding="utf-8"))["finishing"]
        self.assertIsNone(entries[0]["accepted"])

    def test_the_requirements_are_the_approved_text_s_never_an_unapproved_edit(self):
        feature, task = feature_and_task()
        feature["body"] = body(TABS.replace("  - id: tabs-r3\n", "  - id: tabs-r4\n    text: Keep pinned tabs pinned.\n"
                                            "    check: Pin a tab, crash; it reopens pinned.\n  - id: tabs-r3\n"))
        self.assertEqual(self.finishing(FakeGitHub(feature, task))[0]["requirements"], ["tabs-r1", "tabs-r3"])
        unapproved = node(410, "Feature", TABS, children=[(411, "Task")], work_approval="Approved")
        self.assertEqual(self.finishing(FakeGitHub(unapproved, task))[0]["requirements"], None,
                         "no approved text: the ledger cannot check it and says so")

    def test_an_exception_exempts_only_the_ids_its_verified_evidence_names(self):
        entry = self.exception("The coverage table for tabs-r1, six rows, each at least 75%.")
        self.assertEqual((entry["requirements"], entry["exempt"]), (["tabs-r1", "tabs-r3"], ["tabs-r1"]),
                         "tabs-r1 is exempt; tabs-r3 still needs a linked check")

    def test_an_exception_naming_no_id_exempts_nothing(self):
        self.assertEqual(self.exception("The release record's per-target Rust coverage table.")["exempt"], [])

    def test_an_id_inside_a_longer_id_is_not_named(self):
        self.assertEqual(self.exception("Covers tabs-r10, xtabs-r3 and tabs-r3x.")["exempt"], [])

    def test_an_unapproved_edit_naming_an_id_does_not_count(self):
        entry = self.exception("The release record's per-target Rust coverage table.",
                               edited="The coverage table for tabs-r1 and tabs-r3.")
        self.assertEqual(entry["exempt"], [])

    def test_evidence_that_fails_its_check_exempts_nothing(self):
        self.assertEqual(self.exception("The coverage table for tabs-r1.", line=None)["exempt"], [],
                         "no Evidence: line: the agreed evidence is not verified")

    def test_a_change_that_finishes_no_feature_records_none(self):
        feature = approved(node(410, "Feature", TABS, children=[(411, "Task"), (412, "Task")], work_approval="Approved"))
        tasks = [approved(node(n, "Task", TASK, parent=(410, "Feature"), work_approval="Approved")) for n in (411, 412)]
        self.assertEqual(self.finishing(FakeGitHub(feature, *tasks), TASK_ONLY_BODY, uat=False), [])


class ChangeIdentifiers(unittest.TestCase):
    """The change identifier (#319): A, the SHA-256 of a fixed encoding of four inputs, and its change record,
    docs/changes/<A>.json, holding the seven fields and no number, which each pull request into working adds once; the
    check that the record a pull request adds is the one GitHub's complete history gives it. The real case: desktop #190
    from multi-process into working was closed unmerged, and #196 from the same branch opened seconds later and merged,
    the branch's only two."""

    REFERENCE = {0: "11902e1f69c6adcc585bce91e64bea9b22f6c790aa9128b8f8c724aa84ea5748",
                 190: "8421a22fc2d47ecbfa12690bc5c938b6f1cd58a6236137af4c27710e3ee4bfd5"}

    @staticmethod
    def github(*pulls):
        github = FakeGitHub()
        github.history = list(pulls)
        for p in pulls:
            github.details[p["number"]] = p
        return github

    @staticmethod
    def record(previous, branch="multi-process", source=DESKTOP_ID, destination=DESKTOP_ID):
        return validate.change_record(destination, source, branch, previous)

    def problems(self, github, number, *files, removed=(), message="the change"):
        """change_problems for pull request #number whose head, on a base holding `removed`'s paths, adds `files`
        ((path, text) pairs) and removes `removed`."""
        with History() as history:
            for path in removed:
                add_record(history, path, "{}\n")
            base = history.commit("the base")
            history.git("checkout", "-q", "--detach", base)
            for path, text in files:
                add_record(history, path, text)
            for path in removed:
                history.git("rm", "-q", path)
            head = history.commit(message)
            with history.published():
                return validate.change_problems(github, number, head, base)

    def test_the_encoding_is_fixed(self):
        for previous, digest in self.REFERENCE.items():
            encoded = f"denice-change-id/v1\n{DESKTOP_ID}\n{DESKTOP_ID}\nmulti-process\n{previous}\n".encode()
            self.assertEqual(hashlib.sha256(encoded).hexdigest(), digest)
            self.assertEqual(validate.change_id(DESKTOP_ID, DESKTOP_ID, "multi-process", previous), digest)
        self.assertEqual(validate.change_id(str(DESKTOP_ID), str(DESKTOP_ID), "multi-process", "190"), self.REFERENCE[190])
        path, text = self.record(190)
        self.assertEqual(path, f"docs/changes/{self.REFERENCE[190]}.json")
        self.assertEqual(json.loads(text), {"format": 1, "algorithm": "denice-change-id/v1", "change": self.REFERENCE[190],
                                            "destination": DESKTOP_ID, "source": DESKTOP_ID, "branch": "multi-process",
                                            "previous": 190})
        self.assertTrue(text.endswith("}\n"))
        self.assertEqual(validate.read_change_record(path, text),
                         (self.REFERENCE[190], (DESKTOP_ID, DESKTOP_ID, "multi-process", 190)))

    def test_inputs_outside_the_encoding_are_refused(self):
        for destination, source, branch, previous in ((f"0{DESKTOP_ID}", DESKTOP_ID, "b", 0), (DESKTOP_ID, -1, "b", 0),
                                                      (DESKTOP_ID, DESKTOP_ID, "b", "01"), (DESKTOP_ID, DESKTOP_ID, "a\nb", 0),
                                                      (DESKTOP_ID, DESKTOP_ID, "", 0), (DESKTOP_ID, DESKTOP_ID, "a..b", 0),
                                                      (DESKTOP_ID, DESKTOP_ID, "refs/heads/../x", 0)):
            with self.subTest(branch=branch, previous=previous), self.assertRaises(ValueError):
                validate.change_id(destination, source, branch, previous)
            with self.subTest(branch=branch, previous=previous, record=True), self.assertRaises(ValueError):
                validate.change_record(destination, source, branch, previous)

    def test_a_record_outside_the_seven_fields_is_refused(self):
        path, text = self.record(0)
        good = json.loads(text)
        changed = [dict(good, format=2), dict(good, format=True), dict(good, format=1.0), dict(good, format="1"),
                   dict(good, algorithm="sha256"), dict(good, destination=0), dict(good, destination=str(DESKTOP_ID)),
                   dict(good, source=-1), dict(good, previous=-1), dict(good, previous=True), dict(good, branch=["x"]),
                   dict(good, change=good["change"].upper()), dict(good, change=self.REFERENCE[190]),
                   dict(good, previous=190), dict(good, number=51), {k: v for k, v in good.items() if k != "branch"}]
        texts = ["", "not json", "[]", *(json.dumps(value) for value in changed),
                 text.replace('"format": 1,', '"format": 1, "format": 1,')]
        for bad in texts:
            with self.subTest(text=bad), self.assertRaises(ValueError):
                validate.read_change_record(path, bad)
        for bad_path in (f"docs/changes/{self.REFERENCE[190]}.json", f"eng/changes/{self.REFERENCE[0]}.json",
                         f"docs/changes/{self.REFERENCE[0].upper()}.json", "docs/changes/notes.txt", ""):
            with self.subTest(path=bad_path), self.assertRaises(ValueError):
                validate.read_change_record(bad_path, text)

    def test_any_layout_or_order_of_the_seven_fields_reads_the_same(self):
        path, text = self.record(190)
        value = json.loads(text)
        for layout in (text, json.dumps(value, indent=2), json.dumps(dict(reversed(list(value.items())))),
                       "\n  " + json.dumps(value, separators=(" , ", " : ")) + "\n\n"):
            with self.subTest(text=layout):
                self.assertEqual(validate.read_change_record(path, layout)[0], self.REFERENCE[190])

    def test_the_reused_branch_gives_0_then_190_and_a_retry_keeps_190(self):
        github = self.github(listed(190, "multi-process"), listed(196, "multi-process", state="merged"))
        self.assertEqual(self.problems(github, 190, self.record(0)), [])
        self.assertEqual(self.problems(github, 196, self.record(190)), [])
        # A retry reads the same history again: still 190, still the same identifier.
        self.assertEqual(self.problems(github, 196, self.record(190)), [])

    def test_a_stale_copied_missing_or_extra_record_is_refused(self):
        github = self.github(listed(190, "multi-process"), listed(196, "multi-process"), listed(201, "other-branch"))
        stale = self.problems(github, 196, self.record(0))                   # #190's record carried into #196
        self.assertEqual(len(stale), 1)
        self.assertIn(f"adds docs/changes/{self.REFERENCE[0]}.json, but pull request #196 needs "
                      f"docs/changes/{self.REFERENCE[190]}.json", stale[0])
        self.assertIn("branch 'multi-process', previous pull request 190", stale[0])
        copied = self.problems(github, 201, self.record(190))                # #196's record copied to another branch
        self.assertIn("branch 'other-branch', previous pull request 0", copied[0])
        self.assertIn("adds no change record", self.problems(github, 196)[0])
        self.assertIn("adds 2 change records", self.problems(github, 196, self.record(190), self.record(5))[0])
        self.assertIn("is not a change record's path", self.problems(github, 196, ("docs/changes/notes.txt", "x\n"))[0])
        self.assertIn("edits, removes", self.problems(github, 196, self.record(190), removed=[self.record(7)[0]])[0])
        path, text = self.record(190)
        self.assertIn("does not hold exactly", self.problems(github, 196, (path, text.replace('"format": 1', '"format": "1"')))[0])

    def test_reopening_the_same_pull_request_after_a_later_one_keeps_its_identifier(self):
        # #196 closed, #205 opened from the same branch, then #196 reopened: only pull requests below #196 count for it.
        github = self.github(listed(190, "multi-process"), listed(196, "multi-process", state="open"),
                             listed(205, "multi-process"))
        self.assertEqual(self.problems(github, 196, self.record(190)), [])
        self.assertEqual(self.problems(github, 205, self.record(196)), [])
        self.assertTrue(self.problems(github, 205, self.record(190)))

    def test_overlapping_branches_have_their_own_records(self):
        github = self.github(listed(210, "audio-fix", state="open"), listed(211, "video-fix", state="open"))
        self.assertEqual(self.problems(github, 210, self.record(0, "audio-fix")), [])
        self.assertEqual(self.problems(github, 211, self.record(0, "video-fix")), [])
        self.assertNotEqual(self.record(0, "audio-fix")[0], self.record(0, "video-fix")[0])
        self.assertTrue(self.problems(github, 211, self.record(0, "audio-fix")))

    def test_the_source_repository_and_every_base_branch_count_by_numeric_id(self):
        # A fork's branch of the same name is another source; an earlier pull request into fast from this source counts.
        github = self.github(listed(220, "audio-fix", repository=FORK_ID), listed(221, "audio-fix", base="fast"),
                             listed(222, "audio-fix", state="open"), listed(223, "audio-fix", repository=FORK_ID, state="open"))
        self.assertEqual(self.problems(github, 222, self.record(221, "audio-fix")), [])
        self.assertEqual(self.problems(github, 223, self.record(220, "audio-fix", source=FORK_ID)), [])
        self.assertNotEqual(self.record(220, "audio-fix", source=FORK_ID), self.record(220, "audio-fix"))
        self.assertNotEqual(self.record(0, "audio-fix", destination=WEBSITE_ID), self.record(0, "audio-fix"))

    def test_a_same_named_branch_from_a_deleted_repository_is_refused(self):
        github = self.github(listed(230, "audio-fix", repository=None), listed(231, "audio-fix", state="open"))
        self.assertIn("#230 from a branch named 'audio-fix' has no head repository",
                      " ".join(self.problems(github, 231, self.record(0, "audio-fix"))))

    def test_an_incomplete_history_is_read_again_then_refused(self):
        pulls = [listed(190, "multi-process"), listed(196, "multi-process")]
        github = self.github(*pulls)
        github.listings = [pulls[1:]] * 3                                    # a page of the listing lost, every read
        github.counts = [2, 2] * 3
        with self.assertRaisesRegex(validate.Unreadable, "incomplete in 3 reads"):
            self.problems(github, 196, self.record(190))
        github.listings = [pulls + [pulls[1]]] * 3                           # a pull request listed twice, every read
        github.counts = [3, 3] * 3
        with self.assertRaisesRegex(validate.Unreadable, r"listed 3 \(2 distinct\)"):
            self.problems(github, 196, self.record(190))
        github.listings = [validate.Unreadable("could not read the repository's pull requests from GitHub: HTTP 502")]
        with self.assertRaises(validate.Unreadable):
            self.problems(github, 196, self.record(190))
        github.listings, github.history = [], [pulls[0]]                     # the pull request itself missing
        github.details[196] = pulls[1]
        self.assertIn("#196 is not in GitHub's pull request history", self.problems(github, 196, self.record(190))[0])

    def test_a_missing_row_offset_by_a_concurrent_pull_request_is_never_accepted_and_a_stable_read_recovers(self):
        # GitHub counts 2; while the listing is read #250 opens, so the listing loses #190 to a shifted page but gains
        # #250 (still 2 rows, all distinct), and the count after is 3. Accepting that read would give #196 previous 0.
        pulls = [listed(190, "multi-process"), listed(196, "multi-process"), listed(250, "unrelated", state="open")]
        github = self.github(*pulls)
        github.listings = [pulls[1:]]
        github.counts = [2, 3]
        self.assertEqual(self.problems(github, 196, self.record(190)), [])   # the second, stable read: 190
        self.assertEqual(github.listings, [])
        github.listings, github.counts = [pulls[1:]], [2, 3]
        self.assertTrue(self.problems(github, 196, self.record(0)))          # #190's record still refused

    def test_preparing_names_the_next_pull_request_or_the_open_one(self):
        github = self.github(listed(190, "multi-process"))
        github.details.clear()
        self.assertEqual(validate.prepared_change(github, DESKTOP_ID, "multi-process"),
                         (self.REFERENCE[190], (DESKTOP_ID, DESKTOP_ID, "multi-process", 190), None))
        github.history.append(listed(196, "multi-process", state="open"))            # #196 opened: the record is its own
        self.assertEqual(validate.prepared_change(github, DESKTOP_ID, "multi-process")[2], 196)
        self.assertEqual(validate.prepared_change(github, DESKTOP_ID, "multi-process")[0], self.REFERENCE[190])
        self.assertEqual(validate.prepared_change(github, DESKTOP_ID, "never-used")[1][3], 0)
        github.history.append(listed(197, "multi-process", base="fast", state="open"))
        with self.assertRaisesRegex(validate.Unreadable, r"\[196, 197\] are open .*--pull"):
            validate.prepared_change(github, DESKTOP_ID, "multi-process")
        self.assertEqual(validate.prepared_change(github, DESKTOP_ID, "multi-process", 196)[0], self.REFERENCE[190])
        with self.assertRaisesRegex(validate.Unreadable, "#190 is not from"):
            validate.prepared_change(github, FORK_ID, "multi-process", 190)

    def test_prepare_writes_the_record_the_pull_request_check_then_accepts(self):
        with History() as history:
            github = FakeGitHub()
            github.history = [listed(190, "multi-process")]
            history.git("checkout", "-q", "-b", "multi-process")
            (Path(history.root) / "docs").mkdir()
            path, text = self.record(190)
            with history.published():
                out = io.StringIO()
                self.assertEqual(validate.main(["prepare"], github=github, out=out), 0, out.getvalue())
                self.assertIn(f"wrote {path}: change {self.REFERENCE[190]}, for the next pull request", out.getvalue())
                self.assertEqual((Path(history.root) / path).read_text(encoding="utf-8"), text)
                # Run again, the same record is kept; a different file at its path is never overwritten.
                self.assertEqual(validate.main(["prepare"], github=github, out=io.StringIO()), 0)
                history.git("add", path)
                head = history.commit("the change")
                github.history.append(listed(196, "multi-process", state="open"))
                github.details[196] = github.history[-1]
                self.assertEqual(validate.change_problems(github, 196, head, history.base), [])
                self.assertEqual(validate.added_change(history.base, head)[:3],
                                 (path, history.git("rev-parse", f"{head}:{path}"), self.REFERENCE[190]))
                self.assertIsNone(validate.added_change(history.base, history.base))
                with self.assertRaises(validate.Unreadable):
                    validate.added_change(history.base, "0" * 40)
                (Path(history.root) / path).write_text("{}\n", encoding="utf-8")
                self.assertEqual(validate.main(["prepare"], github=github, out=io.StringIO()), 2)
                self.assertEqual((Path(history.root) / path).read_text(encoding="utf-8"), "{}\n")

    def test_prepare_runs_for_another_repository_s_checkout_and_writes_only_inside_it(self):
        # main selects the checkout for the rest of the process (validate.checkout): restored after, so no later test
        # reads git in this test's deleted repository.
        with History() as history, tempfile.TemporaryDirectory() as elsewhere, patch.object(validate, "checkout", None):
            history.git("remote", "add", "origin", "https://github.com/denice-aios/denice-ai.git")
            history.git("checkout", "-q", "-b", "audio-fix")
            (Path(history.root) / "docs").mkdir()
            reader, root = validate.selected_records("denice-aios/denice-ai", history.root, "prepare", None)
            self.assertIs(type(reader), validate.Reader)
            self.assertEqual(root, Path(history.root).resolve())
            for refused in ("pr", "range", "complete", "arrival"):
                with self.subTest(command=refused), self.assertRaises(validate.Unreadable):
                    validate.selected_records("denice-aios/denice-ai", history.root, refused, None)
            github = FakeGitHub()
            github.repositories = {None: WEBSITE_ID}
            out = io.StringIO()
            with patch.object(validate, "selected_records", return_value=(github, root)):
                self.assertEqual(validate.main(["--repository", "denice-aios/denice-ai", "--checkout", history.root,
                                                "prepare"], out=out), 0, out.getvalue())
            path, text = validate.change_record(WEBSITE_ID, WEBSITE_ID, "audio-fix", 0)
            self.assertEqual((Path(history.root) / path).read_text(encoding="utf-8"), text)
            # The record, docs/changes or docs leading out of the checkout: refused, nothing written there.
            (Path(history.root) / path).unlink()
            os.symlink(Path(elsewhere) / "record.json", Path(history.root) / path)
            with patch.object(validate, "selected_records", return_value=(github, root)):
                self.assertEqual(validate.main(["prepare"], out=io.StringIO()), 2)
            self.assertFalse((Path(elsewhere) / "record.json").exists())
            os.unlink(Path(history.root) / path)
            os.rmdir(Path(history.root) / "docs" / "changes")
            os.symlink(elsewhere, Path(history.root) / "docs" / "changes")
            with patch.object(validate, "selected_records", return_value=(github, root)):
                self.assertEqual(validate.main(["prepare"], out=io.StringIO()), 2)
            os.unlink(Path(history.root) / "docs" / "changes")
            os.rmdir(Path(history.root) / "docs")
            os.symlink(elsewhere, Path(history.root) / "docs")
            with patch.object(validate, "selected_records", return_value=(github, root)):
                self.assertEqual(validate.main(["prepare"], out=io.StringIO()), 2)
            self.assertEqual(os.listdir(elsewhere), [])

    def test_prepare_makes_the_record_s_missing_folders_inside_the_checkout_and_nothing_else(self):
        path, text = validate.change_record(WEBSITE_ID, WEBSITE_ID, "audio-fix", 0)
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder).resolve() / "checkout"
            root.mkdir()
            # A checkout with no docs/ (the website's): docs/ and docs/changes/ are made, then the record.
            self.assertEqual(validate.write_change_record(root, path, text), root / path)
            self.assertEqual((root / path).read_text(encoding="utf-8"), text)
            self.assertEqual(validate.write_change_record(root, path, text), root / path)     # kept as it is
            with self.assertRaises(validate.Unreadable):
                validate.write_change_record(root, path, text + " ")                          # never overwritten
            self.assertEqual((root / path).read_text(encoding="utf-8"), text)
            # docs/changes/ only missing: made; docs/ or docs/changes/ a file or a link: refused, nothing made.
            for name, arrange in (("docs/changes missing", lambda r: (r / "docs").mkdir()),
                                  ("docs a file", lambda r: (r / "docs").write_text("x")),
                                  ("docs/changes a file", lambda r: ((r / "docs").mkdir(), (r / "docs" / "changes").write_text("x"))),
                                  ("docs a link", lambda r: (r / "docs").symlink_to(Path(folder) / "outside", target_is_directory=True)),
                                  ("docs/changes a link", lambda r: ((r / "docs").mkdir(), (r / "docs" / "changes").symlink_to(
                                      Path(folder) / "outside", target_is_directory=True)))):
                with self.subTest(name):
                    shutil.rmtree(root)
                    root.mkdir()
                    (Path(folder) / "outside").mkdir(exist_ok=True)
                    arrange(root)
                    if name == "docs/changes missing":
                        validate.write_change_record(root, path, text)
                        self.assertEqual((root / path).read_text(encoding="utf-8"), text)
                    else:
                        with self.assertRaises(validate.Unreadable):
                            validate.write_change_record(root, path, text)
                    self.assertEqual(list((Path(folder) / "outside").iterdir()), [])

    @staticmethod
    def change_with(history, github, number, ref, files):
        head = carry_change(history, github, number, history.base, ref=ref)
        for name, text in files.items():
            add_record(history, name, text)
        return history.commit(f"{ref}'s change") if files else head

    def test_independent_pull_requests_merge_in_either_order_with_no_conflict_each_adding_its_own_record(self):
        for first, second in ((301, 302), (302, 301)):
            with self.subTest(first=first), History() as history:
                github = FakeGitHub()
                heads = {301: self.change_with(history, github, 301, "audio-fix", {"one": "1\n"}),
                         302: self.change_with(history, github, 302, "video-fix", {"two": "2\n"})}
                with history.published():
                    merged = history.merge("working", heads[first], {"number": first})
                    self.assertEqual(validate.change_problems(github, first, heads[first], history.base), [])
                    # The second, checked against working after the first: no refresh, no conflict, its own record.
                    self.assertEqual(validate.change_problems(github, second, heads[second], merged), [])
                    landed = history.merge("working", heads[second], {"number": second})
                    self.assertEqual(history.git("diff", "--name-only", "--diff-filter=U"), "")
                    self.assertEqual(validate.added_change(merged, landed)[:2], validate.added_change(history.base, heads[second])[:2])
                    self.assertEqual(len(history.git("ls-tree", "-r", "--name-only", landed, "docs/changes").split()), 2)
                    # The first's record in the second's place is refused.
                    self.assertTrue(validate.change_problems(github, second, heads[first], history.base))

    def test_a_merge_group_must_hold_each_entry_s_record_byte_for_byte(self):
        with History() as history:
            github = FakeGitHub()
            head = self.change_with(history, github, 301, "audio-fix", {})
            with history.published():
                path = validate.added_change(history.base, head)[0]
                group = history.merge("working", head, {"number": 301})
                self.assertEqual(validate.group_record_problems(head, history.base, group), [])
                history.git("checkout", "-q", "--detach", group)
                add_record(history, path, (Path(history.root) / path).read_text(encoding="utf-8") + " ")
                altered = history.commit("the group's record altered")
                self.assertIn("does not hold", validate.group_record_problems(head, history.base, altered)[0])

    def landed(self, damage=None):
        """#482 from branch x merged into working as GitHub's queue merges it; `damage(github, history, head, merge)`
        changes anything before the writer's check, which is returned with the merge."""
        with History() as history:
            github = history.github()
            before = history.tip("working")
            head = carry_change(history, github, 482, before)
            merge = history.merge("working", head, {"number": 482, "mergedAt": "2026-12-30T12:00:00Z"})
            github.details[482].update(state="closed", merged=True, merge_commit_sha=merge)
            github.details[482]["head"]["sha"] = head
            github.details[482]["head"]["repo"]["full_name"] = "/".join(validate.REPOSITORY)
            # GitHub's push of the merge, as the queue merges, and the queue's CI run of #482's entry that tested it.
            github.pushes[("working", merge)] = {"activity_type": "merge_queue_merge", "before": before, "after": merge}
            github.queue_run_list = {merge: [queue_run(merge, 482, before)]}
            github.attempt_gates = {(QUEUE_RUN, 1): [gate_job(merge)]}
            if damage:
                damage(github, history, head, merge)
            with history.published():
                return validate.landed_change(github, before, merge), merge, head

    def landed_parts(self, call, damage=None):
        """landed()'s merge of #482, with `call(github, before, merge, head)` in place of landed_change."""
        with History() as history:
            github = history.github()
            before = history.tip("working")
            head = carry_change(history, github, 482, before)
            merge = history.merge("working", head, {"number": 482, "mergedAt": "2026-12-30T12:00:00Z"})
            github.details[482].update(state="closed", merged=True, merge_commit_sha=merge)
            github.details[482]["head"]["sha"] = head
            github.details[482]["head"]["repo"]["full_name"] = "/".join(validate.REPOSITORY)
            github.pushes[("working", merge)] = {"activity_type": "merge_queue_merge", "before": before, "after": merge}
            if damage:
                damage(github, history, head, merge)
            with history.published():
                return call(github, before, merge, head)

    def test_the_landed_pull_request_and_its_identifier_are_checked_without_any_ci_run(self):
        """Website's writer uses these two parts with its own pull request evidence: they read no CI run, read the
        commit's pull requests once, and refuse what landed_change refuses for them."""
        reads = []

        def call(github, before, merge, head):
            listing = github.pulls_for_commit
            github.pulls_for_commit = lambda sha: reads.append(sha) or listing(sha)
            github.queue_runs = lambda sha: self.fail("landed_pull_request read a CI run")
            github.gate_jobs = lambda run, attempt: self.fail("landed_pull_request read a gate job")
            found, problems = validate.landed_pull_request(github, "working", before, merge)
            change, more = validate.landed_identifier(github, 482, merge)
            return found, problems, change, more, head, merge
        found, problems, change, more, head, merge = self.landed_parts(call)
        self.assertEqual(problems, [])
        self.assertEqual((found[0], found[2], found[1]["merge_commit_sha"]), (482, head, merge))
        self.assertEqual((change, more), (validate.change_id(DESKTOP_ID, DESKTOP_ID, "x", 0), []))
        self.assertEqual(reads, [merge])        # one complete listing names and counts the pull request

        def refused(damage, text, branch="working"):
            found, problems = self.landed_parts(
                lambda github, before, merge, head: validate.landed_pull_request(github, branch, before, merge), damage)
            self.assertIsNone(found)
            self.assertTrue(any(text in problem for problem in problems), problems)
        refused(None, "0 merged pull requests into fast", branch="fast")
        refused(lambda github, history, head, merge: github.commits.__setitem__(merge, []), "associates 0 merged")
        refused(lambda github, history, head, merge: github.commits[merge].append({"number": 483, "mergedAt": "2026-12-30T12:00:01Z"}),
                "associates 2 merged")
        refused(lambda github, history, head, merge: github.details[482].update(merge_commit_sha="0" * 40),
                "is not this repository's change merged into working")
        refused(lambda github, history, head, merge: github.details[482]["base"]["repo"].update(id=WEBSITE_ID),
                f"merged into repository {WEBSITE_ID}")
        # A push problem alone keeps the pull request found: the caller refuses on any problem.
        found, problems = self.landed_parts(
            lambda github, before, merge, head: validate.landed_pull_request(github, "working", before, merge),
            lambda github, history, head, merge: github.pushes.pop(("working", merge)))
        self.assertIsNotNone(found)
        self.assertTrue(problems)
        found, problems = self.landed_parts(
            lambda github, before, merge, head: validate.landed_pull_request(github, "working", head, merge))
        self.assertIsNone(found)
        self.assertIn("is not a merge of working's previous tip", problems[0])
        # The identifier: another pull request's (stale) file is refused, and the identifier is withheld.
        change, more = self.landed_parts(
            lambda github, before, merge, head: validate.landed_identifier(github, 482, merge),
            lambda github, history, head, merge: github.history.insert(0, listed(481, "x", state="merged")))
        self.assertIsNone(change)
        self.assertIn("but pull request #482 needs", more[0])

    def test_the_desktop_writer_still_needs_the_queue_run_that_tested_the_merge(self):
        def no_run(github, history, head, merge):
            github.queue_run_list = {merge: []}
        (found, problems), *_ = self.landed(no_run)
        self.assertIsNone(found)
        self.assertIn("0 merge-queue CI runs tested", " ".join(problems))

    def test_the_writer_checks_the_landed_file_against_the_merged_pull_request_on_its_own(self):
        (found, problems), merge, head = self.landed()
        self.assertEqual(problems, [])
        self.assertEqual(found, (482, validate.change_id(DESKTOP_ID, DESKTOP_ID, "x", 0),
                                 {"run": QUEUE_RUN, "attempt": 1, "gate_job": GATE_JOB}))

        def stale(github, history, head, merge):
            github.history.insert(0, listed(481, "x", state="merged"))      # #482 needs previous 481
        (found, problems), *_ = self.landed(stale)
        self.assertIsNone(found)
        self.assertIn("previous pull request 481", problems[0])

        def unrelated(github, history, head, merge):
            github.details[482]["head"]["ref"] = "y"                         # a new, unrelated identifier for y
        self.assertTrue(self.landed(unrelated)[0][1])

        def not_merged_here(github, history, head, merge):
            github.details[482]["merge_commit_sha"] = "0" * 40
        self.assertIn("is not this repository's change merged into working", self.landed(not_merged_here)[0][1][0])

        def no_pull_request(github, history, head, merge):
            github.commits[merge] = []
        self.assertIn("associates 0 merged pull requests", self.landed(no_pull_request)[0][1][0])

        def two_pull_requests(github, history, head, merge):
            github.commits[merge].append({"number": 483, "mergedAt": "2026-12-30T12:00:01Z"})
        self.assertIn("associates 2 merged pull requests", self.landed(two_pull_requests)[0][1][0])

        def another_repository(github, history, head, merge):
            github.details[482]["base"]["repo"]["id"] = WEBSITE_ID
        self.assertIn(f"merged into repository {WEBSITE_ID}, not this repository ({DESKTOP_ID})",
                      self.landed(another_repository)[0][1][0])

        def another_landed_file(github, history, head, merge):
            # The landed record is not the pull request's: the merge carries the record #481's history gave.
            github.history.insert(0, listed(481, "x", state="merged"))
        self.assertIn("but pull request #482 needs docs/changes/", self.landed(another_landed_file)[0][1][0])

        def unreadable(github, history, head, merge):
            github.listings = [validate.Unreadable("HTTP 502")] * 3
        with self.assertRaises(validate.Unreadable):
            self.landed(unreadable)

    def test_the_writer_waits_for_the_entry_s_queue_run_still_running_then_checks_it_in_full(self):
        """GitHub merges a queue group once its gate passes, while the rest of the run (record among it) still runs, and
        the writer starts with the push: the entry's one run is read again, 30 seconds apart, until it finishes, then
        every check applies. Anything but that one run still running returns at once."""
        def listings(*shapes):
            """A damage making the entry's run read as each shape in turn (status, conclusion and any other fields over
            the finished, successful run), the last shape for every later read; the reads are counted."""
            reads = []
            def damage(github, history, head, merge):
                done = queue_run(merge, 482, history.git("rev-parse", f"{merge}^1"))
                def queue_runs(sha):
                    reads.append(sha)
                    shape = shapes[min(len(reads), len(shapes)) - 1]
                    if isinstance(shape, Exception):
                        raise shape
                    return [{**done, **item} for item in shape]
                github.queue_runs = queue_runs
            return damage, reads
        running = {"status": "in_progress", "conclusion": None}
        with patch.object(validate, "_pause") as pause:
            damage, reads = listings([running], [{"status": "queued", "conclusion": None}], [{}])
            (found, problems), merge, _ = self.landed(damage)
        self.assertEqual(problems, [])
        self.assertEqual(found[2], {"run": QUEUE_RUN, "attempt": 1, "gate_job": GATE_JOB})
        self.assertEqual(reads, [merge] * 3)
        self.assertEqual(pause.call_args_list, [call(validate.QUEUE_RUN_PAUSE)] * 2)
        # A passing run waits for nothing.
        with patch.object(validate, "_pause") as pause:
            damage, reads = listings([{}])
            (found, problems), *_ = self.landed(damage)
        self.assertEqual((problems, len(reads), pause.call_count), ([], 1, 0))
        # Finished after the wait, the run is checked as any other: a failure or a later attempt without its gate fails.
        with patch.object(validate, "_pause"):
            damage, _ = listings([running], [{"conclusion": "failure"}])
            self.assertIn("with conclusion failure, not a success", self.landed(damage)[0][1][0])
            damage, _ = listings([running], [{"run_attempt": 2}])
            self.assertIn("attempt 2 of merge-queue run", self.landed(damage)[0][1][0])
        # Returned at once, with no wait: a failed or cancelled run, no run, two runs, another entry's run.
        for shape, reason in (([{"conclusion": "failure"}], "with conclusion failure"),
                              ([{"conclusion": "cancelled"}], "with conclusion cancelled"),
                              ([], "0 merge-queue CI runs tested"),
                              ([running, running], "2 merge-queue CI runs tested"),
                              ([{**running, "head_branch": "gh-readonly-queue/working/pr-483-" + "4" * 40}], "tested gh-readonly-queue/working/pr-483-")):
            with self.subTest(reason=reason), patch.object(validate, "_pause") as pause:
                damage, reads = listings(shape)
                (found, problems), *_ = self.landed(damage)
                self.assertIsNone(found)
                self.assertTrue(any(reason in problem for problem in problems), problems)
                self.assertEqual((len(reads), pause.call_count), (1, 0))
        # The same run on every read: one that changes identity while awaited is refused.
        with patch.object(validate, "_pause") as pause:
            damage, reads = listings([running], [{"id": QUEUE_RUN + 1}])
            (found, problems), *_ = self.landed(damage)
        self.assertIsNone(found)
        self.assertIn(f"merge-queue run {QUEUE_RUN} of gh-readonly-queue/working/pr-482-", problems[0])
        self.assertIn(f"became run {QUEUE_RUN + 1}", problems[0])
        self.assertEqual((len(reads), pause.call_count), (2, 1))
        # GitHub that cannot be read while waiting stops the wait at once.
        with patch.object(validate, "_pause") as pause:
            damage, reads = listings([running], validate.Unreadable("HTTP 502"))
            with self.assertRaises(validate.Unreadable):
                self.landed(damage)
        self.assertEqual((len(reads), pause.call_count), (2, 1))

    def test_the_writer_binds_the_push_the_pull_request_and_the_merge_queue_run_that_tested_it(self):
        def refused(damage, reason):
            (found, problems), *_ = self.landed(damage)
            self.assertIsNone(found, reason)
            self.assertTrue(any(reason in problem for problem in problems), problems)

        def runs(*listed):
            def damage(github, history, head, merge):
                github.queue_run_list = {merge: [change(merge, history) for change in listed]}
            return damage

        def gate(**fields):
            def damage(github, history, head, merge):
                github.attempt_gates = {(QUEUE_RUN, 1): [{**gate_job(merge), **fields}]}
            return damage

        refused(runs(), "0 merge-queue CI runs tested")
        both = lambda merge, history: queue_run(merge, 482, history.git("rev-parse", f"{merge}^1"))
        refused(runs(both, lambda merge, history: {**both(merge, history), "id": QUEUE_RUN + 1}), "2 merge-queue CI runs tested")
        refused(runs(lambda merge, history: queue_run(merge, 483, history.git("rev-parse", f"{merge}^1"))),
                "not gh-readonly-queue/working/pr-482-")
        refused(runs(lambda merge, history: queue_run(merge, 482, "1" * 40)), "not gh-readonly-queue/working/pr-482-")
        refused(runs(lambda merge, history: {**both(merge, history), "conclusion": "failure"}), "with conclusion failure, not a success")
        # Still running after every read of the wait: refused as it stands, after 40 reads 30 seconds apart.
        with patch.object(validate, "_pause") as pause:
            refused(runs(lambda merge, history: {**both(merge, history), "status": "in_progress", "conclusion": None}),
                    "is in_progress with conclusion None")
        self.assertEqual(pause.call_args_list, [call(validate.QUEUE_RUN_PAUSE)] * (validate.QUEUE_RUN_READS - 1))
        # A later attempt is the one that counts: its gate must have passed in that attempt.
        refused(runs(lambda merge, history: {**both(merge, history), "run_attempt": 2}), "attempt 2 of merge-queue run")
        refused(gate(conclusion="skipped"), "with conclusion skipped, not a success")
        refused(gate(conclusion="failure"), "with conclusion failure, not a success")
        refused(gate(run_attempt=2), "is not attempt 1 of run")
        refused(gate(head_sha="2" * 40), "is not attempt 1 of run")
        refused(gate(run_id=QUEUE_RUN + 1), "is not attempt 1 of run")

        def no_gate(github, history, head, merge):
            github.attempt_gates = {}
        refused(no_gate, "has 0 gate jobs, not one")

        def no_push(github, history, head, merge):
            github.pushes = {}
        refused(no_push, "GitHub records no push of")

        def forced(github, history, head, merge):
            github.pushes[("working", merge)]["activity_type"] = "force_push"
        refused(forced, "was force-pushed to working")

        def from_elsewhere(github, history, head, merge):
            github.pushes[("working", merge)]["before"] = "3" * 40
        refused(from_elsewhere, "before the push, not at")

        def taken_back(github, history, head, merge):
            history.git("update-ref", "refs/heads/working", history.git("rev-parse", f"{merge}^1"))
        refused(taken_back, "is not on working's first-parent line")

        def unreadable_runs(github, history, head, merge):
            github.queue_run_list = {merge: validate.Unreadable("HTTP 502")}
        with self.assertRaises(validate.Unreadable):
            self.landed(unreadable_runs)

        # A successful retry (the run's second attempt, its gate passed there) and a late writer (working has moved on
        # since, by a later merge) are both shown.
        def retried(github, history, head, merge):
            github.queue_run_list = {merge: [{**queue_run(merge, 482, history.git("rev-parse", f"{merge}^1")), "run_attempt": 2}]}
            github.attempt_gates = {(QUEUE_RUN, 1): [{**gate_job(merge), "conclusion": "failure"}],
                                    (QUEUE_RUN, 2): [{**gate_job(merge), "run_attempt": 2, "id": GATE_JOB + 1}]}
        (found, problems), *_ = self.landed(retried)
        self.assertEqual(problems, [])
        self.assertEqual(found[2], {"run": QUEUE_RUN, "attempt": 2, "gate_job": GATE_JOB + 1})

        def moved_on(github, history, head, merge):
            later = history.head(merge, "a later change")
            history.merge("working", later, {"number": 490, "mergedAt": "2026-12-30T13:00:00Z"})
        (found, problems), *_ = self.landed(moved_on)
        self.assertEqual(problems, [])
        self.assertEqual(found[0], 482)

    def test_the_landed_merge_must_add_the_pull_request_s_record_byte_for_byte(self):
        """The record tested is the record that landed: a merge adding the pull request's record with any byte changed
        (still a valid record of the same change) withholds the identifier; the unchanged merge gives it."""
        with History() as history:
            github = history.github()
            before = history.tip("working")
            head = carry_change(history, github, 482, before)
            with history.published():
                path, blob = validate.added_change(before, head)[:2]
                text = history.git("cat-file", "blob", blob) + "\n"
            history.git("checkout", "-q", "working")
            history.git("merge", "-q", "--no-ff", "--no-commit", head)
            add_record(history, path, text.replace('"format": 1', '"format":  1'))
            history.git("commit", "-q", "-m", "Merge pull request #482")
            altered = history.git("rev-parse", "HEAD")
            with history.published():
                self.assertNotEqual(validate.added_change(before, altered)[1], blob)
                change, problems = validate.landed_identifier(github, 482, altered)
                self.assertIsNone(change)
                self.assertIn("byte for byte", problems[0])
                history.git("reset", "-q", "--hard", before)
                merge = history.merge("working", head, {"number": 482})
                self.assertEqual(validate.landed_identifier(github, 482, merge),
                                 (validate.added_change(before, head)[2], []))

    def test_a_two_entry_merge_group_checks_each_entry_s_own_record(self):
        """GitHub's merge queue can test several entries in one group (the group commits chained: working's tip, then
        each entry's head merged in turn): each entry must add its own record and the group must hold it byte for byte;
        an entry carrying another entry's record is refused though the group merges cleanly (the same file added twice
        with the same bytes)."""
        for copied in (False, True):
            with self.subTest(copied=copied), History() as history:
                github = history.github(*feature_and_task(approve_task=False))
                base = history.tip("working")
                first = carry_change(history, github, 301, base, "the first change", ref="audio-fix")
                second = carry_change(history, github, 302, base, "the second change", ref="video-fix")
                if copied:
                    history.git("checkout", "-q", "--detach", base)
                    add_record(history, *validate.change_record(DESKTOP_ID, DESKTOP_ID, "audio-fix", 0))
                    second = history.commit("the second change carrying the first's record")
                github.queue["working"] = [{**merged(301, GOOD_BODY, merged_at=None, head="audio-fix"), "head_sha": first},
                                           {**merged(302, GOOD_BODY, merged_at=None, head="video-fix"), "head_sha": second}]
                history.git("checkout", "-q", "working")
                history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #301 (queue)", first)
                history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #302 (queue)", second)
                group = history.git("rev-parse", "HEAD")
                history.git("reset", "-q", "--hard", base)
                with history.published(), rules({"start": "2026-12-01T00:00:00Z", "exempt-prs": []})[0], rules()[1]:
                    code, out = run(github, "range", "--base-sha", base, "--head-sha", group, "--base", "origin/working",
                                    "--branch", "working", "--queue")
                self.assertIn("the 2 pull request(s)", out)
                # The work rules' own findings (#411's text has no approval) are the same either way; only the
                # records differ.
                self.assertNotRegex(out, r"PR #301: .*docs/changes/")
                self.assertNotIn("does not hold", out)
                if copied:
                    self.assertEqual(code, 1, out)
                    self.assertIn("PR #302: the change adds docs/changes/", out)
                    self.assertIn("but pull request #302 needs docs/changes/", out)
                else:
                    self.assertNotRegex(out, r"PR #302: .*docs/changes/")

    def test_a_push_of_two_queue_merges_at_once_is_refused_by_the_writer(self):
        """A batched push (two merges landing in one push) is never observed, but the writer stays closed to it: the
        pushed commit is no merge of working's previous tip, so neither change is numbered from that push."""
        with History() as history:
            github = history.github()
            before = history.tip("working")
            first = carry_change(history, github, 301, before, "the first change", ref="audio-fix")
            second = carry_change(history, github, 302, before, "the second change", ref="video-fix")
            inner = history.merge("working", first, {"number": 301})
            outer = history.merge("working", second, {"number": 302})
            with history.published():
                found, problems = validate.landed_pull_request(github, "working", before, outer)
                self.assertIsNone(found)
                self.assertIn("is not a merge of working's previous tip", problems[0])
                self.assertIsNone(validate.landed_change(github, before, outer)[0])
                self.assertIn("is not a merge of working's previous tip", validate.landed_change(github, before, outer)[1][0])
                self.assertEqual(history.git("rev-parse", f"{outer}^1"), inner)

    def test_the_writer_refuses_a_push_that_is_no_merge_of_working_s_previous_tip(self):
        with History() as history:
            github = history.github()
            before = history.tip("working")
            head = carry_change(history, github, 482, before)
            with history.published():
                self.assertIn("is not a merge of working's previous tip", validate.landed_change(github, before, head)[1][0])
                other = history.merge("working", head, {"number": 482, "mergedAt": "2026-12-30T12:00:00Z"})
                self.assertIn("is not a merge", validate.landed_change(github, head, other)[1][0])

    def test_work_check_refuses_a_pull_request_into_working_carrying_another_change_s_file(self):
        def stale(github, history, head):
            # #481 from branch x merged before #482: #482 needs previous 481, but its head carries #481's file.
            github.history.insert(0, listed(481, "x", state="merged"))
        code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY, setup=stale)
        self.assertEqual(code, 1, out)
        self.assertIn("pull request #482 needs", out)
        self.assertIn("previous pull request 481", out)


class SynchronizationInputs(unittest.TestCase):
    """The shared synchronization checks take the release registry and product from their caller, exactly as
    eng/release-versions.sh carry takes them (this repository's checks from the configuration it already has,
    release_inputs; another repository passes its own): nothing else is read for them, and only carry's success shows a
    synchronization."""

    def test_carry_is_asked_with_the_caller_s_registry_and_product_only(self):
        calls = []
        answers = iter([0, 1])

        def carry(argv, **kwargs):
            calls.append((argv, kwargs["cwd"]))
            return subprocess.CompletedProcess(argv, next(answers), "", "")
        with patch.object(validate.subprocess, "run", side_effect=carry), patch.object(validate, "checkout", "/repo"):
            self.assertTrue(validate.pure_synchronization("c" * 40, "working", "-", "https://example.invalid/r.git", "site"))
            self.assertFalse(validate.carries_urgent_fix("c" * 40, "working", "b" * 40, "https://example.invalid/r.git", "site"))
        script = str(Path(validate.__file__).resolve().parent.parent / "release-versions.sh")
        self.assertEqual(calls, [(["bash", script, "carry", "https://example.invalid/r.git", "site", "c" * 40, "working", "-"], "/repo"),
                                 (["bash", script, "carry", "https://example.invalid/r.git", "site", "c" * 40, "working", "b" * 40], "/repo")])

    def test_missing_inputs_or_a_check_that_cannot_run_show_no_synchronization(self):
        with patch.object(validate.subprocess, "run", side_effect=AssertionError("carry was run")):
            for registry, product in ((None, "site"), ("r.git", None), ("", "site"), ("r.git", "")):
                with self.subTest(registry=registry, product=product):
                    self.assertFalse(validate.pure_synchronization("c" * 40, "working", "-", registry, product))
        with patch.object(validate.subprocess, "run", side_effect=OSError("no bash")):
            self.assertFalse(validate.pure_synchronization("c" * 40, "working", "-", "r.git", "site"))

    def test_this_repository_s_checks_take_them_from_the_configuration_it_has(self):
        with tempfile.TemporaryDirectory() as folder, patch.object(validate, "checkout", folder):
            self.assertEqual(validate.release_inputs(), ("https://github.com/denice-aios/denice.git", None))
            (Path(folder) / "eng").mkdir()
            for text in ("not json", "[]", '{"product": 7}', '{"product": ""}', "{}"):
                with self.subTest(text=text):
                    (Path(folder) / "eng/release-versions-import.json").write_text(text, encoding="utf-8")
                    self.assertEqual(validate.release_inputs()[1], None)
            (Path(folder) / "eng/release-versions-import.json").write_text('{"product": "denice", "base": "x"}',
                                                                              encoding="utf-8")
            self.assertEqual(validate.release_inputs(), ("https://github.com/denice-aios/denice.git", "denice"))
        self.assertEqual(validate.release_inputs()[1],
                         json.loads((HERE.parent / "release-versions-import.json").read_text(encoding="utf-8"))["product"])


class NumberingFailsClosed(unittest.TestCase):
    """The change identifier is no work rule: a stale, copied or missing change record fails the pull request check
    and the merge queue check whether or not enforcement has started (eng/work/enforcement.json absent: work problems are
    report only), and for an exempt pull request too; a valid identifier leaves unrelated problems report only."""

    @staticmethod
    def stale(github, history, head):
        github.history.insert(0, listed(481, "x", state="merged"))      # #482 needs previous 481; its file says 0

    @staticmethod
    def copied(github, history, head):
        github.details[482]["head"]["ref"] = "y"                         # GitHub's branch is y; the file is x's

    def test_a_bad_identifier_fails_the_pull_request_check_with_enforcement_off(self):
        for name, options in (("stale", {"setup": self.stale}), ("copied", {"setup": self.copied}),
                              ("missing", {"change": False})):
            with self.subTest(name):
                code, out = pr(FakeGitHub(*feature_and_task()), GOOD_BODY, enforcement=None, **options)
                self.assertEqual(code, 1, out)
                self.assertIn("BLOCKED: the change record (docs/changes/<change>.json) is checked whether or not", out)
                self.assertNotIn("REPORT ONLY", out)

    def test_the_record_and_the_job_s_annotations_block_on_a_bad_identifier_with_enforcement_off(self):
        """work.json carries the identifier problem among its problems (eng/work/release.py gate_problems refuses any
        record whose problems are not empty), the command fails (the work-check job fails with it), and in GitHub Actions
        the identifier problem is an error while an unrelated work problem stays a notice."""
        with tempfile.TemporaryDirectory() as folder:
            record = Path(folder) / "work.json"
            errors = io.StringIO()
            with patch.dict(os.environ, {"GITHUB_ACTIONS": "true"}), patch.object(sys, "stderr", errors):
                code, out = pr(FakeGitHub(*feature_and_task(approve_task=False)), GOOD_BODY, enforcement=None,
                               setup=self.stale, record=record)
            written = json.loads(record.read_text(encoding="utf-8"))
        self.assertEqual(code, 1, out)
        self.assertFalse(written["enforced"])
        numbering = [p for p in written["problems"] if "but pull request #482 needs docs/changes/" in p]
        self.assertEqual(len(numbering), 1, written["problems"])
        self.assertTrue(any(p.startswith("#411: the public text has no approval.") for p in written["problems"]),
                        written["problems"])
        self.assertIn(f"::error::{numbering[0]}", errors.getvalue())
        self.assertIn("::notice::#411: the public text has no approval.", errors.getvalue())

    def test_a_bad_identifier_fails_an_exempt_pull_request(self):
        exempt = {"start": "2026-12-01T00:00:00Z", "exempt-prs": [482]}
        for name, options in (("stale", {"setup": self.stale}), ("copied", {"setup": self.copied}),
                              ("missing", {"change": False})):
            with self.subTest(name):
                code, out = pr(FakeGitHub(*feature_and_task()), "no work block", enforcement=exempt, **options)
                self.assertEqual(code, 1, out)
                self.assertIn("is exempt", out)
                self.assertIn("pull request #482", out)
        self.assertEqual(pr(FakeGitHub(*feature_and_task()), "no work block", enforcement=exempt)[0], 0)

    def test_a_valid_identifier_leaves_unrelated_problems_report_only(self):
        code, out = pr(FakeGitHub(*feature_and_task(approve_task=False)), GOOD_BODY, enforcement=None)
        self.assertEqual(code, 0, out)
        self.assertIn("#411: the public text has no approval.", out)
        self.assertIn("REPORT ONLY", out)
        self.assertNotIn("docs/changes/", out)

    def queue(self, damage=None, change=True):
        with History() as history:
            github = history.github(*feature_and_task(approve_task=False))
            if change:
                head = carry_change(history, github, 482, history.tip("working"), "change")
            else:
                head = history.head(history.tip("working"), "change")
                github.history.append(listed(482, "x", state="open"))
                github.details[482] = github.history[-1]
            if damage:
                damage(github, history, head)
            github.queue["working"] = [{**merged(482, GOOD_BODY, merged_at=None), "head_sha": head}]
            history.git("checkout", "-q", "working")
            history.git("merge", "-q", "--no-ff", "-m", "Merge pull request #482 (queue)", head)
            group = history.git("rev-parse", "HEAD")
            history.git("reset", "-q", "--hard", "HEAD^")
            with history.published(), rules(None)[0], rules()[1]:
                return run(github, "range", "--base-sha", history.tip("working"), "--head-sha", group,
                           "--base", "origin/working", "--branch", "working", "--queue")

    def test_a_bad_identifier_fails_the_merge_queue_with_enforcement_off(self):
        for name, options in (("stale", {"damage": self.stale}), ("copied", {"damage": self.copied}),
                              ("missing", {"change": False})):
            with self.subTest(name):
                code, out = self.queue(**options)
                self.assertEqual(code, 1, out)
                self.assertIn("PR #482: ", out)
                self.assertIn("BLOCKED: the change record", out)
        code, out = self.queue()
        self.assertEqual(code, 0, out)
        self.assertIn("PR #482: #411: the public text has no approval.", out)
        self.assertIn("REPORT ONLY", out)


class GitHubReads(unittest.TestCase):
    """The GitHub calls UAT makes, answered in the shapes GitHub's REST API returns (artifact listings, artifact zips,
    collaborator permission), so the code that reads them runs as it does in CI."""

    HEAD = "c" * 40

    def answer(self, listings, zips, runs, permission=None):
        def fake(args, capture_output, text=False):
            path = args[2].split("/", 3)[3]
            if path.startswith("actions/artifacts?name="):
                name = path.split("=")[1].split("&")[0]
                page = int(path.rsplit("page=", 1)[1])
                body = json.dumps({"artifacts": listings.get((name, page), [])})
            elif path.startswith("actions/artifacts/") and path.endswith("/zip"):
                return subprocess.CompletedProcess(args, 0, zips[int(path.split("/")[2])], b"")
            elif path.startswith("actions/runs/"):
                body = json.dumps(runs[int(path.split("/")[2])])
            elif path.startswith("collaborators/"):
                body = json.dumps(permission)
            else:
                raise AssertionError(f"unexpected call {path}")
            return subprocess.CompletedProcess(args, 0, body, "")
        return patch.object(validate.subprocess, "run", side_effect=fake)

    def artifact(self, number, run, head, created, expired=False):
        return {"id": number, "name": "diagnostics-linux", "expired": expired, "created_at": created,
                "workflow_run": {"id": run, "head_sha": head, "head_branch": "x"}}

    def test_reads_the_sidecars_of_this_commit_s_ci_runs_only(self):
        sidecar = json.dumps({"os": "linux", "features": [410], "head_sha": self.HEAD, "result": "PASS",
                              "recording_sha256": "d" * 64, "run_attempt": 1})
        listings = {("diagnostics-linux", 1): [
            self.artifact(1, 501, self.HEAD, "2026-12-26T18:00:00Z"),
            self.artifact(2, 502, "e" * 40, "2026-12-26T17:00:00Z"),                    # another commit
            self.artifact(3, 503, self.HEAD, "2026-12-26T16:00:00Z"),                   # another workflow
            self.artifact(4, 504, self.HEAD, "2026-12-26T15:00:00Z", expired=True)]}    # gone
        zips = {1: zipped({"diagnostics-linux.json": sidecar, "diagnostics-linux.mp4": "video"}),
                3: zipped({"diagnostics-linux.json": sidecar})}
        runs = {501: {"path": ".github/workflows/ci.yml"}, 503: {"path": ".github/workflows/other.yml"}}
        with self.answer(listings, zips, runs):
            found = validate.GitHub().recordings(self.HEAD, "2026-12-26T09:00:00-06:00")
        self.assertEqual([(s["run_id"], s["artifact_os"], s["recording_sha256"]) for s in found], [(501, "linux", "d" * 64)])

    def test_reads_back_to_the_commit_s_date_across_time_zones(self):
        # The commit was made at 09:00 at UTC-6, which is 15:00 UTC: an artifact from 14:30 UTC is older than the commit
        # and ends the listing, while one from 15:30 UTC is not (comparing the text would stop at neither).
        full = [self.artifact(100 + i, 600 + i, "e" * 40, "2026-12-26T15:30:00Z") for i in range(100)]
        listings = {("diagnostics-linux", 1): full,
                    ("diagnostics-linux", 2): [self.artifact(9, 609, "e" * 40, "2026-12-26T14:30:00Z")] + full[:99]}
        calls = []
        with self.answer(listings, {}, {}) as run:
            validate.GitHub().recordings(self.HEAD, "2026-12-26T09:00:00-06:00")
            calls = [c.args[0][2] for c in run.call_args_list if "diagnostics-linux&" in c.args[0][2]]
        self.assertEqual([c.rsplit("page=", 1)[1] for c in calls], ["1", "2"], "page 2 holds an older artifact and ends it")

    def test_the_pull_request_history_is_every_page_and_its_count_is_github_s_total(self):
        pages = [[{"number": n} for n in range(1, 101)], [{"number": 101}]]

        def fake(args, capture_output, text=False):
            if args[2] == "graphql":
                self.assertIn("pullRequests(states: [OPEN, CLOSED, MERGED]) { totalCount }", args[4])
                return subprocess.CompletedProcess(args, 0, json.dumps({"data": {"repository": {"pullRequests": {"totalCount": 101}}}}), "")
            if args[2] == "repos/denice-aios/denice":
                return subprocess.CompletedProcess(args, 0, json.dumps({"id": DESKTOP_ID}), "")
            self.assertEqual(args[:3], ["gh", "api", "--paginate"])
            self.assertTrue(args[3].endswith("/pulls?state=all&sort=created&direction=asc&per_page=100"), args[3])
            return subprocess.CompletedProcess(args, 0, "\n".join(json.dumps(page) for page in pages), "")
        with patch.object(validate.subprocess, "run", side_effect=fake):
            reader = validate.Reader("denice-aios", "denice")
            self.assertEqual([p["number"] for p in reader.all_pulls()], list(range(1, 102)))
            self.assertEqual(reader.pull_count(), 101)
            self.assertEqual(reader.repository_id(), DESKTOP_ID)

        def no_count(args, capture_output, text=False):
            return subprocess.CompletedProcess(args, 0, json.dumps({"data": {"repository": None}}), "")
        with patch.object(validate.subprocess, "run", side_effect=no_count), self.assertRaises(validate.Unreadable):
            validate.Reader("denice-aios", "denice").pull_count()

    def test_the_writer_reads_every_page_of_a_commit_s_pull_requests_and_queue_runs_and_one_attempt_s_jobs(self):
        sha = "e" * 40
        pr = lambda n: {"number": n, "body": "", "created_at": "2026-12-30T00:00:00Z", "merged_at": None,
                        "head": {"ref": "x", "sha": "1" * 40}, "base": {"ref": "working"}}
        answers = {
            f"commits/{sha}/pulls?per_page=100&page=1": [pr(n) for n in range(1, 101)],
            f"commits/{sha}/pulls?per_page=100&page=2": [pr(101)],
            f"actions/workflows/ci.yml/runs?head_sha={sha}&event=merge_group&per_page=100&page=1": {"workflow_runs": [
                {"id": 1, "path": validate.CI_WORKFLOW, "event": "merge_group", "head_sha": sha},
                {"id": 2, "path": ".github/workflows/other.yml", "event": "merge_group", "head_sha": sha},
                {"id": 3, "path": validate.CI_WORKFLOW, "event": "push", "head_sha": sha}]},
            "actions/runs/1/attempts/2/jobs?per_page=100&page=1": {"jobs": [{"id": 7, "name": "gate"}, {"id": 8, "name": "linux"}]},
        }
        calls = []

        def fake(args, capture_output, text=False):
            path = args[-1].split("/", 3)[3]
            calls.append(path)
            if path not in answers:
                raise AssertionError(f"unexpected call {path}")
            return subprocess.CompletedProcess(args, 0, json.dumps(answers[path]), "")
        with patch.object(validate.subprocess, "run", side_effect=fake):
            reader = validate.Reader("denice-aios", "denice")
            self.assertEqual([p["number"] for p in reader.pulls_for_commit(sha)], list(range(1, 102)))
            self.assertEqual([run["id"] for run in reader.queue_runs(sha)], [1], "only CI's own merge-queue runs of the commit")
            self.assertEqual([job["id"] for job in reader.gate_jobs(1, 2)], [7], "the gate jobs of exactly that attempt")
        self.assertEqual(len(calls), 4)

    def test_a_landed_push_is_looked_for_in_every_page_of_the_branch_s_activity(self):
        sha = "f" * 40
        pages = [[{"after": "1" * 40, "activity_type": "push"}] * 100, [{"after": sha, "activity_type": "merge_queue_merge",
                                                                          "before": "2" * 40}]]
        calls = []

        def fake(args, capture_output, text=False):
            calls.append(args)
            path = args[-1].split("/", 3)[3]
            self.assertEqual(path, "activity?ref=refs/heads/fast&per_page=100")
            body = "\n".join(json.dumps(page) for page in pages) if "--paginate" in args else json.dumps(pages[0])
            return subprocess.CompletedProcess(args, 0, body, "")
        with patch.object(validate.subprocess, "run", side_effect=fake):
            self.assertIsNone(validate.GitHub().branch_push("fast", sha), "an arriving push reads only the newest page")
            self.assertEqual(validate.GitHub().branch_push("fast", sha, history=True)["before"], "2" * 40)
        self.assertEqual(["--paginate" in c for c in calls], [False, True])

    @staticmethod
    def evidence_answer(run, attempt, name, artifacts, zips):
        """GitHub's answers for evidence_file: the run's attempt, the run's artifacts called `name` (the only listing
        asked for) and each artifact's zip. The CI units' `attempt: true` marks are read from .github/ci-units.yml first,
        before GitHub's answers stand in for every command."""
        validate.attempt_artifacts()

        def fake(args, capture_output, text=False):
            path = args[2].split("/", 3)[3]
            if path == f"actions/runs/{run}/attempts/{attempt['number']}":
                body = json.dumps(attempt)
            elif path == f"actions/runs/{run}/artifacts?name={name}&per_page=100":
                body = json.dumps({"artifacts": [a for a in artifacts if a["name"] == name]})
            elif path.endswith("/zip"):
                return subprocess.CompletedProcess(args, 0, zips[int(path.split("/")[2])], b"")
            else:
                raise AssertionError(f"unexpected call {path}")
            return subprocess.CompletedProcess(args, 0, body, "")
        return patch.object(validate.subprocess, "run", side_effect=fake)

    def test_the_agreed_evidence_file_is_read_from_ci_s_run_of_the_change(self):
        named = pullrequest.Evidence(501, 2, "evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", "0" * 64)
        report = b'{"target": "linux-arm64"}'
        zips = {7: zipped({"rust-coverage-linux-arm64.json": report})}
        ours = {"number": 2, "path": ".github/workflows/ci.yml", "head_sha": self.HEAD}
        live = [{"id": 7, "name": "evidence-rust-linux-arm64-2", "expired": False}]
        for attempt, artifacts, expected in (
                (ours, live, (hashlib.sha256(report).hexdigest(), None)),
                ({**ours, "path": ".github/workflows/other.yml"}, live, (None, "run 501 is not CI (.github/workflows/ci.yml)")),
                ({**ours, "head_sha": "e" * 40}, live, (None, "run 501 built eeeeeeeeeeee, not the change under review "
                                                            "(cccccccccccc)")),
                (ours, [{**live[0], "expired": True}], (None, "run 501 has no live artifact evidence-rust-linux-arm64-2, the "
                                                              "evidence-rust-linux-arm64 artifact attempt 2 uploaded")),
                (ours, live, None)):
            with self.subTest(attempt=attempt, artifacts=artifacts), \
                    self.evidence_answer(501, attempt, "evidence-rust-linux-arm64-2", artifacts, zips):
                if expected is None:
                    named_missing = pullrequest.Evidence(501, 2, "evidence-rust-linux-arm64", "other.json", "0" * 64)
                    self.assertEqual(validate.GitHub().evidence_file(named_missing, self.HEAD),
                                     (None, "artifact evidence-rust-linux-arm64-2 of run 501 holds no other.json"))
                else:
                    self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD), expected)

    def test_the_agreed_evidence_file_is_read_from_the_named_attempt_only(self):
        """Each attempt uploads <artifact>-<attempt>: the Evidence line's attempt 1 reads evidence-rust-linux-arm64-1 whatever
        attempt 2 or a same-named artifact without the attempt holds, attempt 1 with no upload of its own has no file
        (attempt 2's is never read in its place), and two live artifacts of attempt 1's name are refused. No time is
        read: the attempt's answer carries none."""
        named = pullrequest.Evidence(501, 1, "evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", "0" * 64)
        first, second = b'{"target": "linux-arm64", "take": 1}', b'{"target": "linux-arm64", "take": 2}'
        zips = {7: zipped({"rust-coverage-linux-arm64.json": first}), 8: zipped({"rust-coverage-linux-arm64.json": second})}
        attempt_one = {"number": 1, "path": ".github/workflows/ci.yml", "head_sha": self.HEAD}
        rerun = {"id": 8, "name": "evidence-rust-linux-arm64-2", "expired": False}
        unsuffixed = {"id": 8, "name": "evidence-rust-linux-arm64", "expired": False}
        own = {"id": 7, "name": "evidence-rust-linux-arm64-1", "expired": False}
        with self.evidence_answer(501, attempt_one, "evidence-rust-linux-arm64-1", [rerun, unsuffixed, own], zips):
            self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD), (hashlib.sha256(first).hexdigest(), None))
        with self.evidence_answer(501, attempt_one, "evidence-rust-linux-arm64-1", [rerun, unsuffixed], zips):
            self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD),
                             (None, "run 501 has no live artifact evidence-rust-linux-arm64-1, the evidence-rust-linux-arm64 artifact "
                                    "attempt 1 uploaded"))
        with self.evidence_answer(501, attempt_one, "evidence-rust-linux-arm64-1", [own, {**own, "id": 8}], zips):
            self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD),
                             (None, "run 501 has 2 live artifacts named evidence-rust-linux-arm64-1, so the file cannot be told "
                                    "apart"))

    LISTING = "actions/workflows/ci.yml/runs?branch=working&event=push"

    def push_runs(self, runs, jobs, calls):
        """GitHub's answers to completion recovery's walk: the push runs' pages in `runs` ({page: [run]}) and each run's
        jobs pages in `jobs` ({(run, page): [job]}), a page not given empty; a string in a page's place is gh's error
        for it. Each path asked for is added to `calls`."""
        def fake(args, capture_output, text=False):
            path = args[2].split("/", 3)[3]
            calls.append(path)
            base, page = path.rsplit("&per_page=100&page=", 1)
            if base == self.LISTING:
                key, listed = "workflow_runs", runs.get(int(page), [])
            elif match := re.fullmatch(r"actions/runs/(\d+)/jobs\?filter=all", base):
                key, listed = "jobs", jobs.get((int(match.group(1)), int(page)), [])
            else:
                raise AssertionError(f"unexpected call {path}")
            if isinstance(listed, str):
                return subprocess.CompletedProcess(args, 1, "", listed)
            return subprocess.CompletedProcess(args, 0, json.dumps({key: listed}), "")
        return patch.object(validate.subprocess, "run", side_effect=fake)

    def test_the_last_completed_push_is_found_past_the_first_page_of_runs_and_of_jobs(self):
        """Completion recovery pages through the push runs and each run's jobs of every attempt: run 800 is on the runs'
        second page, and its successful work-complete job (attempt 2's, after attempt 1's failed one) on its jobs'
        second page. Run 1000, this push's own, is never taken; the 99 runs before 800 have a skipped work-complete."""
        runs = {1: [push_run(1000 - i, f"{1000 - i:040x}", conclusion="failure") for i in range(100)],
                2: [push_run(800, "8" * 40)]}
        jobs = {(1000 - i, 1): work_complete("skipped") for i in range(1, 100)}
        jobs |= {(800, 1): [{"name": "work-complete", "conclusion": "failure"}] + [{"name": f"build-{i}"} for i in range(99)],
                 (800, 2): [{"name": "work-complete", "conclusion": "success"}]}
        calls = []
        with self.push_runs(runs, jobs, calls):
            start = validate.GitHub().completion_start("working", 1000)
        self.assertEqual((start.kind, start.commit, start.run), (validate.COMPLETED, "8" * 40, 800))
        self.assertEqual([run for run, _ in start.passed], list(range(999, 900, -1)))
        self.assertNotIn("actions/runs/1000/jobs?filter=all&per_page=100&page=1", calls, "this push's own run is skipped")
        self.assertEqual(calls[-1], "actions/runs/800/jobs?filter=all&per_page=100&page=2")

    def test_a_push_run_page_that_fails_past_the_first_fails_the_walk(self):
        """The first page's 100 runs wrote no completion records and the second page cannot be read: where their work
        begins cannot be recovered."""
        runs = {1: [push_run(1000 - i, f"{1000 - i:040x}", conclusion="failure") for i in range(1, 101)],
                2: "HTTP 502: Bad Gateway"}
        jobs = {(1000 - i, 1): work_complete("skipped") for i in range(1, 101)}
        with self.push_runs(runs, jobs, []), self.assertRaises(validate.Unreadable) as raised:
            validate.GitHub().completion_start("working", 1000)
        self.assertIn("run 1000 cannot recover the work its completion records cover: page 2 of the push runs of working "
                      "could not be read (could not read the push runs of working from GitHub: HTTP 502: Bad Gateway), so "
                      "the walk back, past run(s) 999, 998,", str(raised.exception))

    def test_a_branch_without_an_earlier_push_run_is_the_first_that_can_write_records(self):
        calls = []
        with self.push_runs({1: [push_run(1000, "a" * 40)]}, {}, calls):
            self.assertEqual(validate.GitHub().completion_start("working", 1000), validate.CompletionStart(validate.FIRST))
        self.assertEqual(calls, [f"{self.LISTING}&per_page=100&page=1"])

    def test_a_per_attempt_artifact_is_read_by_the_named_attempt_s_upload(self):
        """.github/ci-units.yml marks a Rust gate leg's evidence `attempt: true`, so attempt 2's is
        evidence-rust-linux-arm64-2, never the same name without the attempt."""
        self.assertIn("evidence-rust-linux-arm64", validate.attempt_artifacts())
        named = pullrequest.Evidence(501, 2, "evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", "0" * 64)
        own, other = b'{"take": 2}', b'{"take": "unsuffixed"}'
        zips = {7: zipped({"rust-coverage-linux-arm64.json": own}), 8: zipped({"rust-coverage-linux-arm64.json": other})}
        attempt = {"number": 2, "path": ".github/workflows/ci.yml", "head_sha": self.HEAD}
        artifacts = [{"id": 8, "name": "evidence-rust-linux-arm64", "expired": False},
                     {"id": 7, "name": "evidence-rust-linux-arm64-2", "expired": False}]
        with self.evidence_answer(501, attempt, "evidence-rust-linux-arm64-2", artifacts, zips):
            self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD), (hashlib.sha256(own).hexdigest(), None))

    def test_a_plain_artifact_is_read_by_its_exact_name(self):
        """An artifact .github/ci-units.yml does not mark `attempt: true` (a target's coverage-json-<rid>) has one name in
        its run: the Evidence line's attempt adds nothing to it, an attempt-suffixed name is never read in its place, and
        the run's expired or duplicate copies are refused as for any artifact."""
        self.assertNotIn("coverage-json-linux-arm64", validate.attempt_artifacts())
        named = pullrequest.Evidence(501, 2, "coverage-json-linux-arm64", "coverage-linux-arm64.json", "0" * 64)
        report, decoy = b'{"target": "linux-arm64"}', b'{"target": "suffixed"}'
        zips = {7: zipped({"coverage-linux-arm64.json": report}), 8: zipped({"coverage-linux-arm64.json": decoy})}
        attempt = {"number": 2, "path": ".github/workflows/ci.yml", "head_sha": self.HEAD}
        plain = {"id": 7, "name": "coverage-json-linux-arm64", "expired": False}
        suffixed = {"id": 8, "name": "coverage-json-linux-arm64-2", "expired": False}
        for artifacts, expected in (
                ([suffixed, plain], (hashlib.sha256(report).hexdigest(), None)),
                ([suffixed, {**plain, "expired": True}], (None, "run 501 has no live artifact coverage-json-linux-arm64")),
                ([plain, {**plain, "id": 8}], (None, "run 501 has 2 live artifacts named coverage-json-linux-arm64, so the "
                                                     "file cannot be told apart"))):
            with self.subTest(artifacts=artifacts), \
                    self.evidence_answer(501, attempt, "coverage-json-linux-arm64", artifacts, zips):
                self.assertEqual(validate.GitHub().evidence_file(named, self.HEAD), expected)

    @staticmethod
    def fields_answer(names, sees=True, more=False, options=({"name": "In review"}, {"name": "Approved"})):
        """GitHub's answer to the repository's issue-field query; a field of another type is an empty node, and Work
        approval offers `options` (In review and Approved unless given)."""
        def field(n):
            return {} if not n else {"name": n, "options": list(options) if n == "Work approval" else []}
        return {"data": {"repository": {"viewerCanSeeIssueFields": sees,
                                        "issueFields": {"pageInfo": {"hasNextPage": more},
                                                        "nodes": [field(n) for n in names]}}}}

    FIELDS = fields_answer.__func__(["Priority", None, "Work approval"])

    def graphql_answers(self, issue_body, fields=None):
        """GitHub's answers to the field query and the issue query, told apart by the query text."""
        def fake(args, capture_output, text=False):
            query = next(arg for arg in args if arg.startswith("query="))
            body = json.dumps(fields or self.FIELDS) if "issueFields(first" in query else issue_body
            return subprocess.CompletedProcess(args, 0, body, "")
        return patch.object(validate.subprocess, "run", side_effect=fake)

    def test_a_token_that_cannot_see_the_field_cannot_read_any_approval(self):
        raw = node(410, "Feature", TABS, children=[(411, "Task")])
        issue = json.dumps({"data": {"repository": {"issue": raw}}})
        for answer, refusal in (
                (self.fields_answer(["Priority"]), "this token cannot see the Work approval issue field, so"),
                (self.fields_answer(["Priority"], more=True), r"Work approval issue field \(the list continues"),
                (self.fields_answer(["Work approval"], sees=False), "viewerCanSeeIssueFields is False"),
                (self.fields_answer(["Work approval"], sees=None), "viewerCanSeeIssueFields is None"),
                (self.fields_answer(["Work approval"], options=({"name": "Approved"},)),
                 r"offers Approved, not In review and Approved \(missing In review\)"),
                (self.fields_answer(["Work approval"], options=({"name": "In review"}, {"name": "Done"})),
                 "missing Approved"),
                (self.fields_answer(["Work approval"], options=()), "offers no options this token can read"),
                ({"data": {"repository": {"viewerCanSeeIssueFields": True, "issueFields": {
                    "pageInfo": {"hasNextPage": False}, "nodes": [{"name": "Work approval"}]}}}},
                 "offers no options this token can read"),
                ({"data": {"repository": {"viewerCanSeeIssueFields": True}}}, "could not read the repository's issue fields"),
                ({"data": {"repository": {"viewerCanSeeIssueFields": True, "issueFields": None}}},
                 "could not read the repository's issue fields"),
                ({"data": {"repository": None}}, "could not read the repository's issue fields")):
            with self.subTest(refusal), self.graphql_answers(issue, answer):
                validate.GitHub.sees_work_approval.cache_clear()
                with self.assertRaisesRegex(validate.Unreadable, refusal):
                    validate.GitHub().issue(410)
        validate.GitHub.sees_work_approval.cache_clear()
        with self.graphql_answers(issue):
            self.assertIsNone(validate.GitHub().issue(410).work_approval, "visible and unset reads as unset")

    def test_an_unset_work_approval_reads_as_unset_and_a_hidden_one_cannot_be_read(self):
        def issue_answer(values):
            raw = node(410, "Feature", TABS, children=[(411, "Task")])
            raw["issueFieldValues"] = values
            raw["comments"]["pageInfo"] = {"hasNextPage": False, "endCursor": None}
            return json.dumps({"data": {"repository": {"issue": raw}}})
        last = {"hasNextPage": False}
        for values, readable in (({"pageInfo": last, "nodes": []}, True), (None, False),
                                 ({"pageInfo": last, "nodes": None}, False),
                                 ({"pageInfo": last, "nodes": [{"name": "Approved", "field": None}]}, False),
                                 ({"pageInfo": last, "nodes": [{}]}, False),
                                 ({"pageInfo": last, "nodes": [{"__typename": "IssueFieldDateValue",
                                                                "field": {"name": "Start date"}}]}, True),
                                 ({"pageInfo": last, "nodes": [{"__typename": "IssueFieldTextValue",
                                                                "field": {"name": "Work approval"}}]}, False),
                                 ({"pageInfo": {"hasNextPage": True}, "nodes": []}, False),
                                 ({"nodes": []}, False)):
            with self.subTest(values=values), self.graphql_answers(issue_answer(values)):
                if readable:
                    self.assertIsNone(validate.GitHub().issue(410).work_approval)
                else:
                    with self.assertRaisesRegex(validate.Unreadable, "Work approval is unknown"):
                        validate.GitHub().issue(410)
        raw = json.loads(issue_answer({"pageInfo": last, "nodes": []}))
        raw["data"]["repository"]["issue"]["subIssues"]["pageInfo"]["hasNextPage"] = True
        with self.graphql_answers(json.dumps(raw)):
            with self.assertRaisesRegex(validate.Unreadable, "#410's sub-issues did not all arrive in one page"):
                validate.GitHub().issue(410)

    def test_a_reviewer_may_decide_with_maintain_or_admin_access_only(self):
        for role, permission, allowed in (("admin", "admin", True), ("maintain", "write", True),
                                          ("write", "write", False), ("triage", "read", False), ("read", "read", False)):
            with self.subTest(role=role), self.answer({}, {}, {}, {"permission": permission, "role_name": role}):
                self.assertEqual(validate.GitHub().may_decide("reviewer"), allowed)


# A neutral example of another repository read with these rules (validate.py selected_records).
EXAMPLE = ("example-org", "example-site")


class ExampleGitHub(FakeGitHub):
    """The example repository's records, each issue naming it as its repository, its releases left unread as Reader
    leaves them."""
    owner, name = EXAMPLE
    released_requirements = validate.Reader.released_requirements
    unjudged = validate.Reader.unjudged

    def issue(self, number):
        return validate.issue_from_graphql(self.nodes[number], EXAMPLE)

    def all_issues(self):
        return [validate.issue_from_graphql(n, EXAMPLE) for n in self.nodes.values()]


class RepositorySelection(unittest.TestCase):
    """Another repository is read only when named with its checkout, only by all-open, without --base and through a
    reader that cannot write; git reads its checkout, and its decision references must name it."""

    def setUp(self):
        self.folders = []

    def tearDown(self):
        for folder in self.folders:
            shutil.rmtree(folder, ignore_errors=True)

    def checkout(self, origin=None, git=True):
        """A new folder, as a git checkout with `origin` as its origin remote when given."""
        folder = Path(tempfile.mkdtemp()).resolve()
        self.folders.append(folder)
        if git:
            subprocess.run(["git", "-C", str(folder), "init", "-q"], check=True, capture_output=True)
        if origin:
            subprocess.run(["git", "-C", str(folder), "remote", "add", "origin", origin], check=True, capture_output=True)
        return folder

    def select(self, named, root, command="all-open", base=None):
        return validate.selected_records(named, None if root is None else str(root), command, base)

    @contextlib.contextmanager
    def inside(self, folder):
        before = os.getcwd()
        os.chdir(folder)
        try:
            yield
        finally:
            os.chdir(before)

    def test_without_a_repository_only_the_rules_own_checkout_is_read_and_only_from_inside_it(self):
        rules = self.checkout()
        with patch.object(validate.workitem, "ROOT", rules):
            with self.inside(rules):
                github, folder = self.select(None, None)
                self.assertIs(type(github), validate.GitHub)
                self.assertEqual(((github.owner, github.name), folder), (validate.REPOSITORY, None))
            with self.inside(self.checkout()):
                with self.assertRaisesRegex(validate.Unreadable, "runs outside the checkout holding these rules"):
                    self.select(None, None)
        pinned = self.checkout(git=False)
        with patch.object(validate.workitem, "ROOT", pinned), self.inside(pinned):
            with self.assertRaisesRegex(validate.Unreadable, "--repository <owner>/<name> --checkout <dir>"):
                self.select(None, None)

    def test_the_repository_and_its_checkout_are_named_together(self):
        folder = self.checkout("https://github.com/example-org/example-site.git")
        for named, root in (("example-org/example-site", None), (None, folder)):
            with self.subTest(named=named, root=root):
                with self.assertRaisesRegex(validate.Unreadable, "give both"):
                    self.select(named, root)
        for named in ("example-site", "example-org/example-site/extra", "/example-site", "example org/site"):
            with self.subTest(named=named):
                with self.assertRaisesRegex(validate.Unreadable, "is not <owner>/<name>"):
                    self.select(named, folder)

    def test_another_repository_is_read_only_by_all_open_without_base_through_a_reader_that_cannot_write(self):
        folder = self.checkout("https://github.com/example-org/example-site.git")
        github, root = self.select("example-org/example-site", folder)
        self.assertIs(type(github), validate.Reader)
        self.assertFalse(hasattr(github, "post_comment"))
        self.assertFalse(hasattr(github, "draft_release"))
        self.assertEqual(((github.owner, github.name), root), (EXAMPLE, folder))
        for command in ("issue", "request", "task-request", "pr", "range", "pulls", "complete"):
            with self.subTest(command):
                with self.assertRaisesRegex(validate.Unreadable, "only all-open, without --base"):
                    self.select("example-org/example-site", folder, command)
        with self.assertRaisesRegex(validate.Unreadable, "only all-open, without --base"):
            self.select("example-org/example-site", folder, base="origin/main")
        with self.assertRaisesRegex(ValueError, "is read with Reader"):
            validate.GitHub(*EXAMPLE)

    def test_the_checkout_must_be_the_top_of_a_checkout_whose_origin_names_the_repository(self):
        for origin in ("https://github.com/example-org/example-site", "https://github.com/Example-Org/Example-Site.git",
                       "git@github.com:example-org/example-site.git", "ssh://git@github.com/example-org/example-site.git"):
            with self.subTest(origin):
                self.assertIs(type(self.select("example-org/example-site", self.checkout(origin))[0]), validate.Reader)
        other = self.checkout("https://github.com/example-org/another-site.git")
        nested = self.checkout("https://github.com/example-org/example-site.git") / "nested"
        nested.mkdir()
        for root, why in ((other, "is of https://github.com/example-org/another-site.git, not example-org/example-site"),
                          (nested, "is not the top of a git checkout"),
                          (self.checkout(), "could not read the origin"),
                          (self.checkout(git=False) / "missing", "is not a folder"),
                          (self.checkout("https://example.com/example-org/example-site.git"), "not example-org")):
            with self.subTest(why):
                with self.assertRaisesRegex(validate.Unreadable, why):
                    self.select("example-org/example-site", root)

    def test_git_reads_the_selected_checkout(self):
        folder = self.checkout("https://github.com/example-org/example-site.git")
        self.assertEqual(validate.checkout_root(), validate.workitem.ROOT)
        with patch.object(validate, "checkout", folder):
            self.assertEqual(validate.git("remote", "get-url", "origin", what="read the origin").strip(),
                             "https://github.com/example-org/example-site.git")

    def test_main_refuses_another_repository_before_reading_anything(self):
        folder = self.checkout("https://github.com/example-org/example-site.git")
        only_all_open = ("example-org/example-site is not denice-aios/denice: only all-open, without --base, which only "
                         "reports, and prepare, which writes only that checkout's change record, run for another "
                         "repository\n")
        with patch.object(validate, "checkout", None), patch.object(validate, "Reader", side_effect=AssertionError), \
                patch.object(validate, "GitHub", side_effect=AssertionError):
            for argv, refusal in ((["--repository", "example-org/example-site", "--checkout", str(folder), "complete",
                                    "--base-sha", "a", "--head-sha", "b", "--base", "a", "--branch", "working", "--run",
                                    "1", "--attempt", "1", "--post"], only_all_open),
                                  (["--repository", "example-org/example-site", "--checkout", str(folder), "all-open",
                                    "--base", "origin/main"], only_all_open),
                                  (["--repository", "example-org/example-site", "all-open"],
                                   "--repository and --checkout name the repository to read together: give both\n")):
                with self.subTest(argv[4] if len(argv) > 4 else argv[-1]):
                    out = io.StringIO()
                    self.assertEqual(validate.main(argv, out=out), 2)
                    # Refused with its reason alone: no reader or writer was made, so no command ran and nothing
                    # was read or written.
                    self.assertEqual(out.getvalue(), refusal)

    def test_all_open_reads_the_selected_repository_and_its_decision_references(self):
        """A resolution recorded with a reference counts only when the reference names the repository the issue is in:
        one naming Denice's repository for the example's issue leaves the challenge standing."""
        folder = self.checkout("https://github.com/example-org/example-site.git")
        raw = approved(node(31, "Feature", TABS))
        challenge = {"databaseId": 3, "author": {"login": DEVELOPER}, "lastEditedAt": None,
                     "body": "/denice challenge tabs-r3: two tabs could be one tab reopened twice",
                     "createdAt": "2026-12-21T09:00:00Z"}
        raw["comments"]["nodes"].append(challenge)
        before = validate.issue_from_graphql(raw, EXAMPLE)
        recorded = workitem.reference("/denice resolve tabs-r3", before, test_workitem.PEOPLE)
        self.assertIn("\nref example-org/example-site#31 revision sha256:", recorded)
        for text, challenged in ((recorded, False),
                                 (recorded.replace("example-org/example-site#31", "denice-aios/denice#31"), True)):
            with self.subTest(challenged=challenged):
                listed = dict(raw, comments={**raw["comments"], "nodes": raw["comments"]["nodes"] + [
                    {"databaseId": 4, "author": {"login": DEVELOPER}, "body": text, "createdAt": "2026-12-21T10:00:00Z",
                     "lastEditedAt": None}]})
                github = ExampleGitHub(listed)
                out = io.StringIO()
                with patch.object(validate, "checkout", None), \
                        patch.object(validate, "Reader", side_effect=lambda owner, name: github) as reader:
                    validate.main(["--repository", "example-org/example-site", "--checkout", str(folder), "all-open"],
                                  out=out)
                    self.assertEqual(validate.checkout, folder)
                reader.assert_called_once_with(*EXAMPLE)
                self.assertEqual("#31: the check for tabs-r3 is challenged" in out.getvalue(), challenged, out.getvalue())
                self.assertIn("NOTE example-org/example-site: release delivery is not judged here; requirement names are "
                              "checked against its issues only.", out.getvalue())


if __name__ == "__main__":
    unittest.main()
