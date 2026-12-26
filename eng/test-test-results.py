#!/usr/bin/env python3
"""Fixture tests for eng/test-results.py (tests-<rid>.json). Each test lays out a target's TestResults/<rid>/ folder and
retry reports as CI leaves them, from TRX reports cut down from real CI evidence (eng/fixtures/test-results: run
51172792938's evidence-macos-osx-arm64 and run 51120782182's evidence-linux, a few results each, outcomes changed where
a case needs a failure or a retry), then runs the script as CI does.
  1. A macOS leg's two test runs: a passing, a failing, a retried and a skipped test and a data-driven method with its
     cases; the whole file equals eng/fixtures/test-results/macos-osx-arm64/expected.json, and no failure message, stack
     trace or test output is copied into it.
  2. vstest's attachment copy under In/ and an older report of the same run are not read, whichever is newer; a run's
     report with no result does not hide the project's other run.
  3. A reused project carries its own origin.json; its always-run classes and the projects that ran here have none.
  4. An artifact restored whole carries origin.json at its root only: every project gets that origin, and a retry report
     written on Windows still joins.
  5. No TRX, an unreadable TRX, reports without a result, an outcome the TRX logger does not write and a retry report
     whose pass its rerun's results do not hold: each is an error, and no file is written."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "test-results.py"
FIXTURES = HERE / "fixtures" / "test-results"
MAC, LINUX, WINDOWS = FIXTURES / "macos-osx-arm64", FIXTURES / "linux-x64", FIXTURES / "win-arm64"
# The time every laid-out file gets, so which report is newer never depends on the checkout.
NOW = 1_766_440_000
REUSED_ORIGIN = {"run": 51120782182, "attempt": 1, "sha": "6f1c0e3a9b2d4c5e8f7a1b0c9d8e7f6a5b4c3d2e"}
RESTORED_ORIGIN = {"run": 51094888603, "attempt": 2, "sha": "e7f7c0f0a1b2c3d4e5f60718293a4b5c6d7e8f90"}


def lay_out(root, files, older=()):
    """Copies each fixture to its place under root ({place: fixture}); the places in older are an hour older."""
    for place, fixture in files.items():
        target = root / place
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(fixture, target)
        stamp = NOW - 3600 if place in older else NOW
        os.utime(target, (stamp, stamp))


def mac_leg():
    """A macOS leg as CI leaves it: both test runs' reports, vstest's attachment copy, an older report of the first run
    and both runs' retry reports with the reruns' own reports."""
    results, reruns = "TestResults/osx-arm64", "evidence/unstable-reruns"
    return {
        f"{results}/Denice.Tests/macos-osx-arm64.trx": MAC / "Denice.Tests.trx",
        f"{results}/Denice.Tests/macos-osx-arm64.real-time.trx": MAC / "Denice.Tests.real-time.trx",
        f"{results}/Denice.Tests/_iad20-fj921-12A0EB999B7A_2026-12-22_21_36_16/In/iad20-fj921-12A0EB999B7A/macos-osx-arm64.trx":
            MAC / "Denice.Tests.attachment-copy.trx",
        f"{results}/Denice.Tests/earlier/macos-osx-arm64.trx": MAC / "Denice.Tests.older.trx",
        f"{results}/Denice.CrossPlatform.Tests/macos-osx-arm64.trx": MAC / "Denice.CrossPlatform.Tests.trx",
        f"{results}/Denice.CrossPlatform.Tests/macos-osx-arm64.real-time.trx": MAC / "Denice.CrossPlatform.Tests.real-time.trx",
        f"{reruns}/macos-osx-arm64.json": MAC / "macos-osx-arm64.json",
        f"{reruns}/macos-osx-arm64/1/macos-osx-arm64.trx": MAC / "rerun-1.trx",
        f"{reruns}/macos-osx-arm64/2/macos-osx-arm64.trx": MAC / "rerun-2.trx",
        f"{reruns}/macos-osx-arm64/3/macos-osx-arm64.trx": MAC / "rerun-3.trx",
        f"{reruns}/macos-osx-arm64.real-time.json": MAC / "macos-osx-arm64.real-time.json",
    }


def linux_leg():
    """A linux-x64 leg that reused Denice.Tests, ran its always-run classes and ran the analyzer tests."""
    results = "TestResults/linux-x64"
    return {
        f"{results}/Denice.Tests/linux-x64.trx": LINUX / "Denice.Tests.trx",
        f"{results}/Denice.Tests/origin.json": LINUX / "Denice.Tests.origin.json",
        f"{results}/Denice.Tests.always/Denice.Tests.always.trx": LINUX / "Denice.Tests.always.trx",
        f"{results}/Denice.Analyzers.Tests/linux-x64.trx": LINUX / "Denice.Analyzers.Tests.trx",
    }


def run(cwd, rid, results, output, reruns="evidence/unstable-reruns", environ=None, passes=None, projects=None):
    """Runs the script as CI does; (exit code, stderr, the document it wrote or None). The job's test runs (`passes`)
    and the checkout's test projects (`projects`, laid out as tests/<name>/<name>.Tests.csproj in a stand-in checkout)
    default to the ones the fixture's reports hold."""
    env = {key: value for key, value in os.environ.items() if not key.startswith("GITHUB_")}
    env.update(environ or {})
    folder = Path(cwd) / results
    # The always-run classes of a reused project report from <project>.always/, outside the job's test runs.
    found = [path for path in folder.glob("*/*.trx") if not path.parent.name.endswith(".always")] if folder.is_dir() else []
    passes = passes or sorted({path.stem for path in found}) or ["none"]
    projects = sorted({path.parent.name for path in found if path.parent.name.endswith(".Tests")}) if projects is None else projects
    checkout = Path(tempfile.mkdtemp())
    for project in projects:
        (checkout / "tests" / project).mkdir(parents=True)
        (checkout / "tests" / project / f"{project}.csproj").write_text("<Project />")
    process = subprocess.run([sys.executable, "-IB", str(SCRIPT), rid, str(results), str(output), "--reruns", str(reruns),
                              "--repository", str(checkout), *[arg for name in passes for arg in ("--pass", name)]],
                             cwd=cwd, env=env, capture_output=True, text=True, check=False)
    shutil.rmtree(checkout)
    path = Path(cwd) / output
    return process.returncode, process.stderr, json.loads(path.read_text()) if path.is_file() else None


def by_method(document):
    return {(test["project"], test["method"], test["pass"]): test for test in document["tests"]}


class TempDir(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)


class MacLegTests(TempDir):
    """Cases 1 and 2."""

    def setUp(self):
        super().setUp()
        lay_out(self.root, mac_leg(), older={"TestResults/osx-arm64/Denice.Tests/earlier/macos-osx-arm64.trx"})
        newest = self.root / "TestResults/osx-arm64/Denice.Tests/macos-osx-arm64.real-time.trx"
        copy = next((self.root / "TestResults/osx-arm64/Denice.Tests").glob("*/In/*/macos-osx-arm64.trx"))
        os.utime(newest, (NOW + 60, NOW + 60))
        os.utime(copy, (NOW + 120, NOW + 120))
        self.code, self.stderr, self.document = run(
            self.root, "osx-arm64", "TestResults/osx-arm64", "evidence/tests-osx-arm64.json",
            environ={"GITHUB_RUN_ID": "51172792938", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_JOB": "macos"})
        self.assertEqual(self.code, 0, self.stderr)
        self.tests = by_method(self.document)

    def test_the_file_is_the_expected_one(self):
        self.assertEqual(self.document, json.loads((MAC / "expected.json").read_text()))

    def test_each_outcome(self):
        outcome = {key[1].rsplit(".", 1)[1] + "/" + key[2]: test["outcome"] for key, test in self.tests.items()}
        self.assertEqual(outcome["TheWelcomeComesFirstWithTheProtocolAndEverySchema/macos-osx-arm64"], "passed")
        self.assertEqual(outcome["TheOrbsCostIsMeasuredPartByPart/macos-osx-arm64.real-time"], "failed")
        self.assertEqual(outcome["RecordingCarriesAudioAcrossARecovery/macos-osx-arm64"], "skipped")
        retried = "Mark_WritesItsNameAndRunTime_AndWait_WaitsOutWhatIsLeft_ThenReturnsAtOnceWhenItHasPassed/macos-osx-arm64"
        self.assertEqual(outcome[retried], "passed-on-retry")
        self.assertEqual(outcome["AnHttpErrorFromTheDownload_FailsAndRecordsNothing/macos-osx-arm64"], "failed")

    def test_a_retried_test_keeps_both_attempts(self):
        retried = self.tests[("Denice.Tests", "Denice.Tests.ScriptExecutionTests.Mark_WritesItsNameAndRunTime_AndWait_"
                              "WaitsOutWhatIsLeft_ThenReturnsAtOnceWhenItHasPassed", "macos-osx-arm64")]
        self.assertEqual(retried["attempts"], [{"attempt": 1, "outcome": "failed"}, {"attempt": 2, "outcome": "passed"}])
        still = self.tests[("Denice.Tests", "Denice.Tests.UpdateServiceTests.AnHttpErrorFromTheDownload_FailsAndRecordsNothing",
                            "macos-osx-arm64")]
        self.assertEqual(still["attempts"], [{"attempt": 1, "outcome": "failed"}, {"attempt": 2, "outcome": "failed"}])

    def test_a_data_driven_method_lists_each_case(self):
        method = "Denice.Tests.ScriptValueTests.Same_IsTheSameKindWithTheSameContents"
        theory = self.tests[("Denice.Tests", method, "macos-osx-arm64")]
        rows = {"(first: [ 1 ], second: [ 1 ], same: True)": "passed", "(first: a, second: a, same: True)": "passed",
                "(first: true, second: true, same: True)": "passed-on-retry"}
        self.assertEqual({case["id"]: case["outcome"] for case in theory["cases"]},
                         {"sha256:" + hashlib.sha256((method + row).encode()).hexdigest()[:16]: outcome
                          for row, outcome in rows.items()})
        self.assertNotIn("first:", json.dumps(theory), "a case's data row is a test input and is never written")
        self.assertEqual(theory["outcome"], "passed-on-retry")
        plain = self.tests[("Denice.Tests", "Denice.Tests.ScreenChannelTests.TheWelcomeComesFirstWithTheProtocolAndEverySchema",
                            "macos-osx-arm64")]
        self.assertEqual(plain["cases"], [])

    def test_no_message_stack_trace_or_moniker_is_written(self):
        text = (self.root / "evidence/tests-osx-arm64.json").read_text()
        for leaked in ("Assert.True", "descheduled", "budget", "line 88", "RuntimeMethodHandle", "Needs real Mac hardware",
                       "xUnit.net"):
            self.assertNotIn(leaked, text)
        self.assertTrue(all(test["monikers"] == [] and "message" not in test for test in self.document["tests"]))

    def test_the_attachment_copy_and_the_older_report_are_not_read(self):
        # The copy says the welcome test failed and the older report holds a test the current run does not.
        self.assertEqual(self.tests[("Denice.Tests", "Denice.Tests.ScreenChannelTests.TheWelcomeComesFirstWithTheProtocol"
                                     "AndEverySchema", "macos-osx-arm64")]["outcome"], "passed")
        self.assertFalse(any("LookupTests" in method for _, method, _ in self.tests))
        self.assertIn("skipping TRX attachment copy", self.stderr)
        self.assertIn("skipping older report", self.stderr)

    def test_the_newer_of_two_reports_of_one_run_counts(self):
        older = self.root / "TestResults/osx-arm64/Denice.Tests/earlier/macos-osx-arm64.trx"
        os.utime(older, (NOW + 30, NOW + 30))
        code, stderr, document = run(self.root, "osx-arm64", "TestResults/osx-arm64", "evidence/again.json")
        self.assertEqual(code, 0, stderr)
        methods = {method for project, method, _ in by_method(document) if project == "Denice.Tests"}
        self.assertEqual(methods, {"Denice.Tests.Composition.LookupTests.ATestThatFailsWhatItDidNotFake_NeedsNoProduction"})


class CompletenessTests(TempDir):
    """Every test project reports on every test run of the job, or there is no verdict."""

    def test_a_project_or_a_test_run_without_its_report_writes_nothing(self):
        lay_out(self.root, mac_leg())
        for passes, projects, missing in (
                (None, ["Denice.Tests", "Denice.CrossPlatform.Tests", "Denice.Engine.Tests"],
                 "Denice.Engine.Tests (macos-osx-arm64), Denice.Engine.Tests (macos-osx-arm64.real-time)"),
                (["macos-osx-arm64", "macos-osx-arm64.real-time", "macos-osx-arm64.third"], None,
                 "Denice.CrossPlatform.Tests (macos-osx-arm64.third), Denice.Tests (macos-osx-arm64.third)")):
            with self.subTest(missing=missing):
                code, error, document = run(self.root, "osx-arm64", "TestResults/osx-arm64", "evidence/tests-osx-arm64.json",
                                            passes=passes, projects=projects)
                self.assertEqual((code, document), (1, None))
                self.assertIn(f"no report under TestResults/osx-arm64 for {missing}: those test runs' results are unknown",
                              error)


class OriginTests(TempDir):
    """Cases 3 and 4."""

    def test_a_reused_project_carries_its_own_origin(self):
        lay_out(self.root, linux_leg())
        code, stderr, document = run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/tests-linux-x64.json")
        self.assertEqual(code, 0, stderr)
        origins = {(test["project"], test["pass"]): test["origin"] for test in document["tests"]}
        self.assertEqual(origins, {("Denice.Analyzers.Tests", "linux-x64"): None, ("Denice.Tests", "linux-x64"): REUSED_ORIGIN,
                                   ("Denice.Tests.always", "Denice.Tests.always"): None})
        self.assertTrue(all(test["outcome"] == "passed" for test in document["tests"]))

    def test_a_projects_own_origin_comes_before_the_artifacts(self):
        lay_out(self.root, {**linux_leg(), "origin.json": WINDOWS / "origin.json"})
        code, stderr, document = run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/tests-linux-x64.json")
        self.assertEqual(code, 0, stderr)
        origins = {test["project"]: test["origin"] for test in document["tests"]}
        self.assertEqual(origins, {"Denice.Analyzers.Tests": RESTORED_ORIGIN, "Denice.Tests": REUSED_ORIGIN,
                                   "Denice.Tests.always": RESTORED_ORIGIN})

    def test_a_restored_artifact_gives_every_project_its_root_origin(self):
        artifact = self.root / "evidence-win-arm64"
        lay_out(artifact, {
            "origin.json": WINDOWS / "origin.json",
            "TestResults/win-arm64/Denice.Tests/win-arm64.trx": WINDOWS / "Denice.Tests.trx",
            "evidence/unstable-reruns/win-arm64.json": WINDOWS / "win-arm64.json",
            "evidence/unstable-reruns/win-arm64/1/win-arm64.trx": WINDOWS / "rerun-1.trx",
        })
        code, stderr, document = run(self.root, "win-arm64", artifact / "TestResults/win-arm64", "tests-win-arm64.json",
                                     reruns=artifact / "evidence/unstable-reruns")
        self.assertEqual(code, 0, stderr)
        self.assertEqual({json.dumps(test["origin"]) for test in document["tests"]}, {json.dumps(RESTORED_ORIGIN)})
        self.assertEqual(sorted((test["outcome"], [a["outcome"] for a in test["attempts"]]) for test in document["tests"]),
                         [("passed", ["passed"]), ("passed-on-retry", ["failed", "passed"])])


class RefusalTests(TempDir):
    """Case 5: an error, and no file."""

    def refused(self, says, rid="osx-arm64", results="TestResults/osx-arm64"):
        code, stderr, document = run(self.root, rid, results, "evidence/tests.json")
        self.assertEqual(code, 1, stderr)
        self.assertIn(f"::error::test-results {rid}: ", stderr)
        self.assertIn(says, stderr)
        self.assertIsNone(document)

    def test_no_trx_is_an_error(self):
        log = self.root / "TestResults/linux-x64/Denice.Tests/diag/vstest.log"
        log.parent.mkdir(parents=True)
        log.write_text("TpTrace Verbose: 0 : vstest.console.dll\n")
        self.refused("no TRX report under TestResults/linux-x64", "linux-x64", "TestResults/linux-x64")

    def test_no_results_folder_is_an_error(self):
        self.refused("no TRX report under TestResults/osx-arm64")

    def test_an_unreadable_trx_is_an_error(self):
        lay_out(self.root, mac_leg())
        report = self.root / "TestResults/osx-arm64/Denice.CrossPlatform.Tests/macos-osx-arm64.trx"
        report.write_bytes(report.read_bytes()[:900])
        self.refused("cannot be read as a TRX report")

    def test_reports_without_a_result_are_an_error(self):
        lay_out(self.root, {"TestResults/osx-arm64/Denice.Tests/macos-osx-arm64.real-time.trx": MAC / "Denice.Tests.real-time.trx"})
        self.refused("hold no test result")

    def test_an_outcome_the_trx_logger_does_not_write_is_an_error(self):
        lay_out(self.root, mac_leg())
        report = self.root / "TestResults/osx-arm64/Denice.CrossPlatform.Tests/macos-osx-arm64.trx"
        report.write_text(report.read_text(encoding="utf-8-sig").replace('outcome="Passed"', 'outcome="Inconclusive"'))
        self.refused("'Inconclusive', which the TRX logger does not write")

    def test_a_rerun_pass_its_results_do_not_hold_is_an_error(self):
        lay_out(self.root, mac_leg())
        (self.root / "evidence/unstable-reruns/macos-osx-arm64/1/macos-osx-arm64.trx").unlink()
        self.refused("says the rerun of")


if __name__ == "__main__":
    unittest.main()
