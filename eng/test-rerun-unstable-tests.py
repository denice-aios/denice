#!/usr/bin/env python3
"""Fixture tests for eng/rerun-unstable-tests.py: which failures are rerun, and when the step passes. No dotnet runs: a
stand-in prints the test assembly's unstable-test listing, and a stand-in rerun writes the rerun's TRX report."""
import contextlib
import html
import importlib.util
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import textwrap
import unittest
from unittest.mock import patch

_spec = importlib.util.spec_from_file_location("rerun", Path(__file__).resolve().parent / "rerun-unstable-tests.py")
rerun = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rerun)

NS = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"
CLASS = "Denice.CrossPlatform.Tests.DesktopGpuTests"
SCREEN, CEF, ORB = CLASS + ".Screen", CLASS + ".CefImport", CLASS + ".Orb"
ABORT = "free(): invalid pointer"

# Prints the listing the test names in FAKE_LISTING, as `dotnet <assembly> unstable-tests` does.
FAKE_DOTNET = textwrap.dedent("""\
    import os, sys
    assert sys.argv[2:] == ["unstable-tests"], sys.argv
    sys.stdout.write(open(os.environ["FAKE_LISTING"]).read())
    sys.exit(int(os.environ.get("FAKE_LISTING_EXIT", "0")))
    """)

# The rerun: writes a TRX report with the test's outcome from FAKE_RERUNS ({test: outcome}) into the results folder.
FAKE_RERUN = textwrap.dedent("""\
    import json, os, sys
    from pathlib import Path
    import re
    # The filter's clauses, escapes undone: the full name, and a theory case's pieces, which name the case in FAKE_CASES.
    clauses = [re.sub(r"\\\\(.)", r"\\1", clause) for clause in re.split(r"(?<!\\\\)&", sys.argv[1])]
    test = clauses[0].removeprefix("FullyQualifiedName=")
    pieces = [clause.removeprefix("DisplayName~") for clause in clauses[1:]]
    if pieces:
        test = next(case for case in json.loads(os.environ["FAKE_RERUNS"]) if case.startswith(test + "(") and all(piece in case for piece in pieces))
    outcome = json.loads(os.environ["FAKE_RERUNS"]).get(test, "Failed")
    names = [test] + json.loads(os.environ.get("FAKE_EXTRA", "[]"))
    method = lambda name: name.split("(", 1)[0]
    if outcome == "Hang":
        import time; time.sleep(30)
    fixtures = os.environ.get("FAKE_FIXTURE_OUTPUT")
    if fixtures:
        Path(fixtures).mkdir(parents=True, exist_ok=True)
        (Path(fixtures) / "rerun.txt").write_text(test)
    if outcome != "None":
        units = "".join(f'<UnitTest id="{i}"><TestMethod className="{method(n).rsplit(".", 1)[0]}" name="{method(n).rsplit(".", 1)[1]}" codeBase="x" /></UnitTest>' for i, n in enumerate(names))
        import html
        results = "".join(f'<UnitTestResult testId="{i}" testName="{html.escape(n)}" outcome="{outcome}" />' for i, n in enumerate(names))
        Path(sys.argv[2], "rerun.trx").write_text(f'<TestRun xmlns="%s"><TestDefinitions>{units}</TestDefinitions><Results>{results}</Results></TestRun>')
    sys.exit(0 if outcome == "Passed" else 1)
    """) % NS


def trx(results, summary="Failed", counters="", errors=()):
    """A TRX report: results is [(test, outcome, message)] or [(test, outcome, message, log)], the failure's message and
    the test's other output; errors, the run's error messages."""
    rows = [result if len(result) == 4 else (*result, "") for result in results]
    units = "".join(f'<UnitTest id="u{i}"><TestMethod className="{name.split("(")[0].rsplit(".", 1)[0]}" name="{name.split("(")[0].rsplit(".", 1)[1]}" codeBase="{{assembly}}" /></UnitTest>'
                    for i, (name, _, _, _) in enumerate(rows))
    results = "".join(f'<UnitTestResult testId="u{i}" testName="{html.escape(name)}" outcome="{outcome}"><Output><StdOut>{html.escape(log)}</StdOut>'
                      f'<ErrorInfo><Message>{html.escape(message)}</Message></ErrorInfo></Output></UnitTestResult>'
                      for i, (name, outcome, message, log) in enumerate(rows))
    return (f'<TestRun xmlns="{NS}"><TestDefinitions>{units}</TestDefinitions><Results>{results}</Results>'
            f'<ResultSummary outcome="{summary}"><Counters {counters} /><RunInfos>'
            + "".join(f'<RunInfo outcome="Error"><Text>{html.escape(error)}</Text></RunInfo>' for error in errors)
            + '</RunInfos></ResultSummary></TestRun>')


class RerunTests(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(__import__("shutil").rmtree, self.root, True)
        self.results = self.root / "TestResults" / "linux-x64"
        self.assembly = self.root / "tests" / "Denice.CrossPlatform.Tests" / "bin" / "Denice.CrossPlatform.Tests.dll"
        self.assembly.parent.mkdir(parents=True)
        (self.assembly.parent.parent / "Denice.CrossPlatform.Tests.csproj").write_text("<Project />")
        (self.root / "dotnet.py").write_text(FAKE_DOTNET)
        (self.root / "rerun.py").write_text(FAKE_RERUN)
        dotnet = self.root / "dotnet"
        dotnet.write_text(f'#!/bin/sh\nexec "{sys.executable}" "{self.root / "dotnet.py"}" "$@"\n')
        dotnet.chmod(0o755)
        self.listing = self.root / "listing.txt"
        self.listing.write_text("")
        self.env = patch.dict(os.environ, {"FAKE_LISTING": str(self.listing), "FAKE_RERUNS": "{}", "GITHUB_STEP_SUMMARY": ""})
        self.env.start()
        self.addCleanup(self.env.stop)

    def flag(self, *causes):
        """Lists causes: (test, cause, signature)."""
        self.listing.write_text("".join(f"{test}\t{cause}\thttps://example.test/{cause}\t{signature}\n" for test, cause, signature in causes))

    def first_run(self, results, project="Denice.CrossPlatform.Tests", **options):
        folder = self.results / project
        folder.mkdir(parents=True, exist_ok=True)
        (folder / "run.trx").write_text(trx(results, **options).replace("{assembly}", str(self.assembly)))

    def run_step(self, exit_code=1, reruns=None, extra=None, more=(), command=("{filter}", "{results}")):
        os.environ["FAKE_RERUNS"] = json.dumps(reruns or {})
        os.environ["FAKE_EXTRA"] = json.dumps(extra or [])
        report = self.root / "evidence" / "unstable-reruns" / "linux.json"
        argv = ["--label", "linux", "--exit-code", str(exit_code), "--results", str(self.results), "--trx-name", "run.trx",
                "--report", str(report), "--dotnet", str(self.root / "dotnet"), *more, "--", sys.executable, str(self.root / "rerun.py"), *command]
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = rerun.main(argv)
        return code, json.loads(report.read_text()), out.getvalue()

    def test_a_run_that_passed_passes_without_reading_anything(self):
        code, report, _ = self.run_step(exit_code=0)
        self.assertEqual(code, 0)
        self.assertEqual(report["failures"], [])
        self.assertFalse((self.root / "evidence" / "unstable-reruns" / "linux").exists())

    def test_an_eligible_failure_whose_rerun_passes_passes_the_step_visibly(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", "child exited 134\n" + ABORT + " at 0x1"), (ORB, "Passed", "")])
        code, report, out = self.run_step(reruns={CEF: "Passed"})
        self.assertEqual(code, 0)
        [failure] = report["failures"]
        self.assertEqual((failure["cause"], failure["issue"]), ("cef#4384", "https://example.test/cef#4384"))
        self.assertEqual(failure["matched"]["signature"], ABORT + " at 0x1")
        self.assertEqual(failure["rerun"]["outcome"], "Passed")
        self.assertIn("FullyQualifiedName=" + CEF, failure["rerun"]["argv"])
        self.assertEqual(report["accepted"], [CEF])
        self.assertIn("::warning title=Unstable test passed its rerun::", out)
        self.assertIn("| " + CEF + " | cef#4384", out)

    def test_an_eligible_failure_whose_rerun_fails_fails_with_the_runs_exit_code(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)])
        code, report, out = self.run_step(exit_code=7, reruns={CEF: "Failed"})
        self.assertEqual(code, 7)
        self.assertEqual(report["failures"][0]["rerun"]["outcome"], "Failed")
        self.assertIn("::error title=Test run failed::", out)

    def test_a_signature_only_in_the_tests_other_output_is_not_its_failures(self):
        # A layout check that failed after a stalled jump: the stall is in the test's log, not in the failing check's message.
        self.flag((SCREEN, "#250", "Chromium's GPU process stalled"))
        self.first_run([(SCREEN, "Failed", "The display is Golden Right's, on the right: {\"display\":{\"x\":12}}",
                         "Column 1 jumped 364 px at 150 ms: Chromium's GPU process stalled 387 ms")])
        code, report, _ = self.run_step(reruns={SCREEN: "Passed"})
        self.assertEqual(code, 1)
        self.assertIn("matches none of its causes", report["failures"][0]["reason"])
        self.assertEqual(report["accepted"], [])

    def test_a_flagged_failure_without_its_signature_is_not_rerun(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", "Column 1 jumped from 766 to 402 in 2 frames between.")])
        code, report, _ = self.run_step(reruns={CEF: "Passed"})
        self.assertEqual(code, 1)
        self.assertNotIn("rerun", report["failures"][0])
        self.assertIn("matches none of its causes", report["failures"][0]["reason"])

    def test_a_failure_of_a_test_that_is_not_flagged_is_not_rerun(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(ORB, "Failed", ABORT)])
        code, report, _ = self.run_step(reruns={ORB: "Passed"})
        self.assertEqual(code, 1)
        self.assertEqual(report["failures"][0]["reason"], "the test is not flagged Unstable")

    def test_mixed_failures_rerun_nothing_and_fail(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT), (ORB, "Failed", "Expected 1, was 2")])
        code, report, _ = self.run_step(reruns={CEF: "Passed", ORB: "Passed"})
        self.assertEqual(code, 1)
        self.assertTrue(all("rerun" not in failure for failure in report["failures"]))
        self.assertIn("1 failure(s) not eligible", report["verdict"])

    def test_each_of_several_eligible_failures_is_rerun_alone(self):
        self.flag((CEF, "cef#4384", ABORT), (SCREEN, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT), (SCREEN, "Failed", ABORT)])
        code, report, _ = self.run_step(reruns={CEF: "Passed", SCREEN: "Passed"})
        self.assertEqual(code, 0)
        self.assertEqual([f["rerun"]["outcome"] for f in report["failures"]], ["Passed", "Passed"])
        code, report, _ = self.run_step(reruns={CEF: "Passed", SCREEN: "Failed"})
        self.assertEqual(code, 1)

    def test_two_causes_on_one_test_each_qualifies_its_own_failure(self):
        self.flag((SCREEN, "gpu-stall", "CrGpuMain stall"), (SCREEN, "host-hold", "host held the frames"))
        for output, cause in (("Column 1 jumped\nCrGpuMain stall 387 ms", "gpu-stall"), ("Column 1 jumped\nhost held the frames", "host-hold")):
            self.first_run([(SCREEN, "Failed", output)])
            code, report, _ = self.run_step(reruns={SCREEN: "Passed"})
            self.assertEqual(code, 0)
            self.assertEqual(report["failures"][0]["cause"], cause)

    def test_two_causes_on_one_test_neither_matching_is_not_rerun(self):
        self.flag((SCREEN, "gpu-stall", "CrGpuMain stall"), (SCREEN, "host-hold", "host held the frames"))
        self.first_run([(SCREEN, "Failed", "Column 1 jumped from 766 to 402 in 2 frames between.")])
        code, report, _ = self.run_step(reruns={SCREEN: "Passed"})
        self.assertEqual(code, 1)
        self.assertIn("gpu-stall; host-hold", report["failures"][0]["reason"])

    def test_two_causes_on_one_test_both_matching_name_the_first(self):
        self.flag((SCREEN, "gpu-stall", "CrGpuMain stall"), (SCREEN, "host-hold", "host held the frames"))
        self.first_run([(SCREEN, "Failed", "host held the frames\nCrGpuMain stall")])
        code, report, _ = self.run_step(reruns={SCREEN: "Passed"})
        self.assertEqual(code, 0)
        self.assertEqual(report["failures"][0]["cause"], "gpu-stall")
        self.assertEqual(len([f for f in report["failures"] if "rerun" in f]), 1)

    def test_one_case_of_a_theory_is_rerun_alone_by_its_display_name(self):
        theory = "Denice.CrossPlatform.Tests.DesktopExecutionTests.NativeDesktopCompletesWithRenderedContent"
        case = theory + '(scenario: "screen")'
        self.flag((theory, "#250", "Chromium's GPU process stalled"))
        self.first_run([(case, "Failed", "Column 1 jumped 364 px at 150 ms: Chromium's GPU process stalled 387 ms (CrGpuMain task alongside a Dawn worker task)"),
                        (theory + '(scenario: "desktop")', "Passed", "")])
        code, report, _ = self.run_step(reruns={case: "Passed"})
        self.assertEqual(code, 0)
        self.assertIn("FullyQualifiedName=" + theory + "&DisplayName~" + theory + "\\(scenario:&DisplayName~screen&DisplayName~\\)",
                      report["failures"][0]["rerun"]["argv"])
        self.assertIn("ran other tests too", self.run_step(reruns={case: "Passed"}, extra=[theory + '(scenario: "desktop")'])[1]["failures"][0]["rerun"]["detail"])
        self.first_run([(case, "Failed", "Column 1 jumped 364 px at 150 ms: our host sent no frame requests for 256 ms.")])
        self.assertEqual(self.run_step(reruns={case: "Passed"})[0], 1, "a bare column jump never qualifies")

    def test_a_failed_run_without_a_failed_test_fails(self):
        self.first_run([(ORB, "Passed", "")], summary="Completed")
        code, report, _ = self.run_step(exit_code=3)
        self.assertEqual(code, 3)
        self.assertIn("without a failed test", report["problems"][0])

    def test_a_run_that_went_wrong_beyond_its_failures_fails(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)], counters='aborted="1"')
        code, report, _ = self.run_step(reruns={CEF: "Passed"})
        self.assertEqual(code, 1)
        self.assertIn("aborted", report["problems"][0])
        self.first_run([(CEF, "Failed", ABORT)], summary="Aborted")
        self.assertEqual(self.run_step(reruns={CEF: "Passed"})[0], 1)

    def test_xunits_notice_of_a_failed_test_is_that_failure_and_any_other_error_is_a_problem(self):
        # VSTest records xUnit's "[FAIL]" line of each failed test among the run's errors (CI run 50397175767).
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)], errors=[f"[xUnit.net 00:01:36.93]     {CEF} [FAIL]"])
        self.assertEqual(self.run_step(reruns={CEF: "Passed"})[0], 0)
        self.first_run([(CEF, "Failed", ABORT)], errors=[f"[xUnit.net 00:01:36.93]     {ORB} [FAIL]"])
        self.assertEqual(self.run_step(reruns={CEF: "Passed"})[0], 1, "a notice of a test with no failed result is a problem")
        self.first_run([(CEF, "Failed", ABORT)], errors=["The active test run was aborted. Reason: Test host process crashed"])
        code, report, _ = self.run_step(reruns={CEF: "Passed"})
        self.assertEqual(code, 1)
        self.assertIn("Test host process crashed", report["problems"][0])

    def test_a_test_project_without_a_report_fails_the_run(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)])
        solution = self.root / "Denice.ci-tests.slnf"
        solution.write_text(json.dumps({"solution": {"projects": ["tests\\Denice.CrossPlatform.Tests\\Denice.CrossPlatform.Tests.csproj",
                                                                  "tests\\Denice.Tests\\Denice.Tests.csproj", "src\\Denice.Engine\\Denice.Engine.csproj"]}}))
        code, report, _ = self.run_step(reruns={CEF: "Passed"}, more=("--solution", str(solution)))
        self.assertEqual(code, 1)
        self.assertEqual(report["problems"], [f"Denice.Tests wrote no run.trx under {self.results}"])
        self.first_run([(ORB, "Passed", "")], project="Denice.Tests")
        self.assertEqual(self.run_step(reruns={CEF: "Passed"}, more=("--solution", str(solution)))[0], 0)

    def test_a_rerun_that_reports_no_result_or_other_tests_or_hangs_fails(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)])
        self.assertIn("no result for the test", self.run_step(reruns={CEF: "None"})[1]["failures"][0]["rerun"]["detail"])
        self.assertIn("ran other tests too", self.run_step(reruns={CEF: "Passed"}, extra=[ORB])[1]["failures"][0]["rerun"]["detail"])
        code, report, _ = self.run_step(reruns={CEF: "Hang"}, more=("--timeout", "1"))
        self.assertEqual((code, report["failures"][0]["rerun"]["outcome"]), (1, "TimedOut"))

    def test_an_invalid_listing_makes_the_failure_ineligible(self):
        self.listing.write_text(CEF + "\tcause only\n")
        self.first_run([(CEF, "Failed", ABORT)])
        code, report, _ = self.run_step(reruns={CEF: "Passed"})
        self.assertEqual(code, 1)
        self.assertIn("invalid line", report["failures"][0]["reason"])

    def test_the_project_placeholder_is_the_test_assemblys_project(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)])
        code, report, _ = self.run_step(reruns={CEF: "Passed"}, command=("{filter}", "{results}", "{project}"))
        self.assertEqual(code, 0)
        self.assertEqual(report["failures"][0]["rerun"]["argv"][-1], str(self.assembly.parent.parent / "Denice.CrossPlatform.Tests.csproj"))

    def test_each_rerun_starts_without_the_first_runs_fixture_output_which_is_restored(self):
        self.flag((CEF, "cef#4384", ABORT))
        self.first_run([(CEF, "Failed", ABORT)])
        fixtures = self.root / "hardware-fixture-output"
        fixtures.mkdir()
        (fixtures / "first.txt").write_text("first run")
        os.environ["FAKE_FIXTURE_OUTPUT"] = str(fixtures)
        self.addCleanup(os.environ.pop, "FAKE_FIXTURE_OUTPUT")
        code, _, _ = self.run_step(reruns={CEF: "Passed"}, more=("--fixture-output", str(fixtures)))
        self.assertEqual(code, 0)
        self.assertEqual(sorted(path.name for path in fixtures.iterdir()), ["first.txt"])
        self.assertEqual((self.root / "evidence/unstable-reruns/linux/1/fixture-output/rerun.txt").read_text(), CEF)

    def test_the_dotnet_test_mode_runs_the_tests_then_reruns_on_the_projects_own_options(self):
        # The launcher stands in for `eng/macos/run-unclamped.sh`: it runs `dotnet test ...` as the stand-in below.
        self.flag((CEF, "cef#4384", ABORT))
        first = trx([(CEF, "Failed", ABORT), (ORB, "Passed", "")]).replace("{assembly}", str(self.assembly))
        (self.root / "launcher.py").write_text(textwrap.dedent(f"""\
            import json, sys
            from pathlib import Path
            args = sys.argv[1:]
            assert args[:2] == ["dotnet", "test"], args
            log = Path({str(self.root / "calls.json")!r})
            log.write_text(json.dumps(json.loads(log.read_text()) + [args]) if log.exists() else json.dumps([args]))
            if args[2].endswith(".csproj"):
                results = args[args.index("--results-directory") + 1]
                test = args[args.index("--filter") + 1].removeprefix("FullyQualifiedName=")
                Path(results, "run.trx").write_text('<TestRun xmlns="{NS}"><TestDefinitions><UnitTest id="1"><TestMethod className="' + test.rsplit(".", 1)[0] + '" name="' + test.rsplit(".", 1)[1] + '" /></UnitTest></TestDefinitions><Results><UnitTestResult testId="1" testName="x" outcome="Passed" /></Results></TestRun>')
                sys.exit(0)
            folder = Path("TestResults/linux-x64/Denice.CrossPlatform.Tests")
            folder.mkdir(parents=True)
            (folder / "run.trx").write_text({first!r})
            sys.exit(1)
            """))
        (self.root / "Denice.slnx").write_text('<Solution><Folder Name="/src/"><Project Path="tests/Denice.CrossPlatform.Tests/Denice.CrossPlatform.Tests.csproj" />'
                                               '<Project Path="src/Denice.Engine/Denice.Engine.csproj" /></Folder></Solution>')
        os.environ["DENICE_COVERAGE_TARGET"] = "linux-x64"
        self.addCleanup(os.environ.pop, "DENICE_COVERAGE_TARGET")
        cwd = os.getcwd()
        os.chdir(self.root)
        self.addCleanup(os.chdir, cwd)
        listing = rerun.read_listing
        with patch.object(rerun, "read_listing", lambda dotnet, assembly: listing(str(self.root / "dotnet"), assembly)), \
                contextlib.redirect_stdout(io.StringIO()):
            code = rerun.main(["dotnet-test", "--label", "linux-x64", "--trx-name", "run.trx", "--", sys.executable, "launcher.py",
                               "dotnet", "test", "Denice.slnx", "-c", "Release", "-p:A=1", "--filter", "Category!=GpuHardware", "-l", "console"])
        self.assertEqual(code, 0)
        calls = json.loads((self.root / "calls.json").read_text())
        self.assertEqual(calls[0], ["dotnet", "test", "Denice.slnx", "-c", "Release", "-p:A=1", "--filter", "Category!=GpuHardware", "-l", "console",
                                    "--logger", "trx;LogFileName=run.trx"])
        project = str(self.assembly.parent.parent / "Denice.CrossPlatform.Tests.csproj")
        results = str((self.root / "evidence/unstable-reruns/linux-x64/1").resolve())
        self.assertEqual(calls[1], ["dotnet", "test", project, "-c", "Release", "-p:A=1", "-l", "console", "--no-build", "--filter",
                                    "FullyQualifiedName=" + CEF, "--results-directory", results, "--logger", "trx;LogFileName=run.trx"])
        report = json.loads((self.root / "evidence/unstable-reruns/linux-x64.json").read_text())
        self.assertEqual(report["failures"][0]["rerun"]["outcome"], "Passed")


if __name__ == "__main__":
    unittest.main()
