#!/usr/bin/env python3
"""Tests for the retry reports a test project's proof carries (reruns.py) and their restore when the project is reused
(reuse.py), read by eng/test-results.py as CI runs it. The TRX reports and retry report are eng/test-results.py's own
fixtures (eng/fixtures/test-results), laid out by its fixture tests' helpers.
  1. Saving: a project's proof gets only its own failures from a test run's retry report, renumbered from 1 with each
     rerun's TRX; a project none of whose tests was rerun gets none, so its proof is as before.
  2. Reusing: the restored retry report sits beside this run's own, and eng/test-results.py reports the retried test
     passed-on-retry with the earlier run's origin; without it the same test reads as failed. A reused project whose
     proof has no retry report is restored as before."""
import contextlib
import importlib.util
import io
import json
import os
from pathlib import Path
import runpy
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(ROOT / ".github" / "actions" / "ci-proof-plan"))
import reruns
from proofs import Lookup

# eng/test-results.py's fixture tests: their fixtures, how they lay them out and how they run the script as CI does.
_spec = importlib.util.spec_from_file_location("test_results_fixtures", ROOT / "eng" / "test-test-results.py")
fixtures = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(fixtures)

RID = "win-arm64"
RESULTS = f"TestResults/{RID}"
SHA = "a" * 40
ORIGIN = {"run": 9, "attempt": 2, "sha": SHA}
RETRIED = "Denice.Tests.UpdateServiceTests.TheLoop_RejectsMissingArguments"
# Another project of the same test run, whose failure comes first in the retry report.
OTHER = "Denice.CrossPlatform.Tests"


def retry_report():
    """The win-arm64 fixture's retry report with a failure of another project before its Denice.Tests failure, so the
    Denice.Tests rerun is the second, as one test run over several projects numbers them."""
    report = json.loads((fixtures.WINDOWS / "win-arm64.json").read_text())
    other = json.loads(json.dumps(report["failures"][0]))
    other.update(test=f"{OTHER}.OrbCostTests.Measured", full_name=f"{OTHER}.OrbCostTests.Measured",
                 trx=f"TestResults\\{RID}\\{OTHER}\\{RID}.trx")
    report["failures"].insert(0, other)
    report["accepted"].insert(0, other["test"])
    return report


class TempDir(unittest.TestCase):
    def setUp(self):
        self.root = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.root)

    def ran_leg(self):
        """A leg where Denice.Tests' failure passed on retry, as the test run left it; the staged proof folder of
        Denice.Tests."""
        reports = self.root / "ran" / reruns.REPORTS
        fixtures.lay_out(self.root / "ran", {
            f"{reruns.REPORTS}/{RID}/1/{RID}.trx": fixtures.LINUX / "Denice.Analyzers.Tests.trx",
            f"{reruns.REPORTS}/{RID}/2/{RID}.trx": fixtures.WINDOWS / "rerun-1.trx",
        })
        (reports / f"{RID}.json").write_text(json.dumps(retry_report(), indent=2))
        return reports


class SaveTests(TempDir):
    """Case 1."""

    def test_the_proof_holds_the_projects_own_failures_renumbered_with_their_reruns_trx(self):
        reports = self.ran_leg()
        dest = self.root / "proof" / reruns.PROOF_FOLDER
        self.assertEqual(reruns.stage(RID, "Denice.Tests", dest, reports=reports), str(dest))
        saved = json.loads((dest / f"{RID}.json").read_text())
        self.assertEqual([failure["test"] for failure in saved["failures"]], [RETRIED])
        self.assertEqual(saved["accepted"], [RETRIED])
        self.assertEqual(sorted(str(path.relative_to(dest)) for path in dest.rglob("*") if path.is_file()),
                         [f"{RID}.json", f"{RID}/1/{RID}.trx"])
        self.assertEqual((dest / f"{RID}/1/{RID}.trx").read_bytes(), (fixtures.WINDOWS / "rerun-1.trx").read_bytes())

    def test_a_project_without_retries_saves_none(self):
        reports = self.ran_leg()
        dest = self.root / "proof" / reruns.PROOF_FOLDER
        self.assertEqual(reruns.stage(RID, "Denice.Engine.Tests", dest, reports=reports), "")
        self.assertFalse(dest.exists())
        # Another target's results are not this target's, whatever their project.
        self.assertEqual(reruns.stage("win-x64", "Denice.Tests", dest, reports=reports), "")


class ReuseTests(TempDir):
    """Case 2."""

    def setUp(self):
        super().setUp()
        # The proofs: Denice.Tests with its results and retry report, Denice.Engine.Tests with its results only.
        tests_proof, engine_proof = self.root / "proof-tests", self.root / "proof-engine"
        fixtures.lay_out(tests_proof, {f"files/{RID}.trx": fixtures.WINDOWS / "Denice.Tests.trx"})
        reruns.stage(RID, "Denice.Tests", tests_proof / reruns.PROOF_FOLDER, reports=self.ran_leg())
        fixtures.lay_out(engine_proof, {f"files/{RID}.trx": fixtures.LINUX / "Denice.Tests.trx"})
        hits = {"Denice.Tests": tests_proof, "Denice.Engine.Tests": engine_proof}
        # This leg: the analyzer tests and Denice.Core.Tests run here, and their test run writes its own retry report
        # with no failure.
        self.leg = self.root / "leg"
        projects = ("Denice.Analyzers.Tests", "Denice.Tests", "Denice.Engine.Tests", "Denice.Core.Tests")
        self.leg.mkdir()
        (self.leg / "Denice.slnx").write_text("<Solution>" + "".join(
            f'<Project Path="tests/{name}/{name}.csproj" />' for name in projects) + "</Solution>")
        (self.leg / "outputs.json").write_text(json.dumps({name: name for name in projects}))
        env = dict(UNIT="windows", JOB="windows", RID=RID, FILTER="", MATRIX="null", OUTPUTS=str(self.leg / "outputs.json"),
                   TEST_INPUTS=json.dumps({"support": "s", "definitions": {"windows": "d"}}), RUNNER_TEMP=str(self.root),
                   GITHUB_OUTPUT=str(self.root / "output"), GITHUB_STEP_SUMMARY=str(self.root / "summary"),
                   WORKFLOW=".github/workflows/ci.yml", GITHUB_WORKSPACE=str(ROOT), GITHUB_REPOSITORY="test/repo",
                   GITHUB_REPOSITORY_ID="1", GITHUB_RUN_ID="123")

        def found(uid, key, **options):
            project = uid.rsplit("/", 1)[1]
            if project not in hits:
                return None, "no proof"
            return {"run_id": "9", "attempt": "2", "sha": SHA, "result": "success", "outputs": {}, "artifacts": [],
                    "dir": str(hits[project])}, "matching passing proof"

        with patch.dict(os.environ, env), patch.object(Lookup, "find", side_effect=found), \
                contextlib.chdir(self.leg), contextlib.redirect_stdout(io.StringIO()):
            runpy.run_path(str(HERE / "reuse.py"))
        fixtures.lay_out(self.leg, {f"{RESULTS}/Denice.Analyzers.Tests/{RID}.trx": fixtures.LINUX / "Denice.Analyzers.Tests.trx"})
        self.own = {"label": RID, "exit_code": 0, "failures": [], "problems": [], "passed": True, "accepted": [],
                    "verdict": "The test run passed: nothing to rerun."}
        (self.leg / reruns.REPORTS / f"{RID}.json").write_text(json.dumps(self.own))
        self.output = dict(line.split("=", 1) for line in (self.root / "output").read_text().splitlines())

    def results(self, reports=reruns.REPORTS):
        code, stderr, document = fixtures.run(self.leg, RID, RESULTS, f"evidence/tests-{RID}.json", reruns=reports)
        self.assertEqual(code, 0, stderr)
        return {(test["project"], test["method"]): test for test in document["tests"]}

    def test_a_reused_project_keeps_its_passed_on_retry_and_the_earlier_runs_origin(self):
        restored = self.leg / reruns.REPORTS
        self.assertEqual(sorted(str(path.relative_to(restored)) for path in restored.rglob("*") if path.is_file()),
                         [f"reused.Denice.Tests.{RID}.json", f"reused.Denice.Tests.{RID}/1/{RID}.trx", f"{RID}.json"])
        self.assertEqual(json.loads((restored / f"{RID}.json").read_text()), self.own)
        test = self.results()[("Denice.Tests", RETRIED)]
        run = test["runs"][RID]
        self.assertEqual((test["outcome"], [attempt["outcome"] for attempt in run["attempts"]], run["origin"]),
                         ("passed-on-retry", ["failed", "passed"], ORIGIN))

    def test_without_the_restored_retry_report_the_same_test_reads_as_failed(self):
        (self.root / "none").mkdir()
        self.assertEqual(self.results(reports=self.root / "none")[("Denice.Tests", RETRIED)]["outcome"], "failed")

    def test_a_reused_project_without_retries_is_restored_as_before(self):
        engine = self.leg / RESULTS / "Denice.Engine.Tests"
        self.assertEqual(sorted(path.name for path in engine.iterdir()), ["origin.json", f"{RID}.trx"])
        self.assertEqual(json.loads((engine / "origin.json").read_text()), ORIGIN)
        self.assertEqual(list((self.leg / reruns.REPORTS).glob("reused.Denice.Engine.Tests*")), [])
        self.assertEqual(reruns.restore(self.root / "proof-engine", "Denice.Engine.Tests"), [])
        tests = self.results()
        self.assertEqual({(test["outcome"], json.dumps(run["origin"])) for (project, _), test in tests.items()
                          if project == "Denice.Engine.Tests" for run in test["runs"].values()}, {("passed", json.dumps(ORIGIN))})
        self.assertEqual({run["origin"] for (project, _), test in tests.items() if project == "Denice.Analyzers.Tests"
                          for run in test["runs"].values()}, {None})

    def test_the_save_action_gets_the_target_and_project_of_each_project_that_ran(self):
        self.assertEqual(json.loads(self.output["save"]), [{"unit": "windows/test/Denice.Core.Tests",
                                                            "files": f"{RESULTS}/Denice.Core.Tests", "rid": RID,
                                                            "project": "Denice.Core.Tests"}])


if __name__ == "__main__":
    unittest.main()
