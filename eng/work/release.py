#!/usr/bin/env python3
"""The signed release record, release-record.json (docs/feature-release-tracking-spec.html, section 11.1): what a
publishing push to fast, dev or main ships, written by the release job before the release is created, signed with
cosign, and checked against the push that publishes it.

  release.py record --branch <fast|dev|main> --tag <tag> --version <asset version> --commit <sha> --run <id>
                    --attempt <n> --dist <folder> --coverage <folder> --evidence <folder> --plan <folder>
                    --diagnostics <folder> [--out <file>]
      write release-record.json (default <dist>/release-record.json) for the push, listing by hash every file the
      release publishes, and copy each coverage record it names into the dist folder so the release publishes them
      beside it
  release.py verify --record <file> --bundle <file> --dist <folder> --commit <sha> --run <id> --attempt <n>
                    [--cosign <program>] -- <cosign verify-blob identity arguments>
      check the record's cosign signature, that its build is the publishing push, and every file it lists by its hash
  release.py branch <tag>
      print the one publishing branch whose release tag form the tag has (validate.release_branch, over TAG_FORMS), for
      eng/check-release.sh; exit 1, saying why, when there is none
  release.py files <record>
      print each file the record lists (listed_files), one per line: the files the release step publishes beside the
      record and its bundle

--coverage holds the downloaded coverage-json-<rid> artifacts and --evidence the evidence artifacts (the targets' test
results, the evidence-rust-<rid> artifacts and the one that carries the build's test-ledger.json), one folder per
artifact; each attempt uploads a target's evidence as <name>-<attempt>, and the record reads the newest up to its own.
--diagnostics holds the downloaded diagnostics-<os> artifacts, one folder each, whose recordings the release job copies
into the dist folder: a restored one's origin.json is read there (build_log).
The previous release in the channel is the nearest earlier tag of the same channel that the commit holds.
Exit 0 when nothing is wrong, 1 when the release breaks a rule, 2 when GitHub, git or a file cannot be read.
"""
import argparse
from dataclasses import dataclass, field
import hashlib
import importlib
import importlib.util
import json
from pathlib import Path
import re
import shutil
import subprocess
import sys

# Python started with -I does not search the script's folder; the work rules sit beside this file.
sys.path.insert(0, str(Path(__file__).resolve().parent))
pullrequest = importlib.import_module("pullrequest")
validate = importlib.import_module("validate")
workitem = importlib.import_module("workitem")
# The test ledger's writer, eng/test-ledger.py, whose shape check the release applies to the ledger it carries.
_spec = importlib.util.spec_from_file_location("test_ledger", workitem.ROOT / "eng" / "test-ledger.py")
test_ledger = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(test_ledger)

# The branch a release is published from, and the channel it publishes.
CHANNELS = {"fast": "alpha", "dev": "beta", "main": "stable"}
# Each channel's release tags, as eng/compute-build-id.sh writes them: fast ends in -internal, dev in -pre-release, and
# main has no suffix.
TAG_FORMS = {"fast": re.compile(r"\d+\.\d+\.\d+-internal"), "dev": re.compile(r"\d+\.\d+\.\d+-pre-release"),
             "main": re.compile(r"\d+\.\d+\.\d+")}
# The CI units, the single source of the six .NET targets and the Rust gate's targets, with the artifact each one
# hands to the release.
CATALOG = workitem.ROOT / ".github/ci-units.yml"
RECORD = "release-record.json"
BUNDLE = f"{RECORD}.cosign.bundle"
# A start every merge comes after: before enforcement starts nothing blocks, and the problems of a written Work: block
# are still reported.
EVERY_MERGE = {"start": ""}


@dataclass
class Findings:
    """What the record or the check found: problems stop the release, notes explain."""
    problems: list = field(default_factory=list)
    notes: list = field(default_factory=list)


# A file's SHA-256, read in pieces: eng/check-recording.py's, which checks a recording the same way.
file_sha256 = validate.check_recording.sha256_of


def read_json(path):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        raise validate.Unreadable(f"could not read {path}: {error}") from error


def field_of(document, name, path):
    """A required field of a JSON file this module reads; Unreadable naming the file when it is absent."""
    if not isinstance(document, dict) or name not in document:
        raise validate.Unreadable(f"{path} has no \"{name}\"")
    return document[name]


@dataclass
class Targets:
    """Each target's artifacts the release reads, from the CI units: the .NET coverage record's artifact, the test
    results' artifact (the evidence of the unit that ran the target's tests, the coverage unit's upstream), the Rust
    gate's artifact, and the Rust gate artifacts that carry the target's Rust test results, rust-tests-<rid>.json (marked
    `tests: true` in the CI units), each {rid: artifact name}."""
    coverage: dict
    tests: dict
    rust: dict
    rust_tests: dict


def catalog_units(catalog=CATALOG):
    """Every CI unit (.github/ci-units.yml). The catalog names the Rust gate's inputs once, as an anchor its six units
    alias."""
    return workitem.yaml_tool.read_yaml(Path(catalog).read_text(encoding="utf-8"), str(catalog), validate.Unreadable,
                                        anchors=True)


def release_targets(catalog=CATALOG):
    """The release's Targets, from the CI units."""
    units = catalog_units(catalog)
    by_id = {unit["id"]: unit for unit in units}

    def handed(unit, prefix):
        return next(a["name"] for a in unit.get("artifacts") or [] if a.get("for") == "release" and a["name"].startswith(prefix))

    found = Targets({}, {}, {}, {})
    for unit in units:
        if unit.get("job") == "coverage":
            rid = unit["matrix"]["target"]
            found.coverage[rid] = handed(unit, "coverage-json-")
            found.tests[rid] = handed(by_id[unit["upstream"][0]], "evidence-")
        elif unit.get("job") == "rust-gate":
            found.rust[unit["matrix"]["rid"]] = handed(unit, "evidence-rust-")
            if any(a.get("tests") for a in unit.get("artifacts") or [] if a["name"] == found.rust[unit["matrix"]["rid"]]):
                found.rust_tests[unit["matrix"]["rid"]] = found.rust[unit["matrix"]["rid"]]
    return found


def previous_release(branch, tag, commit, findings):
    """(tag, commit) of the previous release in the branch's channel: the tag of the same channel, other than this
    release's own, whose commit the commit holds with the fewest commits between them. None, with the problem, when
    there is none or two different commits are equally near."""
    channel = CHANNELS[branch]
    found = []
    for name in validate.git("tag", "--merged", commit, what=f"list the tags {commit} holds").split():
        if name == tag or not TAG_FORMS[branch].fullmatch(name):
            continue
        sha = validate.git("rev-parse", f"{name}^{{commit}}", what=f"read the commit of tag {name}").strip()
        between = int(validate.git("rev-list", "--count", f"{sha}..{commit}", what=f"count the commits from {name}"))
        found.append((between, name, sha))
    if not found:
        findings.problems.append(f"No earlier {channel} release is an ancestor of {commit[:12]}: no tag of the {branch} "
                                 "branch's form is in its history, so there is no previous release in this channel to "
                                 "compare the delivered work with.")
        return None
    found.sort()
    nearest = {sha: name for between, name, sha in found if between == found[0][0]}
    if len(nearest) > 1:
        findings.problems.append(f"The previous {channel} release is ambiguous: {' and '.join(sorted(nearest.values()))} "
                                 f"are equally near {commit[:12]} on different commits.")
        return None
    return found[0][1], found[0][2]


def read_work(github, brought, enforcement, findings):
    """The Work: entries, as (pull request number, entry), of the pull requests the range brings, carried and moved
    ones included (validate.check_carried). A problem with a pull request merged after enforcement started fails the
    record; with no eng/work/enforcement.json at the previous release it is a note."""
    problems, entries = validate.check_carried(github, brought.pulls, enforcement)
    problems += validate.unlinked_problems(brought.unlinked)
    if enforcement is None:
        written = [pr for pr in brought.pulls if pullrequest.has_work_block(pr["body"])]
        findings.notes += problems + validate.check_carried(github, written, EVERY_MERGE)[0]
    else:
        findings.problems += problems
    return entries


def holds(commit, ancestor):
    """Whether `commit` holds `ancestor`: eng/check-recording.py's containment check, which the recording check uses."""
    try:
        return validate.check_recording.contains(workitem.ROOT, ancestor, commit)
    except validate.check_recording.CheckError as error:
        raise validate.Unreadable(str(error)) from error


def trusted_in(github, commit):
    """The completion records that count for a release of `commit`: CI's own, for a commit the release holds. Work
    completed on working after the commit was promoted is not in this release, whatever its record says."""
    return lambda run, record_commit, attempt: github.ci_push_run(run, record_commit, attempt) and holds(commit, record_commit)


def complete(github, issue, completes, people, issues, trusted):
    """Whether the issue's work is complete in this release: a Feature with a Development record the release holds, or
    finished once this range's completing entries are counted; a Bug with a completion record the release holds, or
    completed by a pull request in the range."""
    if issue.type == "Feature":
        return (any(found.kind == "development" for found in workitem.records(issue, trusted))
                or validate.feature_finished(github, issue, completes, completes, people, issues, trusted))
    return workitem.work_done(issue, completes, trusted)


def shipped_before(github, issue, previous):
    """Whether the channel's previous release already delivered the issue: it holds the commit of the issue's completion
    record, so the work was complete before it (each completed Feature or fix is included once per channel)."""
    return bool(workitem.records(issue, trusted_in(github, previous)))


def delivered_entry(issue, people, prs, findings):
    """The delivered issue as the release copies it: its title, summary and requirements from the newest approved text.
    An edit not yet approved leaves the last approved copy in place (the website's rule too: "Keep the last valid copy
    during an edit... Copy the approved version into each release"). None, with the problem, when nothing was ever
    approved."""
    n = f"#{issue.number}"
    try:
        block = workitem.read_block(issue)
    except workitem.WorkError as error:
        findings.problems.append(str(error))
        return None
    approval = workitem.check_approval(issue, block, people)
    if approval.approved is None:
        findings.problems.append(f"{n}: this release delivers the {issue.type}, and its public text has no approval. The "
                                 "release copies only approved text.")
        return None
    if not approval.current:
        findings.notes.append(f"{n}: the public text changed after its approval; the release copies the approved text "
                              f"(sha256:{approval.approved_hash[:12]}…), not the edit (sha256:{approval.current_hash[:12]}…).")
    text = json.loads(approval.approved)
    return {"issue": issue.number, "type": issue.type, "title": text.get("title"), "summary": text.get("summary"),
            "requirements": [{"id": entry.get("id"), "text": entry.get("text")}
                             for entry in text.get("requirements") or [] if isinstance(entry, dict)],
            "approval": f"sha256:{approval.approved_hash}", "prs": prs}


def work_items(github, entries, people, findings, previous, commit):
    """(delivered, history): each Feature or Bug whose work is complete, once, with the pull requests that name it or
    one of its Tasks; and every Task, and every other issue the range contributes to, under history. Cancelled work is
    never delivered."""
    issues = {}

    def read(number):
        if number not in issues:
            issues[number] = github.issue(number)
        return issues[number]

    completes = {entry.issue for _, entry in entries if entry.role == "completes"}
    named = sorted({entry.issue for _, entry in entries})
    candidates = set()
    for number in named:
        issue = read(number)
        if issue.type in ("Feature", "Bug"):
            candidates.add(number)
        elif issue.type == "Task" and issue.parent is not None and issue.parent.type == "Feature":
            candidates.add(issue.parent.number)
    delivered = []
    for number in sorted(candidates):
        issue = read(number)
        if (workitem.cancelled(issue, people)
                or not complete(github, issue, completes, people, issues, trusted_in(github, commit))
                or shipped_before(github, issue, previous)):
            continue
        tasks = {child.number for child in issue.children}
        tasks |= {n for n, item in issues.items() if item.parent is not None and item.parent.number == number}
        prs = sorted({pr for pr, entry in entries if entry.issue == number or entry.issue in tasks})
        entry = delivered_entry(issue, people, prs, findings)
        if entry is not None:
            delivered.append(entry)
    shipped = {entry["issue"] for entry in delivered}
    history = []
    for number in named:
        issue = issues[number]
        if issue.type == "Task":
            history.append({"issue": number, "type": "Task", "parent": issue.parent.number if issue.parent else None})
        elif number not in shipped:
            history.append({"issue": number, "type": issue.type})
    return delivered, history


def asset(dist, name, findings, what):
    """{asset, sha256} for a file in the dist folder; None, with the problem, when it is missing."""
    path = Path(dist) / name
    if not path.is_file():
        findings.problems.append(f"{name} ({what}) is not in {dist}. Never publish an incomplete release.")
        return None
    return {"asset": name, "sha256": file_sha256(path)}


# The files the release publishes beside a file it lists, each {asset, sha256} inside that file's entry (field names
# approved for this integration candidate): its <name>.sha256 checksum, the cosign bundle <name>.cosign.bundle of a
# setup .exe, a Windows target's setup .exe itself (denice-setup-v<version>-<rid>.exe, the windows job's installers)
# inside the target's entry, and a test certificate's tester trust script. Revision 118: "Verify every listed
# supporting file by its hash. Exclude the record itself and its signature from its own hash list"; listed_files walks
# every nested object, so verify and the release step's upload list (the files the record lists) cover each of them.
CHECKSUM_FIELD, BUNDLE_FIELD, SETUP_FIELD, TRUST_FIELD = "checksum", "bundle", "setup", "trust"
# The macOS and Linux install script, section install {asset, sha256} (eng/install/install.sh, staged in dist).
INSTALL = "install.sh"
# Each system's public test certificate and tester trust script, which the release job stages in dist only while that
# system is still on its test certificate (docs/signing-switchover.md), section test_certificates.
TEST_CERTIFICATES = {"macos": ("denice-macos-public.cer", "trust-cert.sh"),
                     "windows": ("denice-windows-public.cer", "trust-cert.ps1")}


def checked_asset(dist, name, findings, what, bundle=False):
    """{asset, sha256} of a file the release publishes with its .sha256 beside it (CHECKSUM_FIELD) and, when `bundle`,
    its cosign bundle (BUNDLE_FIELD), each listed by hash; None, with the problem, when the file is missing."""
    entry = asset(dist, name, findings, what)
    if entry is None:
        return None
    entry[CHECKSUM_FIELD] = asset(dist, f"{name}.sha256", findings, f"the checksum of {what}")
    if bundle:
        entry[BUNDLE_FIELD] = asset(dist, f"{name}.cosign.bundle", findings, f"the cosign bundle of {what}")
    return entry


def target_entry(dist, version, rid, findings):
    """A target's entry: its install zip and the zip's .sha256 and, for a Windows target, its setup .exe with the .exe's
    .sha256 and cosign bundle (SETUP_FIELD), each by hash."""
    entry = checked_asset(dist, f"denice-v{version}-{rid}.zip", findings, f"the {rid} install zip")
    if entry is not None and rid.startswith("win-"):
        entry[SETUP_FIELD] = checked_asset(dist, f"denice-setup-v{version}-{rid}.exe", findings, f"the {rid} setup",
                                           bundle=True)
    return entry


def certificate_entries(dist, findings):
    """{os: {asset, sha256, trust: {asset, sha256}}}: the public test certificate and tester trust script (TRUST_FIELD)
    of each system whose files are in the dist folder (TEST_CERTIFICATES), by hash. A system with one and not the other
    fails the release."""
    found = {}
    for os_name, (certificate, script) in sorted(TEST_CERTIFICATES.items()):
        if not any((Path(dist) / name).is_file() for name in (certificate, script)):
            continue
        entry = asset(dist, certificate, findings, f"the {os_name} test certificate, beside its trust script {script}")
        trust = asset(dist, script, findings, f"the {os_name} tester trust script, beside its certificate {certificate}")
        if entry is not None:
            found[os_name] = {**entry, TRUST_FIELD: trust}
    return found


# The events whose runs of .github/workflows/ci.yml make the evidence a release reads: ci.yml's `on:` (a test holds the
# two together), and this repository as GitHub names it.
CI_EVENTS = ("push", "pull_request", "merge_group", "workflow_dispatch")
REPOSITORY = "/".join(validate.REPOSITORY)


class Provenance:
    """Who produced each artifact the release reads, checked before it is published ("Refuse unverifiable provenance";
    "require exact source build ... for reused evidence"): this run, or the run, attempt and commit the artifact's root
    origin.json names when it was restored from an earlier run (.github/actions/ci-proof-restore; read by
    eng/ledger-history.py read_origin). Each must name its run, attempt and full commit (verified_origin), and a
    restored artifact's attempt must exist on GitHub and have run on that commit: one read of
    actions/runs/<run>/attempts/<attempt> per distinct run and attempt. A push (or any other event) ran on its head_sha.
    A pull_request attempt runs on the merge GitHub made of its head into the base, which its origin names; GitHub's
    head_sha is the pull request's head. That origin is accepted only as the merge that attempt tested (tested_merge):
    the one commit GitHub resolved this repository's reusable workflows at for refs/pull/<n>/merge in that attempt, a
    merge of exactly two parents whose second is the attempt's head_sha. A refusal is a problem naming the file. The
    attempt's head (`heads`) is what a recording made by it names as its build (standalone_problems)."""

    def __init__(self, github, this_run, findings):
        self.github, self.this_run, self.findings, self.answers, self.uploaded = github, this_run, findings, {}, {}
        self.commits, self.heads = {}, {}

    def newest(self, folder, artifact):
        """The folder under `folder` this attempt reads of an artifact each attempt uploads as <artifact>-<n> (the CI
        units' `attempt: true`): the one the test ledger reads too (eng/test-ledger.py attempts_read, eng/ci-record.py
        entries_read: the newest n up to this attempt), so a job a later attempt did not rerun keeps its earlier upload,
        and a restored copy is the one the attempt that restored it uploaded. Without an origin.json it is attempt n's
        of this run (of). <artifact>-<this attempt>, which is not there, when there is none."""
        attempt = self.this_run["attempt"]
        try:
            read = test_ledger.attempts_read(folder, attempt) if Path(folder).is_dir() else {}
        except test_ledger.Refused as error:
            raise validate.Unreadable(str(error)) from error
        name = next((entry for entry, n in read.items() if n is not None and entry == f"{artifact}-{n}"), None)
        if name is None:
            return f"{artifact}-{attempt}"
        self.uploaded[Path(folder, name)] = read[name]
        return name

    def of(self, folder, what):
        """(the origin of the artifact in `folder`, whether it was restored); `what` names the file read from it."""
        try:
            found = test_ledger.history.read_origin(folder)
            own = {**self.this_run, "attempt": self.uploaded.get(Path(folder), self.this_run["attempt"])}
            verified = test_ledger.history.verified_origin(own if found is None else found)
        except test_ledger.history.Refused as error:
            raise validate.Unreadable(f"{folder}: {error}") from error
        if found is not None:
            self.check(verified, what)
        else:
            self.heads[(verified["run"], verified["attempt"], verified["sha"])] = verified["sha"]
        return verified, found is not None

    def check(self, found, what):
        key = (found["run"], found["attempt"])
        if key not in self.answers:
            try:
                self.answers[key] = self.github.rest(f"actions/runs/{key[0]}/attempts/{key[1]}",
                                                     f"run {key[0]} attempt {key[1]}")
            except validate.Unreadable as error:
                self.answers[key] = error
        answer = self.answers[key]
        named = f"{what} was restored from run {key[0]} attempt {key[1]} ({found['sha']})"
        if isinstance(answer, validate.Unreadable):
            self.findings.problems.append(f"{named}, which GitHub does not show: {answer}. Never publish evidence whose "
                                          "producer cannot be verified.")
        elif not isinstance(answer, dict) or (answer.get("id"), answer.get("run_attempt")) != key:
            self.findings.problems.append(f"{named}, but GitHub's answer is for another run or attempt.")
        elif (why := self.producer_refusal(answer)) is not None:
            self.findings.problems.append(f"{named}, but {why}. Never publish evidence whose producer cannot be "
                                          "verified.")
        elif answer.get("event") == "pull_request":
            if (why := self.tested_merge(answer, found["sha"])) is not None:
                self.findings.problems.append(f"{named}, but that pull_request attempt of {answer.get('head_sha')} "
                                              f"{why}. Never publish evidence whose producer cannot be verified.")
            else:
                self.heads[(*key, found["sha"])] = answer["head_sha"]
        elif answer.get("head_sha") != found["sha"]:
            self.findings.problems.append(f"{named}, but that attempt ran on {answer.get('head_sha')}.")
        else:
            self.heads[(*key, found["sha"])] = found["sha"]

    @staticmethod
    def producer_refusal(answer):
        """None when GitHub's attempt `answer` is a run of this repository's CI workflow for one of the events CI runs on
        (ledger-history provenance, any branch), with its head a full commit id; or why not."""
        if (why := test_ledger.history.provenance(answer, REPOSITORY, None, event=CI_EVENTS)) is not None:
            return f"GitHub's answer for that attempt is refused: {why}"
        if not isinstance(answer.get("head_sha"), str) or not test_ledger.history.COMMIT.fullmatch(answer["head_sha"]):
            return f"GitHub names its head {answer.get('head_sha')!r}, not a commit"
        return None

    def tested_merge(self, answer, sha):
        """None when `sha` is the merge the pull_request attempt `answer` (GitHub's actions/runs/<run>/attempts/<n>)
        tested, or why not. The origin of a pull_request attempt's results names the checkout, so it must be that merge
        even when it names the pull request's head. GitHub's referenced_workflows says which: every entry from
        refs/pull/<n>/merge must be a workflow of this repository resolved at one commit, the same pull request <n>
        throughout, its path's @<commit> that commit, and that commit `sha` (an entry from another ref, such as
        ci-prepare.yml@working, says nothing of the checkout). GitHub's git/commits/<sha> must be that commit, with
        exactly two parents, each a commit, the second the attempt's head_sha. A different merge of the same head is
        another commit, which the attempt does not name. A pull request from another repository (head_repository) is
        refused."""
        forked = answer.get("head_repository")
        forked = forked.get("full_name") if isinstance(forked, dict) else None
        if forked != REPOSITORY:
            return f"comes from the repository {forked!r}, not {REPOSITORY}"
        workflows = answer.get("referenced_workflows")
        if workflows is not None and not isinstance(workflows, list):
            return f"names its reusable workflows as {workflows!r}, not a list"
        merges = []
        for entry in workflows or []:
            if not isinstance(entry, dict) or not isinstance(entry.get("ref"), str):
                return f"names a reusable workflow without its ref: {entry!r}"
            ref = entry["ref"]
            match = re.fullmatch(r"refs/pull/([0-9]+)/merge", ref)
            if match is None:
                continue
            path, named = entry.get("path"), entry.get("sha")
            if not (isinstance(path, str) and isinstance(named, str) and test_ledger.history.COMMIT.fullmatch(named)
                    and path.startswith(f"{REPOSITORY}/.github/workflows/") and path.endswith(f"@{named}")):
                return f"names a workflow from {ref} that is not this repository's at one commit: {entry}"
            merges.append((match[1], named))
        if not merges:
            return "names no merge it tested (no workflow of this repository from refs/pull/<n>/merge)"
        if len(set(merges)) != 1:
            return f"names more than one merge or pull request as tested: {sorted(set(merges))}"
        merge = merges[0][1]
        if merge != sha:
            return f"tested {merge}, not {sha}"
        if sha not in self.commits:
            try:
                self.commits[sha] = self.github.rest(f"git/commits/{sha}", f"commit {sha}")
            except validate.Unreadable as error:
                self.commits[sha] = error
        commit = self.commits[sha]
        if isinstance(commit, validate.Unreadable):
            return f"tested {sha}, which cannot be read: {commit}"
        if not isinstance(commit, dict) or commit.get("sha") != sha:
            return f"tested {sha}, but GitHub's answer for it is for another commit"
        parents = commit.get("parents")
        listed = [parent.get("sha") if isinstance(parent, dict) else None for parent in parents] \
            if isinstance(parents, list) else None
        if (listed is None or len(listed) != 2
                or not all(isinstance(parent, str) and test_ledger.history.COMMIT.fullmatch(parent) for parent in listed)
                or listed[1] != answer["head_sha"]):
            return f"tested {sha}, whose parents {parents!r} are not a base and the pull request's head"
        return None

    def head(self, source):
        """The commit the build that made `source`'s artifacts was of: this run's commit for this run's own artifacts
        (of, with no origin.json), the verified head_sha of the attempt a restored artifact's origin names, keyed by that
        whole origin (check), or None when that origin was not verified."""
        return self.heads.get((source["run"], source["attempt"], source["sha"]))

    def same_run(self, document, source, path):
        """Whether a results file or ledger names, in its own run block ({id, attempt}), the run and attempt its origin
        names (this run's when it has no origin.json); the problem naming the file when not."""
        own = field_of(document, "run", path)
        named = (own.get("id"), own.get("attempt")) if isinstance(own, dict) else None
        if named == (source["run"], source["attempt"]):
            return True
        self.findings.problems.append(f"{path} names run {named[0] if named else None} attempt "
                                      f"{named[1] if named else None} as its own, but it comes from run {source['run']} "
                                      f"attempt {source['attempt']}.")
        return False


def not_run(document, path):
    """Each test the results file records as not-run (selected by its run's filter, nothing reported: eng/test-results.py),
    by method and run, as release problems: a required, selected test with no result cannot satisfy the release. A
    method no run selected has no entry and is not one of them."""
    run = document.get("run") if isinstance(document.get("run"), dict) else {}
    problems = []
    for test in document.get("tests") or []:
        if test.get("outcome") != "not-run":
            continue
        passes = sorted(name for name, entry in (test.get("runs") or {}).items() if entry.get("outcome") == "not-run")
        problems.append(f"{path} records {test.get('project')} {test.get('method')} as not-run in run {run.get('id')} "
                        f"attempt {run.get('attempt')} ({', '.join(passes) or 'no pass named'}): it was selected and "
                        "reported nothing. Never publish without the required results.")
    return problems


# A GPU unit's hardware run's results (eng/test-results.py), uploaded by each attempt that runs it as
# hardware-tests-<rid>-<attempt> (desktop-capability.yml): the artifact the CI units mark `attempt: true`.
HARDWARE = "hardware-tests-"
# The plan job's artifact, one per attempt that plans (.github/actions/ci-proof-plan/action.yml).
PLAN = re.compile(r"ci-plan-(\d+)")


def hardware_units(catalog=CATALOG):
    """{GPU unit: (rid, artifact)}: each unit whose hardware run's results go with a release, with its target and the
    name its hardware-tests-<rid> artifact has before the attempt."""
    return {unit["id"]: (artifact["name"][len(HARDWARE):], artifact["name"]) for unit in catalog_units(catalog)
            for artifact in unit.get("artifacts") or [] if artifact.get("attempt") and artifact["name"].startswith(HARDWARE)}


def read_plan(folder, run, attempt):
    """The plan this attempt's jobs ran by: plan.json of the newest attempt, at most this one, that planned (a rerun of
    failed jobs keeps an earlier attempt's plan), from the ci-plan-<n> artifacts, one folder each under `folder`.
    Unreadable when there is none, or when it is another run's or attempt's plan."""
    found = sorted((int(match[1]), path) for path in Path(folder).glob("ci-plan-*/plan.json")
                   if (match := PLAN.fullmatch(path.parent.name)) and int(match[1]) <= attempt) if Path(folder).is_dir() else []
    if not found:
        raise validate.Unreadable(f"{folder} holds no ci-plan-<attempt>/plan.json of attempt {attempt} or earlier, so "
                                  "the release cannot tell which GPU runs it used.")
    planned, path = found[-1]
    plan = read_json(path)
    named = (plan.get("run_id"), plan.get("run_attempt")) if isinstance(plan, dict) else (None, None)
    if tuple(str(value) for value in named) != (str(run), str(planned)):
        raise validate.Unreadable(f"{path} is the plan of run {named[0]} attempt {named[1]}, not of run {run} attempt "
                                  f"{planned}.")
    return plan


def hardware_entries(folder, plan, provenance, dist, findings):
    """{rid: [{file, sha256, origin, runs, counts}, ...]}: the hardware run results of each GPU unit the release used
    (its plan ran the unit here or reused its proof), one entry per run and attempt that produced them, never merged,
    in run and attempt order, each copied into the dist folder as hardware-tests-<rid>-<run>-<attempt>.json for the
    release to publish; `runs` names the runs within the file (its tests' runs). A unit that ran here brings each
    attempt of this run that uploaded hardware-tests-<rid>-<attempt> (this_run_hardware); a reused one, the artifact
    its plan restored from its proof's run and attempt, by id and digest (restored_artifacts). Each file's own run
    block must name the run and attempt that produced it. A used unit with no hardware results fails the release, and
    so does a failed, unavailable or not-run test in its newest run, the one the gate passed; an earlier attempt's run
    is carried as it ran."""
    entries, units = {}, plan.get("units") or {}
    for uid, (rid, artifact) in sorted(hardware_units().items()):
        unit = units.get(uid) or {}
        how = used(unit)
        if how is None:
            continue
        if unit.get("scheduled"):
            sources = this_run_hardware(folder, artifact, provenance, int(plan["run_attempt"]), findings)
        else:
            sources = restored_artifacts(folder, artifact, uid, plan, provenance, findings)
        runs = []
        for root, source in sources:
            path = root / f"{artifact}.json"
            if not path.is_file():
                findings.problems.append(f"{root.name} holds no {path.name}, so the release would have no hardware results "
                                         f"of run {source['run']} attempt {source['attempt']} for {rid}.")
                continue
            document = read_json(path)
            if field_of(document, "target", path) != rid:
                findings.problems.append(f"{path} records target {document['target']}, not {rid}.")
            elif provenance.same_run(document, source, path):
                runs.append((source, path, document))
        if not runs:
            findings.problems.append(f"{uid} {how}, but the release has no hardware results of it for {rid}. Never publish "
                                     "without the required results.")
            continue
        _source, newest, document = runs[-1]
        counts = outcome_counts(document, newest)
        if counts.get("failed") or counts.get("unavailable"):
            findings.problems.append(f"{newest} records {counts.get('failed', 0)} failed and {counts.get('unavailable', 0)} "
                                     f"unavailable hardware tests on {rid}; a release carries only passing results.")
            continue
        problems = not_run(document, newest)
        if problems:
            findings.problems += problems
            continue
        entries[rid] = [hardware_entry(source, path, document, artifact, dist) for source, path, document in runs]
    return entries


def used(unit):
    """How the plan used a unit ({scheduled, hit}, plan.json units), as the release's problems say it: "ran here", "was
    reused from run <proof's run> attempt <its attempt>", or None when it neither ran nor reused it."""
    if unit.get("scheduled"):
        return "ran here"
    if unit.get("hit"):
        return f"was reused from run {unit['hit'].get('run_id')} attempt {unit['hit'].get('attempt')}"
    return None


def this_run_hardware(folder, artifact, provenance, planned, findings):
    """[(artifact folder, origin)] of each attempt of this run, up to this one, that uploaded <artifact>-<attempt> by
    running the unit: this run's own, so its folder carries no origin.json. A folder with origin.json is a copy a
    restore uploaded. One from an attempt before `planned` (the attempt whose plan this attempt's jobs ran by,
    read_plan) was restored under an earlier plan that reused the unit, before a full rerun planned again and ran it:
    it is no run of this unit here, so it is left out and noted. One from `planned` or later contradicts the plan, which
    ran the unit, so it is a problem."""
    found = []
    for attempt in range(1, provenance.this_run["attempt"] + 1):
        root = Path(folder) / f"{artifact}-{attempt}"
        if not root.is_dir():
            continue
        if (root / "origin.json").exists():
            if attempt < planned:
                findings.notes.append(f"{root.name}: left out, a copy attempt {attempt} restored under its own plan; "
                                      f"attempt {planned}'s plan ran the unit, whose own results the release carries.")
            else:
                findings.problems.append(f"{root.name} carries an origin.json, but its unit ran in this run.")
            continue
        found.append((root, {**provenance.this_run, "attempt": attempt}))
    return found


def restored_artifacts(folder, artifact, uid, plan, provenance, findings, per_attempt=True):
    """[(artifact folder, origin)] of the unit's artifact (its hardware results, or its diagnostics recording) the plan
    restored from its proof's run and attempt (.github/actions/ci-proof-plan/plan.py Pins: the artifact's id and digest,
    checked by the restore job): each folder's origin.json must name exactly the run, attempt and commit the plan
    restored it from (Provenance). For an `attempt: true` artifact (`per_attempt`, the hardware results) the plan names
    the proof's <artifact>-<proof's attempt>; the restore uploads its copy into this run as <artifact>-<n>, n the
    attempt that restored it, so the copy read is the newest up to this attempt (Provenance.newest). Any other (a GPU
    unit's diagnostics-<os>) the plan names, and the restore uploads, as <artifact>."""
    found = []
    for entry in plan.get("restore") or []:
        name = str(entry.get("name"))
        if entry.get("unit") != uid or not (name.startswith(f"{artifact}-") if per_attempt else name == artifact):
            continue
        root = Path(folder) / (provenance.newest(folder, artifact) if per_attempt else artifact)
        if not root.is_dir():
            findings.problems.append(f"{entry['name']}, which the plan restored for {uid}, is not among the evidence: no "
                                     + (f"{artifact}-<attempt> up to attempt {provenance.this_run['attempt']}."
                                        if per_attempt else f"{artifact} in {folder}."))
            continue
        try:
            expected = test_ledger.history.verified_origin(entry.get("from"))
        except test_ledger.history.Refused as error:
            raise validate.Unreadable(f"the plan's restore of {entry['name']}: {error}") from error
        source, restored = provenance.of(root, root / f"{artifact}.json")
        if not restored or source != expected:
            findings.problems.append(f"{root.name} names {source if restored else 'no origin'}, not the run, attempt and "
                                     f"commit the plan restored {entry['name']} from ({expected}).")
            continue
        found.append((root, source))
    return found


def outcome_counts(document, path):
    """{outcome: number of tests} of a results file."""
    counts = {}
    for test in field_of(document, "tests", path):
        counts[test["outcome"]] = counts.get(test["outcome"], 0) + 1
    return dict(sorted(counts.items()))


def hardware_entry(source, path, document, artifact, dist):
    """One hardware run's entry, its file copied into the dist folder under a name its run and attempt keep apart."""
    copy = Path(dist) / f"{artifact}-{source['run']}-{source['attempt']}.json"
    shutil.copyfile(path, copy)
    return {"file": copy.name, "sha256": file_sha256(copy), "origin": source,
            "runs": sorted({name for test in document["tests"] for name in test.get("runs") or {}}),
            "counts": outcome_counts(document, path)}


def coverage_entries(folder, artifacts, pattern, provenance, dist, findings):
    """{rid: {covered, testable, file, sha256, origin}} from each target's coverage record at its artifact's root, each
    copied into the dist folder for the release to publish. Every target is required."""
    entries = {}
    for rid, artifact in sorted(artifacts.items()):
        source = Path(folder) / artifact / pattern.format(rid=rid)
        if not source.is_file():
            findings.problems.append(f"{artifact} has no {source.name}, so the release would have no coverage for {rid}. "
                                     "Never publish an incomplete release.")
            continue
        document = read_json(source)
        if field_of(document, "target", source) != rid:
            findings.problems.append(f"{source} records target {document['target']}, not {rid}.")
            continue
        copy = Path(dist) / source.name
        shutil.copyfile(source, copy)
        entries[rid] = {"covered": field_of(document, "covered", source), "testable": field_of(document, "testable", source),
                        "file": source.name, "sha256": file_sha256(copy), "origin": provenance.of(source.parent, source)[0]}
    return entries


THIS_BUILD = "diagnostics/this-build"
# A unit's diagnostics recording, the diagnostics-<os> artifact the CI units hand to the release, and its identity
# sidecar in the dist folder: the release job copies each expected system's diagnostics-<os>.mp4, .txt and .json there.
BUILD_LOG_ARTIFACT = re.compile(r"diagnostics-(?P<os>macos|windows|linux)")
BUILD_LOG_SIDECAR = re.compile(BUILD_LOG_ARTIFACT.pattern + r"\.json")
# A published approved UAT take and its sidecar (PROVISIONAL name): diagnostics-<os>-<first 12 hex of its SHA-256>.mp4 and
# .json, so it never shares a name with the build log's diagnostics-<os>.mp4 or with another take on the system.
UAT_ASSET = "diagnostics-{os}-{short}"
# The files a recording entry publishes beside its video, each {asset, sha256} inside the entry (PROVISIONAL field
# names, awaiting a decision): its identity sidecar, and for this build's diagnostic the run's result log
# diagnostics-<os>.txt (eng/run-diagnostics.sh). Revision 118: "Verify every listed supporting file by its hash"; verify
# finds them because listed_files walks every nested object, so the signed record covers them as it covers the video.
SIDECAR_FIELD, LOG_FIELD = "sidecar", "log"


def sidecar_refusal(raw, where):
    """(the sidecar in `raw`, why the release refuses it): `raw` is the exact bytes the release would publish, parsed
    strictly (eng/check-recording.py parse_sidecar: no field named twice, so the fields checked are the bytes'
    only ones) and checked to be exactly one eng/write-diagnostics-sidecar.sh writes (check_sidecar), the parse and
    check ci.yml runs before it copies a sidecar into the dist folder. The refusal is None when it is; the sidecar is
    None when the bytes are not one JSON object. The release publishes a sidecar's bytes unchanged, so it refuses one
    with anything else and never rewrites it."""
    sidecar = None
    try:
        sidecar = validate.check_recording.parse_sidecar(raw, where)
        validate.check_recording.check_sidecar(sidecar, where)
    except validate.check_recording.CheckError as error:
        return sidecar, f"{error}. The release publishes a recording's sidecar unchanged, so it publishes none that is not."
    return sidecar, None


def recording_units(catalog=CATALOG):
    """{unit: os}: each unit whose diagnostics-<os> recording goes with a release (the CI units' `for: release`): the
    systems whose recording the release job expects when the plan holds that unit."""
    return {unit["id"]: match["os"] for unit in catalog_units(catalog) for artifact in unit.get("artifacts") or []
            if artifact.get("for") == "release" and (match := BUILD_LOG_ARTIFACT.fullmatch(artifact["name"]))}


def build_log(dist, diagnostics, plan, provenance, commit, findings):
    """This build's own diagnostic recordings the release publishes for the build log (the recording a build outputs
    must go into the release output; the repository owner approved this rule as written on Dec 4, 2026), each from
    its identity sidecar diagnostics-<os>.json in the dist folder
    (eng/write-diagnostics-sidecar.sh): the system, the .mp4 and its hash, the Features it names, the build that made
    it, and its origin, as a hardware result's (recording_origin). Only a recording its sidecar proves is a standalone
    diagnostic of the build that made it is published (DeniceCloud: "A standalone release diagnostic for the build log
    (check diagnostics/this-build) is distinct from a pending Feature recording"; revision 118: "A pending video must
    never be copied into public release assets as a side effect of packaging"): standalone_problems. Any other is left
    out, with a note saying why; a sidecar that is not exactly one the writer writes fails the release
    (sidecar_refusal). A published one's sidecar and result log diagnostics-<os>.txt are listed by hash in
    its entry (SIDECAR_FIELD, LOG_FIELD); a missing log fails the release ("Never publish an incomplete release. This
    includes ... required Diagnostics results"). So does each system whose recording the plan requires, because it ran
    or reused the unit that makes it (recording_units), and that the release does not publish: a reused unit's recording
    is the copy its plan restored from the proof, never a new run."""
    expected, units = this_build_script(commit), plan.get("units") or {}
    required = {os_name: (uid, how) for uid, os_name in sorted(recording_units().items())
                if (how := used(units.get(uid) or {})) is not None}
    found, published = [], set()
    for sidecar in sorted(path for path in Path(dist).glob("diagnostics-*.json") if BUILD_LOG_SIDECAR.fullmatch(path.name)):
        os_name = BUILD_LOG_SIDECAR.fullmatch(sidecar.name)["os"]
        try:
            raw = sidecar.read_bytes()
        except OSError as error:
            raise validate.Unreadable(f"could not read {sidecar}: {error}") from error
        data, refused = sidecar_refusal(raw, sidecar.name)
        if refused:
            findings.problems.append(refused)
            continue
        video = Path(dist) / sidecar.with_suffix(".mp4").name
        uid = required.get(os_name, (None, None))[0]
        source, why = recording_origin(diagnostics, f"diagnostics-{os_name}", uid, units.get(uid) or {}, plan, data,
                                       sidecar, provenance, findings)
        why = why or standalone_problems(data, video, expected, commit, source, provenance.head(source))
        if why:
            findings.notes.append(f"{sidecar.name}: not published as this build's diagnostic, because {why}.")
            continue
        published.add(os_name)
        os_name = field_of(data, "os", sidecar)
        found.append({"os": os_name, "asset": video.name, "sha256": data["recording_sha256"],
                      "features": data["features"],
                      "source": {"run": field_of(data, "run_id", sidecar), "attempt": field_of(data, "run_attempt", sidecar),
                                 "head": data["head_sha"]},
                      "origin": source,
                      SIDECAR_FIELD: asset(dist, sidecar.name, findings, f"the sidecar of this build's {os_name} diagnostic"),
                      LOG_FIELD: asset(dist, sidecar.with_suffix(".txt").name, findings,
                                       f"the result of this build's {os_name} diagnostic")})
    for os_name, (uid, how) in sorted(required.items()):
        if os_name not in published:
            findings.problems.append(f"{uid} {how}, but the release publishes no diagnostics recording of it for {os_name}. "
                                     "Never publish without the required Diagnostics results.")
    return found


def recording_origin(diagnostics, artifact, uid, unit, plan, sidecar, path, provenance, findings):
    """(origin, None) of the diagnostics recording the release job copied into the dist folder from its artifact
    <diagnostics>/<artifact>, whose sidecar `path` holds `sidecar`, or (None, why it is refused). One whose unit the plan
    reused is the copy it restored from the proof's run and attempt, accepted as that unit's hardware results are:
    its origin.json must name exactly the run, attempt and commit the plan restored it from (restored_artifacts), and
    its sidecar must name that run and attempt as its own (Provenance.same_run). Any other is this run's own
    (Provenance.of), so it must carry no origin.json."""
    folder = Path(diagnostics) / artifact
    if not unit.get("scheduled") and unit.get("hit"):
        sources = restored_artifacts(diagnostics, artifact, uid, plan, provenance, findings, per_attempt=False)
        if not sources:
            return None, (f"{uid} {used(unit)}, and no copy of {artifact} the plan restored from that proof is among the "
                          "evidence with an origin.json naming its run, attempt and commit")
        source = sources[0][1]
        own = sidecar if isinstance(sidecar, dict) else {}
        if not provenance.same_run({"run": {"id": own.get("run_id"), "attempt": own.get("run_attempt")}}, source, path):
            return None, (f"it is not the recording of run {source['run']} attempt {source['attempt']}, which its "
                          "origin.json names")
        return source, None
    if (folder / "origin.json").exists():
        return None, f"{artifact} carries an origin.json, but " + (
            f"its unit {uid} ran in this run" if unit.get("scheduled") else "the plan reused no unit that makes it")
    return provenance.of(folder, folder / f"{artifact}.json")[0], None


def this_build_script(commit):
    """(path, blob id) of the one script diagnostics/this-build names at `commit` (eng/run-diagnostics.sh runs
    diagnostics/<that name>)."""
    name = "".join(validate.git("show", f"{commit}:{THIS_BUILD}", what=f"read {THIS_BUILD} at {commit}").split())
    path = f"diagnostics/{name}"
    return path, validate.git("rev-parse", f"{commit}:{path}", what=f"read the blob of {path} at {commit}").strip()


def standalone_problems(sidecar, video, expected, commit, source, built):
    """Why a recording is not a standalone diagnostic of the build that made it, or None when it is: its script names no
    Feature (features is []; a script that names one makes a pending Feature recording, never published by packaging),
    it is the script diagnostics/this-build names, as that script's blob at the release commit, its build is the commit
    its origin names (`source`, recording_origin: the release commit, or the proof's for a restored copy) was of
    (`built`, Provenance.head: the attempt's verified head, which for a pull_request attempt is the pull request's head,
    not the merge it tested), and the .mp4 beside the sidecar is the recording it names by SHA-256."""
    path, blob = expected
    if not isinstance(sidecar, dict):
        return "its sidecar is not a JSON object"
    if sidecar.get("features") != []:
        return (f"it is a pending recording of Feature {sidecar.get('features')}, which packaging never publishes"
                if isinstance(sidecar.get("features"), list) else "its sidecar names no features list")
    if sidecar.get("script") != path:
        return f"its script {sidecar.get('script')!r} is not {path}, the script {THIS_BUILD} names"
    if sidecar.get("script_blob") != blob:
        return f"its script's blob {sidecar.get('script_blob')!r} is not {path}'s at {commit} ({blob})"
    if sidecar.get("checkout_sha") != source["sha"]:
        return (f"its build checked out {sidecar.get('checkout_sha')!r}, not {source['sha']}, the commit its origin "
                f"names")
    if built is None or sidecar.get("head_sha") != built:
        made = ("this build's commit" if source["sha"] == commit
                else f"the commit of run {source['run']} attempt {source['attempt']}, which it was restored from,")
        return (f"it is a recording of {sidecar.get('head_sha')!r}, not of {made} "
                f"{built if built is not None else source['sha'] + ' (an attempt GitHub did not verify)'}")
    if not video.is_file():
        return f"{video.name} is missing"
    if sidecar.get("recording_sha256") != file_sha256(video):
        return f"{video.name} has sha256:{file_sha256(video)}, not the recording_sha256 its sidecar names"
    return None


def finishing_pull(feature, entries, brought):
    """The pull request that finished the Feature, whose recordings work-check judged UAT by (validate.check_uat runs
    on the merge into working that finishes it): the last one, in merge order, of the range's pull requests that are
    not moves and complete the Feature or one of its Tasks. None when the range brings none."""
    tasks = {child.number for child in feature.children}
    completing = {pr for pr, entry in entries if entry.role == "completes" and (entry.issue == feature.number or entry.issue in tasks)}
    found = [pull for pull in brought.pulls if pull["number"] in completing and not pull.get("move")]
    return found[-1] if found else None


def uat_recordings(github, delivered, entries, brought, dist, findings):
    """The approved UAT recording of each Feature the release delivers, on every system it supports, still on GitHub,
    exactly the approved file, and published from the artifact that holds it (revision 118: "Feature UAT requires the
    exact approved hash for every required OS and must never be replaced by a fresh take"; "Fail the release if required
    evidence is absent. Verify the published file against the recorded hash."; "The release job takes recordings only by
    their sidecar and lists each with its source build in the release record"). Each system's take is the one
    work-check judged UAT by: the current recording of the pull request that finished the Feature
    (validate.current_recordings), passed and approved on the Feature issue (workitem.uat_problems; any problem there
    fails the release). Its artifact is found by the run and attempt its sidecar names and its video checked by SHA-256
    (verify_take); the video and its sidecar go into the dist folder as UAT_ASSET. A Feature whose demonstration is an
    approved exception has no recording, but its agreed evidence is checked again ("The approved exception (approval
    comment) is separate from the report; a missing report fails step 8"): the file the finishing pull request's
    Evidence: line names must still be on GitHub in CI's run of that change with the named sha256 (validate.check_uat:
    evidence_file and workitem.uat_problems), or the release fails. Never another take in place of a missing one. Each
    entry is the record's
    recording entry {os, asset, sha256, features, source {run, attempt, head}}, features the delivered Features the take
    is approved for (one entry for a take approved for several)."""
    found = {}
    for item in delivered:
        if item["type"] != "Feature":
            continue
        n = item["issue"]
        feature = github.issue(n)
        block = workitem.read_block(feature)
        pull = finishing_pull(feature, entries, brought)
        if pull is None:
            findings.problems.append(f"#{n}: the release finds no pull request in its range that finished Feature #{n}, so "
                                     "it cannot find the recordings approved for it. Never release a Feature without its "
                                     "approved UAT recordings.")
            continue
        if (block.get("demonstration") or {}).get("kind") == "exception":
            problems = validate.check_uat(github, feature, block, pull["head_sha"], pull["number"],
                                          pullrequest.read_work_block(pull["body"]).evidence)
            findings.problems += [f"The release cannot verify Feature #{n}'s approved exception: {problem}"
                                  for problem in problems]
            if not problems:
                findings.notes.append(f"#{n}: its UAT is an approved exception, whose agreed evidence still matches; the "
                                      "release publishes no recording for it.")
            continue
        current = validate.current_recordings(github, feature, pull["head_sha"], pull["number"],
                                              (block.get("demonstration") or {}).get("script"))
        decisions, _ = workitem.demonstration_decisions(feature, github.may_decide)
        problems = workitem.uat_problems(feature, block, current, decisions, f"pull request #{pull['number']}'s runs")
        if problems:
            findings.problems += [f"The release cannot verify Feature #{n}'s approved UAT recordings: {problem}"
                                  for problem in problems]
            continue
        for system in block.get("systems") or []:
            take = current[workitem.RECORDING_OS[system]]
            digest = take["recording_sha256"]
            if digest not in found:
                verified = verify_take(github, take, n, system, findings)
                if verified is None:
                    continue
                found[digest] = publish_take(take, *verified, dist, findings)
            if found[digest] is not None:
                found[digest]["features"] = sorted({*found[digest]["features"], n})
    return sorted((entry for entry in found.values() if entry is not None), key=lambda entry: (entry["os"], entry["asset"]))


def publish_take(take, video, sidecar_bytes, sidecar, dist, findings):
    """Writes a verified take's video and its sidecar into the dist folder as UAT_ASSET; its recording entry, with the
    written sidecar listed by hash (SIDECAR_FIELD), or None with the problem when another take already has that name
    (two hashes sharing their first 12 hex digits) or the sidecar bytes it would write are not exactly a sidecar the
    writer writes (sidecar_refusal): nothing is written then."""
    os_name, digest = take["artifact_os"], take["recording_sha256"]
    stem = UAT_ASSET.format(os=os_name, short=digest[:12])
    written, refused = sidecar_refusal(sidecar_bytes, f"the sidecar of recording sha256:{digest}")
    if refused:
        findings.problems.append(refused)
        return None
    if (Path(dist) / f"{stem}.mp4").exists():
        findings.problems.append(f"{stem}.mp4 is already the name of another recording in {dist}; the release cannot "
                                 f"publish sha256:{digest} under it.")
        return None
    (Path(dist) / f"{stem}.mp4").write_bytes(video)
    (Path(dist) / f"{stem}.json").write_bytes(sidecar_bytes)
    return {"os": os_name, "asset": f"{stem}.mp4", "sha256": digest, "features": [],
            "source": {"run": take["run_id"], "attempt": take.get("run_attempt"), "head": written["head_sha"]},
            SIDECAR_FIELD: asset(dist, f"{stem}.json", findings, f"the sidecar of recording sha256:{digest}")}


def verify_take(github, take, feature, system, findings):
    """One approved take, if it is still on GitHub and is the approved file: the live diagnostics-<os> artifact of the
    run its sidecar names holds the sidecar of that attempt with the approved SHA-256, and beside it the video, whose own
    SHA-256 is the approved one. (video, sidecar bytes, sidecar), or None with the problem naming the Feature, the
    system and the hash when the take has expired, is missing or does not match, or its sidecar is not exactly one the
    writer writes (sidecar_refusal). A sidecar of the system whose bytes do not parse strictly cannot be told apart from
    the take's, so when no other is the take the problem is its refusal."""
    os_name, digest, run, attempt = take["artifact_os"], take["recording_sha256"], take["run_id"], take.get("run_attempt")
    name = f"diagnostics-{os_name}"
    what = f"Feature #{feature}'s approved {system} recording sha256:{digest} (run {run} attempt {attempt})"
    listed = github.rest(f"actions/runs/{run}/artifacts?name={name}&per_page=100", f"the {name} artifacts of run {run}")
    unparsed = []
    for artifact in listed.get("artifacts", []):
        if artifact.get("name") != name or artifact.get("expired"):
            continue
        members = github.artifact_members(artifact["id"], lambda member: member.endswith((".json", ".mp4")))
        for member, content in sorted(members.items()):
            match = validate.SIDECAR.fullmatch(member)
            if match is None or match["os"] != os_name:
                continue
            sidecar, refused = sidecar_refusal(content, f"{member} in artifact {artifact['id']}")
            if sidecar is None:
                unparsed.append(refused)
                continue
            if (sidecar.get("recording_sha256"), sidecar.get("run_attempt")) != (digest, attempt):
                continue
            if refused:
                findings.problems.append(f"{what}: {refused}")
                return None
            video = members.get(member[:-len(".json")] + ".mp4")
            if video is None:
                findings.problems.append(f"{what}: artifact {artifact['id']} holds its sidecar but not its video. Rerun the "
                                         "script and get the replacement approved.")
                return None
            actual = hashlib.sha256(video).hexdigest()
            if actual != digest:
                findings.problems.append(f"{what}: the video in artifact {artifact['id']} has sha256:{actual}, not the "
                                         "approved hash. Never release with a recording that is not the approved one.")
                return None
            return video, content, sidecar
    if unparsed:
        findings.problems += [f"{what}: {refused}" for refused in unparsed]
        return None
    findings.problems.append(f"{what} is no longer on GitHub: run {run} has no live {name} artifact holding it (expired or "
                             "missing). Rerun the script and get the replacement approved; the release takes no other "
                             "recording in its place.")
    return None


def files_named(root, name):
    """Every file called `name` anywhere under the folder, sorted; none when the folder is missing."""
    return sorted(path for path in Path(root).glob(f"**/{name}") if path.name == name) if Path(root).is_dir() else []


def test_entries(folder, artifacts, pattern, provenance, dist, findings):
    """{rid: {file, sha256, origin, counts}} from each target's test results (`pattern`: tests-{rid}.json from
    eng/test-results.py, rust-tests-{rid}.json from eng/rust-test-results.py) in the artifact that carries them, each
    copied into the dist folder for the release to publish. Every target is required, and a release never carries a
    failed, unavailable or not-run result (not_run): the gate stops that build before it gets here, so one here means
    the results are not this build's. The file's own run block must name the run and attempt that produced it
    (Provenance)."""
    entries = {}
    for rid, artifact in sorted(artifacts.items()):
        root = Path(folder) / artifact
        name = pattern.format(rid=rid)
        found = files_named(root, name)
        if len(found) != 1:
            findings.problems.append(f"{artifact} holds {len(found)} {name} files, not one, so the release would "
                                     f"have no test result for {rid}. Never publish an incomplete release.")
            continue
        document = read_json(found[0])
        if field_of(document, "target", found[0]) != rid:
            findings.problems.append(f"{found[0]} records target {document['target']}, not {rid}.")
            continue
        counts = {}
        for test in field_of(document, "tests", found[0]):
            counts[test["outcome"]] = counts.get(test["outcome"], 0) + 1
        if not counts:
            findings.problems.append(f"{found[0]} holds no test result, so there is no verdict for {rid}.")
            continue
        if counts.get("failed") or counts.get("unavailable"):
            findings.problems.append(f"{found[0]} records {counts.get('failed', 0)} failed and {counts.get('unavailable', 0)} "
                                     f"unavailable tests on {rid}; a release carries only passing results.")
            continue
        if counts.get("not-run"):
            findings.problems += not_run(document, found[0])
            continue
        source, _restored = provenance.of(root, found[0])
        if not provenance.same_run(document, source, found[0]):
            continue
        copy = Path(dist) / found[0].name
        shutil.copyfile(found[0], copy)
        entries[rid] = {"file": copy.name, "sha256": file_sha256(copy), "origin": source,
                        "counts": dict(sorted(counts.items()))}
    return entries


def ledger_entry(folder, provenance, dist, findings):
    """{file, sha256, origin} of the build's test ledger (eng/test-ledger.py), test-ledger.json in the one artifact under
    the folder that carries it, copied into the dist folder for the release to publish ("tests-<rid>.json and the
    ledger ... A release copies them into its record"). It is required, must have the ledger's shape, and must be the
    ledger of the commit, run and attempt its origin names: this build's, or the earlier run's it was restored from."""
    found = files_named(folder, test_ledger.LEDGER)
    if len(found) != 1:
        findings.problems.append(f"{folder} holds {len(found)} {test_ledger.LEDGER} files, not one, so the release would "
                                 "have no test ledger. Never publish an incomplete release.")
        return None
    document = read_json(found[0])
    problems = test_ledger.shape_problems(document, str(found[0]))
    if problems:
        findings.problems += problems
        return None
    try:
        root = test_ledger.history.artifact_root(folder, found[0])
    except test_ledger.history.Refused as error:
        raise validate.Unreadable(str(error)) from error
    source, _restored = provenance.of(root, found[0])
    if document["commit"] != source["sha"]:
        findings.problems.append(f"{found[0]} is the ledger of {document['commit']}, not of {source['sha']}, the commit "
                                 "that produced it.")
        return None
    if not provenance.same_run(document, source, found[0]):
        return None
    copy = Path(dist) / found[0].name
    shutil.copyfile(found[0], copy)
    return {"file": copy.name, "sha256": file_sha256(copy), "origin": source}


def record(args, github, out):
    """Writes the release record for the push; the problems, when there are any, instead."""
    findings = Findings()
    branch, tag, commit = args.branch, args.tag, args.commit
    if not TAG_FORMS[branch].fullmatch(tag):
        findings.problems.append(f"{tag} is not a {CHANNELS[branch]} release tag (the {branch} branch's form).")
    version = args.version.split("+", 1)[0]
    if version != tag:
        findings.problems.append(f"The version {args.version} is not the tag {tag} with build metadata.")
    tree = validate.git("rev-parse", f"{commit}^{{tree}}", what=f"read {commit}'s tree").strip()
    provenance = Provenance(github, {"run": args.run, "attempt": args.attempt, "sha": commit}, findings)
    delivered, history, entries, brought = [], [], [], validate.Brought()
    previous = previous_release(branch, tag, commit, findings)
    if previous is not None:
        print(f"Previous {CHANNELS[branch]} release: {previous[0]} ({previous[1][:12]}).", file=out)
        enforcement = validate.read_enforcement(previous[1])
        people = workitem.read_people(validate.read_rule_file("people.yaml", previous[1], out))
        brought = validate.brought_pulls(github, previous[1], commit, branch)
        entries = read_work(github, brought, enforcement, findings)
        delivered, history = work_items(github, entries, people, findings, previous[1], commit)
    found = release_targets()

    def newest(artifacts):
        return {rid: provenance.newest(args.evidence, artifact) for rid, artifact in artifacts.items()}
    targets = {rid: target_entry(args.dist, args.version, rid, findings) for rid in sorted(found.coverage)}
    plan = read_plan(args.plan, args.run, args.attempt)
    document = {
        "schema": 1, "version": version, "channel": CHANNELS[branch], "tag": tag,
        "build": {"commit": commit, "run": args.run, "attempt": args.attempt, "tree": tree},
        "targets": targets,
        "delivered": delivered,
        "history": history,
        "tests": test_entries(args.evidence, newest(found.tests), "tests-{rid}.json", provenance, args.dist, findings),
        "rust_tests": test_entries(args.evidence, newest(found.rust_tests), "rust-tests-{rid}.json", provenance, args.dist,
                                   findings),
        "hardware_tests": hardware_entries(args.evidence, plan, provenance, args.dist, findings),
        "test_ledger": ledger_entry(args.evidence, provenance, args.dist, findings),
        "coverage": coverage_entries(args.coverage, found.coverage, "coverage-{rid}.json", provenance, args.dist, findings),
        "rust_coverage": coverage_entries(args.evidence, newest(found.rust), "rust-coverage-{rid}.json", provenance,
                                          args.dist, findings),
        "recordings": build_log(args.dist, args.diagnostics, plan, provenance, commit, findings)
                      + uat_recordings(github, delivered, entries, brought, args.dist, findings),
        "evidence": asset(args.dist, "evidence.zip", findings, "the evidence zip"),
        "install": asset(args.dist, INSTALL, findings, "the macOS and Linux install script"),
        "test_certificates": certificate_entries(args.dist, findings),
    }
    if not findings.problems:
        path = Path(args.out or Path(args.dist) / RECORD)
        path.write_text(json.dumps(document, sort_keys=True, indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
        print(f"Wrote {path}: {len(delivered)} delivered, {len(history)} in history.", file=out)
    return findings


def listed_files(value):
    """Every file the record lists, as (name, sha256): each object, at any depth, that names an asset or a file, so a
    recording's sidecar and log inside its entry (SIDECAR_FIELD, LOG_FIELD) are listed as its video is, and a file's
    checksum, cosign bundle, setup or trust script inside its entry (CHECKSUM_FIELD, BUNDLE_FIELD, SETUP_FIELD,
    TRUST_FIELD) as the file is. The release step in .github/workflows/ci.yml publishes exactly these (the files
    command prints them), and the record and its bundle."""
    if isinstance(value, dict):
        name = value.get("asset") or value.get("file")
        if name:
            yield name, value.get("sha256")
        for item in value.values():
            yield from listed_files(item)
    elif isinstance(value, list):
        for item in value:
            yield from listed_files(item)


def verify(args, identity, out):
    """The problems with a signed release record: its cosign signature with the expected identity, its build against
    the publishing push, and every file it lists against the dist folder. The record and its bundle are not in the
    record's own list."""
    findings = Findings()
    for path in (args.record, args.bundle):
        if not Path(path).is_file():
            raise validate.Unreadable(f"could not read {path}: no such file")
    code, output = validate.cosign_verify(args.cosign, args.record, args.bundle, identity)
    print(output, file=out)
    if code != 0:
        findings.problems.append(f"cosign verify-blob refused {args.record} with {args.bundle} (exit {code}).")
    document = read_json(args.record)
    build = document.get("build") if isinstance(document, dict) else None
    build = build if isinstance(build, dict) else {}
    for name, expected in (("commit", args.commit), ("run", args.run), ("attempt", args.attempt)):
        if build.get(name) != expected:
            findings.problems.append(f"The record's build {name} is {build.get(name)!r}; the publishing push's is {expected!r}.")
    own = {Path(args.record).name, Path(args.bundle).name}
    for name, digest in listed_files(document):
        path = Path(args.dist) / name
        if name in own:
            findings.problems.append(f"The record lists {name}, which is outside its own hash list.")
        elif digest is None:
            findings.problems.append(f"The record lists {name} without its sha256.")
        elif not path.is_file():
            findings.problems.append(f"{name}, which the record lists, is not in {args.dist}.")
        elif file_sha256(path) != digest:
            findings.problems.append(f"{name} does not match the record: sha256 {file_sha256(path)}, recorded {digest}.")
    if not findings.problems:
        print(f"{args.record} verifies: signed, built by commit {args.commit} run {args.run} attempt {args.attempt}, and "
              "every listed file matches.", file=out)
    return findings


def main(argv=None, github=None, out=sys.stdout):
    argv = list(sys.argv[1:] if argv is None else argv)
    identity = []
    if "--" in argv:
        identity, argv = argv[argv.index("--") + 1:], argv[:argv.index("--")]
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    write = commands.add_parser("record", help="write release-record.json for the publishing push")
    write.add_argument("--branch", required=True, choices=sorted(CHANNELS))
    write.add_argument("--tag", required=True)
    write.add_argument("--version", required=True, help="the asset version, the tag with its +<hash> build metadata")
    write.add_argument("--dist", required=True)
    write.add_argument("--coverage", required=True, help="the coverage-json-<rid> artifacts, one folder each")
    write.add_argument("--evidence", required=True,
                       help="the evidence artifacts: test results, evidence-rust-<rid> and the test ledger's, one folder each")
    write.add_argument("--plan", required=True,
                       help="the ci-plan-<attempt> artifacts, one folder each: which GPU units this attempt ran or reused")
    write.add_argument("--diagnostics", required=True,
                       help="the diagnostics-<os> artifacts, one folder each, whose recordings the release job copied into "
                            "--dist")
    write.add_argument("--out")
    check = commands.add_parser("verify", help="check a signed release record against the publishing push")
    check.add_argument("--record", required=True)
    check.add_argument("--bundle", required=True)
    check.add_argument("--dist", required=True)
    check.add_argument("--cosign", default="cosign")
    which = commands.add_parser("branch", help="print the one publishing branch whose release tag form the tag has")
    which.add_argument("tag")
    listing = commands.add_parser("files", help="print each file the record lists, one per line")
    listing.add_argument("record")
    for command in (write, check):
        command.add_argument("--commit", required=True)
        command.add_argument("--run", required=True, type=int)
        command.add_argument("--attempt", required=True, type=int)
    args = parser.parse_args(argv)
    if args.command == "branch":
        branch, why = validate.release_branch(args.tag)
        print(branch or why, file=out)
        return 0 if branch else 1
    try:
        if args.command == "files":
            for name, _digest in listed_files(read_json(args.record)):
                print(name, file=out)
            return 0
        if args.command == "record":
            findings = record(args, github or validate.GitHub(), out)
        else:
            findings = verify(args, identity, out)
    except validate.Unreadable as error:
        print(str(error), file=out)
        return 2
    except workitem.WorkError as error:
        print(str(error), file=out)
        return 1
    for line in findings.problems:
        print(f"PROBLEM {line}", file=out)
    for line in findings.notes:
        print(f"NOTE {line}", file=out)
    return 1 if findings.problems else 0


if __name__ == "__main__":
    sys.exit(main())
