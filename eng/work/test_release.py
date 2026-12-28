#!/usr/bin/env python3
"""Tests for eng/work/release.py: the release record of a publishing push, written against a real git history with
GitHub replaced by eng/work/test_validate.py's FakeGitHub, and the record's check with the local cosign and a throwaway
key (nothing is uploaded to a transparency log).
Run: python3 -IB eng/work/test_release.py (needs the pinned yq, eng/devsetup.sh install probe, cosign and bash on
PATH, and, for eng/check-release.sh's record check, unzip and a POSIX system)."""
import argparse
import contextlib
import hashlib
import importlib
import io
import itertools
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
# Python started with -I does not search the script's folder.
sys.path.insert(0, str(HERE))
release = importlib.import_module("release")
test_validate = importlib.import_module("test_validate")
test_workitem = importlib.import_module("test_workitem")
validate = importlib.import_module("validate")
workitem = importlib.import_module("workitem")
merged, node, approved, rules, GOOD_BODY = (test_validate.merged, test_validate.node, test_validate.approved,
                                            test_validate.rules, test_validate.GOOD_BODY)
TABS, TASK, BUG = test_workitem.TABS, test_workitem.TASK, test_workitem.BUG

RUN, ATTEMPT = 5170123456, 2


def uploaded(artifact, attempt=ATTEMPT):
    """An evidence artifact's folder as the release job downloads it: <artifact>-<attempt>, uploaded by that attempt of
    the run it is in (the CI units' `attempt: true`)."""
    return f"{artifact}-{attempt}"

ENFORCED = {"start": "2026-12-01T00:00:00Z", "exempt-prs": [266]}
TASK_BODY = """Save the tab order

Work:
- #411 completes

Impact: The order of the open tabs is saved.
Verification: TabOrderTests on all targets.
"""
FEATURE_BODY = """Restore all browser tabs

Work:
- #410 completes  tabs-r1 tabs-r3

Impact: Every tab, including duplicates, reopens after a crash.
Verification: RestoreTabsTests on all targets.
"""
FIX_BODY = """The Windows ARM64 installer starts again

Work:
- #450 completes

Impact: denice-setup starts on Windows 11 ARM64.
Verification: The release-proof job runs the installer on win-arm64.
"""


class ReleaseGitHub(test_validate.FakeGitHub):
    """FakeGitHub with GitHub's answers for the workflow run attempts a release checks restored evidence against
    (actions/runs/<run>/attempts/<attempt>): self.attempts {(run, attempt): head_sha}; any other attempt does not exist.
    Each attempt read is logged in self.reads. And the diagnostics artifacts a release downloads approved recordings
    from: self.artifacts {run: [GitHub's artifact entries]} (actions/runs/<run>/artifacts?name=<name>) and self.zips
    {artifact id: {member: bytes}} (artifact_members). A pull_request attempt (self.attempt_fields {(run, attempt): {field:
    value}}, merged into GitHub's answer: event, repository, referenced_workflows) names the merge it tested, and
    self.merge_commits {sha: [parent shas], or GitHub's whole answer} answers git/commits/<sha> (logged in self.reads); any
    other commit does not exist."""

    def __init__(self, *nodes, **options):
        super().__init__(*nodes, **options)
        self.attempts, self.reads, self.artifacts, self.zips, self.downloaded = {}, [], {}, {}, []
        self.attempt_fields, self.merge_commits = {}, {}

    def rest(self, path, what):
        if match := re.fullmatch(r"actions/runs/(\d+)/artifacts\?name=([a-z-]+)&per_page=100", path):
            return {"artifacts": [entry for entry in self.artifacts.get(int(match[1]), []) if entry["name"] == match[2]]}
        if match := re.fullmatch(r"git/commits/([0-9a-f]{40})", path):
            self.reads.append(path)
            if match[1] not in self.merge_commits:
                raise validate.Unreadable(f"could not read {what} from GitHub: gh: Not Found (HTTP 404)")
            found = self.merge_commits[match[1]]
            return found if isinstance(found, dict) else {"sha": match[1], "parents": [{"sha": parent} for parent in found]}
        match = re.fullmatch(r"actions/runs/(\d+)/attempts/(\d+)", path)
        assert match, path
        self.reads.append(path)
        key = (int(match[1]), int(match[2]))
        if key not in self.attempts:
            raise validate.Unreadable(f"could not read {what} from GitHub: gh: Not Found (HTTP 404)")
        return {"id": key[0], "run_attempt": key[1], "head_sha": self.attempts[key], "status": "completed",
                "event": "push", "head_branch": "working", "repository": {"full_name": "denice-aios/denice"},
                "path": ".github/workflows/ci.yml", **self.attempt_fields.get(key, {})}

    def pull_attempt(self, run, attempt, head, merge, base, ref="refs/pull/314/merge", workflows=None):
        """GitHub's answer for a pull_request attempt that tested `merge` (base, head): head_sha the pull request's head,
        and its reusable workflows resolved at the merge from `ref` (plus ci-prepare.yml from working, which names
        working's commit), unless `workflows` replaces them; and git/commits/<merge> with parents [base, head]."""
        self.attempts[(run, attempt)] = head
        listed = [{"path": "denice-aios/denice/.github/workflows/gpu-vm.yml@" + merge, "sha": merge, "ref": ref},
                  {"path": "denice-aios/denice/.github/workflows/desktop-capability.yml@" + merge, "sha": merge, "ref": ref},
                  {"path": "denice-aios/denice/.github/workflows/ci-prepare.yml@working", "sha": base,
                   "ref": "refs/heads/working"}]
        self.attempt_fields[(run, attempt)] = {"event": "pull_request", "head_branch": "promote/fast-a004310",
                                               "head_repository": {"full_name": "denice-aios/denice"},
                                               "referenced_workflows": listed if workflows is None else workflows}
        self.merge_commits.setdefault(merge, [base, head])

    def artifact_members(self, artifact, wanted=lambda member: member.endswith((".json", ".txt"))):
        self.downloaded.append(artifact)
        return {member: content for member, content in self.zips[artifact].items() if wanted(member)}


UAT_RUN = 51200000100


def uat(github, head, feature=410, systems=("macos", "windows", "linux"), run=UAT_RUN, take="take"):
    """Feature `feature`'s recording of the pull request head `head` on each system, approved by a maintainer, and the
    run's diagnostics-<os> artifact that holds it (its sidecar and video); {system: the video's SHA-256}."""
    digests = {}
    for number, system in enumerate(systems):
        video = f"{take} of #{feature} on {system}".encode()
        digest = hashlib.sha256(video).hexdigest()
        github.decide(feature, github.record(head, feature, digest=digest, os_name=system, run=run))
        artifact = run * 10 + number
        github.artifacts.setdefault(run, []).append({"id": artifact, "name": f"diagnostics-{system}", "expired": False})
        github.zips[artifact] = {f"diagnostics-{system}.json": json.dumps({
            "os": system, "rid": RECORDING_RIDS[system], "script": "diagnostics/restore-tabs.yaml", "script_blob": "0" * 40,
            "features": [feature], "version": "0.2.104-internal+abc1234", "event": "pull_request", "head_sha": head,
            "checkout_sha": head, "result": "PASS", "recording_sha256": digest,
            "run_id": run, "run_attempt": 1}).encode(), f"diagnostics-{system}.mp4": video,
            f"diagnostics-{system}.txt": b"PASS"}
        digests[system] = digest
    return digests


def script_named_twice(content):
    """A sidecar's bytes with its script named twice, a secret first and then its own (json.loads keeps the last), as
    literal JSON text: json.dumps never names a field twice."""
    assert content.startswith(b"{"), content
    return b'{"script": "SECRET-TOKEN", ' + content[1:]


def release_github(history, *nodes):
    github = ReleaseGitHub(*nodes)
    github.commits = history.commits
    return github


class History(test_validate.History):
    """test_validate's History whose base holds this build's diagnostic: diagnostics/this-build naming
    graphics-crash.yaml, and the script (as the repository does)."""

    def __init__(self):
        super().__init__()
        (Path(self.root) / "diagnostics").mkdir()
        (Path(self.root) / "diagnostics" / "this-build").write_text("graphics-crash.yaml\n")
        (Path(self.root) / "diagnostics" / "graphics-crash.yaml").write_text("steps:\n  - crash: graphics\n")
        (Path(self.root) / "diagnostics" / "restore-tabs.yaml").write_text("features: [410]\nsteps: []\n")
        self.git("add", "diagnostics")
        self.git("commit", "-q", "-m", "the diagnostics scripts")
        for branch in validate.PROTECTED_BRANCHES[1:]:
            self.git("branch", "-f", branch, "working")
        self.base = self.git("rev-parse", "HEAD")


def tabs():
    """Feature #410 with its Task #411, both approved."""
    feature = approved(node(410, "Feature", TABS, title="Restore all browser tabs", children=[(411, "Task")],
                            work_approval="Approved"))
    task = approved(node(411, "Task", TASK, title="Save the tab order", parent=(410, "Feature"), work_approval="Approved"))
    return feature, task


def fix():
    return approved(node(450, "Bug", BUG, title="The Windows ARM64 installer starts again", work_approval="Approved"))


def approval_of(raw):
    """The release record's approval value for an issue node: the hash of its approved public text."""
    item = validate.issue_from_graphql(raw)
    return f"sha256:{workitem.fingerprint(workitem.public_text(item, workitem.read_block(item)))}"


class Evidence:
    """The release job's folders for one version: dist with the six install zips and their .zip.sha256, the two Windows
    setup .exe files with their .exe.sha256 and cosign bundles, install.sh, both systems' test certificates and trust
    scripts, evidence.zip and this build's macOS diagnostic recording with its sidecar (written for the release commit,
    build_log), and the diagnostics-<os> artifact folders it is copied from; one folder per coverage-json-<rid>
    artifact; one per evidence artifact holding a target's test results; one per evidence-rust-<rid> artifact, with its
    per-crate coverage record and, for one the CI units mark `tests: true`, its target's Rust test results; each
    evidence artifact uploaded by this attempt (uploaded). Unless `unit_recordings` is turned off, each other recording
    the plan requires is supplied as the unit that makes it would leave it (supply_recordings)."""

    def __init__(self, version):
        self.build_log_fields, self.unit_recordings = {}, True
        self.root = Path(tempfile.mkdtemp())
        self.dist, self.coverage, self.evidence, self.diagnostics = (
            self.root / name for name in ("dist", "coverage", "evidence", "diagnostics"))
        self.dist.mkdir()
        self.diagnostics.mkdir()
        found = release.release_targets()
        for rid, artifact in found.coverage.items():
            self.checked(f"denice-v{version}-{rid}.zip", f"install layout for {rid}")
            if rid.startswith("win-"):
                self.checked(f"denice-setup-v{version}-{rid}.exe", f"setup for {rid}")
                (self.dist / f"denice-setup-v{version}-{rid}.exe.cosign.bundle").write_text(f"bundle of the {rid} setup")
            self.coverage_record(self.coverage / artifact / f"coverage-{rid}.json", rid)
        (self.dist / "install.sh").write_text("#!/bin/sh\n")
        for os_name, (certificate, script) in release.TEST_CERTIFICATES.items():
            (self.dist / certificate).write_bytes(f"{os_name} public test certificate".encode())
            (self.dist / script).write_text(f"trust the {os_name} test certificate\n")
        for rid, artifact in found.tests.items():
            self.test_results(self.evidence / uploaded(artifact) / "evidence" / f"tests-{rid}.json", rid)
        for rid, artifact in found.rust.items():
            (self.evidence / uploaded(artifact)).mkdir(parents=True)
            (self.evidence / uploaded(artifact) / f"rust-coverage-{rid}.lcov").write_text("TN:\n")
            self.coverage_record(self.evidence / uploaded(artifact) / f"rust-coverage-{rid}.json", rid)
        for rid, artifact in found.rust_tests.items():
            self.test_results(self.evidence / uploaded(artifact) / f"rust-tests-{rid}.json", rid)
        (self.dist / "evidence.zip").write_bytes(b"evidence")

    def checked(self, name, content):
        """A published file in dist with its <name>.sha256 beside it, as eng/ci-stage-layout.sh and the windows job's
        installer step write them."""
        (self.dist / name).write_text(content)
        (self.dist / f"{name}.sha256").write_text(f"{hashlib.sha256(content.encode()).hexdigest()}  {name}\n")

    @staticmethod
    def coverage_record(path, rid):
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"target": rid, "tree": "e" * 40, "covered": 11597, "testable": 12056,
                                    "run": {"id": RUN, "attempt": ATTEMPT, "job": "coverage"}}))

    @staticmethod
    def test_results(path, rid, outcomes=("passed", "passed-on-retry", "skipped"), run=RUN, attempt=ATTEMPT):
        """A target's test results, one method per outcome, each with its one run under it, as tests-<rid>.json
        (eng/test-results.py) and rust-tests-<rid>.json (eng/rust-test-results.py) both hold them, made by `run`'s
        `attempt`."""
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"schema": 1, "target": rid, "run": {"id": run, "attempt": attempt, "job": "tests"},
                                    "tests": [{"project": "Denice.Tests", "method": f"Denice.Tests.T.M{i}", "outcome": outcome,
                                               "monikers": [], "runs": {"p": {"attempts": [], "cases": [], "origin": None,
                                                                              "outcome": outcome}}}
                                              for i, outcome in enumerate(outcomes)]}))

    def ledger(self, commit, run=RUN, attempt=ATTEMPT):
        """The build's test-ledger.json (eng/test-ledger.py) in the artifact that carries it."""
        path = self.evidence / "test-ledger" / "test-ledger.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"schema": 1, "commit": commit, "run": {"id": run, "attempt": attempt},
                                    "history": "ancestor", "tests": [{"project": "Denice.Tests", "method": "Denice.Tests.T.M0"}]}))
        return path

    def build_log(self, commit, video=b"this build's graphics crash", log="RESULT: PASS\n", os_name="macos", made=None,
                  origin=None, **fields):
        """A system's diagnostic (macOS's by default) as the release job downloads its diagnostics-<os> artifact and
        copies it into dist: diagnostics-<os>.mp4, its result log diagnostics-<os>.txt (none when `log` is None) and its
        sidecar (eng/write-diagnostics-sidecar.sh), a standalone diagnostic of `commit` made by this run's attempt unless
        `made` (run, attempt, commit) or `fields` change it. With `origin` (run, attempt, sha) it is the copy the restore
        made of a proof's, with origin.json at the artifact's root (left out of dist, as the release job leaves it), and
        made by that run's attempt unless `made` says otherwise."""
        folder = self.diagnostics / f"diagnostics-{os_name}"
        folder.mkdir(parents=True, exist_ok=True)
        run, attempt, head = made or origin or (RUN, ATTEMPT, commit)
        (folder / f"diagnostics-{os_name}.mp4").write_bytes(video)
        if log is not None:
            (folder / f"diagnostics-{os_name}.txt").write_text(log)
        blob = validate.git("rev-parse", f"{commit}:diagnostics/graphics-crash.yaml", what="read the script's blob").strip()
        (folder / f"diagnostics-{os_name}.json").write_text(json.dumps({
            "os": os_name, "rid": RECORDING_RIDS[os_name], "script": "diagnostics/graphics-crash.yaml",
            "script_blob": blob, "features": [], "version": "0.2.104-internal+abc1234", "run_id": run,
            "run_attempt": attempt, "event": "push", "head_sha": head, "checkout_sha": head,
            "recording_sha256": hashlib.sha256(video).hexdigest(), "result": "PASS", **fields}))
        if origin:
            (folder / "origin.json").write_text(json.dumps(dict(zip(("run", "attempt", "sha"), origin))))
        for path in folder.iterdir():
            if path.name != "origin.json":
                shutil.copyfile(path, self.dist / path.name)

    def supply_recordings(self, commit):
        """Each diagnostics recording the plan the release reads requires (release.recording_units: its unit ran here
        or was reused) that dist lacks, as the release job downloads it: this run's own for a unit that ran here; for a
        reused one, the copy the restore made of its proof's (the unit's hit), and the plan's restore entry for it."""
        path = max((self.root / "plan").glob("ci-plan-*/plan.json"), key=lambda found: int(found.parent.name[8:]))
        plan = json.loads(path.read_text())
        for uid, os_name in release.recording_units().items():
            unit = plan["units"].get(uid) or {}
            if (self.dist / f"diagnostics-{os_name}.json").exists():
                continue
            if unit.get("scheduled"):
                self.build_log(commit, os_name=os_name)
            elif unit.get("hit"):
                proof = (int(unit["hit"]["run_id"]), int(unit["hit"]["attempt"]), unit["hit"]["sha"])
                self.build_log(commit, os_name=os_name, origin=proof)
                plan["restore"].append(restored_entry(uid, f"diagnostics-{os_name}", proof))
        path.write_text(json.dumps(plan))

    def args(self, commit):
        if not (self.evidence / "test-ledger").exists():
            self.ledger(commit)
        if not (self.dist / "diagnostics-macos.json").exists():
            self.build_log(commit, **self.build_log_fields)
        if not (self.root / "plan").exists():
            self.plan()
        if self.unit_recordings:
            self.supply_recordings(commit)
        return ["--dist", str(self.dist), "--coverage", str(self.coverage), "--evidence", str(self.evidence),
                "--plan", str(self.root / "plan"), "--diagnostics", str(self.diagnostics), "--commit", commit,
                "--run", str(RUN), "--attempt", str(ATTEMPT)]

    def plan(self, units=None, restore=(), attempt=ATTEMPT):
        """The plan job's plan.json (its ci-plan-<attempt> artifact) the release reads the units it used from: the
        macos job's unit that records macOS's diagnostic, which every releasing plan runs, and `units` {unit:
        {scheduled, hit}} (no GPU unit by default); `restore`, the artifacts the plan restored."""
        path = self.root / "plan" / f"ci-plan-{attempt}" / "plan.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps({"run_id": str(RUN), "run_attempt": str(attempt),
                                    "units": {MACOS_RECORDING: RAN_HERE, **(units or {})}, "restore": list(restore)}))

    def __enter__(self):
        return self

    def __exit__(self, *failure):
        shutil.rmtree(self.root)


RAN_HERE = {"scheduled": True, "hit": None}
# The unit that records macOS's diagnostic, and the target each system's diagnostic is recorded on.
MACOS_RECORDING = next(uid for uid, os_name in release.recording_units().items() if os_name == "macos")
RECORDING_RIDS = {"macos": "osx-arm64", "linux": "linux-x64", "windows": "win-x64"}


def restored_entry(uid, name, proof):
    """The plan's restore entry (plan.json restore) for the unit's artifact `name` it restored from its proof (run,
    attempt, sha), pinned by id and digest."""
    run, attempt, sha = proof
    return {"name": name, "run_id": str(run), "unit": uid, "from": {"run": run, "attempt": attempt, "sha": sha},
            "artifact_id": 17600000002, "digest": "sha256:" + "2" * 64}


def hardware_run(evidence, rid="linux-x64", outcomes=("passed", "passed-on-retry"), attempt=ATTEMPT, origin=None):
    """A GPU unit's hardware run's results as the release job downloads them: hardware-tests-<rid>-<attempt>, uploaded
    by this run's `attempt`, holding hardware-tests-<rid>.json that attempt made, or, the copy it restored from a proof
    (`origin`: run, attempt, sha), with origin.json at its root and made by that run's attempt."""
    folder = evidence.evidence / uploaded(f"hardware-tests-{rid}", attempt)
    run, made, sha = origin or (RUN, attempt, None)
    Evidence.test_results(folder / f"hardware-tests-{rid}.json", rid, outcomes, run=run, attempt=made)
    if origin:
        (folder / "origin.json").write_text(json.dumps({"run": run, "attempt": made, "sha": sha}))
    return folder / f"hardware-tests-{rid}.json"


def restore(evidence, artifact, rid, origin):
    """The target's results artifact as the restore step leaves it: origin.json (run, attempt, sha) at its root, and the
    results made by that run's attempt."""
    run, attempt, sha = origin
    folder = evidence.evidence / uploaded(artifact)
    (folder / "origin.json").write_text(json.dumps({"run": run, "attempt": attempt, "sha": sha}))
    Evidence.test_results(folder / "evidence" / f"tests-{rid}.json", rid, run=run, attempt=attempt)


def record(history, github, branch, tag, evidence, enforcement=ENFORCED):
    """Runs the record step for the push of the branch's tip; (exit code, output, record or None)."""
    out = io.StringIO()
    enforced, files = rules(enforcement)
    with history.published(), enforced, files:
        code = release.main(["record", "--branch", branch, "--tag", tag, "--version", f"{tag}+abc1234",
                             *evidence.args(history.tip(branch))], github=github, out=out)
    path = evidence.dist / release.RECORD
    return code, out.getvalue(), json.loads(path.read_text()) if path.exists() else None


def alpha(history, *nodes):
    """fast's first Alpha after 0.2.100-internal: Task #411's separate pull request #470 and the Feature's #482 merge into
    working, and the promotion #500 brings them to fast."""
    history.git("tag", "0.2.100-internal", history.base)
    heads = test_validate.working_with(history, merged(470, TASK_BODY), merged(482, FEATURE_BODY))
    history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
    github = release_github(history, *nodes)
    if 410 in github.nodes:
        github.uat_head = heads[-1]
        uat(github, heads[-1])
    return github


class Record(unittest.TestCase):
    def test_the_feature_is_delivered_and_its_task_is_history(self):
        """The specification's acceptance case: the record lists #410 under delivered and #411 under history."""
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            github = alpha(history, *tabs())
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            commit, tree = history.tip("fast"), history.git("rev-parse", "fast^{tree}")
            video = release.file_sha256(evidence.dist / "diagnostics-macos.mp4")
            takes = {entry["asset"]: release.file_sha256(evidence.dist / entry["asset"]) for entry in document["recordings"]} if code == 0 else {}
            approved_takes = {take["os"]: take["recording_sha256"] for take in github.recorded[github.uat_head]}
            tests_sha = release.file_sha256(evidence.dist / "tests-linux-x64.json") if code == 0 else None
            ledger_sha = release.file_sha256(evidence.dist / "test-ledger.json") if code == 0 else None
            published = {path.name: {"asset": path.name, "sha256": release.file_sha256(path)}
                         for path in evidence.dist.glob("diagnostics-*") if path.suffix in (".json", ".txt")}
        self.assertEqual(code, 0, out)
        self.assertIn("Previous alpha release: 0.2.100-internal", out)
        self.assertEqual(document["delivered"], [{
            "issue": 410, "type": "Feature", "title": "Restore all browser tabs",
            "summary": "Denice reopens every browser tab after a crash, in its original order.",
            "requirements": [{"id": "tabs-r1", "text": "Reopen every tab that was open when the browser stopped."},
                             {"id": "tabs-r3", "text": "Preserve separate tabs containing the same address."}],
            "approval": approval_of(tabs()[0]), "prs": [470, 482]}])
        self.assertEqual(document["history"], [{"issue": 411, "type": "Task", "parent": 410}])
        self.assertEqual((document["schema"], document["version"], document["channel"], document["tag"]),
                         (1, "0.2.104-internal", "alpha", "0.2.104-internal"))
        self.assertEqual(document["build"], {"commit": commit, "run": RUN, "attempt": ATTEMPT, "tree": tree})
        self.assertNotIn("published", document, "the publication date is outside the signed evidence")
        self.assertEqual(sorted(document["targets"]), ["linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-arm64", "win-x64"])
        self.assertEqual(document["targets"]["win-x64"]["asset"], "denice-v0.2.104-internal+abc1234-win-x64.zip")
        self.assertEqual(sorted(document["tests"]), sorted(document["targets"]))
        self.assertEqual(document["tests"]["linux-x64"], {
            "file": "tests-linux-x64.json", "sha256": tests_sha,
            "origin": {"run": RUN, "attempt": ATTEMPT, "sha": commit},
            "counts": {"passed": 1, "passed-on-retry": 1, "skipped": 1}})
        self.assertEqual(document["recordings"], [{
            "os": "macos", "asset": "diagnostics-macos.mp4", "sha256": video, "features": [],
            "source": {"run": RUN, "attempt": ATTEMPT, "head": commit}, "origin": {"run": RUN, "attempt": ATTEMPT, "sha": commit},
            "sidecar": published["diagnostics-macos.json"], "log": published["diagnostics-macos.txt"]}] + [{
            "os": system, "asset": f"diagnostics-{system}-{approved_takes[system][:12]}.mp4", "sha256": approved_takes[system],
            "features": [410], "source": {"run": UAT_RUN, "attempt": 1, "head": github.uat_head},
            "sidecar": published[f"diagnostics-{system}-{approved_takes[system][:12]}.json"]}
            for system in ("linux", "macos", "windows")],
            "this build's standalone diagnostic for the build log, with its origin and its sidecar and result log by hash, "
            "then #410's approved take on each system with its sidecar by hash")
        self.assertEqual(sorted(published), sorted(name for entry in document["recordings"]
                                                   for name in (entry["sidecar"]["asset"], entry.get("log", {}).get("asset"))
                                                   if name), "every published sidecar and log is in the record")
        self.assertEqual(takes, {entry["asset"]: entry["sha256"] for entry in document["recordings"]},
                         "each published video is the file its entry names")
        self.assertEqual(document["evidence"]["asset"], "evidence.zip")
        self.assertEqual(sorted(document["rust_coverage"]), sorted(document["targets"]))
        self.assertEqual(sorted(document["rust_tests"]), sorted(document["targets"]))
        self.assertEqual(document["test_ledger"], {"file": "test-ledger.json", "sha256": ledger_sha,
                                                   "origin": {"run": RUN, "attempt": ATTEMPT, "sha": commit}})

    def test_a_promotion_carries_the_work_and_delivers_its_own_fix(self):
        """dev's Beta after 0.2.100-pre-release: the promotion #501 from fast brings #482 (carried from working through
        fast's Alpha 0.2.104-internal) and adds its own fix for Bug #450, which its Work: block names."""
        with History() as history, Evidence("0.2.117-pre-release+abc1234") as evidence:
            history.git("tag", "0.2.100-pre-release", history.base)
            head = test_validate.working_with(history, merged(482, GOOD_BODY))[0]
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            history.git("tag", "0.2.104-internal", history.tip("fast"))
            own = history.head(history.tip("fast"), "the installer fix made during the promotion")
            history.merge("dev", own, merged(501, FIX_BODY, base="dev"))
            github = release_github(history, *tabs(), fix())
            uat(github, head)
            code, out, document = record(history, github, "dev", "0.2.117-pre-release", evidence)
        self.assertEqual([(entry["os"], entry["features"]) for entry in document["recordings"]],
                         [("macos", []), ("linux", [410]), ("macos", [410]), ("windows", [410])],
                         "the take approved on the pull request carried through fast is published")
        self.assertEqual(code, 0, out)
        self.assertIn("Previous beta release: 0.2.100-pre-release", out, "an Alpha tag is never a Beta's previous release")
        self.assertEqual([(entry["issue"], entry["prs"]) for entry in document["delivered"]], [(410, [482]), (450, [501])])
        self.assertEqual(document["history"], [{"issue": 411, "type": "Task", "parent": 410}])
        self.assertEqual(document["channel"], "beta")

    def test_a_stable_fix_straight_into_main_is_delivered(self):
        """Bug #450's fix merges into main; the Stable release lists it before CI's completion record exists."""
        with History() as history, Evidence("0.1.1+abc1234") as evidence:
            history.git("tag", "0.1.0", history.base)
            history.git("tag", "0.1.0-internal", history.base)
            history.merge("main", history.head(history.tip("main"), "the installer fix"), merged(600, FIX_BODY, base="main"))
            code, out, document = record(history, release_github(history, fix()), "main", "0.1.1", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual(document["delivered"], [{
            "issue": 450, "type": "Bug", "title": "The Windows ARM64 installer starts again",
            "summary": "The Windows ARM64 installer starts again.", "requirements": [], "approval": approval_of(fix()),
            "prs": [600]}])
        self.assertEqual((document["history"], document["channel"]), ([], "stable"))

    def test_a_task_merged_alone_leaves_its_feature_in_progress(self):
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            history.git("tag", "0.2.100-internal", history.base)
            test_validate.working_with(history, merged(470, TASK_BODY))
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            feature, task = tabs()
            feature["subIssues"]["nodes"].append({"number": 412, "issueType": {"name": "Task"}})
            other = approved(node(412, "Task", TASK, parent=(410, "Feature"), work_approval="Approved"))
            code, out, document = record(history, release_github(history, feature, task, other), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual((document["delivered"], document["history"]), ([], [{"issue": 411, "type": "Task", "parent": 410}]))

    def test_cancelled_work_is_never_delivered(self):
        cancelled = approved(node(450, "Bug", BUG + "cancellation: The installer is replaced.\n", state="CLOSED",
                                  stateReason="NOT_PLANNED", work_approval="Approved"))
        with History() as history, Evidence("0.1.1+abc1234") as evidence:
            history.git("tag", "0.1.0", history.base)
            history.merge("main", history.head(history.tip("main"), "a change"), merged(600, FIX_BODY, base="main"))
            code, out, document = record(history, release_github(history, cancelled), "main", "0.1.1", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual((document["delivered"], document["history"]), ([], [{"issue": 450, "type": "Bug"}]))

    def test_an_edit_awaiting_approval_leaves_the_approved_text_in_the_record(self):
        """The release copies only approved text: a title edited after the approval is a draft, never used."""
        feature, task = tabs()
        feature["title"] = "Restore the browser tabs"
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            code, out, document = record(history, alpha(history, feature, task), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual((document["delivered"][0]["title"], document["delivered"][0]["approval"]),
                         ("Restore all browser tabs", approval_of(tabs()[0])))
        self.assertIn("NOTE #410: the public text changed after its approval; the release copies the approved text", out)

    def test_a_delivered_feature_never_approved_fails(self):
        feature = node(410, "Feature", TABS, title="Restore all browser tabs", children=[(411, "Task")],
                       work_approval="Approved")
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            code, out, document = record(history, alpha(history, feature, tabs()[1]), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM #410: this release delivers the Feature, and its public text has no approval.", out)
        self.assertIsNone(document, "no record is written")

    def test_work_the_previous_release_delivered_is_not_delivered_again(self):
        """#410 reached Development on working before 0.2.104-internal shipped it; a later pull request naming it brings
        it into the next Alpha's range again, and it stays out of delivered (once per channel)."""
        with History() as history, Evidence("0.2.110-internal+abc1234") as evidence:
            history.git("tag", "0.2.100-internal", history.base)
            test_validate.working_with(history, merged(482, GOOD_BODY))
            finished = history.tip("working")
            history.merge("fast", finished, merged(500, "Promote working to fast", base="fast"))
            history.git("tag", "0.2.104-internal", history.tip("fast"))
            test_validate.working_with(history, merged(490, GOOD_BODY.replace("completes  tabs-r1 tabs-r3", "contributes")))
            history.merge("fast", history.tip("working"), merged(501, "Promote working to fast", base="fast"))
            feature, task = tabs()
            item = validate.issue_from_graphql(feature)
            test_validate.ci_record(feature, workitem.completion_record(item, workitem.read_block(item), finished,
                                                                        51234567890, 1))
            code, out, document = record(history, release_github(history, feature, task), "fast", "0.2.110-internal", evidence)
        self.assertEqual(code, 0, out)
        self.assertIn("Previous alpha release: 0.2.104-internal", out)
        self.assertEqual(document["delivered"], [])
        self.assertIn({"issue": 410, "type": "Feature"}, document["history"])

    def test_work_completed_after_the_promotion_is_not_in_the_release(self):
        """#410 reaches Development on working only after working was promoted to fast: its Task's pull request #470
        merges later, and CI's record names that later commit. fast's Alpha holds #482 but not the finishing merge, so
        #410 stays in history."""
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            history.git("tag", "0.2.100-internal", history.base)
            test_validate.working_with(history, merged(482, GOOD_BODY.replace("- #410 completes  tabs-r1 tabs-r3\n- #411 completes",
                                                                              "- #410 contributes")))
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            test_validate.working_with(history, merged(470, TASK_BODY))
            later = history.tip("working")
            feature, task = tabs()
            for raw in (feature, task):
                item = validate.issue_from_graphql(raw)
                test_validate.ci_record(raw, workitem.completion_record(item, workitem.read_block(item), later,
                                                                        51234567890, 1))
            code, out, document = record(history, release_github(history, feature, task), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual(document["delivered"], [])
        self.assertIn({"issue": 410, "type": "Feature"}, document["history"])

    def test_missing_or_failed_test_results_fail(self):
        found = release.release_targets()
        for name, change, message in (
                ("missing", lambda root: shutil.rmtree(root / uploaded(found.tests["win-arm64"])),
                 f"PROBLEM evidence-win-arm64-{ATTEMPT} holds 0 tests-win-arm64.json files, not one, so the release would have no "
                 "test result for win-arm64. Never publish an incomplete release."),
                ("failed", lambda root: Evidence.test_results(
                    root / uploaded(found.tests["osx-x64"]) / "evidence" / "tests-osx-x64.json", "osx-x64", ("passed", "failed")),
                 "records 1 failed and 0 unavailable tests on osx-x64; a release carries only passing results.")):
            with self.subTest(name), History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                change(evidence.evidence)
                code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
                self.assertEqual(code, 1)
                self.assertIn(message, out)
                self.assertIsNone(document, "no record is written")

    def test_the_catalog_marks_every_rust_target_and_names_its_inputs_once(self):
        """The CI units' six Rust gate legs each carry their target's test results (`tests: true`), read from the
        catalog as it is written: the gate's inputs named once, as an anchor each leg aliases."""
        self.assertIn("&rust-inputs", release.CATALOG.read_text(encoding="utf-8"))
        found = release.release_targets()
        self.assertEqual(found.rust_tests, {rid: f"evidence-rust-{rid}" for rid in
                                            ("linux-arm64", "linux-x64", "osx-arm64", "osx-x64", "win-arm64", "win-x64")})
        self.assertEqual(found.rust, found.rust_tests)

    def test_rust_test_results_are_required_once_the_gate_writes_them(self):
        """A Rust gate artifact the CI units mark `tests: true` must carry its target's rust-tests-<rid>.json, with no
        failed or unavailable result; one restored from an earlier run keeps that run as its origin; a missing one (a
        two-pass win-arm64 leg's included) fails the release."""
        marked = release.release_targets().rust_tests
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            rid, artifact = sorted(marked.items())[0]
            (evidence.evidence / uploaded(artifact) / "origin.json").write_text(json.dumps({"run": 51100000000,
                                                                                            "attempt": 2, "sha": "f" * 40}))
            Evidence.test_results(evidence.evidence / uploaded(artifact) / f"rust-tests-{rid}.json", rid, run=51100000000,
                                  attempt=2)
            github = alpha(history, *tabs())
            github.attempts[(51100000000, 2)] = "f" * 40
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            self.assertEqual(code, 0, out)
            self.assertEqual(sorted(document["rust_tests"]), sorted(marked))
            self.assertEqual(document["rust_tests"][rid]["origin"], {"run": 51100000000, "attempt": 2, "sha": "f" * 40})
            Evidence.test_results(evidence.evidence / uploaded(artifact) / f"rust-tests-{rid}.json", rid,
                                  ("passed", "unavailable"), run=51100000000, attempt=2)
            (evidence.dist / release.RECORD).unlink()
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 1)
        self.assertIn(f"records 0 failed and 1 unavailable tests on {rid}", out)
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            (evidence.evidence / uploaded(marked["win-arm64"]) / "rust-tests-win-arm64.json").unlink()
            code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 1)
        self.assertIn(f"{uploaded(marked['win-arm64'])} holds 0 rust-tests-win-arm64.json files, not one", out)
        self.assertIsNone(document)

    def test_reused_test_results_keep_their_origin(self):
        found = release.release_targets()
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            restore(evidence, found.tests["win-x64"], "win-x64", (51100000000, 2, "f" * 40))
            github = alpha(history, *tabs())
            github.attempts[(51100000000, 2)] = "f" * 40
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 0, out)
        self.assertEqual(document["tests"]["win-x64"]["origin"], {"run": 51100000000, "attempt": 2, "sha": "f" * 40})
        self.assertEqual(document["tests"]["linux-arm64"]["origin"]["run"], RUN)

    def test_each_target_s_newest_evidence_up_to_this_attempt_is_read_as_that_attempt_s(self):
        """Each attempt uploads a target's evidence as <name>-<attempt>; the release reads the newest up to its own
        attempt: a job this attempt did not rerun keeps its earlier upload, named for the attempt that made it, an
        earlier upload of a rerun job is not read, nor one past this attempt, and evidence-linux-<n> is never
        evidence-linux-x64-<n>."""
        found = release.release_targets()
        linux, mac = found.tests["linux-arm64"], found.tests["osx-x64"]
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            shutil.rmtree(evidence.evidence / uploaded(linux))
            Evidence.test_results(evidence.evidence / uploaded(linux, 1) / "evidence" / "tests-linux-arm64.json",
                                  "linux-arm64", attempt=1)
            Evidence.test_results(evidence.evidence / uploaded(linux, ATTEMPT + 1) / "evidence" / "tests-linux-arm64.json",
                                  "linux-arm64", ("failed",), attempt=ATTEMPT + 1)
            Evidence.test_results(evidence.evidence / uploaded(mac, 1) / "evidence" / "tests-osx-x64.json", "osx-x64",
                                  ("failed",), attempt=1)
            code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
            commit = history.tip("fast")
        self.assertEqual(code, 0, out)
        self.assertEqual(document["tests"]["linux-arm64"]["origin"], {"run": RUN, "attempt": 1, "sha": commit})
        self.assertEqual(document["tests"]["osx-x64"]["origin"], {"run": RUN, "attempt": ATTEMPT, "sha": commit})
        self.assertEqual(document["tests"]["linux-x64"]["origin"], {"run": RUN, "attempt": ATTEMPT, "sha": commit})

    def test_a_reused_result_whose_origin_names_no_attempt_or_full_commit_fails(self):
        """A published result must name the run, attempt and full commit that produced it; an origin.json with a null,
        missing or invalid attempt, or no full commit, fails the release before anything is written."""
        found = release.release_targets()
        for name, written, wanted in (
                ("null attempt", {"run": 51100000000, "attempt": None, "sha": "f" * 40}, "names no attempt"),
                ("no attempt key", {"run": 51100000000, "sha": "f" * 40}, "is not an origin.json of run, attempt and sha"),
                ("attempt zero", {"run": 51100000000, "attempt": 0, "sha": "f" * 40}, "names no attempt: 0"),
                ("null commit", {"run": 51100000000, "attempt": 2, "sha": None}, "names no full commit: None"),
                ("short commit", {"run": 51100000000, "attempt": 2, "sha": "abc1234"}, "names no full commit: 'abc1234'")):
            with self.subTest(name), History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                (evidence.evidence / uploaded(found.tests["win-x64"]) / "origin.json").write_text(json.dumps(written))
                code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
                self.assertNotEqual(code, 0, out)
                self.assertIn(wanted, out)
                self.assertIsNone(document, "no record is written")
                self.assertFalse((evidence.dist / release.RECORD).exists())

    def test_the_test_ledger_is_required_with_its_origin(self):
        """The ledger goes into the release record the way the test results do: required, copied for publishing, with
        the run that produced it; a ledger restored from an earlier run keeps that run and must be that run's commit's."""
        restored = {"run": 51100000000, "attempt": 2, "sha": "f" * 40}
        for name, change, wanted in (
                ("missing", lambda evidence, commit: (evidence.evidence / "test-ledger").mkdir(),
                 "holds 0 test-ledger.json files, not one, so the release would have no test ledger."),
                ("not a ledger", lambda evidence, commit: evidence.ledger(commit).write_text("[]"),
                 "test-ledger.json is not a schema 1 test ledger."),
                ("another commit's", lambda evidence, commit: evidence.ledger("0" * 40),
                 f"is the ledger of {'0' * 40}, not of"),
                ("restored", lambda evidence, commit: (evidence.ledger("f" * 40, run=restored["run"], attempt=2),
                                                       (evidence.evidence / "test-ledger" / "origin.json").write_text(
                                                           json.dumps(restored))), None),
                ("another run's on the same commit", lambda evidence, commit: evidence.ledger(commit, run=5170000001, attempt=1),
                 f"test-ledger.json names run 5170000001 attempt 1 as its own, but it comes from run {RUN} attempt {ATTEMPT}."),
                ("another attempt's", lambda evidence, commit: evidence.ledger(commit, attempt=1),
                 f"test-ledger.json names run {RUN} attempt 1 as its own, but it comes from run {RUN} attempt {ATTEMPT}.")):
            with self.subTest(name), History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                github = alpha(history, *tabs())
                github.attempts[(restored["run"], 2)] = "f" * 40
                change(evidence, history.tip("fast"))
                code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
                if wanted is None:
                    self.assertEqual(code, 0, out)
                    self.assertEqual(document["test_ledger"]["origin"], restored)
                    self.assertTrue((evidence.dist / "test-ledger.json").is_file())
                else:
                    self.assertEqual(code, 1, out)
                    self.assertIn(wanted, out)
                    self.assertIsNone(document, "no record is written")

    def test_a_missing_coverage_target_fails(self):
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            shutil.rmtree(evidence.coverage / "coverage-json-win-arm64")
            code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM coverage-json-win-arm64 has no coverage-win-arm64.json, so the release would have no coverage "
                      "for win-arm64. Never publish an incomplete release.", out)
        self.assertIsNone(document)

    def test_a_restored_coverage_artifact_keeps_its_origin_and_a_fresh_one_names_this_run(self):
        restored = {"run": 5169000001, "attempt": 3, "sha": "f" * 40}
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            (evidence.coverage / "coverage-json-linux-x64" / "origin.json").write_text(json.dumps(restored))
            restored_rust = evidence.evidence / uploaded(release.release_targets().rust["win-x64"])
            (restored_rust / "origin.json").write_text(json.dumps(restored))
            # A restored artifact's results name the run that made them (Provenance), as the restore copies them.
            Evidence.test_results(restored_rust / "rust-tests-win-x64.json", "win-x64", run=5169000001, attempt=3)
            github = alpha(history, *tabs())
            github.attempts[(5169000001, 3)] = "f" * 40
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            reads = github.reads
            commit = history.tip("fast")
            copied = sorted(path.name for path in evidence.dist.glob("*coverage-*.json"))
            copy = evidence.dist / "coverage-linux-x64.json"
            copy_hash = release.file_sha256(copy)
        self.assertEqual(code, 0, out)
        this_run = {"run": RUN, "attempt": ATTEMPT, "sha": commit}
        self.assertEqual(document["coverage"]["linux-x64"], {"covered": 11597, "testable": 12056, "file": "coverage-linux-x64.json",
                                                             "sha256": copy_hash, "origin": restored})
        self.assertEqual(document["coverage"]["osx-arm64"]["origin"], this_run)
        self.assertEqual(document["rust_coverage"]["win-x64"]["origin"], restored)
        self.assertEqual(document["rust_coverage"]["linux-arm64"]["origin"], this_run)
        self.assertEqual(len(copied), 12, f"the six coverage records and six Rust records are copied for the release: {copied}")
        self.assertEqual(reads, ["actions/runs/5169000001/attempts/3"], "one read per distinct run and attempt")

    def test_unverifiable_provenance_fails(self):
        """DeniceCloud: "Refuse unverifiable provenance". A restored result whose attempt never ran, or ran on another
        commit than its origin names, and a results file whose own run block is not its origin's (or this run's, when
        it was not restored), each fail the release, naming the file; nothing is written."""
        found = release.release_targets()
        win, mac = found.tests["win-x64"], uploaded(found.tests["osx-x64"])
        origin = (51100000000, 2, "f" * 40)
        for name, change, attempts, wanted in (
                ("an attempt that never ran", lambda e: restore(e, win, "win-x64", (51100000000, 9, "f" * 40)),
                 {(51100000000, 2): "f" * 40},
                 "tests-win-x64.json was restored from run 51100000000 attempt 9 (" + "f" * 40 + "), which GitHub does not "
                 "show: could not read run 51100000000 attempt 9 from GitHub: gh: Not Found (HTTP 404)."),
                ("a commit that does not exist", lambda e: restore(e, win, "win-x64", (51100000000, 2, "0" * 40)),
                 {(51100000000, 2): "f" * 40}, "but that attempt ran on " + "f" * 40 + "."),
                ("a restored file whose run block is another run's",
                 lambda e: (restore(e, win, "win-x64", origin),
                            Evidence.test_results(e.evidence / uploaded(win) / "evidence/tests-win-x64.json", "win-x64",
                                                  run=1, attempt=1)),
                 {(51100000000, 2): "f" * 40},
                 "tests-win-x64.json names run 1 attempt 1 as its own, but it comes from run 51100000000 attempt 2."),
                ("a file of this run whose run block is another run's",
                 lambda e: Evidence.test_results(e.evidence / mac / "evidence/tests-osx-x64.json", "osx-x64", run=42, attempt=1),
                 {}, f"tests-osx-x64.json names run 42 attempt 1 as its own, but it comes from run {RUN} attempt {ATTEMPT}.")):
            with self.subTest(name), History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                change(evidence)
                github = alpha(history, *tabs())
                github.attempts.update(attempts)
                code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIsNone(document, "no record is written")

    def test_a_selected_test_with_no_result_fails_and_an_unselected_one_does_not(self):
        """DeniceCloud: "A test that was actually required and selected but has no result cannot satisfy the release
        gate." not-run (eng/test-results.py: its run selected it and reported nothing) fails the release, in a target's
        tests or Rust tests or a GPU hardware run's results; a method no run selected has no entry and passes."""
        found = release.release_targets()
        hardware = lambda e, outcomes: (e.plan({"gpu-linux": RAN_HERE}), hardware_run(e, outcomes=outcomes))
        for name, change, wanted in (
                ("not-run in a target's tests",
                 lambda e: Evidence.test_results(e.evidence / uploaded(found.tests["osx-x64"]) / "evidence/tests-osx-x64.json",
                                                 "osx-x64", ("passed", "not-run")),
                 f"tests-osx-x64.json records Denice.Tests Denice.Tests.T.M1 as not-run in run {RUN} attempt {ATTEMPT} (p): "
                 "it was selected and reported nothing."),
                ("not-run in a GPU hardware run", lambda e: hardware(e, ("not-run", "passed")),
                 f"hardware-tests-linux-x64.json records Denice.Tests Denice.Tests.T.M0 as not-run in run {RUN}"),
                ("a method no run selected", lambda e: (hardware(e, ("passed",)), Evidence.test_results(
                    e.evidence / uploaded(found.tests["osx-x64"]) / "evidence/tests-osx-x64.json", "osx-x64",
                    ("passed", "skipped"))),
                 None)):
            with self.subTest(name), History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                change(evidence)
                code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
                if wanted is None:
                    self.assertEqual(code, 0, out)
                    self.assertEqual(document["tests"]["osx-x64"]["counts"], {"passed": 1, "skipped": 1})
                else:
                    self.assertEqual(code, 1, out)
                    self.assertIn(wanted, out)
                    self.assertIsNone(document, "no record is written")

    def test_no_earlier_release_in_the_channel_fails(self):
        with History() as history, Evidence("0.2.117-pre-release+abc1234") as evidence:
            history.git("tag", "0.2.100-internal", history.base)
            history.merge("dev", history.head(history.tip("dev"), "a change"), merged(501, FIX_BODY, base="dev"))
            code, out, _ = record(history, release_github(history, fix()), "dev", "0.2.117-pre-release", evidence)
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM No earlier beta release is an ancestor of", out)

    def test_a_broken_work_block_merged_after_enforcement_fails_and_before_it_is_a_note(self):
        broken = FEATURE_BODY.replace("Impact:", "Effect:")
        for enforcement, code_wanted, prefix in ((ENFORCED, 1, "PROBLEM"), (None, 0, "NOTE")):
            with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
                history.git("tag", "0.2.100-internal", history.base)
                head = test_validate.working_with(history, merged(482, broken.replace(
                    "- #410 completes  tabs-r1 tabs-r3", "- #410 completes  tabs-r1 tabs-r3\n- #411 completes")))[0]
                history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
                github = release_github(history, *tabs())
                uat(github, head)
                code, out, _ = record(history, github, "fast", "0.2.104-internal", evidence, enforcement)
            self.assertEqual(code, code_wanted, out)
            self.assertIn(f"{prefix} PR #482: The description needs an \"Impact:\" line", out)


ALPHA_VERSION = "0.2.104-internal+abc1234"
COSIGN = shutil.which("cosign")
CI = HERE.parents[1] / ".github/workflows/ci.yml"


class PublishedFiles(unittest.TestCase):
    """Revision 118: "Verify every listed supporting file by its hash. Exclude the record itself and its signature from
    its own hash list." Every file the release publishes is in the signed record with its sha256, and the release step
    publishes exactly the files the record lists, with the record and its bundle."""

    def run_release(self, change=None):
        """(exit code, output, record, {name: sha256} of every file in dist but the record), for fast's first Alpha;
        `change` alters dist first."""
        with History() as history, Evidence(ALPHA_VERSION) as evidence:
            if change:
                change(evidence.dist)
            code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
            in_dist = {path.name: release.file_sha256(path) for path in evidence.dist.iterdir() if path.name != release.RECORD}
        return code, out, document, in_dist

    def test_every_file_in_dist_is_listed_with_its_sha256(self):
        """Each kind the release publishes: the install zips and their .zip.sha256, the Windows setup .exe files with
        their .exe.sha256 and cosign bundles, install.sh, the test certificates and trust scripts, evidence.zip, the
        recordings with their sidecars and log, and the test results, ledger and coverage records."""
        code, out, document, in_dist = self.run_release()
        self.assertEqual(code, 0, out)
        listed = list(release.listed_files(document))
        self.assertEqual(len(listed), len({name for name, _ in listed}), "each file is listed once")
        self.assertEqual(dict(listed), in_dist, "every file in dist, and nothing else, with its own sha256")
        for rid in ("win-x64", "win-arm64"):
            entry = document["targets"][rid]
            self.assertEqual(
                (entry["checksum"]["asset"], entry["setup"]["asset"], entry["setup"]["checksum"]["asset"],
                 entry["setup"]["bundle"]["asset"]),
                (f"denice-v{ALPHA_VERSION}-{rid}.zip.sha256", f"denice-setup-v{ALPHA_VERSION}-{rid}.exe",
                 f"denice-setup-v{ALPHA_VERSION}-{rid}.exe.sha256", f"denice-setup-v{ALPHA_VERSION}-{rid}.exe.cosign.bundle"))
        for rid in ("osx-arm64", "osx-x64", "linux-arm64", "linux-x64"):
            self.assertEqual(sorted(document["targets"][rid]), ["asset", "checksum", "sha256"], f"{rid} has no setup")
            self.assertEqual(document["targets"][rid]["checksum"]["asset"], f"denice-v{ALPHA_VERSION}-{rid}.zip.sha256")
        self.assertEqual(document["install"], {"asset": "install.sh", "sha256": in_dist["install.sh"]})
        self.assertEqual({os_name: (entry["asset"], entry["trust"]["asset"])
                          for os_name, entry in document["test_certificates"].items()},
                         {"macos": ("denice-macos-public.cer", "trust-cert.sh"),
                          "windows": ("denice-windows-public.cer", "trust-cert.ps1")})

    def test_a_missing_published_file_fails(self):
        """"Never publish an incomplete release": each new kind, when missing, fails the record and nothing is written.
        A test certificate without its trust script, or the reverse, is missing one."""
        for name in (f"denice-v{ALPHA_VERSION}-osx-x64.zip.sha256", f"denice-setup-v{ALPHA_VERSION}-win-x64.exe",
                     f"denice-setup-v{ALPHA_VERSION}-win-arm64.exe.sha256",
                     f"denice-setup-v{ALPHA_VERSION}-win-x64.exe.cosign.bundle", "install.sh", "trust-cert.sh",
                     "denice-windows-public.cer"):
            with self.subTest(name):
                code, out, document, _ = self.run_release(lambda dist, name=name: (dist / name).unlink())
                self.assertEqual(code, 1, out)
                self.assertIn(f"PROBLEM {name} (", out)
                self.assertIsNone(document, "nothing is written")

    def test_a_system_off_its_test_certificate_lists_no_certificate(self):
        """The release job stages a system's certificate and trust script only while it is on its test certificate."""
        def signed_macos(dist):
            for name in release.TEST_CERTIFICATES["macos"]:
                (dist / name).unlink()
        code, out, document, _ = self.run_release(signed_macos)
        self.assertEqual(code, 0, out)
        self.assertEqual(sorted(document["test_certificates"]), ["windows"])

    def test_the_release_step_publishes_exactly_the_listed_files_and_the_record(self):
        """The release job's "Create the GitHub release" step, run as CI runs it with `gh` replaced by a script that
        writes its arguments and the repository's eng/ (so the step's `release.py files` is this one): a file in dist
        the record does not list, such as one the old coverage-*.json, rust-coverage-*.json and tests-*.json globs
        matched or a pending recording, is never uploaded."""
        strays = ("tests-stale.json", "coverage-extra.json", "rust-coverage-extra.json", "diagnostics-linux.mp4")
        with History() as history, Evidence(ALPHA_VERSION) as evidence:
            code, out, document = record(history, alpha(history, *tabs()), "fast", "0.2.104-internal", evidence)
            self.assertEqual(code, 0, out)
            (evidence.dist / release.BUNDLE).write_text("the record's cosign bundle")
            for stray in strays:
                (evidence.dist / stray).write_text("not in the record")
            uploaded = self.publish(evidence.root)
            missing = [name for name in uploaded if not (evidence.dist / name).is_file()]
        listed = {name for name, _ in release.listed_files(document)}
        self.assertEqual(sorted(uploaded), sorted(listed | {release.RECORD, release.BUNDLE}),
                         "each listed file once, and the record and its bundle")
        self.assertEqual(missing, [], "every uploaded file is in dist")
        self.assertEqual(set(strays) & set(uploaded), set())

    @staticmethod
    def release_step():
        """The run script of the release job's "Create the GitHub release" step in .github/workflows/ci.yml."""
        workflow = workitem.yaml_tool.read_yaml(CI.read_text(encoding="utf-8"), str(CI), validate.Unreadable)
        steps = [step for step in workflow["jobs"]["release"]["steps"] if step.get("name") == "Create the GitHub release"]
        if len(steps) != 1:
            raise AssertionError(f"the release job has {len(steps)} \"Create the GitHub release\" steps, not one")
        return steps[0]["run"].replace("${{ github.repository }}", "owner/repo")

    def publish(self, root):
        """Runs the release step in `root` (holding dist, with the repository's eng/ linked in as the checkout has it)
        with a `gh` that writes its arguments; the files it uploads."""
        script = self.release_step()
        self.assertNotIn("${{", script, "the step uses no workflow expression but the repository")
        (root / "eng").symlink_to(HERE.parent, target_is_directory=True)
        tools = root / "tools"
        tools.mkdir()
        (tools / "gh").write_text("#!/bin/sh\nprintf '%s\\n' \"$@\" > \"$GH_ARGS\"\n")
        (tools / "gh").chmod(0o755)
        env = dict(os.environ, PATH=f"{tools}{os.pathsep}{os.environ['PATH']}", GH_ARGS=str(root / "gh-args"),
                   CHANNEL="fast", TAG="0.2.104-internal", DENICE_ASSET_VERSION=ALPHA_VERSION,
                   DENICE_MACOS_SIGNING="test", DENICE_WINDOWS_SIGNING="test", RUNNER_TEMP=str(root),
                   GITHUB_SHA="a" * 40)
        result = subprocess.run(["bash", "-c", script], cwd=root, env=env, capture_output=True, text=True)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        args = (root / "gh-args").read_text().splitlines()
        self.assertEqual(args[:3], ["release", "create", "0.2.104-internal"])
        uploaded, rest = [], iter(args[3:])
        for arg in rest:
            if arg in ("--repo", "--target", "--title", "--notes-file"):
                next(rest)
            elif not arg.startswith("--"):
                uploaded.append(arg)
        return uploaded


CHECK_RELEASE = workitem.ROOT / "eng" / "check-release.sh"
# A command line that runs eng/work/release.py: python3 with its flags, the script's path (quoted or not), the
# subcommand, and the rest of the command through each continued line.
RELEASE_CALL = re.compile(r'python3(?:\s+-\S+)*\s+"?[^\s"]*eng/work/release\.py"?[ \t]+(\w+)((?:[^\n]*\\\n)*[^\n]*)')
SHELL_OPERATORS = "|&;()<>"
# A shell variable a release.py command line names: $NAME or ${NAME...}, never an escaped \$.
SHELL_VARIABLE = re.compile(r"(?<!\\)\$(?:\{([^}]*)\}|(\w+))")
# A sample value for each shell variable a release.py command line names, of the kind the release job and
# eng/check-release.sh give it: a release.py call naming any other variable fails until it has one here.
CALL_VARIABLES = {
    "GITHUB_REF_NAME": "fast", "TAG": "0.2.104-internal", "DENICE_ASSET_VERSION": ALPHA_VERSION, "GITHUB_SHA": "a" * 40,
    "GITHUB_RUN_ID": str(RUN), "GITHUB_RUN_ATTEMPT": str(ATTEMPT), "COMMIT": "a" * 40, "WORK": "/check",
    "IDENTITY": "https://github.com/owner/repo/.github/workflows/ci.yml@refs/heads/fast", "BRANCH": "fast",
    "WORKFLOW_START": r"^https://github\.com/owner/repo/\.github/workflows/ci\.yml@refs/heads/",
    "ISSUER": "https://token.actions.githubusercontent.com", "build% *": str(RUN), "build#* ": str(ATTEMPT),
}


def release_calls(workflow):
    """Each command line that runs eng/work/release.py in a step of .github/workflows/ci.yml (`workflow`) or in
    eng/check-release.sh, as {where, command, words, variables, defined}: its subcommand; the words after it up to the
    first shell operator (redirections dropped), each variable replaced by its CALL_VARIABLES value; the variables it
    names; and the variables its step, job or workflow sets (None in a script, whose variables are its own)."""
    scripts = [(f"{CI.name} job {job_id} step {step.get('name')!r}", step["run"],
                set(workflow.get("env") or {}) | set(job.get("env") or {}) | set(step.get("env") or {}))
               for job_id, job in workflow["jobs"].items() for step in job.get("steps") or [] if "run" in step]
    scripts.append((str(CHECK_RELEASE.relative_to(workitem.ROOT)), CHECK_RELEASE.read_text(encoding="utf-8"), None))
    calls = []
    for label, script, defined in scripts:
        for match in RELEASE_CALL.finditer(script):
            where = f"{label} line {script.count(chr(10), 0, match.start()) + 1}"
            lexer = shlex.shlex(re.sub(r"\s\d*>&\d+", " ", match.group(2).replace("\\\n", " ")), posix=True,
                                punctuation_chars=SHELL_OPERATORS)
            lexer.whitespace_split = True
            words, variables = [], []
            for word in iter(lexer.get_token, None):
                if word and set(word) <= set(SHELL_OPERATORS):
                    break
                named = [braced or bare for braced, bare in SHELL_VARIABLE.findall(word)]
                missing = [name for name in named if name not in CALL_VARIABLES]
                if missing:
                    raise AssertionError(f"{where}: no sample value in CALL_VARIABLES for ${missing[0]}")
                variables += named
                words.append(SHELL_VARIABLE.sub(lambda found: CALL_VARIABLES[found.group(1) or found.group(2)], word))
            calls.append({"where": where, "command": match.group(1), "words": words, "variables": variables,
                          "defined": defined})
    return calls


class WorkflowCalls(unittest.TestCase):
    """Every command line that runs eng/work/release.py in .github/workflows/ci.yml and eng/check-release.sh is one
    release.py's own parser (main) accepts: an option it does not take, a missing required option or positional, or a
    value of the wrong type fails here, as does a call naming an option by an abbreviation. The release job's calls use
    only variables their step sets, and pass the record release.py writes and the folders the job downloads."""

    @classmethod
    def setUpClass(cls):
        cls.workflow = workitem.yaml_tool.read_yaml(CI.read_text(encoding="utf-8"), str(CI), validate.Unreadable)
        cls.calls = release_calls(cls.workflow)

    def parse(self, call):
        """release.main on the call's words with the record and verify commands, and the record the files command
        reads, replaced (nothing is read from git, GitHub or disk, and nothing is signed or written): (exit code, the
        command that ran, the parsed arguments, the identity arguments after --). A refusal by the parser fails,
        naming the call and the parser's message."""
        parsed, ran = [], {}
        real_parse = argparse.ArgumentParser.parse_args

        def parse_args(parser, *rest, **named):
            parsed.append(real_parse(parser, *rest, **named))
            return parsed[-1]

        def stand_in(command):
            def run(args, second, out):
                ran.update(command=command, identity=second if command == "verify" else None)
                return release.Findings()
            return run

        def read_record(path):
            ran.update(command="files", identity=None)
            return {}
        refusal = io.StringIO()
        with mock.patch.object(argparse.ArgumentParser, "parse_args", parse_args), \
                mock.patch.object(release, "record", stand_in("record")), \
                mock.patch.object(release, "verify", stand_in("verify")), \
                mock.patch.object(release, "read_json", read_record), contextlib.redirect_stderr(refusal):
            try:
                code = release.main([call["command"], *call["words"]], github=object(), out=io.StringIO())
            except SystemExit as stop:
                self.fail(f"{call['where']}: release.py refuses `{shlex.join([call['command'], *call['words']])}` "
                          f"(exit {stop.code}): {refusal.getvalue().strip()}")
        return code, ran.get("command"), parsed[-1], ran.get("identity")

    def ci_calls(self):
        """{subcommand: parsed arguments} of the release.py calls in .github/workflows/ci.yml, each subcommand once."""
        parsed = {}
        for call in self.calls:
            if call["defined"] is not None:
                self.assertNotIn(call["command"], parsed, f"{CI.name} runs release.py {call['command']} once")
                parsed[call["command"]] = self.parse(call)[2]
        return parsed

    def test_every_call_is_one_release_py_accepts(self):
        """Each call reaches its subcommand with exit 0 (branch runs as it is; the others stop before reading
        anything), every option it gives is one release.py names exactly, and only verify passes identity arguments
        after --, which release.py hands to cosign rather than its parser."""
        found = {(call["where"].split()[0], call["command"]) for call in self.calls}
        self.assertLessEqual({(CI.name, "record"), (CI.name, "verify"), (CI.name, "files"),
                              ("eng/check-release.sh", "branch"), ("eng/check-release.sh", "verify")}, found)
        for call in self.calls:
            with self.subTest(call["where"]):
                code, ran, args, identity = self.parse(call)
                self.assertEqual(code, 0, call["where"])
                self.assertEqual((args.command, ran), (call["command"], None if call["command"] == "branch" else
                                                       call["command"]))
                words = call["words"][:call["words"].index("--")] if "--" in call["words"] else call["words"]
                for word in words:
                    if word.startswith("--"):
                        self.assertIn(word.split("=", 1)[0][2:].replace("-", "_"), vars(args),
                                      f"{call['where']}: {word} is not an option of release.py {call['command']}")
                if call["command"] == "verify":
                    self.assertTrue(identity and identity[0].startswith("--certificate-"),
                                    f"{call['where']}: no cosign identity after --: {identity}")
                else:
                    self.assertNotIn("--", call["words"], f"{call['where']}: release.py {call['command']} would drop "
                                                          "the arguments after --")

    def test_the_release_job_s_calls_name_only_variables_their_step_sets(self):
        """A variable the release job's release.py calls name is GitHub's own (GITHUB_*, RUNNER_*) or set in the
        step's, the job's or the workflow's env."""
        for call in self.calls:
            if call["defined"] is None:
                continue
            for name in call["variables"]:
                with self.subTest(call["where"], variable=name):
                    self.assertTrue(name.startswith(("GITHUB_", "RUNNER_")) or name in call["defined"],
                                    f"{call['where']}: ${name} is not set for the step")

    def test_the_release_job_checks_and_publishes_the_record_it_writes_from_the_folders_it_downloads(self):
        """record writes <dist>/release-record.json (no --out); the job signs it into <dist>/release-record.json.
        cosign.bundle, and verify and files read those, verify against the same dist folder, commit, run and attempt.
        Each folder record reads holds exactly the downloads it needs when the record step runs (eng/ci-record.py
        download_folders over the steps before it): dist the signed-* files, downloaded straight into it, and the others
        what the place step moves there. Each option given another option's folder is a wrong handoff. Where the place
        step is checked, moved or broken: test-ci-record."""
        ci = self.ci_calls()
        record, verify, files = ci["record"], ci["verify"], ci["files"]
        self.assertIsNone(record.out)
        written, bundle = str(Path(record.dist) / release.RECORD), str(Path(record.dist) / release.BUNDLE)
        self.assertEqual((verify.record, verify.bundle, verify.dist, files.record),
                         (written, bundle, record.dist, written))
        self.assertEqual((verify.commit, verify.run, verify.attempt), (record.commit, record.run, record.attempt))
        job = self.workflow["jobs"]["release"]
        steps = job["steps"]
        signing = [step["run"] for step in steps if "release.py record" in step.get("run", "")]
        self.assertEqual(len(signing), 1)
        self.assertRegex(signing[0], rf"cosign sign-blob\b[^\n]*--bundle {re.escape(bundle)} {re.escape(written)}\n")
        before = steps[:next(at for at, step in enumerate(steps) if "release.py record" in step.get("run", ""))]
        folders = self.download_folders(before, job.get("env"))
        sources = {"dist": {"signed-*"}, "coverage": {"coverage-json-*"}, "evidence": {"evidence-*", "hardware-tests-*"},
                   "plan": {"ci-plan-*"}, "diagnostics": {"diagnostics-{macos,linux,windows}"}}

        def given(args):
            return {option: {pattern for pattern, folder in folders.items() if folder == getattr(args, option)}
                    for option in sources}

        self.assertEqual(given(record), sources)
        for option in sources:
            for other in sorted(set(sources) - {option}):
                with self.subTest(option=option, given=other):
                    wrong = argparse.Namespace(**{**vars(record), option: getattr(record, other)})
                    self.assertNotEqual(given(wrong)[option], sources[option])

    download_folders = staticmethod(release.test_ledger.ci_record.download_folders)

    def test_check_release_verifies_the_record_and_bundle_it_downloads(self):
        """eng/check-release.sh's verify reads the published release-record.json and its bundle (release.py RECORD,
        BUNDLE) from the folder it downloads the release into, $WORK/assets."""
        verify = [self.parse(call)[2] for call in self.calls
                  if call["defined"] is None and call["command"] == "verify"]
        self.assertEqual(len(verify), 1)
        self.assertEqual((verify[0].record, verify[0].bundle, verify[0].dist),
                         (release.RECORD, release.BUNDLE, f"{CALL_VARIABLES['WORK']}/assets"))


LINUX_ONLY = TABS.replace("systems: [macOS, Windows, Linux]", "systems: [Linux]")
# The agreed evidence of #410's approved exception, as its finishing pull request names it, and that file in CI's run.
EXCEPTION_EVIDENCE = (f"Evidence: #410 run 51200000007 attempt 1 file evidence-rust-linux-arm64/rust-coverage-linux-arm64.json "
                      f"sha256:{'7' * 64}")
EXCEPTION_FILE = ("evidence-rust-linux-arm64", "rust-coverage-linux-arm64.json", 51200000007)
KEEP_BODY = """Keep the scroll position

Work:
- #420 completes

Impact: Each tab reopens where it was scrolled to.
Verification: ScrollTests on Linux.
"""


class BuildLog(unittest.TestCase):
    """This build's own diagnostic is published for the build log, under its existing names and record entry, only when
    its sidecar proves it is a standalone diagnostic of the build that made it; anything else stays out, with the
    reason. A system whose recording the plan requires and the release does not publish fails it."""
    PROOF = (51100000777, 3, "f" * 40)

    def run_release(self, change=None, github_change=lambda github: None, **fields):
        """(exit code, output, record, release commit) of fast's first Alpha; `change(evidence, commit)` alters the
        evidence first, reading the History's repository as the release does."""
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            evidence.build_log_fields = fields
            github = alpha(history, *tabs())
            commit = history.tip("fast")
            if change:
                with history.published():
                    change(evidence, commit)
            github_change(github)
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
        return code, out, document, commit

    def reused_linux(self, evidence, commit, restore=True, **recording):
        """A plan that reused gpu-linux from PROOF: its hardware results restored from it, and its diagnostics-linux
        recording as `recording` makes it (build_log), with the plan's restore entry for it unless `restore` is off."""
        run, attempt, sha = self.PROOF
        evidence.plan({"gpu-linux": {"scheduled": False, "hit": {"run_id": str(run), "attempt": str(attempt), "sha": sha}}},
                      [restored_entry("gpu-linux", f"hardware-tests-linux-x64-{attempt}", self.PROOF)]
                      + ([restored_entry("gpu-linux", "diagnostics-linux", self.PROOF)] if restore else []))
        hardware_run(evidence, origin=self.PROOF)
        evidence.build_log(commit, os_name="linux", **recording)

    def proof_attempt(self, github):
        run, attempt, sha = self.PROOF
        github.attempts[(run, attempt)] = sha

    def test_a_standalone_diagnostic_of_this_build_is_published(self):
        code, out, document, commit = self.run_release()
        self.assertEqual(code, 0, out)
        self.assertEqual([(entry["asset"], entry["features"], entry["source"]["head"], entry["origin"])
                          for entry in document["recordings"] if not entry["features"]],
                         [("diagnostics-macos.mp4", [], commit, {"run": RUN, "attempt": ATTEMPT, "sha": commit})])

    def test_a_reused_gpu_unit_s_recording_restored_from_its_proof_is_published_with_its_origin(self):
        """For reused GPU evidence, the release takes the copy its plan restored from the proof, as it takes the unit's
        hardware results: its origin.json names exactly the proof's run, attempt and commit, and the record names that
        origin. The recording is the proof's, made on the proof's commit, never a new run."""
        run, attempt, sha = self.PROOF
        code, out, document, _ = self.run_release(
            lambda e, commit: self.reused_linux(e, commit, origin=self.PROOF), self.proof_attempt)
        self.assertEqual(code, 0, out)
        (entry,) = [entry for entry in document["recordings"] if entry["os"] == "linux" and not entry["features"]]
        self.assertEqual((entry["asset"], entry["source"], entry["origin"]),
                         ("diagnostics-linux.mp4", {"run": run, "attempt": attempt, "head": sha},
                          {"run": run, "attempt": attempt, "sha": sha}))
        self.assertEqual((entry["sidecar"]["asset"], entry["log"]["asset"]), ("diagnostics-linux.json", "diagnostics-linux.txt"))

    def test_a_reused_gpu_unit_s_recording_without_its_proof_s_origin_fails(self):
        """A recording of another commit is published only as the copy the plan restored: a mismatched or absent
        origin.json, no restore entry for it, or a sidecar of another run or attempt than its origin fails the release,
        and nothing is written."""
        run, attempt, sha = self.PROOF
        missing = (f"gpu-linux was reused from run {run} attempt {attempt}, but the release publishes no diagnostics "
                   "recording of it for linux. Never publish without the required Diagnostics results.")
        expected = {"run": run, "attempt": attempt, "sha": sha}
        for name, recording, restore, wanted in (
                ("another commit in its origin", {"made": self.PROOF, "origin": (run, attempt, "e" * 40)}, True,
                 f"diagnostics-linux names {{'run': {run}, 'attempt': {attempt}, 'sha': '{'e' * 40}'}}, not the run, "
                 f"attempt and commit the plan restored diagnostics-linux from ({expected})."),
                ("another attempt in its origin", {"made": self.PROOF, "origin": (run, 1, sha)}, True,
                 f"diagnostics-linux names {{'run': {run}, 'attempt': 1, 'sha': '{sha}'}}, not the run"),
                ("no origin", {"made": self.PROOF}, True,
                 f"diagnostics-linux names no origin, not the run, attempt and commit the plan restored diagnostics-linux "
                 f"from ({expected})."),
                ("no restore entry", {"origin": self.PROOF}, False,
                 f"diagnostics-linux.json: not published as this build's diagnostic, because gpu-linux was reused from run "
                 f"{run} attempt {attempt}, and no copy of diagnostics-linux the plan restored from that proof is among "
                 "the evidence"),
                ("a sidecar of another attempt", {"made": (run, 1, sha), "origin": self.PROOF}, True,
                 f"diagnostics-linux.json names run {run} attempt 1 as its own, but it comes from run {run} attempt "
                 f"{attempt}.")):
            with self.subTest(name):
                code, out, document, _ = self.run_release(
                    lambda e, commit: self.reused_linux(e, commit, restore, **recording), self.proof_attempt)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIn(f"PROBLEM {missing}", out)
                self.assertIsNone(document, "nothing is written")

    def test_a_required_system_without_its_recording_fails_the_release(self):
        """Each system whose recording the plan requires, because it ran or reused the unit that makes it, must be in
        the record: missing, or refused (here, a copy carrying an origin.json from a unit that ran here), it fails the
        release, and nothing is written."""
        run, attempt, sha = self.PROOF
        hit = {"run_id": str(run), "attempt": str(attempt), "sha": sha}

        def no_recording(units, restore=()):
            def change(evidence, commit):
                evidence.unit_recordings = False
                evidence.plan(units, restore)
                hardware_run(evidence, origin=None if units["gpu-linux"]["scheduled"] else self.PROOF)
            return change
        for name, change, wanted in (
                ("ran here, none", no_recording({"gpu-linux": RAN_HERE}),
                 "PROBLEM gpu-linux ran here, but the release publishes no diagnostics recording of it for linux."),
                ("reused, none restored",
                 no_recording({"gpu-linux": {"scheduled": False, "hit": hit}},
                              [restored_entry("gpu-linux", f"hardware-tests-linux-x64-{attempt}", self.PROOF)]),
                 f"PROBLEM gpu-linux was reused from run {run} attempt {attempt}, but the release publishes no "
                 "diagnostics recording of it for linux."),
                ("ran here, a restored copy",
                 lambda e, commit: (e.plan({"gpu-linux": RAN_HERE}), hardware_run(e),
                                    e.build_log(commit, os_name="linux", origin=self.PROOF)),
                 "NOTE diagnostics-linux.json: not published as this build's diagnostic, because diagnostics-linux "
                 "carries an origin.json, but its unit gpu-linux ran in this run.")):
            with self.subTest(name):
                code, out, document, _ = self.run_release(change, self.proof_attempt)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIn("PROBLEM gpu-linux", out)
                self.assertIsNone(document, "nothing is written")

    def test_anything_else_is_not_published(self):
        for name, fields, why in (
                ("a pending Feature recording", {"features": [410], "script": "diagnostics/restore-tabs.yaml"},
                 "it is a pending recording of Feature [410], which packaging never publishes"),
                ("another script", {"script": "diagnostics/restore-tabs.yaml"},
                 "its script 'diagnostics/restore-tabs.yaml' is not diagnostics/graphics-crash.yaml, the script "
                 "diagnostics/this-build names"),
                ("another blob", {"script_blob": "0" * 40}, "its script's blob '" + "0" * 40 + "' is not "
                 "diagnostics/graphics-crash.yaml's at"),
                ("another build", {"head_sha": "c" * 40},
                 f"it is a recording of '{'c' * 40}', not of this build's commit"),
                ("another video", {"recording_sha256": "f" * 64},
                 "diagnostics-macos.mp4 has sha256:")):
            with self.subTest(name):
                code, out, document, _ = self.run_release(**fields)
                self.assertIn(f"NOTE diagnostics-macos.json: not published as this build's diagnostic, because {why}", out)
                # macOS's recording is required on every release, so leaving it out fails the release.
                self.assertEqual(code, 1, out)
                self.assertIn(f"PROBLEM {MACOS_RECORDING} ran here, but the release publishes no diagnostics recording of "
                              "it for macos.", out)
                self.assertIsNone(document, "nothing is written")


    def test_a_published_diagnostic_lists_its_sidecar_and_result_log_by_hash(self):
        """Revision 118: "Verify every listed supporting file by its hash". The sidecar and the result log the release
        publishes beside the video are in its entry, so the signed record and verify cover them."""
        code, out, document, _ = self.run_release()
        self.assertEqual(code, 0, out)
        entry = next(entry for entry in document["recordings"] if not entry["features"])
        self.assertEqual((entry["sidecar"]["asset"], entry["log"]["asset"]), ("diagnostics-macos.json", "diagnostics-macos.txt"))
        self.assertEqual(entry["log"]["sha256"], hashlib.sha256(b"RESULT: PASS\n").hexdigest())
        self.assertRegex(entry["sidecar"]["sha256"], r"^[0-9a-f]{64}$")

    def test_a_published_diagnostic_without_its_result_log_fails(self):
        """"Never publish an incomplete release. This includes ... required Diagnostics results": a standalone
        diagnostic whose diagnostics-<os>.txt is missing fails the release, and no record is written."""
        code, out, document, _ = self.run_release(log=None)
        self.assertEqual(code, 1, out)
        self.assertIn("PROBLEM diagnostics-macos.txt (the result of this build's macos diagnostic) is not in", out)
        self.assertIsNone(document, "nothing is written")

    def test_a_diagnostic_that_is_not_published_needs_no_result_log(self):
        """A pending Feature recording of a system the plan does not require is left out, without its result log."""
        code, out, document, _ = self.run_release(lambda e, commit: e.build_log(
            commit, os_name="linux", log=None, features=[410], script="diagnostics/restore-tabs.yaml"))
        self.assertEqual(code, 0, out)
        self.assertIn("NOTE diagnostics-linux.json: not published as this build's diagnostic, because it is a pending "
                      "recording of Feature [410]", out)
        self.assertNotIn("diagnostics-linux.txt", out)
        self.assertNotIn("diagnostics-linux.mp4", [entry["asset"] for entry in document["recordings"]])

    def test_a_sidecar_with_a_field_the_writer_does_not_write_fails_the_release(self):
        """The release publishes a sidecar's bytes unchanged ("Only information approved for publication reaches the
        user's browser"), so build_log refuses one carrying a field eng/write-diagnostics-sidecar.sh does not write,
        through the check ci.yml runs (eng/check-recording.py check_sidecar), and nothing is written."""
        code, out, document, _ = self.run_release(token="secret")
        self.assertEqual(code, 1, out)
        self.assertIn("PROBLEM diagnostics-macos.json is not a sidecar eng/write-diagnostics-sidecar.sh writes: it has "
                      "the field 'token', which eng/write-diagnostics-sidecar.sh does not write. The release publishes a "
                      "recording's sidecar unchanged, so it publishes none that is not.", out)
        self.assertIsNone(document, "nothing is written")

    def test_a_sidecar_naming_a_field_twice_fails_the_release(self):
        """build_log publishes the sidecar file's bytes, so it parses those bytes strictly (eng/check-recording.py
        parse_sidecar): a script named twice, whose last value is valid, is refused, and nothing is written."""
        def repeat(evidence, commit):
            evidence.build_log(commit)
            path = evidence.dist / "diagnostics-macos.json"
            path.write_bytes(script_named_twice(path.read_bytes()))
        code, out, document, _ = self.run_release(repeat)
        self.assertEqual(code, 1, out)
        self.assertIn("PROBLEM diagnostics-macos.json names the field 'script' more than once. The release publishes a "
                      "recording's sidecar unchanged, so it publishes none that is not.", out)
        self.assertNotIn("SECRET-TOKEN", out)
        self.assertIsNone(document, "nothing is written")


class UatRecordings(unittest.TestCase):
    """Each delivered Feature's approved UAT take on every system it supports must still be on GitHub and be exactly
    the approved file, and is published from its artifact under diagnostics-<os>-<12 hex>; any other case fails the
    release. Never replaced by a fresh take or an earlier one."""

    def run_release(self, change=None, nodes=None):
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            github = alpha(history, *(nodes or tabs()))
            if change:
                change(github, history)
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            dist = sorted(path.name for path in evidence.dist.iterdir())
        return code, out, document, dist, github

    def test_approved_takes_are_verified_and_published_with_their_sidecars(self):
        code, out, document, dist, github = self.run_release()
        self.assertEqual(code, 0, out)
        self.assertEqual(sorted(github.downloaded), [UAT_RUN * 10 + n for n in range(3)], "each take's artifact is read")
        digests = {take["os"]: take["recording_sha256"][:12] for take in github.recorded[github.uat_head]}
        self.assertEqual([name for name in dist if name.startswith("diagnostics-")], sorted(
            ["diagnostics-macos.json", "diagnostics-macos.mp4", "diagnostics-macos.txt"]
            + [f"diagnostics-{system}-{digests[system]}.{kind}" for system in digests for kind in ("json", "mp4")]))
        self.assertEqual({key for entry in document["recordings"] if entry["features"] for key in entry},
                         {"os", "asset", "sha256", "features", "source", "sidecar"},
                         "the existing entry shape, with the published sidecar added by hash")
        artifact_sidecars = {json.loads(content)["recording_sha256"]: content for members in github.zips.values()
                             for name, content in members.items() if name.endswith(".json")}
        for entry in (entry for entry in document["recordings"] if entry["features"]):
            with self.subTest(entry["asset"]):
                self.assertEqual(entry["sidecar"], {"asset": entry["asset"][:-len(".mp4")] + ".json",
                                                    "sha256": hashlib.sha256(artifact_sidecars[entry["sha256"]]).hexdigest()},
                                 "the published sidecar, by the hash of its bytes as the approved take's artifact holds them")

    def test_an_expired_approved_take_fails_naming_the_feature_system_and_hash(self):
        def expire(github, history):
            for entry in github.artifacts[UAT_RUN]:
                entry["expired"] = entry["name"] == "diagnostics-windows"
        code, out, document, _, _ = self.run_release(expire)
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"PROBLEM Feature #410's approved Windows recording sha256:[0-9a-f]{64} \(run 51200000100 "
                              r"attempt 1\) is no longer on GitHub: run 51200000100 has no live diagnostics-windows artifact "
                              r"holding it \(expired or missing\)\. Rerun the script and get the replacement approved")
        self.assertIsNone(document, "nothing is written")

    def test_a_take_of_another_attempt_is_not_the_approved_one(self):
        def other_attempt(github, history):
            sidecar = json.loads(github.zips[UAT_RUN * 10]["diagnostics-macos.json"])
            github.zips[UAT_RUN * 10]["diagnostics-macos.json"] = json.dumps(dict(sidecar, run_attempt=2)).encode()
        code, out, document, _, _ = self.run_release(other_attempt)
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"Feature #410's approved macOS recording sha256:[0-9a-f]{64} \(run 51200000100 attempt 1\) "
                              r"is no longer on GitHub")

    def test_a_video_that_is_not_the_approved_one_fails(self):
        def swap(github, history):
            github.zips[UAT_RUN * 10 + 2]["diagnostics-linux.mp4"] = b"another video"
        code, out, document, _, _ = self.run_release(swap)
        self.assertEqual(code, 1, out)
        self.assertIn(f"the video in artifact {UAT_RUN * 10 + 2} has sha256:{hashlib.sha256(b'another video').hexdigest()}, "
                      "not the approved hash. Never release with a recording that is not the approved one.", out)
        self.assertRegex(out, r"Feature #410's approved Linux recording sha256:[0-9a-f]{64}")
        self.assertIsNone(document)

    def test_an_artifact_without_the_video_fails(self):
        def drop(github, history):
            del github.zips[UAT_RUN * 10 + 1]["diagnostics-windows.mp4"]
        code, out, document, _, _ = self.run_release(drop)
        self.assertEqual(code, 1, out)
        self.assertIn(f"artifact {UAT_RUN * 10 + 1} holds its sidecar but not its video.", out)

    def test_an_approved_take_whose_sidecar_the_writer_does_not_write_fails(self):
        """verify_take refuses an approved take whose sidecar carries a field eng/write-diagnostics-sidecar.sh does not
        write (eng/check-recording.py check_sidecar): the release fails, and neither the take nor its sidecar is put in
        the dist folder."""
        def extra(github, history):
            sidecar = json.loads(github.zips[UAT_RUN * 10 + 2]["diagnostics-linux.json"])
            github.zips[UAT_RUN * 10 + 2]["diagnostics-linux.json"] = json.dumps(dict(sidecar, token="secret")).encode()
        code, out, document, dist, _ = self.run_release(extra)
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"PROBLEM Feature #410's approved Linux recording sha256:[0-9a-f]{64} \(run 51200000100 "
                              rf"attempt 1\): diagnostics-linux\.json in artifact {UAT_RUN * 10 + 2} is not a sidecar "
                              r"eng/write-diagnostics-sidecar\.sh writes: it has the field 'token', which "
                              r"eng/write-diagnostics-sidecar\.sh does not write\.")
        self.assertEqual([name for name in dist if name.startswith("diagnostics-linux-")], [])
        self.assertIsNone(document, "nothing is written")

    def test_publish_take_writes_only_a_sidecar_the_writer_writes(self):
        """publish_take writes the sidecar's bytes unchanged, so it checks those bytes (eng/check-recording.py
        check_sidecar): a sidecar as eng/write-diagnostics-sidecar.sh writes it is published byte for byte; one with a
        field the writer does not write is refused, and neither it nor its video is written."""
        video = b"take of #410 on linux"
        digest = hashlib.sha256(video).hexdigest()
        take = {"artifact_os": "linux", "recording_sha256": digest, "run_id": UAT_RUN, "run_attempt": 1}
        written = {"os": "linux", "rid": "linux-x64", "script": "diagnostics/restore-tabs.yaml", "script_blob": "0" * 40,
                   "features": [410], "version": "0.2.104-internal+abc1234", "run_id": UAT_RUN, "run_attempt": 1,
                   "event": "pull_request", "head_sha": "a" * 40, "checkout_sha": "b" * 40, "recording_sha256": digest,
                   "result": "PASS"}
        stem = release.UAT_ASSET.format(os="linux", short=digest[:12])
        for name, sidecar, refused in (("the writer's fields", written, None),
                                       ("an extra field", dict(written, token="secret"),
                                        "it has the field 'token', which eng/write-diagnostics-sidecar.sh does not write")):
            with self.subTest(name), tempfile.TemporaryDirectory() as dist:
                content, findings = json.dumps(sidecar).encode(), release.Findings()
                entry = release.publish_take(take, video, content, sidecar, dist, findings)
                if refused is None:
                    self.assertEqual(findings.problems, [])
                    self.assertEqual((entry["asset"], (Path(dist) / f"{stem}.json").read_bytes()), (f"{stem}.mp4", content))
                else:
                    self.assertIsNone(entry)
                    self.assertEqual(len(findings.problems), 1)
                    self.assertIn(f"the sidecar of recording sha256:{digest} is not a sidecar "
                                  f"eng/write-diagnostics-sidecar.sh writes: {refused}", findings.problems[0])
                    self.assertEqual(sorted(Path(dist).iterdir()), [], "nothing is written")

    def test_an_approved_take_whose_sidecar_names_a_field_twice_fails(self):
        """verify_take parses the artifact's sidecar bytes strictly (eng/check-recording.py parse_sidecar), the bytes it
        hands on to be published: a script named twice, whose last value is valid, fails the release, and neither the
        take nor its sidecar is put in the dist folder."""
        def repeat(github, history):
            members = github.zips[UAT_RUN * 10 + 2]
            members["diagnostics-linux.json"] = script_named_twice(members["diagnostics-linux.json"])
        code, out, document, dist, _ = self.run_release(repeat)
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"PROBLEM Feature #410's approved Linux recording sha256:[0-9a-f]{64} \(run 51200000100 "
                              rf"attempt 1\): diagnostics-linux\.json in artifact {UAT_RUN * 10 + 2} names the field "
                              r"'script' more than once\.")
        self.assertNotIn("SECRET-TOKEN", out)
        self.assertEqual([name for name in dist if name.startswith("diagnostics-linux-")], [])
        self.assertIsNone(document, "nothing is written")

    def publishable_take(self):
        """(take, video, sidecar): an approved take of #410 on Linux and its sidecar's fields."""
        video = b"take of #410 on linux"
        digest = hashlib.sha256(video).hexdigest()
        take = {"artifact_os": "linux", "recording_sha256": digest, "run_id": UAT_RUN, "run_attempt": 1}
        sidecar = {"os": "linux", "rid": "linux-x64", "script": "diagnostics/restore-tabs.yaml", "script_blob": "0" * 40,
                   "features": [410], "version": "0.2.104-internal+abc1234", "run_id": UAT_RUN, "run_attempt": 1,
                   "event": "pull_request", "head_sha": "a" * 40, "checkout_sha": "b" * 40, "recording_sha256": digest,
                   "result": "PASS"}
        return take, video, sidecar

    def test_publish_take_writes_no_sidecar_naming_a_field_twice(self):
        """publish_take parses the bytes it would write strictly (eng/check-recording.py parse_sidecar): a script named
        twice, whose last value is valid, is refused, and neither the sidecar nor its video is written."""
        take, video, sidecar = self.publishable_take()
        with tempfile.TemporaryDirectory() as dist:
            findings = release.Findings()
            entry = release.publish_take(take, video, script_named_twice(json.dumps(sidecar).encode()), sidecar, dist,
                                         findings)
            self.assertIsNone(entry)
            self.assertEqual(findings.problems, [
                f"the sidecar of recording sha256:{take['recording_sha256']} names the field 'script' more than once. "
                "The release publishes a recording's sidecar unchanged, so it publishes none that is not."])
            self.assertEqual(sorted(Path(dist).iterdir()), [], "nothing is written")

    def test_publish_take_publishes_the_writer_s_sidecar_byte_for_byte(self):
        """A sidecar eng/write-diagnostics-sidecar.sh writes passes the strict parse and is published byte for byte."""
        take, video, _ = self.publishable_take()
        with tempfile.TemporaryDirectory() as work:
            work = Path(work)
            repository = work / "repository"
            (repository / "diagnostics").mkdir(parents=True)
            (repository / "diagnostics" / "restore-tabs.yaml").write_text("features: [410]\n")
            for arguments in (("init", "--quiet"), ("config", "user.email", "test@example.invalid"),
                              ("config", "user.name", "test"), ("config", "commit.gpgsign", "false"),
                              ("commit", "--quiet", "--allow-empty", "-m", "base")):
                subprocess.run(["git", "-C", str(repository), *arguments], capture_output=True, check=True)
            (work / "layout" / "versions" / "0.2.104-internal+abc1234").mkdir(parents=True)
            (work / "recording.mp4").write_bytes(video)
            environment = {name: value for name, value in os.environ.items() if not name.startswith("GITHUB_")}
            run = subprocess.run(["bash", str(HERE.parent / "write-diagnostics-sidecar.sh"), str(work / "sidecar.json"),
                                  "linux", "linux-x64", str(repository), "diagnostics/restore-tabs.yaml",
                                  str(work / "layout"), str(work / "recording.mp4"), "PASS"],
                                 capture_output=True, text=True, check=False,
                                 env={**environment, "GITHUB_RUN_ID": str(UAT_RUN), "GITHUB_RUN_ATTEMPT": "1",
                                      "GITHUB_EVENT_NAME": "push"})
            self.assertEqual(run.returncode, 0, run.stderr)
            content = (work / "sidecar.json").read_bytes()
            dist, findings = work / "dist", release.Findings()
            dist.mkdir()
            entry = release.publish_take(take, video, content, json.loads(content), dist, findings)
            self.assertEqual(findings.problems, [])
            self.assertEqual(entry["asset"], f"{release.UAT_ASSET.format(os='linux', short=take['recording_sha256'][:12])}.mp4")
            self.assertEqual((dist / entry["asset"]).with_suffix(".json").read_bytes(), content, "published byte for byte")

    def test_a_missing_or_rejected_take_fails(self):
        def missing(github, history):
            github.recorded[github.uat_head] = [take for take in github.recorded[github.uat_head] if take["os"] != "windows"]

        def rejected(github, history):
            github.decide(410, next(take["recording_sha256"] for take in github.recorded[github.uat_head]
                                    if take["os"] == "linux"), "rejected", reason="the third tab is missing")
        for change, wanted in ((missing, "#410: UAT needs a Windows recording of this change."),
                               (rejected, "UAT rejected the Linux recording sha256:")):
            with self.subTest(wanted):
                code, out, document, _, _ = self.run_release(change)
                self.assertEqual(code, 1, out)
                self.assertIn(f"PROBLEM The release cannot verify Feature #410's approved UAT recordings: ", out)
                self.assertIn(wanted, out)

    def test_only_the_declared_script_s_take_is_the_feature_s_uat(self):
        """#410 declares diagnostics/restore-tabs.yaml; another script that also names #410 is never its UAT. (2a) That
        script's approved take alone does not satisfy #410 on macOS; (2b) a newer unapproved take of it beside the
        declared script's approved take still passes; (2c) a newer unapproved take of the declared script fails though
        the other script's take is approved. (1) Another Feature's script in a newer run changes nothing for #410."""
        extra = "diagnostics/tabs-extra.yaml"

        def other_script_only(github, history):
            for take in github.recorded[github.uat_head]:
                if take["os"] == "macos":
                    take["script"] = extra

        def other_unapproved(github, history):
            github.record(github.uat_head, 410, digest="e" * 64, os_name="macos", run=UAT_RUN + 1, script=extra)

        def declared_unapproved(github, history):
            github.decide(410, github.record(github.uat_head, 410, digest="f" * 64, os_name="macos", run=UAT_RUN + 1,
                                             script=extra))
            github.record(github.uat_head, 410, digest="e" * 64, os_name="macos", run=UAT_RUN + 2)

        def another_feature(github, history):
            github.record(github.uat_head, 999, digest="9" * 64, os_name="macos", run=UAT_RUN + 1,
                          script="diagnostics/keep-scroll.yaml")
        code, out, document, _, _ = self.run_release(other_script_only)
        self.assertEqual(code, 1, "(2a)")
        self.assertIn("The release cannot verify Feature #410's approved UAT recordings: #410: UAT needs a macOS "
                      "recording of this change. Run diagnostics/restore-tabs.yaml on macOS", out)
        code, out, document, _, _ = self.run_release(other_unapproved)
        self.assertEqual(code, 0, out)
        self.assertEqual(sorted(entry["source"]["run"] for entry in document["recordings"] if entry["features"]),
                         [UAT_RUN] * 3, "(2b) the declared script's approved takes")
        code, out, _, _, _ = self.run_release(declared_unapproved)
        self.assertEqual(code, 1, "(2c)")
        self.assertIn(f"approve the macOS recording sha256:{'e' * 12}… (macOS, run {UAT_RUN + 2})", out)
        code, out, _, _, _ = self.run_release(another_feature)
        self.assertEqual(code, 0, f"(1) {out}")

    def release_and_work_check(self, change=None, nodes=None):
        """The release and work-check on one fixture (fast's Alpha delivering #410, `change(github, history)` applied):
        (release exit code, its output, #410's published take per system or None, work-check's UAT problems for #410 on
        its finishing pull request #482, the takes work-check chose per system)."""
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            github = alpha(history, *(nodes or tabs()))
            if change:
                change(github, history)
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            feature = github.issue(410)
            block = workitem.read_block(feature)
            with history.published():
                problems = validate.check_uat(github, feature, block, github.uat_head, 482)
                chosen = validate.current_recordings(github, feature, github.uat_head, 482,
                                                     (block.get("demonstration") or {}).get("script"))
        published = {entry["os"]: entry["sha256"] for entry in document["recordings"] if 410 in entry["features"]} \
            if code == 0 else None
        return code, out, published, problems, chosen

    def assert_they_agree(self, code, out, published, problems, chosen):
        """Both refuse, the release with each of work-check's problems, or both pass with the same take per system."""
        self.assertEqual(code == 0, problems == [], f"release {code}, work-check {problems}: {out}")
        if problems:
            for problem in problems:
                self.assertIn(f"The release cannot verify Feature #410's approved UAT recordings: {problem}", out)
        else:
            self.assertEqual(published, {system: take["recording_sha256"] for system, take in chosen.items()})

    @staticmethod
    def beside(first, digest, script="diagnostics/restore-tabs.yaml", approve=True):
        """A change adding a macOS take of #410 in the approved take's own upload (run UAT_RUN, attempt 1: a second
        numbered folder of it), listed before that take when `first`; its script missing when script is KeyError."""
        def change(github, history):
            recorded = github.recorded[github.uat_head]
            made = github.record(github.uat_head, 410, digest=digest, os_name="macos", run=UAT_RUN, script=script)
            if approve:
                github.decide(410, made)
            added = recorded.pop()
            if script is KeyError:
                del added["script"]
            recorded.insert(next(i for i, take in enumerate(recorded) if take["os"] == "macos") if first else len(recorded),
                            added)
        return change

    def test_missing_or_ambiguous_identity_refuses_the_release_as_work_check_does(self):
        """Items 1 to 3 on macOS, each in both folder orders, and an older approved take with a newer take naming #410
        but no script: the release refuses, with work-check's own problem, and never publishes the older approval."""
        ambiguous = (f"#410: the current macOS recording attempt of this change (macOS, run {UAT_RUN}) cannot be "
                     f"identified (2 recording attempts of run {UAT_RUN} uploaded at ")
        cases = []
        for first in (True, False):
            for name, script in (("missing", KeyError), ("null", None), ("empty", ""), ("spaces", "  ")):
                cases.append((f"no script ({name}), first {first}", self.beside(first, "e" * 64, script), None, ambiguous))
            cases.append((f"two declared takes, first {first}", self.beside(first, "f" * 64), None, ambiguous))
        for name, plan in (("missing", ""), ("empty", '  script: ""\n')):
            feature = approved(node(410, "Feature", TABS.replace("  script: diagnostics/restore-tabs.yaml\n", plan),
                                    title="Restore all browser tabs", children=[(411, "Task")], work_approval="Approved"))
            cases.append((f"plan script {name}", None, (feature, tabs()[1]), "#410: its demonstration names no script"))

        def newer_without_script(github, history):
            github.decide(410, github.record(github.uat_head, 410, digest="e" * 64, os_name="macos", run=UAT_RUN + 1,
                                             script=""))
        cases.append(("newer take without a script", newer_without_script, None,
                      f"#410: the current macOS recording attempt of this change (macOS, run {UAT_RUN + 1}) cannot be "
                      "identified (its sidecar names Feature #410 but no script"))
        for name, change, nodes, wanted in cases:
            with self.subTest(name):
                code, out, published, problems, chosen = self.release_and_work_check(change, nodes)
                self.assertEqual(code, 1, out)
                self.assertTrue(any(problem.startswith(wanted) for problem in problems), problems)
                self.assert_they_agree(code, out, published, problems, chosen)

    def test_one_declared_take_among_unrelated_scripts_is_published_as_work_check_chose_it(self):
        """In the approved take's upload, another Feature's script and another script naming #410 sit before or after it:
        both pass, and the release publishes exactly the takes work-check chose."""
        def unrelated(first):
            def change(github, history):
                recorded = github.recorded[github.uat_head]
                for feature, digest, script in ((999, "1" * 64, "diagnostics/keep-scroll.yaml"),
                                                (410, "2" * 64, "diagnostics/tabs-extra.yaml")):
                    github.record(github.uat_head, feature, digest=digest, os_name="macos", run=UAT_RUN, script=script)
                    if first:
                        recorded.insert(next(i for i, take in enumerate(recorded) if take["os"] == "macos"),
                                        recorded.pop())
            return change
        for first in (True, False):
            with self.subTest(first=first):
                code, out, published, problems, chosen = self.release_and_work_check(unrelated(first))
                self.assertEqual(code, 0, out)
                self.assertEqual(sorted(published), ["linux", "macos", "windows"])
                self.assert_they_agree(code, out, published, problems, chosen)

    def exception_release(self, evidence_line, files):
        """fast's Alpha delivering #410 with an approved exception (test_validate.EXCEPTION): its finishing pull request
        #482 names its agreed evidence with `evidence_line` (none when None), and CI's live artifacts hold `files`
        {(artifact, path, run): sha256} (FakeGitHub.evidence_file)."""
        feature = approved(node(410, "Feature", test_validate.EXCEPTION, title="Restore all browser tabs",
                                children=[(411, "Task")], work_approval="Approved"))
        task = approved(node(411, "Task", TASK, title="Save the tab order", parent=(410, "Feature"), work_approval="Approved"))
        body = FEATURE_BODY.replace("Impact:", f"{evidence_line}\n\nImpact:") if evidence_line else FEATURE_BODY
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            history.git("tag", "0.2.100-internal", history.base)
            test_validate.working_with(history, merged(470, TASK_BODY), merged(482, body))
            history.merge("fast", history.tip("working"), merged(500, "Promote working to fast", base="fast"))
            github = release_github(history, feature, task)
            github.evidence_files = files
            return record(history, github, "fast", "0.2.104-internal", evidence)

    def test_an_approved_exception_whose_evidence_still_matches_passes(self):
        code, out, document = self.exception_release(EXCEPTION_EVIDENCE, {EXCEPTION_FILE: "7" * 64})
        self.assertEqual(code, 0, out)
        self.assertEqual([entry["issue"] for entry in document["delivered"]], [410])
        self.assertIn("NOTE #410: its UAT is an approved exception, whose agreed evidence still matches; the release "
                      "publishes no recording for it.", out)
        self.assertEqual([entry for entry in document["recordings"] if entry["features"]], [],
                         "no take: only this build's diagnostic")

    def test_an_approved_exception_whose_evidence_is_gone_changed_or_unnamed_fails(self):
        for name, line, files, wanted in (
                ("gone", EXCEPTION_EVIDENCE, {},
                 "#410: the agreed evidence evidence-rust-linux-arm64/rust-coverage-linux-arm64.json (run 51200000007, attempt "
                 "1) cannot be used: run 51200000007 has no live artifact evidence-rust-linux-arm64."),
                ("changed", EXCEPTION_EVIDENCE, {EXCEPTION_FILE: "8" * 64},
                 f"#410: evidence-rust-linux-arm64/rust-coverage-linux-arm64.json in run 51200000007 has sha256:{'8' * 12}…, "
                 f"not the named sha256:{'7' * 12}…."),
                ("unnamed", None, {EXCEPTION_FILE: "7" * 64}, "#410: the approved exception needs its agreed evidence")):
            with self.subTest(name):
                code, out, document = self.exception_release(line, files)
                self.assertEqual(code, 1, out)
                self.assertIn(f"PROBLEM The release cannot verify Feature #410's approved exception: {wanted}", out)
                self.assertIsNone(document, "nothing is written")

    def test_a_later_unapproved_take_is_never_replaced_by_an_earlier_approved_one(self):
        """The newest take of the finishing pull request is current (work-check's rule); with no approval the release
        fails, and does not fall back to the approved earlier take."""
        def retake(github, history):
            github.record(github.uat_head, 410, digest="e" * 64, os_name="macos", run=UAT_RUN + 1)
        code, out, document, _, _ = self.run_release(retake)
        self.assertEqual(code, 1, out)
        self.assertIn(f"The release cannot verify Feature #410's approved UAT recordings: #410: UAT is waiting for a "
                      f"maintainer or administrator to approve the macOS recording sha256:{'e' * 12}… (macOS, run "
                      f"{UAT_RUN + 1})", out)

    def test_a_feature_without_its_finishing_pull_request_in_the_range_fails(self):
        with History() as history:
            github = release_github(history, *tabs())
            findings = release.Findings()
            published = release.uat_recordings(github, [{"type": "Feature", "issue": 410}], [], validate.Brought(),
                                               history.root, findings)
        self.assertEqual(published, [])
        self.assertEqual(findings.problems, ["#410: the release finds no pull request in its range that finished Feature "
                                             "#410, so it cannot find the recordings approved for it. Never release a "
                                             "Feature without its approved UAT recordings."])

    def test_two_features_each_need_their_own_approved_take(self):
        keep = approved(node(420, "Feature", LINUX_ONLY.replace("tabs-r", "keep-r"), title="Keep the scroll position",
                             work_approval="Approved"))

        def second(github, history, approve=True):
            history.git("checkout", "-q", "working")
            head = test_validate.working_with(history, merged(483, KEEP_BODY))[0]
            history.merge("fast", history.tip("working"), merged(501, "Promote working to fast", base="fast"))
            github.commits = history.commits
            uat(github, head, 420, ("linux",), run=UAT_RUN + 5, take="scroll take")
            if not approve:
                github.zips[(UAT_RUN + 5) * 10]["diagnostics-linux.mp4"] = b"not the scroll take"
        code, out, document, _, github = self.run_release(second, (*tabs(), keep))
        self.assertEqual(code, 0, out)
        self.assertEqual([entry["issue"] for entry in document["delivered"]], [410, 420])
        self.assertEqual(sorted((entry["features"], entry["source"]["run"]) for entry in document["recordings"]
                                if entry["os"] == "linux"), [([410], UAT_RUN), ([420], UAT_RUN + 5)],
                         "each Feature's own Linux take, under its own name")
        code, out, _, _, _ = self.run_release(lambda github, history: second(github, history, approve=False), (*tabs(), keep))
        self.assertEqual(code, 1, out)
        self.assertRegex(out, r"Feature #420's approved Linux recording sha256:[0-9a-f]{64} \(run 51200000105 attempt 1\): "
                              r"the video in artifact 512000001050 has sha256:")
        self.assertNotIn("Feature #410's approved", out, "#410's takes still verify")


class Branch(unittest.TestCase):
    """release.py branch <tag>: the one publishing branch whose release tag form the tag has, worked out by
    validate.release_branch (the rule work-check's release record check uses), which eng/check-release.sh reads."""

    def branch(self, tag):
        out = io.StringIO()
        return release.main(["branch", tag], out=out), out.getvalue()

    def test_each_channel_s_tag_names_its_branch(self):
        for tag, branch in (("0.2.104-internal", "fast"), ("0.2.104-pre-release", "dev"), ("0.2.104", "main")):
            with self.subTest(tag):
                self.assertEqual(self.branch(tag), (0, f"{branch}\n"))
                self.assertEqual(validate.release_branch(tag), (branch, None))

    def test_a_tag_of_no_branch_s_form_names_none_and_says_why(self):
        for tag in ("0.2.104-beta", "v0.2.104", "0.2.104-internal+abc1234", ""):
            with self.subTest(tag):
                code, out = self.branch(tag)
                self.assertEqual(code, 1)
                self.assertEqual(out, f"{validate.release_branch(tag)[1]}\n")
                self.assertIn("has no release tag form of fast, dev, main", out)

    def test_the_command_runs_as_check_release_runs_it(self):
        """eng/check-release.sh runs it with python3 -IB from anywhere, and reads the branch from its output."""
        script = Path(release.__file__).resolve()
        found = subprocess.run([sys.executable, "-IB", str(script), "branch", "0.2.104-pre-release"],
                               capture_output=True, text=True, cwd=tempfile.gettempdir())
        self.assertEqual((found.returncode, found.stdout), (0, "dev\n"), found.stderr)
        self.assertIn('release.py" branch "$TAG"', (workitem.ROOT / "eng" / "check-release.sh").read_text(encoding="utf-8"))


class SignedRecord:
    """A main release's record written into its dist folder and signed with a throwaway key in place of the workflow
    identity (nothing is uploaded to a transparency log): the record the release job checks (Verify) and the one
    eng/check-release.sh checks once it is published (CheckReleaseRecord)."""

    def setUp(self):
        if COSIGN is None:
            self.fail("cosign is not on PATH; the signature check cannot be tested without it")
        self.keys = Path(tempfile.mkdtemp())
        # cosign 3 signs through a signing config by default, which refuses --tlog-upload=false; the throwaway key signs
        # offline, with no signing config and no transparency log. cosign 2 has no such setting and signs as before, so
        # the same environment serves both (the variable, unlike the --use-signing-config flag, is no error to cosign 2).
        self.env = dict(os.environ, COSIGN_PASSWORD="", COSIGN_USE_SIGNING_CONFIG="false")
        subprocess.run([COSIGN, "generate-key-pair"], cwd=self.keys, env=self.env, check=True, capture_output=True)
        self.evidence = Evidence("0.1.1+abc1234")
        with History() as history:
            history.git("tag", "0.1.0", history.base)
            history.merge("main", history.head(history.tip("main"), "the installer fix"), merged(600, FIX_BODY, base="main"))
            code, out, _ = record(history, release_github(history, fix()), "main", "0.1.1", self.evidence)
            self.commit = history.tip("main")
        self.assertEqual(code, 0, out)
        self.record = self.evidence.dist / release.RECORD
        self.bundle = self.evidence.dist / release.BUNDLE
        subprocess.run([COSIGN, "sign-blob", "--key", str(self.keys / "cosign.key"), "--bundle", str(self.bundle),
                        "--tlog-upload=false", "--yes", str(self.record)], env=self.env, check=True, capture_output=True)

    def tearDown(self):
        shutil.rmtree(self.keys)
        shutil.rmtree(self.evidence.root)


class Verify(SignedRecord, unittest.TestCase):
    """The signed record checked as the release job checks it, with a throwaway key in place of the workflow identity."""

    def verify(self, commit=None, run=RUN, attempt=ATTEMPT):
        out = io.StringIO()
        code = release.main(["verify", "--record", str(self.record), "--bundle", str(self.bundle), "--dist",
                             str(self.evidence.dist), "--commit", commit or self.commit, "--run", str(run), "--attempt",
                             str(attempt), "--cosign", COSIGN, "--", "--key", str(self.keys / "cosign.pub"),
                             "--insecure-ignore-tlog=true"], out=out)
        return code, out.getvalue()

    def test_a_correct_record_verifies(self):
        code, out = self.verify()
        self.assertEqual(code, 0, out)
        self.assertIn("Verified OK", out)
        self.assertIn("every listed file matches", out)

    def test_a_changed_file_fails(self):
        (self.evidence.dist / "denice-v0.1.1+abc1234-linux-x64.zip").write_bytes(b"another layout")
        code, out = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM denice-v0.1.1+abc1234-linux-x64.zip does not match the record", out)
        (self.evidence.dist / "coverage-osx-x64.json").unlink()
        self.assertIn("PROBLEM coverage-osx-x64.json, which the record lists, is not in", self.verify()[1])

    def test_a_changed_or_missing_recording_sidecar_or_result_log_fails(self):
        """Revision 118: "Verify every listed supporting file by its hash": the sidecar and the result log published
        beside this build's diagnostic are checked like the video."""
        self.changed_or_missing_fails("diagnostics-macos.json", "diagnostics-macos.txt")

    def test_a_changed_or_missing_checksum_setup_install_script_or_certificate_fails(self):
        """Revision 118: "Verify every listed supporting file by its hash": each zip's .zip.sha256, the setup .exe files
        with their .exe.sha256 and cosign bundles, install.sh, and the test certificates and trust scripts."""
        version = "0.1.1+abc1234"
        self.changed_or_missing_fails(
            f"denice-v{version}-linux-x64.zip.sha256", f"denice-setup-v{version}-win-x64.exe",
            f"denice-setup-v{version}-win-arm64.exe.sha256", f"denice-setup-v{version}-win-x64.exe.cosign.bundle",
            "install.sh", "denice-macos-public.cer", "trust-cert.sh", "denice-windows-public.cer", "trust-cert.ps1")

    def changed_or_missing_fails(self, *names):
        """Each named file, changed and then missing, fails verify with its own problem; restored, the record verifies."""
        for name in names:
            with self.subTest(name):
                path = self.evidence.dist / name
                original = path.read_bytes()
                path.write_bytes(original + b" ")
                code, out = self.verify()
                self.assertEqual(code, 1, out)
                self.assertIn(f"PROBLEM {name} does not match the record", out)
                path.unlink()
                self.assertIn(f"PROBLEM {name}, which the record lists, is not in", self.verify()[1])
                path.write_bytes(original)
        self.assertEqual(self.verify()[0], 0)

    def test_another_build_run_or_attempt_fails(self):
        code, out = self.verify(commit="0" * 40, run=RUN + 1, attempt=ATTEMPT + 1)
        self.assertEqual(code, 1)
        for name, wanted in (("commit", repr("0" * 40)), ("run", RUN + 1), ("attempt", ATTEMPT + 1)):
            self.assertIn(f"PROBLEM The record's build {name} is", out)
            self.assertIn(f"the publishing push's is {wanted}.", out)

    def test_a_changed_record_fails_its_signature(self):
        document = json.loads(self.record.read_text())
        document["delivered"][0]["title"] = "Something else"
        self.record.write_text(json.dumps(document, sort_keys=True, indent=1) + "\n")
        code, out = self.verify()
        self.assertEqual(code, 1)
        self.assertIn("PROBLEM cosign verify-blob refused", out)

    def test_a_missing_bundle_cannot_be_read(self):
        self.bundle.unlink()
        self.assertEqual(self.verify()[0], 2)


# eng/check-release.sh's stand-ins, on PATH ahead of the real tools. gh: the download of the published release copies the
# signed record's dist folder, and the release's target commit is the record's commit. cosign: logs each call's
# arguments, one JSON list a line, then runs the real cosign with the throwaway key in place of the identity arguments,
# so the signature is still checked and the identity check-release.sh asks for is read from the log.
GH_STAND_IN = """import os, shutil, sys
from pathlib import Path
args = sys.argv[1:]
if args[:3] == ["release", "download", os.environ["STAND_IN_TAG"]]:
    for path in Path(os.environ["STAND_IN_ASSETS"]).iterdir():
        shutil.copy(path, args[args.index("--dir") + 1])
elif args[:3] == ["release", "view", os.environ["STAND_IN_TAG"]]:
    print(os.environ["STAND_IN_COMMIT"] if args[args.index("--jq") + 1] == ".targetCommitish" else "release: stand-in")
else:
    sys.exit(f"gh stand-in: unexpected gh {args}")
"""
COSIGN_STAND_IN = """import json, os, subprocess, sys
args = sys.argv[1:]
with open(os.environ["STAND_IN_COSIGN_LOG"], "a", encoding="utf-8") as log:
    log.write(json.dumps(args) + "\\n")
kept, value = [], False
for arg in args:
    if value:
        value = False
    elif arg.startswith("--certificate-"):
        value = "=" not in arg
    else:
        kept.append(arg)
sys.exit(subprocess.run([os.environ["STAND_IN_COSIGN"], *kept[:1], "--key", os.environ["STAND_IN_COSIGN_KEY"],
                         "--insecure-ignore-tlog=true", *kept[1:]]).returncode)
"""


class CheckReleaseRecord(SignedRecord, unittest.TestCase):
    """eng/check-release.sh's check of a published release's signed record, run on the signed record's dist folder as
    the release's download (GH_STAND_IN): it passes only when release.py verify passes with the identity the record is
    checked with (validate.release_identity: ci.yml on the tag's publishing branch at the release's target commit).
    The dist's install zips are stand-ins, so the script's other checks fail; these tests read only the record's."""

    TAG = "0.1.1"
    SIGNED = "PASS: release-record.json is signed by main's release workflow at {commit} and every file it lists matches"
    REFUSED = "FAIL: release-record.json: its signature, its build commit or a file it lists does not match (above)"

    def check(self):
        """(check-release.txt, the cosign calls that checked the record) of eng/check-release.sh on the dist folder."""
        work = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, work)
        tools = work / "bin"
        tools.mkdir()
        for name, program in (("gh", GH_STAND_IN), ("cosign", COSIGN_STAND_IN)):
            (tools / name).write_text(f"#!{sys.executable} -I\n{program}", encoding="utf-8")
            (tools / name).chmod(0o755)
        log = work / "cosign.log"
        env = dict(self.env, PATH=f"{tools}{os.pathsep}{os.environ['PATH']}", STAND_IN_TAG=self.TAG,
                   STAND_IN_ASSETS=str(self.evidence.dist), STAND_IN_COMMIT=self.commit, STAND_IN_COSIGN_LOG=str(log),
                   STAND_IN_COSIGN=COSIGN, STAND_IN_COSIGN_KEY=str(self.keys / "cosign.pub"))
        subprocess.run(["bash", str(workitem.ROOT / "eng" / "check-release.sh"), self.TAG, str(work / "check")], env=env,
                       capture_output=True, text=True, timeout=600)
        calls = [json.loads(line) for line in log.read_text(encoding="utf-8").splitlines()] if log.exists() else []
        return ((work / "check" / "check-release.txt").read_text(encoding="utf-8"),
                [call for call in calls if release.BUNDLE in call])

    def test_a_matching_record_passes_with_the_release_identity(self):
        """The record lists every file the release publishes, each install zip's .sha256, the setup .exe files with
        their .sha256 and cosign bundles, install.sh and the test certificates with their trust scripts among them:
        check-release.sh reads only its build, and release.py verify checks each listed file in the download."""
        document = json.loads(self.record.read_text(encoding="utf-8"))
        self.assertEqual(sorted(document["targets"]["win-x64"][release.SETUP_FIELD]),
                         ["asset", release.BUNDLE_FIELD, release.CHECKSUM_FIELD, "sha256"])
        self.assertEqual(document["install"]["asset"], release.INSTALL)
        self.assertEqual(sorted(document["test_certificates"]), sorted(release.TEST_CERTIFICATES))
        result, calls = self.check()
        self.assertIn(self.SIGNED.format(commit=self.commit), result)
        self.assertNotIn(self.REFUSED, result)
        self.assertEqual(calls, [["verify-blob", "--bundle", release.BUNDLE, *validate.release_identity(self.commit, "main"),
                                  release.RECORD]])

    def test_a_missing_record_or_bundle_fails(self):
        for name in (release.RECORD, release.BUNDLE):
            with self.subTest(name):
                path = self.evidence.dist / name
                kept = path.read_bytes()
                path.unlink()
                result, calls = self.check()
                path.write_bytes(kept)
                self.assertIn(f"FAIL: asset missing: {name}", result)
                self.assertNotIn(self.SIGNED.format(commit=self.commit), result)
                self.assertEqual(calls, [], "no record is checked without its record and bundle")
                self.assertIn("RESULT: FAIL", result)

    def test_a_changed_listed_file_fails(self):
        (self.evidence.dist / "denice-v0.1.1+abc1234-linux-x64.zip").write_bytes(b"another layout")
        result, calls = self.check()
        self.assertIn("PROBLEM denice-v0.1.1+abc1234-linux-x64.zip does not match the record", result)
        self.assertIn(self.REFUSED, result)
        self.assertNotIn(self.SIGNED.format(commit=self.commit), result)
        self.assertEqual(len(calls), 1, "the signature itself is checked and holds")


class HardwareResults(unittest.TestCase):
    """A release that used compact hardware results includes them in its signed record and Azure copy, preserving
    the target, source build and attempt of each and keeping separate runs distinguishable; the repository owner
    approved this rule as written. A GPU unit the release's plan
    ran here or reused brings each run of its hardware results as its own entry: file, hash and origin."""
    PROOF = (51100000777, 3, "f" * 40)

    def release(self, change, github_change=lambda github: None):
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            github = alpha(history, *tabs())
            change(evidence)
            github_change(github)
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            files = {path.name: release.file_sha256(path) for path in evidence.dist.glob("hardware-tests-*.json")}
            return code, out, document, files, history.tip("fast")

    def test_a_gpu_leg_that_ran_here_brings_its_results_from_this_run(self):
        code, out, document, files, commit = self.release(
            lambda e: (e.plan({"gpu-linux": RAN_HERE}), hardware_run(e)))
        self.assertEqual(code, 0, out)
        name = f"hardware-tests-linux-x64-{RUN}-{ATTEMPT}.json"
        self.assertEqual(document["hardware_tests"], {"linux-x64": [{
            "file": name, "sha256": files[name], "origin": {"run": RUN, "attempt": ATTEMPT, "sha": commit},
            "runs": ["p"], "counts": {"passed": 1, "passed-on-retry": 1}}]})

    def test_a_reused_gpu_leg_brings_the_results_of_its_proofs_run_and_attempt(self):
        run, attempt, sha = self.PROOF
        restored = {"name": f"hardware-tests-linux-x64-{attempt}", "run_id": str(run), "unit": "gpu-linux",
                    "from": {"run": run, "attempt": attempt, "sha": sha}, "artifact_id": 17600000001,
                    "digest": "sha256:" + "1" * 64}
        hit = {"run_id": str(run), "attempt": str(attempt), "sha": sha}
        reused = lambda e: (e.plan({"gpu-linux": {"scheduled": False, "hit": hit}}, [restored]),
                            hardware_run(e, origin=self.PROOF))
        code, out, document, files, _ = self.release(reused, lambda github: github.attempts.update({(run, attempt): sha}))
        self.assertEqual(code, 0, out)
        name = f"hardware-tests-linux-x64-{run}-{attempt}.json"
        self.assertEqual(document["hardware_tests"]["linux-x64"], [{
            "file": name, "sha256": files[name], "origin": {"run": run, "attempt": attempt, "sha": sha},
            "runs": ["p"], "counts": {"passed": 1, "passed-on-retry": 1}}])
        # The restored folder must name exactly the run, attempt and commit the plan restored it from.
        other = {**restored, "from": {"run": run, "attempt": attempt, "sha": "e" * 40}}
        code, out, document, _, _ = self.release(
            lambda e: (e.plan({"gpu-linux": {"scheduled": False, "hit": hit}}, [other]), hardware_run(e, origin=self.PROOF)),
            lambda github: github.attempts.update({(run, attempt): sha}))
        self.assertEqual(code, 1, out)
        self.assertIn(f"hardware-tests-linux-x64-{ATTEMPT} names", out)
        self.assertIsNone(document)

    def test_a_copy_an_earlier_attempt_restored_is_read(self):
        """The restore uploads its copy as <artifact>-<n>, n the attempt that restored it, whatever the proof's attempt
        the plan names: a rerun that did not run the restore again reads attempt 1's copy, and its origin.json still
        names the proof."""
        run, attempt, sha = self.PROOF
        restored = {"name": f"hardware-tests-linux-x64-{attempt}", "run_id": str(run), "unit": "gpu-linux",
                    "from": {"run": run, "attempt": attempt, "sha": sha}, "artifact_id": 17600000001,
                    "digest": "sha256:" + "1" * 64}
        hit = {"run_id": str(run), "attempt": str(attempt), "sha": sha}
        code, out, document, _, _ = self.release(
            lambda e: (e.plan({"gpu-linux": {"scheduled": False, "hit": hit}}, [restored]),
                       hardware_run(e, attempt=1, origin=self.PROOF)),
            lambda github: github.attempts.update({(run, attempt): sha}))
        self.assertEqual(code, 0, out)
        self.assertEqual([entry["origin"] for entry in document["hardware_tests"]["linux-x64"]],
                         [{"run": run, "attempt": attempt, "sha": sha}])

    def test_two_attempts_of_one_target_stay_separate_runs(self):
        """A rerun that ran the hardware fixtures again: each attempt's run is its own entry and file, and only the
        newest, the one the gate passed, must pass."""
        def two(e):
            e.plan({"gpu-windows": RAN_HERE})
            hardware_run(e, "win-x64", ("failed", "passed"), attempt=1)
            hardware_run(e, "win-x64", ("passed", "passed"), attempt=2)
        code, out, document, files, commit = self.release(two)
        self.assertEqual(code, 0, out)
        self.assertEqual([(entry["file"], entry["origin"], entry["counts"]) for entry in document["hardware_tests"]["win-x64"]], [
            (f"hardware-tests-win-x64-{RUN}-1.json", {"run": RUN, "attempt": 1, "sha": commit}, {"failed": 1, "passed": 1}),
            (f"hardware-tests-win-x64-{RUN}-2.json", {"run": RUN, "attempt": 2, "sha": commit}, {"passed": 2})])
        self.assertEqual(sorted(files), [f"hardware-tests-win-x64-{RUN}-1.json", f"hardware-tests-win-x64-{RUN}-2.json"])
        code, out, document, _, _ = self.release(lambda e: (
            e.plan({"gpu-windows": RAN_HERE}), hardware_run(e, "win-x64", ("passed",), attempt=1),
            hardware_run(e, "win-x64", ("failed",), attempt=2)))
        self.assertEqual(code, 1, out)
        self.assertIn("records 1 failed and 0 unavailable hardware tests on win-x64", out)

    def test_a_full_rerun_that_runs_the_unit_takes_its_own_results_over_an_earlier_restored_copy(self):
        """Attempt 1's plan reused gpu-linux and restored its proof's results as hardware-tests-linux-x64-1 (with
        origin.json); a full rerun planned again and ran the unit in attempt 2. The release carries attempt 2's own run
        only and notes the copy it left out. A restored copy from the attempt whose plan ran the unit is a problem."""
        def rerun(e):
            e.plan({"gpu-linux": {"scheduled": False, "hit": None}}, attempt=1)
            e.plan({"gpu-linux": RAN_HERE}, attempt=2)
            hardware_run(e, attempt=1, origin=self.PROOF)
            hardware_run(e, attempt=2)
        code, out, document, files, commit = self.release(rerun)
        self.assertEqual(code, 0, out)
        self.assertEqual([entry["origin"] for entry in document["hardware_tests"]["linux-x64"]],
                         [{"run": RUN, "attempt": 2, "sha": commit}])
        self.assertEqual(sorted(files), [f"hardware-tests-linux-x64-{RUN}-2.json"])
        self.assertIn("hardware-tests-linux-x64-1: left out, a copy attempt 1 restored under its own plan; attempt 2's "
                      "plan ran the unit, whose own results the release carries.", out)
        code, out, document, _, _ = self.release(lambda e: (
            e.plan({"gpu-linux": RAN_HERE}, attempt=1), hardware_run(e, attempt=1, origin=self.PROOF),
            hardware_run(e, attempt=2)))
        self.assertEqual(code, 1, out)
        self.assertIn("hardware-tests-linux-x64-1 carries an origin.json, but its unit ran in this run.", out)
        self.assertIsNone(document)

    def test_a_used_gpu_leg_without_its_results_fails_the_release(self):
        run, attempt, sha = self.PROOF
        restored = {"name": f"hardware-tests-linux-x64-{attempt}", "run_id": str(run), "unit": "gpu-linux",
                    "from": {"run": run, "attempt": attempt, "sha": sha}, "artifact_id": 1, "digest": "sha256:" + "1" * 64}
        hit = {"run_id": str(run), "attempt": str(attempt), "sha": sha}
        for name, change, wanted in (
                ("ran here", lambda e: e.plan({"gpu-linux": RAN_HERE}),
                 "gpu-linux ran here, but the release has no hardware results of it for linux-x64."),
                ("reused, not restored", lambda e: e.plan({"gpu-linux": {"scheduled": False, "hit": hit}}),
                 f"gpu-linux was reused from run {run} attempt {attempt}, but the release has no hardware results"),
                ("reused, restored but missing", lambda e: e.plan({"gpu-linux": {"scheduled": False, "hit": hit}}, [restored]),
                 f"hardware-tests-linux-x64-{attempt}, which the plan restored for gpu-linux, is not among the evidence: no "
                 f"hardware-tests-linux-x64-<attempt> up to attempt {ATTEMPT}."),
                ("the folder without its file", lambda e: (e.plan({"gpu-linux": RAN_HERE}),
                                                           (e.evidence / f"hardware-tests-linux-x64-{ATTEMPT}").mkdir(parents=True)),
                 f"hardware-tests-linux-x64-{ATTEMPT} holds no hardware-tests-linux-x64.json")):
            with self.subTest(name):
                code, out, document, _, _ = self.release(change)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIsNone(document, "no record is written")

    def test_a_target_with_no_gpu_leg_has_no_entry(self):
        """The plan holds gpu-linux but neither ran nor reused it (a stage without it, or results left over in the
        evidence): no entry, and a hardware file no used unit owns is not carried."""
        code, out, document, files, _ = self.release(lambda e: (
            e.plan({"gpu-windows": {"scheduled": False, "hit": None}}), hardware_run(e, "win-x64")))
        self.assertEqual(code, 0, out)
        self.assertEqual(document["hardware_tests"], {})
        self.assertEqual(files, {})

    def test_the_plan_is_the_newest_attempts_at_most_this_one(self):
        with tempfile.TemporaryDirectory() as folder:
            for attempt, run in ((1, RUN), (2, RUN), (3, RUN)):
                path = Path(folder, f"ci-plan-{attempt}", "plan.json")
                path.parent.mkdir()
                path.write_text(json.dumps({"run_id": str(run), "run_attempt": str(attempt), "units": {}}))
            self.assertEqual(release.read_plan(folder, RUN, 2)["run_attempt"], "2")
            with self.assertRaises(validate.Unreadable):
                release.read_plan(folder, RUN + 1, 2)
            with self.assertRaises(validate.Unreadable):
                release.read_plan(Path(folder, "none"), RUN, 2)


class PullRequestProvenance(unittest.TestCase):
    """#328: a pull_request attempt runs on the merge GitHub made of its head into the base; its results' origin names
    that merge and GitHub's head_sha names the head. The release accepts the origin only as the merge GitHub says that
    attempt tested (Provenance.tested_merge), and a recording the attempt made as a recording of its head. Push builds
    keep the exact head_sha rule."""
    RUN, ATTEMPT = 51400000314, 1
    HEAD, BASE, MERGE = "a" * 40, "b" * 40, "c" * 40
    OTHER_BASE, OTHER_MERGE = "d" * 40, "e" * 40

    def coverage(self, origin, github_change):
        """(exit code, output, record, GitHub's reads) of fast's first Alpha whose linux-x64 coverage was restored from
        `origin` (run, attempt, sha); `github_change(github)` sets GitHub's answers."""
        run, attempt, sha = origin
        with History() as history, Evidence("0.2.104-internal+abc1234") as evidence:
            (evidence.coverage / "coverage-json-linux-x64" / "origin.json").write_text(
                json.dumps({"run": run, "attempt": attempt, "sha": sha}))
            github = alpha(history, *tabs())
            github_change(github)
            code, out, document = record(history, github, "fast", "0.2.104-internal", evidence)
            reads = list(github.reads)
        return code, out, document, reads

    def pull(self, github, **options):
        github.pull_attempt(self.RUN, self.ATTEMPT, self.HEAD, self.MERGE, self.BASE, **options)

    def test_the_merge_a_pull_request_attempt_tested_is_accepted_and_kept_as_the_origin(self):
        code, out, document, reads = self.coverage((self.RUN, self.ATTEMPT, self.MERGE), self.pull)
        self.assertEqual(code, 0, out)
        self.assertEqual(document["coverage"]["linux-x64"]["origin"],
                         {"run": self.RUN, "attempt": self.ATTEMPT, "sha": self.MERGE})
        self.assertEqual([read for read in reads if read.startswith(("actions/runs/51400000314", "git/commits"))],
                         [f"actions/runs/{self.RUN}/attempts/{self.ATTEMPT}", f"git/commits/{self.MERGE}"],
                         "one read of the attempt and one of its merge")

    def test_the_real_failed_alpha_inputs_are_accepted(self):
        """Run 52353784997's restored coverage: run 52328391974 attempt 1 tested 1c8c3919, the merge of #314's head
        47aa7963 into dd35f25e, as GitHub's answers on Dec 28 said."""
        run, head, base = 52328391974, "47aa796300a880aa44a2efe8f8dafbf1484339ea", "dd35f25ef001cb6248f75259e3d84f1dd077c8f3"
        merge = "1c8c3919216f217257ad47be3c47ea8f8a529298"
        code, out, document, _ = self.coverage(
            (run, 1, merge), lambda github: github.pull_attempt(run, 1, head, merge, base))
        self.assertEqual(code, 0, out)
        self.assertEqual(document["coverage"]["linux-x64"]["origin"], {"run": run, "attempt": 1, "sha": merge})

    def test_anything_but_the_merge_the_attempt_tested_fails(self):
        named = f"coverage-linux-x64.json was restored from run {self.RUN} attempt {self.ATTEMPT}"
        pull = f"but that pull_request attempt of {self.HEAD}"
        entry = lambda name, sha, ref="refs/pull/314/merge", at=None: {
            "path": f"denice-aios/denice/.github/workflows/{name}@{at or sha}", "sha": sha, "ref": ref}
        answer = lambda github, **fields: (self.pull(github), github.attempt_fields[(self.RUN, self.ATTEMPT)].update(fields))
        for name, origin, change, wanted in (
                ("the pull request's head, though the attempt tested its merge", (self.RUN, self.ATTEMPT, self.HEAD),
                 self.pull, f"{pull} tested {self.MERGE}, not {self.HEAD}"),
                ("another merge of the same head (another base)", (self.RUN, self.ATTEMPT, self.OTHER_MERGE),
                 lambda github: (self.pull(github), github.merge_commits.update({self.OTHER_MERGE: [self.OTHER_BASE, self.HEAD]})),
                 f"{pull} tested {self.MERGE}, not {self.OTHER_MERGE}"),
                ("the merge another attempt tested", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: github.pull_attempt(self.RUN, self.ATTEMPT, self.HEAD, self.OTHER_MERGE, self.OTHER_BASE),
                 f"{pull} tested {self.OTHER_MERGE}, not {self.MERGE}"),
                ("the merge's second parent is not the head", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: [self.BASE, "f" * 40]}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("parents in the other order", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: [self.HEAD, self.BASE]}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("one parent", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: [self.HEAD]}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("three parents", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: [self.BASE, self.HEAD, self.OTHER_BASE]}),
                                 self.pull(github)),
                 "are not a base and the pull request's head"),
                ("a malformed parent among three entries", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: {"sha": self.MERGE, "parents": [
                     {"sha": self.BASE}, "junk", {"sha": self.HEAD}]}}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("a parent that is not a commit id", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: ["main", self.HEAD]}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("parents missing", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: {"sha": self.MERGE}}), self.pull(github)),
                 "are not a base and the pull request's head"),
                ("GitHub answers for another commit", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: {"sha": self.OTHER_MERGE, "parents": [
                     {"sha": self.BASE}, {"sha": self.HEAD}]}}), self.pull(github)),
                 "but GitHub's answer for it is for another commit"),
                ("a merge GitHub cannot read", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (self.pull(github), github.merge_commits.pop(self.MERGE)),
                 f"tested {self.MERGE}, which cannot be read: could not read commit {self.MERGE} from GitHub"),
                ("no merge named: only the workflow called from working", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[entry("ci-prepare.yml", self.MERGE, "refs/heads/working",
                                                                   "working")]),
                 "names no merge it tested"),
                ("no reusable workflow at all", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[]), "names no merge it tested"),
                ("another repository's workflow from the pull request's merge", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[
                     {"path": f"someone/denice/.github/workflows/gpu-vm.yml@{self.MERGE}", "sha": self.MERGE,
                      "ref": "refs/pull/314/merge"}]),
                 "that is not this repository's at one commit"),
                ("a workflow whose path names another commit than its sha", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[entry("gpu-vm.yml", self.MERGE, at=self.OTHER_MERGE)]),
                 "that is not this repository's at one commit"),
                ("a workflow sha that is not a commit id", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[entry("gpu-vm.yml", "working")]),
                 "that is not this repository's at one commit"),
                ("two different merges named", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[entry("gpu-vm.yml", self.MERGE),
                                                             entry("desktop-capability.yml", self.OTHER_MERGE)]),
                 "names more than one merge or pull request as tested"),
                ("two pull requests named", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[entry("gpu-vm.yml", self.MERGE),
                                                             entry("desktop-capability.yml", self.MERGE,
                                                                   "refs/pull/999/merge")]),
                 "names more than one merge or pull request as tested"),
                ("another repository's run", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, repository={"full_name": "someone/denice"}),
                 "but GitHub's answer for that attempt is refused: its repository is 'someone/denice', not "
                 "'denice-aios/denice'"),
                ("another repository's run, its name a string", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, repository="someone/denice"),
                 "its repository is 'someone/denice', not 'denice-aios/denice'"),
                ("no repository", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, repository=None), "it does not say its repository"),
                ("another workflow's run", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, path=".github/workflows/desktop-capability.yml"),
                 "its path is '.github/workflows/desktop-capability.yml', not '.github/workflows/ci.yml'"),
                ("an event CI does not run on", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, event="pull_request_target"),
                 "its event is 'pull_request_target', not one of push, pull_request, merge_group, workflow_dispatch"),
                ("a head that is not a commit", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, head_sha="a" * 12), f"GitHub names its head '{'a' * 12}', not a commit"),
                ("GitHub's pull_request answer is for another attempt", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, run_attempt=self.ATTEMPT + 1),
                 "but GitHub's answer is for another run or attempt"),
                ("reusable workflows that are not a list", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows={"path": "x"}),
                 "names its reusable workflows as {'path': 'x'}, not a list"),
                ("reusable workflows given as true", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=True), "names its reusable workflows as True, not a list"),
                ("a reusable workflow entry that is not an object", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=["junk", entry("gpu-vm.yml", self.MERGE)]),
                 "names a reusable workflow without its ref: 'junk'"),
                ("a reusable workflow entry without a ref", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: self.pull(github, workflows=[{"path": "x", "sha": self.MERGE},
                                                             entry("gpu-vm.yml", self.MERGE)]),
                 "names a reusable workflow without its ref"),
                ("a pull request from another repository", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, head_repository={"full_name": "someone/denice"}),
                 "comes from the repository 'someone/denice', not denice-aios/denice"),
                ("a pull request that names no head repository", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: answer(github, head_repository=None),
                 "comes from the repository None, not denice-aios/denice"),
                ("parents that are not a list", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.merge_commits.update({self.MERGE: {"sha": self.MERGE, "parents": "x"}}),
                                 self.pull(github)),
                 "whose parents 'x' are not a base and the pull request's head"),
                ("an attempt GitHub does not show", (self.RUN, 2, self.MERGE), self.pull,
                 f"coverage-linux-x64.json was restored from run {self.RUN} attempt 2 ({self.MERGE}), which GitHub does "
                 "not show"),
                ("a push run on another commit: the push rule is exact", (self.RUN, self.ATTEMPT, self.MERGE),
                 lambda github: (github.attempts.update({(self.RUN, self.ATTEMPT): self.HEAD}),
                                 github.merge_commits.update({self.MERGE: [self.BASE, self.HEAD]})),
                 f"{named} ({self.MERGE}), but that attempt ran on {self.HEAD}."),
                ("a push run of another repository on the same commit", (self.RUN, self.ATTEMPT, self.HEAD),
                 lambda github: (github.attempts.update({(self.RUN, self.ATTEMPT): self.HEAD}),
                                 github.attempt_fields.update({(self.RUN, self.ATTEMPT): {"repository": {"full_name": "x/y"}}})),
                 "its repository is 'x/y', not 'denice-aios/denice'")):
            with self.subTest(name):
                code, out, document, reads = self.coverage(origin, change)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIsNone(document, "nothing is written")
                if name.startswith("a push run"):
                    self.assertNotIn(f"git/commits/{self.MERGE}", reads, "a push attempt never reads a merge")

    def test_genuine_push_and_probe_origins_still_pass(self):
        for event in ("push", "merge_group", "workflow_dispatch"):
            with self.subTest(event):
                code, out, document, reads = self.coverage((self.RUN, self.ATTEMPT, self.HEAD), lambda github: (
                    github.attempts.update({(self.RUN, self.ATTEMPT): self.HEAD}),
                    github.attempt_fields.update({(self.RUN, self.ATTEMPT): {"event": event}})))
                self.assertEqual(code, 0, out)
                self.assertEqual(document["coverage"]["linux-x64"]["origin"],
                                 {"run": self.RUN, "attempt": self.ATTEMPT, "sha": self.HEAD})
                self.assertFalse([read for read in reads if read.startswith("git/commits")], "no merge is read")


class PullRequestRecording(unittest.TestCase):
    """#328: a reused GPU unit's recording made by a pull_request attempt names the pull request's head, which GitHub
    gives as the attempt's head_sha, while its origin names the merge that attempt tested."""
    HEAD, BASE, MERGE = "a" * 40, "b" * 40, "c" * 40
    PROOF = (51100000777, 3, "c" * 40)
    run_release, reused_linux = BuildLog.run_release, BuildLog.reused_linux

    def pull_proof(self, github):
        github.pull_attempt(self.PROOF[0], self.PROOF[1], self.HEAD, self.MERGE, self.BASE)

    def test_a_pull_request_attempt_s_recording_of_its_head_is_published_with_its_merge_as_origin(self):
        run, attempt, _ = self.PROOF
        code, out, document, _ = self.run_release(
            lambda e, commit: self.reused_linux(e, commit, made=(run, attempt, self.HEAD), origin=self.PROOF,
                                                event="pull_request", checkout_sha=self.MERGE), self.pull_proof)
        self.assertEqual(code, 0, out)
        (entry,) = [entry for entry in document["recordings"] if entry["os"] == "linux" and not entry["features"]]
        self.assertEqual((entry["source"], entry["origin"]),
                         ({"run": run, "attempt": attempt, "head": self.HEAD},
                          {"run": run, "attempt": attempt, "sha": self.MERGE}))

    def test_a_recording_of_anything_but_the_verified_head_fails(self):
        run, attempt, _ = self.PROOF
        missing = (f"gpu-linux was reused from run {run} attempt {attempt}, but the release publishes no diagnostics "
                   "recording of it for linux. Never publish without the required Diagnostics results.")
        for name, head, video_change, github_change, wanted in (
                ("the merge instead of the head", self.MERGE, None, self.pull_proof,
                 f"it is a recording of '{self.MERGE}', not of the commit of run {run} attempt {attempt}, which it was "
                 f"restored from, {self.HEAD}"),
                ("another pull request's head", "9" * 40, None, self.pull_proof,
                 f"it is a recording of '{'9' * 40}', not of the commit of run {run} attempt {attempt}"),
                ("an attempt GitHub did not verify", self.HEAD, None, lambda github: None,
                 "(an attempt GitHub did not verify)"),
                ("an altered video", self.HEAD, b"another video", self.pull_proof, "has sha256:"),
                ("a checkout other than the merge its origin names", self.HEAD, None, self.pull_proof,
                 f"its build checked out '{self.HEAD}', not {self.MERGE}, the commit its origin names")):
            with self.subTest(name):
                def change(e, commit, head=head, video_change=video_change, name=name):
                    checkout = self.HEAD if name.startswith("a checkout") else self.MERGE
                    self.reused_linux(e, commit, made=(run, attempt, head), origin=self.PROOF, event="pull_request",
                                      checkout_sha=checkout)
                    if video_change:
                        (e.dist / "diagnostics-linux.mp4").write_bytes(video_change)
                code, out, document, _ = self.run_release(change, github_change)
                self.assertEqual(code, 1, out)
                self.assertIn(wanted, out)
                self.assertIn(f"PROBLEM {missing}", out)
                self.assertIsNone(document, "nothing is written")


class PullRequestHeadAsOrigin(unittest.TestCase):
    """#328: a pull_request attempt's results and recording whose origin names the pull request's head (GitHub's
    head_sha) instead of the merge it tested are refused, though the recording's sidecar rightly names the head."""
    HEAD, BASE, MERGE = "a" * 40, "b" * 40, "c" * 40
    PROOF = (51100000777, 3, "a" * 40)
    run_release, reused_linux = BuildLog.run_release, BuildLog.reused_linux

    def test_results_and_recording_whose_origin_is_the_head_fail(self):
        run, attempt, _ = self.PROOF
        code, out, document, _ = self.run_release(
            lambda e, commit: self.reused_linux(e, commit, made=(run, attempt, self.HEAD), origin=self.PROOF,
                                                event="pull_request"),
            lambda github: github.pull_attempt(run, attempt, self.HEAD, self.MERGE, self.BASE))
        self.assertEqual(code, 1, out)
        self.assertIn(f"was restored from run {run} attempt {attempt} ({self.HEAD}), but that pull_request attempt of "
                      f"{self.HEAD} tested {self.MERGE}, not {self.HEAD}", out)
        self.assertIn(f"it is a recording of '{self.HEAD}', not of the commit of run {run} attempt {attempt}, which it "
                      f"was restored from, {self.HEAD} (an attempt GitHub did not verify)", out)
        self.assertIn(f"PROBLEM gpu-linux was reused from run {run} attempt {attempt}, but the release publishes no "
                      "diagnostics recording of it for linux.", out)
        self.assertIsNone(document, "nothing is written")


class ProducerRules(unittest.TestCase):
    """#328: what Provenance accepts as the producer of restored evidence."""

    def test_the_events_accepted_are_ci_yml_s_own(self):
        """release.CI_EVENTS is exactly the events .github/workflows/ci.yml runs on (its `on:` keys), so an event added
        there is accepted here and one removed is refused."""
        lines = (workitem.ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8").splitlines()
        start = lines.index("on:")
        block = itertools.takewhile(lambda line: not line or line[0] in " #", lines[start + 1:])
        events = {match[1] for line in block if (match := re.fullmatch(r"  ([a-z_]+):.*", line))}
        self.assertEqual(set(release.CI_EVENTS), events)

    def test_a_head_belongs_to_the_whole_origin_that_was_verified(self):
        """A second origin naming the same run and attempt as a verified one, with another commit, gets no head: the
        head is kept for the run, attempt and commit together, and a restored origin that was not verified has none."""
        run, attempt, head, base, merge = 51400000314, 1, "a" * 40, "b" * 40, "c" * 40
        github = ReleaseGitHub()
        github.pull_attempt(run, attempt, head, merge, base)
        found = release.Findings()
        provenance = release.Provenance(github, {"run": RUN, "attempt": ATTEMPT, "sha": "f" * 40}, found)
        provenance.check({"run": run, "attempt": attempt, "sha": merge}, "first.json")
        provenance.check({"run": run, "attempt": attempt, "sha": "e" * 40}, "second.json")
        self.assertEqual(provenance.head({"run": run, "attempt": attempt, "sha": merge}), head)
        self.assertIsNone(provenance.head({"run": run, "attempt": attempt, "sha": "e" * 40}))
        self.assertIsNone(provenance.head({"run": RUN, "attempt": ATTEMPT, "sha": "f" * 40}),
                          "this run's commit has a head only for its own evidence, which Provenance.of registers")
        self.assertEqual(len(found.problems), 1, found.problems)
        self.assertIn("second.json was restored from run 51400000314 attempt 1", found.problems[0])


if __name__ == "__main__":
    unittest.main()
