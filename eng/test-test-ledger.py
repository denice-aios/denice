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
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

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
              deleted=()):
        """Runs `build` for one of the story's builds; (exit code, ledger or None, error output). monikers is True for
        the fixture workspace's report, a path for another report, or False for none; rust_list replaces the build's
        own nextest list; oldest names the build of the oldest push run GitHub still lists, and deleted the run
        numbers missing since the nearest ancestor's run (runs deleted on their own)."""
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
        if archive is not None:
            answer = self.work / f"archive-{name}-{attempt}.json"
            answer.write_text(json.dumps(archive))
            arguments += ["--candidates", str(answer)]
        for rid, path in catalogs if catalogs is not None else [(rid, files / f"catalog-{P}-{rid}.json") for rid in TARGETS
                                                                if (files / f"catalog-{P}-{rid}.json").is_file()]:
            arguments += ["--catalog", rid, str(path)]
        rust_list = rust_list or files / "nextest-list-linux-x64.json"
        if rust_list.is_file():
            arguments += ["--rust-list", "linux-x64", str(rust_list)]
        if monikers:
            arguments += ["--rust-monikers", str(self.monikers() if monikers is True else monikers)]
        for path in results if results is not None else sorted(files.glob("*tests-*.json")):
            arguments += ["--results", str(path)]
        if recovered:
            arguments.append("--recovered")
        if gaps is not None:
            arguments += ["--gaps", str(gaps)]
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
    restored from the proof's run with origin.json at the artifact's root (.github/ci-units.yml `ledger: true`). The
    ledger job finds catalogs at */test-catalogs/<rid>/*.json and results as tests-<rid>.json, as here."""
    PROOF = {"run": 150, "attempt": 2, "sha": "f" * 40}

    def artifacts(self, history, proven):
        """B's evidence, one artifact per target as the ledger job downloads them; `proven` targets restored with
        origin.json. ([(rid, catalog)], [results])."""
        catalogs, results = [], []
        for rid in TARGETS:
            folder = history.work / "ledger-inputs" / f"evidence-{rid}"
            (folder / "test-catalogs" / rid).mkdir(parents=True, exist_ok=True)
            shutil.copyfile(FIXTURE / "B" / f"catalog-{P}-{rid}.json", folder / "test-catalogs" / rid / f"{P}.json")
            shutil.copyfile(FIXTURE / "B" / f"tests-{rid}.json", folder / f"tests-{rid}.json")
            if rid in proven:
                (folder / "origin.json").write_text(json.dumps(self.PROOF))
            catalogs.append((rid, folder / "test-catalogs" / rid / f"{P}.json"))
            results.append(folder / f"tests-{rid}.json")
        return catalogs, results

    def build(self, proven):
        with History() as history:
            history.build("A")
            catalogs, results = self.artifacts(history, proven)
            code, document, err = history.build("B", [history.candidate("A")], catalogs=catalogs, results=results)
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


class Inputs(unittest.TestCase):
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
                                     str(FIXTURE / "A/tests-linux-x64.json"), "--out", str(out), "--git", str(history.git_dir)],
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
            found = ledger.results([path])
        self.assertEqual(found[(P, K)], {"cases": {"sha256:1"},
                                         "runs": [("linux-x64", "passed", None), ("linux-x64", "passed", earlier)]})
        self.assertEqual(ledger.first_run(found[(P, K)]["runs"], {"run": 300, "attempt": 1}),
                         {"attempt": 2, "outcome": "passed", "run": 150, "targets": {"linux-x64": "passed"}})


if __name__ == "__main__":
    unittest.main()
