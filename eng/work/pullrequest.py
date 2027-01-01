"""The rules for a pull request's Work: block and for a separate Task pull request (requirements pr-content,
agent-links, task-pr-exception, feature-pr, ci-enforcement). Plain data in, problems out; eng/work/validate.py reads
GitHub and reports them."""
from dataclasses import dataclass, field
import json
import re

import workitem

WORK_LINE = re.compile(r"^-[ \t]+#(\d+)[ \t]+(completes|contributes)\b[ \t]*(.*)$")
TASK_REQUEST = re.compile(r"\A/denice task-pr-request[ \t]*\r?\n+```json[ \t]*\r?\n(.*?)\r?\n```[ \t]*\Z", re.DOTALL)
TASK_APPROVE = re.compile(rf"\A/denice approve task-pr (\d+) {workitem.SHA256}[ \t]*\Z")
# The file a Feature's approved exception agreed on, as the pull request that finishes the Feature names it (section 10:
# "Identify that file by run, attempt, file and sha256"): one line per Feature, the file as <artifact>/<path in it>.
EVIDENCE_LINE = re.compile(r"^Evidence:[ \t]+#(\d+)[ \t]+run[ \t]+(\d+)[ \t]+attempt[ \t]+(\d+)[ \t]+file[ \t]+"
                           r"([A-Za-z0-9._-]+)/(\S+)[ \t]+sha256:([0-9a-f]{64})[ \t]*$")


@dataclass
class WorkEntry:
    issue: int
    role: str
    requirements: list


@dataclass
class Evidence:
    run: int
    attempt: int
    artifact: str
    path: str
    sha256: str


@dataclass
class WorkBlock:
    entries: list = field(default_factory=list)
    impact: str = ""
    verification: str = ""
    problems: list = field(default_factory=list)
    evidence: dict = field(default_factory=dict)


def work_block_start(lines):
    """The index of the description's `Work:` line, or None."""
    return next((i for i, line in enumerate(lines) if line.strip() == "Work:"), None)


def has_work_block(body):
    return work_block_start((body or "").splitlines()) is not None


def read_work_block(body):
    """The `Work:` section of a pull request description: one `- #<n> completes|contributes [names...]` line per issue,
    then `Impact:` and `Verification:` lines. Closing keywords and titles are never read."""
    block = WorkBlock()
    lines = (body or "").splitlines()
    start = work_block_start(lines)
    if start is None:
        block.problems.append("The description has no \"Work:\" block naming the issues this pull request completes or "
                              "contributes to.")
        return block
    for line in lines[start + 1:]:
        text = line.strip()
        if not text:
            break
        if not text.startswith("-"):
            break
        match = WORK_LINE.match(text)
        if not match:
            block.problems.append(f"Work: line \"{text.lstrip('- ').strip()}\" must read \"- #<issue> completes\" or "
                                  "\"- #<issue> contributes\", optionally followed by requirement names.")
            continue
        names = match.group(3).split()
        block.entries.append(WorkEntry(int(match.group(1)), match.group(2), names))
    if not block.entries and not block.problems:
        block.problems.append("The \"Work:\" block names no issue.")
    seen = set()
    for entry in block.entries:
        if entry.issue in seen:
            block.problems.append(f"Work: names #{entry.issue} more than once.")
        seen.add(entry.issue)
    for line in lines:
        if not line.startswith("Evidence:"):
            continue
        match = EVIDENCE_LINE.match(line.strip())
        if not match:
            block.problems.append(f"\"{line.strip()}\" must read \"Evidence: #<Feature> run <run> attempt <attempt> file "
                                  "<artifact>/<file> sha256:<64 hex digits>\".")
        elif int(match.group(1)) in block.evidence:
            block.problems.append(f"Evidence: names #{match.group(1)} more than once.")
        else:
            block.evidence[int(match.group(1))] = Evidence(int(match.group(2)), int(match.group(3)), match.group(4),
                                                          match.group(5), match.group(6))
    for label in ("Impact", "Verification"):
        found = next((line.split(":", 1)[1].strip() for line in lines if line.startswith(f"{label}:")), "")
        setattr(block, label.lower(), found)
        if not found:
            block.problems.append(f"The description needs an \"{label}:\" line (requirement pr-content).")
    return block


def task_pr_approval(task, people, opened_at):
    """The problems with a separate Task pull request's prior approval (requirement task-pr-exception): a request
    comment on the Task carrying the exact justification as JSON, and the developer's
    `/denice approve task-pr <request comment id> sha256:<hash>` posted before the pull request opened. An edited or
    deleted request or approval does not count, an approval for one Task never covers another, and an approval that
    carries a reference counts only verified (workitem.verified_decisions). Every approval is read: one valid approval
    is enough, so an older approval for a former parent never blocks a newer valid one. With none valid, the most
    recent approval's problem is reported."""
    n = f"#{task.number}"
    task = workitem.verified_decisions(task, people, also=task_pr_reference)
    requests = _task_requests(task)
    parent = task.parent.number if task.parent else None
    problems = []
    for comment in task.comments:
        match = TASK_APPROVE.match(comment.body.strip())
        if not match or comment.author not in people or comment.edited:
            continue
        request_id, digest = int(match.group(1)), match.group(2)
        if request_id not in requests or requests[request_id][0] != digest:
            continue
        _, requested_at, requested_parent = requests[request_id]
        problem = _approval_problem(n, requested_at, requested_parent, parent, comment.created, opened_at)
        if problem is None:
            return []
        problems.append(problem)
    if problems:
        return problems[-1:]
    return [f"{n} is a Task delivered in its own pull request, and {n} has no approval of a separate Task pull request "
            "from a human developer dated before the pull request opened. Close this pull request and deliver "
            f"{n} in its Feature's pull request, or obtain approval first and open a new pull request."]


def task_pr_reference(first, task):
    """What a referenced separate Task pull request approval (workitem.REFERENCE) names, as `task` (with only the
    comments posted before it) gives it: (the request's hash, " parent #<n>") when `first` approves an unedited request
    of the Task posted before it, by the request comment's exact id and hash, and that request names the Task's parent
    now. None otherwise, and for a Task with no parent."""
    match = TASK_APPROVE.match(first)
    if not match or task.parent is None:
        return None
    request = _task_requests(task).get(int(match.group(1)))
    if (request is None or str(int(match.group(1))) != match.group(1) or request[0] != match.group(2)
            or request[2] != task.parent.number):
        return None
    return request[0], f" parent #{task.parent.number}"


def _task_requests(task):
    """The Task's unedited request comments for itself, by comment id: (justification hash, posted at, parent)."""
    requests = {}
    for comment in task.comments:
        match = TASK_REQUEST.match(comment.body.strip())
        if not match:
            continue
        try:
            data = json.loads(match.group(1))
        except json.JSONDecodeError:
            continue
        if not comment.edited and data.get("issue") == task.number and isinstance(data.get("justification"), str):
            requests[comment.id] = (workitem.fingerprint(match.group(1)), comment.created, data.get("parent"))
    return requests


def _approval_problem(n, requested_at, requested_parent, parent, approved_at, opened_at):
    """Why one approval of a matching request does not count, or None when it does."""
    # Spec 4.2: "Record the Task, its parent and the exact justification in a dated request ... Check the author,
    # Task, request hash and timestamps."
    if not requested_at < approved_at:
        return (f"{n}: the approval of a separate pull request is not later than the request it names. The "
                "developer approves a request after it is posted; post the request again and get it approved.")
    if requested_parent != parent:
        return (f"{n}: the approved request names parent Feature {_number(requested_parent)}, but {n}'s parent is "
                f"now {_number(parent)}. Post a new request for this parent and get it approved before opening the "
                "pull request.")
    if approved_at >= opened_at:
        return (f"{n}: the approval of a separate pull request was posted after the pull request opened. The "
                "developer approves the justification before the pull request is opened; close this one and open a "
                "new pull request.")
    return None


def _number(value):
    return f"#{value}" if isinstance(value, int) and not isinstance(value, bool) else "none"


def task_pr_request(task, justification):
    """The comment an agent posts on a Task to ask for a separate Task pull request."""
    parent = task.parent.number if task.parent else None
    data = json.dumps({"issue": task.number, "parent": parent, "justification": justification},
                      sort_keys=True, separators=(",", ":"), ensure_ascii=False)
    return f"/denice task-pr-request\n\n```json\n{data}\n```"
