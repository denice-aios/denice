#!/usr/bin/env python3
"""Check Denice work items against eng/work/workitem.py's rules. The agent runs the same commands CI runs.

  validate.py issue <n> [--require-approval] [--base <ref>]   check one issue (and, with --require-approval, that its
                                                              approved text and Work approval allow implementation)
  validate.py request <n> [--base <ref>]                      print the approval-request comment for the issue's text
  validate.py task-request <n> --justification <text>        print the request comment for a separate Task pull request
  validate.py pr (--number <n> | --body-file <file>) --base <branch> [--record <file>]
                                                              check a pull request's Work: block and every issue it
                                                              names (the work-check job runs this)
  validate.py range --base-sha <sha> --head-sha <sha> --base <ref> --branch <branch> [--queue] [--record <file>]
                                                              check the pull requests a push or merge-queue group brings
                                                              to <branch>, with the work each promotion or back-merge
                                                              carries (--queue rechecks each direct one in full)
  validate.py pulls --base-sha <sha> --head-sha <sha> --branch <name>
                                                              print the pull requests a push brought, as JSON numbers
                                                              (the version job's ci-source.json; work-check's reading)
  validate.py complete --base-sha <sha> --head-sha <sha> --base <ref> --branch <branch> --run <id> --attempt <n> [--post]
                      [--since-last-complete]                 after the required checks pass on working or main, print
                                                              (and with --post, write) the completion records the push
                                                              earns; --since-last-complete reads from the last push whose
                                                              completion job succeeded, so work a failed gate held back
                                                              is recorded once a later gate passes (the first push that
                                                              can write records reads its own range; a walk that cannot
                                                              recover where the work begins fails, exit 2)
  validate.py all-open [--base <ref>]                         check every open issue; enforcement starts only when all
                                                              pass (a change adding eng/work/enforcement.json is blocked
                                                              until then)
  validate.py --repository <owner>/<name> --checkout <dir> all-open
                                                              check every open issue of another repository with these
                                                              rules, reading its issues, decision references and git
                                                              checkout; it only reports (selected_records)
  validate.py arrival --branch <fast|dev|main> --sha <sha> --kind <urgent-fix|promotion|sync>
                                                              GitHub's evidence that the commit pushed to the branch is
                                                              what its shape says: an eligible urgent fix into main
                                                              (positive evidence of every point; every rule blocks
                                                              whether or not enforcement has started), a promotion from
                                                              the branch below, or a back-merge from the branch above,
                                                              each merged by its pull request as the queue merges. Read
                                                              only; the release-number workflow runs it from working's
                                                              own checkout

--base reads eng/work/vocabulary.yaml and people.yaml from that git ref instead of the working tree, so a change that
adds a name to the vocabulary and uses it in the same change cannot approve itself (CI passes the pull request's base).
Before the rules start on a branch (no eng/work/enforcement.json there), a base without the rule files reads them from
the working tree: nothing blocks then, so nothing can approve itself.
Without --repository and --checkout a command reads this checkout's own repository, and runs only inside the checkout
that holds these rules.
Exit 0 when nothing is wrong, 1 when the issue breaks a rule, 2 when GitHub or git cannot be read.
"""
import argparse
from dataclasses import dataclass, field
import datetime
import hashlib
import functools
import importlib
import importlib.util
import io
import json
import os
import re
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

# Python started with -I does not search the script's folder; the work rules sit beside this file.
sys.path.insert(0, str(Path(__file__).resolve().parent))
pullrequest = importlib.import_module("pullrequest")
workitem = importlib.import_module("workitem")
Comment, Issue, Relative, WorkError = workitem.Comment, workitem.Issue, workitem.Relative, workitem.WorkError


def load_script(name, file):
    """A script of eng/ whose file name is not a module name (it has a hyphen), loaded as module `name`."""
    spec = importlib.util.spec_from_file_location(name, workitem.ROOT / "eng" / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# The recording check (eng/check-recording.py) decides whether a recording names the Feature and contains the change.
check_recording = load_script("check_recording", "check-recording.py")
# The requirement names each Rust test checks, read from its `/// Checks:` lines by the script the ledger uses.
rust_test_monikers = load_script("rust_test_monikers", "rust-test-monikers.py")


@functools.lru_cache(maxsize=None)
def attempt_artifacts():
    """The names of the artifacts the CI units mark `attempt: true` (.github/ci-units.yml), through the CI record's
    reader (eng/ci-record.py attempt_artifacts), loaded on first use: it imports this module, so not at the top.
    Unreadable when yq cannot read the file."""
    try:
        return load_script("ci_record", "ci-record.py").attempt_artifacts()
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        raise Unreadable(f"could not read the artifacts .github/ci-units.yml marks `attempt: true`: {error}") from error


REPOSITORY = workitem.REPOSITORY
# A GitHub owner or repository name, and a checkout's origin on GitHub (https, ssh or scp form) naming one.
REPOSITORY_NAME = re.compile(r"[A-Za-z0-9_.-]+")
ORIGIN = re.compile(r"(?:https://github\.com/|ssh://git@github\.com/|git@github\.com:)(?P<owner>[A-Za-z0-9_.-]+)/"
                    r"(?P<name>[A-Za-z0-9_.-]+?)(?:\.git)?/?")
# Work moves between these branches by promotion (working to fast, fast to dev, dev to main) and back-merge; a move's work
# is what the commits it brings already carry (requirement reuse-links). It is recognized by its commits (moved_from).
PROTECTED_BRANCHES = ("working", "fast", "dev", "main")
# Work is complete once it merges into its destination and the required checks pass there: working, or main for an
# urgent fix (sections 4.3 and 6). Promotions to fast and dev carry work already recorded.
COMPLETING_BRANCHES = ("working", "main")
# The artifacts CI uploads a recording and its identity sidecar in (diagnostics-<os>/diagnostics-<os>.json).
RECORDING_ARTIFACTS = ("diagnostics-macos", "diagnostics-windows", "diagnostics-linux")
# A recording's identity sidecar within its diagnostics-<os> artifact: diagnostics-<os>.json at the root for one script, or
# <NNN>/diagnostics-<os>.json for each script of a probe that runs several, listed in scripts.txt (eng/run-diagnostics.sh).
# The one reading of that layout, for the attempts below, the CI record (eng/ci-record.py) and the archive
# (eng/release-archive.py).
SIDECAR = re.compile(r"(?:(?P<script>\d{3})/)?diagnostics-(?P<os>macos|windows|linux)\.json")
CI_WORKFLOW = ".github/workflows/ci.yml"
# The file whose presence at a branch starts enforcement there (section 13), read from the base (read_enforcement).
ENFORCEMENT_FILE = "eng/work/enforcement.json"
# The release record each GitHub release carries (eng/work/release.py RECORD) and its cosign bundle (release.py BUNDLE),
# whose delivered requirement ids stay reserved to their issues once the signature verifies.
RELEASE_RECORD = "release-record.json"
RELEASE_BUNDLE = f"{RELEASE_RECORD}.cosign.bundle"
# Where Denice's release signing identity is written once (eng/check-release.sh reads it there too): the release
# workflow on any publishing branch, and GitHub Actions' OIDC issuer.
RELEASE_SIGNATURE = workitem.ROOT / "src" / "Denice.Updates" / "ReleaseSignature.cs"
DECIDING_ROLES = ("maintain", "admin")
# The options the single-select Work approval field must offer (section 1 and section 15: "the single-select Work
# approval field with In review and Approved"): In review while the work is prepared, Approved once its approvals are
# recorded. An unset field is the third state, so no other option is needed.
WORK_APPROVAL_OPTIONS = ("In review", workitem.WORK_APPROVED)
ISSUE_QUERY = """
query($owner: String!, $name: String!, $number: Int!, $after: String) {
  repository(owner: $owner, name: $name) {
    issue(number: $number) {
      number title body state stateReason
      issueType { name }
      parent { number issueType { name } }
      subIssues(first: 100) { pageInfo { hasNextPage } nodes { number issueType { name } } }
      blockedBy(first: 100) { pageInfo { hasNextPage } nodes { number } }
      issueFieldValues(first: 50) {
        pageInfo { hasNextPage }
        nodes {
          __typename
          ... on IssueFieldSingleSelectValue { name field { ...FieldName } }
          ... on IssueFieldMultiSelectValue { field { ...FieldName } }
          ... on IssueFieldTextValue { field { ...FieldName } }
          ... on IssueFieldNumberValue { field { ...FieldName } }
          ... on IssueFieldDateValue { field { ...FieldName } }
        }
      }
      comments(first: 100, after: $after) {
        pageInfo { hasNextPage endCursor }
        nodes { databaseId author { login ... on User { databaseId } ... on Bot { databaseId } } body createdAt lastEditedAt }
      }
    }
  }
}
fragment FieldName on IssueFields {
  ... on IssueFieldSingleSelect { name }
  ... on IssueFieldMultiSelect { name }
  ... on IssueFieldText { name }
  ... on IssueFieldNumber { name }
  ... on IssueFieldDate { name }
}"""
# The issue fields the caller can see on the repository's owner: GitHub hides a Restricted field from callers that are
# neither organization members nor collaborators, so a field missing here makes every value of it unknowable.
# The repository's own view of its issue fields: a token limited to this repository can read it, where the
# organization's list answers "Resource not accessible by integration".
FIELDS_QUERY = """
query($owner: String!, $name: String!) {
  repository(owner: $owner, name: $name) {
    viewerCanSeeIssueFields
    issueFields(first: 25) { pageInfo { hasNextPage } nodes { ... on IssueFieldSingleSelect { name options { name } } } }
  }
}"""
ALL_QUERY = """
query($owner: String!, $name: String!, $after: String) {
  repository(owner: $owner, name: $name) {
    issues(first: 100, after: $after, orderBy: {field: CREATED_AT, direction: ASC}) {
      pageInfo { hasNextPage endCursor }
      nodes {
        number title body state issueType { name }
        comments(first: 100) {
          pageInfo { hasNextPage }
          nodes { databaseId author { login ... on User { databaseId } ... on Bot { databaseId } } body createdAt lastEditedAt }
        }
      }
    }
  }
}"""


PR_QUERY = """
query($owner: String!, $name: String!, $number: Int!) {
  repository(owner: $owner, name: $name) {
    pullRequest(number: $number) { number body createdAt baseRefName headRefName baseRefOid headRefOid }
  }
}"""


QUEUE_QUERY = """
query($owner: String!, $name: String!, $branch: String!) {
  repository(owner: $owner, name: $name) {
    mergeQueue(branch: $branch) {
      entries(first: 100) { nodes { pullRequest { number body createdAt headRefName baseRefName headRefOid } } }
    }
  }
}"""


class Unreadable(RuntimeError):
    """GitHub or git could not be read; the check never passes by default."""


class NoSuchIssue(Unreadable):
    """GitHub answered, and the repository has no issue with that number."""


# Where completion recovery starts (GitHub.completion_start): COMPLETED, the nearest earlier push run whose work-complete
# job succeeded; PREDATES, the nearest earlier push run from before the job existed, reached past runs that wrote no
# completion records; FIRST, this push is the first that can write them (the branch has no earlier push run, or the one
# just before it predates the job).
COMPLETED, PREDATES, FIRST = "completed", "predates", "first"
# The push a COMPLETED or PREDATES start reads from, as its NOTE names it.
START_PUSH = {COMPLETED: "whose completion records were written", PREDATES: "from before the completion job existed"}


@dataclass(frozen=True)
class CompletionStart:
    """How completion recovery starts: its kind, the commit and run it reads from (FIRST: no commit, and the predating
    run just before this push, or None when there is none), and the runs walked past, newest first, as (run, why)."""
    kind: str
    commit: str = None
    run: int = None
    passed: tuple = ()


def still_to_recover(passed):
    """The runs a completion walk passed, newest first, each with why its work is still to recover."""
    return "; ".join(f"run {run}: {why}" for run, why in passed)


def unrecoverable(run, what):
    """Unreadable for run `run`'s completion job: where the work its records cover begins cannot be recovered."""
    return Unreadable(f"run {run} cannot recover the work its completion records cover: {what}")


def attempts_in(members, name, artifact, where):
    """The recording attempts one diagnostics-<os> artifact holds, each its sidecar's fields plus `where` (run, system,
    upload time). One run of one script writes <name>.json at the root; a probe running several scripts writes each
    script's into a numbered folder (001/<name>.json, ...; eng/run-diagnostics.sh) and lists the scripts in
    scripts.txt. A failed run still uploads what it wrote, and the text comes before the sidecar, so a script with no
    readable sidecar is an attempt that cannot be identified (`unreadable`, with the reason)."""
    sidecars = sorted(member for member in members
                      if (match := SIDECAR.fullmatch(member)) and f"diagnostics-{match['os']}" == name)
    listed = [line for line in members.get("scripts.txt", b"").decode("utf-8", "replace").splitlines() if line.strip()]
    found = []
    for member in sidecars:
        try:
            found.append({**json.loads(members[member]), **where})
        except json.JSONDecodeError as error:
            found.append({**where, "unreadable": f"{member} in artifact {artifact}: {error}"})
    expected = max(len(listed), 1)
    if len(sidecars) < expected:
        found.append({**where, "unreadable": f"artifact {artifact} holds {len(sidecars)} {name}.json sidecars for "
                                             f"{expected} scripts"})
    return found


def instant(text):
    """A GitHub or git ISO 8601 time (Z or an offset) as an aware datetime, so times in different zones compare."""
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00"))


def pull(number, body, created, merged, head, base, head_sha):
    """A pull request as the work rules read it, from either of GitHub's APIs."""
    return {"number": number, "body": body or "", "createdAt": created, "mergedAt": merged, "head": head, "base": base,
            "head_sha": head_sha}


def denice_repository(owner, name):
    """Whether <owner>/<name> is Denice's own repository (REPOSITORY), as GitHub compares names: without case."""
    return (owner.lower(), name.lower()) == tuple(part.lower() for part in REPOSITORY)


class Reader:
    """Reads a repository's issues, pull requests, runs and releases with the GitHub CLI's access (GITHUB_TOKEN in CI,
    the signed-in account locally). It has no way to write: another repository's records are read only through it
    (selected_records)."""

    def __init__(self, owner, name):
        self.owner, self.name = owner, name
        self._runs = {}

    def rest(self, path, what):
        result = subprocess.run(["gh", "api", f"repos/{self.owner}/{self.name}/{path}"], capture_output=True, text=True)
        if result.returncode != 0:
            raise Unreadable(f"could not read {what} from GitHub: {result.stderr.strip()}")
        return json.loads(result.stdout)

    def pages(self, path, what, key=None):
        """Each page of a REST listing GitHub gives 100 entries at a time, in order, until a short page ends it: `key`
        names the entries' field in each answer (None when the answer is the list itself). A caller that has what it
        needs stops reading, and no later page is asked for."""
        page = 1
        while True:
            answer = self.rest(f"{path}{'&' if '?' in path else '?'}per_page=100&page={page}", what)
            listed = answer if key is None else answer.get(key, [])
            yield listed
            if len(listed) < 100:
                return
            page += 1

    def graphql(self, query, **variables):
        args = ["gh", "api", "graphql", "-f", f"query={query}", "-f", f"owner={self.owner}", "-f", f"name={self.name}"]
        for key, value in variables.items():
            if value is not None:
                args += ["-F" if isinstance(value, int) else "-f", f"{key}={value}"]
        result = subprocess.run(args, capture_output=True, text=True)
        if result.returncode != 0:
            raise Unreadable(result.stderr.strip() or "gh api graphql failed")
        data = json.loads(result.stdout)
        if data.get("errors"):
            raise Unreadable("; ".join(error.get("message", "") for error in data["errors"]))
        return data["data"]

    @functools.lru_cache(maxsize=None)
    def sees_work_approval(self):
        """Refuses, as Unreadable, a caller that cannot see the Work approval field itself: without it an issue's empty
        field values could mean unset or hidden, and only a visible field's empty value is unset. The caller must see
        the repository's issue fields at all (viewerCanSeeIssueFields) and find Work approval among its single-select
        fields, offering both In review and Approved (WORK_APPROVAL_OPTIONS); a list that continues on another page
        without it is not read as missing."""
        try:
            repository = self.graphql(FIELDS_QUERY)["repository"]
            sees, fields = repository["viewerCanSeeIssueFields"], repository["issueFields"]
            nodes = fields["nodes"]
        except (Unreadable, KeyError, TypeError) as error:
            raise Unreadable(f"could not read the repository's issue fields, so {workitem.WORK_APPROVAL_FIELD} is "
                             f"unknown: {error}") from error
        if sees is not True:
            raise Unreadable(f"this token cannot see {self.owner}/{self.name}'s issue fields (viewerCanSeeIssueFields "
                             f"is {sees!r}), so no issue's {workitem.WORK_APPROVAL_FIELD} can be read")
        found = [node for node in nodes or [] if (node or {}).get("name") == workitem.WORK_APPROVAL_FIELD]
        if not found:
            more = " (the list continues on another page)" if (fields.get("pageInfo") or {}).get("hasNextPage") else ""
            raise Unreadable(f"this token cannot see the {workitem.WORK_APPROVAL_FIELD} issue field{more}, so no issue's "
                             "approval can be read")
        # The field must offer both values the rules read (WORK_APPROVAL_OPTIONS); with either missing, a value could
        # never be set as the rules require, and an option the token does not see is not taken for present.
        options = found[0].get("options")
        offered = {(option or {}).get("name") for option in options} if isinstance(options, list) else set()
        missing = [name for name in WORK_APPROVAL_OPTIONS if name not in offered]
        if missing:
            raise Unreadable(f"the {workitem.WORK_APPROVAL_FIELD} issue field offers "
                             f"{', '.join(sorted(n for n in offered if n)) or 'no options this token can read'}, not "
                             f"{' and '.join(WORK_APPROVAL_OPTIONS)} (missing {', '.join(missing)}), so no issue's "
                             "approval can be read as the rules require")
        return True

    def issue(self, number):
        raw, after = None, None
        while True:
            try:
                page = self.graphql(ISSUE_QUERY, number=number, after=after)["repository"]["issue"]
            except (Unreadable, KeyError, TypeError) as error:
                raise Unreadable(f"could not read #{number} from GitHub: {error}") from error
            if page is None:
                raise NoSuchIssue(f"#{number} is not an issue in {self.owner}/{self.name}")
            if raw is None:
                raw = page
            else:
                raw["comments"]["nodes"] += page["comments"]["nodes"]
            info = page["comments"]["pageInfo"]
            if not info["hasNextPage"]:
                self.sees_work_approval()
                readable_field_values(raw)
                for name, what in (("subIssues", "sub-issues"), ("blockedBy", "blocking issues")):
                    if ((raw.get(name) or {}).get("pageInfo") or {}).get("hasNextPage") is not False:
                        raise Unreadable(f"#{raw['number']}'s {what} did not all arrive in one page")
                return issue_from_graphql(raw, (self.owner, self.name))
            after = info["endCursor"]

    def pull_request(self, number):
        try:
            pr = self.graphql(PR_QUERY, number=number)["repository"]["pullRequest"]
        except (Unreadable, KeyError, TypeError) as error:
            raise Unreadable(f"could not read pull request #{number} from GitHub: {error}") from error
        if pr is None:
            raise Unreadable(f"could not read pull request #{number} from GitHub: no such pull request")
        return pr

    def pulls_for_commit(self, sha):
        """The pull requests GitHub associates with a commit (REST commits/{sha}/pulls): the merged pull request that
        brought it, and any open pull request whose head contains it."""
        return [pull(p["number"], p.get("body"), p["created_at"], p.get("merged_at"), p["head"]["ref"], p["base"]["ref"],
                     p["head"]["sha"])
                for p in self.rest(f"commits/{sha}/pulls", f"the pull requests of commit {sha}")]

    @functools.lru_cache(maxsize=None)
    def queued_pulls(self, branch):
        """The pull requests in the branch's merge queue, in pulls_for_commit's shape."""
        data = self.graphql(QUEUE_QUERY, branch=branch)
        entries = (((data.get("repository") or {}).get("mergeQueue") or {}).get("entries") or {}).get("nodes") or []
        return [pull(pr["number"], pr.get("body"), pr["createdAt"], None, pr["headRefName"], pr["baseRefName"],
                     pr["headRefOid"])
                for pr in (entry.get("pullRequest") for entry in entries) if pr]

    def pull_details(self, number):
        """A pull request as GitHub's REST API gives it (merged, merge_commit_sha, base, head, body, created_at)."""
        return self.rest(f"pulls/{number}", f"pull request #{number}")

    def reviews(self, number):
        """Every review of a pull request, oldest first."""
        return [review for listed in self.pages(f"pulls/{number}/reviews", f"the reviews of pull request #{number}")
                for review in listed]

    def required_approvals(self, branch):
        """The approving reviews the branch's rules require before a merge (rules/branches, as eng/backmerge.sh reads
        them): the highest required_approving_review_count of its pull_request rules, 0 with none. Unreadable when a
        count is not a whole number."""
        counts = [(rule.get("parameters") or {}).get("required_approving_review_count")
                  for rule in self.rest(f"rules/branches/{branch}", f"{branch}'s rules") if rule.get("type") == "pull_request"]
        if any(not isinstance(count, int) or isinstance(count, bool) or count < 0 for count in counts):
            raise Unreadable(f"{branch}'s rules give a required approval count that is not a whole number: {counts}")
        return max(counts, default=0)

    def queue_run_passed(self, branch, sha):
        """Whether a CI run (.github/workflows/ci.yml) of the branch's merge queue tested exactly the commit and
        succeeded: the queue's tested commit is the one the branch then points to."""
        found = self.rest(f"actions/workflows/{Path(CI_WORKFLOW).name}/runs?head_sha={sha}&event=merge_group",
                          f"the merge-queue runs of {sha}")
        return any(run.get("path", "").split("@")[0] == CI_WORKFLOW and run.get("head_sha") == sha
                   and str(run.get("head_branch", "")).startswith(f"gh-readonly-queue/{branch}/")
                   and run.get("conclusion") == "success" for run in found.get("workflow_runs", []))

    def branch_push(self, branch, sha):
        """GitHub's record of the push that moved the branch to the commit (the repository's activity, newest first: the
        push is recent, so the first page holds it), with its activity_type and the tip before it; None when there is
        none."""
        listed = self.rest(f"activity?ref=refs/heads/{branch}&per_page=100", f"the activity of {branch}")
        return next((entry for entry in listed if entry.get("after") == sha), None)

    def work_check_passed(self, sha):
        """Whether a work-check check run on the commit succeeded."""
        found = self.rest(f"commits/{sha}/check-runs?check_name=work-check&filter=all", f"the check runs of commit {sha}")
        return any(run.get("conclusion") == "success" for run in found.get("check_runs", []))

    @functools.lru_cache(maxsize=None)
    def workflow_run(self, run):
        """A workflow run as GitHub's REST API gives it."""
        return self.rest(f"actions/runs/{run}", f"run {run}")

    def ci_push_run(self, run, commit, attempt):
        """Whether a completion record's run is CI (.github/workflows/ci.yml) for a push to working or main, of the
        record's commit, whose gate job passed in the record's attempt: the only record that counts. Any other workflow
        run can post a comment as github-actions."""
        key = (run, commit, attempt)
        if key not in self._runs:
            found = self.workflow_run(run)
            ours = (found.get("path", "").split("@")[0] == CI_WORKFLOW and found.get("event") == "push"
                    and found.get("head_branch") in COMPLETING_BRANCHES and found.get("head_sha", "").startswith(commit))
            if ours:
                jobs = self.pages(f"actions/runs/{run}/attempts/{attempt}/jobs", f"the jobs of run {run}", "jobs")
                ours = any(job["name"] == "gate" and job.get("conclusion") == "success" for listed in jobs for job in listed)
            self._runs[key] = ours
        return self._runs[key]

    def work_complete_conclusions(self, run):
        """None once a work-complete job of run `run` succeeded in any attempt (no later page is read); otherwise
        (whether GitHub's complete jobs listing of every attempt names any job, the conclusions of its work-complete
        jobs). Unreadable when a page of the listing fails before a success."""
        named, conclusions = False, []
        for listed in self.pages(f"actions/runs/{run}/jobs?filter=all", f"the jobs of run {run}", "jobs"):
            for job in listed:
                named = True
                if job.get("name") == "work-complete":
                    if job.get("conclusion") == "success":
                        return None
                    conclusions.append(job.get("conclusion") or job.get("status") or "unknown")
        return named, conclusions

    def completion_start(self, branch, before_run):
        """Where completion recovery for run `before_run` on `branch` starts (CompletionStart), walking back through the
        branch's CI push runs GitHub lists, newest first, page by page, and each one's jobs of every attempt. It stops
        at the nearest run whose work-complete job succeeded (COMPLETED; the job runs only after the gate passed), or at
        the nearest run that predates the job: it finished, was not cancelled, and its complete jobs listing names jobs
        but none is work-complete (PREDATES, or FIRST when it is the run just before this push). Every other run is work
        still to recover and never stops the walk: its work-complete failed, was cancelled or skipped or has not
        finished, it lists no job (never started, as a run a later push's run replaced in the queue), it was cancelled
        or is unfinished without the job listed, or its jobs cannot be read. With no earlier push run listed at all it
        is FIRST. Unreadable, naming the run and what cannot be recovered, when a page of the runs fails or the listing
        ends past runs still to recover: their work is never dropped."""
        runs = self.pages(f"actions/workflows/{Path(CI_WORKFLOW).name}/runs?branch={branch}&event=push",
                          f"the push runs of {branch}", "workflow_runs")
        passed, page = [], 0
        while True:
            page += 1
            try:
                listed = next(runs, None)
            except Unreadable as error:
                walked = f"past run(s) {', '.join(str(run) for run, _ in passed)}" if passed else "past no earlier run"
                raise unrecoverable(before_run, f"page {page} of the push runs of {branch} could not be read "
                                                f"({error}), so the walk back, {walked}, reached no push whose completion "
                                                "job succeeded and none from before that job existed") from error
            if listed is None:
                break
            for found in listed:
                if found["id"] >= before_run or found.get("head_branch") != branch:
                    continue
                try:
                    answer = self.work_complete_conclusions(found["id"])
                except Unreadable as error:
                    passed.append((found["id"], f"its jobs could not be read ({error})"))
                    continue
                if answer is None:
                    return CompletionStart(COMPLETED, found["head_sha"], found["id"], tuple(passed))
                named, conclusions = answer
                if conclusions:
                    why = f"its work-complete job did not succeed ({', '.join(conclusions)})"
                elif not named:
                    why = "it lists no job (it never started)"
                elif found.get("status") != "completed":
                    why = f"it has not finished ({found.get('status')}) and lists no work-complete job yet"
                elif found.get("conclusion") == "cancelled":
                    why = "it was cancelled before a work-complete job was listed"
                else:
                    if passed:
                        return CompletionStart(PREDATES, found["head_sha"], found["id"], tuple(passed))
                    return CompletionStart(FIRST, run=found["id"])
                passed.append((found["id"], why))
        if passed:
            raise unrecoverable(before_run, f"GitHub lists no push run on {branch} before run {passed[-1][0]} whose "
                                            "completion job succeeded or that predates that job, so where the work "
                                            f"still to recover begins is unknown; still to recover: "
                                            f"{still_to_recover(passed)}")
        return CompletionStart(FIRST)

    @functools.lru_cache(maxsize=None)
    def recordings(self, head, since):
        """The identity sidecars of the recordings CI made for the commit `head`: its pull request runs and the probes on
        it (each run's head is that commit). Artifacts are listed newest first and read back to `since`, the commit's
        date, before which no build of it exists; an expired artifact is gone. Each sidecar gains the run, system and time
        of its artifact; an artifact without a readable sidecar is listed as `unreadable`, with the reason."""
        found = []
        for name in RECORDING_ARTIFACTS:
            for listed in self.pages(f"actions/artifacts?name={name}", f"the {name} artifacts", "artifacts"):
                for artifact in listed:
                    run = artifact.get("workflow_run") or {}
                    if artifact.get("expired") or run.get("head_sha") != head:
                        continue
                    if self.workflow_run(run["id"]).get("path", "").split("@")[0] != CI_WORKFLOW:
                        continue
                    where = {"run_id": run["id"], "artifact_os": name.split("-", 1)[1], "created_at": artifact["created_at"]}
                    found += attempts_in(self.artifact_members(artifact["id"]), name, artifact["id"], where)
                if any(instant(a.get("created_at")) < instant(since) for a in listed):
                    break
        return found

    def artifact_members(self, artifact, wanted=lambda member: member.endswith((".json", ".txt"))):
        """{member: bytes} for the files of an artifact's zip that `wanted` picks (by default its small text files)."""
        result = subprocess.run(["gh", "api", f"repos/{self.owner}/{self.name}/actions/artifacts/{artifact}/zip"],
                                capture_output=True)
        if result.returncode != 0:
            raise Unreadable(f"could not download artifact {artifact}: {result.stderr.decode(errors='replace').strip()}")
        try:
            with zipfile.ZipFile(io.BytesIO(result.stdout)) as archive:
                return {member: archive.read(member) for member in archive.namelist() if wanted(member)}
        except zipfile.BadZipFile as error:
            raise Unreadable(f"artifact {artifact} is not a readable zip: {error}") from error

    def released_requirements(self):
        """({}, []): no release is read. Another repository's delivery is verified by its own reader, never from
        Denice's release signature (GitHub.released_requirements), so no requirement name is held as delivered by a
        release and no release is reported as not verifying; unjudged says so."""
        return {}, []

    def unjudged(self):
        """What this reader leaves unjudged, each a note all-open prints: release delivery (released_requirements)."""
        return [f"{self.owner}/{self.name}: release delivery is not judged here; requirement names are checked against "
                "its issues only."]

    def release_asset(self, asset, what):
        """A release asset's bytes, from its published download address (browser_download_url, under
        https://github.com/<owner>/<name>/releases/download/): no API call and no token, the repository being public."""
        url = asset.get("browser_download_url")
        if not isinstance(url, str) or not url.startswith(f"https://github.com/{self.owner}/{self.name}/releases/download/"):
            raise Unreadable(f"{what} has no download address in this repository's releases ({url!r})")
        result = subprocess.run(["curl", "--fail", "--location", "--silent", "--show-error", "--max-time", "120", url],
                                capture_output=True)
        if result.returncode != 0:
            raise Unreadable(f"could not download {what} from {url}: {result.stderr.decode(errors='replace').strip()}")
        return result.stdout

    def artifact_bytes(self, artifact, member):
        """One file's bytes from an artifact's zip, or None when the artifact does not hold it."""
        return self.artifact_members(artifact, lambda name: name == member).get(member)

    def evidence_file(self, named, head):
        """(SHA-256 of the file an Evidence line names, None) or (None, why it cannot be used), as evidence_bytes reads
        it."""
        found, why = self.evidence_bytes(named, head)
        return (None, why) if found is None else (hashlib.sha256(found).hexdigest(), None)

    def evidence_bytes(self, named, head):
        """(the bytes of the file an Evidence line names, None) or (None, why it cannot be used): the run's attempt must be
        CI's (.github/workflows/ci.yml) for the change under review, and the live artifact that attempt uploaded must
        hold the file. An Evidence line names the artifact as .github/ci-units.yml declares it; an artifact marked
        `attempt: true` there (attempt_artifacts) is uploaded as <name>-<attempt> by each attempt of the run that makes
        it, built or restored, so the named attempt's is the one called <artifact>-<attempt> ("Identify that file by
        run, attempt, file and sha256"): another attempt's artifact is never read, and no time decides which attempt made
        an artifact. Any other artifact has one name in its run, so it is the run's live artifact of exactly that name."""
        attempt = self.rest(f"actions/runs/{named.run}/attempts/{named.attempt}", f"run {named.run} attempt {named.attempt}")
        if attempt.get("path", "").split("@")[0] != CI_WORKFLOW:
            return None, f"run {named.run} is not CI ({CI_WORKFLOW})"
        if attempt.get("head_sha") != head:
            return None, f"run {named.run} built {str(attempt.get('head_sha'))[:12]}, not the change under review ({head[:12]})"
        per_attempt = named.artifact in attempt_artifacts()
        name = f"{named.artifact}-{named.attempt}" if per_attempt else named.artifact
        listed = self.rest(f"actions/runs/{named.run}/artifacts?name={name}&per_page=100",
                           f"the artifacts of run {named.run}").get("artifacts", [])
        live = [artifact for artifact in listed if artifact.get("name") == name and not artifact.get("expired")]
        if not live:
            uploaded = f", the {named.artifact} artifact attempt {named.attempt} uploaded" if per_attempt else ""
            return None, f"run {named.run} has no live artifact {name}{uploaded}"
        if len(live) > 1:
            return None, f"run {named.run} has {len(live)} live artifacts named {name}, so the file cannot be told apart"
        found = self.artifact_bytes(live[0]["id"], named.path)
        if found is None:
            return None, f"artifact {name} of run {named.run} holds no {named.path}"
        return found, None

    @functools.lru_cache(maxsize=None)
    def may_decide(self, login):
        """Whether the account has Maintain or Admin access to the repository now, as GitHub answers."""
        found = self.rest(f"collaborators/{login}/permission", f"{login}'s access")
        return found.get("role_name") in DECIDING_ROLES or found.get("permission") == "admin"

    @functools.lru_cache(maxsize=None)
    def all_issues(self):
        """Every issue of the repository, open and closed, with its comments (its approval history), read once per run
        (each issue check, the test monikers check and the record read the same answer). An issue whose comments do not
        fit the first page is read whole (issue)."""
        nodes, after = [], None
        while True:
            try:
                page = self.graphql(ALL_QUERY, after=after)["repository"]["issues"]
            except (Unreadable, KeyError, TypeError) as error:
                raise Unreadable(f"could not read the repository's issues from GitHub: {error}") from error
            nodes += page["nodes"]
            if not page["pageInfo"]["hasNextPage"]:
                return [self.issue(n["number"]) if ((n.get("comments") or {}).get("pageInfo") or {}).get("hasNextPage")
                        is not False else issue_from_graphql(n, (self.owner, self.name)) for n in nodes]
            after = page["pageInfo"]["endCursor"]


class GitHub(Reader):
    """Denice's own repository (REPOSITORY), read and written: the one reader that can write, and only to it (the
    completion records, `complete --post`), and the one that verifies release records against Denice's release
    signature (released_requirements, verify_release_record)."""

    def __init__(self, owner=REPOSITORY[0], name=REPOSITORY[1]):
        if not denice_repository(owner, name):
            raise ValueError(f"only {'/'.join(REPOSITORY)} is written; {owner}/{name} is read with Reader")
        super().__init__(owner, name)

    @functools.lru_cache(maxsize=None)
    def released_requirements(self):
        """({issue: [requirement ids]}, problems): every requirement id each published release record (the
        release-record.json asset of each GitHub release, eng/work/release.py record) lists under a delivered issue, read
        once per run: the release list through the API (one call per 100 releases), each record and its bundle from the
        asset's published download address (release_asset), which costs no API call in the public repository. A name a
        release delivered stays its issue's though the issue is gone. A record's names count only once its cosign
        bundle (the release-record.json.cosign.bundle asset beside it) verifies it as signed by ci.yml on the branch that
        publishes its tag, as the release job's own check does (verify_release_record); a record without its bundle, or one that does not verify, is a problem and its names
        are not trusted."""
        found, problems = {}, []
        for listed in self.pages("releases", "the repository's releases"):
            for published in listed:
                assets = {asset.get("name"): asset for asset in published.get("assets") or []}
                if RELEASE_RECORD not in assets:
                    continue
                tag = published.get("tag_name")
                what = f"{RELEASE_RECORD} of release {tag}"
                if RELEASE_BUNDLE not in assets:
                    problems.append(f"{what} has no {RELEASE_BUNDLE} beside it, so the requirement names it delivered are "
                                    "not trusted.")
                    continue
                record = self.release_asset(assets[RELEASE_RECORD], what)
                refused = verify_release_record(record, self.release_asset(assets[RELEASE_BUNDLE],
                                                                            f"{RELEASE_BUNDLE} of release {tag}"), tag)
                if refused:
                    problems.append(f"{what} does not verify ({refused}), so the requirement names it delivered are not "
                                    "trusted.")
                    continue
                for issue, names in released_names(json.loads(record), tag).items():
                    found.setdefault(issue, []).extend(name for name in names if name not in found.get(issue, []))
        return found, problems

    def unjudged(self):
        """Nothing: Denice's own releases are verified (released_requirements)."""
        return []

    def draft_release(self, tag, folder):
        """Downloads every asset of the one unpublished draft release tagged `tag` (a holder only CI writes,
        eng/work/release.py KEPT_HOLDER) into the new folder `folder`, through the API, each checked against the SHA-256
        GitHub recorded for its stored bytes (eng/ci-mirror-store.sh's discipline). None, or why not: GitHub lists no
        release of that tag, more than one, or a published one, or an asset is not a plain file name or not the bytes
        GitHub recorded. A draft is listed only for a token that may write the repository's contents."""
        listed = [release for page in self.pages("releases", "the repository's releases") for release in page
                  if release.get("tag_name") == tag]
        if len(listed) != 1:
            return f"GitHub lists {len(listed)} releases tagged {tag}, not one draft"
        if listed[0].get("draft") is not True:
            return f"the release tagged {tag} is published, not an unpublished draft"
        Path(folder).mkdir(parents=True)
        for asset in listed[0].get("assets") or []:
            name = asset.get("name")
            if not isinstance(name, str) or name in ("", ".", "..") or Path(name).name != name:
                return f"the draft {tag} holds an asset named {name!r}, which is not a file name"
            result = subprocess.run(["gh", "api", "-H", "Accept: application/octet-stream",
                                     f"repos/{self.owner}/{self.name}/releases/assets/{asset.get('id')}"], capture_output=True)
            if result.returncode != 0:
                raise Unreadable(f"could not download {name} of the draft {tag}: "
                                 f"{result.stderr.decode(errors='replace').strip()}")
            digest = f"sha256:{hashlib.sha256(result.stdout).hexdigest()}"
            if asset.get("digest") != digest:
                return f"{name} in the draft {tag} downloads as {digest}, not the {asset.get('digest')} GitHub recorded for it"
            (Path(folder) / name).write_bytes(result.stdout)
        return None

    def post_comment(self, number, body):
        result = subprocess.run(["gh", "api", "-X", "POST", f"repos/{self.owner}/{self.name}/issues/{number}/comments",
                                 "-f", f"body={body}"], capture_output=True, text=True)
        if result.returncode != 0:
            raise Unreadable(f"could not write the completion record on #{number}: {result.stderr.strip()}")


def _type(node):
    return (node.get("issueType") or {}).get("name") if node else None


def readable_field_values(raw):
    """Refuses an issue whose field values this token could not read, so an unreadable Work approval is never taken
    for an unset one: GitHub answers null for the connection, or a value without its field, when the field is hidden
    from the caller, while an issue with no value set answers an empty list. Every value must name its field, whatever
    its type, so an unnamed value is never skipped as some other field's. A page that does not say it is the last could
    hold the value beyond it, so it is refused too, never read as unset."""
    values = raw.get("issueFieldValues")
    if values is None or values.get("nodes") is None:
        raise Unreadable(f"could not read the issue fields of #{raw['number']} (the token cannot see them), so its "
                         f"{workitem.WORK_APPROVAL_FIELD} is unknown")
    if (values.get("pageInfo") or {}).get("hasNextPage") is not False:
        raise Unreadable(f"#{raw['number']}'s issue field values did not all arrive in one page, so its "
                         f"{workitem.WORK_APPROVAL_FIELD} is unknown")
    for value in values["nodes"]:
        field = ((value or {}).get("field") or {}).get("name")
        if not field:
            raise Unreadable(f"#{raw['number']} has an issue field value whose field this token cannot see, so its "
                             f"{workitem.WORK_APPROVAL_FIELD} is unknown")
        if field == workitem.WORK_APPROVAL_FIELD and value.get("__typename") != "IssueFieldSingleSelectValue":
            raise Unreadable(f"#{raw['number']}'s {field} value is a {value.get('__typename')}, not a single select, "
                             f"so its {workitem.WORK_APPROVAL_FIELD} is unknown")


def issue_from_graphql(raw, repository=REPOSITORY):
    """An Issue of `repository` ((owner, name), which its decision references name) from ISSUE_QUERY's issue node."""
    field_values = {}
    for value in (raw.get("issueFieldValues") or {}).get("nodes") or []:
        name = ((value or {}).get("field") or {}).get("name")
        if name:
            field_values[name] = value.get("name")
    parent = raw.get("parent")
    return Issue(
        number=raw["number"], title=raw["title"], body=raw.get("body") or "", type=_type(raw),
        state=raw.get("state", "OPEN"), state_reason=raw.get("stateReason"),
        parent=Relative(parent["number"], _type(parent)) if parent else None,
        children=[Relative(n["number"], _type(n)) for n in (raw.get("subIssues") or {}).get("nodes") or []],
        blocked_by=[n["number"] for n in (raw.get("blockedBy") or {}).get("nodes") or []],
        comments=[Comment(c.get("databaseId") or 0, (c.get("author") or {}).get("login", ""), c.get("body") or "",
                          c["createdAt"], c.get("lastEditedAt") is not None, (c.get("author") or {}).get("databaseId") or 0)
                  for c in (raw.get("comments") or {}).get("nodes") or []],
        work_approval=field_values.get(workitem.WORK_APPROVAL_FIELD),
        repository=tuple(repository),
    )


# The checkout of another repository whose records this run reads (selected_records); None for the checkout holding these
# rules (workitem.ROOT).
checkout = None


def checkout_root():
    """The checkout git reads: the selected repository's (checkout), or the one holding these rules."""
    return checkout or workitem.ROOT


def git_answer(*args, what, answers, root=None):
    """git's exit code and output in the repository (in `root` when given, otherwise checkout_root()); Unreadable,
    saying what could not be read, when git exits with a code that is not one of the answers."""
    result = subprocess.run(["git", "-C", str(root or checkout_root()), *args], capture_output=True, text=True)
    if result.returncode not in answers:
        raise Unreadable(f"could not {what}: {result.stderr.strip()}")
    return result.returncode, result.stdout


def git(*args, what, root=None):
    """git's output in the repository (git_answer's); Unreadable when git fails."""
    return git_answer(*args, what=what, answers=(0,), root=root)[1]


def read_file(name, base):
    """eng/work/<name> from the working tree, or from git ref `base`."""
    path = f"eng/work/{name}"
    if base is None:
        return (workitem.ROOT / path).read_text(encoding="utf-8")
    return git("show", f"{base}:{path}", what=f"read {path} at {base}")


def read_rule_file(name, base, out):
    """eng/work/<name> from the base. Before enforcement starts there, a base that does not have the file yet (the change
    that adds the rules, and each branch's first promotion after it) reads the working tree's, and says so."""
    try:
        return read_file(name, base)
    except Unreadable:
        if base is None or read_enforcement(base) is not None:
            raise
        print(f"NOTE eng/work/{name} is not at {base} yet; the rules are read from this change (report only).", file=out)
        return read_file(name, None)


def cosign_verify(cosign, path, bundle, identity):
    """(exit code, output) of `cosign verify-blob --bundle <bundle> <identity arguments> <path>`, the one signature
    check the release job (eng/work/release.py verify) and work-check share; Unreadable when cosign cannot run."""
    try:
        result = subprocess.run([cosign, "verify-blob", "--bundle", str(bundle), *identity, str(path)],
                                capture_output=True, text=True)
    except OSError as error:
        raise Unreadable(f"could not run {cosign}: {error}") from error
    return result.returncode, (result.stdout + result.stderr).strip()


def release_branch(tag):
    """(branch, None) for the one publishing branch whose release tag form the tag has (eng/work/release.py TAG_FORMS,
    which release.py record holds every published tag to), or (None, why): the one place the rule lives, which
    eng/check-release.sh reads through `release.py branch`."""
    release = importlib.import_module("release")  # here, not at the top: release.py imports this module
    branches = [branch for branch, form in release.TAG_FORMS.items() if isinstance(tag, str) and form.fullmatch(tag)]
    if len(branches) != 1:
        return None, (f"its tag {tag!r} has no release tag form of {', '.join(release.TAG_FORMS)}, so no branch can have "
                      "signed it")
    return branches[0], None


def release_identity(commit, branch):
    """The cosign identity arguments a published release record is checked with ("Verify the expected repository,
    workflow and release ref"): ci.yml on the branch that publishes the tag's channel (release_branch), from
    src/Denice.Updates/ReleaseSignature.cs's WorkflowPatternStart, with GitHub Actions' issuer (GitHubActionsIssuer), as
    eng/check-release.sh reads them, and the workflow commit the record names (build.commit), as the release job's own
    check pins the publishing commit (--certificate-github-workflow-sha)."""
    text = RELEASE_SIGNATURE.read_text(encoding="utf-8")
    start = re.search(r'WorkflowPatternStart = @"([^"]+)";', text)
    issuer = re.search(r'GitHubActionsIssuer = "([^"]+)";', text)
    if start is None or issuer is None:
        raise Unreadable(f"{RELEASE_SIGNATURE} names no release workflow pattern start or issuer")
    return ["--certificate-identity-regexp", f"{start.group(1)}{branch}$", "--certificate-oidc-issuer", issuer.group(1),
            "--certificate-github-workflow-sha", commit]


def verify_release_record(record, bundle, tag, cosign="cosign"):
    """None when the published release record's bytes verify against its cosign bundle's bytes for Denice's release
    workflow on the tag's own publishing branch at the commit the record names; otherwise why not."""
    branch, why = release_branch(tag)
    if branch is None:
        return why
    try:
        commit = json.loads(record)["build"]["commit"]
    except (ValueError, KeyError, TypeError) as error:
        return f"it names no build commit to check its signature against: {error!r}"
    if not isinstance(commit, str) or not re.fullmatch(r"[0-9a-f]{40}", commit):
        return f"its build commit {commit!r} is not a commit"
    folder = Path(tempfile.mkdtemp())
    try:
        (folder / RELEASE_RECORD).write_bytes(record)
        (folder / RELEASE_BUNDLE).write_bytes(bundle)
        code, output = cosign_verify(cosign, folder / RELEASE_RECORD, folder / RELEASE_BUNDLE,
                                     release_identity(commit, branch))
    finally:
        shutil.rmtree(folder, ignore_errors=True)
    return None if code == 0 else f"cosign verify-blob exit {code}: {output.splitlines()[-1] if output else 'no output'}"


def released_names(record, tag):
    """{issue: [requirement ids]} a release record's delivered entries list (each {"issue", "requirements": [{"id"}]}).
    A record that is not an object or whose delivered entries are not a list cannot be read: the names it reserves are
    unknown, so the check fails rather than pass without them."""
    delivered = record.get("delivered", []) if isinstance(record, dict) else None
    if not isinstance(delivered, list):
        raise Unreadable(f"the release record of {tag} has no readable delivered list")
    names = {}
    for entry in delivered:
        if isinstance(entry, dict) and isinstance(entry.get("issue"), int):
            names.setdefault(entry["issue"], []).extend(workitem.held_names(entry)[0])
    return names


def blocks_by_number(issues):
    """Every readable denice-work block, by issue number. Issues without one, or with an unreadable one, are left out:
    their own check reports them."""
    blocks = {}
    for issue in issues:
        try:
            blocks[issue.number] = workitem.read_block(issue)
        except WorkError:
            pass
    return blocks


def requirement_owners(github, people, replace=None, blocks=None):
    """workitem.name_owners over every issue (each one's readable block and approved texts) and every published release
    record (each delivered issue's requirement ids, held as that issue's though the issue is gone): (owner, problems).
    `replace` is (issue, block) for an issue whose fresh copy and block the caller already holds; `blocks` is
    blocks_by_number of github.all_issues() when the caller has already read them."""
    issues = {issue.number: issue for issue in github.all_issues()}
    blocks = dict(blocks) if blocks is not None else blocks_by_number(issues.values())
    if replace is not None:
        issues[replace[0].number], blocks[replace[0].number] = replace
    histories = {n: workitem.approved_history(issue, people) for n, issue in issues.items()}
    for number, names in github.released_requirements()[0].items():
        histories.setdefault(number, []).append({"requirements": [{"id": name} for name in names]})
    return workitem.name_owners(blocks, histories)


def check_test_monikers(owner, rust=None):
    """The problems with the requirement names the checkout's Rust tests check (`/// Checks:` lines above #[test]
    functions, read by eng/rust-test-monikers.py, the reader whose report the ledger and the Rust results join): each
    must be a requirement name some issue holds (`owner`, requirement_owners' map) and not a retired one
    (workitem.test_moniker_problems). A malformed
    Checks line and a module the reader cannot read are problems too, so no test is left unchecked. `rust` is the Cargo
    workspace, the checkout's rust/ (workitem.ROOT / "rust") unless given; files are named from the folder holding it.
    A checkout with no rust/ folder has no Rust tests to check."""
    rust = Path(rust) if rust is not None else workitem.ROOT / "rust"
    if not rust.is_dir():
        return []
    try:
        report = rust_test_monikers.read_report(rust)
    except (OSError, ValueError, KeyError, TypeError) as error:
        return [f"The Rust tests' Checks lines cannot be read ({error!r}), so the requirements they check are unknown."]
    problems = [f"The Rust tests' Checks lines cannot all be read: {problem}" for problem in report.problems]

    def where(binary, test, file, line):
        return f"Rust test {test} (test binary {binary}, {os.path.relpath(file, rust.resolve().parent)} line {line})"
    problems += [f"{where(bad['binary'], bad['test'], bad['file'], bad['line'])} checks \"{bad['text']}\", which is not a "
                 f"valid moniker. {workitem.MONIKER_FORMAT}" for bad in report.malformed]
    cited = [(where(binary, test, file, line), moniker) for binary, test, file, line, moniker in report.places]
    return problems + workitem.test_moniker_problems(owner, cited)


def existing_issue(github, number):
    """The issue, or None when there is no such issue."""
    try:
        return github.issue(number)
    except NoSuchIssue:
        return None


def check_issue(github, number, vocabulary, people, require_approval=False):
    """(problems, notes) for one issue. Problems break a rule; notes explain ignored comments, the approval state and
    the issues that correct this one (its forward links, workitem.corrected_by; they pass or fail nothing)."""
    issue = github.issue(number)
    try:
        block = workitem.read_block(issue)
    except WorkError as error:
        # A missing or unreadable block counts every required field as missing (section 1.5).
        return [str(error)] + workitem.check_block(issue, {}, vocabulary), []
    parent = parent_block = None
    if issue.type == "Task" and issue.parent is not None:
        parent = github.issue(issue.parent.number)
        try:
            parent_block = workitem.read_block(parent)
        except WorkError:
            parent_block = None
    problems = workitem.check_block(issue, block, vocabulary, parent_block)
    blocks = blocks_by_number(github.all_issues())
    names = requirement_owners(github, people, replace=(issue, block), blocks=blocks)[1]
    problems += [p for p in names if p.startswith(f"#{number}:")]
    problems += workitem.check_locked(issue, block, github.ci_push_run)
    problems += workitem.correction_problems(issue, block, lambda n: existing_issue(github, n), people,
                                             github.ci_push_run)
    approval = workitem.check_approval(issue, block, people)
    problems += approval.problems
    notes = list(approval.notes)
    if approval.approved is None:
        notes.append(f"#{number}: no approval yet (current text sha256:{approval.current_hash}).")
    elif approval.current:
        notes.append(f"#{number}: the current public text is approved (sha256:{approval.current_hash}).")
    else:
        notes.append(f"#{number}: the approved text is sha256:{approval.approved_hash}; the issue now reads "
                     f"sha256:{approval.current_hash}, awaiting approval.")
    forward = workitem.corrected_by(number, blocks)
    if forward:
        notes.append(f"#{number} is corrected by {', '.join(f'#{other}' for other in forward)} (\"corrects:\" names "
                     f"#{number}).")
    if require_approval:
        parent_approval = None
        if parent is not None and parent_block is not None:
            parent_approval = workitem.check_approval(parent, parent_block, people)
        elif issue.type == "Task" and issue.parent is not None:
            problems.append(f"#{number}: its parent Feature #{issue.parent.number} has no readable denice-work block.")
        problems += workitem.check_ready(issue, approval, parent, parent_approval)
    return problems, notes


def read_enforcement(base):
    """eng/work/enforcement.json at the base branch, or None before enforcement starts. It is read from the base so a
    pull request cannot exempt itself."""
    try:
        return json.loads(read_file("enforcement.json", base))
    except Unreadable:
        if base is None or not ref_exists(base):
            raise
        return None
    except json.JSONDecodeError as error:
        raise Unreadable(f"eng/work/enforcement.json at {base} is not valid JSON: {error}") from error


def ref_exists(ref):
    try:
        git("rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}", what=f"find {ref}")
    except Unreadable:
        return False
    return True


def check_pull_request(github, body, opened_at, vocabulary, people, base_branch=None, head=None, number=None, move=False):
    """Every problem with a pull request, in the specification's validation order (section 5), all reported together.
    An urgent fix into main must name a Bug or a Feature (section 4.3, agent-links). A merge into working or main that
    finishes a Feature needs that Feature's UAT (section 10); `head` is the change under review. A promotion or
    back-merge (`move`) carries the accepted evidence forward and needs no new UAT. Returns (problems, finished): each
    Feature the change finishes and still needs UAT for, as linked_check_entry gives it for the ledger's linked checks."""
    work = pullrequest.read_work_block(body)
    problems = list(work.problems)
    completed = {entry.issue for entry in work.entries if entry.role == "completes"}
    finishing = {}
    types = set()
    for entry in work.entries:
        try:
            issue = github.issue(entry.issue)
        except NoSuchIssue:
            problems.append(f"Work: line \"#{entry.issue} {entry.role}\" names an issue that does not exist. Correct the number.")
            continue
        types.add(issue.type)
        issue_problems, _ = check_issue(github, entry.issue, vocabulary, people, require_approval=True)
        problems += issue_problems
        try:
            block = workitem.read_block(issue)
        except WorkError:
            continue
        owned = workitem.owned_requirements(issue, block)
        for name in entry.requirements:
            if name not in owned:
                problems.append(f"Work: line for #{entry.issue} names {name}, which is not one of #{entry.issue}'s requirements.")
        if issue.type == "Task" and (issue.parent is None or issue.parent.number not in completed):
            problems += pullrequest.task_pr_approval(issue, people, opened_at)
        if issue.type == "Feature" and entry.role == "completes":
            for child in issue.children:
                task = github.issue(child.number)
                if not workitem.cancelled(task, people) and not workitem.work_done(task, completed, github.ci_push_run):
                    problems.append(f"#{entry.issue}: this pull request completes the Feature, but its Task #{child.number} "
                                    "is neither completed by this pull request nor already completed on working.")
            finishing[issue.number] = (issue, block)
        if issue.type == "Task" and entry.role == "completes" and issue.parent is not None:
            parent = github.issue(issue.parent.number)
            if feature_finished(github, parent, completed, completed, people):
                try:
                    finishing.setdefault(parent.number, (parent, workitem.read_block(parent)))
                except WorkError as error:
                    problems.append(f"#{parent.number}: UAT for the Feature this Task finishes cannot be checked: {error}")
    if base_branch == "main" and work.entries and not types & {"Bug", "Feature"}:
        problems.append("A fix straight into main must name a Bug or a Feature in its Work: block.")
    finished = []
    if base_branch in COMPLETING_BRANCHES and not move:
        for feature, block in finishing.values():
            if not workitem.records(feature, github.ci_push_run):
                uat, accepted = check_uat(github, feature, block, head, number, work.evidence)
                problems += uat
                entry = linked_check_entry(feature, block, people, number, evidence_verified=not uat)
                entry["accepted"] = accepted
                finished.append(entry)
    return problems, finished


# The branch an urgent fix merges into straight (COMPLETING_BRANCHES' second; agent-links).
URGENT_BRANCH = "main"


def approvers(reviews, head):
    """The accounts whose latest deciding review (approved, changes requested or dismissed; a comment decides nothing)
    approves exactly `head`."""
    latest = {}
    for review in reviews:
        if review.get("state") in ("APPROVED", "CHANGES_REQUESTED", "DISMISSED"):
            latest[(review.get("user") or {}).get("login")] = review
    return sorted(login for login, review in latest.items()
                  if login and review["state"] == "APPROVED" and review.get("commit_id") == head)


def pushed_problems(github, branch, sha, first):
    """Why the branch's history does not show the commit pushed onto its first parent: the commit is origin/<branch>'s
    tip, and GitHub records its push, not forced, from that first parent."""
    problems = []
    tip = git("rev-parse", f"origin/{branch}", what=f"read origin/{branch}").strip()
    if tip != sha:
        problems.append(f"{sha[:12]} is not {branch}'s tip ({tip[:12]}).")
    pushed = github.branch_push(branch, sha)
    if pushed is None:
        problems.append(f"GitHub records no push of {sha[:12]} to {branch}.")
    elif pushed.get("activity_type") == "force_push":
        problems.append(f"{sha[:12]} was force-pushed to {branch}.")
    elif pushed.get("before") != first:
        problems.append(f"{branch} was at {str(pushed.get('before'))[:12]} before the push, not at {first[:12]}, the "
                        "merge's first parent.")
    return problems


def queue_merge(github, branch, sha, head):
    """(number, pull request, problems) for the one merged pull request into the branch that brought the commit as the
    queue merges: its merge_commit_sha is the commit and its head, from this repository, the commit's second parent.
    The number is None when there is not exactly one."""
    pulls = merging_pulls(github, sha, head, branch, False)
    if len(pulls) != 1:
        return None, None, [f"{len(pulls)} merged pull requests into {branch} with head {head[:12]} brought {sha[:12]}, "
                            "not one."]
    number = pulls[0]["number"]
    pr = github.pull_details(number)
    if not (pr.get("merged") is True and (pr.get("base") or {}).get("ref") == branch
            and pr.get("merge_commit_sha") == sha and (pr.get("head") or {}).get("sha") == head
            and ((pr.get("head") or {}).get("repo") or {}).get("full_name") == f"{github.owner}/{github.name}"):
        return number, pr, [f"PR #{number} is not this repository's change merged into {branch} as {sha[:12]} from head "
                            f"{head[:12]}."]
    return number, pr, []


def arrival_problems(github, branch, sha, kind, vocabulary, people):
    """Why GitHub's evidence does not show the commit pushed to the branch as `kind`, or nothing when it does. Every
    kind needs the branch's history (pushed_problems) and the merge of one pull request as the queue merges
    (queue_merge), and the change it brought made where the kind says (moved_from):
      - promotion: on the branch below (working for fast, fast for dev, dev for main), with nothing added on top;
      - sync: a back-merge of the branch above (dev for fast, main for dev);
      - urgent-fix, into main only: on no protected branch, and positive evidence of the rest: the pull request's Work:
        block passes every rule check_pull_request applies to a pull request into main ("A fix straight into main must
        name a Bug or a Feature" included), with the rules of the checkout this runs from (never the candidate's),
        whether or not enforcement has started; work-check succeeded on its head; main's required approvals, at least
        one, were given on that same head; and a merge-queue CI run of main tested exactly this commit and succeeded.
    Anything that cannot be shown is a problem (GitHub or git that cannot be read raises Unreadable)."""
    parents = git("rev-list", "--parents", "-n", "1", sha, what=f"read the parents of {sha}").split()[1:]
    if len(parents) != 2:
        return [f"{sha[:12]} is not a pull request's merge: it has {len(parents)} parent(s)."]
    first, head = parents
    level = PROTECTED_BRANCHES.index(branch)
    problems = pushed_problems(github, branch, sha, first)
    moved = moved_from(head, branch, first)
    if kind == "urgent-fix":
        if branch != URGENT_BRANCH:
            return problems + [f"an urgent fix merges straight into {URGENT_BRANCH}, not {branch}."]
        if moved is not None:
            problems.append(f"{head[:12]} was made on another protected branch: a promotion or back-merge, not an urgent "
                            "fix.")
    elif kind == "promotion":
        if moved is None or moved[0] != PROTECTED_BRANCHES[level - 1] or moved[3]:
            problems.append(f"{head[:12]} is not {PROTECTED_BRANCHES[level - 1]}'s, promoted to {branch} with nothing "
                            "added.")
    elif kind == "sync":
        if level + 1 >= len(PROTECTED_BRANCHES) or moved is None or moved[0] != PROTECTED_BRANCHES[level + 1]:
            problems.append(f"{head[:12]} is no back-merge into {branch} from the branch above.")
    number, pr, found = queue_merge(github, branch, sha, head)
    problems += found
    if kind != "urgent-fix" or number is None:
        return problems
    found, _ = check_pull_request(github, pr.get("body") or "", pr.get("created_at"), vocabulary, people,
                                  URGENT_BRANCH, head, number)
    problems += [f"PR #{number}: {problem}" for problem in found]
    if not github.work_check_passed(head):
        problems.append(f"PR #{number}: no work-check succeeded on its head {head[:12]}.")
    required = max(github.required_approvals(URGENT_BRANCH), 1)
    given = approvers(github.reviews(number), head)
    if len(given) < required:
        problems.append(f"PR #{number}: {len(given)} approving review(s) on its head {head[:12]}, {required} required.")
    if not github.queue_run_passed(URGENT_BRANCH, sha):
        problems.append(f"no successful merge-queue CI run of {URGENT_BRANCH} tested {sha[:12]}.")
    return problems


def linked_check_entry(feature, block, people, number, evidence_verified):
    """What the ledger needs to enforce step 8's linked checks for a Feature this change finishes (section 8.1: "a
    Feature pull request that completes a Feature fails step 8 of the merge check if a requirement has no linked check
    and no approved alternative evidence"): the Feature, the pull request, the active requirement ids of its approved
    public text (check_approval's newest valid approval; None when it has none, which the ledger cannot check), and the
    ids exempt from a linked check (`exempt`). Approved alternative evidence exempts only the exact requirements it
    explicitly identifies, never all by default; a demonstration exception does not waive required tests (DeniceCloud's
    ruling). So a requirement is exempt only when the approved text's demonstration is an exception (section 2.3) whose
    `evidence` names that requirement's exact id as a whole word (exempt_ids), and that evidence passed check_uat for
    this change (`evidence_verified`). The ledger job compares the other ids with this build's C# [Checks] and Rust
    /// Checks: monikers (eng/test-ledger.py linked_check_problems), the one job that holds both."""
    approval = workitem.check_approval(feature, block, people)
    try:
        approved = json.loads(approval.approved) if approval.approved is not None else None
    except ValueError:
        approved = None
    if not isinstance(approved, dict):
        return {"feature": feature.number, "pr": number, "requirements": None, "exempt": []}
    requirements = workitem.held_names(approved)[0]
    plan = approved.get("demonstration")
    named = (exempt_ids(plan.get("evidence"), requirements)
             if evidence_verified and isinstance(plan, dict) and plan.get("kind") == "exception" else [])
    return {"feature": feature.number, "pr": number, "requirements": requirements, "exempt": named}


def exempt_ids(evidence, requirements):
    """The requirement ids an approved exception's `evidence` text names exactly, each as a whole word: not part of a
    longer id (tabs-r1 is not named by tabs-r10 or x-tabs-r1). Text that names none exempts none."""
    if not isinstance(evidence, str):
        return []
    return [name for name in requirements
            if re.search(rf"(?<![A-Za-z0-9-]){re.escape(name)}(?![A-Za-z0-9-])", evidence)]


def check_uat(github, feature, block, head, number, evidence=None):
    """(problems, accepted): the UAT problems of the merge that finishes `feature` (section 10): each system's current
    recording of the change (current_recordings) must have passed and be approved. The decisions are the ones
    maintainers and administrators recorded on the Feature issue. CI reads both from GitHub, never from Denice.ai. When
    there are none, `accepted` is exactly what passed (accepted_takes), for completion to keep; otherwise None."""
    where = f"pull request #{number}'s runs" if number else "this branch's pull request runs"
    if head is None:
        return [f"#{feature.number}: UAT cannot be checked without the change's head commit."], None
    current = current_recordings(github, feature, head, number, (block.get("demonstration") or {}).get("script"))
    decisions, _ = workitem.demonstration_decisions(feature, github.may_decide)
    alternative = None
    if (block.get("demonstration") or {}).get("kind") == "exception":
        named = (evidence or {}).get(feature.number)
        alternative = (named, *github.evidence_file(named, head)) if named else None
    problems = workitem.uat_problems(feature, block, current, decisions, where, alternative)
    return problems, (None if problems else accepted_takes(block, head, current, decisions, alternative))


def accepted_takes(block, head, current, decisions, alternative):
    """What a passing UAT accepted, exactly, for completion to keep (bug #316): the head it judged and, for each system
    the approved text names, the take (its recording's SHA-256, run and attempt, as its sidecar names them) with the
    decision that approved it; or, for an approved exception, the agreed evidence file as CI read it. Called only when
    uat_problems found nothing, so every system has an approved take."""
    if (block.get("demonstration") or {}).get("kind") == "exception":
        named = alternative[0]
        return {"head": head, "exception": {"artifact": named.artifact, "path": named.path, "sha256": named.sha256,
                                            "run_id": named.run, "run_attempt": named.attempt}}
    takes = {}
    for system in block.get("systems") or []:
        take = current[workitem.RECORDING_OS[system]]
        decision = decisions[take["recording_sha256"]]
        takes[workitem.RECORDING_OS[system]] = {
            "recording_sha256": take["recording_sha256"], "run_id": take.get("run_id"),
            "run_attempt": take.get("run_attempt"),
            "decision": {"by": decision.by, "by_id": decision.by_id, "comment": decision.comment, "at": decision.at}}
    return {"head": head, "systems": sorted(takes), "takes": takes}


def current_recordings(github, feature, head, number, script):
    """{system: attempt}: for each system, the current recording of the change under review (`head`, pull request
    `number`'s runs or a probe on it), the newest attempt (by its artifact's time) CI made of it on the system its
    artifact is named for, whose sidecar names the Feature, ran the Feature's declared script (`script`, its approved
    demonstration.script: another script that names the Feature is never its UAT) and whose build contains the change
    (eng/check-recording.py's feature check), whatever its result: a later failed attempt, or one that produced no
    video, replaces an earlier approved one. Missing or ambiguous identity is never read as another script's: an
    artifact of the change with no readable sidecar, and a sidecar that names the Feature but no script (missing or
    blank), are attempts whose script is unknown, so each is current, as unidentified (`unreadable`, with the reason),
    for the Feature on its system until a later attempt replaces it; an older approved take never stands behind it.
    Two attempts of one artifact (numbered folders of one probe, uploaded at one time) that are both current candidates
    are never told apart by their order or time: the system's recording is then unidentified too. A plan without a
    script authorizes nothing (workitem.uat_problems). Work-check judges UAT by these; the gate's accepted takes among
    them are what completion keeps and every release publishes (eng/work/release.py preserve, kept_recordings)."""
    since = git("show", "-s", "--format=%cI", head, what=f"read the date of {head}").strip()
    candidates = {}
    for attempt in github.recordings(head, since):
        if attempt.get("unreadable") is None:
            try:
                attempt = {**check_recording.read_sidecar_fields(attempt, f"the {attempt['artifact_os']} recording of "
                                                                          f"{head}"), "unreadable": None}
                if check_recording.feature_problems(attempt, feature.number, number or 0, head, checkout_root()):
                    continue
                named = attempt.get("script")
                if not isinstance(named, str) or not named.strip():
                    attempt = {**attempt, "unreadable": f"its sidecar names Feature #{feature.number} but no script, so "
                                                        "which script made it is unknown"}
                elif named != script:
                    continue
                elif attempt.get("os") != attempt["artifact_os"]:
                    attempt = {**attempt, "unreadable": f"its sidecar names system {attempt.get('os')!r}, not "
                                                        f"{attempt['artifact_os']!r}"}
            except check_recording.CheckError as error:
                attempt = {**attempt, "unreadable": str(error)}
        candidates.setdefault(attempt["artifact_os"], []).append(attempt)
    current = {}
    for system, found in candidates.items():
        newest = max(instant(attempt["created_at"]) for attempt in found)
        tied = [attempt for attempt in found if instant(attempt["created_at"]) == newest]
        current[system] = tied[0] if len(tied) == 1 else {
            **tied[0], "unreadable": f"{len(tied)} recording attempts of run {tied[0].get('run_id')} uploaded at "
                                     f"{tied[0]['created_at']} may each be Feature #{feature.number}'s, so which is its "
                                     "UAT is ambiguous"}
    return current


def first_parent_rows(head, *exclude):
    """Each commit on head's first-parent line that the `exclude` commits do not hold, newest first, as (commit, first
    parent, second parent); the second parent is None when the commit is not a merge."""
    out = git("rev-list", "--first-parent", "--parents", head, *[f"^{commit}" for commit in exclude],
              what=f"list the commits of {head} that {', '.join(exclude) or 'nothing'} does not hold")
    return [parent_row(line) for line in out.splitlines()]


def parent_row(line):
    """One `git rev-list --parents` line as (commit, first parent, second parent), None for a parent it lacks."""
    return tuple((line.split() + [None, None])[:3])


def mainline(base_sha, head_sha, exclude=()):
    """Each commit on the first-parent line from base to head, newest first, as (commit, first parent, second parent):
    the second parent is the head a pull request brought, None when the commit is not a merge. Commits the `exclude`
    commits already hold are left out."""
    return first_parent_rows(head_sha, base_sha, *exclude)


@functools.lru_cache(maxsize=None)
def first_parent_line(branch):
    """Every commit made on a protected branch: its first-parent line (origin/<branch>; the checkout holds every branch)."""
    return frozenset(git("rev-list", "--first-parent", f"origin/{branch}", what=f"list the commits of origin/{branch}").split())


def line_holding(commit, branch):
    """The protected branch other than `branch` whose first-parent line holds the commit, or None."""
    return next((other for other in PROTECTED_BRANCHES if other != branch and commit in first_parent_line(other)), None)


def moved_from(commit, branch, base):
    """For a commit brought into `branch` on top of `base` (a merge's second parent and first parent, or a pull
    request's head and base): (source branch, from, to, own changes) when it moves work from another protected branch,
    else None; own changes is True when commits were added on top of the move.
    The commit's own first-parent line, down to what the base holds, is read: a promotion reaches a commit made on
    another protected branch (directly, or under commits made during the move); a back-merge reaches a merge of a commit
    made on this branch with one made on another (eng/backmerge.sh, or a person finishing one). A feature branch's
    commits are on no protected branch's first-parent line. The pull requests the move carries are those the commits
    between from and to bring."""
    for row, first, second in first_parent_rows(commit, base):
        source = line_holding(row, branch)
        if source:
            return source, base, row, row != commit
        if second and first in first_parent_line(branch):
            source = line_holding(second, branch)
            if source:
                return source, first, second, row != commit or not clean_merge(row, first, second)
    return None


def clean_merge(commit, first, second):
    """Whether a merge commit holds exactly what git's own merge of its parents gives: no conflict resolution and no
    change made inside the merge (git merge-tree --write-tree, which exits 1 on a conflict)."""
    code, out = git_answer("merge-tree", "--write-tree", "--no-messages", first, second, answers=(0, 1),
                           what=f"merge {first} and {second} to compare with {commit}")
    return code == 0 and out.split("\n", 1)[0].strip() == git("rev-parse", f"{commit}^{{tree}}", what=f"read {commit}'s tree").strip()


def merging_pulls(github, commit, second, branch, queue):
    """The pull requests that brought a commit to `branch`: those GitHub associates with it that merged into `branch`
    (for a merge, the one whose head is its second parent). An open pull request whose head merely contains the commit
    brought nothing. In a merge-queue group (`queue`), whose commits GitHub associates with nothing yet, the pull
    request is the branch's queue entry whose head is the merge's second parent."""
    if queue:
        return [pr for pr in github.queued_pulls(branch) if second is not None and pr["head_sha"] == second]
    return [pr for pr in github.pulls_for_commit(commit)
            if pr["mergedAt"] and pr["base"] == branch and (second is None or pr["head_sha"] == second)]


@dataclass
class Brought:
    """What the commits between two points bring: the pull requests, oldest first, each once, and the commits no pull
    request is found for (a push without one), whose work cannot be checked or recorded."""
    pulls: list = field(default_factory=list)
    unlinked: list = field(default_factory=list)


def brought_pulls(github, base_sha, head_sha, branch, carried=False, exclude=(), brought=None, queue=False):
    """The pull requests the commits between two points of `branch` bring. A move (a promotion or a back-merge) also
    brings every pull request it carried that the branch does not hold yet, found on the source branch's own
    first-parent line; those are marked carried (each passed work-check when it merged into its own branch). With
    `queue`, the commits are a merge-queue group's on top of the branch; what a move carries had merged already."""
    brought = brought or Brought()
    numbers = {pr["number"] for pr in brought.pulls}
    for commit, first, second in reversed(mainline(base_sha, head_sha, exclude)):
        moved = moved_from(second, branch, first) if second else None
        if moved:
            brought_pulls(github, moved[1], moved[2], moved[0], True, (*exclude, base_sha), brought)
            numbers = {pr["number"] for pr in brought.pulls}
        pulls = merging_pulls(github, commit, second, branch, queue)
        if not pulls:
            brought.unlinked.append(commit)
        for pr in pulls:
            if pr["number"] not in numbers:
                brought.pulls.append({**pr, "carried": carried, "move": moved is not None,
                                      "own_changes": bool(moved and moved[3]), "commit": commit})
                numbers.add(pr["number"])
    return brought


def unlinked_problems(commits):
    """A commit that reached a protected branch without a pull request: its work cannot be checked or recorded. Only
    commits the base does not hold are ever read, so the history the rules started on is never among them."""
    return [f"Commit {commit[:12]} reached a protected branch without a pull request, so its work cannot be checked or "
            "recorded. Bring changes through a pull request with a Work: block." for commit in commits]


def move_names_its_own_work(own_changes, body):
    """Whether a promotion or back-merge has work of its own to check: changes made during the move, or work its own
    Work: block names. Otherwise its work is all carried."""
    return own_changes or pullrequest.has_work_block(body)


def needs_full_check(pr):
    """Whether the merge queue checks a pull request again in full: one merged here directly, and a move with work of
    its own (the move's own pull request check uses the same rule)."""
    if pr["carried"]:
        return False
    return not pr["move"] or move_names_its_own_work(pr["own_changes"], pr["body"])


def check_carried(github, pulls, enforcement):
    """A promotion or push carries the work of pull requests that were valid when they merged: each one merged after
    enforcement started needs its Work: block and a passing work-check on its head, unless it is exempt (requirement
    reuse-links; a merge by an administrator can bypass the required check, so the check run itself is read)."""
    problems, entries = [], []
    start = (enforcement or {}).get("start")
    exempt = exempt_prs(enforcement)
    for pr in pulls:
        if pr.get("move") and not move_names_its_own_work(pr.get("own_changes"), pr["body"]):
            continue  # a move's own block is needed only for work of its own
        work = pullrequest.read_work_block(pr["body"])
        entries += [(pr["number"], entry) for entry in work.entries]
        if pr["number"] in exempt or start is None or (pr.get("mergedAt") or pr["createdAt"]) < start:
            continue
        problems += [f"PR #{pr['number']}: {problem}" for problem in work.problems]
        if not work.problems and pr.get("mergedAt") and not github.work_check_passed(pr["head_sha"]):
            problems.append(f"PR #{pr['number']}: it merged without a passing work-check. Bring its work again in a pull "
                            "request that passes, or add it to exempt-prs in eng/work/enforcement.json.")
    return problems, entries


def completion_pulls(github, branch, run, head, before, since_last_complete, out):
    """The pull requests a completion job for the push `before`..`head` on `branch` reads: from the last completed push
    with `since_last_complete` (completion_base), else from `before`."""
    base = completion_base(github, branch, run, head, before, out) if since_last_complete else before
    return brought_pulls(github, base, head, branch).pulls


def completion_records(github, pulls, commit, run, attempt, people, again=None):
    """(issue number, comment) for every record the merged work earns and does not have yet, Tasks and Bugs first, then
    each affected Feature. Running it again for the same commit finds the records already written and adds nothing.
    With `again` (a run), records that run posted count as not written, so a retried attempt of a push sees the same plan
    its first attempt made, however much of it was posted."""
    completes = {entry.issue for pr in pulls for entry in pullrequest.read_work_block(pr["body"]).entries
                 if entry.role == "completes"}
    issues = {number: github.issue(number) for number in sorted(completes)}

    def written(issue):
        return bool(workitem.records(issue, lambda run_, commit_, attempt_: run_ != again
                                     and github.ci_push_run(run_, commit_, attempt_)))

    done = {n for n, issue in issues.items() if written(issue)}
    pending = []
    parents = set()
    for number, issue in issues.items():
        if issue.type in ("Task", "Bug") and number not in done:
            pending.append((number, workitem.completion_record(issue, workitem.read_block(issue), commit, run, attempt)))
            done.add(number)
        if issue.type == "Task" and issue.parent is not None:
            parents.add(issue.parent.number)
        if issue.type == "Feature":
            parents.add(number)
    for number in sorted(parents):
        feature = issues.get(number) or github.issue(number)
        if feature.type != "Feature" or written(feature):
            continue
        if feature_finished(github, feature, completes, done, people, issues):
            pending.append((number, workitem.completion_record(feature, workitem.read_block(feature), commit, run, attempt)))
    return pending


def completion_base(github, branch, run, head, before, out):
    """Where the completion job starts reading (section 6: "After the required checks pass on working, resolve the
    merged work against the approved scope"; requirement feature-completion: Development only once the work "has merged
    into working, and the required CI checks have passed"): the commit of the last earlier push to the branch whose
    completion job succeeded (GitHub.completion_start), so work merged by pushes whose gate failed since then is
    resolved now that this run's gate, which covers it, passed; reached past such pushes to one from before the
    completion job existed, that push's commit. Each record names this run and commit only, never a failed run. When this
    is the first push that can write completion records, it reads from this push's own `before`, and says so; a walk
    that cannot recover where the work begins is Unreadable, never this push's own range, and so is a start whose
    commit is not an ancestor of `head`: the work after it cannot be placed."""
    start = github.completion_start(branch, run)
    if start.kind == FIRST:
        why = (f"run {start.run}, the push before it, predates the completion job" if start.run is not None
               else f"GitHub lists no earlier push run on {branch}")
        print(f"NOTE this is the first push to {branch} that can write completion records ({why}); reading from this "
              f"push's base {before[:12]}.", file=out)
        return before
    commit, earlier = start.commit, start.run
    code, _ = git_answer("merge-base", "--is-ancestor", commit, head, what=f"compare {commit} with {head}",
                         answers=(0, 1))
    if code != 0:
        raise unrecoverable(run, f"the last push to {branch} {START_PUSH[start.kind]}, run {earlier} at {commit}, is not "
                                 f"an ancestor of this push ({head}), so the work after it cannot be placed")
    if commit != before:
        since = f" ({still_to_recover(start.passed)})" if start.passed else ""
        print(f"NOTE reading from {commit[:12]} (run {earlier}, the last push to {branch} {START_PUSH[start.kind]}), "
              f"not this push's base {before[:12]}: the pushes since then wrote no completion records{since}, and this "
              "run's passing gate covers their work.", file=out)
    return commit


def feature_finished(github, feature, completes, done, people, issues=None, trusted=None):
    """Whether a Feature's work is all merged once `completes` (issue numbers merged work completes) and `done` (issues
    whose work is complete, those included) are counted: its own completing pull request with every Task it still
    requires done, or every Task it still requires done (cancelled Tasks are not required). The same rule decides the
    Development record, the merge that needs UAT and what a release delivers. `trusted` decides which completion records
    count (github.ci_push_run unless given)."""
    issues = issues or {}
    required = []
    for child in feature.children:
        task = issues.get(child.number) or github.issue(child.number)
        if not workitem.cancelled(task, people):
            required.append(workitem.work_done(task, done, trusted or github.ci_push_run))
    return (feature.number in completes and all(required)) or (bool(required) and all(required))


def selected_records(named, root, command, base):
    """(reader, checkout): the repository whose issues, pull requests and decision references this run reads, and its
    checkout for git (None: the checkout holding these rules). Chosen explicitly, never by default for a checkout that
    is not these rules' own:
    - neither --repository nor --checkout: this repository (GitHub), only when these rules are a git checkout
      (workitem.ROOT holds .git) and the command runs inside it;
    - both: that repository, once its checkout is a git checkout whose origin names it. This repository is read as
      without them. Another is read through a Reader, which cannot write and judges no release delivery, and only by
      all-open without --base: it reports and writes nothing, and its rules (this code, vocabulary.yaml and
      people.yaml) are these, never its own;
    - anything else is refused (Unreadable)."""
    if named is None and root is None:
        if not (workitem.ROOT / ".git").exists() or not Path.cwd().resolve().is_relative_to(workitem.ROOT):
            raise Unreadable(f"this command runs outside the checkout holding these rules ({workitem.ROOT}), so the "
                             "repository to read is unknown: name it with --repository <owner>/<name> --checkout <dir>")
        return GitHub(), None
    if named is None or root is None:
        raise Unreadable("--repository and --checkout name the repository to read together: give both")
    owner, _, name = named.partition("/")
    if not REPOSITORY_NAME.fullmatch(owner) or not REPOSITORY_NAME.fullmatch(name):
        raise Unreadable(f"--repository {named!r} is not <owner>/<name>")
    ours = denice_repository(owner, name)
    if not ours and (command != "all-open" or base is not None):
        raise Unreadable(f"{named} is not {'/'.join(REPOSITORY)}: only all-open, without --base, runs for another "
                         "repository, and it only reports")
    folder = Path(root).resolve()
    if not folder.is_dir():
        raise Unreadable(f"the checkout {folder} is not a folder")
    top = git("rev-parse", "--show-toplevel", what=f"read the checkout {folder}", root=folder).strip()
    if Path(top).resolve() != folder:
        raise Unreadable(f"{folder} is not the top of a git checkout (its checkout is {top})")
    origin = git("remote", "get-url", "origin", what=f"read the origin of {folder}", root=folder).strip()
    match = ORIGIN.fullmatch(origin)
    if match is None or (match["owner"].lower(), match["name"].lower()) != (owner.lower(), name.lower()):
        raise Unreadable(f"the checkout {folder} is of {origin}, not {named}")
    return (GitHub(owner, name) if ours else Reader(owner, name)), folder


def main(argv=None, github=None, out=sys.stdout):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--repository", help="<owner>/<name> of the repository whose records are read, with --checkout")
    parser.add_argument("--checkout", help="that repository's checkout, which git reads")
    commands = parser.add_subparsers(dest="command", required=True)
    one = commands.add_parser("issue", help="check one issue")
    one.add_argument("number", type=int)
    one.add_argument("--require-approval", action="store_true")
    one.add_argument("--base")
    request = commands.add_parser("request", help="print the approval-request comment for an issue")
    request.add_argument("number", type=int)
    request.add_argument("--base")
    task = commands.add_parser("task-request", help="print the request comment for a separate Task pull request")
    task.add_argument("number", type=int)
    task.add_argument("--justification", required=True)
    task.add_argument("--base")
    pr = commands.add_parser("pr", help="check a pull request")
    source = pr.add_mutually_exclusive_group(required=True)
    source.add_argument("--number", type=int)
    source.add_argument("--body-file")
    pr.add_argument("--base", required=True, help="the branch the pull request merges into, e.g. origin/working")
    pr.add_argument("--record", help="write the work the pull request names, as JSON, for the run record")
    span = commands.add_parser("range", help="check the pull requests a push, promotion or merge-queue group brings")
    span.add_argument("--base-sha", required=True)
    span.add_argument("--head-sha", required=True)
    span.add_argument("--base", required=True)
    span.add_argument("--branch", required=True, choices=PROTECTED_BRANCHES, help="the branch the commits are on")
    span.add_argument("--queue", action="store_true", help="recheck each pull request in full (merge queue)")
    span.add_argument("--record", help="write the work the commits bring, as JSON, for the run record")
    pulls = commands.add_parser("pulls", help="print, as JSON, the numbers of the pull requests a push brought to its branch")
    pulls.add_argument("--base-sha", required=True, help="the branch's commit before the push")
    pulls.add_argument("--head-sha", required=True, help="the pushed commit")
    pulls.add_argument("--branch", required=True, help="the branch pushed to")
    complete = commands.add_parser("complete", help="write the completion records a push to working earns")
    complete.add_argument("--base-sha", required=True)
    complete.add_argument("--head-sha", required=True)
    complete.add_argument("--base", required=True)
    complete.add_argument("--branch", required=True, choices=COMPLETING_BRANCHES)
    complete.add_argument("--run", required=True, type=int)
    complete.add_argument("--attempt", required=True, type=int)
    complete.add_argument("--post", action="store_true")
    complete.add_argument("--since-last-complete", action="store_true",
                          help="read from the commit of the last push to the branch whose completion job succeeded, so "
                               "work merged by a push whose gate failed is recorded once a later gate passes; fails when "
                               "where that work begins cannot be recovered")
    every = commands.add_parser("all-open", help="check every open issue (all must pass before enforcement starts)")
    every.add_argument("--base")
    arrival = commands.add_parser("arrival", help="GitHub's evidence that a commit pushed to fast, dev or main is an "
                                                  "eligible urgent fix, a promotion or a back-merge")
    arrival.add_argument("--branch", required=True, choices=PROTECTED_BRANCHES[1:])
    arrival.add_argument("--sha", required=True, help="the commit pushed to the branch")
    arrival.add_argument("--kind", required=True, choices=("urgent-fix", "promotion", "sync"))
    # The rules of the checkout this runs from: the trusted workflow's own, never the candidate's.
    arrival.set_defaults(base=None)
    args = parser.parse_args(argv)
    global checkout
    checkout = None
    try:
        if github is None:
            github, checkout = selected_records(args.repository, args.checkout, args.command, getattr(args, "base", None))
        if args.command == "pulls":
            brought = brought_pulls(github, args.base_sha, args.head_sha, args.branch)
            print(json.dumps([pr["number"] for pr in brought.pulls]), file=out)
            return 0
        vocabulary = workitem.Vocabulary.read(read_rule_file("vocabulary.yaml", args.base, out))
        people = workitem.read_people(read_rule_file("people.yaml", args.base, out))
        if args.command == "task-request":
            issue = github.issue(args.number)
            if issue.type != "Task":
                print(f"#{args.number} is not a Task; only a Task can be delivered in a separate pull request.", file=out)
                return 1
            print(pullrequest.task_pr_request(issue, args.justification), file=out)
            return 0
        if args.command == "pr":
            return report_pull_request(github, args, vocabulary, people, out)
        if args.command == "all-open":
            problems = open_issue_problems(github, vocabulary, people)
            for line in problems:
                print(f"PROBLEM {line}", file=out)
            for line in github.unjudged():
                print(f"NOTE {line}", file=out)
            print("every open issue passes the issue rules (this approves no issue)" if not problems else
                  f"{len(problems)} problem(s): enforcement cannot start until every open issue passes", file=out)
            return 1 if problems else 0
        if args.command == "complete":
            pulls = completion_pulls(github, args.branch, args.run, args.head_sha, args.base_sha, args.since_last_complete,
                                     out)
            pending = completion_records(github, pulls, args.head_sha, args.run, args.attempt, people)
            for number, comment in pending:
                print(f"#{number}:\n{comment}\n", file=out)
                if args.post:
                    github.post_comment(number, comment)
            if not pending:
                print("No new completion records.", file=out)
            return 0
        if args.command == "range":
            return report_range(github, args, vocabulary, people, out)
        if args.command == "arrival":
            problems = arrival_problems(github, args.branch, args.sha, args.kind, vocabulary, people)
            for line in problems:
                print(f"PROBLEM {line}", file=out)
            print(f"{args.sha[:12]} on {args.branch}: {'not shown to be' if problems else 'shown to be'} {args.kind}",
                  file=out)
            return 1 if problems else 0
        if args.command == "request":
            issue = github.issue(args.number)
            print(workitem.approval_request(issue, workitem.read_block(issue)), file=out)
            return 0
        problems, notes = check_issue(github, args.number, vocabulary, people, args.require_approval)
    except Unreadable as error:
        # The pulls command's output is a JSON value another step reads, so its error goes to stderr.
        print(str(error), file=sys.stderr if args.command == "pulls" else out)
        return 2
    except WorkError as error:
        print(str(error), file=out)
        return 1
    for line in problems:
        print(f"PROBLEM {line}", file=out)
    for line in notes:
        print(f"NOTE {line}", file=out)
    if not problems:
        print(f"#{args.number}: passes", file=out)
    return 1 if problems else 0


def exempt_prs(enforcement):
    return set((enforcement or {}).get("exempt-prs", []))


def report_pull_request(github, args, vocabulary, people, out):
    moved = None
    if args.number is not None:
        pr = github.pull_request(args.number)
        body, opened_at, label, branch = pr.get("body") or "", pr["createdAt"], f"PR #{args.number}", pr["baseRefName"]
        head = pr["headRefOid"]
        moved = moved_from(head, branch, pr["baseRefOid"])
    else:
        body = Path(args.body_file).read_text(encoding="utf-8")
        opened_at, label, branch = "9999-12-31T23:59:59Z", "this pull request (not opened yet)", args.base.split("/", 1)[-1]
        # Checked before the pull request opens, the change under review is the branch's own head.
        head = git("rev-parse", "HEAD", what="read the branch's head").strip()
    enforcement = read_enforcement(args.base)
    # The tests the change holds, whatever work it names: an exempt pull request's tests are checked too.
    owner = requirement_owners(github, people)[0]
    # A published release record that does not verify reserves nothing, and is a problem of every change until fixed.
    monikers = github.released_requirements()[1] + check_test_monikers(owner)
    # The change that adds eng/work/enforcement.json starts enforcement: it passes only once every open issue does.
    starting = activation_problems(github, enforcement, head, vocabulary, people)
    if args.number in exempt_prs(enforcement):
        print(f"work-check: {label} is exempt (eng/work/enforcement.json lists it); steps 2 to 9 were skipped.", file=out)
        return finish(label, monikers, enforcement, out, args.record, [args.number], [], owner)
    entries = [(args.number, entry) for entry in pullrequest.read_work_block(body).entries]
    finished = []
    if moved is None:
        problems, finished = check_pull_request(github, body, opened_at, vocabulary, people, branch, head, args.number)
    else:
        # Step 9: a promotion or back-merge carries the work of the pull requests it brings; its own Work: block is
        # needed only for a change made during the move.
        brought = brought_pulls(github, moved[1], moved[2], moved[0], carried=True)
        problems, carried = check_carried(github, brought.pulls, enforcement)
        problems += unlinked_problems(brought.unlinked)
        entries += carried
        if move_names_its_own_work(moved[3], body):
            problems += check_pull_request(github, body, opened_at, vocabulary, people, branch, head, args.number,
                                           move=True)[0]
    return finish(label, starting + monikers + problems, enforcement, out, args.record,
                  [args.number] if args.number else [], entries, owner, finished, bool(starting))


def report_range(github, args, vocabulary, people, out):
    enforcement = read_enforcement(args.base)
    brought = brought_pulls(github, args.base_sha, args.head_sha, args.branch, queue=args.queue)
    pulls = brought.pulls
    label = f"the {len(pulls)} pull request(s) between {args.base_sha[:12]} and {args.head_sha[:12]}"
    # The work moves and carried pull requests bring passed when it merged into its own branch, and is checked as
    # carried work; in the merge queue each pull request needs_full_check names is checked again in full.
    direct = [pr for pr in pulls if needs_full_check(pr)] if args.queue else []
    problems, entries = check_carried(github, [pr for pr in pulls if pr not in direct], enforcement)
    problems += unlinked_problems(brought.unlinked)
    finished = []
    for pr in direct:
        entries += [(pr["number"], entry) for entry in pullrequest.read_work_block(pr["body"]).entries]
        if pr["number"] not in exempt_prs(enforcement):
            found, more = check_pull_request(github, pr["body"], pr["createdAt"], vocabulary, people, args.branch,
                                             pr["head_sha"], pr["number"], move=pr["move"])
            problems += [f"PR #{pr['number']}: {p}" for p in found]
            finished += more
    owner = requirement_owners(github, people)[0]
    problems += github.released_requirements()[1] + check_test_monikers(owner)
    # A push or queue group that adds eng/work/enforcement.json starts enforcement too (activation_problems).
    starting = activation_problems(github, enforcement, args.head_sha, vocabulary, people)
    for number, entry in entries:
        print(f"brought: PR #{number} {entry.role} #{entry.issue}", file=out)
    return finish(label, starting + problems, enforcement, out, args.record, [pr["number"] for pr in pulls], entries,
                  owner, finished, bool(starting))


def write_record(path, pull_requests, entries, problems, enforcement, owner=None, finished=()):
    """The work this run's change names, for the run record (eng/ci-record.py): the pull requests, each issue line,
    the problems found and whether they block. And, internal to this run (eng/ci-record.py copies none of it), every
    requirement name the issues hold, active or retired, with the issue that keeps it (requirement_owners' map, in
    workitem.owner_record's form), which the ledger checks each target's C# [Checks] monikers against, and each Feature
    the change finishes (`finishing`, linked_check_entry), whose approved requirements the ledger needs linked checks
    for."""
    record = {
        "pull_requests": pull_requests,
        "work": [{"pr": number, "issue": entry.issue, "role": entry.role, "requirements": entry.requirements}
                 for number, entry in entries],
        "problems": problems, "enforced": enforcement is not None, "finishing": list(finished)}
    if owner is not None:
        record["requirement_names"] = workitem.owner_record(owner)
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    Path(path).write_text(json.dumps(record, indent=1) + "\n", encoding="utf-8")


def finish(label, problems, enforcement, out, record=None, pull_requests=(), entries=(), owner=None, finished=(),
           blocking=False):
    """Prints the result and gives the exit code. Before enforcement starts its problems are reported only, unless
    `blocking`: the change that would start it (activation_problems) fails while any open issue fails."""
    if record:
        write_record(record, list(pull_requests), list(entries), problems, enforcement, owner, finished)
    if not problems:
        print(f"work-check passed for {label}", file=out)
        return 0
    print(f"work-check FAILED for {label}", file=out)
    for line in problems:
        print(f"- {line}", file=out)
    report_only = enforcement is None and not blocking
    if os.environ.get("GITHUB_ACTIONS") == "true":
        # The job's error annotations (section 5); a notice while enforcement has not started.
        level = "notice" if report_only else "error"
        for line in problems:
            print(f"::{level}::{line}", file=sys.stderr)
    if report_only:
        print("REPORT ONLY: enforcement has not started (eng/work/enforcement.json is absent at the base branch), so "
              "these problems do not block the merge yet.", file=out)
        return 0
    if enforcement is None:
        print("BLOCKED: this change adds eng/work/enforcement.json, which starts enforcement, and CI starts enforcing the "
              "rules only when every open issue meets them (requirement review-open-issues).", file=out)
    return 1


def open_issue_problems(github, vocabulary, people):
    """Every problem of every open issue (check_issue), each naming its issue: what must be empty before enforcement
    starts (requirement review-open-issues: "CI starts enforcing the new rules only when every open issue meets
    them"; section 13: "Validate every open issue again. At the moment enforcement starts, capture the actual open
    pull requests in eng/work/enforcement.json"). The issue rules only, without --require-approval: approval controls
    start and public visibility, not filing, so an open issue needs none here, and this check approves no issue and
    writes nothing."""
    problems = []
    for issue in github.all_issues():
        if issue.state != "OPEN":
            continue
        found, _ = check_issue(github, issue.number, vocabulary, people)
        problems += [line if line.startswith(f"#{issue.number}") else f"#{issue.number}: {line}" for line in found]
    return problems


def adds_enforcement(enforcement, head):
    """Whether the change starts enforcement: eng/work/enforcement.json is absent at its base (`enforcement` is None) and
    present at its head commit."""
    if enforcement is not None:
        return False
    return bool(git("ls-tree", "--name-only", head, "--", ENFORCEMENT_FILE,
                    what=f"look for {ENFORCEMENT_FILE} at {head}").strip())


def activation_problems(github, enforcement, head, vocabulary, people):
    """The problems that keep the change adding eng/work/enforcement.json from starting enforcement: each open issue's
    (open_issue_problems). They block even though the rules are still in report mode; any other change has none."""
    if not adds_enforcement(enforcement, head):
        return []
    return [f"Enforcement cannot start yet: {line}" for line in open_issue_problems(github, vocabulary, people)]


if __name__ == "__main__":
    sys.exit(main())
