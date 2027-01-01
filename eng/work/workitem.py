"""The rules for a Denice work item: its denice-work block, its permanent requirement names and its approvals.

Everything here works on plain data (see `Issue`), so CI, the agent skills and the tests share one implementation.
eng/work/validate.py reads the data from GitHub and reports what these functions find.
"""
from dataclasses import dataclass, field, replace
import datetime
import hashlib
import importlib
import json
from pathlib import Path
import re
import sys

ROOT = Path(__file__).resolve().parents[2]
# The pinned yq reader is shared with the CI planner, which keeps it beside itself.
sys.path.insert(0, str(ROOT / ".github/actions/ci-proof-plan"))
yaml_tool = importlib.import_module("yaml_tool")

TYPES = ("Feature", "Task", "Bug")
WORK_APPROVAL_FIELD = "Work approval"
WORK_APPROVED = "Approved"
MONIKER = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*-r[0-9]+")
# What every message about a name that is not a moniker tells the reader to use.
MONIKER_FORMAT = "Use lower-case letters, digits and hyphens ending in -r<number>, e.g. tabs-r3."
BLOCK = re.compile(r"^```denice-work[ \t]*\r?\n(.*?)^```[ \t]*$", re.MULTILINE | re.DOTALL)
SHA256 = r"sha256:([0-9a-f]{64})"
REQUEST = re.compile(r"\A/denice approval-request public[ \t]*\r?\n+```json[ \t]*\r?\n(.*?)\r?\n```[ \t]*\Z", re.DOTALL)
APPROVE = re.compile(rf"\A/denice approve public {SHA256}[ \t]*\Z")
CHALLENGE = re.compile(r"\A/denice challenge ([^\s:]+):[ \t]*(\S.*)\Z", re.DOTALL)
RESOLVE = re.compile(r"\A/denice resolve ([^\s:]+)[ \t]*\Z")
# A reviewer's UAT decision on a Feature's recording, posted by Denice.ai under the reviewer's own GitHub account
# (section 10, "The human decision"). It counts only from an account with Maintain or Admin access; a rejection gives
# its reason.
DECISION = re.compile(rf"\A/denice demonstration (approved|rejected) {SHA256}(?::[ \t]*(\S.*))?\Z", re.DOTALL)
# A decision Denice.ai records with what its reviewer was shown (#315): the one-line decision, then one line
# "ref <owner>/<name>#<issue> revision sha256:<hash>" and what the decision names (verified_decisions, reference). An
# approval of the public text names the challenges it lifts (" challenges none" or " challenges <id>,<id>"), a
# resolution the challenge it lifts (" objection <id>"), and a separate Task pull request approval the Task's parent
# (" parent #<n>"); a challenge names nothing more. Any later line that starts with "ref" makes a /denice comment a
# referenced decision, so a reference that does not verify is never read as part of a reason. The issue's own repository
# (Issue.repository) is the one named; REPOSITORY is Denice's, these rules' own.
REPOSITORY = ("denice-aios", "denice")
REFERENCE = re.compile(r"ref (\S+) revision sha256:([0-9a-f]{64})(.*)")
# The line breaks a referenced decision is read with: each is one "\n".
LINE_BREAK = re.compile("\r\n|[\r\n\f\x85\u2028\u2029]")
# The white space trimmed around a reference line's "ref".
REFERENCE_SPACE = "\t\n\v\f\r \x85\xa0\u1680" + "".join(map(chr, range(0x2000, 0x200B))) + "\u2028\u2029\u202f\u205f\u3000"
# A revision is the SHA-256 of its fields as compact JSON: keys in the order given, a number exactly as written, and in a
# string printable ASCII as it is but for " & ' + < > \ and `; \ and the control characters with a short escape keep it,
# and every other character is \uXXXX (upper-case hex) for each of its UTF-16 code units.
REVISION_PLAIN = frozenset(map(chr, range(0x20, 0x7F))) - frozenset("\"&'+<>\\`")
REVISION_SHORT = {"\\": "\\\\", "\n": "\\n", "\r": "\\r", "\t": "\\t", "\b": "\\b", "\f": "\\f"}
# Completion records, posted only by CI after the required checks pass on working (requirements feature-completion,
# lock-at-development). A record from any other author proves nothing, and neither does a manual close.
CI_AUTHOR = "github-actions"
COMPLETED = re.compile(r"\A/denice completed #(\d+)\r?\ncommit ([0-9a-f]{7,40})  run (\d+)  attempt (\d+)[ \t]*\Z")
DEVELOPMENT = re.compile(r"\A/denice development #(\d+)\r?\ncommit ([0-9a-f]{7,40})  run (\d+)  attempt (\d+)\r?\n"
                         r"locked((?: [^\s]+ sha256:[0-9a-f]{64})+)[ \t]*\Z")

# The block's fields. Public fields are covered by the approval hash; the others are engineering material, and
# editing them leaves an approval in place (requirement publication-approval).
PUBLIC_FIELDS = ("classification", "summary", "guarantees", "without", "with", "capability", "benefits", "systems",
                 "requirements", "retired", "demonstration", "cancellation", "featured", "headline", "introduction",
                 "observed", "expected", "fix-evidence")
PRIVATE_FIELDS = ("schema", "corrects", "release-needed", "notes")
FIELDS = PUBLIC_FIELDS + PRIVATE_FIELDS


class WorkError(ValueError):
    """A denice-work block that cannot be read."""


@dataclass
class Comment:
    id: int
    author: str
    body: str
    created: str
    edited: bool = False
    author_id: int = 0  # the author's account id (databaseId): an account keeps it across a login rename


@dataclass
class Relative:
    number: int
    type: str | None


@dataclass
class Issue:
    number: int
    title: str
    body: str
    type: str | None
    state: str = "OPEN"
    state_reason: str | None = None
    parent: Relative | None = None
    children: list = field(default_factory=list)
    blocked_by: list = field(default_factory=list)
    comments: list = field(default_factory=list)
    work_approval: str | None = None
    repository: tuple = REPOSITORY  # (owner, name) of the issue's repository, which its decision references name


@dataclass
class Vocabulary:
    guarantees: tuple
    elements: tuple
    classifications: tuple
    systems: tuple

    @classmethod
    def read(cls, text, name="eng/work/vocabulary.yaml"):
        data = yaml_tool.read_yaml(text, name, WorkError)
        elements = tuple(element for group in data["elements"].values() for element in group)
        return cls(tuple(data["guarantees"]), elements, tuple(data["classifications"]), tuple(data["systems"]))


def read_people(text, name="eng/work/people.yaml"):
    return frozenset(yaml_tool.read_yaml(text, name, WorkError)["human-developers"])


def read_block(issue):
    """The issue's denice-work block as a mapping. Raises WorkError naming the issue when there is none, more than one,
    or it is not valid YAML."""
    found = BLOCK.findall(issue.body or "")
    if not found:
        raise WorkError(f"#{issue.number}: the issue has no denice-work block. Add one as the denice-work-definition skill describes.")
    if len(found) > 1:
        raise WorkError(f"#{issue.number}: the issue has {len(found)} denice-work blocks. Keep exactly one.")
    block = yaml_tool.read_yaml(found[0], f"#{issue.number} denice-work block", WorkError)
    if block is None:
        block = {}
    if not isinstance(block, dict):
        raise WorkError(f"#{issue.number}: the denice-work block must be a YAML mapping of fields.")
    return block


def _present(value):
    return value not in (None, "", [], {}, False)


def public_text(issue, block):
    """The exact public JSON an approval covers: the issue number, type and title with every public field that has a
    value. Keys are sorted at every level, there is no formatting whitespace, and characters inside strings are kept
    as written (UTF-8)."""
    record = {"issue": issue.number, "type": issue.type, "title": issue.title}
    record.update({name: block[name] for name in PUBLIC_FIELDS if _present(block.get(name))})
    return json.dumps(record, sort_keys=True, separators=(",", ":"), ensure_ascii=False)


def fingerprint(text):
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def approval_request(issue, block):
    """The comment an agent posts to ask for approval of the issue's current public text."""
    return f"/denice approval-request public\n\n```json\n{public_text(issue, block)}\n```"


def _text(value):
    return isinstance(value, str) and value.strip() != ""


def requirement_ids(entries):
    return [entry.get("id") for entry in entries if isinstance(entry, dict)]


def owned_requirements(issue, block):
    """The requirement names an issue's work covers: a Feature's (or Bug's) own requirement ids, or the names a Task
    lists from its parent. Only text names count: a malformed list is check_block's to report."""
    if issue.type != "Task":
        return set(held_names(block)[0])
    entries = block.get("requirements")
    return {name for name in entries if isinstance(name, str)} if isinstance(entries, list) else set()


def check_block(issue, block, vocabulary, parent_block=None):
    """The problems with one issue's own fields and its type rules (requirements validate-work, value-by-type,
    explain-engineering, guarantee-scope, implementation-tasks)."""
    n = f"#{issue.number}"
    problems = []
    add = problems.append
    for name in block:
        if name not in FIELDS:
            add(f"{n}: \"{name}\" is not a denice-work field. Remove it or correct its name.")
    if block.get("schema") != 1:
        add(f"{n}: the denice-work block needs \"schema: 1\".")
    if issue.type not in TYPES:
        add(f"{n}: the issue has no work type. Set its GitHub issue type to Feature, Task or Bug.")
        return problems
    if not _text(block.get("summary")):
        add(f"{n} has no public summary. Add \"summary:\" to its denice-work block and approve it.")
    if not _text(issue.title):
        add(f"{n}: the {issue.type} has no public title.")

    def refuse(*names):
        for name in names:
            if _present(block.get(name)):
                add(f"{n}: a {issue.type} cannot have \"{name}\". Remove it.")

    def listed(name, meaning):
        """The entries of a list field. A value that is not a list is one problem and lists nothing, so its entries are
        never walked."""
        value = block.get(name)
        if name in block and not isinstance(value, list):
            add(f"{n}: \"{name}:\" must be a list of {meaning}.")
            return []
        return value or []

    guarantees = listed("guarantees", f"AIOS guarantees, for example \"guarantees: [{', '.join(vocabulary.guarantees[:1])}]\"")
    listed("retired", "retired requirements, each with \"id\" and \"text\"")
    for system in listed("systems", f"systems, for example \"systems: [{', '.join(vocabulary.systems)}]\""):
        if system not in vocabulary.systems:
            add(f"{n}: \"{system}\" is not a system. Use {', '.join(vocabulary.systems)}.")
    for number in listed("corrects", "issue numbers, for example \"corrects: [411]\""):
        if not isinstance(number, int) or isinstance(number, bool):
            add(f"{n}: corrects lists issue numbers, such as \"corrects: [411]\"; \"{number}\" is not one.")
    if "release-needed" in block and not isinstance(block["release-needed"], bool):
        add(f"{n}: \"release-needed\" must be true or false.")
    if "featured" in block and not isinstance(block["featured"], bool):
        add(f"{n}: \"featured\" must be true or false.")
    check_benefits(issue, block, vocabulary, add)

    if issue.type == "Feature":
        if issue.parent is not None:
            add(f"{n}: a Feature is a top-level issue. Remove it from #{issue.parent.number}'s sub-issues.")
        for child in issue.children:
            if child.type != "Task":
                add(f"{n}: only Tasks can be sub-issues of a Feature; #{child.number} is a {child.type or 'issue without a type'}.")
        refuse("observed", "expected", "fix-evidence")
        classification = block.get("classification")
        if classification not in vocabulary.classifications:
            add(f"{n}: the Feature needs \"classification:\", one of {', '.join(vocabulary.classifications)}.")
        if not isinstance(block.get("requirements"), list) or not block["requirements"]:
            add(f"{n}: the Feature needs at least one requirement under \"requirements:\".")
        if classification == "AIOS Guarantee":
            if not block.get("guarantees"):
                add(f"{n}: an AIOS Guarantee Feature names at least one guarantee under \"guarantees:\".")
            for name in guarantees:
                if name not in vocabulary.guarantees:
                    add(f"{n}: \"{name}\" is not an AIOS guarantee. Use {', '.join(vocabulary.guarantees)}.")
        elif _present(block.get("guarantees")):
            add(f"{n}: only an AIOS Guarantee Feature names guarantees. Remove \"guarantees:\".")
        if classification in ("AIOS Guarantee", "Platform"):
            for name in ("without", "with"):
                if not _text(block.get(name)):
                    add(f"{n}: an {classification} Feature explains what happens {name} the work in \"{name}:\".")
        if classification == "Obvious feature" and not _text(block.get("capability")):
            add(f"{n}: an Obvious feature names the capability in \"capability:\".")
        if classification == "User benefit" and not block.get("benefits"):
            add(f"{n}: a User benefit Feature names at least one benefit under \"benefits:\".")
        if block.get("featured") is True:
            for name in ("headline", "introduction"):
                if not _text(block.get(name)):
                    add(f"{n}: a featured Feature needs \"{name}:\".")
        check_demonstration(n, block.get("demonstration"), add)
    else:
        refuse("classification", "guarantees", "benefits", "without", "with", "capability", "featured", "headline",
               "introduction")

    if issue.type == "Task":
        if issue.parent is None:
            add(f"{n} (Task) has no parent Feature. Add it as a sub-issue of its Feature: gh api -X POST "
                f"repos/denice-aios/denice/issues/<Feature number>/sub_issues -f sub_issue_id=<id of {n}>")
        elif issue.parent.type != "Feature":
            add(f"{n} (Task) has parent #{issue.parent.number}, which is a {issue.parent.type or 'issue without a type'}. A Task's parent is a Feature.")
        for child in issue.children:
            add(f"{n}: a Task has no sub-issues; remove #{child.number}.")
        refuse("observed", "expected", "fix-evidence", "retired")
        names = block.get("requirements") or []
        if not isinstance(names, list) or not all(isinstance(name, str) for name in names):
            add(f"{n}: a Task's \"requirements:\" lists its parent's requirement names, such as \"[tabs-r1]\".")
        elif parent_block is not None:
            owned = set(held_names(parent_block)[0])
            for name in names:
                if name not in owned:
                    add(f"{n}: {name} is not a requirement of #{issue.parent.number}. A Task works within its parent's "
                        "approved requirements; refer the scope change to the developer.")

    if issue.type == "Bug":
        if issue.parent is not None:
            add(f"{n}: a Bug stands on its own. Remove it from #{issue.parent.number}'s sub-issues.")
        for name in ("observed", "expected"):
            if not _text(block.get(name)):
                add(f"{n}: the Bug needs \"{name}:\" describing the {name} behavior.")

    reason = block.get("cancellation")
    if issue.state == "CLOSED" and issue.state_reason == "NOT_PLANNED" and not _text(reason):
        add(f"{n}: the issue was closed as not planned without a reason. Add \"cancellation:\" with the approved reason.")
    if _present(reason) and block.get("featured") is True:
        add(f"{n}: cancelled work cannot be featured. Set \"featured: false\".")
    return problems


# The fields each kind of demonstration plan holds (requirement feature-demonstration; spec 2.3: "For a script,
# viewers-see says what the person watching should see. For an exception, the block holds three separate fields:
# limitation (why a recording would add little), evidence (the alternative), and the human developer's decision, which
# is the approval comment covering them").
# A plan with no kind, or a script plan with no script, is uat_problems' to report, so it is reported once.
DEMONSTRATION_FIELDS = {"script": (("viewers-see", "what the person watching should see"),),
                        "exception": (("limitation", "why a recording would add little"),
                                      ("evidence", "the agreed alternative evidence"))}


def check_demonstration(n, plan, add):
    """The problems with a Feature's demonstration plan of a known kind: each field that kind needs is filled
    (DEMONSTRATION_FIELDS)."""
    if not isinstance(plan, dict) or plan.get("kind") not in DEMONSTRATION_FIELDS:
        return
    for name, meaning in DEMONSTRATION_FIELDS[plan["kind"]]:
        if not _text(plan.get(name)):
            add(f"{n}: the {plan['kind']} demonstration needs \"{name}:\", {meaning}. Agree it in the requirements "
                "review.")


def correction_targets(block):
    """The issue numbers a block's "corrects:" names. An entry that is not a number, or a "corrects:" that is not a list,
    names nothing here; check_block reports it."""
    corrects = block.get("corrects")
    if not isinstance(corrects, list):
        return []
    return [number for number in corrects if isinstance(number, int) and not isinstance(number, bool)]


def corrected_by(number, blocks):
    """The forward links of issue `number`: the other issues whose "corrects:" names it, in number order, found by
    searching `blocks` ({issue number: denice-work block}). Only the back link is written ("Links in both directions:
    corrects points back; the website and the validator find the forward links by searching blocks for corrects naming
    the issue, so several later changes can all refer to #411")."""
    return sorted(other for other, block in blocks.items() if other != number and number in correction_targets(block))


def correction_problems(issue, block, lookup, people, trusted=lambda run, commit, attempt: True):
    """The problems with what an issue corrects (requirement revert-work: "Once a Feature is complete on working, any
    correction, replacement or reversal requires a new top-level Feature, even when the change affects only one of its
    Tasks. Link the new Feature to the original Feature ... If the parent Feature is still in progress and a completed
    Task has already merged into working, create a new Task under that same Feature. Link it to the locked Task").
    `lookup(number)` gives an issue, or None when there is no such issue; a Feature is locked once it has its
    Development record, and a Bug is completed once it has its completion record (records). Refused: a Task under a
    locked Feature that is neither completed nor cancelled (new work on locked work); a "corrects:" entry naming no
    issue or the issue itself; a Task or Feature correcting a completed Bug (completed work is corrected by a new item
    of its own type, so a completed Bug only by a new Bug); a Task correcting anything but a Task of its own parent
    Feature; an issue other than a Feature correcting a locked Feature or one of its Tasks; a Feature correcting a
    Feature, or a Task of a Feature, that is not locked (the correction is a Task under that open Feature: "If saving
    the order proves faulty, add a correction Task to that open Feature"); and a Feature correcting a Task of a locked
    Feature without linking that Feature."""
    n = f"#{issue.number}"
    problems = []

    def locked(feature):
        return feature is not None and any(found.kind == "development" for found in records(feature, trusted))

    def feature_of(target):
        if target.type == "Feature":
            return target
        if target.type == "Task" and target.parent is not None:
            return lookup(target.parent.number)
        return None

    if issue.type == "Task" and issue.parent is not None and issue.parent.type == "Feature":
        parent = lookup(issue.parent.number)
        if locked(parent) and not records(issue, trusted) and not cancelled(issue, people):
            problems.append(f"{n}: its parent Feature #{parent.number} is locked (it has its Development record), so "
                            f"new work on it is a new top-level Feature that corrects #{parent.number}, never a new Task "
                            "under it.")
    corrects = correction_targets(block)
    for number in corrects:
        if number == issue.number:
            problems.append(f"{n}: an issue cannot correct itself; remove #{number} from \"corrects:\".")
            continue
        target = lookup(number)
        if target is None:
            problems.append(f"{n}: \"corrects:\" names #{number}, which is not an issue. Correct the number.")
            continue
        feature = feature_of(target)
        if target.type == "Bug" and issue.type in ("Task", "Feature") and records(target, trusted):
            problems.append(f"{n}: #{number} is a completed Bug; only a new Bug can correct it. Open one with "
                            f"\"corrects: [{number}]\".")
        elif issue.type == "Task":
            same_parent = (target.type == "Task" and target.parent is not None and issue.parent is not None
                           and target.parent.number == issue.parent.number)
            if not same_parent:
                problems.append(f"{n}: a Task corrects a Task of its own parent Feature; #{number} is not one. To correct "
                                "other work, open a new top-level Feature that corrects it.")
        elif issue.type == "Feature":
            if target.type not in ("Feature", "Task"):
                problems.append(f"{n}: a Feature corrects a Feature or one of its Tasks; #{number} is a "
                                f"{target.type or 'issue without a type'}.")
            elif feature is not None and not locked(feature):
                problems.append(f"{n}: it corrects #{number}, work of Feature #{feature.number}, which is still in "
                                "progress (it has no Development record); add a correction Task under the open Feature "
                                f"#{feature.number} instead of a new top-level Feature.")
            elif target.type == "Task" and locked(feature) and feature.number not in corrects:
                problems.append(f"{n}: it corrects #{number}, a Task of the locked Feature #{feature.number}; link the "
                                f"original Feature too: \"corrects:\" also names #{feature.number}.")
        elif locked(feature):
            problems.append(f"{n}: #{number} is locked work of Feature #{feature.number}; only a new top-level Feature "
                            f"can correct it. Open one with \"corrects: [{feature.number}]\".")
    return problems


def check_benefits(issue, block, vocabulary, add):
    benefits = block.get("benefits") or []
    if not isinstance(benefits, list):
        add(f"#{issue.number}: \"benefits:\" must be a list of entries with \"element\" and \"explanation\".")
        return
    for index, benefit in enumerate(benefits, 1):
        if not isinstance(benefit, dict):
            add(f"#{issue.number}: benefit {index} needs \"element\" and \"explanation\".")
            continue
        if benefit.get("element") not in vocabulary.elements:
            add(f"#{issue.number}: benefit {index}: \"{benefit.get('element')}\" is not one of Bain's consumer "
                "Elements of Value in eng/work/vocabulary.yaml. Adding an element needs a repository administrator's approval.")
        if not _text(benefit.get("explanation")):
            add(f"#{issue.number}: benefit {index} needs an \"explanation\" of how the Feature delivers it.")


def check_names(issues_blocks, histories=None):
    """The problems with permanent requirement names across every issue, open, closed and retired (requirement
    requirement-format). `issues_blocks` maps issue number to its block; the lowest issue number keeps a name."""
    return name_owners(issues_blocks, histories)[1]


def name_owners(issues_blocks, histories=None):
    """(owner, problems): every valid requirement name across the issues, {name: (issue number, "active" or "retired")},
    the lowest issue number keeping a name; and check_names' problems. An issue holds the names its current block lists
    and every name any of its approved texts listed (`histories`, {number: approved_history}): "Each requirement receives
    a unique, permanent moniker when created", so a name dropped from an issue stays that issue's, and another issue
    listing it later, approved or not, is refused (no approval of another issue moves a name). A name ever retired in
    its issue's approved texts is held as retired. Approval is evidence that an issue held a name, not when it was
    created: which issue keeps a name is still the lowest number."""
    owner = {}
    problems = []
    histories = histories or {}

    def claim(number, name, kind):
        """Gives `name` to issue `number`, or the problem when an issue with a lower number holds it."""
        if name in owner:
            first, first_kind = owner[name]
            if first == number:
                return
            if first_kind == "retired":
                problems.append(f"#{number}: {name} was retired in #{first} and can never be reused. Choose a new moniker.")
            else:
                problems.append(f"#{number}: {name} is already used by #{first}. Choose an unused moniker.")
            return
        owner[name] = (number, kind)

    for number in sorted({*issues_blocks, *histories}):
        block = issues_blocks.get(number) or {}
        entries = [("active", e) for e in (block.get("requirements") or [])
                   if isinstance(e, dict) or not isinstance(block.get("requirements"), list)]
        entries += [("retired", e) for e in (block.get("retired") or [])]
        for index, (kind, entry) in enumerate(entries, 1):
            if not isinstance(entry, dict):
                continue
            name = entry.get("id")
            if name is None:
                if kind == "active":
                    problems.append(f"#{number}: requirement {index} has no id. Add \"id: <slug>-r<n>\" to it.")
                else:
                    problems.append(f"#{number}: a retired requirement has no id. Keep its original \"id:\".")
                continue
            if not isinstance(name, str) or not MONIKER.fullmatch(name):
                problems.append(f"#{number}: \"{name}\" is not a valid moniker. {MONIKER_FORMAT}")
                continue
            if kind == "active" and not _text(entry.get("text")):
                problems.append(f"#{number}: requirement {name} has no \"text:\".")
            if kind == "active" and not _text(entry.get("check")):
                # requirement acceptance: "For each requirement, describe what a reviewer can observe and the simplest
                # practical way to check it."
                problems.append(f"#{number}: requirement {name} has no \"check:\". Add the simplest practical way a "
                                "reviewer can check it; if it cannot be checked as written, flag the gap for review.")
            claim(number, name, kind)
        approved = histories.get(number) or []
        retired = {name for text in approved for name in held_names(text)[1]}
        for name in sorted({name for text in approved for name in sum(held_names(text), [])}):
            if MONIKER.fullmatch(name):
                claim(number, name, "retired" if name in retired else "active")
    return owner, problems


def owner_record(owner):
    """The owner map as work-check's record keeps it (eng/work/validate.py write_record): {name: {"issue", "kind"}}."""
    return {name: {"issue": number, "kind": kind} for name, (number, kind) in sorted(owner.items())}


def owner_from_record(record):
    """The owner map from work-check's record (owner_record's form)."""
    return {name: (entry["issue"], entry["kind"]) for name, entry in record.items()}


def test_moniker_problems(owner, cited):
    """The problems with the requirement names tests check: `cited` is [(where, moniker)], where naming the test for the
    message. A moniker must be a requirement name some issue holds (`owner`, name_owners' map: each issue's current block
    and approved texts, open or closed), and not a retired one: "Retired monikers are never reused"."""
    problems = []
    for where, name in cited:
        if name not in owner:
            problems.append(f"{where} checks {name}, which no issue lists as a requirement. Check an existing "
                            "requirement's moniker, or add the requirement to its issue first.")
        elif owner[name][1] == "retired":
            problems.append(f"{where} checks {name}, which was retired in #{owner[name][0]} and can never be reused. "
                            "Check the requirement that replaced it.")
    return problems


def approved_texts(issue, people, notes=None):
    """Each approval of the issue's public text that counts, oldest first, as (sha256, text): posted by a listed human
    developer, never edited, naming the exact bytes a request comment on the same issue carries, and, when it carries a
    reference, verified (verified_decisions). A deleted comment is simply absent, so it approves nothing. Each approval
    ignored is explained in `notes`."""
    return [(digest, text) for _, digest, text in _approvals(verified_decisions(issue, people, notes), people, notes)]


def _approvals(issue, people, notes=None):
    """approved_texts' approvals of an issue whose references are already read, each as (the comment that approved,
    sha256, text)."""
    n = f"#{issue.number}"
    notes = [] if notes is None else notes
    requested = {}
    for comment in issue.comments:
        match = REQUEST.match(comment.body.strip())
        if match:
            requested.setdefault(fingerprint(match.group(1)), match.group(1))
    approvals = []
    for comment in sorted(issue.comments, key=lambda c: c.created):
        match = APPROVE.match(comment.body.strip())
        if not match:
            continue
        digest = match.group(1)
        if comment.author not in people:
            notes.append(f"{n}: ignored an approval by {comment.author}, who is not listed in eng/work/people.yaml.")
            continue
        if comment.edited:
            notes.append(f"{n}: ignored the approval of sha256:{digest[:12]}…, which was edited after it was posted.")
            continue
        if digest not in requested:
            notes.append(f"{n}: ignored the approval of sha256:{digest[:12]}…: no approval request on the issue "
                         "carries text with that fingerprint.")
            continue
        approvals.append((comment, digest, requested[digest]))
    return approvals


def read_approvals(approvals):
    """approved_texts' [(sha256, text)] with each text read as JSON; one that is not a JSON object holds no names."""
    read = []
    for digest, text in approvals:
        try:
            data = json.loads(text)
        except ValueError:
            continue
        if isinstance(data, dict):
            read.append((digest, data))
    return read


def approved_history(issue, people):
    """The issue's approved public texts that count (approved_texts), oldest first, read as JSON (read_approvals)."""
    return [data for _, data in read_approvals(approved_texts(issue, people))]


def held_names(text):
    """([active names], [retired names]) a block or an approved public text lists, in order; an id that is not text
    names nothing (check_names reports it)."""
    def names(entries):
        return [name for name in requirement_ids(entries if isinstance(entries, list) else []) if isinstance(name, str)]
    return names(text.get("requirements")), names(text.get("retired"))


def history_problems(n, approvals, block):
    """The problems with an issue's requirement names across its approvals (`approvals`, [(sha256, approved text)]
    oldest first) and its current block ("Each requirement receives a unique, permanent moniker when created"): a name
    any approved text lists must be in the current block and in the newest approved text, active or retired; and a
    name retired in one approved text may never be active in a later one or now ("Retired monikers are never reused",
    within the issue that retired them too). A name an approval in between left out and a later one lists again never
    left its issue (name_owners keeps it there), so restoring it is not reuse. Each name's problem is given once."""
    now_active, now_retired = held_names(block)
    newest_digest, newest = approvals[-1] if approvals else (None, {})
    newest_active, newest_retired = held_names(newest)
    problems, dropped, returned = [], set(), set()
    for index, (digest, earlier) in enumerate(approvals):
        active, retired = held_names(earlier)
        for name in active + retired:
            if name in dropped:
                continue
            if name not in now_active + now_retired:
                dropped.add(name)
                problems.append(f"{n}: {name} was in the approved text and is now missing. Move it to \"retired:\" "
                                "instead of deleting it.")
            elif name not in newest_active + newest_retired:
                dropped.add(name)
                problems.append(f"{n}: {name} was in the approved text sha256:{digest[:12]}… and is missing from the "
                                f"newest approved text sha256:{newest_digest[:12]}…. Get the text that lists it again "
                                "approved, or retire it.")
        later_active = [name for _, text in approvals[index + 1:] for name in held_names(text)[0]] + now_active
        for name in retired:
            if name not in returned and name in later_active:
                returned.add(name)
                problems.append(f"{n}: {name} was retired in {n} and can never be reused. Choose a new moniker.")
    return problems


@dataclass
class Approval:
    """Where an issue's public text stands. `approved` is the text of the newest valid approval (None when there is
    none); `current` says whether it is the issue's text now."""
    current_hash: str
    approved: str | None = None
    approved_hash: str | None = None
    current: bool = False
    problems: list = field(default_factory=list)
    notes: list = field(default_factory=list)


def check_approval(issue, block, people):
    """Read the issue's approval-request and approval comments (requirement publication-approval). An approval counts
    when a listed human developer posted it, it was never edited, and a request comment on the same issue carries the
    exact bytes it names. A deleted comment is simply absent, so it approves nothing. An approval, challenge or
    resolution that carries a reference counts only verified (verified_decisions)."""
    n = f"#{issue.number}"
    text = public_text(issue, block)
    state = Approval(current_hash=fingerprint(text))
    issue = verified_decisions(issue, people, state.notes)
    approvals = approved_texts(issue, people, state.notes)
    if approvals:
        state.approved_hash, state.approved = approvals[-1]
    state.current = state.approved_hash == state.current_hash
    state.problems += history_problems(n, read_approvals(approvals), block)
    for name in _open_challenges(issue, people, state.current_hash):
        state.problems.append(f"{n}: the check for {name} is challenged. The developer answers with \"/denice resolve "
                              f"{name}\" or approves revised text.")
    return state


def _listed(issue, people):
    """The issue's comments that can be a developer's decision, oldest first, each with its text: a listed human
    developer's, never edited. The repository is public: no one else's challenge holds the work (requirement
    acceptance)."""
    return [(comment, comment.body.strip()) for comment in sorted(issue.comments, key=lambda c: c.created)
            if comment.author in people and not comment.edited]


def _open_challenges(issue, people, current_hash):
    """{requirement name: the comment that challenges its check} for each check challenged now: a resolution lifts the
    challenge of its name, an approval of the current text (`current_hash`) every challenge posted before it, and a later
    challenge of a name takes the earlier one's place."""
    challenged = {}
    for comment, body in _listed(issue, people):
        if match := CHALLENGE.match(body):
            challenged[match.group(1)] = comment
        elif match := RESOLVE.match(body):
            challenged.pop(match.group(1), None)
        elif (match := APPROVE.match(body)) and match.group(1) == current_hash:
            challenged = {name: challenge for name, challenge in challenged.items() if challenge.created > comment.created}
    return challenged


def verified_decisions(issue, people, notes=None, also=None):
    """The issue as its referenced decisions (REFERENCE) let the rules read it. A referenced decision counts, as its
    first line, only when a listed human developer posted it, it was never edited, and it is exactly the comment the
    comments posted before it (by comment id, GitHub's posting order, each read this way) give for that decision
    (reference). Any other referenced decision counts as nothing, so one made from a page that showed another revision,
    or that names another objection, never takes effect; each refused approval, challenge or resolution is explained in
    `notes`. `also` verifies a separate Task pull request approval (eng/work/pullrequest.py task_pr_reference). A comment
    without a reference is read as it is."""
    if not _references(issue):
        return issue
    n = f"#{issue.number}"
    notes = [] if notes is None else notes
    read = list(issue.comments)
    before = []
    for index in sorted(range(len(read)), key=lambda i: read[i].id):
        comment = read[index]
        body = _referenced(comment)
        if body is not None:
            first = body.partition("\n")[0]
            why = _unverified(comment, body, replace(issue, comments=before), people, also)
            if why and any(form.match(first.strip()) for form in (APPROVE, CHALLENGE, RESOLVE)):
                notes.append(f"{n}: ignored \"{first.strip()}\" by {comment.author}: {why}.")
            read[index] = replace(comment, body="" if why else first)
        before.append(read[index])
    return replace(issue, comments=read)


def _references(issue):
    """Whether any comment on the issue has a reference line (_reference_line): only then are references read."""
    return any(_reference_line(comment.body) for comment in issue.comments)


def _reference_line(body):
    """Whether a comment's text has a reference line: a line after its first that starts with "ref" and white space, or
    is "ref" alone."""
    return any(line.lstrip(REFERENCE_SPACE).startswith(("ref ", "ref\t")) or line.strip(REFERENCE_SPACE) == "ref"
               for line in body.split("\n")[1:])


def _referenced(comment):
    """The comment's text with its line breaks read as one "\\n" each (LINE_BREAK) when it is a referenced decision: a
    /denice command with a reference line. None otherwise."""
    body = LINE_BREAK.sub("\n", comment.body)
    return body if body.startswith("/denice ") and _reference_line(body) else None


def _unverified(comment, body, before, people, also):
    """Why the referenced decision `body` does not count (verified_decisions), naming what differs; None when it does."""
    if comment.edited:
        return "it was edited after it was posted"
    if comment.author not in people:
        return "its author is not listed in eng/work/people.yaml"
    wanted = reference(body.partition("\n")[0], before, people, also)
    if wanted is None:
        return f"#{before.number} held nothing that decision could decide when it was posted"
    if body == wanted:
        return None
    found, expected = (REFERENCE.fullmatch(text.partition("\n")[2]) for text in (body, wanted))
    if found is None:
        return f"its reference is not the one line \"{expected.group(0)}\""
    target = expected.group(1)
    differences = []
    if found.group(1) != target:
        differences.append(f"it decides {found.group(1)}, not {target}")
    if found.group(2) != expected.group(2):
        differences.append(f"it was decided at revision sha256:{found.group(2)[:12]}…, but {target} was at revision "
                           f"sha256:{expected.group(2)[:12]}… when it was posted")
    if found.group(3) != expected.group(3):
        differences.append(f"it names \"{found.group(3).strip() or 'nothing more'}\" where {target} then held "
                           f"\"{expected.group(3).strip() or 'nothing more'}\"")
    return "; ".join(differences)


def reference(first, before, people, also=None):
    """The whole comment a referenced decision whose first line is `first` must be to count (REFERENCE), as `before`
    gives it: the issue with only the comments posted before the decision, each read as verified_decisions reads it.
    None when `before` holds nothing the decision can decide. The proposed text is the newest unedited approval
    request's. Approving it turns on that text, every challenge and resolution of any check and every approval that
    counts (approved_texts), and names the challenges it lifts. A challenge or resolution turns on the requirement's
    wording in that text, every challenge and resolution of it, and the challenge standing, which a resolution names;
    a resolution needs a standing challenge, and a challenge a requirement the text lists. `also` gives what a separate
    Task pull request approval names (verified_decisions)."""
    def written(revision, detail=""):
        return f"{first}\nref {'/'.join(before.repository)}#{before.number} revision sha256:{revision}{detail}"

    if also is not None and (named := also(first, before)) is not None:
        return written(*named)
    requests = [match.group(1) for comment in sorted(before.comments, key=lambda c: c.id)
                if not comment.edited and (match := REQUEST.match(comment.body.strip()))]
    proposed = _exact_json(requests[-1]) if requests else None
    if not isinstance(proposed, dict):
        return None
    digest = fingerprint(requests[-1])
    decisions = [(match.group(1), comment.id if match.re is CHALLENGE else -comment.id)
                 for comment, body in _listed(before, people) if (match := CHALLENGE.match(body) or RESOLVE.match(body))]
    standing = _open_challenges(before, people, digest)
    approve = APPROVE.match(first.strip())
    if approve and approve.group(1) == digest:
        lifted = ",".join(str(challenge.id) for challenge in sorted(standing.values(), key=lambda c: c.id))
        approvals = [f"{comment.author.lower()} {approved} {_seconds(comment.created)}"
                     for comment, approved, _ in _approvals(before, people)]
        return written(_revision({"sha256": digest, "decisions": [signed for _, signed in decisions],
                                  "approvals": approvals}), f" challenges {lifted or 'none'}")
    match = RESOLVE.match(first) or CHALLENGE.match(first)
    if not match:
        return None
    name = match.group(1)
    entries = proposed.get("requirements") if isinstance(proposed.get("requirements"), list) else []
    wording = next((entry for entry in entries
                    if entry == name or isinstance(entry, dict) and entry.get("id") == name), None)
    held = standing.get(name)
    if match.re is RESOLVE and held is None or match.re is CHALLENGE and wording is None:
        return None
    return written(_revision({"requirement": name, "wording": wording,
                              "decisions": [signed for named, signed in decisions if named == name],
                              "standing": held.id if held else None}),
                   f" objection {held.id}" if match.re is RESOLVE else "")


@dataclass(frozen=True)
class _Number:
    """A JSON number exactly as written, so a revision keeps a requirement's wording byte for byte."""
    text: str


def _exact_json(text):
    """`text` read as JSON with every number kept as written (_Number); None when it is not JSON (NaN and Infinity are
    not)."""
    def refuse(constant):
        raise ValueError(f"{constant} is not JSON")
    try:
        return json.loads(text, parse_int=_Number, parse_float=_Number, parse_constant=refuse)
    except (ValueError, RecursionError):
        return None


def _seconds(at):
    """A GitHub time as whole seconds since 1970, as a revision lists an approval's."""
    return int(datetime.datetime.fromisoformat(at.replace("Z", "+00:00")).timestamp())


def _revision(fields):
    """The SHA-256 of `fields` in a revision's JSON (REVISION_PLAIN)."""
    return fingerprint(_revision_json(fields))


def _revision_json(value):
    """`value` in a revision's JSON (REVISION_PLAIN): compact, keys in the order given, a number as written."""
    if value is None or isinstance(value, bool):
        return {None: "null", True: "true", False: "false"}[value]
    if isinstance(value, _Number):
        return value.text
    if isinstance(value, int):
        return str(value)
    if isinstance(value, str):
        return '"' + "".join(map(_revision_character, value)) + '"'
    if isinstance(value, list):
        return "[" + ",".join(map(_revision_json, value)) + "]"
    return "{" + ",".join(f"{_revision_json(key)}:{_revision_json(item)}" for key, item in value.items()) + "}"


def _revision_character(character):
    """One character of a string in a revision's JSON (REVISION_PLAIN, REVISION_SHORT)."""
    if character in REVISION_PLAIN:
        return character
    if character in REVISION_SHORT:
        return REVISION_SHORT[character]
    units = character.encode("utf-16-be", "surrogatepass")
    return "".join(f"\\u{int.from_bytes(units[i:i + 2], 'big'):04X}" for i in range(0, len(units), 2))


def check_ready(issue, approval, parent=None, parent_approval=None):
    """The problems that keep approved work from starting or being delivered: the Work approval field and a current
    approval of the exact public text, for the issue and, for a Task, its parent Feature."""
    n = f"#{issue.number}"
    problems = []
    if issue.work_approval != WORK_APPROVED:
        shown = issue.work_approval or "unset"
        problems.append(f"{n}: Work approval is {shown}. Implementation and delivery need it set to Approved after the "
                        "approvals are recorded.")
    if approval.approved is None:
        problems.append(f"{n}: the public text has no approval. Post the approval request and wait for the developer's "
                        "\"/denice approve public sha256:…\".")
    elif not approval.current:
        problems.append(f"{n}: the public text changed after it was approved (approved sha256:{approval.approved_hash[:12]}…, "
                        f"now sha256:{approval.current_hash[:12]}…). Request approval of the new text.")
    if issue.type == "Task" and parent is not None and parent_approval is not None:
        if parent.work_approval != WORK_APPROVED or not parent_approval.current:
            problems.append(f"{n}: its parent Feature #{parent.number} is not approved. A Task is approved only inside an "
                            "approved Feature.")
    return problems


@dataclass(frozen=True)
class Decision:
    """One valid UAT decision on a recording: approved or rejected, the rejection's reason, and the comment that recorded
    it (its author's login and account id, its id and when it was posted), so an acceptance can be kept exactly as it
    was made."""
    decision: str
    reason: str
    by: str
    comment: int
    at: str
    by_id: int


def demonstration_decisions(issue, may_decide):
    """({recording sha256: Decision}, notes): the newest valid UAT decision on the issue for each recording. A decision
    counts when `may_decide` says its author has Maintain or Admin access now, it was never edited, it has no reference
    line (REFERENCE) and, for a rejection, it gives a reason."""
    n = f"#{issue.number}"
    decisions, notes = {}, []
    referenced = _references(issue)
    for comment in sorted(issue.comments, key=lambda c: c.created):
        match = DECISION.match(comment.body.strip())
        if not match:
            continue
        decision, digest, reason = match.group(1), match.group(2), (match.group(3) or "").strip()
        if referenced and _referenced(comment) is not None:
            notes.append(f"{n}: ignored the {decision} decision on recording sha256:{digest[:12]}…, which has a reference "
                         "line: a demonstration decision is its one line, and no reference verifies one.")
        elif comment.edited:
            notes.append(f"{n}: ignored the {decision} decision on recording sha256:{digest[:12]}…, which was edited "
                         "after it was posted.")
        elif decision == "rejected" and not reason:
            notes.append(f"{n}: ignored the rejection of recording sha256:{digest[:12]}…, which gives no reason.")
        elif not may_decide(comment.author):
            notes.append(f"{n}: ignored the {decision} decision on recording sha256:{digest[:12]}… by {comment.author}, "
                         "who does not have Maintain or Admin access.")
        else:
            decisions[digest] = Decision(decision, reason, comment.author, comment.id, comment.created, comment.author_id)
    return decisions, notes


# The system a Feature's `systems:` names, as a recording's sidecar names it (eng/run-diagnostics.sh's OS).
RECORDING_OS = {"macOS": "macos", "Windows": "windows", "Linux": "linux"}


def uat_problems(issue, block, current, decisions, where, alternative=None):
    """The problems that keep the merge that finishes a Feature from passing UAT (section 10). Every system the Feature
    supports (its approved `systems:`) needs its current recording of the change under review to have passed and to be
    approved, for that exact file, by a maintainer or administrator; a missing, failed, pending or rejected recording
    on any of them fails, even when another system passes. An approved exception, agreed in the requirements review,
    stands in for the recordings when the agreed alternative evidence exists: `alternative` is (the pull request's
    Evidence line for the Feature or None, the SHA-256 of the file it names as CI read it or None, why it could not be
    read or None). `current` maps each recording system (RECORDING_OS) to the newest recording CI made of the change
    that names the Feature, or None; `where` names the change for the messages."""
    n = f"#{issue.number}"
    plan = block.get("demonstration")
    if not isinstance(plan, dict) or plan.get("kind") not in ("script", "exception"):
        return [f"{n}: the Feature has no demonstration plan, so it cannot pass UAT. Agree one in the requirements "
                "review (kind: script, or an approved exception)."]
    if plan["kind"] == "exception":
        # The exception itself is part of the approved public text, which the approval check already requires; the
        # file it agreed on must exist and be the one named (approval of the plan cannot stand in for the report).
        named, digest, reason = alternative or (None, None, None)
        if named is None:
            return [f"{n}: the approved exception needs its agreed evidence ({plan.get('evidence') or 'the agreed file'}). "
                    f"Name it in the description: \"Evidence: #{issue.number} run <run> attempt <attempt> file "
                    "<artifact>/<file> sha256:<hash>\"."]
        if reason:
            return [f"{n}: the agreed evidence {named.artifact}/{named.path} (run {named.run}, attempt {named.attempt}) "
                    f"cannot be used: {reason}."]
        if digest != named.sha256:
            return [f"{n}: {named.artifact}/{named.path} in run {named.run} has sha256:{(digest or '')[:12]}…, not the "
                    f"named sha256:{named.sha256[:12]}…. Name the file CI made."]
        return []
    script = plan.get("script")
    if not isinstance(script, str) or not script.strip():
        # A plan that names no script can never authorize a recording: which script is the Feature's UAT is unknown.
        return [f"{n}: its demonstration names no script, so no recording can be its UAT. Add the agreed Diagnostics "
                "script as demonstration.script and approve it."]
    systems = block.get("systems") or []
    if not systems:
        return [f"{n}: the Feature names no systems, so UAT cannot tell which recordings it needs. Add \"systems:\" to "
                "its denice-work block and approve it."]
    problems = []
    for system in systems:
        recording = current.get(RECORDING_OS.get(system))
        if recording is None:
            problems.append(f"{n}: UAT needs a {system} recording of this change. Run {script} on {system} in {where} or "
                            "a probe on its head, then ask a maintainer or administrator to approve it on Denice.ai.")
            continue
        digest = recording.get("recording_sha256")
        place = f"{system}, run {recording.get('run_id')}"
        if recording.get("unreadable"):
            problems.append(f"{n}: the current {system} recording attempt of this change ({place}) cannot be identified "
                            f"({recording['unreadable']}), so UAT cannot pass on {system}. Record it again.")
            continue
        if recording.get("result") != "PASS" or digest is None:
            what = "did not pass" if recording.get("result") != "PASS" else "produced no video"
            problems.append(f"{n}: the current {system} recording of this change ({place}) {what}. Fix the Feature "
                            "and record it again.")
            continue
        found = decisions.get(digest)
        decision, reason = (found.decision, found.reason) if found else (None, "")
        if decision == "rejected":
            problems.append(f"{n}: UAT rejected the {system} recording sha256:{digest[:12]}… ({place}): {reason}. Fix the "
                            "Feature, record it again and get the new recording approved.")
        elif decision != "approved":
            problems.append(f"{n}: UAT is waiting for a maintainer or administrator to approve the {system} recording "
                            f"sha256:{digest[:12]}… ({place}) on Denice.ai. Then run work-check again.")
    return problems


def requirement_hash(entry):
    return fingerprint(json.dumps(entry, sort_keys=True, separators=(",", ":"), ensure_ascii=False))


def completion_record(issue, block, commit, run, attempt):
    """The comment CI posts when an issue's work is complete on working: a Feature's Development record locks the hash
    of each requirement; a Task or Bug gets a completion record."""
    head = f"commit {commit}  run {run}  attempt {attempt}"
    if issue.type != "Feature":
        return f"/denice completed #{issue.number}\n{head}"
    locked = " ".join(f"{e['id']} sha256:{requirement_hash(e)}" for e in block.get("requirements") or [] if isinstance(e, dict))
    return f"/denice development #{issue.number}\n{head}\nlocked {locked}"


@dataclass
class Record:
    """A completion record CI posted: its kind (development or completed), the requirement hashes a Development record
    locks, the commit it was earned by, and the run and attempt that posted it (whose work-complete job kept the
    Feature's accepted UAT first, eng/work/release.py kept_completions)."""
    kind: str
    locked: dict
    commit: str
    run: int
    attempt: int


def records(issue, trusted=lambda run, commit, attempt: True):
    """The issue's completion records posted by CI, each a Record. `trusted` is
    asked whether the run a record names is CI's push run on working or main for the record's commit, with its gate
    passed in that attempt; any other workflow run could post a comment as github-actions, so a record from it proves
    nothing."""
    found = []
    for comment in issue.comments:
        if comment.author != CI_AUTHOR or comment.edited:
            continue
        body = comment.body.strip()
        match = DEVELOPMENT.match(body) or COMPLETED.match(body)
        if not match or int(match.group(1)) != issue.number:
            continue
        run, attempt = int(match.group(3)), int(match.group(4))
        if not trusted(run, match.group(2), attempt):
            continue
        if match.re is DEVELOPMENT:
            pairs = match.group(5).split()
            found.append(Record("development", {pairs[i]: pairs[i + 1][len("sha256:"):] for i in range(0, len(pairs), 2)},
                                match.group(2), run, attempt))
        else:
            found.append(Record("completed", {}, match.group(2), run, attempt))
    return found


def cancelled(issue, people):
    """Whether the work is cancelled: closed as not planned with a cancellation reason the developer approved as part of
    the current public text (requirement cancelled-work). A close alone proves nothing."""
    if issue.state != "CLOSED" or issue.state_reason != "NOT_PLANNED":
        return False
    try:
        block = read_block(issue)
    except WorkError:
        return False
    return _present(block.get("cancellation")) and check_approval(issue, block, people).current


def work_done(issue, completing=(), trusted=lambda run, commit, attempt: True):
    """Whether an issue's work is complete on working: a pull request in hand completes it, or CI has recorded it. A
    manual close proves nothing (requirement feature-completion)."""
    return issue.number in completing or bool(records(issue, trusted))


def check_locked(issue, block, trusted=lambda run, commit, attempt: True):
    """A requirement locked by the Development record cannot change, move to retired or disappear (requirement
    lock-at-development); a later change needs a new Feature that corrects this one (requirement revert-work)."""
    problems = []
    current = {e.get("id"): e for e in block.get("requirements") or [] if isinstance(e, dict)}
    for found in records(issue, trusted):
        for name, digest in found.locked.items():
            entry = current.get(name)
            if entry is None or requirement_hash(entry) != digest:
                problems.append(f"#{issue.number}: requirement {name} of #{issue.number} is locked; open a new Feature "
                                f"that corrects #{issue.number}.")
    return problems
