#!/usr/bin/env python3
"""Fixture tests for eng/test-results.py (tests-<rid>.json). Each test lays out a target's TestResults/<rid>/ folder and
retry reports as CI leaves them, from TRX reports cut down from real CI evidence (eng/fixtures/test-results: run
51172792938's evidence-macos-osx-arm64 and run 51120782182's evidence-linux, a few results each, outcomes changed where
a case needs a failure or a retry), then runs the script as CI does.
  1. A macOS leg's two test runs: a passing, a failing, a retried and a skipped test and a data-driven method with its
     cases, one entry per method with each run under it; the whole file equals eng/fixtures/test-results/macos-osx-arm64/expected.json, and no failure message, stack
     trace or test output is copied into it.
  2. vstest's attachment copy under In/ and an older report of the same run are not read, whichever is newer; a run's
     report with no result does not hide the project's other run.
  3. A reused project carries its own origin.json; its always-run classes and the projects that ran here have none.
  4. An artifact restored whole carries origin.json at its root only: every project gets that origin, and a retry report
     written on Windows still joins.
  5. No TRX, an unreadable TRX, reports without a result, an outcome the TRX logger does not write and a retry report
     whose pass its rerun's results do not hold: each is an error, and no file is written.
  6. The VSTest filter evaluator: each operator, case, a trait a method lacks, a bare value, & before |, parentheses,
     escapes, Name and ClassName read as traits as the xUnit adapter reads them, an empty filter, and every filter it
     cannot read (an open parenthesis, a missing condition, a ! alone, DisplayName, two operators, a bad escape).
  7. Catalogs (--catalog) with each test run's selection (--selection, --always-filter): each method gets its catalog's
     monikers in every run; a catalogued method its run selected with no result is not-run, and one no run selected has
     no entry, in the macOS real-time run (the job's filter and the real-time classes) and in a reused project's
     always-run classes; an unreadable filter, a result the filter or the catalog does not account for, a run without a
     selection, catalogs without selections, always-run results without their filter, an unreadable catalog, another
     schema and two catalogs of one assembly are each an error, and no file is written. A project without a catalog is
     written as unavailable, every method it reported, while the others keep their record; with no catalog at all,
     every project is.
  8. The GPU hardware run: its report laid out under TestResults with only its project (--project), its retry report
     (--reruns, one file) naming the report where the run left it, joined by that name; its selection
     (Category=GpuHardware) makes a catalogued GpuHardware test with no result not-run. A name two reports share is an
     error.
One entry per method throughout: its runs by name, and the worst of their outcomes."""
import importlib.util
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


def run(cwd, rid, results, output, reruns="evidence/unstable-reruns", environ=None, passes=None, projects=None,
        catalogs=(), selections=(), always=None, extra=()):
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
                              "--repository", str(checkout), *[arg for name in passes for arg in ("--pass", name)],
                              *[arg for catalog in catalogs for arg in ("--catalog", str(catalog))],
                              *[arg for selection in selections for arg in ("--selection", selection)],
                              *(["--always-filter", always] if always is not None else []), *extra],
                             cwd=cwd, env=env, capture_output=True, text=True, check=False)
    shutil.rmtree(checkout)
    path = Path(cwd) / output
    return process.returncode, process.stderr, json.loads(path.read_text()) if path.is_file() else None


def write_catalog(path, assembly, monikers, schema=1, traits=None):
    """Writes a test catalog as a test project's entry point does for test-catalog, one entry per method in `monikers`
    ({method: [moniker]}), with its traits ({method: {name: [value]}}); returns its path."""
    traits = traits or {}
    tests = [{"case-sources": [], "class": method.rsplit(".", 1)[0], "kind": "fact", "method": method, "monikers": names,
              "renamed-from": None, "traits": traits.get(method, {}), "unstable": []}
             for method, names in sorted(monikers.items())]
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps({"assembly": assembly, "schema": schema, "tests": tests}, indent=2))
    return path


def by_method(document):
    return {(test["project"], test["method"]): test for test in document["tests"]}


def by_run(document):
    """Each test run's result of each method: {(project, method, run name): result}."""
    return {(test["project"], test["method"], name): result for test in document["tests"] for name, result in test["runs"].items()}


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
        self.tests = by_run(self.document)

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

    def test_one_entry_per_method_with_the_worst_of_its_runs(self):
        self.assertEqual(len(self.document["tests"]), len(by_method(self.document)))
        orb = by_method(self.document)[("Denice.CrossPlatform.Tests",
                                        "Denice.CrossPlatform.Tests.OrbCostTests.TheOrbsCostIsMeasuredPartByPart")]
        self.assertEqual({name: run["outcome"] for name, run in orb["runs"].items()},
                         {"macos-osx-arm64": "passed", "macos-osx-arm64.real-time": "failed"})
        self.assertEqual(orb["outcome"], "failed")

    def test_a_retried_test_keeps_both_attempts(self):
        method = ("Denice.Tests.ScriptExecutionTests.Mark_WritesItsNameAndRunTime_AndWait_WaitsOutWhatIsLeft_"
                  "ThenReturnsAtOnceWhenItHasPassed")
        retried = self.tests[("Denice.Tests", method, "macos-osx-arm64")]
        self.assertEqual(retried["attempts"], [{"attempt": 1, "outcome": "failed"}, {"attempt": 2, "outcome": "passed"}])
        self.assertEqual(by_method(self.document)[("Denice.Tests", method)]["outcome"], "passed-on-retry")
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
        for leaked in ("Assert.True", "descheduled", "budget", "line 88", "RuntimeMethodHandle", "xUnit.net"):
            self.assertNotIn(leaked, text)
        self.assertTrue(all(test["monikers"] == [] and "message" not in json.dumps(test) for test in self.document["tests"]))

    def test_a_skipped_run_records_its_declared_skip_reason_and_no_other_run_does(self):
        """"Record explicit skip reasons separately": the skipped test's run carries the reason its [Fact(Skip = ...)]
        declares (the TRX result's message), in the skip-reason field the Rust results use; every other run's is null,
        and a failed result's message is never read into it."""
        reasons = {key: run["skip-reason"] for key, run in self.tests.items()}
        recording = ("Denice.CrossPlatform.Tests",
                     "Denice.CrossPlatform.Tests.DesktopExecutionTests.RecordingCarriesAudioAcrossARecovery", "macos-osx-arm64")
        self.assertEqual(reasons.pop(recording),
                         "Needs real Mac hardware: the hosted runner can't keep real-time audio on schedule (#81)")
        self.assertEqual(set(reasons.values()), {None})
        self.assertEqual((self.root / "evidence/tests-osx-arm64.json").read_text().count("Needs real Mac hardware"), 1)

    def test_a_skip_without_a_reason_records_none(self):
        trx = (MAC / "Denice.CrossPlatform.Tests.trx").read_text()
        start, end = trx.index("<Output>"), trx.index("</Output>") + len("</Output>")
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "report.trx"
            path.write_text(trx[:start] + trx[end:])
            found = [result for result in test_results.read_report(path) if result[2] == "skipped"]
        self.assertEqual([result[3] for result in found], [None])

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
        methods = {method for project, method in by_method(document) if project == "Denice.Tests"}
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
        origins = {(project, name): run["origin"] for (project, _, name), run in by_run(document).items()}
        self.assertEqual(origins, {("Denice.Analyzers.Tests", "linux-x64"): None, ("Denice.Tests", "linux-x64"): REUSED_ORIGIN,
                                   ("Denice.Tests", "Denice.Tests.always"): None})
        self.assertTrue(all(test["outcome"] == "passed" for test in document["tests"]))
        # The always-run class ran here and in the reused run: one entry, each run with its own origin.
        version = by_method(document)[("Denice.Tests", "Denice.Tests.VersionStampTests.AssemblyVersionFieldsAreWithinRange")]
        self.assertEqual({name: run["origin"] for name, run in version["runs"].items()},
                         {"linux-x64": REUSED_ORIGIN, "Denice.Tests.always": None})

    def test_a_projects_own_origin_comes_before_the_artifacts(self):
        lay_out(self.root, {**linux_leg(), "origin.json": WINDOWS / "origin.json"})
        code, stderr, document = run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/tests-linux-x64.json")
        self.assertEqual(code, 0, stderr)
        origins = {(project, name): run["origin"] for (project, _, name), run in by_run(document).items()}
        self.assertEqual(origins, {("Denice.Analyzers.Tests", "linux-x64"): RESTORED_ORIGIN,
                                   ("Denice.Tests", "linux-x64"): REUSED_ORIGIN,
                                   ("Denice.Tests", "Denice.Tests.always"): RESTORED_ORIGIN})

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
        runs = by_run(document).values()
        self.assertEqual({json.dumps(run["origin"]) for run in runs}, {json.dumps(RESTORED_ORIGIN)})
        self.assertEqual(sorted((run["outcome"], [a["outcome"] for a in run["attempts"]]) for run in runs),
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


_spec = importlib.util.spec_from_file_location("test_results", SCRIPT)
test_results = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(test_results)


class FilterTests(unittest.TestCase):
    """Case 6."""

    METHOD = "Denice.CrossPlatform.Tests.OrbCostTests.TheOrbsCostIsMeasuredPartByPart"
    TRAITS = {"Category": ["GpuHardware", "Proof"], "Stability": ["Unstable"]}

    def selects(self, text, method=METHOD, traits=None):
        return test_results.Filter(text).selects(method, self.TRAITS if traits is None else traits)

    def refused(self, text, says):
        with self.assertRaises(test_results.Refused) as raised:
            test_results.Filter(text)
        self.assertIn(says, str(raised.exception))

    def test_each_operator_on_the_name_and_on_a_trait(self):
        for text, selected in (
                (f"FullyQualifiedName={self.METHOD}", True), ("FullyQualifiedName=Denice.CrossPlatform.Tests.OrbCostTests", False),
                (f"FullyQualifiedName!={self.METHOD}", False), ("FullyQualifiedName!=Other", True),
                ("FullyQualifiedName~OrbCostTests.", True), ("FullyQualifiedName~DesktopExecution", False),
                ("FullyQualifiedName!~OrbCostTests.", False), ("FullyQualifiedName!~DesktopExecution", True),
                ("Category=Proof", True), ("Category=SoftwareGraphics", False),
                ("Category!=GpuHardware", False), ("Category!=SoftwareGraphics", True),
                ("Category~Hard", True), ("Category~Soft", False), ("Category!~Hard", False), ("Category!~Soft", True)):
            with self.subTest(text=text):
                self.assertEqual(self.selects(text), selected)

    def test_names_and_values_ignore_case(self):
        self.assertTrue(self.selects("category=gpuhardware&fullyqualifiedname~orbcosttests."))

    def test_a_trait_the_method_lacks(self):
        self.assertEqual([self.selects(text, traits={}) for text in ("Category=Proof", "Category~P", "Category!=Proof", "Category!~P")],
                         [False, False, True, True])

    def test_name_and_class_name_are_traits_as_the_xunit_adapter_reads_them(self):
        self.assertFalse(self.selects("ClassName=Denice.CrossPlatform.Tests.OrbCostTests"))
        self.assertFalse(self.selects("Name=TheOrbsCostIsMeasuredPartByPart"))
        self.assertTrue(self.selects("ClassName!=Denice.CrossPlatform.Tests.OrbCostTests"))
        self.assertTrue(self.selects("Name=x", traits={"name": ["X"]}))

    def test_a_bare_value_is_a_name_that_contains_it(self):
        self.assertTrue(self.selects("OrbCostTests.TheOrbs"))
        self.assertFalse(self.selects("DesktopExecutionTests"))

    def test_and_comes_before_or(self):
        # A | (B & C): true by A alone; (A | B) & C would be false.
        self.assertTrue(self.selects("FullyQualifiedName~OrbCost|FullyQualifiedName~Desktop&Category=None"))
        self.assertFalse(self.selects("Category=None&FullyQualifiedName~OrbCost|FullyQualifiedName~Desktop"))

    def test_parentheses_group(self):
        self.assertFalse(self.selects("(FullyQualifiedName~OrbCost|FullyQualifiedName~Desktop)&Category=None"))
        self.assertTrue(self.selects("(Category!=SoftwareGraphics)&((FullyQualifiedName~Desktop)|(FullyQualifiedName~OrbCostTests.))"))
        self.assertTrue(self.selects(" ( Category != SoftwareGraphics ) & ( FullyQualifiedName ~ OrbCostTests. ) "))

    def test_an_escape_is_its_character(self):
        self.assertTrue(self.selects("Diagnostic=a\\(b\\)\\&c\\|d\\=e\\!f\\~g\\\\h", traits={"Diagnostic": ["a(b)&c|d=e!f~g\\h"]}))

    def test_an_empty_filter_selects_every_test(self):
        self.assertTrue(self.selects(""))
        self.assertTrue(self.selects("   ", traits={}))

    def test_a_filter_it_cannot_read_is_refused(self):
        for text, says in (("(Category=Proof", "a ( is not closed"), ("Category=Proof)", "unexpected ')'"),
                           ("Category=Proof&", "a condition is missing"), ("|Category=Proof", "a condition is missing"),
                           ("()", "a condition is missing"), ("A&!(B)", "starts with !"),
                           ("!Category=Proof", "starts with !"), ("DisplayName~Orb", "DisplayName names each case"),
                           ("Category=Proof=GpuHardware", "more than one operator"), ("Category=", "needs a property and a value"),
                           ("=Proof", "needs a property and a value"), ("Category=a\\b", "escapes nothing VSTest escapes")):
            with self.subTest(text=text):
                self.refused(text, says)


class CatalogTests(TempDir):
    """Case 7."""

    WELCOME = "Denice.Tests.ScreenChannelTests.TheWelcomeComesFirstWithTheProtocolAndEverySchema"
    NEVER_RAN = "Denice.Tests.ScreenChannelTests.ACatalogedTestTheRunLeftOut"
    ORB = "Denice.CrossPlatform.Tests.OrbCostTests.TheOrbsCostIsMeasuredPartByPart"
    DEGRADED = "Denice.CrossPlatform.Tests.OrbCostTests.ADegradedFrame_CostsLittleMoreThanAnIdleOne"
    RECORDING = "Denice.CrossPlatform.Tests.DesktopExecutionTests.RecordingCarriesAudioAcrossARecovery"
    NATIVE = "Denice.CrossPlatform.Tests.DesktopExecutionTests.NativeDesktopCompletesWithRenderedContent"
    SOFTWARE = "Denice.CrossPlatform.Tests.DesktopExecutionTests.SoftwareGraphicsOnly"
    # The osx-arm64 leg's filter (.github/ci-units.yml) and its real-time run's classes (ci.yml REAL_TIME_FILTER).
    MAC_FILTER = "Category!=SoftwareGraphics"
    REAL_TIME = f"FullyQualifiedName~{NATIVE}|FullyQualifiedName~Denice.CrossPlatform.Tests.OrbCostTests."
    MAC_SELECTIONS = [f"macos-osx-arm64={MAC_FILTER}", f"macos-osx-arm64.real-time={MAC_FILTER}",
                      f"macos-osx-arm64.real-time={REAL_TIME}"]
    LEG_FILTER = "Category!=GpuHardware&Category!=Proof"
    VERSION = "Denice.Tests.VersionStampTests.AssemblyVersionFieldsAreWithinRange"
    BUILD_INFO = "Denice.Tests.BoundariesBuildInfoTests.TheBuildInfoIsThisBuilds"
    SHARED = "Denice.Tests.Composition.AllTests.ASharedServiceBuiltFromItems_IsKeptOnTheHighestLayerThatAddedOne"
    ANALYZER = "Denice.Analyzers.Tests.RawPrimitiveOnlyInOwnerAnalyzerTests.FileCall_InPerOsPlatformLibrary_IsStillReported"

    def lay_out_mac_leg(self):
        lay_out(self.root, mac_leg(), older={"TestResults/osx-arm64/Denice.Tests/earlier/macos-osx-arm64.trx"})

    def mac_catalogs(self, extra=None):
        gpu = {"Category": ["GpuHardware"]}
        return [write_catalog(self.root / "catalogs/Denice.Tests.json", "Denice.Tests", {
                    self.WELCOME: ["tabs-r1", "tabs-r3"], self.NEVER_RAN: ["tabs-r2"],
                    "Denice.Tests.ScriptExecutionTests.Mark_WritesItsNameAndRunTime_AndWait_WaitsOutWhatIsLeft_ThenReturnsAtOnceWhenItHasPassed": [],
                    "Denice.Tests.ScriptValueTests.Same_IsTheSameKindWithTheSameContents": [],
                    "Denice.Tests.UpdateServiceTests.AnHttpErrorFromTheDownload_FailsAndRecordsNothing": [], **(extra or {})}),
                write_catalog(self.root / "catalogs/Denice.CrossPlatform.Tests.json", "Denice.CrossPlatform.Tests",
                              {self.ORB: ["orb-r7"], self.DEGRADED: [], self.RECORDING: [], self.NATIVE: [], self.SOFTWARE: []},
                              traits={self.ORB: gpu, self.DEGRADED: gpu, self.SOFTWARE: {"Category": ["SoftwareGraphics"]}})]

    def run_mac(self, catalogs=None, selections=None):
        self.lay_out_mac_leg()
        return run(self.root, "osx-arm64", "TestResults/osx-arm64", "evidence/tests-osx-arm64.json",
                   catalogs=self.mac_catalogs() if catalogs is None else catalogs,
                   selections=self.MAC_SELECTIONS if selections is None else selections)

    def test_each_method_gets_its_catalogs_monikers(self):
        code, stderr, document = self.run_mac()
        self.assertEqual(code, 0, stderr)
        monikers = {test["method"]: test["monikers"] for test in document["tests"] if test["monikers"]}
        self.assertEqual(monikers, {self.WELCOME: ["tabs-r1", "tabs-r3"], self.NEVER_RAN: ["tabs-r2"], self.ORB: ["orb-r7"]})
        # Apart from the monikers and the not-run runs, the file is the one written without catalogs.
        expected = json.loads((MAC / "expected.json").read_text())
        ran = []
        for test in document["tests"]:
            runs = {name: run for name, run in test["runs"].items() if run["outcome"] != "not-run"}
            if runs:
                ran.append(dict(test, monikers=[], runs=runs, outcome=test_results.worst([r["outcome"] for r in runs.values()])))
        self.assertEqual(ran, expected["tests"])

    def test_a_selected_method_without_a_result_is_not_run_and_an_unselected_one_has_no_entry(self):
        code, stderr, document = self.run_mac()
        self.assertEqual(code, 0, stderr)
        not_run = {key for key, run in by_run(document).items() if run["outcome"] == "not-run"}
        # The real-time run selects only the real-time classes: the Denice.Tests methods are not in it, and the
        # SoftwareGraphics test is in no run of this leg.
        self.assertEqual(not_run, {("Denice.Tests", self.NEVER_RAN, "macos-osx-arm64"),
                                   ("Denice.CrossPlatform.Tests", self.DEGRADED, "macos-osx-arm64"),
                                   ("Denice.CrossPlatform.Tests", self.NATIVE, "macos-osx-arm64"),
                                   ("Denice.CrossPlatform.Tests", self.NATIVE, "macos-osx-arm64.real-time")})
        self.assertNotIn(self.SOFTWARE, {test["method"] for test in document["tests"]})
        self.assertEqual(by_method(document)[("Denice.Tests", self.NEVER_RAN)],
                         {"method": self.NEVER_RAN, "monikers": ["tabs-r2"], "outcome": "not-run", "project": "Denice.Tests",
                          "runs": {"macos-osx-arm64": {"attempts": [], "cases": [], "origin": None, "outcome": "not-run",
                                                       "skip-reason": None}}})
        # A run that selected the method and reported nothing outweighs its pass in the other run.
        degraded = by_method(document)[("Denice.CrossPlatform.Tests", self.DEGRADED)]
        self.assertEqual(({name: run["outcome"] for name, run in degraded["runs"].items()}, degraded["outcome"]),
                         ({"macos-osx-arm64": "not-run", "macos-osx-arm64.real-time": "passed"}, "not-run"))

    def test_without_the_real_time_classes_the_real_time_run_would_miss_every_test(self):
        # The same leg with the real-time run's own classes left out: every Denice.Tests method is selected there and
        # has no result, which is what the second selection of that run rules out.
        code, stderr, document = self.run_mac(selections=self.MAC_SELECTIONS[:2])
        self.assertEqual(code, 0, stderr)
        self.assertIn(("Denice.Tests", self.WELCOME, "macos-osx-arm64.real-time"),
                      {key for key, run in by_run(document).items() if run["outcome"] == "not-run"})

    def linux_catalogs(self):
        return [write_catalog(self.root / "catalogs/Denice.Tests.json", "Denice.Tests",
                              {self.VERSION: ["version-r1"], self.BUILD_INFO: [], self.SHARED: []}),
                write_catalog(self.root / "catalogs/Denice.Analyzers.Tests.json", "Denice.Analyzers.Tests", {self.ANALYZER: []})]

    def test_a_reused_projects_always_run_classes_are_selected_by_the_job_filter_and_their_classes(self):
        lay_out(self.root, linux_leg())
        code, stderr, document = run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/tests-linux-x64.json",
                                     catalogs=self.linux_catalogs(), selections=[f"linux-x64={self.LEG_FILTER}"],
                                     always=self.LEG_FILTER)
        self.assertEqual(code, 0, stderr)
        always = {method: run["outcome"] for (_, method, name), run in by_run(document).items() if name == "Denice.Tests.always"}
        # VersionStampTests ran; BoundariesBuildInfoTests is an always-run class with no result; AllTests is not one.
        self.assertEqual(always, {self.VERSION: "passed", self.BUILD_INFO: "not-run"})
        self.assertEqual([(t["project"], t["monikers"]) for t in document["tests"] if t["method"] == self.VERSION],
                         [("Denice.Tests", ["version-r1"])])
        # The reused project's own run selected BoundariesBuildInfoTests too, and its restored report has no result.
        self.assertEqual(by_run(document)[("Denice.Tests", self.BUILD_INFO, "linux-x64")]["outcome"], "not-run")

    def refused(self, says, catalogs=None, selections=None):
        code, stderr, document = self.run_mac(catalogs, selections)
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("::error::test-results osx-arm64: ", stderr)
        self.assertIn(says, stderr)

    def test_a_filter_it_cannot_read_writes_nothing(self):
        self.refused("the test filter 'Category!=SoftwareGraphics&!(Category=Proof)' cannot be evaluated",
                     selections=[f"macos-osx-arm64={self.MAC_FILTER}&!(Category=Proof)", *self.MAC_SELECTIONS[1:]])

    def test_a_result_its_filter_does_not_select_writes_nothing(self):
        self.refused(f"Denice.CrossPlatform.Tests reported {self.ORB} in macos-osx-arm64, but its filter does not select it",
                     selections=[f"macos-osx-arm64={self.MAC_FILTER}&Category!=GpuHardware", *self.MAC_SELECTIONS[1:]])

    def test_a_result_its_catalog_does_not_list_writes_nothing(self):
        catalogs = self.mac_catalogs()
        write_catalog(catalogs[1], "Denice.CrossPlatform.Tests", {self.DEGRADED: []})
        self.refused(f"Denice.CrossPlatform.Tests reported {self.ORB}, which its catalog does not list", catalogs=catalogs)

    def test_a_run_without_a_selection_writes_nothing(self):
        self.refused("no --selection for the test run macos-osx-arm64.real-time", selections=self.MAC_SELECTIONS[:1])

    def test_catalogs_without_selections_write_nothing(self):
        self.refused("catalogs need the selections of the test runs", selections=[])

    def test_always_run_results_without_their_filter_write_nothing(self):
        lay_out(self.root, linux_leg())
        code, stderr, document = run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/tests.json",
                                     catalogs=self.linux_catalogs(), selections=[f"linux-x64={self.LEG_FILTER}"])
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("Denice.Tests.always holds always-run results, but no --always-filter", stderr)

    def test_a_project_without_its_catalog_is_unavailable_and_the_others_keep_their_record(self):
        code, stderr, document = self.run_mac(catalogs=self.mac_catalogs()[:1])
        self.assertEqual(code, 0, stderr)
        self.assertIn("no catalog for Denice.CrossPlatform.Tests: its methods are written as unavailable", stderr)
        crossplatform = [test for test in document["tests"] if test["project"] == "Denice.CrossPlatform.Tests"]
        # Each method it reported, as reported in each run, none not-run (which tests it should have run is unknown).
        self.assertEqual({test["method"]: (test["outcome"], test["monikers"], {n: r["outcome"] for n, r in test["runs"].items()})
                          for test in crossplatform},
                         {self.ORB: ("unavailable", "unavailable", {"macos-osx-arm64": "passed", "macos-osx-arm64.real-time": "failed"}),
                          self.DEGRADED: ("unavailable", "unavailable", {"macos-osx-arm64.real-time": "passed"}),
                          self.RECORDING: ("unavailable", "unavailable", {"macos-osx-arm64": "skipped"})})
        with_catalog, _, _ = run(self.root, "osx-arm64", "TestResults/osx-arm64", "evidence/both.json",
                                 catalogs=self.mac_catalogs(), selections=self.MAC_SELECTIONS)
        both = json.loads((self.root / "evidence/both.json").read_text())
        self.assertEqual(with_catalog, 0)
        self.assertEqual([test for test in document["tests"] if test["project"] == "Denice.Tests"],
                         [test for test in both["tests"] if test["project"] == "Denice.Tests"])

    def test_selections_without_any_catalog_make_every_project_unavailable(self):
        code, stderr, document = self.run_mac(catalogs=[])
        self.assertEqual(code, 0, stderr)
        self.assertEqual({(test["project"], test["outcome"], test["monikers"]) for test in document["tests"]},
                         {("Denice.Tests", "unavailable", "unavailable"),
                          ("Denice.CrossPlatform.Tests", "unavailable", "unavailable")})

    def test_an_unreadable_catalog_writes_nothing(self):
        broken = self.root / "catalogs/broken.json"
        broken.parent.mkdir(parents=True)
        broken.write_text('{"assembly": "Denice.Tests", "schema": 1, "tests": [')
        self.refused(f"the catalog {broken} cannot be read", catalogs=[*self.mac_catalogs(), broken])

    def test_a_catalog_of_another_schema_writes_nothing(self):
        other = write_catalog(self.root / "catalogs/other.json", "Denice.Other.Tests", {}, schema=2)
        self.refused("schema 2, not 1", catalogs=[*self.mac_catalogs(), other])

    def test_two_catalogs_of_one_assembly_write_nothing(self):
        again = write_catalog(self.root / "catalogs/again.json", "Denice.Tests", {self.WELCOME: ["tabs-r9"]})
        self.refused("two catalogs of Denice.Tests are given", catalogs=[*self.mac_catalogs(), again])



class HardwareRunTests(TempDir):
    """Case 8: the GPU hardware run (desktop-capability.yml), its report and retry report where its job leaves them."""

    ORB, DEGRADED = CatalogTests.ORB, CatalogTests.DEGRADED
    RECORDING, SOFTWARE = CatalogTests.RECORDING, CatalogTests.SOFTWARE
    GPU = {"Category": ["GpuHardware"]}

    def lay_out_hardware_run(self, rerun="Passed"):
        """evidence/hardware.trx (the OrbCostTests results: one failed, one passed), its copy laid out as the job lays it
        out, the retry report (evidence/unstable-reruns.json) naming the original, and the rerun's own report."""
        report = (MAC / "Denice.CrossPlatform.Tests.real-time.trx").read_text(encoding="utf-8-sig")
        lay_out(self.root, {"evidence/hardware.trx": MAC / "Denice.CrossPlatform.Tests.real-time.trx",
                            "TestResults/linux-x64/Denice.CrossPlatform.Tests/hardware.trx":
                                MAC / "Denice.CrossPlatform.Tests.real-time.trx"})
        rerun_report = self.root / "evidence/unstable-reruns/1/hardware.trx"
        rerun_report.parent.mkdir(parents=True)
        rerun_report.write_text(report.replace('outcome="Failed"', f'outcome="{rerun}"'))
        (self.root / "evidence/unstable-reruns.json").write_text(json.dumps({"label": "linux-x64 GPU fixtures", "failures": [{
            "test": self.ORB, "outcome": "Failed", "full_name": self.ORB, "trx": "/home/runner/work/denice/denice/evidence/hardware.trx",
            "rerun": {"outcome": rerun}}]}))
        return write_catalog(self.root / "catalogs/Denice.CrossPlatform.Tests.json", "Denice.CrossPlatform.Tests",
                             {self.ORB: ["orb-r7"], self.DEGRADED: [], self.RECORDING: [], self.SOFTWARE: []},
                             traits={self.ORB: self.GPU, self.DEGRADED: self.GPU, self.RECORDING: self.GPU,
                                     self.SOFTWARE: {"Category": ["SoftwareGraphics"]}})

    def run_hardware(self, catalog):
        # The checkout has more test projects than the hardware run covers; --project names the one it does.
        return run(self.root, "linux-x64", "TestResults/linux-x64", "evidence/hardware-tests-linux-x64.json",
                   reruns="evidence/unstable-reruns.json", passes=["hardware"],
                   projects=["Denice.CrossPlatform.Tests", "Denice.Tests"], catalogs=[catalog],
                   selections=["hardware=Category=GpuHardware"], extra=["--project", "Denice.CrossPlatform.Tests"])

    def test_the_hardware_run_is_joined_with_its_retry_and_its_selection(self):
        code, stderr, document = self.run_hardware(self.lay_out_hardware_run())
        self.assertEqual(code, 0, stderr)
        self.assertEqual({test["method"]: (test["outcome"], test["monikers"], list(test["runs"])) for test in document["tests"]},
                         {self.ORB: ("passed-on-retry", ["orb-r7"], ["hardware"]), self.DEGRADED: ("passed", [], ["hardware"]),
                          self.RECORDING: ("not-run", [], ["hardware"])})
        self.assertEqual(by_run(document)[("Denice.CrossPlatform.Tests", self.ORB, "hardware")]["attempts"],
                         [{"attempt": 1, "outcome": "failed"}, {"attempt": 2, "outcome": "passed"}])

    def test_a_retry_report_naming_a_report_two_projects_hold_writes_nothing(self):
        catalog = self.lay_out_hardware_run()
        lay_out(self.root, {"TestResults/linux-x64/Denice.Tests/hardware.trx": MAC / "Denice.Tests.real-time.trx"})
        code, stderr, document = self.run_hardware(catalog)
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("a retry report names /home/runner/work/denice/denice/evidence/hardware.trx, and 2 of this target's "
                      "reports have its name, not one", stderr)


if __name__ == "__main__":
    unittest.main()
