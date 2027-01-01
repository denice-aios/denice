#!/usr/bin/env python3
"""Fixture tests for eng/rust-test-results.py (rust-tests-<rid>.json). The fixtures (eng/fixtures/rust-test-results) are
in the shapes nextest 0.9.154 writes: each test list is the TestListSummary of `cargo nextest list --message-format
json` (nextest-runner/jsonschemas/test-list.json and the expected JSON in nextest-runner/src/list/test_list.rs at tag
cargo-nextest-0.9.154), and each JUnit report is laid out as nextest's own fixtures/fixture-project-junit.xml, with the
elements nextest-runner/src/reporter/aggregator/junit.rs writes. The test names are Denice's (one ignored test is
the fixture's own: no Rust test is marked #[ignore] today). Each test runs the script as eng/rust-checks.sh does.
  1. A macOS coverage pass: a passing, a failing and retried, a flaky, an errored and an ignored test and the custom
     harness's cases; the whole file equals eng/fixtures/rust-test-results/osx-arm64/expected.json, and no failure
     message, test output or path from the JUnit report is copied into it. One entry per test, its pass under it.
  2. The spec's example: 101 tests listed, 100 reported. The last one marked ignored is skipped; the last one expected to
     run is unavailable: the file is still written, with every other result, and the script fails.
  3. Retries and skips in each form nextest writes them: rerunFailure and rerunError, flakyFailure and flakyError, a
     flaky test the profile counts failed, a reported skip, a skip for another reason than ignored, and an ignored test
     the run was to run (--run-ignored) with no result.
  4. Windows ARM64: both passes, msvc and rust-lld, each from its own files, under one entry per test whose outcome is
     the worse of the two (a pass with no result makes it unavailable); either missing, or a pass another target runs,
     is an error. Every other target runs the one pass, coverage.
  5. An origin.json beside a pass's test list gives that pass's entries its origin.
  6. A missing or damaged test list or JUnit report, a list whose count disagrees with its tests, and a report that
     disagrees with its list: each is an error, and no file is written.
  7. Monikers: each test gets the monikers eng/rust-test-monikers.py's report names for it (eng/fixtures/rust-test-results/
     monikers.json, whose monikers are the fixture's own: no Rust test has a Checks line today); a test the report does
     not name keeps []; a malformed Checks line, or a module the report could not read, makes the monikers "unavailable"
     and fails the run with the file written; a missing or damaged report is an error, and no file is written."""
import copy
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import xml.etree.ElementTree as ElementTree

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "rust-test-results.py"
FIXTURES = HERE / "fixtures" / "rust-test-results"
MAC, WINDOWS = FIXTURES / "osx-arm64", FIXTURES / "win-arm64"
# The origin an artifact restored whole carries (ci-proof-restore), as the .NET fixtures have it.
ORIGIN_FILE = HERE / "fixtures" / "test-results" / "win-arm64" / "origin.json"
RESTORED_ORIGIN = {"run": 51094888603, "attempt": 2, "sha": "e7f7c0f0a1b2c3d4e5f60718293a4b5c6d7e8f90"}
RUN = {"GITHUB_RUN_ID": "51200000001", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_JOB": "rust-gate"}
MONIKERS = FIXTURES / "monikers.json"


def run(cwd, rid, output, passes, environ=None, monikers=MONIKERS):
    """Runs the script as eng/rust-checks.sh does; (exit code, stderr, the document it wrote or None)."""
    env = {key: value for key, value in os.environ.items() if not key.startswith("GITHUB_")}
    env.update(environ or {})
    command = [sys.executable, "-IB", str(SCRIPT), rid, str(output), "--monikers", str(monikers)]
    for name, listing, junit in passes:
        command += ["--pass", name, str(listing), str(junit)]
    process = subprocess.run(command, cwd=cwd, env=env, capture_output=True, text=True, check=False)
    path = Path(cwd) / output
    return process.returncode, process.stderr, json.loads(path.read_text()) if path.is_file() else None


def by_test(document):
    """Each pass's result of each test, with the test's monikers: {(binary, test name, pass): result}."""
    return {(test["project"], test["method"], name): dict(result, monikers=test["monikers"])
            for test in document["tests"] for name, result in test["runs"].items()}


def tries(*outcomes):
    return [{"attempt": number, "outcome": outcome} for number, outcome in enumerate(outcomes, start=1)]


def listing(binary_id, cases):
    """A test list of one suite, with the fixture's build metadata: {test name: (ignored, mismatch reason or None)}."""
    document = json.loads((MAC / "nextest-list.json").read_text())
    suite = copy.deepcopy(document["rust-suites"]["denice-core"])
    suite["binary-id"] = binary_id
    suite["testcases"] = {name: {"kind": "test", "ignored": ignored,
                                 "filter-match": {"status": "matches"} if reason is None
                                 else {"status": "mismatch", "reason": reason}}
                          for name, (ignored, reason) in cases.items()}
    document["rust-suites"] = {binary_id: suite}
    document["test-count"] = len(cases)
    return document


def junit(binary_id, cases):
    """A JUnit report of one suite, laid out as nextest writes it: {test name: [child elements' XML]}."""
    body = "".join(
        f'        <testcase name="{name}" classname="{binary_id}" timestamp="2026-12-24T18:02:11.390+00:00" '
        f'time="0.004">\n' + "".join(f"            {child}\n" for child in children) + "        </testcase>\n"
        for name, children in cases.items())
    return ('<?xml version="1.0" encoding="UTF-8"?>\n'
            f'<testsuites name="nextest-run" tests="{len(cases)}" failures="0" errors="0" '
            'uuid="8d1f0c52-6a3e-4b7d-9c21-3e5f7a9b1d24" timestamp="2026-12-24T18:02:11.204+00:00" time="1.000">\n'
            f'    <testsuite name="{binary_id}" tests="{len(cases)}" disabled="0" errors="0" failures="0">\n'
            f"{body}    </testsuite>\n</testsuites>\n")


class TempDir(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)

    def write_pass(self, name, list_document, junit_text, folder="evidence"):
        """Writes one pass's two files under folder; (name, list path, JUnit path)."""
        where = self.root / folder
        where.mkdir(parents=True, exist_ok=True)
        list_path, junit_path = where / f"{name}.nextest-list.json", where / f"{name}.junit.xml"
        list_path.write_text(json.dumps(list_document, separators=(",", ":")) + "\n")
        junit_path.write_text(junit_text)
        return name, list_path, junit_path


class MacPassTests(TempDir):
    """Case 1."""

    def setUp(self):
        super().setUp()
        self.code, self.stderr, self.document = run(
            self.root, "osx-arm64", "evidence/rust-tests-osx-arm64.json",
            [("coverage", MAC / "nextest-list.json", MAC / "junit.xml")], RUN)
        self.assertEqual(self.code, 0, self.stderr)
        self.tests = by_test(self.document)

    def test_the_file_is_the_expected_one(self):
        self.assertEqual(self.document, json.loads((MAC / "expected.json").read_text()))

    def test_each_outcome(self):
        outcome = {method: test["outcome"] for (_, method, _), test in self.tests.items()}
        self.assertEqual(outcome["platform::tests::this_platform_is_one_of_the_six_released"], "passed")
        self.assertEqual(outcome["platform::tests::entry_name_matches_the_release_naming_convention"], "failed")
        self.assertEqual(outcome["version::tests::higher_height_wins"], "passed-on-retry")
        self.assertEqual(outcome["hosting::tests::missing_runtime_is_reported_before_loading_anything"], "failed")
        self.assertEqual(outcome["layout::tests::a_full_install_survives_a_power_cut"], "skipped")
        self.assertEqual(outcome["runs the highest version with the arguments and returns its code"], "passed")

    def test_retries_keep_every_attempt(self):
        core = lambda method: self.tests[("denice-core", method, "coverage")]
        self.assertEqual(core("platform::tests::entry_name_matches_the_release_naming_convention")["attempts"],
                         tries("failed", "failed", "failed"))
        self.assertEqual(core("version::tests::higher_height_wins")["attempts"], tries("failed", "passed"))
        self.assertEqual(core("version::tests::release_outranks_its_own_pre_release")["attempts"], tries("passed"))

    def test_an_ignored_test_is_skipped_with_its_reason_and_no_attempt(self):
        ignored = self.tests[("denice-core", "layout::tests::a_full_install_survives_a_power_cut", "coverage")]
        self.assertEqual((ignored["outcome"], ignored["skip-reason"], ignored["attempts"]), ("skipped", "ignored", []))
        self.assertTrue(all(test["skip-reason"] is None for test in self.tests.values() if test["outcome"] != "skipped"))

    def test_project_is_the_test_binary(self):
        self.assertEqual({project for project, _, _ in self.tests},
                         {"denice-core", "denice-entry::bin/denice-entry", "denice-loader::loader_rules",
                          "denice-loader::real_processes"})

    def test_no_runner_output_or_message_is_written(self):
        text = (self.root / "evidence/rust-tests-osx-arm64.json").read_text()
        for leaked in ("panicked", "assertion", "denice-v0.1.100", "platform_tests.rs", "running 1 test", "filtered out",
                       "leaked handles", "not captured", "exit code 101", "/Users/runner", "llvm-cov-target",
                       "path+file", "2026-12-24T18"):
            self.assertNotIn(leaked, text)
        self.assertTrue(all(test["cases"] == [] and test["origin"] is None for test in self.tests.values()))

    def test_one_entry_per_test_with_its_pass_under_it(self):
        self.assertEqual(len({(test["project"], test["method"]) for test in self.document["tests"]}), len(self.document["tests"]))
        self.assertTrue(all(list(test["runs"]) == ["coverage"] and test["outcome"] == test["runs"]["coverage"]["outcome"]
                            for test in self.document["tests"]))


class SpecExampleTests(TempDir):
    """Case 2: 101 listed, 100 reported."""

    NAMES = [f"version::tests::case_{number:03}" for number in range(1, 102)]

    def example(self, last):
        cases = {name: (False, None) for name in self.NAMES[:100]}
        cases[self.NAMES[100]] = last
        report = junit("denice-core", {name: [] for name in self.NAMES[:100]})
        test_pass = self.write_pass("coverage", listing("denice-core", cases), report)
        return run(self.root, "linux-x64", "evidence/rust-tests-linux-x64.json", [test_pass])

    def test_the_last_test_marked_ignored_is_skipped(self):
        code, stderr, document = self.example((True, "ignored"))
        self.assertEqual(code, 0, stderr)
        outcomes = [test["outcome"] for test in document["tests"]]
        self.assertEqual((len(outcomes), outcomes.count("passed"), outcomes[-1]), (101, 100, "skipped"))
        self.assertEqual(document["tests"][-1]["runs"]["coverage"]["skip-reason"], "ignored")

    def test_the_last_test_expected_to_run_is_unavailable(self):
        code, stderr, document = self.example((False, None))
        self.assertEqual(code, 1, stderr)
        self.assertIn("::error::rust-test-results linux-x64: 1 listed tests that the run was to run have no result", stderr)
        self.assertIn("'version::tests::case_101'", stderr)
        outcomes = [test["outcome"] for test in document["tests"]]
        self.assertEqual((len(outcomes), outcomes.count("passed"), outcomes[-1]), (101, 100, "unavailable"))
        self.assertEqual(document["tests"][-1]["runs"]["coverage"]["attempts"], [])
        self.assertIsNone(document["tests"][-1]["runs"]["coverage"]["skip-reason"])


class RetryAndSkipTests(TempDir):
    """Case 3."""

    def outcomes(self, cases, report):
        test_pass = self.write_pass("coverage", listing("denice-core", cases), junit("denice-core", report))
        code, stderr, document = run(self.root, "osx-x64", "evidence/rust-tests-osx-x64.json", [test_pass])
        return code, stderr, {method: (test["outcome"], test["attempts"], test["skip-reason"])
                              for (_, method, _), test in by_test(document).items()} if document else None

    def test_each_retry_form(self):
        fail = '<failure type="test failure with exit code 101">boom</failure>'
        rerun = '<rerunFailure timestamp="2026-12-24T18:02:11.402+00:00" time="0.004" type="test failure">boom</rerunFailure>'
        rerun_error = '<rerunError timestamp="2026-12-24T18:02:11.402+00:00" time="0.004" type="test timeout"/>'
        flaky = '<flakyFailure timestamp="2026-12-24T18:02:11.392+00:00" time="0.004" type="test failure">boom</flakyFailure>'
        flaky_error = '<flakyError timestamp="2026-12-24T18:02:11.392+00:00" time="0.004" type="execution failure"/>'
        report = {
            "a_reran_failure": [fail, rerun, rerun_error],
            "b_error": ['<error type="execution failure" message="error spawning test process"/>'],
            "c_flaky": [flaky, flaky_error],
            "d_flaky_counted_failed": ['<failure type="flaky failure" message="test passed on attempt 3/3 but is '
                                       'configured to fail when flaky"/>', flaky, flaky],
            "e_reported_skip": ['<skipped message="Skipped: test ignored"/>'],
        }
        cases = {name: (False, None) for name in report}
        cases["e_reported_skip"] = (True, "ignored")
        cases["f_default_filter"] = (False, "default-filter")
        code, stderr, outcomes = self.outcomes(cases, report)
        self.assertEqual(code, 0, stderr)
        self.assertEqual(outcomes, {
            "a_reran_failure": ("failed", tries("failed", "failed", "failed"), None),
            "b_error": ("failed", tries("failed"), None),
            "c_flaky": ("passed-on-retry", tries("failed", "failed", "passed"), None),
            "d_flaky_counted_failed": ("failed", tries("failed", "failed", "passed"), None),
            "e_reported_skip": ("skipped", tries("skipped"), "ignored"),
            "f_default_filter": ("skipped", [], "default-filter"),
        })

    def test_an_ignored_test_the_run_was_to_run_is_unavailable(self):
        # Under --run-ignored the list marks the test ignored but matched: it was to run, so no result is no verdict.
        code, stderr, outcomes = self.outcomes({"a_passes": (False, None), "b_ignored_but_run": (True, None)},
                                               {"a_passes": []})
        self.assertEqual(code, 1, stderr)
        self.assertEqual(outcomes["b_ignored_but_run"], ("unavailable", [], None))
        self.assertEqual(outcomes["a_passes"], ("passed", tries("passed"), None))


class WindowsArm64Tests(TempDir):
    """Case 4."""

    MSVC = ("msvc", WINDOWS / "msvc.nextest-list.json", WINDOWS / "msvc.junit.xml")
    LLD = ("rust-lld", WINDOWS / "rust-lld.nextest-list.json", WINDOWS / "rust-lld.junit.xml")

    def test_both_passes_are_recorded(self):
        code, stderr, document = run(self.root, "win-arm64", "rust-tests-win-arm64.json", [self.LLD, self.MSVC], RUN)
        self.assertEqual(code, 0, stderr)
        # One entry per test, both passes under it, and the worst of them as its outcome.
        self.assertEqual([(test["method"], {name: run["outcome"] for name, run in test["runs"].items()}, test["outcome"])
                          for test in document["tests"]], [
            ("platform::tests::this_platform_is_one_of_the_six_released", {"msvc": "passed", "rust-lld": "failed"}, "failed"),
            ("version::tests::higher_height_wins", {"msvc": "passed", "rust-lld": "passed"}, "passed"),
            ("runs the highest version with the arguments and returns its code", {"msvc": "passed", "rust-lld": "passed"},
             "passed"),
        ])
        self.assertEqual(document["target"], "win-arm64")
        self.assertNotIn("wrong target", json.dumps(document))

    def test_a_pass_with_no_result_makes_the_test_unavailable_over_its_other_pass(self):
        name = "version::tests::higher_height_wins"
        passes = [self.write_pass(pass_name, listing("denice-core", {name: (False, None)}), junit("denice-core", report))
                  for pass_name, report in (("msvc", {name: []}), ("rust-lld", {}))]
        code, stderr, document = run(self.root, "win-arm64", "rust-tests-win-arm64.json", passes)
        self.assertEqual(code, 1, stderr)
        self.assertIn(f"denice-core '{name}' (rust-lld)", stderr)
        test = document["tests"][0]
        self.assertEqual(({pass_name: run["outcome"] for pass_name, run in test["runs"].items()}, test["outcome"]),
                         ({"msvc": "passed", "rust-lld": "unavailable"}, "unavailable"))

    def refused(self, rid, passes, says):
        code, stderr, document = run(self.root, rid, "rust-tests.json", passes)
        self.assertEqual(code, 1, stderr)
        self.assertIn(f"::error::rust-test-results {rid}: ", stderr)
        self.assertIn(says, stderr)
        self.assertIsNone(document)

    def test_either_pass_missing_is_an_error(self):
        self.refused("win-arm64", [self.MSVC], "win-arm64 runs the passes msvc, rust-lld; given msvc")
        self.refused("win-arm64", [self.LLD], "win-arm64 runs the passes msvc, rust-lld; given rust-lld")
        self.refused("win-arm64", [], "given none")

    def test_another_targets_pass_is_an_error(self):
        self.refused("win-arm64", [self.MSVC, ("coverage",) + self.LLD[1:]], "runs the passes msvc, rust-lld")
        self.refused("win-x64", [self.MSVC, self.LLD], "win-x64 runs the passes coverage; given msvc, rust-lld")
        self.refused("linux-arm64", [("coverage",) + self.LLD[1:], ("coverage",) + self.LLD[1:]], "given coverage, coverage")


class OriginTests(TempDir):
    """Case 5."""

    def test_an_origin_beside_the_test_list_is_carried(self):
        restored = self.root / "evidence-rust-osx-arm64"
        restored.mkdir()
        for name in ("nextest-list.json", "junit.xml"):
            shutil.copyfile(MAC / name, restored / name)
        shutil.copyfile(ORIGIN_FILE, restored / "origin.json")
        code, stderr, document = run(self.root, "osx-arm64", "rust-tests-osx-arm64.json",
                                     [("coverage", restored / "nextest-list.json", restored / "junit.xml")])
        self.assertEqual(code, 0, stderr)
        self.assertEqual({json.dumps(test["origin"]) for test in by_test(document).values()}, {json.dumps(RESTORED_ORIGIN)})


class RefusalTests(TempDir):
    """Case 6: an error, and no file."""

    def setUp(self):
        super().setUp()
        self.list_document = json.loads((MAC / "nextest-list.json").read_text())
        self.junit_text = (MAC / "junit.xml").read_text()

    def refused(self, says):
        test_pass = self.write_pass("coverage", self.list_document, self.junit_text)
        code, stderr, document = run(self.root, "osx-arm64", "evidence/rust-tests-osx-arm64.json", [test_pass])
        self.assertEqual(code, 1, stderr)
        self.assertIn("::error::rust-test-results osx-arm64: ", stderr)
        self.assertIn(says, stderr)
        self.assertIsNone(document)

    def test_a_missing_test_list_is_an_error(self):
        code, stderr, document = run(self.root, "osx-arm64", "out.json",
                                     [("coverage", self.root / "missing.json", MAC / "junit.xml")])
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("cannot be read as a nextest test list", stderr)

    def test_a_missing_junit_report_is_an_error(self):
        code, stderr, document = run(self.root, "osx-arm64", "out.json",
                                     [("coverage", MAC / "nextest-list.json", self.root / "missing.xml")])
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("cannot be read as a JUnit report", stderr)

    def test_a_damaged_test_list_is_an_error(self):
        test_pass = self.write_pass("coverage", self.list_document, self.junit_text)
        test_pass[1].write_text(test_pass[1].read_text()[:900])
        code, stderr, document = run(self.root, "osx-arm64", "out.json", [test_pass])
        self.assertEqual((code, document), (1, None), stderr)
        self.assertIn("cannot be read as a nextest test list", stderr)

    def test_a_test_list_without_its_fields_is_an_error(self):
        del self.list_document["rust-suites"]["denice-core"]["testcases"]["version::tests::higher_height_wins"]["filter-match"]
        self.refused("cannot be read as a nextest test list")

    def test_a_count_that_disagrees_with_the_tests_is_an_error(self):
        self.list_document["test-count"] = 11
        self.refused("says it lists 11 tests but names 10")

    def test_a_list_of_no_test_is_an_error(self):
        self.list_document["rust-suites"] = {}
        self.list_document["test-count"] = 0
        self.refused("lists no test, so there is no verdict")

    def test_a_suite_under_another_binary_id_is_an_error(self):
        self.list_document["rust-suites"]["denice-core"]["binary-id"] = "denice-core::bin/other"
        self.refused("the suite 'denice-core' is not one nextest lists")

    def test_a_damaged_junit_report_is_an_error(self):
        self.junit_text = self.junit_text[:1500]
        self.refused("cannot be read as a JUnit report")

    def test_a_report_that_is_not_nextests_is_an_error(self):
        self.junit_text = '<?xml version="1.0"?>\n<TestRun/>\n'
        self.refused("is not a nextest JUnit report: its root element is TestRun")

    def test_a_result_the_list_does_not_have_is_an_error(self):
        self.junit_text = self.junit_text.replace('name="version::tests::higher_height_wins"',
                                                  'name="version::tests::renamed_since_the_list"')
        self.refused("has a result for denice-core 'version::tests::renamed_since_the_list', which")

    def test_a_run_of_a_test_the_list_skips_is_an_error(self):
        case = self.list_document["rust-suites"]["denice-core"]["testcases"]["version::tests::higher_height_wins"]
        case["filter-match"] = {"status": "mismatch", "reason": "ignored"}
        self.refused("says denice-core 'version::tests::higher_height_wins' was passed-on-retry, but")

    def test_a_skip_of_a_test_the_list_runs_is_an_error(self):
        self.junit_text = self.junit_text.replace(
            '<testcase name="hosting::tests::nul_in_an_argument_is_refused" classname="denice-entry::bin/denice-entry" '
            'timestamp="2026-12-24T18:02:12.015+00:00" time="0.006">',
            '<testcase name="hosting::tests::nul_in_an_argument_is_refused" classname="denice-entry::bin/denice-entry" '
            'timestamp="2026-12-24T18:02:12.015+00:00" time="0.006"><skipped message="Skipped: test ignored"/>')
        self.refused("was skipped, but")

    def test_two_results_for_one_test_is_an_error(self):
        root = ElementTree.fromstring(self.junit_text.split("\n", 1)[1])
        suite = root.find("testsuite[@name='denice-loader::loader_rules']")
        suite.append(copy.deepcopy(suite.find("testcase")))
        self.junit_text = ElementTree.tostring(root, encoding="unicode")
        self.refused("'starts_the_highest_known_version_and_returns_its_exit_code' has two results")

    def test_an_element_nextest_does_not_write_is_an_error(self):
        self.junit_text = self.junit_text.replace('<error type="test passed but leaked handles"/>',
                                                  '<error type="test passed but leaked handles"/><inconclusive/>')
        self.refused("which nextest does not write for a test")

    def test_a_result_under_another_binarys_classname_is_an_error(self):
        self.junit_text = self.junit_text.replace('classname="denice-loader::loader_rules"', 'classname="denice-core"')
        self.refused("another binary's classname")


class MonikerTests(TempDir):
    """Case 7."""

    def mac(self, report):
        path = self.root / "monikers.json"
        path.write_text(json.dumps(report))
        return run(self.root, "osx-arm64", "evidence/rust-tests-osx-arm64.json",
                   [("coverage", MAC / "nextest-list.json", MAC / "junit.xml")], RUN, monikers=path)

    def report(self):
        return json.loads(MONIKERS.read_text())

    def test_each_test_gets_the_monikers_its_checks_lines_name(self):
        code, stderr, document = run(self.root, "osx-arm64", "evidence/rust-tests-osx-arm64.json",
                                     [("coverage", MAC / "nextest-list.json", MAC / "junit.xml")], RUN)
        self.assertEqual(code, 0, stderr)
        tests = by_test(document)
        self.assertEqual(tests[("denice-entry::bin/denice-entry", "hosting::tests::nul_in_an_argument_is_refused",
                                "coverage")]["monikers"], ["hosting-r1", "hosting-r2"])
        self.assertEqual(tests[("denice-core", "version::tests::higher_height_wins", "coverage")]["monikers"], [])
        harness = [test for (project, _, _), test in tests.items() if project == "denice-loader::real_processes"]
        self.assertEqual([test["monikers"] for test in harness], [[], []], "a binary the report does not name keeps []")

    def test_both_windows_arm64_passes_carry_the_monikers(self):
        lld = ("rust-lld", WINDOWS / "rust-lld.nextest-list.json", WINDOWS / "rust-lld.junit.xml")
        msvc = ("msvc", WINDOWS / "msvc.nextest-list.json", WINDOWS / "msvc.junit.xml")
        code, stderr, document = run(self.root, "win-arm64", "rust-tests-win-arm64.json", [lld, msvc], RUN)
        self.assertEqual(code, 0, stderr)
        tests = by_test(document)
        for name in ("msvc", "rust-lld"):
            self.assertEqual(tests[("denice-core", "platform::tests::this_platform_is_one_of_the_six_released", name)]
                             ["monikers"], ["platforms-r2"])

    def test_a_malformed_checks_line_makes_that_tests_monikers_unavailable(self):
        report = self.report()
        report["tests"]["denice-core"]["version::tests::higher_height_wins"] = ["version-r1"]
        report["malformed"] = [{"binary": "denice-core", "file": "rust/crates/denice-core/src/version_tests.rs", "line": 12,
                                "test": "version::tests::higher_height_wins", "text": "Version_R2"}]
        code, stderr, document = self.mac(report)
        self.assertEqual(code, 1, "the file is written and the run fails")
        tests = by_test(document)
        self.assertEqual(tests[("denice-core", "version::tests::higher_height_wins", "coverage")]["monikers"], "unavailable",
                         "never its valid monikers alone: the malformed one is not dropped")
        self.assertEqual(tests[("denice-entry::bin/denice-entry", "hosting::tests::nul_in_an_argument_is_refused",
                                "coverage")]["monikers"], ["hosting-r1", "hosting-r2"])
        self.assertIn("the monikers of 1 tests are unavailable", stderr)
        self.assertIn("denice-core 'version::tests::higher_height_wins'", stderr)

    def test_a_module_the_report_could_not_read_makes_every_unnamed_test_unavailable(self):
        report = self.report()
        report["problems"] = ["rust/crates/denice-loader/src/lib.rs: the module launcher is in none of ..."]
        code, stderr, document = self.mac(report)
        self.assertEqual(code, 1, stderr)
        tests = by_test(document)
        self.assertEqual({test["monikers"] for (project, _, _), test in tests.items()
                          if project == "denice-loader::real_processes"}, {"unavailable"})
        self.assertEqual(tests[("denice-core", "platform::tests::this_platform_is_one_of_the_six_released", "coverage")]
                         ["monikers"], ["platforms-r2"])

    def test_a_missing_or_damaged_report_is_an_error(self):
        for name, text in (("missing", None), ("damaged", "{"), ("another schema", json.dumps({"schema": 2})),
                           ("no tests", json.dumps({"schema": 1, "malformed": [], "problems": []}))):
            with self.subTest(name):
                path = self.root / f"{name}.json"
                if text is not None:
                    path.write_text(text)
                code, stderr, document = run(self.root, "osx-arm64", f"{name}-out.json",
                                             [("coverage", MAC / "nextest-list.json", MAC / "junit.xml")], RUN,
                                             monikers=path)
                self.assertEqual((code, document), (1, None), stderr)
                self.assertIn("rust-test-monikers.py's report", stderr) if name != "another schema" else \
                    self.assertIn("not the monikers report's schema 1", stderr)


if __name__ == "__main__":
    unittest.main()
