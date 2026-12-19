"""Fixture tests for CI planning and launchers. No GitHub writes or product commands."""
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
import zipfile
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import edit_gate  # noqa: E402
import outcome  # noqa: E402
import plan  # noqa: E402
from probe import (CATALOG, RequestError, SYSTEM_NAMES, SYSTEMS, checked_filter, read_ci_line,  # noqa: E402
                   read_request, resolve, system_units)
from proofs import Lookup, load_yaml  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA = "a" * 40
KEY = "b" * 64
ARCHITECTURE = ".github/ci-probe-fixtures/architecture.yaml"
VERSION = ".github/ci-probe-fixtures/build-version.yaml"
MAC = "osx-arm64"


class FixtureSource:
    commit = SHA

    def file(self, name):
        if name == "diagnostics/this-build":
            return "1", "show-os-and-chip.yaml\n"
        if name.startswith("../") or not (ROOT / name).is_file():
            raise RequestError(f"{name} is not in the fixture source")
        path = ROOT / name
        return str(path.stat().st_size), path.read_text(encoding="utf-8")


class Requests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.catalog = load_yaml(ROOT / CATALOG)

    def read(self, body):
        return read_request("version: 1\nsource: {ref: HEAD}\n" + body)

    def resolve(self, body):
        return resolve(self.read(body), self.catalog, FixtureSource())

    def test_duplicate_unknown_alias_multiple_documents_and_type(self):
        for body in (
            "run-type: pr\nrun-type: main", "run-type: pr\ntarget: all",
            "run-type: &stage pr\nresults: *stage", "run-type: !stage pr", "run-type: pr\n---\nrun-type: main",
            "run-type: pr\n<<: {systems: default}", "run-type: pr\nresults: {wait: 'false'}",
            "run-type: pr\nsystems: []", "run-type: pr\nsystems: none", "run-type: pr\ndiagnostics: {scripts: []}",
            "run-type: selected\njobs: {overrides: {requirements: {selection: include}}}",
        ):
            with self.subTest(body=body), self.assertRaises(RequestError):
                self.resolve(body)

    def test_stage_graphics_defaults(self):
        for stage, expected in (
            ("pr", {"gpu-linux"}), ("fast", {"gpu-linux", "gpu-windows"}), ("dev", {"gpu-linux", "gpu-windows"}),
            ("main", {"gpu-linux", "gpu-windows"}), ("all", {"gpu-linux", "gpu-windows"}),
        ):
            with self.subTest(stage=stage):
                result = self.resolve(f"run-type: {stage}\ndiagnostics: none")
                units = {unit["id"] for unit in result["units"]}
                self.assertEqual(expected, units & {"gpu-linux", "gpu-windows"})
                self.assertEqual(set(SYSTEMS), {rid for unit in result["units"] if unit["kind"] == "build"
                                                for rid in unit["scope"]["rids"]})
                self.assertFalse(units & {"gate", "release", "release-proof-macos"})

    def test_required_builds_and_tests_off_graphics_recording(self):
        result = self.resolve("run-type: selected\nsystems: [gpu-linux, gpu-windows, osx-arm64]\n"
                              "tests: none\ndiagnostics: {scripts: [diagnostics/show-os-and-chip.yaml, "
                              ".github/ci-probe-fixtures/show-os.yaml]}")
        selected = {unit["id"]: unit for unit in result["units"]}
        self.assertEqual(set(selected), {
            "linux-media/linux-x64", "build/linux", "build/windows", "build/macos/osx-arm64",
            "diagnostics/gpu-linux", "diagnostics/gpu-windows", "diagnostics/macos/osx-arm64",
        })
        self.assertEqual(selected["build/linux"]["scope"]["rids"], ["linux-x64"])
        self.assertEqual(selected["build/windows"]["scope"]["rids"], ["win-x64"])
        self.assertEqual(len(selected["diagnostics/gpu-windows"]["scope"]["scripts"]), 2)
        self.assertFalse(result["version_tests"])

    def test_tests_off_keeps_each_graphics_machine_and_its_default_recording(self):
        # Diagnostics is its own setting: no tests must not drop a GPU machine's recording.
        for mode in ("selected", "pr"):
            for gpu in ("gpu-linux", "gpu-windows"):
                with self.subTest(mode=mode, gpu=gpu):
                    result = self.resolve(f"run-type: {mode}\nsystems: [{gpu}]\ntests: none")
                    units = {unit["id"]: unit for unit in result["units"]}
                    self.assertIn(gpu, result["systems"])
                    self.assertEqual(units[f"diagnostics/{gpu}"]["job"], gpu)
                    self.assertEqual(set(units[f"diagnostics/{gpu}"]["scope"]["scripts"]),
                                     {"diagnostics/show-os-and-chip.yaml"})
                    self.assertNotIn(gpu, units)
                    self.assertEqual(result["omitted"].get(f"tests/{gpu}"), "tests: none")
                    self.assertNotIn(gpu, result["omitted"])
        with self.assertRaisesRegex(RequestError, "hardware tests or a diagnostics recording"):
            self.resolve("run-type: selected\nsystems: [gpu-linux]\ntests: none\ndiagnostics: none")

    def test_filter_scope_and_independent_policy(self):
        result = self.resolve("run-type: pr\nsystems: [osx-arm64, linux-x64]\ndiagnostics: none\n"
                              f"tests: {{filters: [{ARCHITECTURE}, {VERSION}]}}\n"
                              "jobs: {execution: reuse, overrides: {tests: {execution: fresh}, "
                              "target-tests: {execution: reuse}, rust-gate: {selection: exclude}}}")
        units = {unit["id"]: unit for unit in result["units"]}
        self.assertEqual(units["build/macos/osx-arm64"]["execution"], "reuse")
        self.assertEqual(units["tests/macos/osx-arm64"]["execution"], "fresh")
        self.assertEqual(units["target-tests/linux-x64"]["execution"], "reuse")
        self.assertFalse(any(unit.startswith(("rust-gate", "coverage/")) for unit in units))
        self.assertIn("(Category!=GpuHardware&Category!=Proof)&(", units["target-tests/linux-x64"]["scope"]["filter"])
        self.assertEqual(set(units["target-tests/linux-x64"]["scope"]["filter_files"]), {ARCHITECTURE, VERSION})

    def test_unassigned_pr_number_uses_the_existing_pr_version_format(self):
        for mode in ("pr", "selected"):
            result = self.resolve(f"run-type: {mode}\nsystems: [{MAC}]\n"
                                  "jobs: {overrides: {requirements: {selection: include}}}")
            self.assertRegex(result["channel"], r"^pr-[0-9]+$")

    def test_conflicts_fail(self):
        for body in (
            "tests: none\njobs: {overrides: {rust-gate: {selection: include}}}",
            "diagnostics: none\njobs: {overrides: {diagnostics: {selection: include}}}",
            "jobs: {overrides: {build: {selection: exclude}}}", "tests: {filters: ['../missing.yaml']}",
            f"tests: {{filters: [{ARCHITECTURE}]}}\njobs: {{overrides: {{coverage: {{selection: include}}}}}}",
            "jobs: {overrides: {target-tests: {selection: include}}}",
        ):
            with self.subTest(body=body), self.assertRaises(RequestError):
                self.resolve(f"run-type: pr\nsystems: [{MAC}]\n" + body)
        for value in ("A~", "(A=B", "A && B", "A~  "):
            with self.subTest(value=value), self.assertRaises(RequestError):
                checked_filter(value, "filters")


class Planning(unittest.TestCase):
    selected = {"id": "requirements", "ci_unit": "requirements", "kind": "requirements",
                "job": "requirements", "artifacts": ["report"], "selection": "explicit",
                "scope": {}}

    @contextlib.contextmanager
    def planning(self, directory):
        env = dict(EVENT="workflow_dispatch", GITHUB_REPOSITORY="test/repo", GITHUB_REPOSITORY_ID="1",
                   GITHUB_RUN_ID="123", GITHUB_WORKFLOW_SHA=SHA, GITHUB_SHA=SHA, PROBE_VERSION="0.1.1+abc",
                   GITHUB_REF="refs/heads/probe/foo", BASE_REF="", MERGE_GROUP_BASE="", WORKFLOW=".github/workflows/ci.yml",
                   RUNNER_TEMP=directory, GITHUB_OUTPUT=f"{directory}/output", GITHUB_STEP_SUMMARY=f"{directory}/summary")
        with patch.dict(os.environ, env, clear=False), patch.object(plan, "tree_hash", return_value="tree"), \
                patch.object(plan, "Definitions") as definition, patch.object(plan.Lookup, "find") as find, \
                contextlib.redirect_stdout(io.StringIO()):
            definition.return_value.return_value = "definition"
            find.return_value = ({"run_id": "9", "result": "success", "outputs": {}, "artifacts": ["report"]}, "hit")
            Path(directory, "ci-probe").mkdir(exist_ok=True)
            Path(env["GITHUB_OUTPUT"]).write_text("")
            yield find

    def do_plan(self, directory, *, execution, mode="selected", inputs=None):
        unit = dict(self.selected, execution=execution, scope=inputs or {})
        with self.planning(directory) as find:
            plan.run_plan({"units": [unit], "commit": SHA, "stage": "working", "run_type": mode,
                           "systems": [MAC], "gpu_proof_save": "", "omitted": {}})
            if execution == "fresh":
                find.assert_not_called()
            else:
                self.assertEqual(find.call_args.kwargs["probe_commit"], SHA)
            return json.loads(Path(directory, "ci-probe/plan.json").read_text())

    def test_a_recording_only_graphics_machine_still_runs_its_job(self):
        # ci.yml starts gpu-linux / gpu-windows when the plan runs their job, and asks desktop-capability.yml for the
        # diagnostics check (no hardware fixtures) when the job's own hardware-test task is absent.
        catalog = load_yaml(ROOT / CATALOG)
        request = read_request("version: 1\nsource: {ref: HEAD}\nrun-type: selected\n"
                               "systems: [gpu-linux, gpu-windows]\ntests: none")
        probe = resolve(request, catalog, FixtureSource())
        with tempfile.TemporaryDirectory() as directory, self.planning(directory):
            plan.run_plan(probe)
            written = dict(line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())
        jobs, tasks = json.loads(written["run"]), json.loads(written["tasks"])
        for gpu in ("gpu-linux", "gpu-windows"):
            with self.subTest(gpu=gpu):
                self.assertIn(gpu, jobs)
                self.assertNotIn(gpu, tasks[gpu])
                self.assertTrue(tasks[gpu]["diagnostics"]["run"])
                self.assertEqual(tasks[gpu]["diagnostics"]["script_paths"], "diagnostics/show-os-and-chip.yaml")

    def test_seeded_result_reuse_and_fresh_share_key_changed_scope_does_not(self):
        with tempfile.TemporaryDirectory() as directory:
            reused = self.do_plan(directory, execution="reuse")
            fresh = self.do_plan(directory, execution="fresh")
            changed = self.do_plan(directory, execution="fresh", inputs={"filter": "changed"})
        self.assertEqual(reused["units"]["requirements"]["key"], fresh["units"]["requirements"]["key"])
        self.assertNotEqual(fresh["units"]["requirements"]["key"], changed["units"]["requirements"]["key"])
        self.assertEqual(reused["restore"], [{"name": "report", "run_id": "9"}])
        self.assertFalse(reused["units"]["requirements"]["scheduled"])
        self.assertTrue(fresh["units"]["requirements"]["scheduled"])


class PullRequestLine(unittest.TestCase):
    """The stage defaults and a pull request description's `CI: +name ...` line."""
    MAC_UNITS = {"macos/osx-arm64", "coverage/osx-arm64", "devsetup-checks/macOS", "rust-gate/macOS"}

    @classmethod
    def setUpClass(cls):
        cls.catalog = load_yaml(ROOT / CATALOG)

    def test_reading_the_line(self):
        self.assertEqual(read_ci_line(None), [])
        self.assertEqual(read_ci_line("Fixes the build.\r\n\r\nNo line here."), [])
        self.assertEqual(read_ci_line("Text\r\nCI: +osx-arm64 +gpu-windows +osx-arm64\r\nmore"), ["osx-arm64", "gpu-windows"])
        self.assertEqual(read_ci_line("  CI:\t+osx-x64"), ["osx-x64"])
        self.assertEqual(read_ci_line("CI:"), [])
        for body in ("CI: +graphics-linux", "CI: osx-arm64", "CI: +osx-arm64\nCI: +osx-x64", "CI: ++osx-x64"):
            with self.subTest(body=body), self.assertRaises(RequestError) as raised:
                read_ci_line(body)
            if "more than one" not in str(raised.exception):
                for name in SYSTEM_NAMES:
                    self.assertIn("+" + name, str(raised.exception))

    def test_systems_add_their_units_and_what_those_need(self):
        units = lambda *names: system_units(names, self.catalog)
        self.assertEqual(units("osx-arm64"), self.MAC_UNITS)
        self.assertEqual(units("osx-x64"), {"macos/osx-x64", "coverage/osx-x64"})
        self.assertEqual(units("gpu-windows"), {"gpu-windows", "windows", "coverage/win-x64", "devsetup-checks/Windows",
                                                "rust-gate/Windows"})
        self.assertEqual(units("gpu-linux"), {"gpu-linux", "linux-media/linux-x64", "linux-media/linux-arm64", "linux",
                                              "target-tests/linux-x64", "coverage/linux-x64"})
        self.assertEqual(units(), set())

    @contextlib.contextmanager
    def planning(self, **values):
        directory = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, directory)
        env = dict(EVENT="pull_request", GITHUB_REPOSITORY="test/repo", GITHUB_REPOSITORY_ID="1", GITHUB_RUN_ID="123",
                   GITHUB_REF="refs/pull/1/merge", BASE_REF="working", MERGE_GROUP_BASE="", PR_BODY="", PR_ACTION="opened",
                   PR_CHANGES="null", WORKFLOW=".github/workflows/ci.yml", RUNNER_TEMP=directory,
                   GITHUB_OUTPUT=f"{directory}/output", GITHUB_STEP_SUMMARY=f"{directory}/summary")
        env.update(values)
        with patch.dict(os.environ, env, clear=False), patch.object(plan, "tree_hash", return_value="tree"), \
                patch.object(plan, "Definitions") as definition, patch.object(plan.Lookup, "find") as find, \
                contextlib.redirect_stdout(io.StringIO()), contextlib.chdir(ROOT):
            definition.return_value.side_effect = lambda job: "definition-" + job
            find.return_value = (None, "no proof")
            Path(env["GITHUB_OUTPUT"]).write_text("")
            yield directory

    def plan(self, **values):
        with self.planning(**values) as directory:
            plan.run_plan()
            return {name: value if name in ("mode", "stage", "need_version", "gpu_proof_save") else json.loads(value)
                    for name, value in (line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())}

    def test_working_defaults_have_no_mac_and_no_windows_gpu(self):
        for event in (dict(), dict(EVENT="push", GITHUB_REF="refs/heads/working", BASE_REF=""),
                      dict(EVENT="merge_group", BASE_REF="", MERGE_GROUP_BASE="refs/heads/working")):
            with self.subTest(event=event["EVENT"] if event else "pull_request"):
                result = self.plan(**event)
                self.assertEqual(result["stage"], "working")
                units = set(result["units"])
                self.assertFalse(units & (self.MAC_UNITS | {"macos/osx-x64", "coverage/osx-x64", "gpu-windows"}))
                self.assertIn("gpu-linux", units)
                self.assertTrue({"windows", "linux", "target-tests/win-arm64", "target-tests/linux-x64",
                                 "coverage/win-x64", "coverage/linux-arm64"} <= units)
                self.assertNotIn("macos", result["run"])

    def test_fast_and_later_stages_add_mac_and_windows_gpu(self):
        for stage in ("fast", "dev", "main"):
            for event in (dict(BASE_REF=stage), dict(EVENT="merge_group", BASE_REF="", MERGE_GROUP_BASE="refs/heads/" + stage)):
                with self.subTest(stage=stage, event=event):
                    units = set(self.plan(**event)["units"])
                    self.assertTrue(self.MAC_UNITS | {"macos/osx-x64", "coverage/osx-x64", "gpu-windows", "gpu-linux"} <= units)

    def test_the_types_job_runs_on_every_stage_outside_the_gate(self):
        for stage in ("working", "fast", "dev", "main"):
            for event in (dict(BASE_REF=stage), dict(EVENT="push", GITHUB_REF="refs/heads/" + stage, BASE_REF="")):
                with self.subTest(stage=stage, event=event):
                    result = self.plan(**event)
                    self.assertIn("types", result["units"])
                    self.assertIn("types", result["run"])
        unit = next(unit for unit in self.catalog if unit["id"] == "types")
        self.assertFalse(unit.get("gate"))
        self.assertFalse([other["id"] for other in self.catalog if "types" in other.get("upstream", [])])

    def test_the_line_adds_units_without_changing_any_key(self):
        default = self.plan()
        added = self.plan(PR_BODY="Work.\r\nCI: +osx-arm64 +gpu-linux\r\n")
        fast = self.plan(BASE_REF="fast")
        self.assertEqual(set(added["units"]) - set(default["units"]), self.MAC_UNITS)
        self.assertIn("macos", added["run"])
        self.assertEqual(added["matrices"]["macos"], [unit["matrix"] for unit in self.catalog if unit["id"] == "macos/osx-arm64"])
        self.assertEqual(default["keys"], added["keys"])
        self.assertEqual(added["keys"], fast["keys"])

    def test_an_unknown_name_fails_the_plan(self):
        with self.assertRaises(RequestError):
            self.plan(PR_BODY="CI: +mac")

    def test_only_an_edit_of_the_line_or_base_plans_again(self):
        line = "Work.\r\nCI: +osx-arm64"
        for changes, body, noop in (
            ({"title": {"from": "Old"}}, line, True),
            ({"body": {"from": "Older text.\r\nCI: +osx-arm64"}}, line, True),
            ({"body": {"from": "Work."}}, line, False),
            ({"body": {"from": line}}, "Work.", False),
            ({"body": {"from": "CI: +mac"}}, line, False),
            ({"base": {"ref": {"from": "fast"}}}, line, False),
        ):
            with self.subTest(changes=changes, body=body):
                result = self.plan(PR_ACTION="edited", PR_CHANGES=json.dumps(changes), PR_BODY=body)
                self.assertEqual(result["mode"], "noop" if noop else "normal")
                self.assertEqual(not result["run"], noop)
                self.assertEqual(result["units"] == {}, noop)
                self.assertEqual(result["need_version"], "false" if noop else "true")


class GraphicsWorkflow(unittest.TestCase):
    """desktop-capability.yml: a recording-only GPU job and an empty requested test selection."""
    @classmethod
    def setUpClass(cls):
        workflow = load_yaml(ROOT / ".github/workflows/desktop-capability.yml")
        cls.jobs = workflow["jobs"]
        cls.outputs = workflow["on"]["workflow_call"]["outputs"]

    def steps(self, job):
        return {step.get("name", step.get("uses")): (index, step) for index, step in enumerate(self.jobs[job]["steps"])}

    def test_linux_checks_cef_dependencies_after_every_payload_it_reads(self):
        # A diagnostics-only probe has no fixture payload; the layout it records must be unpacked before the check.
        steps = self.steps("linux")
        check, step = next(value for name, value in steps.items() if name.startswith("Install the Ubuntu 24.04 system libraries"))
        self.assertIn("diagnostics-layout", step["run"])
        for name in ("Verify and extract exact fixture payload", "Unpack the linux-x64 layout for the diagnostics run"):
            self.assertLess(steps[name][0], check, name)

    def test_the_recording_never_waits_on_hardware_fixtures(self):
        for job in ("linux", "windows"):
            with self.subTest(job=job):
                steps = self.steps(job)
                recording = steps["Diagnostics run through the real loader (this build's script, recorded)"][1]
                self.assertIn("!cancelled()", recording["if"])
                self.assertNotIn("steps.fixtures", recording["if"])
                self.assertNotIn("linux-fixtures", recording["if"])

    def test_an_empty_requested_selection_is_reported_and_never_counted_as_passing(self):
        self.assertIn("hardware_selection_empty", self.outputs)
        for job in ("linux", "windows"):
            with self.subTest(job=job):
                outputs = self.jobs[job]["outputs"]
                self.assertIn("steps.fixtures.outputs.selection == 'empty'", outputs["hardware_selection_empty"])
                fixtures = next(step for step in self.jobs[job]["steps"] if step.get("id") == "fixtures")
                self.assertIn("hardware-selection-empty.txt", fixtures["run"])
        self.assertIn("steps.fixtures.outputs.selection != 'empty'", self.jobs["linux"]["outputs"]["gpu_passed"])
        count = next(step for step in self.jobs["windows"]["steps"] if step.get("id") == "gpucount")
        self.assertIn("steps.fixtures.outputs.selection != 'empty'", count["if"])


class ProbeOutcome(unittest.TestCase):
    """outcome.py: the requester's empty hardware-test selection passes; the recording decides the machine."""
    KEYS = {"gpu-windows": "c" * 64, "diagnostics/gpu-windows": "d" * 64}

    def check(self, job_result, **job_outputs):
        units = {name: {"job": "gpu-windows", "key": key, "hit": None, "selection": "inherited or selected by system",
                        "artifacts": [artifact]} for (name, key), artifact in
                 zip(self.KEYS.items(), ("probe-gpu-windows-evidence", "diagnostics-windows"))}
        needs = {name: {"result": "skipped", "outputs": {}} for name in ("windows-start", "windows-stop", "linux-start", "linux-stop")}
        needs.update({"version": {"result": "success", "outputs": {}},
                      "gpu-windows": {"result": job_result, "outputs": job_outputs}})
        names = ["probe-gpu-windows-evidence", "diagnostics-windows"]
        if job_outputs.get("diagnostics_passed") == "true":
            names.append("probe-proof-" + self.KEYS["diagnostics/gpu-windows"])
        listing = json.dumps([{"artifacts": [{"name": name, "id": index, "expired": False} for index, name in enumerate(names)]}])
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, {
            "PROBE_UNITS": json.dumps(units), "PROBE_NEEDS": json.dumps(needs), "GITHUB_REPOSITORY": "test/repo",
            "GITHUB_RUN_ID": "1", "GITHUB_SHA": SHA, "GITHUB_WORKFLOW_SHA": SHA, "RUNNER_TEMP": directory,
            "GITHUB_STEP_SUMMARY": f"{directory}/summary",
        }), patch.object(outcome, "run", return_value=listing), contextlib.redirect_stdout(io.StringIO()):
            code = outcome.main()
            return code, json.loads(Path(directory, "probe-outcome.json").read_text())

    def test_empty_selection_with_a_passing_recording_passes(self):
        code, result = self.check("success", gpu_passed="false", hardware_selection_empty="true", diagnostics_passed="true")
        self.assertEqual(code, 0, result["failures"])
        self.assertEqual(result["units"]["gpu-windows"]["status"], outcome.EMPTY_SELECTION)
        self.assertEqual(result["units"]["diagnostics/gpu-windows"]["status"], "success")

    def test_the_recording_decides_after_an_empty_selection(self):
        code, result = self.check("failure", gpu_passed="false", hardware_selection_empty="true", diagnostics_passed="false")
        self.assertEqual(code, 1)
        self.assertIn("diagnostics/gpu-windows: failure", result["failures"])
        self.assertEqual(result["units"]["gpu-windows"]["status"], outcome.EMPTY_SELECTION)

    def test_hardware_tests_that_ran_without_passing_still_fail(self):
        code, result = self.check("success", gpu_passed="false", hardware_selection_empty="false", diagnostics_passed="true")
        self.assertEqual(code, 1)
        self.assertIn("gpu-windows: hardware tests produced no passing result", result["failures"])


class EditGate(unittest.TestCase):
    """edit_gate.py (#241): a description edit's gate mirrors the newest real `gate` of its commit, waits for it, and
    never passes without one."""
    MIRROR = "Mirror the real gate"
    OWN_RUN = 7

    def gate(self, check_id, run_id, status="completed", conclusion="success", mirror=False):
        steps = [{"name": self.MIRROR, "conclusion": None if mirror and status != "completed" else
                  conclusion if mirror else "skipped"}, {"name": "Assert", "conclusion": None}]
        check = {"id": check_id, "status": status, "conclusion": conclusion if status == "completed" else None,
                 "details_url": f"https://github.com/test/repo/actions/runs/{run_id}/job/{check_id}",
                 "app": {"slug": "github-actions"}}
        return check, {"run_id": run_id, "status": status, "steps": steps}

    def decide(self, *gates):
        return edit_gate.decide([check for check, _ in gates], {check["id"]: job for check, job in gates},
                                self.OWN_RUN, self.MIRROR)[0]

    def test_mirrors_the_real_gate(self):
        self.assertEqual(self.decide(self.gate(1, 5)), "pass")
        self.assertEqual(self.decide(self.gate(1, 5, conclusion="failure")), "fail")
        self.assertEqual(self.decide(self.gate(1, 5, conclusion="cancelled")), "fail")
        self.assertEqual(self.decide(self.gate(1, 5, status="in_progress")), "wait")

    def test_never_passes_without_a_real_gate(self):
        self.assertEqual(self.decide(), "wait")
        # Its own gate (still running) and another edit's mirror that passed are not the real gate.
        self.assertEqual(self.decide(self.gate(3, self.OWN_RUN, status="in_progress", mirror=True),
                                     self.gate(2, 6, mirror=True)), "wait")
        # A check named gate that is not an Actions job is ignored.
        check, _ = self.gate(4, 5)
        self.assertEqual(edit_gate.decide([check], {}, self.OWN_RUN, self.MIRROR)[0], "wait")

    def test_the_newest_real_gate_decides(self):
        self.assertEqual(self.decide(self.gate(1, 5, conclusion="failure"), self.gate(2, 5)), "pass")
        self.assertEqual(self.decide(self.gate(1, 5), self.gate(2, 5, status="queued")), "wait")
        self.assertEqual(self.decide(self.gate(1, 5), self.gate(2, 6, mirror=True, conclusion="failure")), "pass")

    def run_main(self, responses, wait_minutes="3"):
        """main() against a faked gh that answers each poll in turn and a clock the fake sleep advances."""
        now = [0.0]
        polls = iter(responses)
        jobs = {}

        def fake_run(*args, stdin=None):
            path = args[-1]
            if "/check-runs" in path:
                gates = next(polls)
                jobs.update({check["id"]: job for check, job in gates})
                return json.dumps([{"check_runs": [check for check, _ in gates]}])
            return json.dumps(jobs[int(path.rsplit("/", 1)[1])])

        def fake_sleep(seconds):
            now[0] += seconds

        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, {
            "GITHUB_REPOSITORY": "test/repo", "HEAD_SHA": SHA, "GITHUB_RUN_ID": str(self.OWN_RUN),
            "MIRROR_STEP": self.MIRROR, "WAIT_MINUTES": wait_minutes, "GITHUB_STEP_SUMMARY": f"{directory}/summary",
        }), patch.object(edit_gate, "run", side_effect=fake_run), contextlib.redirect_stdout(io.StringIO()) as out:
            code = edit_gate.main(sleep=fake_sleep, clock=lambda: now[0])
            return code, out.getvalue(), Path(directory, "summary").read_text()

    def test_waits_for_the_real_gate_then_passes(self):
        own = self.gate(9, self.OWN_RUN, status="in_progress", mirror=True)
        code, out, summary = self.run_main([[own], [own, self.gate(8, 5, status="in_progress")], [own, self.gate(8, 5)]])
        self.assertEqual(code, 0, out)
        self.assertIn("the real gate passed", summary)

    def test_fails_with_the_real_gates_result(self):
        code, out, _ = self.run_main([[self.gate(8, 5, conclusion="failure")]])
        self.assertEqual(code, 1)
        self.assertIn("::error::the real gate concluded failure", out)

    def test_fails_when_the_wait_runs_out(self):
        code, out, _ = self.run_main([[]] * 3, wait_minutes="2")
        self.assertEqual(code, 1)
        self.assertIn("::error::waited 2 minutes and no real gate check exists for this commit yet", out)


class ProofLookup(unittest.TestCase):
    def do_lookup(self, *, head_sha=SHA, present=None, **changes):
        expected = dict(unit="requirements", key=KEY, result="success", run_id="9", sha=SHA,
                        event="workflow_dispatch", probe_scope_key=KEY, artifacts=["report"])
        expected.update(changes)
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, {
            "GITHUB_REPOSITORY": "test/repo", "GITHUB_REPOSITORY_ID": "1", "GITHUB_RUN_ID": "123",
        }):
            lookup = Lookup(".github/workflows/ci.yml", directory)
            listing = [{"artifacts": [{"expired": False, "created_at": "now",
                                      "workflow_run": {"id": 9, "head_repository_id": 1, "head_sha": head_sha}}]}]

            def download(args):
                result = Path(args[-1])
                result.mkdir(parents=True)
                (result / "manifest.json").write_text(json.dumps(expected))
                return subprocess.CompletedProcess(args, 0)

            with patch.object(lookup, "api", return_value=listing) as api, \
                    patch.object(lookup, "ci_run", return_value=True), \
                    patch.object(lookup, "artifacts_of", return_value={"report"} if present is None else present), \
                    patch("proofs.subprocess.run", side_effect=download):
                hit, note = lookup.find("requirements", KEY, probe_commit=SHA, required_artifacts=["report"])
                if hit:
                    self.assertEqual(note, "matching passing proof")
                self.assertIn(f"name=probe-proof-{KEY}", api.call_args.args[0])
                return hit

    def test_scope_commit_and_declared_artifacts(self):
        self.assertEqual(self.do_lookup()["run_id"], "9")
        self.assertIsNone(self.do_lookup(probe_scope_key=None))
        self.assertIsNone(self.do_lookup(sha="b" * 40))
        self.assertIsNone(self.do_lookup(artifacts=[]))
        self.assertIsNone(self.do_lookup(artifacts=None))
        self.assertIsNone(self.do_lookup(learned={"files": ["not a mapping"]}))
        self.assertIsNone(self.do_lookup(head_sha="b" * 40))
        self.assertIsNone(self.do_lookup(present=set()))
        self.assertIsNone(self.do_lookup(event="push"))


class Launcher(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("launcher", ROOT / "eng/probe.py")
        cls.launcher = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.launcher)

    def test_direct_response_and_recovery_do_not_dispatch_twice(self):
        launch = self.launcher
        ref = "probe/specimen"
        with patch.object(launch, "github_api", return_value={"workflow_run_id": 9, "html_url": "url"}) as api:
            self.assertEqual(launch.dispatch("test/repo", ref, SHA, {}), (9, "url"))
            self.assertEqual(api.call_count, 1)
        with patch.object(launch.time, "sleep"), patch.object(launch, "github_api", side_effect=[
            ValueError("lost response"), {"workflow_runs": [{"head_branch": ref, "head_sha": SHA,
                                                             "id": 9, "html_url": "url"}]},
        ]) as api:
            self.assertEqual(launch.dispatch("test/repo", ref, SHA, {}), (9, "url"))
            self.assertNotIn("-X", api.call_args.args)

    def test_result_retry_keeps_the_original_run(self):
        launch = self.launcher
        current = {"url": "one"}
        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory)
            launch.retain_run_identity(destination, current)
            launch.retain_run_identity(destination, current)
            with self.assertRaisesRegex(RequestError, "another run"):
                launch.retain_run_identity(destination, {"url": "two"})
            self.assertEqual(json.loads((destination / "run.json").read_text()), current)

    def test_cancelled_job_without_logs_uses_the_workflow_archive(self):
        launch = self.launcher
        commands = []

        def get_logs(args, *, stdout, stderr):
            commands.append(args)
            if args[1] == "run":
                return subprocess.CompletedProcess(args, 1, stderr=b"log not found")
            with zipfile.ZipFile(stdout, "w") as archive:
                archive.writestr("started job.txt", "selected log")
            return subprocess.CompletedProcess(args, 0, stderr=b"")

        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory)
            with patch.object(launch.subprocess, "run", side_effect=get_logs):
                launch.download_logs("test/repo", 9, destination)
            self.assertEqual([cmd[1] for cmd in commands], ["run", "api"])
            with zipfile.ZipFile(destination / "workflow-logs.zip") as archive:
                self.assertEqual(archive.read("started job.txt"), b"selected log")

    def test_an_interrupted_download_never_publishes_partial_files(self):
        launch = self.launcher

        def download(args, *, check):
            staging = Path(args[args.index("--dir") + 1])
            staging.mkdir()
            (staging / "result.txt").write_text("retained")
            return subprocess.CompletedProcess(args, 0)

        with tempfile.TemporaryDirectory() as directory:
            destination = Path(directory, "artifacts")
            failure = subprocess.CalledProcessError(1, ["gh"])
            with patch.object(launch.subprocess, "run", side_effect=failure), self.assertRaises(subprocess.CalledProcessError):
                launch.download_artifacts("test/repo", 9, destination, ["report"])
            self.assertFalse(destination.exists())
            with patch.object(launch.subprocess, "run", side_effect=download) as request:
                launch.download_artifacts("test/repo", 9, destination, ["report"])
                launch.download_artifacts("test/repo", 9, destination, ["report"])
                request.assert_called_once()
            self.assertEqual((destination / "result.txt").read_text(), "retained")

    def test_ref_cleanup_retries_or_detects_a_moved_ref(self):
        launch = self.launcher
        with patch.object(launch, "run", return_value=""), patch.object(launch.subprocess, "run") as push:
            launch.remove_ref("probe/specimen", SHA)
            push.assert_not_called()
        with patch.object(launch, "run", return_value="b" * 40 + "\trefs/heads/probe/specimen"), \
                patch.object(launch.subprocess, "run") as push, self.assertRaisesRegex(RequestError, "has moved"):
            try:
                launch.remove_ref("probe/specimen", SHA)
            finally:
                push.assert_not_called()

    def test_rejected_dispatch_deletes_only_its_ref(self):
        launch = self.launcher
        error = subprocess.CalledProcessError(1, ["gh"], stderr="gh: Validation Failed (HTTP 422)")
        with patch.object(launch, "github_api", side_effect=error), \
                patch.object(launch, "remove_ref") as cleanup, self.assertRaisesRegex(RequestError, "HTTP 422"):
            try:
                launch.dispatch("test/repo", "probe/specimen", SHA, {})
            finally:
                cleanup.assert_called_once_with("probe/specimen", SHA)


def ci_job(job_id, name, conclusion, status="completed", steps=()):
    return {"databaseId": job_id, "name": name, "status": status, "conclusion": conclusion, "steps": list(steps)}


class Rerun(unittest.TestCase):
    """eng/ci-rerun.py against a faked gh: every call is recorded, none reaches GitHub."""
    URL = "https://github.com/test/repo/actions/runs/9"

    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("ci_rerun", ROOT / "eng/ci-rerun.py")
        cls.tool = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.tool)

    def attempt(self, *jobs, status="completed", number=1):
        return {"status": status, "conclusion": "failure", "attempt": number, "url": self.URL, "headSha": SHA,
                "jobs": list(jobs)}

    def gate(self, job_id, conclusion, mirror=False, status="completed"):
        """A `gate` job: a description edit's mirror runs the mirror step, a real gate skips it."""
        step = {"name": self.tool.MIRROR_STEP, "status": "completed", "conclusion": conclusion if mirror else "skipped"}
        return ci_job(job_id, "gate", conclusion, status=status, steps=[step])

    def rerun(self, attempts, dry_run=False, others=None, mirror_reruns=None):
        """Runs the tool on run 9 with gh run view answering from attempts in turn, and the other runs on its commit
        from others (run id -> its run); returns run 9's gh run rerun calls, and adds other runs' to mirror_reruns."""
        views = iter(attempts)
        others = others or {}
        reruns = []

        def gh(*args):
            if args[:3] == ("gh", "run", "list"):
                self.assertEqual(args[args.index("--commit") + 1], SHA)
                return json.dumps([{"databaseId": 9, "status": "completed"}] +
                                  [{"databaseId": run_id, "status": "completed"} for run_id in others])
            if args[:3] == ("gh", "run", "view"):
                return json.dumps(next(views) if args[3] == "9" else others[int(args[3])])
            if args[3] != "9":
                mirror_reruns.append((int(args[3]), *args[args.index("--repo") + 2:]))
                return ""
            reruns.append(args[args.index("--repo") + 2:])
            return ""

        with patch.object(self.tool, "run", side_effect=gh), patch.object(self.tool.time, "sleep"), \
                contextlib.redirect_stdout(io.StringIO()) as output:
            self.assertEqual(self.tool.rerun("test/repo", 9, dry_run), 0)
        self.assertIn(self.URL, output.getvalue())
        return reruns

    def test_a_failed_gpu_job_reruns_its_start_job(self):
        shape = self.attempt(ci_job(1, "windows-start / windows-start", "success"),
                             ci_job(2, "gpu-windows / windows", "failure"), ci_job(3, "gate", "failure"),
                             ci_job(4, "linux-start", "skipped"), ci_job(5, "gpu-linux", "skipped"))
        passed = self.attempt(ci_job(11, "gpu-windows / windows", "success"), ci_job(12, "gate", "success"))
        self.assertEqual(self.rerun([shape, passed]), [("--job", "1")])
        cancelled = self.attempt(ci_job(6, "linux-start", "success"), ci_job(7, "gpu-linux / linux", "cancelled"))
        self.assertEqual(self.rerun([cancelled, passed]), [("--job", "6")])

    def test_both_gpu_jobs_rerun_one_attempt_after_the_other(self):
        first = self.attempt(ci_job(1, "windows-start / windows-start", "success"), ci_job(2, "gpu-windows / windows", "failure"),
                             ci_job(3, "linux-start", "success"), ci_job(4, "gpu-linux / linux", "failure"))
        running = self.attempt(ci_job(11, "windows-start / windows-start", "success"), status="in_progress")
        second = self.attempt(ci_job(11, "windows-start / windows-start", "success"), ci_job(12, "gpu-windows / windows", "success"),
                              ci_job(13, "linux-start", "success"), ci_job(14, "gpu-linux / linux", "failure"))
        passed = self.attempt(ci_job(21, "gpu-windows / windows", "success"), ci_job(22, "gpu-linux / linux", "success"))
        self.assertEqual(self.rerun([first, running, second, passed]), [("--job", "1"), ("--job", "13")])
        self.assertEqual(self.rerun([first], dry_run=True), [])

    def test_mixed_failures_rerun_the_gpu_start_then_the_jobs_still_failed(self):
        first = self.attempt(ci_job(1, "windows-start / windows-start", "success"), ci_job(2, "gpu-windows / windows", "failure"),
                             ci_job(3, "macos (osx-arm64)", "failure"), ci_job(4, "gate", "failure"))
        running = self.attempt(ci_job(1, "macos (osx-arm64)", "failure"), status="in_progress")
        after = self.attempt(ci_job(11, "gpu-windows / windows", "success"), ci_job(12, "macos (osx-arm64)", "failure"),
                             ci_job(13, "gate", "failure"))
        self.assertEqual(self.rerun([first, running, after]), [("--job", "1"), ("--failed",)])
        again = self.attempt(ci_job(11, "gpu-windows / windows", "failure"), ci_job(12, "macos (osx-arm64)", "failure"))
        with self.assertRaisesRegex(RequestError, "gpu-windows failed again"):
            self.rerun([first, again])

    def test_other_failures_rerun_the_failed_jobs_only(self):
        shape = self.attempt(ci_job(1, "macos (osx-arm64)", "failure"), ci_job(2, "windows-start / windows-start", "success"),
                             ci_job(3, "gpu-windows / windows", "success"))
        self.assertEqual(self.rerun([shape]), [("--failed",)])

    def test_a_failed_real_gate_reruns_the_failed_mirrors_of_its_commit_once_it_runs_again(self):
        """PR #251's mirror: a description edit's gate failed with the real gate; rerunning the real run reruns it too,
        only after the real gate is running again (else it would read the old failed gate), and never a real gate or
        a mirror that passed."""
        shape = self.attempt(ci_job(1, "macos (osx-arm64)", "failure"), self.gate(2, "failure"))
        others = {20: self.attempt(ci_job(21, "plan", "success"), self.gate(22, "failure", mirror=True)),
                  30: self.attempt(ci_job(31, "plan", "success"), self.gate(32, "success", mirror=True)),
                  40: self.attempt(ci_job(41, "macos (osx-arm64)", "failure"), self.gate(42, "failure"))}
        old = self.attempt(ci_job(1, "macos (osx-arm64)", "failure"), self.gate(2, "failure"))
        queued = self.attempt(ci_job(3, "macos (osx-arm64)", "success"), number=2, status="in_progress")
        running = self.attempt(ci_job(3, "macos (osx-arm64)", "success"), self.gate(4, None, status="queued"), number=2,
                               status="in_progress")
        mirror_reruns = []
        self.assertEqual(self.rerun([shape, old, queued, running], others=others, mirror_reruns=mirror_reruns),
                         [("--failed",)])
        self.assertEqual(mirror_reruns, [(20, "--failed")])
        mirror_reruns.clear()
        self.assertEqual(self.rerun([shape], dry_run=True, others=others, mirror_reruns=mirror_reruns), [])
        self.assertEqual(mirror_reruns, [])

    def test_mirrors_rerun_after_the_gpu_attempt_when_the_real_gate_passed_in_it(self):
        first = self.attempt(ci_job(1, "linux-start", "success"), ci_job(2, "gpu-linux / linux", "failure"),
                             self.gate(3, "failure"))
        passed = self.attempt(ci_job(11, "gpu-linux / linux", "success"), self.gate(12, "success"), number=2)
        others = {20: self.attempt(self.gate(22, "failure", mirror=True))}
        mirror_reruns = []
        self.assertEqual(self.rerun([first, passed, passed], others=others, mirror_reruns=mirror_reruns), [("--job", "1")])
        self.assertEqual(mirror_reruns, [(20, "--failed")])

    def test_a_mirror_run_or_a_passed_gate_looks_for_no_other_runs(self):
        for shape in (self.attempt(self.gate(2, "failure", mirror=True)),
                      self.attempt(ci_job(1, "macos (osx-arm64)", "failure"), self.gate(2, "success"))):
            with self.subTest(shape=shape["jobs"][-1]["steps"][0]["conclusion"]):
                self.assertEqual(self.rerun([shape], others={20: "never read"}), [("--failed",)])

    def test_refuses_a_running_run_or_one_with_nothing_failed(self):
        for shape, message in ((self.attempt(ci_job(1, "macos", "failure"), status="in_progress"), "in_progress"),
                               (self.attempt(ci_job(1, "macos", "success")), "no failed"),
                               (self.attempt(ci_job(2, "gpu-windows / windows", "failure")), "one windows-start")):
            with self.subTest(message), self.assertRaisesRegex(RequestError, message):
                self.rerun([shape])


if __name__ == "__main__":
    unittest.main()
