#!/usr/bin/env python3
"""Tests for eng/work/validate.py with GitHub replaced by GraphQL-shaped issue nodes (the shape ISSUE_QUERY returns).
Run: python3 -IB eng/work/test_validate.py (needs the pinned yq, eng/devsetup.sh install probe)."""
import io
import subprocess
import tempfile
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import pullrequest  # noqa: E402
import validate  # noqa: E402
import workitem  # noqa: E402
from test_workitem import DEVELOPER, OBVIOUS, TABS, TASK, body  # noqa: E402

VOCABULARY_TEXT = (HERE / "vocabulary.yaml").read_text(encoding="utf-8")


def node(number, kind, block, title="A title", parent=None, children=(), comments=(), work_approval=None, **extra):
    """An issue as GitHub's GraphQL API returns it for ISSUE_QUERY."""
    return {
        "number": number, "title": title, "body": body(block), "state": extra.get("state", "OPEN"),
        "stateReason": extra.get("stateReason"),
        "issueType": {"name": kind} if kind else None,
        "parent": {"number": parent[0], "issueType": {"name": parent[1]}} if parent else None,
        "subIssues": {"nodes": [{"number": n, "issueType": {"name": t}} for n, t in children]},
        "blockedBy": {"nodes": []},
        "issueFieldValues": {"nodes": ([{"name": work_approval, "field": {"name": "Work approval"}}] if work_approval else [])
                             + [{}, {"name": "High", "field": {"name": "Priority"}}]},
        "comments": {"pageInfo": {"hasNextPage": False, "endCursor": None},
                     "nodes": [{"databaseId": i, "author": {"login": a}, "body": b, "createdAt": t, "lastEditedAt": None}
                               for i, (a, b, t) in enumerate(comments, 1)]},
    }


class FakeGitHub:
    def __init__(self, *nodes, pulls=None):
        self.nodes = {n["number"]: n for n in nodes}
        self.pulls = pulls or {}
        self.commits = {}
        self.foreign_runs = set()   # runs that are not CI push runs on working
        self.unreadable = set()     # issue numbers GitHub fails to return
        self.unchecked = set()      # pull request heads without a passing work-check

    def issue(self, number):
        if number in self.unreadable:
            raise validate.Unreadable(f"could not read #{number} from GitHub: HTTP 502")
        if number not in self.nodes:
            raise validate.NoSuchIssue(f"#{number} is not an issue in denice-aios/denice")
        return validate.issue_from_graphql(self.nodes[number])

    def ci_push_run(self, run):
        return run not in self.foreign_runs

    def work_check_passed(self, sha):
        return sha not in self.unchecked

    def all_issues(self):
        return [validate.issue_from_graphql(n) for n in self.nodes.values()]

    def pull_request(self, number):
        return self.pulls[number]

    def pulls_for_commit(self, sha):
        return self.commits.get(sha, [])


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

    def test_missing_block(self):
        raw = node(410, "Feature", TABS)
        raw["body"] = "Just prose."
        code, out = run(FakeGitHub(raw), "issue", "410")
        self.assertEqual(code, 1)
        self.assertIn("#410: the issue has no denice-work block", out)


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
        self.assertIn("could not read eng/work/vocabulary.yaml at no-such-ref-xyz", out)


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


def pr(github, body, number=482, enforcement={"start": "2026-12-01T00:00:00Z", "exempt-prs": [266]}, base="origin/x"):
    github.pulls[number] = {"number": number, "body": body, "createdAt": OPENED, "baseRefName": base.split("/", 1)[1]}
    with patch.object(validate, "read_enforcement", return_value=enforcement), \
            patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
        return run(github, "pr", "--number", str(number), "--base", base)


class Enforcement(unittest.TestCase):
    def test_absent_at_an_existing_base_means_report_only(self):
        self.assertIsNone(validate.read_enforcement("HEAD"))

    def test_unknown_base_cannot_be_read(self):
        with self.assertRaises(validate.Unreadable):
            validate.read_enforcement("no-such-ref-xyz")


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
        self.assertEqual(pr(FakeGitHub(*feature_and_task("CLOSED", "NOT_PLANNED")), body_)[0], 0)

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


def merged(number, body_, merged_at="2026-12-23T09:00:00Z", head="x", base="working"):
    return {"number": number, "body": body_, "createdAt": "2026-12-22T09:00:00Z", "mergedAt": merged_at, "state": "closed",
            "head": head, "base": base, "head_sha": f"head-{number}"}


def line(*commits):
    """A first-parent line of merges, newest first, whose second parents are the given commits."""
    return [(f"m-{commit}", f"p-{commit}", commit) for commit in commits]


class Promotions(unittest.TestCase):
    """Step 9 and the merge queue: work is found through the commits a change brings, never through titles or branch
    names of the brought pull requests."""

    def promotion(self, github, body_="Promote working to fast", enforcement={"start": "2026-12-01T00:00:00Z", "exempt-prs": [266]}):
        github.pulls[500] = {"number": 500, "body": body_, "createdAt": OPENED, "baseRefName": "fast", "headRefName": "working",
                             "baseRefOid": "b" * 40, "headRefOid": "h" * 40}
        with patch.object(validate, "read_enforcement", return_value=enforcement), \
                patch.object(validate, "mainline", return_value=line("c2", "c1")), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            return run(github, "pr", "--number", "500", "--base", "origin/fast")

    def test_promotion_without_its_own_work_block_passes_when_the_brought_work_is_linked(self):
        github = FakeGitHub()
        github.commits = {"c1": [merged(482, GOOD_BODY)], "c2": [merged(266, "an exempt pull request")]}
        code, out = self.promotion(github)
        self.assertEqual(code, 0, out)

    def test_promotion_bringing_a_pull_request_merged_without_a_passing_work_check_fails(self):
        github = FakeGitHub()
        github.commits = {"c1": [merged(482, GOOD_BODY)]}
        github.unchecked.add("head-482")
        code, out = self.promotion(github)
        self.assertEqual(code, 1)
        self.assertIn("PR #482: it merged without a passing work-check.", out)

    def test_promotion_bringing_an_unlinked_pull_request_fails(self):
        github = FakeGitHub()
        github.commits = {"c1": [merged(483, "no block")]}
        code, out = self.promotion(github)
        self.assertEqual(code, 1)
        self.assertIn('- PR #483: The description has no "Work:" block', out)

    def test_pull_request_merged_before_enforcement_is_carried(self):
        github = FakeGitHub()
        github.commits = {"c1": [merged(100, "old", merged_at="2026-11-01T00:00:00Z")]}
        self.assertEqual(self.promotion(github)[0], 0)

    def test_change_made_during_the_promotion_is_checked_in_full(self):
        github = FakeGitHub(*feature_and_task(approve_task=False))
        github.commits = {"c1": [merged(482, GOOD_BODY)]}
        code, out = self.promotion(github, body_=GOOD_BODY)
        self.assertEqual(code, 1)
        self.assertIn("#411: the public text has no approval.", out)

    def test_merge_queue_rechecks_each_pull_request(self):
        github = FakeGitHub(*feature_and_task(approve_task=False))
        github.commits = {"c1": [merged(482, GOOD_BODY, merged_at=None)]}
        with patch.object(validate, "read_enforcement", return_value={"start": "2026-12-01T00:00:00Z", "exempt-prs": []}), \
                patch.object(validate, "mainline", return_value=line("c1")), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            code, out = run(github, "range", "--base-sha", "b" * 40, "--head-sha", "h" * 40, "--base", "origin/working", "--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #482: #411: the public text has no approval.", out)


    def promoted(self, *extra_args):
        """fast gains one merge, the promotion #500 from working, which brought #100 (merged before enforcement started),
        #482 (linked) and #483 (merged after the start with no Work: block)."""
        github = FakeGitHub(*feature_and_task(approve_task=False))
        promotion = merged(500, "Promote working to fast", head="working", base="fast")
        github.commits = {"w": [merged(483, "no block"), promotion], "c100": [merged(100, "old", merged_at="2026-11-01T00:00:00Z")],
                          "c482": [merged(482, GOOD_BODY)], "c483": [merged(483, "no block")]}
        lines = {("b" * 40, "h" * 40): [("m500", "f", "w")], ("f", "w"): line("c483", "c482", "c100")}
        with patch.object(validate, "read_enforcement", return_value={"start": "2026-12-01T00:00:00Z", "exempt-prs": []}), \
                patch.object(validate, "mainline", side_effect=lambda base, head: lines[(base, head)]), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            return run(github, "range", "--base-sha", "b" * 40, "--head-sha", "h" * 40, "--base", "origin/fast", *extra_args)

    def test_a_merged_promotion_brings_every_pull_request_it_carried(self):
        code, out = self.promoted()
        self.assertEqual(code, 1)
        self.assertIn("carried: PR #482 completes #410", out)
        self.assertIn("PR #483: The description has no \"Work:\" block", out)
        self.assertNotIn("PR #500:", out, "the promotion itself needs a block only for a change made during the move")
        self.assertNotIn("PR #100:", out, "merged before enforcement started")
        self.assertIn("the 4 pull request(s)", out)

    def test_a_promotion_in_the_merge_queue_checks_its_carried_work_as_carried(self):
        code, out = self.promoted("--queue")
        self.assertEqual(code, 1)
        self.assertIn("PR #483: The description has no \"Work:\" block", out)
        self.assertNotIn("PR #500:", out, "the promotion itself needs a block only for a change made during the move")
        # #482 passed when it merged into working; the queue does not recheck its Task approval in full.
        self.assertNotIn("PR #482: #411: the public text has no approval.", out)
        self.assertNotIn("PR #100:", out)


class CompleteCommand(unittest.TestCase):
    """Section 6: records written after the required checks pass on working."""

    def complete(self, github, *pulls):
        github.commits = {f"c{i}": [pr] for i, pr in enumerate(pulls)}
        with patch.object(validate, "mainline", return_value=line(*[f"c{i}" for i in reversed(range(len(pulls)))])), \
                patch.object(validate, "read_file", side_effect=lambda name, base: (HERE / name).read_text(encoding="utf-8")):
            code, out = run(github, "complete", "--base-sha", "b" * 40, "--head-sha", "abc1234", "--base", "origin/working",
                            "--run", "51234567890", "--attempt", "1")
        self.assertEqual(code, 0, out)
        return out

    def test_feature_pull_request_records_its_tasks_first_then_development(self):
        out = self.complete(FakeGitHub(*feature_and_task()), merged(482, GOOD_BODY))
        self.assertLess(out.index("/denice completed #411"), out.index("/denice development #410"))
        self.assertIn("commit abc1234  run 51234567890  attempt 1", out)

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
        cancelled = node(413, "Task", TASK, parent=(410, "Feature"), state="CLOSED", stateReason="NOT_PLANNED")
        out = self.complete(FakeGitHub(feature, task, cancelled), merged(482, GOOD_BODY))
        self.assertIn("/denice development #410", out)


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


if __name__ == "__main__":
    unittest.main()
