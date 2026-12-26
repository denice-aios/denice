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


@dataclass
class WorkEntry:
    issue: int
    role: str
    requirements: list


@dataclass
class WorkBlock:
    entries: list = field(default_factory=list)
    impact: str = ""
    verification: str = ""
    problems: list = field(default_factory=list)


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
    deleted request or approval does not count, and an approval for one Task never covers another."""
    n = f"#{task.number}"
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
            requests[comment.id] = workitem.fingerprint(match.group(1))
    for comment in task.comments:
        match = TASK_APPROVE.match(comment.body.strip())
        if not match or comment.author not in people or comment.edited:
            continue
        request_id, digest = int(match.group(1)), match.group(2)
        if requests.get(request_id) != digest:
            continue
        if comment.created >= opened_at:
            return [f"{n}: the approval of a separate pull request was posted after the pull request opened. The "
                    "developer approves the justification before the pull request is opened; close this one and open a "
                    "new pull request."]
        return []
    return [f"{n} is a Task delivered in its own pull request, and {n} has no approval of a separate Task pull request "
            "from a human developer dated before the pull request opened. Close this pull request and deliver "
            f"{n} in its Feature's pull request, or obtain approval first and open a new pull request."]


def task_pr_request(task, justification):
    """The comment an agent posts on a Task to ask for a separate Task pull request."""
    parent = task.parent.number if task.parent else None
    data = json.dumps({"issue": task.number, "parent": parent, "justification": justification},
                      sort_keys=True, separators=(",", ":"), ensure_ascii=False)
    return f"/denice task-pr-request\n\n```json\n{data}\n```"
