#!/usr/bin/env python3
"""Tests for eng/test-ledger.py, against a real git history and with GitHub replaced by a stand-in.

The story (eng/fixtures/test-ledger/): four builds on the working branch, A (run 100, the first ledger), B (run 200),
C (run 300) and D (run 400), each commit the child of the one before, and X (run 999), a newer build on a branch that
left at A. Each build's catalogs, results and nextest list are fixtures; the Rust monikers come from running
eng/rust-test-monikers.py over eng/fixtures/test-ledger/rust/; each build's ledger is the next build's candidate, as CI
chains them.
  A  KeepsOrder, Old, Parses (a theory), Rust higher_height_wins: the history already merged.
  B  adds DuplicateAddresses (passed on linux-x64, passed on a retry on win-x64), Shortcut (win-x64 only), Rust
     release_outranks_its_own_pre_release and nested::deep, and denice-entry's nul_in_an_argument_is_refused (no result).
  C  renames DuplicateAddresses to DuplicateAddressesReopenSeparately, removes Old, adds NewButReused (its results reused
     from run 150 attempt 2), reuses KeepsOrder's results, and runs nul_in_an_argument_is_refused for the first time.
  D  renames it again to DuplicateTabsReopen, adds SelectedTab (failed on linux-x64), and drops Shortcut from win-x64,
     its only catalog.

Usage: python3 -IB eng/test-test-ledger.py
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
import types
import unittest
import unittest.mock

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "test-ledger.py"
FIXTURE = HERE / "fixtures/test-ledger"
_spec = importlib.util.spec_from_file_location("test_ledger", SCRIPT)
ledger = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger)
_spec = importlib.util.spec_from_file_location("test_ledger_history", HERE / "test-ledger-history.py")
story = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(story)
_spec = importlib.util.spec_from_file_location("rust_test_monikers", HERE / "rust-test-monikers.py")
rust_test_monikers = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rust_test_monikers)

TARGETS = ("linux-x64", "win-x64")
RUNS, DATES = story.RUNS, story.DATES
WORK = {"P": [], "A": [], "B": [{"pr": 308, "issue": 410, "role": "completes", "requirements": ["tabs-r3"]}],
        "C": [{"pr": 309, "issue": 411, "role": "contributes", "requirements": []}],
        "D": [{"pr": 312, "issue": 410, "role": "contributes", "requirements": ["tabs-r4"]}], "E": [], "X": []}
PRS = {"D": 312}
P = "Denice.Tests"
K, OLD, PARSES = f"{P}.RestoreTabsTests.KeepsOrder", f"{P}.RestoreTabsTests.Old", f"{P}.ParserTests.Parses"
DUP, DUP2, DUP3 = (f"{P}.RestoreTabsTests.DuplicateAddresses", f"{P}.RestoreTabsTests.DuplicateAddressesReopenSeparately",
                   f"{P}.RestoreTabsTests.DuplicateTabsReopen")
WIN, REUSED, SEL = f"{P}.WindowsTests.Shortcut", f"{P}.ReusedTests.NewButReused", f"{P}.RestoreTabsTests.SelectedTab"
CORE, ENTRY = "denice-core", "denice-entry::bin/denice-entry"
HH, RO, DEEP = ("version::tests::higher_height_wins", "version::tests::release_outranks_its_own_pre_release",
                "version::tests::nested::deep")
NUL = "hosting::tests::nul_in_an_argument_is_refused"
# The archive's answer when it holds no ledger of this repository's push runs (eng/ledger-history.py fetch).
NO_ARCHIVED_LEDGER = {"runs": [], "schema": 1, "source": "archive"}
# Work-check's record (eng/work/validate.py write_record) as each build's ledger job reads it: every requirement name the
# issues hold, here the C# catalogs' tabs-r3 and tabs-r4, both #410's.
WORK_RECORD = {"pull_requests": [], "work": [], "problems": [], "enforced": True, "finishing": [],
               "requirement_names": {"tabs-r3": {"issue": 410, "kind": "active"},
                                     "tabs-r4": {"issue": 410, "kind": "active"}}}


class History(story.Story):
    """The story's git history (eng/test-ledger-history.py Story), with each build's run record and its ledger build."""

    def record(self, name, attempt=1, run=None, **changes):
        """The build's ci-record.json, its run and source parts as eng/ci-record.py writes them; `run` gives another run
        id (a pull request's own run)."""
        source = {"pr": PRS.get(name), "pull_requests": [], "head": self.commits[name], "base": None,
                  "checkout": self.commits[name], "tree": "e" * 40, "stage": "working", "probe": None, "work": WORK[name]}
        source.update(changes)
        path = self.work / f"ci-record-{name}-{attempt}.json"
        path.write_text(json.dumps({"schema": 1, "run": {"id": run or RUNS[name], "attempt": attempt, "created": DATES[name]},
                                    "source": source}))
        return path

    def build(self, name, candidates=(), attempt=1, recovered=False, catalogs=None, results=None, record=None,
              out=None, monikers=True, archive=NO_ARCHIVED_LEDGER, rust_list=None, git=None, gaps=None, oldest=None,
              deleted=(), artifacts=None, rust_lists=None, extra=(), extra_arguments=(), work=WORK_RECORD):
        """Runs `build` for one of the story's builds; (exit code, ledger or None, error output). monikers is True for
        the fixture workspace's report, a path for another report, or False for none; rust_list replaces the build's
        own nextest list, and rust_lists ([(rid, file)]) replaces every list, as the ledger job passes one per Rust gate
        pass; oldest names the build of the oldest push run GitHub still lists, and deleted the run
        numbers missing since the nearest ancestor's run (runs deleted on their own); artifacts is the folder the
        results' artifacts were downloaded into (by default the results' own folder: each file its own artifact);
        extra names more candidates files (the reread's); extra_arguments are added to the command line as they are;
        work is the work-check record given with --work-record (None for none)."""
        files = FIXTURE / name
        listing = self.work / f"candidates-{name}-{attempt}.json"
        listing.write_text(json.dumps({"branch": "working", "head": self.commits[name], "runs": list(candidates), "schema": 1,
                                       "oldest": {"commit": self.commits[oldest], "run": RUNS[oldest]} if oldest else None,
                                       "run-numbers": {"from": 1, "missing": list(deleted), "to": 9} if oldest else None}))
        out = out or self.work / f"ledger-{name}-{attempt}.json"
        if out.exists():
            out.unlink()  # a build that writes nothing must not show an earlier build's file
        arguments = ["build", "--ci-record", str(record or self.record(name, attempt)), "--candidates", str(listing),
                     "--out", str(out), "--git", str(git or self.git_dir)]
        for path in extra:
            arguments += ["--candidates", str(path)]
        if archive is not None:
            answer = self.work / f"archive-{name}-{attempt}.json"
            answer.write_text(json.dumps(archive))
            arguments += ["--candidates", str(answer)]
        for rid, path in catalogs if catalogs is not None else [(rid, files / f"catalog-{P}-{rid}.json") for rid in TARGETS
                                                                if (files / f"catalog-{P}-{rid}.json").is_file()]:
            arguments += ["--catalog", rid, str(path)]
        rust_list = rust_list or files / "nextest-list-linux-x64.json"
        for rid, path in rust_lists if rust_lists is not None else [("linux-x64", rust_list)] if rust_list.is_file() else []:
            arguments += ["--rust-list", rid, str(path)]
        if monikers:
            arguments += ["--rust-monikers", str(self.monikers() if monikers is True else monikers)]
        results = list(results if results is not None else sorted(files.glob("*tests-*.json")))
        for path in results:
            arguments += ["--results", str(path)]
        if results or artifacts:
            arguments += ["--artifacts", str(artifacts or os.path.commonpath([str(Path(path).parent) for path in results]))]
        if recovered:
            arguments.append("--recovered")
        if gaps is not None:
            arguments += ["--gaps", str(gaps)]
        if work is not None:
            record_file = self.work / f"work-{name}-{attempt}.json"
            record_file.write_text(json.dumps(work))
            arguments += ["--work-record", str(record_file)]
        arguments += list(extra_arguments)
        error = io.StringIO()
        with contextlib.redirect_stderr(error):
            code = ledger.main(arguments)
        return code, json.loads(out.read_text()) if out.exists() else None, error.getvalue()

    def monikers(self, report=None):
        path = self.work / "rust-monikers.json"
        if report is not None or not path.exists():
            path.write_text(json.dumps(report or rust_test_monikers.read(FIXTURE / "rust")))
        return path

    def chain(self, upto):
        """Builds A up to `upto`, each with every earlier ledger as a candidate; the last build's result."""
        done = []
        for name in "ABCD":
            result = self.build(name, [self.candidate(earlier) for earlier in done])
            assert result[0] == 0, (name, result[2])
            done.append(name)
            if name == upto:
                return result
        raise ValueError(upto)

    def facts(self, name, attempt=1):
        return {"attempt": attempt, "commit": self.commits[name], "date": DATES[name], "pr": PRS.get(name),
                "run": RUNS[name], "work": WORK[name]}



def test(document, project, method):
    found = [entry for entry in document["tests"] if (entry["project"], entry["method"]) == (project, method)]
    assert len(found) == 1, (project, method, len(found))
    return found[0]


class FirstLedger(unittest.TestCase):
    """The first ledger decided from git and GitHub alone: the archive is read only on fast, dev and main pushes."""

    def test_the_first_push_after_the_tool_lands_needs_no_archive(self):
        """The runs before A predate eng/test-ledger.py: whatever became of their artifacts, none wrote a ledger."""
        with History() as history:
            for status, reason in ((ledger.LOST, "ci-record-1 has expired"), (ledger.NO_RECORD, "GitHub lists no "
                                   "ci-record-1 artifact"), (ledger.NO_LEDGER, "its record lists no ledger")):
                code, document, err = history.build("A", [history.candidate("P", status=status, reason=reason)],
                                                    archive=None)
                self.assertEqual((code, document["history"]), (0, ledger.EXISTING), (status, err))

    def test_the_very_first_pull_request_with_no_baseline(self):
        """The pull request that brings the script: its merge checkout holds it, and its base branch's push runs do not."""
        with History() as history:
            merge = history.git("commit-tree", "-p", history.commits["P"], "-p", history.commits["A"], "-m",
                                "Merge pull request #500", history.commits["A"] + "^{tree}")
            record = history.record("A", checkout=merge, pr=500)
            code, document, err = history.build("A", [history.candidate("P", status=ledger.LOST, reason="expired")],
                                                record=record, archive=None)
        self.assertEqual((code, document["history"], document["commit"]), (0, ledger.EXISTING, merge), err)

    def test_an_earlier_attempt_of_the_same_commit_without_a_ledger_hides_nothing(self):
        with History() as history:
            code, document, err = history.build("A", [history.candidate("A", status=ledger.NO_RECORD),
                                                      history.candidate("P", status=ledger.NO_RECORD)],
                                                attempt=2, archive=None)
        self.assertEqual((code, document["history"]), (0, ledger.EXISTING), err)

    def test_a_run_that_holds_the_tool_and_left_no_ledger_is_a_gap(self):
        with History() as history:
            code, document, err = history.build("B", [history.candidate("A", status=ledger.NO_RECORD,
                                                                        reason="GitHub lists no ci-record-1 artifact")],
                                                archive=None)
            commit_a = history.commits["A"]
        self.assertEqual((code, document), (3, None), err)
        self.assertIn(f"GAP attempt run=100 attempt=1 commit={commit_a} :: run 100 attempt 1 ({commit_a}) holds "
                      "eng/test-ledger.py but left no ledger (no-record: GitHub "
                      "lists no ci-record-1 artifact)", err)

    def test_an_ancestor_that_holds_the_tool_with_no_run_listed_is_a_gap_never_a_first_ledger(self):
        """GitHub lists no run for A any more (only the side branch's X is a candidate, and it is refused): A holds
        eng/test-ledger.py, so its ledger may sit in the archive alone. The archive's count is not needed to know."""
        with History() as history:
            history.build("X", [], archive=NO_ARCHIVED_LEDGER)
            archived = dict(NO_ARCHIVED_LEDGER, runs=[history.candidate("X")])
            gaps = history.work / "gaps.json"
            code, document, err = history.build("B", archive=archived, gaps=gaps)
            commit_a = history.commits["A"]
            self.assertEqual((code, document), (3, None), err)
            self.assertIn(f"GAP commits count=1 nearest={commit_a} :: 1 first-parent ancestors of this build hold "
                          "eng/test-ledger.py, GitHub lists no run for them", err)
            self.assertEqual(ledger.read_gaps(gaps), ([], [commit_a]))
            code, document, err = history.build("B", archive=archived, recovered=True)
        self.assertEqual(code, 1, err)
        self.assertEqual(document["history"], ledger.GAP)
        self.assertEqual(document["refused"][0]["run"], 999)


    def test_the_first_ledger_leaves_the_history_already_merged_as_it_is(self):
        """existing-working-history: no ancestor and no lost ledger, so no method is dated to this build."""
        with History() as history:
            code, document, err = history.build("A")
        self.assertEqual(code, 0, err)
        self.assertEqual((document["history"], document["ancestor"], document["gaps"]), (ledger.EXISTING, None, []))
        self.assertEqual(len(document["tests"]), 4)
        for entry in document["tests"]:
            self.assertEqual((entry["introduced"], entry["introduced-unknown"], entry["first-run"]),
                             (None, ledger.EXISTING, None), entry["method"])
        self.assertEqual(test(document, CORE, HH)["language"], "rust")


class NewMethods(unittest.TestCase):
    def test_a_new_method_gets_introduced_and_its_first_run(self):
        with History() as history:
            code, document, err = history.chain("B")
            facts = history.facts("B")
            ancestor = history.commits["A"]
        self.assertEqual(code, 0, err)
        self.assertEqual(document["ancestor"], {"attempt": 1, "commit": ancestor, "run": 100})
        self.assertEqual(document["history"], "ancestor")
        duplicate = test(document, P, DUP)
        self.assertEqual(duplicate["introduced"], facts)
        self.assertEqual(duplicate["introduced"]["work"], WORK["B"], "work comes from ci-record.source")
        self.assertEqual(duplicate["monikers"], ["tabs-r3"])
        # Retries change the outcome, not the identity: one entry, its first run the worst of the two targets' outcomes.
        self.assertEqual(duplicate["first-run"], {"attempt": 1, "outcome": "passed-on-retry", "run": 200,
                                                  "targets": {"linux-x64": "passed", "win-x64": "passed-on-retry"}})
        self.assertEqual(test(document, CORE, RO)["introduced"], facts)
        self.assertEqual(test(document, CORE, RO)["monikers"], ["version-r1", "version-r2"])
        self.assertEqual(test(document, CORE, DEEP)["first-run"]["outcome"], "failed")
        self.assertIsNone(test(document, ENTRY, NUL)["first-run"], "a test with no result has not run yet")

    def test_an_unchanged_method_keeps_what_it_had(self):
        with History() as history:
            code, document, err = history.chain("B")
        self.assertEqual(code, 0, err)
        for method in (K, OLD, PARSES):
            entry = test(document, P, method)
            self.assertEqual((entry["introduced"], entry["introduced-unknown"], entry["first-run"]),
                             (None, ledger.EXISTING, None), method)

    def test_a_method_on_some_targets_only_lists_them(self):
        with History() as history:
            code, document, err = history.chain("B")
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, WIN)["targets"], ["win-x64"])
        self.assertEqual(test(document, P, WIN)["first-run"]["targets"], {"win-x64": "passed"})
        self.assertEqual(test(document, P, DUP)["targets"], ["linux-x64", "win-x64"])
        self.assertEqual(test(document, CORE, HH)["targets"], ["linux-x64"])

    def test_a_two_pass_rust_target_lists_each_test_once(self):
        """win-arm64's Rust gate leg runs two passes, msvc and rust-lld, and the ledger job passes both lists under the
        target its artifact names (evidence-rust-win-arm64): each test is one method, listed once for that target."""
        with History() as history:
            history.build("A")
            leg = history.work / "evidence-rust-win-arm64"
            leg.mkdir()
            listed = FIXTURE / "B" / "nextest-list-linux-x64.json"
            for name in ("msvc", "rust-lld"):
                shutil.copy(listed, leg / f"{name}.nextest-list.json")
            code, document, err = history.build("B", [history.candidate("A")], rust_lists=[
                ("linux-x64", listed), ("win-arm64", leg / "msvc.nextest-list.json"),
                ("win-arm64", leg / "rust-lld.nextest-list.json")])
        self.assertEqual(code, 0, err)
        for binary, name in ((CORE, HH), (CORE, RO), (CORE, DEEP), (ENTRY, NUL)):
            self.assertEqual(test(document, binary, name)["targets"], ["linux-x64", "win-arm64"], name)

    def test_parameterized_cases_are_listed_under_their_method(self):
        with History() as history:
            code, document, err = history.chain("B")
        self.assertEqual(code, 0, err)
        parses = test(document, P, PARSES)
        self.assertEqual((parses["kind"], parses["cases"]),
                         ("theory", ["sha256:0000000000000001", "sha256:0000000000000002", "sha256:0000000000000003"]))
        self.assertEqual([entry["method"] for entry in document["tests"]].count(PARSES), 1)
        self.assertEqual(len(document["tests"]), len({(e["project"], e["method"]) for e in document["tests"]}))

    def test_a_rerun_attempt_of_the_same_commit_keeps_the_first_attempts_introduction(self):
        with History() as history:
            history.chain("D")
            code, document, err = history.build("D", [history.candidate("D", 1), history.candidate("C")], attempt=2)
            first = json.loads((history.work / "ledger-D-1.json").read_text())
        self.assertEqual(code, 0, err)
        self.assertEqual(document["ancestor"]["attempt"], 1)
        self.assertEqual(test(document, P, SEL)["introduced"]["attempt"], 1)
        self.assertEqual(document["tests"], first["tests"])


class Discovery(unittest.TestCase):
    """The ledger job downloads every evidence artifact into one folder, one folder each, and the ledger finds its own
    inputs there (test-ledger.py discover): the step is a single call."""

    @staticmethod
    def lay_out(root, legs=(("linux-x64", ("coverage",)),), reports=None, attempt=1):
        """The ledger job's folder for build B, as attempt `attempt` uploaded it: each .NET leg's evidence-<rid>-<attempt>
        artifact (its catalog under test-catalogs/<rid>/ and its tests-<rid>.json), and each Rust gate leg's
        evidence-rust-<rid>-<attempt> artifact with one test list per pass and its monikers report (reports: {rid: bytes};
        by default the same report in every leg)."""
        files = FIXTURE / "B"
        for rid in TARGETS:
            evidence = root / f"evidence-{rid}-{attempt}"
            (evidence / "test-catalogs" / rid).mkdir(parents=True)
            shutil.copy(files / f"catalog-{P}-{rid}.json", evidence / "test-catalogs" / rid / f"{P}.json")
            shutil.copy(files / f"tests-{rid}.json", evidence / f"tests-{rid}.json")
        report = json.dumps(rust_test_monikers.read(FIXTURE / "rust")).encode()
        for rid, passes in legs:
            leg = root / f"evidence-rust-{rid}-{attempt}"
            leg.mkdir()
            for name in passes:
                shutil.copy(files / "nextest-list-linux-x64.json", leg / f"{name}.nextest-list.json")
            body = report if reports is None else reports.get(rid)
            if body is not None:
                (leg / "rust-monikers.json").write_bytes(body)
        if any(rid == "linux-x64" for rid, _ in legs):
            shutil.copy(files / "rust-tests-linux-x64.json",
                        root / f"evidence-rust-linux-x64-{attempt}" / "rust-tests-linux-x64.json")
        return report

    def test_a_two_pass_win_arm64_leg_gives_both_lists_under_its_target(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            self.lay_out(root, legs=(("linux-x64", ("coverage",)), ("win-arm64", ("msvc", "rust-lld"))))
            found = ledger.discover(root, 1)
        self.assertEqual([(rid, path.relative_to(root).as_posix()) for rid, path in found["rust_list"]],
                         [("linux-x64", "evidence-rust-linux-x64-1/coverage.nextest-list.json"),
                          ("win-arm64", "evidence-rust-win-arm64-1/msvc.nextest-list.json"),
                          ("win-arm64", "evidence-rust-win-arm64-1/rust-lld.nextest-list.json")])
        self.assertEqual(found["rust_monikers"].relative_to(root).as_posix(),
                         "evidence-rust-linux-x64-1/rust-monikers.json")
        self.assertEqual([(rid, path.relative_to(root).as_posix()) for rid, path in found["catalog"]],
                         [(rid, f"evidence-{rid}-1/test-catalogs/{rid}/{P}.json") for rid in TARGETS])
        self.assertEqual(sorted(path.name for path in found["results"]),
                         ["rust-tests-linux-x64.json", "tests-linux-x64.json", "tests-win-x64.json"])

    def test_test_lists_with_no_monikers_report_are_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            self.lay_out(root, reports={})
            with self.assertRaisesRegex(ledger.Refused, "no rust-monikers.json"):
                ledger.discover(root, 1)

    def test_legs_whose_monikers_reports_differ_are_refused(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            report = json.dumps(rust_test_monikers.read(FIXTURE / "rust")).encode()
            self.lay_out(root, legs=(("linux-x64", ("coverage",)), ("win-arm64", ("msvc", "rust-lld"))),
                         reports={"linux-x64": report, "win-arm64": report + b"\n"})
            with self.assertRaisesRegex(ledger.Refused, "monikers reports differ"):
                ledger.discover(root, 1)

    def test_one_report_left_out_by_a_leg_is_still_the_one_report(self):
        """A leg that uploaded no report (a restored older artifact) does not hide the others' one report."""
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            report = self.lay_out(root, legs=(("linux-x64", ("coverage",)), ("win-x64", ("coverage",))),
                                  reports={"linux-x64": json.dumps(rust_test_monikers.read(FIXTURE / "rust")).encode()})
            found = ledger.discover(root, 1)
            self.assertEqual(found["rust_monikers"].read_bytes(), report)
        self.assertEqual([rid for rid, _ in found["rust_list"]], ["linux-x64", "win-x64"])

    def test_no_rust_artifacts_give_no_lists_and_no_report(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            self.lay_out(root, legs=(), reports={})
            found = ledger.discover(root, 1)
        self.assertEqual((found["rust_list"], found["rust_monikers"]), ([], None))
        self.assertEqual(len(found["catalog"]), len(TARGETS))

    def test_each_rust_leg_s_newest_attempt_up_to_this_one_is_read(self):
        """Each attempt uploads a leg's evidence as evidence-rust-<rid>-<attempt>: attempt 2 reads linux-x64's attempt 2
        upload (rerun), win-arm64's attempt 1 upload (not rerun), and neither attempt 1's linux-x64 lists nor attempt 3's,
        whose monikers report differs and would be refused if it were read."""
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            report = self.lay_out(root, legs=(("linux-x64", ("coverage", "stale")), ("win-arm64", ("msvc", "rust-lld"))))
            self.lay_out(root, legs=(("linux-x64", ("coverage",)),), attempt=2)
            self.lay_out(root, legs=(("linux-x64", ("later",)),), reports={"linux-x64": report + b"\n"}, attempt=3)
            found = ledger.discover(root, 2)
            self.assertEqual(found["rust_monikers"].read_bytes(), report)
        self.assertEqual([(rid, path.relative_to(root).as_posix()) for rid, path in found["rust_list"]],
                         [("linux-x64", "evidence-rust-linux-x64-2/coverage.nextest-list.json"),
                          ("win-arm64", "evidence-rust-win-arm64-1/msvc.nextest-list.json"),
                          ("win-arm64", "evidence-rust-win-arm64-1/rust-lld.nextest-list.json")])

    def test_test_lists_under_a_name_with_no_target_and_attempt_are_refused(self):
        """A Rust evidence folder is read by the target and attempt its name gives (evidence-rust-<rid>-<attempt>): one
        holding test lists under any other name, the unsuffixed evidence-rust-<rid> of runs before per-attempt names
        included, is refused, never read under a guessed target."""
        for name in ("evidence-rust-linux-x64", "evidence-rust-Linux-1", "evidence-rust-linux-riscv64-1"):
            with self.subTest(name), tempfile.TemporaryDirectory() as folder:
                root = Path(folder)
                self.lay_out(root)
                (root / "evidence-rust-linux-x64-1").rename(root / name)
                with self.assertRaisesRegex(ledger.Refused, "names no target and attempt"):
                    ledger.discover(root, 1)

    def test_discover_builds_the_ledger_the_explicit_inputs_build(self):
        """--discover over the ledger job's folder gives the same ledger as each input named on the command line."""
        with History() as history:
            history.build("A")
            inputs = history.work / "ledger-inputs"
            self.lay_out(inputs, legs=(("linux-x64", ("coverage",)), ("win-arm64", ("msvc", "rust-lld"))))
            found = ledger.discover(inputs, 1)
            code, named, err = history.build("B", [history.candidate("A")], catalogs=found["catalog"],
                                             results=found["results"], rust_lists=found["rust_list"],
                                             monikers=found["rust_monikers"], artifacts=inputs)
            self.assertEqual(code, 0, err)
            out = history.work / "ledger-B-discovered.json"
            listing = history.work / "candidates-B-1.json"
            answer = history.work / "archive-B-1.json"
            error = io.StringIO()
            with contextlib.redirect_stderr(error):
                code = ledger.main(["build", "--ci-record", str(history.record("B")), "--candidates", str(listing),
                                    "--candidates", str(answer), "--artifacts", str(inputs), "--discover",
                                    "--work-record", str(history.work / "work-B-1.json"),
                                    "--out", str(out), "--git", str(history.git_dir)])
            self.assertEqual(code, 0, error.getvalue())
            discovered = json.loads(out.read_text())
        self.assertEqual(discovered, named)
        self.assertEqual(test(discovered, CORE, HH)["targets"], ["linux-x64", "win-arm64"])

    def test_discover_refuses_inputs_named_beside_it(self):
        with History() as history:
            inputs = history.work / "ledger-inputs"
            self.lay_out(inputs)
            error = io.StringIO()
            with contextlib.redirect_stderr(error):
                code = ledger.main(["build", "--ci-record", str(history.record("A")), "--candidates",
                                    str(history.work / "none.json"), "--artifacts", str(inputs), "--discover",
                                    "--rust-monikers", str(inputs / "evidence-rust-linux-x64-1" / "rust-monikers.json"),
                                    "--out", str(history.work / "ledger.json")])
        self.assertEqual(code, 2, error.getvalue())
        self.assertIn("--discover reads everything from --artifacts", error.getvalue())


class Reuse(unittest.TestCase):
    def test_reused_results_never_reintroduce_a_method_and_name_the_run_that_ran_a_new_one(self):
        with History() as history:
            code, document, err = history.chain("C")
            facts = history.facts("C")
        self.assertEqual(code, 0, err)
        keeps = test(document, P, K)
        self.assertEqual((keeps["introduced"], keeps["introduced-unknown"]), (None, ledger.EXISTING),
                         "results reused from run 150 do not make KeepsOrder new")
        reused = test(document, P, REUSED)
        self.assertEqual(reused["introduced"], facts, "introduced is the build that first holds it on this branch")
        self.assertEqual(reused["first-run"], {"attempt": 2, "outcome": "passed", "run": 150,
                                               "targets": {"linux-x64": "passed", "win-x64": "passed"}})

    def test_a_first_run_comes_once_and_stays(self):
        with History() as history:
            code, document, err = history.chain("C")
            introduced_b = history.facts("B")
        self.assertEqual(code, 0, err)
        nul = test(document, ENTRY, NUL)
        self.assertEqual((nul["introduced"], nul["first-run"]["run"]), (introduced_b, 300))
        self.assertEqual(test(document, CORE, DEEP)["first-run"]["run"], 200, "a later pass does not move the first run")


class Renames(unittest.TestCase):
    def test_renamed_from_carries_the_origin_through_a_chain(self):
        with History() as history:
            _, document_c, _ = history.chain("C")
            code, document, err = history.build("D", [history.candidate(n) for n in "ABC"])
            introduced_b = history.facts("B")
        self.assertEqual(code, 0, err)
        first = test(document_c, P, DUP2)
        self.assertEqual((first["introduced"], first["previous-names"], first["renamed-from"]), (introduced_b, [DUP], DUP))
        self.assertEqual(first["first-run"]["run"], 200)
        renamed = test(document, P, DUP3)
        self.assertEqual((renamed["introduced"], renamed["previous-names"]), (introduced_b, [DUP, DUP2]))
        self.assertEqual(renamed["first-run"], first["first-run"])
        names = {entry["method"] for entry in document["tests"]}
        self.assertFalse({DUP, DUP2} & names, "the old names move with the method; they are not removed")

    def test_a_reference_that_matches_no_former_test_or_one_still_present_is_rejected(self):
        with History() as history:
            history.chain("C")
            catalog = json.loads((FIXTURE / "D" / f"catalog-{P}-linux-x64.json").read_text())
            for entry in catalog["tests"]:
                if entry["method"] == DUP3:
                    entry["renamed-from"] = f"{P}.RestoreTabsTests.NeverExisted"
                if entry["method"] == SEL:
                    entry["renamed-from"] = K
            path = history.work / "catalog.json"
            path.write_text(json.dumps(catalog))
            code, document, err = history.build("D", [history.candidate("C")], catalogs=[("linux-x64", path)])
        self.assertEqual(code, 1, err)
        self.assertIn(f"names RenamedFrom '{P}.RestoreTabsTests.NeverExisted', which matches 0 former tests", err)
        self.assertIn(f"names RenamedFrom '{K}', which this build still has", err)
        for method in (DUP3, SEL):
            entry = test(document, P, method)
            self.assertEqual((entry["introduced"], entry["introduced-unknown"]), (None, ledger.UNRESOLVED))

    def test_two_methods_claiming_one_former_test_are_both_rejected(self):
        with History() as history:
            history.chain("C")
            catalog = json.loads((FIXTURE / "D" / f"catalog-{P}-linux-x64.json").read_text())
            for entry in catalog["tests"]:
                if entry["method"] == SEL:
                    entry["renamed-from"] = DUP2
            path = history.work / "catalog.json"
            path.write_text(json.dumps(catalog))
            code, document, err = history.build("D", [history.candidate("C")], catalogs=[("linux-x64", path)])
        self.assertEqual(code, 1, err)
        self.assertIn(f"all name RenamedFrom '{DUP2}'", err)
        self.assertEqual(test(document, P, DUP3)["introduced-unknown"], ledger.UNRESOLVED)

    def test_a_rename_without_its_marker_is_a_removal_and_an_addition(self):
        """The spec: "A name comparison alone cannot tell a rename from a removal and an addition." The ledger records
        exactly that, and nothing here claims to catch the missing marker."""
        with History() as history:
            history.chain("C")
            catalog = json.loads((FIXTURE / "D" / f"catalog-{P}-linux-x64.json").read_text())
            for entry in catalog["tests"]:
                entry["renamed-from"] = None
            path = history.work / "catalog.json"
            path.write_text(json.dumps(catalog))
            code, document, err = history.build("D", [history.candidate("C")], catalogs=[("linux-x64", path)])
            facts = history.facts("D")
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, DUP2)["removed"], facts)
        self.assertEqual(test(document, P, DUP3)["introduced"], facts)


class Removal(unittest.TestCase):
    def test_a_method_gone_from_every_catalog_is_removed_and_kept(self):
        with History() as history:
            _, document_c, _ = history.chain("C")
            code, document, err = history.build("D", [history.candidate("C")])
            facts_c, facts_d = history.facts("C"), history.facts("D")
        self.assertEqual(code, 0, err)
        old = test(document_c, P, OLD)
        self.assertEqual((old["removed"], old["targets"], old["introduced-unknown"]), (facts_c, [], ledger.EXISTING))
        self.assertEqual(test(document, P, OLD)["removed"], facts_c, "a removal stays as it was recorded")
        shortcut = test(document, P, WIN)
        self.assertEqual((shortcut["removed"], shortcut["targets"]), (facts_d, []))
        self.assertEqual(shortcut["introduced"]["run"], 200, "a removed method keeps its history")

    def test_a_missing_catalog_never_removes_a_method(self):
        with History() as history:
            history.chain("C")
            code, document, err = history.build("D", [history.candidate("C")], catalogs=[])
        self.assertEqual(code, 1, err)
        self.assertIn(f"no catalog of {P} was read, so {K} is neither present nor removed", err)
        self.assertIsNone(test(document, P, K)["removed"])

    def test_the_methods_of_a_project_gone_from_the_checkout_are_removed(self):
        with History() as history:
            history.chain("C")
            history.git("rm", "-q", "--cached", f"tests/{P}/{P}.csproj")
            code, document, err = history.build("D", [history.candidate("C")], catalogs=[])
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, K)["removed"]["run"], 400)


class Ancestors(unittest.TestCase):
    def test_a_newer_ledger_from_an_unrelated_branch_is_refused(self):
        with History() as history:
            history.chain("C")
            code, side, err = history.build("X", [history.candidate("A")])
            self.assertEqual(code, 0, err)
            self.assertEqual(test(side, P, f"{P}.SideTests.OnlyOnTheSideBranch")["introduced"]["run"], 999)
            code, document, err = history.build("D", [history.candidate("X"), history.candidate("C"),
                                                      history.candidate("B"), history.candidate("A")])
            commits = dict(history.commits)
        self.assertEqual(code, 0, err)
        self.assertEqual(document["ancestor"], {"attempt": 1, "commit": commits["C"], "run": 300})
        self.assertEqual(document["refused"], [{"attempt": 1, "commit": commits["X"], "run": 999,
                                                "reason": f"{commits['X']} is not an ancestor of {commits['D']}"}])
        self.assertNotIn(f"{P}.SideTests.OnlyOnTheSideBranch", {entry["method"] for entry in document["tests"]})

    def test_the_nearest_ancestor_wins_over_an_older_one(self):
        with History() as history:
            history.chain("C")
            code, document, err = history.build("D", [history.candidate("A"), history.candidate("C"), history.candidate("B")])
        self.assertEqual(code, 0, err)
        self.assertEqual(document["ancestor"]["run"], 300)

    def test_a_ledger_that_names_another_build_is_not_verified(self):
        with History() as history:
            history.chain("C")
            forged = history.candidate("C", path=history.work / "ledger-B-1.json")
            code, document, err = history.build("D", [forged, history.candidate("B")])
        self.assertEqual(code, 3, err)
        self.assertIsNone(document)
        self.assertIn("GAP attempt run=300 attempt=1 commit=", err)
        self.assertIn("its ledger names commit", err)


class Gaps(unittest.TestCase):
    def test_a_lost_ledger_is_recovered_once_and_then_no_date_is_invented(self):
        with History() as history:
            history.chain("C")
            lost = history.candidate("C", status=ledger.LOST, reason="ci-record-1 has expired")
            code, document, err = history.build("D", [lost, history.candidate("B")])
            self.assertEqual((code, document), (3, None), err)
            self.assertIn(f"GAP attempt run=300 attempt=1 commit={history.commits['C']} :: the ledger of run 300 attempt 1",
                          err)
            self.assertIn("ci-record-1 has expired; recover it from the archive", err)
            code, document, err = history.build("D", [lost, history.candidate("B")], recovered=True)
            introduced_b = history.facts("B")
        self.assertEqual(code, 1, err)
        self.assertEqual((document["history"], document["ancestor"]["run"]), (ledger.GAP, 200))
        self.assertEqual(len(document["gaps"]), 1)
        for method in (REUSED, SEL, DUP3):
            entry = test(document, P, method)
            self.assertEqual((entry["introduced"], entry["introduced-unknown"], entry["first-run"]),
                             (None, ledger.GAP, None), method)
        self.assertEqual(test(document, P, OLD)["removed"], ledger.UNAVAILABLE)
        self.assertEqual(test(document, P, WIN)["introduced"], introduced_b, "what the ancestor knew is kept")
        self.assertIsNone(test(document, ENTRY, NUL)["first-run"], "it may have run first inside the gap (it did, in C)")

    def test_a_lost_ledger_older_than_the_nearest_ancestor_is_no_gap(self):
        """The nearest verified ancestor's ledger carries everything before it: only a lost ledger between it and this
        build is a gap."""
        with History() as history:
            history.chain("C")
            older = [history.candidate(name, status=ledger.LOST, reason="ci-record-1 has expired") for name in "BA"]
            code, document, err = history.build("D", [history.candidate("C"), *older], archive=None)
        self.assertEqual(code, 0, err)
        self.assertEqual((document["history"], document["ancestor"]["run"], document["gaps"]), ("ancestor", 300, []))

    def test_an_archived_copy_of_the_lost_ledger_closes_the_gap(self):
        with History() as history:
            history.chain("C")
            lost = history.candidate("C", status=ledger.LOST, reason="ci-record-1 has expired")
            code, document, err = history.build("D", [lost, history.candidate("C"), history.candidate("B")], recovered=True)
        self.assertEqual(code, 0, err)
        self.assertEqual((document["history"], document["ancestor"]["run"]), ("ancestor", 300))

    def test_with_no_ancestor_and_a_lost_ledger_every_method_waits_for_recovery(self):
        with History() as history:
            lost = history.candidate("A", status=ledger.LOST, reason="ci-record-1 has expired")
            code, _, err = history.build("B", [lost])
            self.assertEqual(code, 3, err)
            code, document, err = history.build("B", [lost], recovered=True)
        self.assertEqual(code, 1, err)
        self.assertEqual(document["history"], ledger.GAP)
        self.assertEqual({entry["introduced-unknown"] for entry in document["tests"]}, {ledger.GAP})

    def test_runs_that_never_wrote_a_ledger_are_no_gap(self):
        with History() as history:
            history.chain("B")
            code, document, err = history.build("C", [history.candidate("B"),
                                                      history.candidate("C", status=ledger.NO_RECORD),
                                                      history.candidate("A", status=ledger.NO_LEDGER)], attempt=2)
        self.assertEqual(code, 0, err)
        self.assertEqual(document["history"], "ancestor")

    def test_a_commit_missing_from_a_shallow_clone_is_a_gap_never_no_tool(self):
        with History() as history:
            history.chain("D")
            clone = history.root / "shallow"
            history.git("clone", "-q", "--depth", "1", "--branch", "working", f"file://{history.git_dir}", str(clone))
            code, document, err = history.build("E", [history.candidate("D", status=ledger.LOST, reason="expired")],
                                                git=clone, archive=None)
        self.assertEqual((code, document), (3, None), err)
        self.assertIn("the shallow clone cannot tell whether", err)


    def test_expired_history_is_recovered_from_the_archive_or_left_a_gap(self):
        """Every ledger since the script landed has expired on GitHub: a gap, never a first ledger."""
        with History() as history:
            history.chain("C")
            expired = [history.candidate(name, status=ledger.LOST, reason="ci-record-1 has expired") for name in "CBA"]
            code, document, err = history.build("D", expired, archive=None)
            self.assertEqual((code, document), (3, None), err)
            self.assertEqual([line.split(" :: ")[0] for line in err.splitlines() if line.startswith("GAP ")],
                             [f"GAP attempt run={RUNS[name]} attempt=1 commit={history.commits[name]}" for name in "CBA"],
                             "nearest first: recovery may stop at the first it recovers")
            archived = {"runs": [history.candidate("C")], "schema": 1, "source": "archive"}
            code, document, err = history.build("D", expired, archive=archived, recovered=True)
            self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
            self.assertEqual(test(document, P, SEL)["introduced"], history.facts("D"))
            code, document, err = history.build("D", expired, archive=None, recovered=True)
        self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
        self.assertEqual(test(document, P, SEL)["introduced-unknown"], ledger.GAP)

    def test_a_short_lived_branchs_pull_request_takes_its_base_branchs_ancestor(self):
        """A feature branch has no push runs; its pull request's merge checkout descends from working's last build."""
        with History() as history:
            history.chain("D")
            history.git("checkout", "-q", "-b", "feature", history.commits["C"])
            history.commit("F", {"F.txt": "F"})
            history.git("checkout", "-q", "working")
            merge = history.git("commit-tree", "-p", history.commits["D"], "-p", history.commits["F"], "-m",
                                "Merge pull request #777", history.commits["D"] + "^{tree}")
            record = history.record("D", run=777000, checkout=merge, pr=777)
            code, document, err = history.build("D", [history.candidate(name) for name in "DCBA"], record=record,
                                                archive=None, attempt=1, out=history.work / "pr.json")
        self.assertEqual((code, document["ancestor"]["run"], document["commit"]), (0, 400, merge), err)

    def test_verified_ancestors_on_two_lines_of_history_leave_no_nearest(self):
        with History() as history:
            history.chain("B")
            history.build("X", [history.candidate("A")])
            merge = history.git("commit-tree", "-p", history.commits["B"], "-p", history.commits["X"], "-m", "merge",
                                history.commits["B"] + "^{tree}")
            history.commits["M"] = merge
            record = history.record("D", checkout=merge)
            code, _, err = history.build("D", [history.candidate("B"), history.candidate("X")], record=record)
        self.assertEqual(code, 3, err)
        self.assertIn("are on different lines of history", err)


class ProvenLegs(unittest.TestCase):
    """A proven test leg skips its tests: its catalogs and results reach the ledger only in its evidence artifact,
    restored from the proof's run with origin.json at the artifact's root (.github/ci-units.yml `ledger: true`), and
    the test job's files under evidence/ in it, as the job uploads them. The ledger job finds catalogs at
    */test-catalogs/<rid>/*.json and results as tests-<rid>.json, as here."""
    PROOF = {"run": 150, "attempt": 2, "sha": "f" * 40}

    def artifacts(self, history, proven):
        """B's evidence, one artifact per target as the ledger job downloads them; `proven` targets restored with
        origin.json. ([(rid, catalog)], [results])."""
        catalogs, results = [], []
        for rid in TARGETS:
            root = history.work / "ledger-inputs" / f"evidence-{rid}"
            folder = root / "evidence"
            (folder / "test-catalogs" / rid).mkdir(parents=True, exist_ok=True)
            shutil.copyfile(FIXTURE / "B" / f"catalog-{P}-{rid}.json", folder / "test-catalogs" / rid / f"{P}.json")
            shutil.copyfile(FIXTURE / "B" / f"tests-{rid}.json", folder / f"tests-{rid}.json")
            if rid in proven:
                (root / "origin.json").write_text(json.dumps(self.PROOF))
            catalogs.append((rid, folder / "test-catalogs" / rid / f"{P}.json"))
            results.append(folder / f"tests-{rid}.json")
        return catalogs, results

    def build(self, proven):
        with History() as history:
            history.build("A")
            catalogs, results = self.artifacts(history, proven)
            code, document, err = history.build("B", [history.candidate("A")], catalogs=catalogs, results=results,
                                                artifacts=history.work / "ledger-inputs")
            self.assertEqual(code, 0, err)
            return document, history.facts("B")

    def test_a_target_whose_catalog_comes_only_from_a_restored_artifact(self):
        document, _ = self.build(proven={"win-x64"})
        shortcut = test(document, P, WIN)
        self.assertEqual(shortcut["targets"], ["win-x64"], "listed from the restored catalog alone")
        self.assertEqual((shortcut["first-run"]["run"], shortcut["first-run"]["attempt"]), (150, 2),
                         "it first ran in the proof's run, as origin.json says, not in this build")
        self.assertEqual(test(document, P, DUP)["targets"], ["linux-x64", "win-x64"])

    def test_every_leg_proven_gives_the_same_tests_as_every_leg_run(self):
        ran, facts_b = self.build(proven=set())
        proven, _ = self.build(proven=set(TARGETS))
        drop = lambda document: [{key: value for key, value in entry.items() if key != "first-run"}
                                 for entry in document["tests"]]
        self.assertEqual(drop(proven), drop(ran), "the same methods, targets, cases and introductions")
        for entry in proven["tests"]:
            if entry["first-run"] is not None:
                self.assertEqual((entry["first-run"]["run"], entry["first-run"]["attempt"]), (150, 2), entry["method"])
        self.assertEqual(test(ran, P, DUP)["first-run"]["run"], facts_b["run"], "run here, it first ran here")

    def test_results_need_the_artifacts_folder_and_must_be_inside_it(self):
        with History() as history:
            history.build("A")
            catalogs, results = self.artifacts(history, {"win-x64"})
            arguments = ["build", "--ci-record", str(history.record("B")), "--candidates", str(history.work / "none.json"),
                         "--out", str(history.work / "out.json"), "--git", str(history.git_dir), "--results", str(results[0])]
            (history.work / "none.json").write_text(json.dumps(NO_ARCHIVED_LEDGER))
            for more, wanted in (([], "--results needs --artifacts"),
                                 (["--artifacts", str(history.work / "elsewhere")], "is not inside an artifact folder")):
                error = io.StringIO()
                with contextlib.redirect_stderr(error):
                    self.assertEqual(ledger.main(arguments + more), 2)
                self.assertIn(wanted, error.getvalue())


class AttemptInputs(unittest.TestCase):
    """Each attempt uploads a leg's evidence as <name>-<attempt> (`attempt: true`, .github/ci-units.yml) and the ledger job
    downloads every attempt's: the ledger reads, of each, the newest up to its own attempt (eng/ci-record.py
    entries_read), and credits a kept folder without origin.json to the attempt that uploaded it."""

    @staticmethod
    def leg(folder, artifact, rid, text="{}"):
        """(catalog, results) of a leg's evidence artifact downloaded into its own folder."""
        catalog = Path(folder, artifact, "evidence", "test-catalogs", rid, f"{P}.json")
        catalog.parent.mkdir(parents=True)
        catalog.write_text(text)
        results = Path(folder, artifact, "evidence", f"tests-{rid}.json")
        results.write_text(text)
        return [rid, str(catalog)], str(results)

    def test_each_legs_newest_upload_up_to_this_attempt_is_read(self):
        """A leg rerun in attempt 2 is read from attempt 2 only; one not rerun keeps attempt 1's, credited to attempt 1;
        a later attempt's is not read; evidence-linux is never evidence-linux-x64; a folder that is no per-attempt
        artifact, and a catalog outside the artifacts, are kept."""
        with tempfile.TemporaryDirectory() as folder:
            linux1, linux2, linux3 = (self.leg(folder, f"evidence-linux-{n}", "linux-arm64") for n in (1, 2, 3))
            windows = self.leg(folder, "evidence-windows-1", "win-x64")
            target = self.leg(folder, "evidence-linux-x64-2", "linux-x64")
            other = self.leg(folder, "tests-osx-x64", "osx-x64")
            outside = ["osx-arm64", str(FIXTURE / "B" / f"catalog-{P}-linux-x64.json")]
            inputs = [linux1, linux2, linux3, windows, target, other]
            args = types.SimpleNamespace(artifacts=folder, catalog=[c for c, _ in inputs] + [outside],
                                         results=[r for _, r in inputs], rust_list=[], rust_monikers=None)
            catalogs, results, rust_lists, monikers, uploaded = ledger.this_attempts_inputs(
                args, {"run": 500, "attempt": 2, "commit": "c" * 40})
        kept = [linux2, windows, target, other]
        self.assertEqual(catalogs, [c for c, _ in kept] + [outside])
        self.assertEqual(results, [r for _, r in kept])
        self.assertEqual((rust_lists, monikers), ([], None))
        self.assertEqual(uploaded, {"evidence-windows-1": {"run": 500, "attempt": 1, "sha": "c" * 40}})

    def test_each_rust_legs_lists_and_the_monikers_report_are_read_from_its_newest_upload(self):
        """The Rust gate legs' test lists and the monikers report given on the command line are chosen as the catalogs
        and results are: linux-x64's from attempt 2 (rerun), win-x64's from attempt 1 (not rerun), never attempt 1's
        linux-x64 or attempt 3's; a report in a folder this attempt does not read is no report; a list outside the
        artifacts is kept."""
        with tempfile.TemporaryDirectory() as folder:
            def rust(artifact, name="coverage"):
                path = Path(folder, artifact, f"{name}.nextest-list.json")
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("{}")
                return path
            linux1, linux2, linux3 = (["linux-x64", str(rust(f"evidence-rust-linux-x64-{n}"))] for n in (1, 2, 3))
            windows = ["win-x64", str(rust("evidence-rust-win-x64-1"))]
            outside = ["osx-arm64", str(FIXTURE / "B" / "nextest-list-linux-x64.json")]
            facts_ = {"run": 500, "attempt": 2, "commit": "c" * 40}
            for report, wanted in ((Path(folder, "evidence-rust-linux-x64-2", "rust-monikers.json"), True),
                                   (Path(folder, "evidence-rust-linux-x64-1", "rust-monikers.json"), False),
                                   (Path(folder, "evidence-rust-linux-x64-3", "rust-monikers.json"), False)):
                with self.subTest(report=report.parent.name):
                    report.write_text("{}")
                    args = types.SimpleNamespace(artifacts=folder, catalog=[], results=[], rust_monikers=str(report),
                                                 rust_list=[linux1, linux2, linux3, windows, outside])
                    _, _, rust_lists, monikers, uploaded = ledger.this_attempts_inputs(args, facts_)
                    self.assertEqual(rust_lists, [linux2, windows, outside])
                    self.assertEqual(monikers, str(report) if wanted else None)
                    self.assertEqual(uploaded, {"evidence-rust-win-x64-1": {"run": 500, "attempt": 1, "sha": "c" * 40}})

    def test_without_artifacts_nothing_is_chosen_and_without_an_attempt_the_build_is_refused(self):
        args = types.SimpleNamespace(artifacts=None, catalog=[["linux-x64", "c.json"]], results=[],
                                     rust_list=[["linux-x64", "l.json"]], rust_monikers="m.json")
        self.assertEqual(ledger.this_attempts_inputs(args, {"run": 500, "attempt": 1, "commit": "c" * 40}),
                         ([["linux-x64", "c.json"]], [], [["linux-x64", "l.json"]], "m.json", {}))
        with tempfile.TemporaryDirectory() as folder:
            args = types.SimpleNamespace(artifacts=folder, catalog=[], results=[], rust_list=[], rust_monikers=None)
            with self.assertRaises(ledger.Refused):
                ledger.this_attempts_inputs(args, {"run": 500, "attempt": None, "commit": "c" * 40})

    def test_a_rerun_dates_a_leg_it_did_not_rerun_to_its_own_attempt(self):
        """Through the command line, attempt 2 of B: linux-x64's evidence from attempt 1 (not rerun), win-x64's from
        attempt 2; attempt 1's win-x64 and a later attempt's linux-x64 hold unreadable files, which would stop the build
        if they were read."""
        with History() as history:
            history.build("A")
            inputs = history.work / "ledger-inputs"
            results = []
            for artifact, rid in (("evidence-linux-x64-1", "linux-x64"), ("evidence-windows-2", "win-x64")):
                (inputs / artifact).mkdir(parents=True)
                results.append(Path(shutil.copy(FIXTURE / "B" / f"tests-{rid}.json", inputs / artifact)))
            for artifact, rid in (("evidence-windows-1", "win-x64"), ("evidence-linux-x64-3", "linux-x64")):
                (inputs / artifact).mkdir(parents=True)
                (inputs / artifact / f"tests-{rid}.json").write_text("{}")
                results.append(inputs / artifact / f"tests-{rid}.json")
            code, document, err = history.build("B", [history.candidate("A")], attempt=2, results=results,
                                                artifacts=inputs)
            run = history.facts("B")["run"]
        self.assertEqual(code, 0, err)
        self.assertEqual((test(document, P, DUP)["first-run"]["run"], test(document, P, DUP)["first-run"]["attempt"]),
                         (run, 1), "linux-x64 ran it in attempt 1, which the rerun kept")
        self.assertEqual((test(document, P, WIN)["first-run"]["run"], test(document, P, WIN)["first-run"]["attempt"]),
                         (run, 2), "win-x64 ran it again in attempt 2")


class Inputs(unittest.TestCase):
    def test_a_candidate_with_a_misspelt_status_stops_the_build(self):
        """Status "readable" (the real value is "ledger") once made the ledger fall back to existing-working-history
        without a word: it is refused."""
        with History() as history:
            history.build("A")
            code, document, err = history.build("B", [dict(history.candidate("A"), status="readable")])
        self.assertEqual((code, document), (2, None), err)
        self.assertIn("run 100 attempt 1 has the status 'readable'", err)

    def test_a_rust_test_whose_monikers_are_unavailable_is_a_problem(self):
        with History() as history:
            report = rust_test_monikers.read(FIXTURE / "rust")
            report["malformed"] = [{"binary": CORE, "file": "version_tests.rs", "line": 9, "test": RO, "text": "Version_R1"}]
            history.build("A")
            history.monikers(report)
            code, document, err = history.build("B", [history.candidate("A")])
        self.assertEqual(code, 1, err)
        self.assertIn(f"the monikers of {CORE} {RO} are unavailable", err)
        self.assertEqual(test(document, CORE, RO)["monikers"], [])


    def test_a_record_with_no_commit_cannot_give_a_ledger(self):
        with History() as history:
            record = history.record("B", checkout="unavailable")
            code, document, err = history.build("B", record=record)
        self.assertEqual((code, document), (2, None))
        self.assertIn("names no commit for this build", err)

    def test_an_unreadable_source_part_stays_unavailable_never_guessed(self):
        with History() as history:
            history.build("A")
            path = history.work / "record.json"
            path.write_text(json.dumps({"schema": 1, "run": {"id": 200, "attempt": 1, "created": "unavailable"},
                                        "source": {"pr": "unavailable", "checkout": history.commits["B"], "work": "unavailable"}}))
            code, document, err = history.build("B", [history.candidate("A")], record=path)
        self.assertEqual(code, 0, err)
        introduced = test(document, P, DUP)["introduced"]
        self.assertEqual((introduced["date"], introduced["pr"], introduced["work"]), ("unavailable",) * 3)

    def test_the_command_runs_as_ci_runs_it(self):
        with History() as history:
            listing = history.work / "candidates.json"
            listing.write_text(json.dumps(NO_ARCHIVED_LEDGER))
            out = history.work / "out" / "test-ledger.json"
            result = subprocess.run([sys.executable, "-IB", str(SCRIPT), "build", "--ci-record", str(history.record("A")),
                                     "--candidates", str(listing), "--catalog", "linux-x64",
                                     str(FIXTURE / "A" / f"catalog-{P}-linux-x64.json"), "--results",
                                     str(FIXTURE / "A/tests-linux-x64.json"), "--artifacts", str(FIXTURE / "A"),
                                     "--out", str(out), "--git", str(history.git_dir)],
                                    capture_output=True, text=True)
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(ledger.shape_problems(json.loads(out.read_text())), [])
        self.assertIn("methods, history existing-working-history", result.stderr)

    def test_the_shape_check_refuses_what_is_not_a_ledger(self):
        self.assertEqual(ledger.shape_problems({"schema": 1, "commit": "a" * 40, "run": {"id": 1, "attempt": 1},
                                                "tests": [{"project": "p", "method": "m"}]}), [])
        self.assertEqual(len(ledger.shape_problems({"schema": 1, "commit": "x", "run": {}, "tests": [{"method": 1}]})), 3)
        self.assertEqual(ledger.shape_problems([]), ["test-ledger.json is not a schema 1 test ledger."])


RUST_RENAMES, RUST_MOVES = FIXTURE / "rust-renames", FIXTURE / "rust-moves"
SESSION = "session::tests::"
INTEGRATION, CRASH = "denice-entry::real_entry", "restores_after_crash"


class CommitWalk(unittest.TestCase):
    """History GitHub no longer lists at all: HEAD's first-parent ancestors that hold eng/test-ledger.py and that no
    candidate names are one gap of commits, looked up in the archive's commit index, never a first ledger."""

    def test_runs_github_no_longer_lists_are_looked_up_by_commit_nearest_first(self):
        with History() as history:
            history.chain("C")
            gaps = history.work / "gaps.json"
            code, document, err = history.build("D", [], archive=None, gaps=gaps)
            commits = [history.commits[name] for name in "CBA"]
            self.assertEqual((code, document), (3, None), err)
            self.assertEqual(ledger.read_gaps(gaps), ([], commits), "P predates the script: the walk stops there")
            self.assertEqual(json.loads(gaps.read_text())["head"], history.commits["D"])
            indexed = {"runs": [history.candidate("C")], "schema": 1, "source": "archive"}
            code, document, err = history.build("D", [], archive=indexed, recovered=True)
            self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
            code, document, err = history.build("D", [], archive=None, recovered=True)
        self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
        self.assertIn("first-parent ancestors of this build hold eng/test-ledger.py", document["gaps"][0])

    def test_a_listed_run_is_left_to_its_attempt_and_the_rest_are_walked(self):
        with History() as history:
            history.chain("C")
            gaps = history.work / "gaps.json"
            lost_b = history.candidate("B", status=ledger.LOST, reason="ci-record-1 has expired")
            code, _, err = history.build("D", [lost_b], archive=None, gaps=gaps)
            self.assertEqual(code, 3, err)
            self.assertEqual(ledger.read_gaps(gaps), ([(200, 1)], [history.commits["C"], history.commits["A"]]))

    def test_no_build_at_c_while_githubs_listing_is_complete_gives_d_the_date(self):
        """B has a ledger and GitHub lists push runs back to A's, none at C: no build ran at C, so a test C added is
        first held by D, and D's date is the right one."""
        with History() as history:
            history.chain("B")
            code, document, err = history.build("D", [history.candidate("B")], oldest="A")
            facts_d = history.facts("D")
        self.assertEqual((document["history"], document["ancestor"]["run"], document["gaps"]), ("ancestor", 200, []))
        self.assertEqual(test(document, P, REUSED)["introduced"], facts_d, "added at C, first built at D")
        # D's rename of the name C gave its test finds no former test: no build ever recorded that name.
        self.assertEqual(code, 1, err)
        self.assertIn("names RenamedFrom 'Denice.Tests.RestoreTabsTests.DuplicateAddressesReopenSeparately', which "
                      "matches 0 former tests", err)

    def test_a_run_deleted_after_b_makes_c_a_gap_never_ds_date(self):
        """B is still listed and GitHub's listing reaches back to A, but run number 4 is missing: C may have been built
        by that deleted run. The approved archive is keyed by run id, which a deleted run no longer gives, so without
        the pending commit index C cannot be recovered: C's test gets no date, and the step fails as a gap does."""
        with History() as history:
            history.chain("B")
            gaps = history.work / "gaps.json"
            code, document, err = history.build("D", [history.candidate("B")], oldest="A", deleted=[4], gaps=gaps)
            self.assertEqual((code, document), (3, None), err)
            self.assertEqual(ledger.read_gaps(gaps), ([], [history.commits["C"]]))
            code, document, err = history.build("D", [history.candidate("B")], oldest="A", deleted=[4], recovered=True)
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, ledger.GAP, 200), err)
        self.assertEqual((test(document, P, REUSED)["introduced"], test(document, P, REUSED)["introduced-unknown"]),
                         (None, ledger.GAP), "never D's date")
        self.assertIn("gap after recovery", err)

    def test_no_run_at_c_older_than_githubs_listing_is_a_gap_never_ds_date(self):
        """B's ledger is known but GitHub lists no push run at all (its history deleted): C may have had a build."""
        with History() as history:
            history.chain("B")
            gaps = history.work / "gaps.json"
            code, document, err = history.build("D", [history.candidate("B")], gaps=gaps)
            self.assertEqual((code, document), (3, None), err)
            self.assertEqual(ledger.read_gaps(gaps), ([], [history.commits["C"]]))
            code, document, err = history.build("D", [history.candidate("B")], recovered=True)
        self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
        self.assertEqual(test(document, P, REUSED)["introduced-unknown"], ledger.GAP, "never D's date")

class UnfinishedBuilds(unittest.TestCase):
    """B has a ledger and GitHub lists push runs back to A's with none missing, so with no run at C a test C added gets
    D's date (CommitWalk). When C's push run is listed but has not finished, or its attempt was cancelled before it left
    a ledger, C had no build to date that test from: a gap naming C's run, never D's date, and nothing waits for it."""

    def assert_gap_never_ds_date(self, history, c_attempt, line):
        gaps = history.work / "gaps.json"
        code, document, err = history.build("D", [c_attempt, history.candidate("B")], oldest="A", gaps=gaps)
        self.assertEqual((code, document), (3, None), err)
        self.assertIn(line.format(commit=history.commits["C"]), err)
        self.assertEqual(ledger.read_gaps(gaps), ([], []), "no attempt or commit for the archive to recover")
        code, document, err = history.build("D", [c_attempt, history.candidate("B")], oldest="A", recovered=True)
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, ledger.GAP, 200), err)
        self.assertEqual((test(document, P, REUSED)["introduced"], test(document, P, REUSED)["introduced-unknown"]),
                         (None, ledger.GAP), "added at C: never D's date")
        self.assertEqual(test(document, P, SEL)["introduced-unknown"], ledger.GAP, "D's own test waits too")
        self.assertEqual(len(document["gaps"]), 1)
        self.assertIn("gap after recovery", err)
        return document

    def test_overlap_c_still_running_is_a_gap_naming_its_run(self):
        with History() as history:
            history.chain("B")
            self.assert_gap_never_ds_date(history, history.unfinished("C"),
                                          "GAP unfinished run=300 number=4 attempt=1 status=in_progress conclusion=None "
                                          "commit={commit} :: ")

    def test_completion_the_next_build_after_c_finishes_takes_cs_dates(self):
        """A pull request's run builds D while C's run is still running: its ledger has the gap. Pull request runs
        are never candidates (only the branch's push runs are), so the next build lists C's finished run and its ledger,
        and dates C's test from C and D's from D."""
        with History() as history:
            history.chain("B")
            record = history.record("D", run=777000, pr=777)
            code, document, err = history.build("D", [history.unfinished("C"), history.candidate("B")], oldest="A",
                                                record=record, recovered=True, out=history.work / "pr.json")
            self.assertEqual((code, test(document, P, REUSED)["introduced-unknown"]), (1, ledger.GAP), err)
            code, _, err = history.build("C", [history.candidate("B"), history.candidate("A")])
            self.assertEqual(code, 0, err)
            code, document, err = history.build("D", [history.candidate("C"), history.candidate("B")], oldest="A")
            facts_c, facts_d = history.facts("C"), history.facts("D")
        self.assertEqual((code, document["history"], document["ancestor"]["run"], document["gaps"]),
                         (0, "ancestor", 300, []), err)
        self.assertEqual(test(document, P, REUSED)["introduced"], facts_c, "C's test keeps C's date")
        self.assertEqual(test(document, P, SEL)["introduced"], facts_d)

    def reread(self, history, status, conclusion):
        """The ledger job's reread for D, with C's run 300 attempt 1 as GitHub now has it; its candidates file."""
        gaps = history.work / "gaps.json"
        story.history.write_json(gaps, {"branch": "working", "gaps": [story.history.unfinished_gap(history.unfinished("C"))],
                                        "head": history.commits["D"], "history": ledger.GAP, "schema": 1})
        run = story.github_run(RUNS["C"], history.commits["C"], number=4, status=status, conclusion=conclusion)
        folder = story.record_artifact(history.work / "artifact-C-1", RUNS["C"], 1, history.work / "ledger-C-1.json")
        github = story.FakeGitHub({RUNS["C"]: {"run": run, "artifacts": [{"name": "ci-record-1", "expired": False}],
                                               "folders": {"ci-record-1": folder}}}, attempts={(RUNS["C"], 1): run})
        out = history.work / "reread" / "reread.json"
        story.history.reread(github, gaps, out, io.StringIO())
        return out

    def test_the_reread_finds_c_finished_and_dates_its_test_from_c(self):
        """D's run started while C's was running; by D's ledger job C has finished with its ledger: one second read of
        that attempt fills the gap, C's test is dated from C and D's from D."""
        with History() as history:
            history.chain("C")
            reread = self.reread(history, "completed", "success")
            code, document, err = history.build("D", [history.unfinished("C"), history.candidate("B")], oldest="A",
                                                extra=[reread])
            facts_c, facts_d = history.facts("C"), history.facts("D")
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
        self.assertEqual(test(document, P, REUSED)["introduced"], facts_c)
        self.assertEqual(test(document, P, SEL)["introduced"], facts_d)

    def test_a_reread_that_finds_c_still_running_keeps_the_gap(self):
        with History() as history:
            history.chain("C")
            reread = self.reread(history, "in_progress", None)
            code, document, err = history.build("D", [history.unfinished("C"), history.candidate("B")], oldest="A",
                                                extra=[reread], recovered=True)
        self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
        self.assertEqual(test(document, P, REUSED)["introduced-unknown"], ledger.GAP, "never D's date")

    def test_c_cancelled_while_queued_never_built_so_d_holds_its_test_first(self):
        """C's run was cancelled before any job of it started (GitHub's jobs listing shows no step or runner): C was
        never built, so D, the first build that holds C's test, dates it (as when no run is listed at C)."""
        with History() as history:
            history.chain("B")
            queued = dict(history.candidate("C", status=ledger.NO_RECORD, reason="cancelled before any job started "
                                            "(no-record: GitHub lists no ci-record-1 artifact)"),
                          **{"github-status": "completed", "github-conclusion": "cancelled", "number": 4})
            code, document, err = history.build("D", [queued, history.candidate("B")], oldest="A")
            facts_d = history.facts("D")
        self.assertEqual((document["history"], document["ancestor"]["run"], document["gaps"]), ("ancestor", 200, []), err)
        self.assertEqual(test(document, P, REUSED)["introduced"], facts_d)

    def test_cancellation_c_cancelled_before_its_ledger_is_a_gap_never_a_build(self):
        with History() as history:
            history.chain("B")
            cancelled = history.unfinished("C", why=ledger.CANCELLED, github_status="completed",
                                           conclusion="cancelled")
            self.assert_gap_never_ds_date(history, cancelled,
                                          "GAP unfinished run=300 number=4 attempt=1 status=completed "
                                          "conclusion=cancelled commit={commit} :: ")


class CancelledNeverBackdates(unittest.TestCase):
    """A cancelled attempt that left no ledger gives no date to anything: between the nearest ancestor and the build it
    is a gap (no date), older than the nearest ancestor it is no gap and the nearest ancestor's ledger dates what came
    before; for a push run and for a pull request's own run alike. Every introduction comes from a verified ledger or the
    build itself, never from the cancelled attempt."""

    def cancelled(self, history, name, attempt=1):
        return history.unfinished(name, why=ledger.CANCELLED, github_status="completed", conclusion="cancelled",
                                  attempt=attempt)

    def introductions(self, document):
        return {(entry["introduced"]["run"], entry["introduced"]["attempt"]) for entry in document["tests"]
                if entry["introduced"] is not None}

    def build(self, history, candidates, pull_request, recovered=False):
        record = history.record("D", run=777000, pr=777) if pull_request else None
        out = history.work / ("pr.json" if pull_request else "ledger-D-1.json")
        return history.build("D", candidates, oldest="A", record=record, out=out, recovered=recovered)

    def test_on_the_ancestor_chain_it_is_a_gap_and_dates_nothing(self):
        for pull_request in (False, True):
            with self.subTest(pull_request=pull_request), History() as history:
                history.chain("B")
                code, document, err = self.build(history, [self.cancelled(history, "C"), history.candidate("B")],
                                                 pull_request, recovered=True)
                self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
                for method in (REUSED, SEL):
                    self.assertIsNone(test(document, P, method)["introduced"], method)
                self.assertNotIn((300, 1), self.introductions(document))
                self.assertLessEqual(self.introductions(document), {(200, 1)}, "only B's verified ledger dates anything")

    def test_older_than_the_nearest_ancestor_it_is_no_gap_and_dates_nothing(self):
        for pull_request in (False, True):
            with self.subTest(pull_request=pull_request), History() as history:
                history.chain("C")
                own = (777000, 1) if pull_request else (400, 1)
                code, document, err = self.build(history, [history.candidate("C"), self.cancelled(history, "B", 2)],
                                                 pull_request)
                self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
                self.assertEqual(test(document, P, REUSED)["introduced"], history.facts("C"))
                self.assertEqual((test(document, P, SEL)["introduced"]["run"],
                                  test(document, P, SEL)["introduced"]["attempt"]), own)
                self.assertNotIn((200, 2), self.introductions(document))
                self.assertLessEqual(self.introductions(document), {(200, 1), (300, 1), own})


class IncompleteBaseline(unittest.TestCase):
    """C builds while B's push run is still running, so C's ledger records a gap (history-gap). B then finishes. A
    ledger known incomplete is no evidence that the history before it was complete: it is never a baseline, the build
    after it fails naming it until C is rerun successfully, and skipping it never dates a test from a later build.
    B's test here is the Rust release_outranks_its_own_pre_release, which D still has; D drops B's Shortcut."""

    def gap_ledger_of_c(self, history):
        history.chain("A")
        code, document, err = history.build("C", [history.unfinished("B"), history.candidate("A")], recovered=True)
        self.assertEqual((code, document["history"]), (1, ledger.GAP), err)
        for project, method in ((CORE, RO), (P, REUSED)):
            self.assertEqual(test(document, project, method)["introduced-unknown"], ledger.GAP, method)
        code, _, err = history.build("B", [history.candidate("A")])
        self.assertEqual(code, 0, err)

    def assert_no_date_since_a(self, document):
        for project, method in ((CORE, RO), (P, REUSED), (P, SEL)):
            entry = test(document, project, method)
            self.assertEqual((entry["introduced"], entry["introduced-unknown"]), (None, ledger.GAP), method)
        self.assertNotIn((P, WIN), {(entry["project"], entry["method"]) for entry in document["tests"]},
                         "Shortcut came and went inside the gap (B added it, D dropped it) and A's ledger, the baseline, "
                         "never had it: no entry, so no date")

    def test_the_next_build_fails_naming_the_incomplete_ledger_and_gives_no_false_date(self):
        with History() as history:
            self.gap_ledger_of_c(history)
            candidates = [history.candidate("C"), history.candidate("B"), history.candidate("A")]
            code, document, err = history.build("D", candidates, oldest="A")
            self.assertEqual((code, document), (3, None), err)
            self.assertIn(f"GAP incomplete run=300 attempt=1 commit={history.commits['C']} :: ", err)
            self.assertIn("a successful rerun of run 300 is required", err)
            code, document, err = history.build("D", candidates, oldest="A", recovered=True)
            facts_b = history.facts("B")
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, ledger.GAP, 200), err)
        self.assertEqual(test(document, P, WIN)["introduced"], facts_b, "B's test is dated from B, its own build")
        self.assertEqual(test(document, CORE, RO)["introduced"], facts_b)
        for method in (REUSED, SEL):
            self.assertEqual(test(document, P, method)["introduced-unknown"], ledger.GAP, "never D's date")

    def test_skipping_the_incomplete_ledger_without_bs_result_gives_no_date(self):
        with History() as history:
            self.gap_ledger_of_c(history)
            for listed in ([history.candidate("C"), history.unfinished("B"), history.candidate("A")],
                           [history.candidate("C"), history.candidate("A")]):
                code, document, err = history.build("D", listed, oldest="A", recovered=True)
                self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, ledger.GAP, 100), err)
                self.assert_no_date_since_a(document)

    def test_a_successful_rerun_of_c_dates_b_from_b_and_c_from_c_and_is_the_next_baseline(self):
        with History() as history:
            self.gap_ledger_of_c(history)
            code, document, err = history.build("C", [history.candidate("C"), history.candidate("B"),
                                                      history.candidate("A")], attempt=2, oldest="A")
            self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 200), err)
            self.assertEqual(test(document, P, WIN)["introduced"], history.facts("B"))
            self.assertEqual(test(document, CORE, RO)["introduced"], history.facts("B"))
            self.assertEqual(test(document, P, REUSED)["introduced"], history.facts("C", attempt=2))
            candidates = [history.candidate("C", attempt=2), history.candidate("C"), history.candidate("B"),
                          history.candidate("A")]
            code, document, err = history.build("D", candidates, oldest="A")
            facts = {name: history.facts(name) for name in "BD"}
            facts_c2 = history.facts("C", attempt=2)
        self.assertEqual((code, document["history"], document["ancestor"]), (0, "ancestor", {
            "attempt": 2, "commit": facts_c2["commit"], "run": 300}), err)
        self.assertEqual([test(document, P, method)["introduced"] for method in (WIN, REUSED, SEL)],
                         [facts["B"], facts_c2, facts["D"]])


class RustStory:
    """Builds of a Rust story from its sources: eng/fixtures/test-ledger/<story>/<build>/rust/ is each build's Rust
    workspace, read by eng/rust-test-monikers.py into the report the ledger takes, beside the build's nextest list and
    results. E is D's sources built again."""
    STORY = None

    def build(self, history, name, candidates, source=None, tree=None):
        """One build from its Rust sources: the monikers report of `tree` (default: the build's fixture workspace), the
        build's nextest list (for another tree, the list of the tests the report names) and its results."""
        folder = self.STORY / (source or name)
        report = rust_test_monikers.read(tree or folder / "rust")
        monikers = history.work / f"rust-monikers-{name}.json"
        monikers.write_text(json.dumps(report))
        listing = folder / "nextest-list-linux-x64.json"
        if tree is not None:
            listing = history.work / f"nextest-list-{name}.json"
            listing.write_text(json.dumps({"rust-build-meta": {}, "test-count": sum(map(len, report["tests"].values())),
                                           "rust-suites": {binary: {"binary-id": binary, "status": "listed", "testcases": {
                                               test: {"kind": "test", "ignored": False, "filter-match": {"status": "matches"}}
                                               for test in tests}} for binary, tests in report["tests"].items()}}))
        else:
            listed = json.loads(listing.read_text())["rust-suites"]
            self.assertEqual({b: sorted(s["testcases"]) for b, s in listed.items()},
                             {b: sorted(t) for b, t in report["tests"].items()}, "the sources and the list agree")
        results = [] if tree is not None else [folder / "rust-tests-linux-x64.json"]
        return history.build(name, candidates, catalogs=[], results=results, monikers=monikers, rust_list=listing)

    def chain(self, history, upto="E"):
        documents = {}
        for name, before in (("A", None), ("B", "A"), ("C", "B"), ("D", "C"), ("E", "D")):
            code, documents[name], err = self.build(history, name, [history.candidate(before)] if before else [],
                                                    source="D" if name == "E" else None)
            self.assertEqual(code, 0, (name, err))
            if name == upto:
                return documents

    def variant(self, history, source, edits):
        """A copy of a build's Rust workspace with some files edited: {path in the workspace: edit(text)}."""
        tree = history.work / f"variant-{source}"
        shutil.rmtree(tree, ignore_errors=True)
        shutil.copytree(self.STORY / source / "rust", tree)
        for name, edit in edits.items():
            path = tree / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(edit(path.read_text() if path.exists() else ""))
        return tree


SESSION_TESTS = "crates/denice-core/src/session_tests.rs"


class RustRenames(RustStory, unittest.TestCase):
    """The spec's Rust rename form, from the source lines to the ledger: "a Rust test names it with a /// RenamedFrom:
    <old test path> comment immediately above the test ... the previous name must match exactly one former test, a
    wrong or ambiguous reference is rejected, and the marker may stay on later builds without changing the history".
    eng/fixtures/test-ledger/rust-renames/<build>/rust/ is each build's Rust workspace, read by eng/rust-test-monikers.py
    into the report the ledger takes, beside the build's nextest list and results:
      A  keeps_order (the history already merged)
      B  adds duplicate_addresses (Checks: tabs-r3)
      C  renames it to duplicate_tabs (RenamedFrom: session::tests::duplicate_addresses)
      D  renames it to duplicate_tabs_reopen (RenamedFrom: session::tests::duplicate_tabs)
      E  D's sources again: the marker stays."""

    STORY = RUST_RENAMES

    def test_one_rename_keeps_the_history(self):
        with History() as history:
            documents = self.chain(history, "C")
            introduced_b = history.facts("B")
        renamed = test(documents["C"], CORE, SESSION + "duplicate_tabs")
        self.assertEqual((renamed["introduced"], renamed["previous-names"], renamed["renamed-from"], renamed["language"]),
                         (introduced_b, [SESSION + "duplicate_addresses"], SESSION + "duplicate_addresses", "rust"))
        self.assertEqual(renamed["first-run"]["run"], 200)
        self.assertEqual(renamed["monikers"], ["tabs-r3"])
        self.assertNotIn(SESSION + "duplicate_addresses", {entry["method"] for entry in documents["C"]["tests"]},
                         "the old name moves with the test; it is not removed")

    def test_a_chain_of_two_renames_across_three_builds(self):
        with History() as history:
            documents = self.chain(history, "D")
            introduced_b = history.facts("B")
        chained = test(documents["D"], CORE, SESSION + "duplicate_tabs_reopen")
        self.assertEqual((chained["introduced"], chained["previous-names"]),
                         (introduced_b, [SESSION + "duplicate_addresses", SESSION + "duplicate_tabs"]))
        self.assertEqual(chained["first-run"], test(documents["B"], CORE, SESSION + "duplicate_addresses")["first-run"])

    def test_the_marker_left_on_a_later_build_changes_nothing(self):
        with History() as history:
            documents = self.chain(history, "E")
        self.assertEqual(documents["E"]["tests"], documents["D"]["tests"])
        self.assertEqual(test(documents["E"], CORE, SESSION + "duplicate_tabs_reopen")["renamed-from"],
                         SESSION + "duplicate_tabs")

    def test_a_wrong_reference_is_rejected(self):
        """No former test of that name in the test's own binary: a name that never existed, and a name that exists only
        in another binary (a Rust rename stays inside its test binary)."""
        with History() as history:
            self.chain(history, "B")
            tree = self.variant(history, "C", {SESSION_TESTS: lambda text: text.replace("RenamedFrom: session::tests::duplicate_addresses",
                                                                         "RenamedFrom: session::tests::never_existed")})
            entry = tree / "crates/denice-entry/src/main.rs"
            entry.write_text(entry.read_text().replace("fn starts() {}", "fn starts() {}\n\n    /// RenamedFrom: "
                                                       "session::tests::keeps_order\n    #[test]\n    fn moved() {}"))
            code, document, err = self.build(history, "C", [history.candidate("B")], tree=tree)
        self.assertEqual(code, 1, err)
        self.assertIn(f"{CORE} {SESSION}duplicate_tabs names RenamedFrom '{SESSION}never_existed', which matches 0 former "
                      "tests, not exactly one", err)
        self.assertIn(f"{ENTRY} tests::moved names RenamedFrom '{SESSION}keeps_order', which matches 0 former tests", err)
        for project, method in ((CORE, SESSION + "duplicate_tabs"), (ENTRY, "tests::moved")):
            entry = test(document, project, method)
            self.assertEqual((entry["introduced"], entry["introduced-unknown"]), (None, ledger.UNRESOLVED))

    def test_an_ambiguous_reference_is_rejected(self):
        """Two tests claiming one former name: neither takes its history."""
        with History() as history:
            self.chain(history, "B")
            tree = self.variant(history, "C", {SESSION_TESTS: lambda text: text + "\n/// RenamedFrom: session::tests::duplicate_addresses\n"
                                                                    "#[test]\nfn duplicate_tabs_too() {}\n"})
            code, document, err = self.build(history, "C", [history.candidate("B")], tree=tree)
        self.assertEqual(code, 1, err)
        self.assertIn(f"all name RenamedFrom '{SESSION}duplicate_addresses'", err)
        for method in ("duplicate_tabs", "duplicate_tabs_too"):
            self.assertEqual(test(document, CORE, SESSION + method)["introduced-unknown"], ledger.UNRESOLVED)

    def test_a_rejected_renamed_from_line_leaves_the_test_unresolved(self):
        with History() as history:
            self.chain(history, "B")
            tree = self.variant(history, "C", {SESSION_TESTS: lambda text: text.replace(
                "/// RenamedFrom: session::tests::duplicate_addresses\n",
                "/// RenamedFrom: session::tests::duplicate_addresses\n/// RenamedFrom: session::tests::keeps_order\n")})
            code, document, err = self.build(history, "C", [history.candidate("B")], tree=tree)
        self.assertEqual(code, 1, err)
        self.assertIn("the test has 2 RenamedFrom lines; a test is renamed from one name", err)
        renamed = test(document, CORE, SESSION + "duplicate_tabs")
        self.assertEqual((renamed["renamed-from"], renamed["introduced-unknown"]), ("unavailable", ledger.UNRESOLVED))

    def test_a_rename_without_its_marker_is_a_removal_and_a_new_test(self):
        """The spec: "A rename without its marker cannot be inferred reliably and appears as one removal and one new
        test". The ledger records exactly that and infers nothing."""
        with History() as history:
            self.chain(history, "B")
            tree = self.variant(history, "C", {SESSION_TESTS: lambda text: text.replace(
                "/// RenamedFrom: session::tests::duplicate_addresses\n", "")})
            code, document, err = self.build(history, "C", [history.candidate("B")], tree=tree)
            facts_c = history.facts("C")
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, CORE, SESSION + "duplicate_addresses")["removed"], facts_c)
        self.assertEqual(test(document, CORE, SESSION + "duplicate_tabs")["introduced"], facts_c)



ROUND_TRIP = FIXTURE / "rename-round-trip"
TABS, EVERY_TAB, ORDER = f"{P}.RestoreTabsTests.ReopensTabs", f"{P}.RestoreTabsTests.ReopensEveryTab", f"{P}.RestoreTabsTests.KeepsOrder"
RUST_TABS, RUST_EVERY_TAB = SESSION + "reopens_tabs", SESSION + "reopens_every_tab"


class RenameRoundTrip(unittest.TestCase):
    """eng/fixtures/test-ledger/rename-round-trip/: one C# test and one Rust test renamed there and back by explicit
    markers, each build's inputs in <build>/ and the ledger it gives in expected/<build>.test-ledger.json (the website
    reads the same files):
      A  the first ledger: KeepsOrder, keeps_order and starts only
      B  adds ReopensTabs (C#) and session::tests::reopens_tabs (Rust), Checks: tabs-r3
      C  renames them to ReopensEveryTab / reopens_every_tab (RenamedFrom the first names)
      D  renames them back (RenamedFrom the second names)
      E  renames them to the second names again.
    The test keeps B's identity, introduction and first run throughout; previous-names holds each earlier name once,
    never the current name, oldest last use first. Two more stories (DeniceCloud: "An unambiguous explicit B → A rename
    retains B's identity even when an unrelated old A existed. ... Never merge two identities based on a name. If the
    same active name has conflicting claims, reject ambiguity."):
      onto-removed/  after B, C drops ReopensTabs and adds ReopensEveryTab with no marker (a new test); D renames it,
                     RenamedFrom ReopensEveryTab, to ReopensTabs: it keeps C's identity, and the removed ReopensTabs
                     entry is replaced (its history stays in the ledgers of B and C)
      ambiguous/     after B, kept-and-claimed keeps ReopensTabs and adds ReopensEveryTab RenamedFrom ReopensTabs;
                     two-claims drops it and adds two tests both RenamedFrom it: each claim is refused.
    The same for the Rust test. WRITE_EXPECTED=1 rewrites the expected files."""

    def compare(self, documents, folder):
        for name, document in documents.items():
            expected = folder / "expected" / f"{name}.test-ledger.json"
            if os.environ.get("WRITE_EXPECTED") == "1":
                expected.parent.mkdir(exist_ok=True)
                expected.write_text(json.dumps(document, indent=1, sort_keys=True) + "\n")
            with self.subTest(build=name):
                self.assertEqual(document, json.loads(expected.read_text()))

    def build(self, history, name, candidates, folder=None):
        folder = folder or ROUND_TRIP / name
        monikers = history.work / f"rust-monikers-{name}.json"
        monikers.write_text(json.dumps(rust_test_monikers.read(folder / "rust")))
        return history.build(name, candidates, catalogs=[("linux-x64", folder / f"catalog-{P}-linux-x64.json")],
                             results=[folder / "tests-linux-x64.json", folder / "rust-tests-linux-x64.json"],
                             rust_list=folder / "nextest-list-linux-x64.json", monikers=monikers)

    def chain(self, history):
        documents, done = {}, []
        for name in "ABCDE":
            code, documents[name], err = self.build(history, name, [history.candidate(before) for before in done])
            self.assertEqual(code, 0, (name, err))
            done.append(name)
        return documents

    def test_the_builds_give_the_expected_ledgers(self):
        with History() as history:
            documents = self.chain(history)
        self.compare(documents, ROUND_TRIP)

    def test_an_explicit_rename_onto_a_removed_name_keeps_the_renamed_tests_identity(self):
        folder = ROUND_TRIP / "onto-removed"
        with History() as history:
            documents = {}
            for name, inputs, before in (("A", ROUND_TRIP / "A", ""), ("B", ROUND_TRIP / "B", "A"),
                                         ("C", folder / "C", "AB"), ("D", folder / "D", "ABC")):
                code, documents[name], err = self.build(history, name, [history.candidate(b) for b in before], inputs)
                self.assertEqual(code, 0, (name, err))
            facts_b, facts_c = history.facts("B"), history.facts("C")
        self.compare({name: documents[name] for name in "CD"}, folder)
        for project, first, second in ((P, TABS, EVERY_TAB), (CORE, RUST_TABS, RUST_EVERY_TAB)):
            with self.subTest(project=project):
                old, new = test(documents["C"], project, first), test(documents["C"], project, second)
                self.assertEqual((old["introduced"], old["removed"], new["introduced"], new["previous-names"]),
                                 (facts_b, facts_c, facts_c, []), "C: the first test removed, the second a new test")
                renamed = test(documents["D"], project, first)
                self.assertEqual((renamed["introduced"], renamed["first-run"]["run"], renamed["previous-names"],
                                  renamed["removed"]), (facts_c, RUNS["C"], [second], None),
                                 "D: the name carries C's test, never B's history under the same name")
                self.assertNotIn(second, [e["method"] for e in documents["D"]["tests"] if e["project"] == project])

    def test_two_claims_on_one_name_are_refused(self):
        cases = {"kept-and-claimed": ("names RenamedFrom {old!r}, which this build still has", EVERY_TAB, RUST_EVERY_TAB),
                 "two-claims": ("all name RenamedFrom {old!r}", EVERY_TAB, RUST_EVERY_TAB)}
        for case, (wanted, csharp, rust) in cases.items():
            with self.subTest(case=case), History() as history:
                self.build(history, "A", [])
                self.build(history, "B", [history.candidate("A")])
                code, document, err = self.build(history, "C", [history.candidate("A"), history.candidate("B")],
                                                 ROUND_TRIP / "ambiguous" / case)
                self.assertEqual(code, 1, err)
                for project, method, old in ((P, csharp, TABS), (CORE, rust, RUST_TABS)):
                    self.assertIn(wanted.format(old=old), err)
                    claimed = test(document, project, method)
                    self.assertEqual((claimed["introduced"], claimed["introduced-unknown"]), (None, ledger.UNRESOLVED),
                                     "no history is given to either claim")

    def test_there_and_back_keeps_the_first_identity_and_each_earlier_name_once(self):
        with History() as history:
            documents = self.chain(history)
            introduced = history.facts("B")
        for project, first, second in ((P, TABS, EVERY_TAB), (CORE, RUST_TABS, RUST_EVERY_TAB)):
            with self.subTest(project=project):
                start = test(documents["B"], project, first)
                self.assertEqual((start["introduced"], start["first-run"]["run"]), (introduced, RUNS["B"]))
                for name, method, previous in (("C", second, [first]), ("D", first, [second]), ("E", second, [first])):
                    entry = test(documents[name], project, method)
                    self.assertEqual((entry["introduced"], entry["first-run"], entry["previous-names"]),
                                     (introduced, start["first-run"], previous), name)
                    self.assertEqual([e["method"] for e in documents[name]["tests"] if e["project"] == project
                                      and e["method"] in (first, second)], [method], "one entry, under the current name")

    def test_a_chain_of_three_names_keeps_both_earlier_names_in_order(self):
        rule = ledger.previous_names
        self.assertEqual(rule({"previous-names": ["A"]}, "B", P, "C", "csharp"), ["A", "B"])
        self.assertEqual(rule({"previous-names": ["A"]}, "B", P, "A", "csharp"), ["B"])
        self.assertEqual(rule({"previous-names": ["A", "B"]}, "C", P, "B", "csharp"), ["A", "C"])
        self.assertEqual(rule({"previous-names": ["B", "A"]}, "B", P, "C", "csharp"), ["A", "B"], "B's last use is the later")
        self.assertEqual(rule({"previous-names": ["denice_core::" + RUST_TABS]}, RUST_EVERY_TAB, CORE, RUST_TABS, "rust"),
                         [RUST_EVERY_TAB], "the current name qualified with its own crate is the current name")

    def test_a_name_that_returns_without_a_marker_takes_no_earlier_history(self):
        """B adds ReopensTabs; C drops it (removed); D lists it again with no RenamedFrom marker: a new test, never B's
        dates or first run. The same name under another project is another test too."""
        with History() as history:
            self.build(history, "A", [])
            self.build(history, "B", [history.candidate("A")])
            code, removed, err = self.build(history, "C", [history.candidate("A"), history.candidate("B")], ROUND_TRIP / "A")
            self.assertEqual(code, 0, err)
            self.assertEqual(test(removed, P, TABS)["removed"], history.facts("C"))
            back = history.work / "D-inputs"
            shutil.copytree(ROUND_TRIP / "B", back)
            other = json.loads((back / f"catalog-{P}-linux-x64.json").read_text())
            other["assembly"] = "Denice.Runtime.Tests"
            other["tests"] = [entry for entry in other["tests"] if entry["method"] == TABS]
            (back / "catalog-Denice.Runtime.Tests-linux-x64.json").write_text(json.dumps(other))
            monikers = history.work / "rust-monikers-D.json"
            monikers.write_text(json.dumps(rust_test_monikers.read(back / "rust")))
            code, returned, err = history.build(
                "D", [history.candidate(name) for name in "ABC"],
                catalogs=[("linux-x64", back / f"catalog-{P}-linux-x64.json"),
                          ("linux-x64", back / "catalog-Denice.Runtime.Tests-linux-x64.json")],
                results=[back / "tests-linux-x64.json", back / "rust-tests-linux-x64.json"],
                rust_list=back / "nextest-list-linux-x64.json", monikers=monikers)
            self.assertEqual(code, 0, err)
            facts_d = history.facts("D")
        for project in (P, "Denice.Runtime.Tests"):
            entry = test(returned, project, TABS)
            self.assertEqual((entry["introduced"], entry["previous-names"], entry["renamed-from"], entry["removed"]),
                             (facts_d, [], None, None), project)
        self.assertEqual(test(returned, P, TABS)["first-run"]["run"], RUNS["D"], "its first run is D's, not B's")
        self.assertEqual(test(returned, CORE, RUST_TABS)["introduced"], facts_d, "the Rust test the same way")

class RustMoves(RustStory, unittest.TestCase):
    """A Rust test moved to another test binary keeps its history through a fully qualified RenamedFrom,
    <crate name>::<path within that binary>. eng/fixtures/test-ledger/rust-moves/:
      A  denice-core keeps_order, denice-entry's binary tests::starts, its integration test real_entry the_entry_starts
      B  adds denice-core session::tests::restores_after_crash (Checks: crash-r1)
      C  moves it into the integration binary (RenamedFrom: denice_core::session::tests::restores_after_crash)
      D  moves it on into the denice-entry binary (RenamedFrom: real_entry::restores_after_crash)
      E  D's sources again: the marker stays."""
    STORY = RUST_MOVES
    QUALIFIED = "denice_core::session::tests::restores_after_crash"

    def test_crate_names_follow_the_target(self):
        self.assertEqual([ledger.crate_name(binary) for binary in ("denice-core", "denice-entry::bin/denice-entry",
                                                                   INTEGRATION, "denice-core::example/demo")],
                         ["denice_core", "denice-entry", "real_entry", None])

    def test_a_move_from_the_library_into_an_integration_binary(self):
        with History() as history:
            documents = self.chain(history, "C")
            introduced_b = history.facts("B")
        moved = test(documents["C"], INTEGRATION, CRASH)
        self.assertEqual((moved["introduced"], moved["previous-names"], moved["renamed-from"], moved["monikers"]),
                         (introduced_b, [self.QUALIFIED], self.QUALIFIED, ["crash-r1"]))
        self.assertEqual(moved["first-run"]["run"], 200)
        self.assertNotIn((CORE, SESSION + CRASH), {(e["project"], e["method"]) for e in documents["C"]["tests"]},
                         "the provenance moves with the test; the library's entry is not left behind as removed")

    def test_a_move_between_two_binaries_chains_across_binaries(self):
        with History() as history:
            documents = self.chain(history, "D")
            introduced_b = history.facts("B")
        moved = test(documents["D"], ENTRY, "tests::" + CRASH)
        self.assertEqual((moved["introduced"], moved["previous-names"]),
                         (introduced_b, [self.QUALIFIED, "real_entry::" + CRASH]))
        self.assertEqual(moved["first-run"], test(documents["B"], CORE, SESSION + CRASH)["first-run"])

    def test_the_marker_kept_on_a_later_build_changes_nothing(self):
        with History() as history:
            documents = self.chain(history, "E")
        self.assertEqual(documents["E"]["tests"], documents["D"]["tests"])

    def test_a_crate_name_two_former_binaries_share_is_refused(self):
        """An integration test file named denice_core.rs gives a second binary the crate name denice_core."""
        with History() as history:
            self.chain(history, "A")
            tree = self.variant(history, "B", {"crates/denice-entry/tests/denice_core.rs": lambda text: "#[test]\nfn other() {}\n"})
            code, _, err = self.build(history, "B", [history.candidate("A")], tree=tree)
            self.assertEqual(code, 0, err)
            code, document, err = self.build(history, "C", [history.candidate("B")])
        self.assertEqual(code, 1, err)
        self.assertIn(f"names RenamedFrom '{self.QUALIFIED}', whose crate name denice_core names 2 former test binaries "
                      "(denice-core, denice-entry::denice_core)", err)
        self.assertEqual(test(document, INTEGRATION, CRASH)["introduced-unknown"], ledger.UNRESOLVED)

    def test_a_name_whose_qualified_and_plain_forms_both_match_is_refused(self):
        """The integration binary also had a module path denice_core::session::tests::restores_after_crash."""
        with History() as history:
            self.chain(history, "A")
            nested = "\nmod denice_core {\n    mod session {\n        mod tests {\n            #[test]\n" \
                     "            fn restores_after_crash() {}\n        }\n    }\n}\n"
            tree = self.variant(history, "B", {"crates/denice-entry/tests/real_entry.rs": lambda text: text + nested})
            code, _, err = self.build(history, "B", [history.candidate("A")], tree=tree)
            self.assertEqual(code, 0, err)
            code, document, err = self.build(history, "C", [history.candidate("B")])
        self.assertEqual(code, 1, err)
        self.assertIn(f"names RenamedFrom '{self.QUALIFIED}', which matches a former test as a path within {INTEGRATION} "
                      "and another as a path within denice-core", err)
        self.assertEqual(test(document, INTEGRATION, CRASH)["introduced-unknown"], ledger.UNRESOLVED)

    def test_a_qualified_name_that_matches_nothing_is_wrong(self):
        with History() as history:
            self.chain(history, "B")
            tree = self.variant(history, "C", {"crates/denice-entry/tests/real_entry.rs": lambda text: text.replace(
                self.QUALIFIED, "denice_core::session::tests::never_existed")})
            code, document, err = self.build(history, "C", [history.candidate("B")], tree=tree)
        self.assertEqual(code, 1, err)
        self.assertIn("names RenamedFrom 'denice_core::session::tests::never_existed', which matches 0 former tests", err)


class WorkAttribution(unittest.TestCase):
    """A pull request with several issues: a new test whose monikers all sit in exactly one issue's work lines is
    introduced for that issue alone; anything else keeps the build's full work list. Never a guess."""
    L1 = {"pr": 308, "issue": 410, "role": "completes", "requirements": ["tabs-r3"]}
    L2 = {"pr": 308, "issue": 411, "role": "contributes", "requirements": ["tabs-r4", "version-r1"]}
    L3 = {"pr": 309, "issue": 412, "role": "contributes", "requirements": []}

    def build_b(self, history, work, catalog_edit=None):
        history.build("A")
        catalogs = None
        if catalog_edit is not None:
            catalogs = []
            for rid in TARGETS:
                catalog = json.loads((FIXTURE / "B" / f"catalog-{P}-{rid}.json").read_text())
                for entry in catalog["tests"]:
                    catalog_edit(entry)
                path = history.work / f"catalog-{rid}.json"
                path.write_text(json.dumps(catalog))
                catalogs.append((rid, path))
        return history.build("B", [history.candidate("A")], record=history.record("B", work=work), catalogs=catalogs)

    def test_monikers_all_in_one_issues_line_name_that_issue(self):
        with History() as history:
            code, document, err = self.build_b(history, [self.L1, self.L2, self.L3])
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, DUP)["introduced"]["work"], [self.L1], "tabs-r3 is #410's alone")

    def test_anything_else_keeps_the_full_list(self):
        full = [self.L1, self.L2, self.L3]
        with History() as history:
            code, document, err = self.build_b(history, full)
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, WIN)["introduced"]["work"], full, "no monikers")
        self.assertEqual(test(document, CORE, RO)["introduced"]["work"], full, "version-r2 is in no line")
        self.assertEqual(test(document, CORE, DEEP)["introduced"]["work"], full, "version-r3 is in no line")

    def test_monikers_across_issues_or_fitting_two_issues_keep_the_full_list(self):
        def both(entry):
            if entry["method"] == DUP:
                entry["monikers"] = ["tabs-r3", "tabs-r4"]
        full = [self.L1, self.L2, self.L3]
        with History() as history:
            code, document, err = self.build_b(history, full, both)
            self.assertEqual(code, 0, err)
            self.assertEqual(test(document, P, DUP)["introduced"]["work"], full, "tabs-r3 and tabs-r4 span #410 and #411")
            twice = [self.L1, dict(self.L2, issue=413, requirements=["tabs-r3"])]
            code, document, err = self.build_b(history, twice)
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, DUP)["introduced"]["work"], twice, "tabs-r3 fits #410 and #413")

    def test_two_lines_of_the_one_issue_are_both_kept(self):
        """A push bringing two pull requests that both name #410 for tabs-r3: still one issue, both its lines."""
        same = [self.L1, dict(self.L1, pr=309), self.L2]
        with History() as history:
            code, document, err = self.build_b(history, same)
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, DUP)["introduced"]["work"], same[:2])

    def test_an_unavailable_work_part_stays_unavailable(self):
        with History() as history:
            code, document, err = self.build_b(history, "unavailable")
        self.assertEqual(code, 0, err)
        self.assertEqual(test(document, P, DUP)["introduced"]["work"], "unavailable")


class CatalogMonikers(unittest.TestCase):
    """Every target's C# catalog [Checks] moniker must be a requirement name work-check's record says an issue holds,
    not a retired one (workitem.test_moniker_problems); the ledger is still written, with exit 1."""

    def build_b(self, names, **options):
        with History() as history:
            history.build("A")
            work = None if names is None else dict(WORK_RECORD, requirement_names=names)
            return history.build("B", [history.candidate("A")], work=work, **options)

    def test_known_names_pass(self):
        code, document, err = self.build_b(WORK_RECORD["requirement_names"])
        self.assertEqual(code, 0, err)

    def test_an_unknown_or_retired_moniker_is_refused_with_project_method_and_targets(self):
        where = f"C# test {DUP} (project {P}, targets linux-x64, win-x64) checks tabs-r3, which "
        for names, wanted in (({}, where + "no issue lists as a requirement."),
                              ({"tabs-r3": {"issue": 405, "kind": "retired"}}, where + "was retired in #405 and can "
                                                                                     "never be reused.")):
            with self.subTest(names=names):
                code, document, err = self.build_b(names)
                self.assertEqual(code, 1, err)
                self.assertIsNotNone(document, "the ledger is still written")
                self.assertIn(f"::error::test-ledger: {wanted}", err)

    def test_monikers_without_a_record_or_its_names_are_never_taken_as_checked(self):
        code, _, err = self.build_b(None)
        self.assertEqual(code, 1, err)
        self.assertIn("no work-check record was given (--work-check or --work-record), so they were not checked", err)
        with History() as history:
            history.build("A")
            code, _, err = history.build("B", [history.candidate("A")], work={"work": []})
        self.assertEqual(code, 1, err)
        self.assertIn("requirement_names is not the requirement names' map, so neither the C# catalogs' monikers nor the "
                      "linked checks were checked", err)

    def test_a_build_with_no_moniker_needs_no_record(self):
        with History() as history:
            code, _, err = history.build("A", work=None)
        self.assertEqual(code, 0, err)

    def test_work_check_reads_this_run_s_newest_work_check_artifact_as_ci_record_does(self):
        """--work-check reads work.json from the newest work-check-<n> up to the run's attempt through eng/ci-record.py's
        GitHub (artifacts, download); an attempt whose record cannot be read is a problem."""
        calls = []

        class Artifacts:
            def __init__(self, repository, work, names=("work-check-1", "work-check-2", "work-check-3", "other")):
                self.work, self.names = Path(work), names
                calls.append(("repository", repository))

            def artifacts(self, run_id):
                calls.append(("artifacts", run_id))
                return set(self.names)

            def download(self, run_id, name):
                calls.append(("download", run_id, name))
                folder = self.work / name
                folder.mkdir(parents=True, exist_ok=True)
                (folder / "work.json").write_text(json.dumps(dict(WORK_RECORD, requirement_names={})))
                return folder

        with History() as history, unittest.mock.patch.dict(os.environ, {"GITHUB_REPOSITORY": "o/r"}), \
                unittest.mock.patch.object(ledger.ci_record, "GitHub", Artifacts):
            history.build("A")
            code, _, err = history.build("B", [history.candidate("A")], attempt=2, work=None,
                                         extra_arguments=["--work-check"])
        self.assertEqual(code, 1, err)
        self.assertIn("checks tabs-r3, which no issue lists as a requirement.", err, "the downloaded record was read")
        self.assertEqual(calls[-3:], [("repository", "o/r"), ("artifacts", RUNS["B"]), ("download", RUNS["B"], "work-check-2")])
        with History() as history, unittest.mock.patch.dict(os.environ, {"GITHUB_REPOSITORY": "o/r"}), \
                unittest.mock.patch.object(ledger.ci_record, "GitHub",
                                           lambda repository, work: Artifacts(repository, work, names=("other",))):
            history.build("A")
            code, _, err = history.build("B", [history.candidate("A")], work=None, extra_arguments=["--work-check"])
        self.assertEqual(code, 1, err)
        self.assertIn(f"run {RUNS['B']} attempt 1's work-check record could not be read, so the C# catalogs' monikers "
                      "were not checked", err)


class LinkedChecks(unittest.TestCase):
    """Step 8 of the merge check (docs/feature-release-tracking-spec.html 8.1: "a Feature pull request that completes a
    Feature fails step 8 of the merge check if a requirement has no linked check and no approved alternative
    evidence"): each Feature work-check's record says the change finishes needs, for every active requirement of its
    approved text, a test this build lists whose C# [Checks] or Rust /// Checks: names it, unless work-check lists it
    as exempt: only the ids the Feature's approved exception names exactly in its verified evidence, never all of them.
    Build B lists DuplicateAddresses (C#, tabs-r3) and hosting's nul_in_an_argument_is_refused
    (Rust, hosting-r1); hosting-r2 sits on a function that is not a test."""
    FEATURE = {"feature": 410, "pr": 482, "requirements": ["tabs-r3", "hosting-r1", "hosting-r2", "tabs-r9"], "exempt": []}

    def build_b(self, finishing, enforced=True, **options):
        with History() as history:
            history.build("A")
            return history.build("B", [history.candidate("A")], work=dict(WORK_RECORD, finishing=finishing,
                                                                           enforced=enforced), **options)

    @staticmethod
    def missing(name):
        return f"#410: PR #482 completes the Feature, but its requirement {name} has no linked check."

    def test_each_approved_requirement_needs_a_linked_check_in_csharp_or_rust(self):
        code, document, err = self.build_b([self.FEATURE])
        self.assertEqual(code, 1, err)
        self.assertIsNotNone(document, "the ledger is still written")
        for name in ("hosting-r2", "tabs-r9"):
            self.assertIn(f"::error::test-ledger: {self.missing(name)}", err)
        for name in ("tabs-r3", "hosting-r1"):
            self.assertNotIn(self.missing(name), err)

    def test_only_the_exempt_ids_need_no_linked_check(self):
        code, _, err = self.build_b([dict(self.FEATURE, exempt=["tabs-r9"])])
        self.assertEqual(code, 1, err)
        self.assertNotIn(self.missing("tabs-r9"), err)
        self.assertIn(self.missing("hosting-r2"), err, "an id the exception does not name still needs its check")
        code, _, err = self.build_b([dict(self.FEATURE, exempt=["tabs-r9", "hosting-r2"])])
        self.assertEqual(code, 0, err)

    def test_a_feature_wide_exception_flag_exempts_nothing(self):
        code, _, err = self.build_b([dict(self.FEATURE, exception=True)])
        self.assertEqual(code, 1, err)
        self.assertIn(self.missing("tabs-r9"), err)

    def test_a_change_that_finishes_no_feature_needs_none(self):
        code, _, err = self.build_b([])
        self.assertEqual(code, 0, err)
        self.assertNotIn("has no linked check", err)

    def test_before_enforcement_starts_each_is_a_note(self):
        code, _, err = self.build_b([self.FEATURE], enforced=False)
        self.assertEqual(code, 0, err)
        self.assertIn(f"NOTE REPORT ONLY (enforcement has not started): {self.missing('tabs-r9')}", err)

    def test_a_feature_without_approved_text_or_a_build_without_both_sources_is_never_passed(self):
        code, _, err = self.build_b([dict(self.FEATURE, requirements=None)])
        self.assertEqual(code, 1, err)
        self.assertIn("#410: PR #482 completes the Feature, but it has no approved public text, so its requirements' "
                      "linked checks cannot be checked", err)
        code, _, err = self.build_b([self.FEATURE], monikers=False)
        self.assertEqual(code, 1, err)
        self.assertIn("#410: PR #482 completes the Feature, but this build has no Rust monikers report, so its "
                      "requirements' linked checks cannot be checked", err)


class LinkedCheckStatus(unittest.TestCase):
    """The gate lists step 8's linked-check problems beside the run's other failures by reading what the ledger job
    wrote beside its ledger in the test-ledger artifact (linked-checks.json, LINKED_CHECKS), never by running the check
    again (linked-status); the ledger job still fails on them itself. No ledger evidence is said, never left out."""
    FEATURE = LinkedChecks.FEATURE
    missing = staticmethod(LinkedChecks.missing)
    HEADING = "### Linked checks (step 8 of the merge check, from the ledger job)"

    def build_b(self, history, work=None, **options):
        """Build B into its own folder, as the ledger job writes its artifact; (code, error output, that folder)."""
        folder = history.work / "test-ledger"
        history.build("A")
        code, _, err = history.build("B", [history.candidate("A")], out=folder / "test-ledger.json", work=work, **options)
        return code, err, folder

    @staticmethod
    def status(folder, result="failure"):
        """linked-status as the gate runs it: (exit code, summary, annotations)."""
        summary, annotations = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(summary), contextlib.redirect_stderr(annotations):
            code = ledger.main(["linked-status", "--folder", str(folder), "--ledger-result", result])
        return code, summary.getvalue().splitlines(), annotations.getvalue().splitlines()

    def test_the_ledger_writes_its_problems_where_the_gate_lists_them_with_the_others(self):
        with History() as history:
            code, err, folder = self.build_b(history, dict(WORK_RECORD, finishing=[self.FEATURE]))
            self.assertEqual(code, 1, err)
            written = json.loads((folder / ledger.LINKED_CHECKS).read_text())
            status = self.status(folder)
        self.assertEqual((written["schema"], written["notes"], len(written["problems"])), (1, [], 2))
        for line, name in zip(written["problems"], ("hosting-r2", "tabs-r9")):
            self.assertTrue(line.startswith(self.missing(name)), line)
            self.assertIn(f"::error::test-ledger: {line}", err, "the same line the ledger job fails on")
        code, summary, annotations = status
        self.assertEqual(code, 0, "the gate's verdict stays the ledger job's result")
        self.assertEqual(summary, [self.HEADING] + [f"- FAIL: {line}" for line in written["problems"]])
        self.assertEqual(annotations, [f"::error title=Linked check::{line}" for line in written["problems"]])

    def test_report_only_notes_are_listed_as_notes_and_none_is_a_pass(self):
        with History() as history:
            code, err, folder = self.build_b(history, dict(WORK_RECORD, finishing=[self.FEATURE], enforced=False))
            self.assertEqual(code, 0, err)
            notes = json.loads((folder / ledger.LINKED_CHECKS).read_text())["notes"]
            _, summary, annotations = self.status(folder, "success")
        self.assertEqual(len(notes), 2)
        self.assertTrue(all(note.startswith("REPORT ONLY (enforcement has not started): ") for note in notes))
        self.assertEqual(summary, [self.HEADING] + [f"- NOTE: {note}" for note in notes])
        self.assertEqual(annotations, [])
        with History() as history:
            code, err, folder = self.build_b(history, dict(WORK_RECORD, finishing=[]))
            self.assertEqual(code, 0, err)
            _, summary, annotations = self.status(folder, "success")
        self.assertEqual(summary, [self.HEADING, "- PASS: no requirement of a Feature this change finishes lacks a "
                                                 "linked check"])
        self.assertEqual(annotations, [])

    def test_a_ledger_that_read_no_work_check_record_says_nothing_was_checked(self):
        with History() as history:
            folder = history.work / "test-ledger"
            code, _, err = history.build("A", out=folder / "test-ledger.json", work=None)  # A names no moniker
            self.assertEqual(code, 0, err)
            self.assertIsNone(json.loads((folder / ledger.LINKED_CHECKS).read_text())["problems"])
            _, summary, annotations = self.status(folder, "success")
        said = ("the ledger job (success) read no work-check record, so no linked check was checked (not a pass); its log "
                "names why")
        self.assertEqual(summary, [self.HEADING, f"- **NOT CHECKED**: {said}"])
        self.assertEqual(annotations, [f"::warning title=Linked checks not checked::{said}"])

    def test_no_ledger_evidence_is_reported_never_shown_as_nothing(self):
        def said(result):
            return (f"the ledger job ({result}) left no readable linked-checks.json in its test-ledger artifact, so this "
                    "run has no linked-check result (not a pass)")
        with History() as history:
            folder = history.work / "test-ledger"
            folder.mkdir()
            (folder / ledger.LINKED_CHECKS).write_text("{}")  # an earlier build's file must not survive a refused one
            code, _, err = history.build("B", out=folder / "test-ledger.json",
                                         record=history.record("B", checkout="unavailable"))
            self.assertEqual(code, 2, err)
            self.assertFalse((folder / ledger.LINKED_CHECKS).exists(), "a build that writes no ledger leaves no result")
            refused = self.status(folder)
            (folder / ledger.LINKED_CHECKS).write_text(json.dumps({"schema": 1, "problems": "none", "notes": []}))
            unreadable = self.status(folder)
            skipped = self.status(history.work / "never-downloaded", "skipped")
        for (code, summary, annotations), result in ((refused, "failure"), (unreadable, "failure"), (skipped, "skipped")):
            with self.subTest(result=result):
                self.assertEqual(code, 0)
                self.assertEqual(summary, [self.HEADING, f"- **NO EVIDENCE**: {said(result)}"])
                self.assertEqual(annotations, [f"::warning title=Linked checks not reported::{said(result)}"])


class MalformedWorkRecord(unittest.TestCase):
    """A work-check record that parses but is not the record eng/work/validate.py write_record writes (an object whose
    finishing is a list of Feature entries, whose enforced is true or false and whose requirement_names is the names'
    map) is a problem that fails the ledger, never "nothing finishing": nothing is checked, and the gate says NOT CHECKED
    beside the failed ledger, never PASS."""
    SHAPES = {
        "null": (None, "is null, not a work-check record"),
        "a list": ([WORK_RECORD], "is list, not a work-check record"),
        "a string": ("work", "is str, not a work-check record"),
        "no finishing": ({k: v for k, v in WORK_RECORD.items() if k != "finishing"},
                         "finishing is not a list of Feature entries"),
        "finishing null": (dict(WORK_RECORD, finishing=None), "finishing is not a list of Feature entries"),
        "finishing an object": (dict(WORK_RECORD, finishing={"feature": 410}), "finishing is not a list of Feature entries"),
        "a Feature entry that is not an object": (dict(WORK_RECORD, finishing=[410]),
                                                  "finishing is not a list of Feature entries"),
        "no enforced": ({k: v for k, v in WORK_RECORD.items() if k != "enforced"}, "enforced is not true or false"),
        "enforced a string": (dict(WORK_RECORD, enforced="true"), "enforced is not true or false"),
        "no requirement_names": ({k: v for k, v in WORK_RECORD.items() if k != "requirement_names"},
                                 "requirement_names is not the requirement names' map"),
        "requirement_names a list": (dict(WORK_RECORD, requirement_names=["tabs-r3"]),
                                     "requirement_names is not the requirement names' map"),
    }

    def test_each_malformed_record_fails_the_ledger_and_the_gate_says_not_checked(self):
        for case, (record, why) in self.SHAPES.items():
            with self.subTest(case=case), History() as history:
                folder = history.work / "test-ledger"
                given = history.work / "work.json"
                given.write_text(json.dumps(record))
                history.build("A")
                code, document, err = history.build("B", [history.candidate("A")], out=folder / "test-ledger.json",
                                                    work=None, extra_arguments=["--work-record", str(given)])
                self.assertEqual(code, 1, err)
                self.assertIsNotNone(document, "the ledger is still written")
                self.assertIn(f"::error::test-ledger: run {RUNS['B']} attempt 1's work-check record {why}", err)
                self.assertIn("so neither the C# catalogs' monikers nor the linked checks were checked", err)
                self.assertIsNone(json.loads((folder / ledger.LINKED_CHECKS).read_text())["problems"])
                _, summary, _ = LinkedCheckStatus.status(folder)
                self.assertEqual(summary[1:], ["- **NOT CHECKED**: the ledger job (failure) read no work-check record, so "
                                               "no linked check was checked (not a pass); its log names why"])

    def test_a_null_record_from_this_run_s_artifact_is_never_taken_for_no_record(self):
        class Artifacts:
            def __init__(self, repository, work):
                self.work = Path(work)

            def artifacts(self, run_id):
                return {"work-check-1"}

            def download(self, run_id, name):
                folder = self.work / name
                folder.mkdir(parents=True, exist_ok=True)
                (folder / "work.json").write_text("null")
                return folder

        with History() as history, unittest.mock.patch.dict(os.environ, {"GITHUB_REPOSITORY": "o/r"}), \
                unittest.mock.patch.object(ledger.ci_record, "GitHub", Artifacts):
            history.build("A")
            code, _, err = history.build("A", work=None, extra_arguments=["--work-check"])  # A names no moniker
        self.assertEqual(code, 1, err)
        self.assertIn(f"run {RUNS['A']} attempt 1's work-check record is null, not a work-check record", err)


class PerMethodResults(unittest.TestCase):
    """tests-<rid>.json holds one entry per method with each test run under it (eng/test-results.py): every run counts,
    with its own origin, and the first run is the earliest of them."""

    def test_each_run_of_a_method_counts_with_its_own_origin(self):
        earlier = {"run": 150, "attempt": 2, "sha": "a" * 40}
        passed = [{"attempt": 1, "outcome": "passed"}]
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "tests-linux-x64.json"
            path.write_text(json.dumps({"run": {"attempt": 1, "id": 300, "job": "linux"}, "schema": 1, "target": "linux-x64",
                                        "tests": [{"method": K, "monikers": [], "outcome": "passed", "project": P, "runs": {
                                            f"{P}.always": {"attempts": passed, "cases": [], "origin": None, "outcome": "passed"},
                                            "linux-x64": {"attempts": passed, "cases": [{"attempts": passed, "id": "sha256:1",
                                                                                          "outcome": "passed"}],
                                                          "origin": earlier, "outcome": "passed"}}}]}))
            found = ledger.results([path], path.parent)
        self.assertEqual(found[(P, K)], {"cases": {"sha256:1"},
                                         "runs": [("linux-x64", "passed", None), ("linux-x64", "passed", earlier)]})
        self.assertEqual(ledger.first_run(found[(P, K)]["runs"], {"run": 300, "attempt": 1}),
                         {"attempt": 2, "outcome": "passed", "run": 150, "targets": {"linux-x64": "passed"}})


class ArchiveRecovery(unittest.TestCase):
    """fetch end to end with the ledger (eng/test-ledger.py): narrow recovery of a gap in the test history (eng/test-ledger.py), against the story of eng/test-test-ledger.py:
    P before the script, then A, B, C and D on working, X on a branch that left at A. Each archived attempt holds
    attempt.json (GitHub's answer, with the provenance fields ci-archive.yml keeps) and test-ledger.json, as `run`
    archives them, and a push attempt is indexed under its commit. Only what the gaps name is listed or downloaded."""

    def setUp(self):
        self.story = sys.modules[__name__]
        self.ledger = self.story.ledger
        self.history = self.story.History()
        self.addCleanup(self.history.__exit__)
        self.history.chain("C")
        self.history.build("X", [self.history.candidate("A")])
        self.root = Path(tempfile.mkdtemp(dir=self.history.work))
        tools = story.fake_tools(self.root)
        self.log, self.state = self.root / "az.log", self.root / "az.json"
        self.environment = {**os.environ, "PATH": f"{tools}{os.pathsep}{os.environ['PATH']}",
                            "FAKE_AZ_LOG": str(self.log), "FAKE_AZ_STATE": str(self.state)}

    def archive_attempt(self, name, event="push", damage=None, branch=None, run=None, index=True, ledger_file=None,
                        **change):
        """Puts build `name`'s attempt into the fake archive: attempt.json and its ledger, each with its bytes, and its
        commit index entry; `run` archives the same commit as another run, `change` alters attempt.json."""
        history = self.history
        run = run or RUNS[name]
        branch = branch or ("side" if name == "X" else "working")
        info = {"id": run, "run_attempt": 1, "head_sha": history.commits[name], "event": event, "head_branch": branch,
                "path": ".github/workflows/ci.yml", "repository": story.REPO, "status": "completed",
                "conclusion": "success", "created_at": DATES[name]}
        info = {key: value for key, value in {**info, **change}.items() if value is not None}
        files = {f"runs/{run}/1/attempt.json": (json.dumps(info) + "\n").encode(),
                 f"runs/{run}/1/test-ledger.json": Path(ledger_file or history.work / f"ledger-{name}-1.json").read_bytes()}
        if index:
            files[f"commits/{history.commits[name]}/{branch}/{run}-1/attempt.json"] = files[f"runs/{run}/1/attempt.json"]
        state = json.loads(self.state.read_text()) if self.state.exists() else {"blobs": {}, "failed": 0, "contents": {}}
        for file, data in files.items():
            blob = f"{story.REPO}/{file}"
            md5 = base64.b64encode(hashlib.md5(data).digest()).decode()
            if damage and file.endswith(damage):
                data = data + b" "
            state["blobs"][blob] = {"size": len(data), "md5": md5, "tier": "Cold"}
            state["contents"][blob] = base64.b64encode(data).decode()
        self.state.write_text(json.dumps(state))

    def ledgers(self, *named, head="D", gaps=None, branch="working", commit_index=False, **environment):
        out = self.root / f"archive-{head}.json"
        if out.exists():
            out.unlink()
        self.log.unlink(missing_ok=True)
        arguments = [argument for attempt in named for argument in ("--attempt", attempt)]
        if gaps is not None:
            arguments += ["--gaps", str(gaps)]
        if commit_index:
            arguments.append("--commit-index")
        result = subprocess.run([sys.executable, "-IB", str(story.SCRIPT), "fetch", "--head", self.history.commits[head],
                                 "--branch", branch, *arguments, "--out", str(out), "--repository", story.REPO, "--account",
                                 "testaccount", "--container", "testcontainer", "--git", str(self.history.git_dir),
                                 "--retry-delay", "0"], capture_output=True, text=True,
                                env={**self.environment, **environment})
        code, output = result.returncode, result.stdout + result.stderr
        if not out.exists():
            return code, output, None
        # Its ledger paths are relative to the file; the answer is handed on as a document, so they are made whole.
        return code, output, dict(json.loads(out.read_text()), runs=self.ledger.history.read_candidates([out])[0])

    def calls(self, command=None):
        if not self.log.exists():
            return []
        return [arguments for arguments in map(json.loads, self.log.read_text(encoding="utf-8").splitlines())
                if command is None or arguments[:3] == ["storage", "blob", command]]

    def listed(self):
        """The prefix of every list call, in order."""
        return [arguments[arguments.index("--prefix") + 1][len(story.REPO) + 1:] for arguments in self.calls("list")]

    def downloaded(self):
        return [arguments[arguments.index("--name") + 1][len(story.REPO) + 1:] for arguments in self.calls("download")]

    def lost(self, name):
        return self.history.candidate(name, status=self.ledger.LOST, reason="ci-record-1 has expired")

    def assert_read_only(self):
        self.assertEqual({tuple(arguments[:3]) for arguments in self.calls()} - {("storage", "blob", "list"),
                                                                                 ("storage", "blob", "download")}, set())
        for arguments in self.calls():
            self.assertEqual(arguments[arguments.index("--auth-mode") + 1], "login")

    def test_fetch_recovers_the_attempt_a_builds_gap_names(self):
        for name in ("A", "B", "C"):
            self.archive_attempt(name)
        github = [self.lost("C"), self.history.candidate("B")]
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps)
        self.assertEqual(code, 3, "the gap stops the first try")
        self.assertIn(f"GAP attempt run=300 attempt=1 commit={self.history.commits['C']} :: ", err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual(code, 0, output)
        self.assert_read_only()
        self.assertEqual(self.listed(), ["runs/300/1/"], "no list call spans more than the named attempt's folder")
        self.assertEqual(self.downloaded(), ["runs/300/1/attempt.json", "runs/300/1/test-ledger.json"])
        self.assertEqual([(c["run"], c["status"], c["commit"]) for c in answer["runs"]],
                         [(300, "ledger", self.history.commits["C"])])
        self.assertNotIn("archived", answer, "the first ledger is decided from git and GitHub; the archive is not counted")
        code, document, err = self.history.build("D", github, archive=answer, recovered=True)
        self.assertEqual(code, 0, err)
        self.assertEqual((document["history"], document["ancestor"]["run"]), ("ancestor", 300))
        story = self.story
        self.assertEqual(story.test(document, story.P, story.SEL)["introduced"], self.history.facts("D"))
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"))

    def test_a_named_attempt_missing_from_the_archive_leaves_a_history_gap(self):
        code, output, answer = self.ledgers("300:1")
        self.assertEqual((code, answer["runs"], len(answer["unrecoverable"])), (0, [], 1), output)
        self.assertEqual(self.listed(), ["runs/300/1/"])
        code, document, err = self.history.build("D", [self.lost("C"), self.history.candidate("B")], archive=answer,
                                                 recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(self.story.test(document, self.story.P, self.story.SEL)["introduced-unknown"], self.ledger.GAP)

    def test_history_github_no_longer_lists_is_found_through_the_commit_index_one_commit_at_a_time(self):
        """GitHub lists none of A, B, C: D's gap names them as commits, nearest first."""
        self.archive_attempt("A")
        self.archive_attempt("B")
        again = self.history.work / "ledger-B-run600.json"  # B built again later: a newer run on an older commit
        code, _, err = self.history.build("B", [self.history.candidate("A")], record=self.history.record("B", run=600),
                                          out=again)
        self.assertEqual(code, 0, err)
        self.archive_attempt("B", run=600, ledger_file=again)
        self.archive_attempt("C", index=False)  # its index entry was never written
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual(code, 0, output)
        commits = self.history.commits
        self.assertEqual(self.listed(), [f"commits/{commits['C']}/working/", f"commits/{commits['B']}/working/",
                                         "runs/600/1/"], "every list call is one commit's prefix or one attempt's folder")
        self.assertEqual(answer["unindexed"], [commits["C"]])
        self.assertEqual([c["run"] for c in answer["runs"]], [600], "the newest attempt on the nearest indexed commit")
        code, document, err = self.history.build("D", [], archive=answer, recovered=True)
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, self.ledger.GAP, 600), err)
        self.assertEqual(len(document["gaps"]), 1, "C, unindexed and older than anything GitHub lists, is unknown")
        self.assertIn(commits["C"], document["gaps"][0])

    def test_the_same_commit_archived_from_two_branches_counts_only_on_the_base_branch(self):
        self.archive_attempt("C", run=700, branch="fast")
        self.archive_attempt("C")
        gaps = self.root / "gaps.json"
        gaps.write_text(json.dumps({"schema": 1, "gaps": [{"kind": "commits", "commits": [self.history.commits["C"]],
                                                           "text": "x"}]}))
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), output)
        self.assertNotIn("runs/700/1/", self.listed())
        code, output, answer = self.ledgers("700:1")
        self.assertEqual((answer["runs"], answer["refused"][0]["run"]), ([], 700), output)

    def test_nothing_in_the_index_within_the_walk_leaves_a_history_gap(self):
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [], archive=None, gaps=gaps)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, answer["runs"], len(answer["unindexed"])), (0, [], 3), output)
        self.assertTrue(all(prefix.startswith("commits/") and prefix.count("/") == 3 for prefix in self.listed()))
        code, document, err = self.history.build("D", [], archive=answer, recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)

    def test_without_the_commit_index_option_no_commit_is_looked_up(self):
        self.archive_attempt("C")
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [self.history.candidate("B")], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, answer, self.calls()), (1, None, []), output)
        self.assertIn("Name the attempts to recover", output)

    def test_an_index_entry_missing_while_github_still_lists_the_run_is_recovered_through_runs(self):
        """C's attempt is archived but its index entry was never written; GitHub still lists C's run, whose artifact
        expired: the gap names the attempt, fetched from runs/300/1/ directly."""
        self.archive_attempt("C", index=False)
        gaps = self.root / "gaps.json"
        github = [self.lost("C"), self.history.candidate("B")]
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps, oldest="A")
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, [c["run"] for c in answer["runs"]], self.listed()), (0, [300], ["runs/300/1/"]), output)
        code, document, err = self.history.build("D", github, archive=answer, recovered=True, oldest="A")
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
        story = self.story
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"),
                         "C's test keeps C's date")

    def test_an_index_entry_missing_after_github_forgot_the_run_is_a_gap(self):
        """The same archive, but GitHub no longer lists any run that old: C is unknown, and the index holds nothing."""
        self.archive_attempt("C", index=False)
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [self.history.candidate("B")], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, answer["runs"], answer["unindexed"]), (0, [], [self.history.commits["C"]]), output)
        self.assertEqual(self.listed(), [f"commits/{self.history.commits['C']}/working/"])
        code, document, err = self.history.build("D", [self.history.candidate("B")], archive=answer, recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(self.story.test(document, self.story.P, self.story.REUSED)["introduced-unknown"],
                         self.ledger.GAP, "never D's date")

    def test_a_deleted_run_hides_c_from_the_approved_archive_and_the_pending_index_recovers_it(self):
        """B listed, C built and archived, then its run deleted (run number 4 missing), D builds. The approved archive
        (runs/<run>/<attempt>/) is keyed by run id, which nothing lists any more: C stays a gap. The pending commit
        index finds C by its commit."""
        self.archive_attempt("C")
        github, gaps = [self.history.candidate("B")], self.root / "gaps.json"
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps, oldest="A", deleted=[4])
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, answer), (1, None), "without --commit-index there is nothing to ask the archive")
        code, document, err = self.history.build("D", github, archive=None, recovered=True, oldest="A", deleted=[4])
        story = self.story
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced-unknown"], self.ledger.GAP)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), output)
        self.assertEqual(self.listed(), [f"commits/{self.history.commits['C']}/working/", "runs/300/1/"])
        code, document, err = self.history.build("D", github, archive=answer, recovered=True, oldest="A", deleted=[4])
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"))

    def test_nothing_named_lists_nothing(self):
        code, output, answer = self.ledgers()
        self.assertEqual((code, answer, self.calls()), (1, None, []), output)
        self.assertIn("Name the attempts to recover", output)


class HardwareResults(unittest.TestCase):
    """The GPU hardware runs' results the ledger reads, chosen from the plan (--plan-units, --plan-hardware), never by a
    name pattern: a GPU unit run here, its newest own upload of this run up to this attempt; a reused one, its proof's
    artifact the plan pinned on every run, read in place by .github/actions/ci-proof-read, which writes origin.json last,
    once every check passed. Results the plan did not pin, or a pinned read that failed verification, are a problem
    naming the unit: a gap in the results, never a date taken from elsewhere. (A pin the plan cannot make is no proof:
    the unit runs here, plan.py.)"""
    PROOF = {"run": 77, "attempt": 2, "sha": "d" * 40}
    HIT = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder)

    def pin(self, uid="gpu-windows", rid="win-x64", **changes):
        return {uid: {"name": f"hardware-tests-{rid}-2", "run_id": "77", "artifact_id": 7700001,
                      "digest": "sha256:" + "e" * 64, "expires_at": "2099-12-31T00:00:00Z", "origin_run": 77,
                      "origin_attempt": 2, "origin_sha": "d" * 40, **changes}}

    def upload(self, name, rid, run, attempt, origin=None):
        """A downloaded hardware results artifact in its own folder: one passed method on the hardware run."""
        root = self.folder / name
        root.mkdir()
        path = root / f"hardware-tests-{rid}.json"
        path.write_text(json.dumps({"schema": 1, "target": rid, "run": {"id": run, "attempt": attempt},
                                    "tests": [{"project": "Denice.CrossPlatform.Tests", "method": f"Gpu.{rid}",
                                               "outcome": "passed", "monikers": [],
                                               "runs": {"hardware": {"outcome": "passed", "attempts": ["passed"],
                                                                     "cases": [], "origin": None, "skip-reason": None}}}]}))
        if origin is not None:
            (root / "origin.json").write_text(json.dumps(origin))
        return path

    def test_a_unit_run_here_reads_its_newest_own_upload_up_to_this_attempt(self):
        """A rerun that did not run the GPU unit again keeps the earlier attempt's upload; a later attempt's is not
        this one's."""
        self.upload("hardware-tests-linux-x64-1", "linux-x64", 500, 1)
        newest = self.upload("hardware-tests-linux-x64-2", "linux-x64", 500, 2)
        self.upload("hardware-tests-linux-x64-3", "linux-x64", 500, 3)
        units = {"gpu-linux": {"job": "gpu-linux", "scheduled": True, "hit": None}}
        self.assertEqual(ledger.hardware_results(units, {}, 500, 2, self.folder), ([newest], []))

    def test_an_own_upload_whose_run_block_names_another_run_is_a_problem_never_read(self):
        """The record's check (eng/ci-record.py verified_hardware): this run's own upload must name this run and the
        attempt it was uploaded in, in its own run block."""
        units = {"gpu-linux": {"job": "gpu-linux", "scheduled": True, "hit": None}}
        for case, run, attempt in (("another run", 999, 1), ("another attempt", 500, 2)):
            with self.subTest(case=case):
                shutil.rmtree(self.folder)
                self.folder.mkdir()
                self.upload("hardware-tests-linux-x64-1", "linux-x64", run, attempt)
                paths, problems = ledger.hardware_results(units, {}, 500, 1, self.folder)
                self.assertEqual(paths, [])
                self.assertEqual(len(problems), 1, problems)
                self.assertIn("gpu-linux (linux-x64): hardware-tests-linux-x64-1 was not read and verified", problems[0])

    def test_a_reused_unit_reads_its_proofs_pinned_artifact_and_dates_its_tests_there(self):
        path = self.upload("hardware-tests-win-x64-2", "win-x64", 77, 2, origin=self.PROOF)
        units = {"gpu-windows": {"job": "gpu-windows", "scheduled": False, "hit": self.HIT}}
        for attempt in (1, 2, 3):
            with self.subTest(attempt=attempt):
                self.assertEqual(ledger.hardware_results(units, self.pin(), 500, attempt, self.folder), ([path], []),
                                 "the proof's attempt 2 whatever this run's attempt is")
        found = ledger.results([path], self.folder)
        self.assertEqual(found[("Denice.CrossPlatform.Tests", "Gpu.win-x64")]["runs"],
                         [("win-x64", "passed", self.PROOF)], "its first run is the proof's, never this build's")

    def test_results_not_pinned_or_not_read_and_verified_are_a_problem_never_read(self):
        """A plan from before the pins, or a pinned read that failed verification in the job: a gap in the ledger. (A pin
        the plan cannot make is no proof: the unit runs here, plan.py.)"""
        units = {"gpu-windows": {"job": "gpu-windows", "scheduled": False, "hit": self.HIT}}
        for case, pins, origin, why in (
                ("a plan from before it pinned them", {}, self.PROOF, "the plan pinned no hardware results"),
                ("the read never finished its checks", self.pin(), None, "was not read and verified"),
                ("the read names another origin", self.pin(), dict(self.PROOF, attempt=1), "was not read and verified")):
            with self.subTest(case=case):
                shutil.rmtree(self.folder)
                self.folder.mkdir()
                self.upload("hardware-tests-win-x64-2", "win-x64", 77, 2, origin=origin)
                paths, problems = ledger.hardware_results(units, pins, 500, 1, self.folder)
                self.assertEqual(paths, [])
                self.assertEqual(len(problems), 1, problems)
                self.assertIn("gpu-windows (win-x64)", problems[0])
                self.assertIn(why, problems[0])

    def test_a_unit_run_here_that_uploaded_nothing_or_was_not_downloaded_is_a_problem(self):
        units = {"gpu-linux": {"job": "gpu-linux", "scheduled": True, "hit": None}}
        paths, problems = ledger.hardware_results(units, {}, 500, 1, self.folder)
        self.assertEqual(paths, [])
        self.assertIn("this run uploaded no hardware-tests-linux-x64-<attempt> up to attempt 1", problems[0])

    def test_no_plan_or_a_gpu_unit_the_plan_left_out_reads_nothing(self):
        self.assertEqual(ledger.hardware_results(None, None, 500, 1, self.folder), ([], []))
        self.assertEqual(ledger.hardware_results({"windows": {"scheduled": True, "hit": None}}, {}, 500, 1, self.folder),
                         ([], []))

    def test_the_build_reads_the_plans_choice_and_names_what_it_cannot_read(self):
        """Through the command line, as the ledger job runs it: --plan-units and --plan-hardware."""
        with History() as history:
            history.build("A")
            self.folder = history.work / "ledger-inputs"
            self.folder.mkdir()
            self.upload("hardware-tests-win-x64-2", "win-x64", 77, 2, origin=self.PROOF)
            results = []  # the build's own results, each in its artifact's folder beside the hardware results
            for path in sorted((FIXTURE / "B").glob("*tests-*.json")):
                (self.folder / path.stem).mkdir()
                results.append(Path(shutil.copy(path, self.folder / path.stem / path.name)))
            units = {"gpu-windows": {"job": "gpu-windows", "scheduled": False, "hit": self.HIT},
                     "gpu-linux": {"job": "gpu-linux", "scheduled": False, "hit": self.HIT}}
            hardware = self.pin()  # gpu-linux reused without a pin, as in a plan from before the pins
            code, _, err = history.build("B", [history.candidate("A")], results=results, artifacts=self.folder,
                                         extra_arguments=["--plan-units", json.dumps(units),
                                                          "--plan-hardware", json.dumps(hardware)])
        self.assertEqual(code, 1, err)
        self.assertIn("the hardware results of gpu-linux (linux-x64) are unavailable", err)
        self.assertNotIn("gpu-windows", err)
        self.assertIn("Denice.CrossPlatform.Tests Gpu.win-x64 has a result", err, "the pinned read was read")


class RequiredLedgerInputs(unittest.TestCase):
    """Every `ledger: true` artifact (.github/ci-units.yml) of every unit the plan ran here or reused is required, with
    its test list or catalogs and its results (missing_ledger_inputs): one missing is a problem, and the ledger then
    removes no method, since a method no catalog read lists may be on the missing leg. A missing input never removes a
    method."""
    HIT = HardwareResults.HIT

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder)

    def evidence(self, name, rid, rust=False, listed=True, resulted=True):
        """A downloaded test leg's evidence artifact in its own folder, laid out as its job uploads it."""
        root = self.folder / name
        if rust:
            root.mkdir()
            if listed:
                (root / "coverage.nextest-list.json").write_text("{}")
            if resulted:
                (root / f"rust-tests-{rid}.json").write_text("{}")
        else:
            (root / "evidence" / "test-catalogs" / rid).mkdir(parents=True)
            if listed:
                (root / "evidence" / "test-catalogs" / rid / f"{P}.json").write_text("{}")
            if resulted:
                (root / "evidence" / f"tests-{rid}.json").write_text("{}")

    def test_each_required_artifact_of_a_unit_run_here_or_reused_must_be_held_whole(self):
        self.evidence("evidence-windows-2", "win-x64")
        self.evidence("evidence-rust-linux-x64-1", "linux-x64", rust=True)
        self.evidence("evidence-macos-osx-arm64-3", "osx-arm64")  # a later attempt's: not this attempt's
        self.evidence("evidence-linux-2", "linux-arm64", listed=False)
        self.evidence("evidence-rust-win-x64-2", "win-x64", rust=True, resulted=False)
        units = {"windows": {"job": "windows", "scheduled": False, "hit": self.HIT},
                 "rust-gate/linux-x64": {"job": "rust-gate", "scheduled": True, "hit": None},
                 "target-tests/win-arm64": {"job": "target-tests", "scheduled": False, "hit": self.HIT},
                 "macos/osx-arm64": {"job": "macos", "scheduled": True, "hit": self.HIT},
                 "linux": {"job": "linux", "scheduled": True, "hit": None},
                 "rust-gate/win-x64": {"job": "rust-gate", "scheduled": False, "hit": self.HIT},
                 "gpu-linux": {"job": "gpu-linux", "scheduled": True, "hit": None}}
        problems = ledger.missing_ledger_inputs(units, 2, self.folder)
        self.assertEqual(problems, [
            "linux ran here, but its evidence-linux-2 holds no test list or catalog, so no test is removed",
            "macos/osx-arm64 ran here, but this build holds no evidence-macos-osx-arm64-<attempt> up to attempt 2 "
            "(.github/ci-units.yml `ledger: true`): its tests' catalogs and results are missing, so no test is removed",
            "rust-gate/win-x64 was reused, but its evidence-rust-win-x64-2 holds no results file, so no test is removed",
            "target-tests/win-arm64 was reused, but this build holds no evidence-win-arm64-<attempt> up to attempt 2 "
            "(.github/ci-units.yml `ledger: true`): its tests' catalogs and results are missing, so no test is removed"])

    def test_no_plan_or_units_the_plan_left_out_require_nothing(self):
        self.assertEqual(ledger.missing_ledger_inputs(None, 1, self.folder), [])
        self.assertEqual(ledger.missing_ledger_inputs({"gpu-windows": {"scheduled": True, "hit": None}}, 1, self.folder),
                         [])

    def test_a_reused_unit_whose_artifact_is_missing_fails_and_removes_no_test(self):
        """Build C read with only its linux-x64 catalog, as when the windows leg was reused and its evidence was not
        restored: Shortcut, which B lists on win-x64 alone, and Old, which C no longer lists, are kept as B has them."""
        units = {"windows": {"job": "windows", "gate": True, "scheduled": False, "hit": self.HIT}}
        catalogs = [("linux-x64", FIXTURE / "C" / f"catalog-{P}-linux-x64.json")]
        with History() as history:
            history.chain("B")
            code, document, err = history.build("C", [history.candidate("B")], catalogs=catalogs,
                                                extra_arguments=["--plan-units", json.dumps(units)])
            _, unplanned, _ = history.build("C", [history.candidate("B")], catalogs=catalogs)
        self.assertEqual(code, 1, err)
        self.assertIn("::error::test-ledger: windows was reused, but this build holds no evidence-windows-<attempt> up to "
                      "attempt 1", err)
        self.assertEqual([entry["method"] for entry in document["tests"] if entry["removed"] is not None], [])
        self.assertIn(f"an input this build requires is missing, so {WIN} of {P} is neither present nor removed", err)
        self.assertEqual(test(document, P, WIN)["targets"], ["win-x64"], "kept as the ancestor has it")
        self.assertIsNotNone(test(unplanned, P, WIN)["removed"], "without the plan's requirement it would be removed")


if __name__ == "__main__":
    unittest.main()
