#!/usr/bin/env python3
"""Check Denice work items against eng/work/workitem.py's rules. The agent runs the same commands CI runs.

  validate.py issue <n> [--require-approval] [--base <ref>]   check one issue (and, with --require-approval, that its
                                                              approved text and Work approval allow implementation)
  validate.py request <n> [--base <ref>]                      print the approval-request comment for the issue's text
  validate.py task-request <n> --justification <text>        print the request comment for a separate Task pull request
  validate.py pr (--number <n> | --body-file <file>) --base <branch>
                                                              check a pull request's Work: block and every issue it
                                                              names (the work-check job runs this)
  validate.py range --base-sha <sha> --head-sha <sha> --base <branch> [--queue]
                                                              check the pull requests a push, promotion or merge-queue
                                                              group brings (--queue rechecks each one in full)
  validate.py complete --base-sha <sha> --head-sha <sha> --base <branch> --run <id> --attempt <n> [--post]
                                                              after the required checks pass on working, print (and with
                                                              --post, write) the completion records the push earns

--base reads eng/work/vocabulary.yaml and people.yaml from that git ref instead of the working tree, so a change that
adds a name to the vocabulary and uses it in the same change cannot approve itself (CI passes the pull request's base).
Exit 0 when nothing is wrong, 1 when the issue breaks a rule, 2 when GitHub or git cannot be read.
"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
import pullrequest  # noqa: E402
import workitem  # noqa: E402
from workitem import Comment, Issue, Relative, WorkError  # noqa: E402

REPOSITORY = ("denice-aios", "denice")
# A pull request from one of these branches into another is a promotion (working to fast, fast to dev, dev to main) or a
# backmerge; its work is what the commits it brings already carry (requirement reuse-links).
PROTECTED_BRANCHES = ("working", "fast", "dev", "main")
ISSUE_QUERY = """
query($owner: String!, $name: String!, $number: Int!, $after: String) {
  repository(owner: $owner, name: $name) {
    issue(number: $number) {
      number title body state stateReason
      issueType { name }
      parent { number issueType { name } }
      subIssues(first: 100) { nodes { number issueType { name } } }
      blockedBy(first: 100) { nodes { number } }
      issueFieldValues(first: 50) {
        nodes { ... on IssueFieldSingleSelectValue { name field { ... on IssueFieldSingleSelect { name } } } }
      }
      comments(first: 100, after: $after) {
        pageInfo { hasNextPage endCursor }
        nodes { databaseId author { login } body createdAt lastEditedAt }
      }
    }
  }
}"""
ALL_QUERY = """
query($owner: String!, $name: String!, $after: String) {
  repository(owner: $owner, name: $name) {
    issues(first: 100, after: $after, orderBy: {field: CREATED_AT, direction: ASC}) {
      pageInfo { hasNextPage endCursor }
      nodes { number title body issueType { name } }
    }
  }
}"""


PR_QUERY = """
query($owner: String!, $name: String!, $number: Int!) {
  repository(owner: $owner, name: $name) {
    pullRequest(number: $number) { number body createdAt baseRefName headRefName baseRefOid headRefOid }
  }
}"""


class Unreadable(RuntimeError):
    """GitHub or git could not be read; the check never passes by default."""


class NoSuchIssue(Unreadable):
    """GitHub answered, and the repository has no issue with that number."""


class GitHub:
    """Reads issues with the GitHub CLI's GraphQL access (GITHUB_TOKEN in CI, the signed-in account locally)."""

    def __init__(self, owner=REPOSITORY[0], name=REPOSITORY[1]):
        self.owner, self.name = owner, name
        self._runs = {}

    def rest(self, path, what):
        result = subprocess.run(["gh", "api", f"repos/{self.owner}/{self.name}/{path}"], capture_output=True, text=True)
        if result.returncode != 0:
            raise Unreadable(f"could not read {what} from GitHub: {result.stderr.strip()}")
        return json.loads(result.stdout)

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
                return issue_from_graphql(raw)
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
        return [{"number": p["number"], "body": p.get("body") or "", "createdAt": p["created_at"],
                 "mergedAt": p.get("merged_at"), "state": p["state"], "head": p["head"]["ref"], "base": p["base"]["ref"],
                 "head_sha": p["head"]["sha"]}
                for p in self.rest(f"commits/{sha}/pulls", f"the pull requests of commit {sha}")]

    def work_check_passed(self, sha):
        """Whether a work-check check run on the commit succeeded."""
        found = self.rest(f"commits/{sha}/check-runs?check_name=work-check&filter=all", f"the check runs of commit {sha}")
        return any(run.get("conclusion") == "success" for run in found.get("check_runs", []))

    def ci_push_run(self, run):
        """Whether a run is CI (.github/workflows/ci.yml) run for a push to working: the only run whose completion records
        count. Any other workflow run can post a comment as github-actions."""
        if run not in self._runs:
            found = self.rest(f"actions/runs/{run}", f"run {run}")
            self._runs[run] = (found.get("path", "").split("@")[0] == ".github/workflows/ci.yml"
                               and found.get("event") == "push" and found.get("head_branch") == "working")
        return self._runs[run]

    def post_comment(self, number, body):
        result = subprocess.run(["gh", "api", "-X", "POST", f"repos/{self.owner}/{self.name}/issues/{number}/comments",
                                 "-f", f"body={body}"], capture_output=True, text=True)
        if result.returncode != 0:
            raise Unreadable(f"could not write the completion record on #{number}: {result.stderr.strip()}")

    def all_issues(self):
        nodes, after = [], None
        while True:
            try:
                page = self.graphql(ALL_QUERY, after=after)["repository"]["issues"]
            except (Unreadable, KeyError, TypeError) as error:
                raise Unreadable(f"could not read the repository's issues from GitHub: {error}") from error
            nodes += page["nodes"]
            if not page["pageInfo"]["hasNextPage"]:
                return [Issue(n["number"], n["title"], n["body"], (n.get("issueType") or {}).get("name")) for n in nodes]
            after = page["pageInfo"]["endCursor"]


def _type(node):
    return (node.get("issueType") or {}).get("name") if node else None


def issue_from_graphql(raw):
    """An Issue from ISSUE_QUERY's issue node."""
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
                          c["createdAt"], c.get("lastEditedAt") is not None)
                  for c in (raw.get("comments") or {}).get("nodes") or []],
        work_approval=field_values.get(workitem.WORK_APPROVAL_FIELD),
    )


def read_file(name, base):
    """eng/work/<name> from the working tree, or from git ref `base`."""
    path = f"eng/work/{name}"
    if base is None:
        return (workitem.ROOT / path).read_text(encoding="utf-8")
    result = subprocess.run(["git", "-C", str(workitem.ROOT), "show", f"{base}:{path}"], capture_output=True, text=True)
    if result.returncode != 0:
        raise Unreadable(f"could not read {path} at {base}: {result.stderr.strip()}")
    return result.stdout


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


def check_issue(github, number, vocabulary, people, require_approval=False):
    """(problems, notes) for one issue. Problems break a rule; notes explain ignored comments and the approval state."""
    issue = github.issue(number)
    try:
        block = workitem.read_block(issue)
    except WorkError as error:
        return [str(error)], []
    parent = parent_block = None
    if issue.type == "Task" and issue.parent is not None:
        parent = github.issue(issue.parent.number)
        try:
            parent_block = workitem.read_block(parent)
        except WorkError:
            parent_block = None
    problems = workitem.check_block(issue, block, vocabulary, parent_block)
    others = blocks_by_number(i for i in github.all_issues() if i.number != number)
    others[number] = block
    problems += [p for p in workitem.check_names(others) if p.startswith(f"#{number}:")]
    problems += workitem.check_locked(issue, block, github.ci_push_run)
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
    return subprocess.run(["git", "-C", str(workitem.ROOT), "rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}"],
                          capture_output=True).returncode == 0


def check_pull_request(github, body, opened_at, vocabulary, people, base_branch=None):
    """Every problem with a pull request, in the specification's validation order (section 5), all reported together.
    An urgent fix into main must name a Bug or a Feature (section 4.3, agent-links)."""
    work = pullrequest.read_work_block(body)
    problems = list(work.problems)
    completed = {entry.issue for entry in work.entries if entry.role == "completes"}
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
                if not workitem.cancelled(task) and not workitem.work_done(task, completed, github.ci_push_run):
                    problems.append(f"#{entry.issue}: this pull request completes the Feature, but its Task #{child.number} "
                                    "is neither completed by this pull request nor already completed on working.")
    if base_branch == "main" and work.entries and not types & {"Bug", "Feature"}:
        problems.append("A fix straight into main must name a Bug or a Feature in its Work: block.")
    return problems


def mainline(base_sha, head_sha):
    """Each commit on the first-parent line from base to head, newest first, as (commit, first parent, second parent):
    the second parent is the head a pull request brought, None when the commit is not a merge."""
    result = subprocess.run(["git", "-C", str(workitem.ROOT), "rev-list", "--first-parent", "--parents",
                             f"{base_sha}..{head_sha}"], capture_output=True, text=True)
    if result.returncode != 0:
        raise Unreadable(f"could not list the commits between {base_sha} and {head_sha}: {result.stderr.strip()}")
    return [tuple((line.split() + [None, None])[:3]) for line in result.stdout.splitlines()]


def has_work_block(body):
    return any(line.strip() == "Work:" for line in (body or "").splitlines())


def is_promotion(pr):
    return pr.get("head") in PROTECTED_BRANCHES and pr.get("base") in PROTECTED_BRANCHES


def brought_pulls(github, base_sha, head_sha, carried=False):
    """The pull requests the commits between two points bring, oldest first, each once. A merged promotion brings the
    pull requests it carried, found on its own first-parent line; each is marked carried (it passed work-check when it
    merged into the branch it came from), unlike the pull requests merged here directly."""
    found = {}
    for commit, first, second in reversed(mainline(base_sha, head_sha)):
        pulls = github.pulls_for_commit(second or commit)
        if second and any(is_promotion(pr) for pr in pulls):
            for pr in brought_pulls(github, first, second, carried=True):
                found.setdefault(pr["number"], pr)
        for pr in pulls:
            if not is_promotion(pr) or second:
                found.setdefault(pr["number"], {**pr, "carried": carried or is_promotion(pr)})
    return list(found.values())


def check_carried(github, pulls, enforcement):
    """A promotion or push carries the work of pull requests that were valid when they merged: each one merged after
    enforcement started needs its Work: block and a passing work-check on its head, unless it is exempt (requirement
    reuse-links; a merge by an administrator can bypass the required check, so the check run itself is read)."""
    problems, entries = [], []
    start = (enforcement or {}).get("start")
    exempt = set((enforcement or {}).get("exempt-prs", []))
    for pr in pulls:
        if is_promotion(pr) and not has_work_block(pr["body"]):
            continue  # a promotion's own block is needed only for a change made during the move
        work = pullrequest.read_work_block(pr["body"])
        entries += [(pr["number"], entry) for entry in work.entries]
        if pr["number"] in exempt or start is None or (pr.get("mergedAt") or pr["createdAt"]) < start:
            continue
        problems += [f"PR #{pr['number']}: {problem}" for problem in work.problems]
        if not work.problems and pr.get("mergedAt") and not github.work_check_passed(pr["head_sha"]):
            problems.append(f"PR #{pr['number']}: it merged without a passing work-check. Bring its work again in a pull "
                            "request that passes, or add it to exempt-prs in eng/work/enforcement.json.")
    return problems, entries


def completion_records(github, pulls, commit, run, attempt):
    """(issue number, comment) for every record the merged work earns and does not have yet, Tasks and Bugs first, then
    each affected Feature. Running it again for the same commit finds the records already written and adds nothing."""
    completes = {entry.issue for pr in pulls for entry in pullrequest.read_work_block(pr["body"]).entries
                 if entry.role == "completes"}
    issues = {number: github.issue(number) for number in sorted(completes)}
    trusted = github.ci_push_run
    done = {n for n, issue in issues.items() if workitem.records(issue, trusted)}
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
        if feature.type != "Feature" or workitem.records(feature, trusted):
            continue
        required = []
        for child in feature.children:
            task = issues.get(child.number) or github.issue(child.number)
            if not workitem.cancelled(task):
                required.append(workitem.work_done(task, done, trusted))
        # Development needs all required work merged: the Feature's own completing pull request, or every Task it
        # still requires (cancelled Tasks are not required).
        if number in completes and all(required) or (required and all(required)):
            pending.append((number, workitem.completion_record(feature, workitem.read_block(feature), commit, run, attempt)))
    return pending


def main(argv=None, github=None, out=sys.stdout):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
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
    span = commands.add_parser("range", help="check the pull requests a push, promotion or merge-queue group brings")
    span.add_argument("--base-sha", required=True)
    span.add_argument("--head-sha", required=True)
    span.add_argument("--base", required=True)
    span.add_argument("--queue", action="store_true", help="recheck each pull request in full (merge queue)")
    complete = commands.add_parser("complete", help="write the completion records a push to working earns")
    complete.add_argument("--base-sha", required=True)
    complete.add_argument("--head-sha", required=True)
    complete.add_argument("--base", required=True)
    complete.add_argument("--run", required=True, type=int)
    complete.add_argument("--attempt", required=True, type=int)
    complete.add_argument("--post", action="store_true")
    args = parser.parse_args(argv)
    github = github or GitHub()
    try:
        vocabulary = workitem.Vocabulary.read(read_file("vocabulary.yaml", args.base))
        people = workitem.read_people(read_file("people.yaml", args.base))
        if args.command == "task-request":
            issue = github.issue(args.number)
            if issue.type != "Task":
                print(f"#{args.number} is not a Task; only a Task can be delivered in a separate pull request.", file=out)
                return 1
            print(pullrequest.task_pr_request(issue, args.justification), file=out)
            return 0
        if args.command == "pr":
            return report_pull_request(github, args, vocabulary, people, out)
        if args.command == "complete":
            pending = completion_records(github, brought_pulls(github, args.base_sha, args.head_sha), args.head_sha,
                                         args.run, args.attempt)
            for number, comment in pending:
                print(f"#{number}:\n{comment}\n", file=out)
                if args.post:
                    github.post_comment(number, comment)
            if not pending:
                print("No new completion records.", file=out)
            return 0
        if args.command == "range":
            return report_range(github, args, vocabulary, people, out)
        if args.command == "request":
            issue = github.issue(args.number)
            print(workitem.approval_request(issue, workitem.read_block(issue)), file=out)
            return 0
        problems, notes = check_issue(github, args.number, vocabulary, people, args.require_approval)
    except Unreadable as error:
        print(str(error), file=out)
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


def report_pull_request(github, args, vocabulary, people, out):
    promotion = None
    if args.number is not None:
        pr = github.pull_request(args.number)
        body, opened_at, label = pr.get("body") or "", pr["createdAt"], f"PR #{args.number}"
        if pr.get("headRefName") in PROTECTED_BRANCHES and pr.get("baseRefName") in PROTECTED_BRANCHES:
            promotion = (pr["baseRefOid"], pr["headRefOid"])
    else:
        body = Path(args.body_file).read_text(encoding="utf-8")
        opened_at, label = "9999-12-31T23:59:59Z", "this pull request (not opened yet)"
    enforcement = read_enforcement(args.base)
    if enforcement is not None and args.number in enforcement.get("exempt-prs", []):
        print(f"work-check: {label} is exempt (eng/work/enforcement.json lists it); steps 2 to 9 were skipped.", file=out)
        return 0
    base_branch = args.base.split("/", 1)[-1]
    if promotion is None:
        problems = check_pull_request(github, body, opened_at, vocabulary, people, base_branch)
    else:
        # Step 9: the promotion carries the work of the pull requests it brings; its own Work: block is needed only
        # for a change made during the move.
        problems, _ = check_carried(github, brought_pulls(github, *promotion), enforcement)
        if has_work_block(body):
            problems += check_pull_request(github, body, opened_at, vocabulary, people, base_branch)
    return finish(label, problems, enforcement, out)


def report_range(github, args, vocabulary, people, out):
    enforcement = read_enforcement(args.base)
    pulls = brought_pulls(github, args.base_sha, args.head_sha)
    label = f"the {len(pulls)} pull request(s) between {args.base_sha[:12]} and {args.head_sha[:12]}"
    if args.queue:
        # Each pull request the group merges here is checked again in full; the work a promotion in the group carries
        # passed when it merged into the branch it came from, and is checked as carried work.
        exempt = set((enforcement or {}).get("exempt-prs", []))
        base_branch = args.base.split("/", 1)[-1]
        problems, _ = check_carried(github, [pr for pr in pulls if pr["carried"]], enforcement)
        for pr in pulls:
            if pr["carried"] or pr["number"] in exempt:
                continue
            problems += [f"PR #{pr['number']}: {p}" for p in check_pull_request(github, pr["body"], pr["createdAt"],
                                                                                 vocabulary, people, base_branch)]
    else:
        problems, entries = check_carried(github, pulls, enforcement)
        for number, entry in entries:
            print(f"carried: PR #{number} {entry.role} #{entry.issue}", file=out)
    return finish(label, problems, enforcement, out)


def finish(label, problems, enforcement, out):
    if not problems:
        print(f"work-check passed for {label}", file=out)
        return 0
    print(f"work-check FAILED for {label}", file=out)
    for line in problems:
        print(f"- {line}", file=out)
    if os.environ.get("GITHUB_ACTIONS") == "true":
        # The job's error annotations (section 5); a notice while enforcement has not started.
        level = "notice" if enforcement is None else "error"
        for line in problems:
            print(f"::{level}::{line}", file=sys.stderr)
    if enforcement is None:
        print("REPORT ONLY: enforcement has not started (eng/work/enforcement.json is absent at the base branch), so "
              "these problems do not block the merge yet.", file=out)
        return 0
    return 1


if __name__ == "__main__":
    sys.exit(main())
