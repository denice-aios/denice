"""Fixture tests for CI planning and launchers. No GitHub writes or product commands."""
import contextlib
import datetime
import hashlib
import importlib.util
import io
import json
import os
from pathlib import Path
import re
import runpy
import shlex
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile
import zlib
from unittest.mock import call, patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import outcome  # noqa: E402
import plan  # noqa: E402
from probe import (CATALOG, CHECK_RUNNERS, GPU_TARGETS, RequestError, SYSTEM_NAMES, SYSTEMS, checked_filter,  # noqa: E402
                   read_ci_line, read_request, resolve, system_units)
from proofs import Lookup, load_yaml, origin  # noqa: E402
import yaml_tool  # noqa: E402

ROOT = Path(__file__).resolve().parents[3]
SHA = "a" * 40
KEY = "b" * 64
ARCHITECTURE = ".github/ci-probe-fixtures/architecture.yaml"
VERSION = ".github/ci-probe-fixtures/build-version.yaml"
MAC = "osx-arm64"


class FakeActions:
    """The GitHub reads plan.Pins makes, answered from `runs` ({run: {"sha", "attempts", "event"}}): each run built its
    commit on its event (push by default), its attempts started a day apart from 2026-12-01, and it holds the artifacts
    `artifacts` lists for a name ({(run, name): [artifact, ...]}), else one live artifact of the name, made an hour into
    its attempt `made_in` (its last by default), with a digest of its own, kept by GitHub until EXPIRES."""
    EXPIRES = "2099-12-31T00:00:00Z"
    PATH = re.compile(r"repos/test/repo/actions/runs/(\d+)(?:/attempts/(\d+)|/artifacts\?name=([^&]+)&per_page=100)?")

    def __init__(self, runs, artifacts=None):
        self.runs, self.artifacts = runs, artifacts or {}

    @staticmethod
    def started(attempt):
        return datetime.datetime(2026, 12, attempt, tzinfo=datetime.timezone.utc)

    @classmethod
    def made(cls, run, name, attempt, **changes):
        """An artifact of the run made an hour into the attempt: its id and digest follow from the run and name."""
        return {"id": run * 100000 + zlib.crc32(name.encode()) % 100000, "name": name, "expired": False,
                "created_at": (cls.started(attempt) + datetime.timedelta(hours=1)).isoformat().replace("+00:00", "Z"),
                "digest": "sha256:" + hashlib.sha256(f"{run}/{name}/{attempt}".encode()).hexdigest(),
                "workflow_run": {"id": run}, "expires_at": cls.EXPIRES, **changes}

    def pin(self, run, name):
        """The {artifact_id, digest, expires_at} a pin of the run's only artifact of that name carries."""
        made = self.made(run, name, self.runs[run].get("made_in", self.runs[run]["attempts"]))
        return {"artifact_id": made["id"], "digest": made["digest"], "expires_at": made["expires_at"]}

    def __call__(self, path):
        match = self.PATH.fullmatch(path)
        if not match or int(match[1]) not in self.runs:
            return None
        run, attempt, name = int(match[1]), match[2], match[3]
        record = self.runs[run]
        if attempt:
            attempt = int(attempt)
            return [{"run_started_at": self.started(attempt).isoformat().replace("+00:00", "Z")}] \
                if attempt <= record["attempts"] else None
        if name:
            listed = self.artifacts.get((run, name), [self.made(run, name, record.get("made_in", record["attempts"]))])
            return [{"artifacts": listed}]
        return [{"id": run, "event": record.get("event", "push"), "head_sha": record["sha"], "run_attempt": record["attempts"]}]

    @classmethod
    def of(cls, hits, **options):
        """The runs the proofs in `hits` ({uid: (hit, note)}) name, each built the proof's commit and ended on its attempt."""
        return cls({int(hit["run_id"]): {"sha": hit["sha"], "attempts": int(hit["attempt"])}
                    for hit, _ in hits.values() if hit}, **options)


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

    def test_only_the_repository_s_own_catalog_may_name_a_list_once_and_alias_it(self):
        """yaml_tool.read_yaml's `anchors` opt-in (the CI units name the Rust gate's inputs once, &rust-inputs, and each
        leg aliases them): an anchor and its aliases are expanded; a merge key and a custom tag stay refused; without the
        opt-in (a probe request, a denice-work block) the same anchor and alias are refused."""
        named_once = "- id: a\n  paths: &inputs [p, q]\n- id: b\n  paths: *inputs\n"
        self.assertEqual(yaml_tool.read_yaml(named_once, "units", RequestError, anchors=True),
                         [{"id": "a", "paths": ["p", "q"]}, {"id": "b", "paths": ["p", "q"]}])
        with self.assertRaisesRegex(RequestError, "aliases, anchors"):
            yaml_tool.read_yaml(named_once, "request", RequestError)
        for body in ("- &unit {id: a}\n- <<: *unit\n  id: b\n", "- id: !unit a\n", "- id: a\n  paths: !!set {p: null}\n"):
            with self.subTest(body=body), self.assertRaisesRegex(RequestError, "custom tags and merge keys"):
                yaml_tool.read_yaml(body, "units", RequestError, anchors=True)
        # The catalog itself, as plan.py and probe.py read it through yq, is what the opt-in reads.
        self.assertEqual(yaml_tool.read_yaml((ROOT / CATALOG).read_text(encoding="utf-8"), CATALOG, RequestError,
                                             anchors=True), load_yaml(ROOT / CATALOG))

    def test_the_work_issue_is_read_and_kept_in_the_resolved_plan(self):
        self.assertIsNone(self.read("run-type: pr")["work"])
        self.assertEqual(self.read("run-type: pr\nwork: {issue: 410}")["work"], {"issue": 410})
        self.assertEqual(self.resolve("run-type: pr\nwork: {issue: 410}")["work"], {"issue": 410})
        self.assertIsNone(self.resolve("run-type: pr")["work"])
        for body in ("work: 410", "work: {issue: '410'}", "work: {issue: 0}", "work: {issue: true}",
                     "work: {issue: 410, role: completes}", "work: {}"):
            with self.subTest(body=body), self.assertRaisesRegex(RequestError, "work"):
                self.read("run-type: pr\n" + body)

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
                    self.assertEqual(result["systems"], [GPU_TARGETS[gpu]], "the GPU system as its RID")
                    self.assertEqual(units[f"diagnostics/{gpu}"]["job"], gpu)
                    self.assertEqual(set(units[f"diagnostics/{gpu}"]["scope"]["scripts"]),
                                     {"diagnostics/show-os-and-chip.yaml"})
                    self.assertNotIn(gpu, units)
                    self.assertEqual(result["omitted"].get(f"tests/{gpu}"), "tests: none")
                    self.assertNotIn(gpu, result["omitted"])
        with self.assertRaisesRegex(RequestError, "hardware tests or a diagnostics recording"):
            self.resolve("run-type: selected\nsystems: [gpu-linux]\ntests: none\ndiagnostics: none")

    def test_each_left_out_entry_names_the_target_it_was_left_out_for(self):
        """Every omitted entry has its place (omitted_places): a GPU machine's hardware tests its GPU target, a system's
        recording that system's target, and a job left out as a whole (rust-gate, coverage) no target."""
        result = self.resolve("run-type: selected\nsystems: [gpu-linux]\ntests: none")
        self.assertEqual(set(result["omitted_places"]), set(result["omitted"]))
        self.assertEqual(result["omitted_places"]["tests/gpu-linux"], {"system": "linux", "target": "linux-x64"})
        self.assertEqual(result["omitted_places"]["tests/gpu-windows"], {"system": "windows", "target": "win-x64"})
        for name in ("rust-gate", "coverage"):
            self.assertEqual(result["omitted_places"][name], {"system": None, "target": None})
        result = self.resolve("run-type: pr\nsystems: [osx-x64]")
        self.assertEqual(set(result["omitted_places"]), set(result["omitted"]))
        self.assertEqual(result["omitted"]["diagnostics/osx-x64"], "the normal CI job has no recording on this system")
        self.assertEqual(result["omitted_places"]["diagnostics/osx-x64"], {"system": "macos", "target": "osx-x64"})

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

    def test_rust_probes_keep_the_selected_processors_and_their_own_evidence(self):
        for systems in [[rid] for rid in SYSTEMS] + [list(SYSTEMS)]:
            with self.subTest(systems=systems):
                result = self.resolve(f"run-type: selected\nsystems: [{', '.join(systems)}]\ndiagnostics: none\n"
                                      "jobs: {overrides: {rust-gate: {selection: include}}}")
                rust = [unit for unit in result["units"] if unit["job"] == "rust-gate"]
                self.assertCountEqual([unit["id"] for unit in rust], [f"rust-gate/{rid}" for rid in systems])
                for unit in rust:
                    rid = unit["matrix"]["rid"]
                    self.assertEqual(unit["id"], f"rust-gate/{rid}")
                    self.assertEqual(unit["artifacts"], [f"evidence-rust-{rid}"])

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

    def test_a_check_leg_takes_the_target_of_the_runner_the_probe_picks(self):
        """rust-gate runs one leg per target ({rid, runner}): the probe runs the leg of the selected system, on that
        leg's own runner, so its matrix, DENICE_EXPECT_RID and coverage file name the system it runs on. devsetup-checks'
        per-OS legs run on the runner of a selected system of their OS (CHECK_RUNNERS), name no target and gain none."""
        for system, os_name, runner in (("linux-x64", "Linux", "ubuntu-24.04"), ("linux-arm64", "Linux", "ubuntu-24.04-arm"),
                                        ("win-arm64", "Windows", "windows-11-arm"), ("win-x64", "Windows", "windows-latest"),
                                        ("osx-x64", "macOS", "macos-15-intel"), ("osx-arm64", "macOS", "macos-latest")):
            with self.subTest(system=system):
                units = {unit["id"]: unit for unit in
                         self.resolve(f"run-type: pr\nsystems: [{system}]\ndiagnostics: none")["units"]}
                self.assertEqual([uid for uid in units if uid.startswith("rust-gate/")], [f"rust-gate/{system}"])
                self.assertEqual(units[f"rust-gate/{system}"]["matrix"], {"rid": system, "runner": runner})
                self.assertEqual(units[f"devsetup-checks/{os_name}"]["matrix"], {"os": os_name, "runner": runner})


class Planning(unittest.TestCase):
    selected = {"id": "requirements", "ci_unit": "requirements", "kind": "requirements",
                "job": "requirements", "artifacts": ["report"], "selection": "explicit",
                "scope": {}}

    @contextlib.contextmanager
    def planning(self, directory):
        env = dict(EVENT="workflow_dispatch", GITHUB_REPOSITORY="test/repo", GITHUB_REPOSITORY_ID="1",
                   GITHUB_RUN_ID="123", GITHUB_RUN_ATTEMPT="2", GITHUB_WORKFLOW_SHA=SHA, GITHUB_SHA=SHA,
                   PROBE_VERSION="0.1.1+abc",
                   GITHUB_REF="refs/heads/probe/foo", BASE_REF="", MERGE_GROUP_BASE="", WORKFLOW=".github/workflows/ci.yml",
                   RUNNER_TEMP=directory, GITHUB_OUTPUT=f"{directory}/output", GITHUB_STEP_SUMMARY=f"{directory}/summary")
        with patch.dict(os.environ, env, clear=False), patch.object(plan, "tree_hash", return_value="tree"), \
                patch.object(plan, "Definitions") as definition, patch.object(plan.Lookup, "find") as find, \
                patch.object(plan.Lookup, "api", side_effect=FakeActions({9: {"sha": "c" * 40, "attempts": 3}})), \
                contextlib.redirect_stdout(io.StringIO()):
            definition.return_value.return_value = "definition"
            find.return_value = ({"run_id": "9", "attempt": "3", "sha": "c" * 40, "result": "success", "outputs": {},
                                  "artifacts": ["report"]}, "hit")
            Path(directory, "ci-probe").mkdir(exist_ok=True)
            Path(env["GITHUB_OUTPUT"]).write_text("")
            yield find

    def do_plan(self, directory, *, execution, mode="selected", inputs=None):
        unit = dict(self.selected, execution=execution, scope=inputs or {})
        with self.planning(directory) as find:
            plan.run_plan({"units": [unit], "commit": SHA, "stage": "working", "run_type": mode,
                           "systems": [MAC], "gpu_proof_save": "", "omitted": {}, "work": {"issue": 410}})
            if execution == "fresh":
                find.assert_not_called()
            else:
                self.assertEqual(find.call_args.kwargs["probe_commit"], SHA)
            written = Path(directory, "ci-probe/plan.json").read_text()
            # The probe keeps its plan with its request, and the same plan.json as every run.
            self.assertEqual(written, Path(directory, "ci-plan/plan.json").read_text())
            self.output = dict(line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())
            return json.loads(written)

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

    def test_a_probe_s_check_leg_is_planned_with_the_runner_s_target(self):
        """Only linux-x64 selected: rust-gate/linux-x64 runs on ubuntu-24.04, and the plan's unit, its legs and the matrix
        ci.yml's rust-gate job receives all name linux-x64, never linux-arm64's leg."""
        probe = resolve(read_request("version: 1\nsource: {ref: HEAD}\nrun-type: pr\nsystems: [linux-x64]\n"
                                     "diagnostics: none"), load_yaml(ROOT / CATALOG), FixtureSource())
        with tempfile.TemporaryDirectory() as directory, self.planning(directory):
            plan.run_plan(probe)
            written = json.loads(Path(directory, "ci-plan/plan.json").read_text())
            output = dict(line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())
        leg = {"rid": "linux-x64", "runner": "ubuntu-24.04"}
        self.assertEqual(written["units"]["rust-gate/linux-x64"]["matrix"], leg)
        self.assertEqual(written["legs"]["rust-gate"], [leg])
        self.assertEqual(json.loads(output["matrices"])["rust-gate"], [leg])

    def test_a_probe_of_linux_x64_alone_records_each_unit_s_target_and_what_it_left_out(self):
        """Only linux-x64 selected, its tests included: the build unit takes the one target it builds (its scope's
        rids), never the CI units' linux-arm64; the left-out diagnostics names no target. The selection itself stays
        `systems`, as RIDs; the other systems have no unit and no omitted entry."""
        probe = resolve(read_request("version: 1\nsource: {ref: HEAD}\nrun-type: selected\nsystems: [linux-x64]\n"
                                     "jobs: {overrides: {tests: {selection: include}}}"), load_yaml(ROOT / CATALOG),
                        FixtureSource())
        with tempfile.TemporaryDirectory() as directory, self.planning(directory):
            plan.run_plan(probe)
            written = json.loads(Path(directory, "ci-plan/plan.json").read_text())
        self.assertEqual(written["systems"], ["linux-x64"])
        self.assertEqual({uid: (unit["system"], unit["target"]) for uid, unit in written["units"].items()}, {
            "linux-media/linux-x64": ("linux", "linux-x64"), "build/linux": ("linux", "linux-x64"),
            "target-tests/linux-x64": ("linux", "linux-x64")})
        self.assertEqual(written["omitted"], {"diagnostics": {"reason": "disabled or outside the selected jobs",
                                                              "system": None, "target": None}})

    def test_a_probe_s_evidence_is_pinned_by_its_proof_s_attempt_and_its_proof_save_adds_the_attempt(self):
        """A probe's test leg names its evidence by the CI units' name. Its job uploads it as <name>-<attempt> and its
        proof save records it so (the task's attempt_artifacts, ci.yml and .github/actions/ci-proof-save), so the lookup
        cannot require it by name: its pin, the proof's own attempt's <name>-<attempt>, is its check, and the restore
        carries the name as its base for the copy this run uploads."""
        probe = resolve(read_request("version: 1\nsource: {ref: HEAD}\nrun-type: selected\nsystems: [linux-x64]\n"
                                     "jobs: {execution: reuse, overrides: {tests: {selection: include}}}"),
                        load_yaml(ROOT / CATALOG), FixtureSource())
        with tempfile.TemporaryDirectory() as directory, self.planning(directory) as find:
            plan.run_plan(probe)
            written = json.loads(Path(directory, "ci-plan/plan.json").read_text())
            output = dict(line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())
        task = json.loads(output["tasks"])["target-tests/linux-x64"]["target-tests"]
        self.assertEqual((task["artifacts"], task["attempt_artifacts"]),
                         (["coverage-linux-x64", "evidence-linux-x64"], ["evidence-linux-x64"]))
        required = {call.args[0]: call.kwargs["required_artifacts"] for call in find.call_args_list}
        self.assertEqual(required["target-tests/linux-x64"], ["coverage-linux-x64"])
        restored = {entry["name"]: entry for entry in written["restore"] if entry["unit"] == "target-tests/linux-x64"}
        self.assertEqual(sorted(restored), ["coverage-linux-x64", "evidence-linux-x64-3"])
        self.assertEqual(restored["evidence-linux-x64-3"]["base"], "evidence-linux-x64")
        self.assertNotIn("base", restored["coverage-linux-x64"])
        matrix = {entry["name"]: entry for entry in json.loads(output["restore"])}
        self.assertEqual(matrix["evidence-linux-x64-3"]["base"], "evidence-linux-x64")
        self.assertNotIn("base", matrix["coverage-linux-x64"])

    def test_a_probe_s_gpu_selection_is_recorded_as_rids(self):
        """A probe's GPU systems are recorded as their targets: `systems` (ci-record.json source.probe.systems) holds
        linux-x64 or win-x64, never gpu-linux or gpu-windows, and each GPU unit that ran or was reused and each GPU entry
        left out names its target and system."""
        catalog = load_yaml(ROOT / CATALOG)
        for gpu, request, units, omitted in (
                ("gpu-linux", "systems: [gpu-linux]", {"gpu-linux": ("linux", "linux-x64")}, {}),
                ("gpu-windows", "systems: [gpu-windows]\ntests: none", {"diagnostics/gpu-windows": ("windows", "win-x64")},
                 {"tests/gpu-windows": ("windows", "win-x64")})):
            with self.subTest(gpu=gpu):
                probe = resolve(read_request(f"version: 1\nsource: {{ref: HEAD}}\nrun-type: selected\n{request}"), catalog,
                                FixtureSource())
                with tempfile.TemporaryDirectory() as directory, self.planning(directory):
                    plan.run_plan(probe)
                    written = json.loads(Path(directory, "ci-plan/plan.json").read_text())
                self.assertEqual(written["systems"], [GPU_TARGETS[gpu]])
                for uid, place in units.items():
                    self.assertEqual((written["units"][uid]["system"], written["units"][uid]["target"]), place, uid)
                for name, place in omitted.items():
                    self.assertEqual((written["omitted"][name]["system"], written["omitted"][name]["target"]), place, name)
                self.assertEqual(written["hardware"], {}, "a probe's GPU unit restores its own probe evidence")

    def test_seeded_result_reuse_and_fresh_share_key_changed_scope_does_not(self):
        with tempfile.TemporaryDirectory() as directory:
            reused = self.do_plan(directory, execution="reuse")
            fresh = self.do_plan(directory, execution="fresh")
            changed = self.do_plan(directory, execution="fresh", inputs={"filter": "changed"})
        self.assertEqual(reused["units"]["requirements"]["key"], fresh["units"]["requirements"]["key"])
        self.assertNotEqual(fresh["units"]["requirements"]["key"], changed["units"]["requirements"]["key"])
        pin = FakeActions({9: {"sha": "c" * 40, "attempts": 3}}).pin(9, "report")
        self.assertEqual(reused["restore"], [{"name": "report", "run_id": "9", "unit": "requirements",
                                              "from": {"run": 9, "attempt": 3, "sha": "c" * 40}, **pin}])
        self.assertFalse(reused["units"]["requirements"]["scheduled"])
        self.assertTrue(fresh["units"]["requirements"]["scheduled"])

    def test_the_probe_plan_records_its_run_work_and_restore_origins(self):
        with tempfile.TemporaryDirectory() as directory:
            written = self.do_plan(directory, execution="reuse")
        self.assertEqual((written["run_id"], written["run_attempt"], written["work"], written["mode"], written["stage"]),
                         ("123", "2", {"issue": 410}, "selected", "working"))
        self.assertEqual(written["units"]["requirements"]["hit"]["attempt"], "3")
        # The plan records every restored artifact's origin; the restore job's matrix carries it only for an artifact
        # the catalog marks `origin: true` ("report" is not one), so the others stay exactly as produced.
        pin = FakeActions({9: {"sha": "c" * 40, "attempts": 3}}).pin(9, "report")
        # The restore job's matrix takes the id and digest; the expiry stays in plan.json, and the read asks GitHub again.
        self.assertEqual(json.loads(self.output["restore"]), [{"name": "report", "run_id": "9", "artifact_id": pin["artifact_id"],
                                                                "digest": pin["digest"]}])
        # A probe pins no hardware-tests artifact: its GPU unit restores its own probe-<gpu>-evidence with the others.
        self.assertEqual(written["hardware"], {})


class PullRequestLine(unittest.TestCase):
    """The stage defaults and a pull request description's `CI: +name ...` line."""
    MAC_UNITS = {"macos/osx-arm64", "coverage/osx-arm64", "devsetup-checks/macOS", "rust-gate/osx-arm64"}
    # The units a pull request on working leaves out (not in its stage), each with the system and target plan.json
    # records for it: devsetup-checks/macOS names its system only.
    LEFT_OUT_OF_WORKING = {"macos/osx-arm64": ("macos", "osx-arm64"), "coverage/osx-arm64": ("macos", "osx-arm64"),
                           "devsetup-checks/macOS": ("macos", None), "rust-gate/osx-arm64": ("macos", "osx-arm64"),
                           "macos/osx-x64": ("macos", "osx-x64"), "coverage/osx-x64": ("macos", "osx-x64"),
                           "rust-gate/osx-x64": ("macos", "osx-x64"), "gpu-windows": ("windows", "win-x64")}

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
        self.assertEqual(units("osx-x64"), {"macos/osx-x64", "coverage/osx-x64", "rust-gate/osx-x64"})
        self.assertEqual(units("gpu-windows"), {"gpu-windows", "windows", "coverage/win-x64", "devsetup-checks/Windows",
                                                "rust-gate/win-x64"})
        self.assertEqual(units("gpu-linux"), {"gpu-linux", "linux-media/linux-x64", "linux-media/linux-arm64", "linux",
                                              "target-tests/linux-x64", "coverage/linux-x64", "rust-gate/linux-x64"})
        self.assertEqual(units(), set())

    @contextlib.contextmanager
    def planning(self, **values):
        directory = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, directory)
        env = dict(EVENT="pull_request", GITHUB_REPOSITORY="test/repo", GITHUB_REPOSITORY_ID="1", GITHUB_RUN_ID="123",
                   GITHUB_RUN_ATTEMPT="1", GITHUB_SHA=SHA, GITHUB_WORKFLOW_SHA=SHA,
                   GITHUB_REF="refs/pull/1/merge", BASE_REF="working", MERGE_GROUP_BASE="", PR_BODY="",
                   WORKFLOW=".github/workflows/ci.yml", RUNNER_TEMP=directory,
                   GITHUB_OUTPUT=f"{directory}/output", GITHUB_STEP_SUMMARY=f"{directory}/summary")
        env.update(values)
        with patch.dict(os.environ, env, clear=False), patch.object(plan, "tree_hash", return_value="tree"), \
                patch.object(plan, "Definitions") as definition, patch.object(plan.Lookup, "find") as find, \
                contextlib.redirect_stdout(io.StringIO()), contextlib.chdir(ROOT):
            definition.return_value.side_effect = lambda job: "definition-" + job
            find.side_effect = lambda uid, key, **options: self.hits.get(uid, (None, "no proof"))
            Path(env["GITHUB_OUTPUT"]).write_text("")
            with patch.object(plan.Lookup, "api", side_effect=self.actions or FakeActions.of(self.hits)):
                yield directory

    hits = {}
    actions = None  # the GitHub reads plan.Pins makes: FakeActions.of(self.hits) unless a test sets its own

    def plan(self, **values):
        with self.planning(**values) as directory:
            plan.run_plan()
            self.written = json.loads(Path(directory, "ci-plan/plan.json").read_text())
            self.assertFalse(Path(directory, "ci-probe/plan.json").exists())
            return {name: value if name in ("mode", "stage", "need_version", "gpu_proof_save") else json.loads(value)
                    for name, value in (line.split("=", 1) for line in Path(directory, "output").read_text().splitlines())}

    def test_every_run_keeps_its_plan(self):
        for event in (dict(), dict(EVENT="push", GITHUB_REF="refs/heads/working", BASE_REF=""),
                      dict(EVENT="merge_group", BASE_REF="", MERGE_GROUP_BASE="refs/heads/working")):
            with self.subTest(event=event.get("EVENT", "pull_request")):
                result = self.plan(**event)
                written = self.written
                self.assertEqual((written["run_id"], written["run_attempt"], written["source_sha"], written["mode"],
                                  written["stage"], written["work"]), ("123", "1", SHA, "normal", "working", None))
                self.assertEqual(set(written["units"]), set(result["units"]))
                self.assertEqual(written["omitted"], {uid: {"reason": "not in stage working", "system": system, "target": target}
                                                      for uid, (system, target) in self.LEFT_OUT_OF_WORKING.items()})
                matrix = next(unit["matrix"] for unit in self.catalog if unit["id"] == "target-tests/linux-x64")
                self.assertEqual(written["units"]["target-tests/linux-x64"], {
                    "job": "target-tests", "gate": True, "scheduled": True, "hit": None, "matrix": matrix,
                    "system": "linux", "target": "linux-x64"})
                self.assertIsNone(written["units"]["windows"]["matrix"])
        added = self.plan(PR_BODY="CI: +osx-arm64")
        self.assertEqual(self.written["ci_line"], ["osx-arm64"])
        self.assertNotIn("macos/osx-arm64", self.written["omitted"])
        self.assertIn("macos/osx-arm64", added["units"])

    def test_each_unit_ran_or_reused_records_its_system_and_target(self):
        """An ordinary pull request whose Linux units reused a proof: each unit plan.json holds, ran or reused, carries
        the system and target the run record's jobs are placed with (probe.placed), from its own matrix and job against
        the CI units: linux tests linux-arm64 (coverage/linux-arm64 is its upstream's), a GPU job its GPU target, a check
        leg its matrix os alone, and a unit that names neither none. Nothing is read from a unit's id."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {uid: (hit, "matching passing proof") for uid in
                     ("linux-media/linux-x64", "linux-media/linux-arm64", "linux", "target-tests/linux-x64",
                      "coverage/linux-x64", "coverage/linux-arm64", "rust-gate/linux-arm64", "rust-gate/linux-x64",
                      "devsetup-checks/Linux", "gpu-linux")}
        self.plan()
        units = self.written["units"]
        for uid, (system, target) in {
                "windows": ("windows", "win-x64"), "target-tests/win-arm64": ("windows", "win-arm64"),
                "linux-media/linux-x64": ("linux", "linux-x64"), "linux": ("linux", "linux-arm64"),
                "target-tests/linux-x64": ("linux", "linux-x64"), "coverage/linux-arm64": ("linux", "linux-arm64"),
                "rust-gate/linux-arm64": ("linux", "linux-arm64"), "rust-gate/linux-x64": ("linux", "linux-x64"),
                "rust-gate/win-x64": ("windows", "win-x64"), "rust-gate/win-arm64": ("windows", "win-arm64"),
                "gpu-linux": ("linux", "linux-x64"), "devsetup-checks/Linux": ("linux", None),
                "requirements": (None, None), "types": (None, None)}.items():
            with self.subTest(unit=uid):
                self.assertEqual((units[uid]["system"], units[uid]["target"]), (system, target))
        for uid in self.hits:
            with self.subTest(reused=uid):
                self.assertFalse(units[uid]["scheduled"])
                self.assertEqual(units[uid]["hit"]["run_id"], "77")
        self.assertTrue(units["windows"]["scheduled"])

    def test_a_releasing_push_restores_with_the_proofs_origin(self):
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"rust-gate/linux-arm64": (hit, "matching passing proof")}
        result = self.plan(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF="")
        # An `attempt: true` artifact: the proof's attempt's is pinned, and its base names the copy this run uploads.
        pin = FakeActions.of(self.hits).pin(77, "evidence-rust-linux-arm64-2")
        self.assertIn({"name": "evidence-rust-linux-arm64-2", "run_id": "77", "artifact_id": pin["artifact_id"],
                       "digest": pin["digest"], "base": "evidence-rust-linux-arm64",
                       "origin_run": 77, "origin_attempt": 2, "origin_sha": "d" * 40}, result["restore"])
        self.assertIn({"name": "evidence-rust-linux-arm64-2", "run_id": "77", "unit": "rust-gate/linux-arm64",
                       "base": "evidence-rust-linux-arm64",
                       "from": {"run": 77, "attempt": 2, "sha": "d" * 40}, **pin}, self.written["restore"])
        self.assertEqual(len(result["restore"]), len(self.written["restore"]))
        # The Linux media artifacts are checked file by file against their checksum list, so none gets an origin.json.
        media = {"run_id": "78", "attempt": "1", "sha": "e" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"linux-media/linux-x64": (media, "matching passing proof")}
        for entry in self.plan(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF="")["restore"]:
            self.assertFalse({"origin_run", "origin_attempt", "origin_sha", "base"} & set(entry), entry["name"])

    def test_a_proven_test_leg_restores_what_the_ledger_reads_on_every_run_but_a_probe(self):
        """A proven leg skips its tests and evidence upload: its evidence artifact (catalogs and results; a Rust gate leg's
        test lists, monikers report and results) is restored with its origin on pull requests, pushes and merge groups,
        not only on releasing runs."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        ledger_read = {unit["id"]: [a["name"] for a in unit.get("artifacts", []) if a.get("ledger")] for unit in self.catalog}
        self.assertEqual(sorted(name for names in ledger_read.values() for name in names), [
            "evidence-linux", "evidence-linux-x64", "evidence-macos-osx-arm64", "evidence-macos-osx-x64",
            "evidence-rust-linux-arm64", "evidence-rust-linux-x64", "evidence-rust-osx-arm64", "evidence-rust-osx-x64",
            "evidence-rust-win-arm64", "evidence-rust-win-x64", "evidence-win-arm64", "evidence-windows"],
            "the six .NET test legs and the six Rust gate legs, and nothing else")
        # Each proof records the evidence it uploaded, as its attempt uploaded it (`attempt: true`: <name>-<attempt>);
        # a signing unit that runs on a push restores only that.
        self.hits = {uid: ({**hit, "artifacts": [f"{name}-2" for name in names]}, "matching passing proof")
                     for uid, names in ledger_read.items() if names}
        for event in (dict(), dict(EVENT="push", GITHUB_REF="refs/heads/working", BASE_REF=""),
                      dict(EVENT="merge_group", BASE_REF="", MERGE_GROUP_BASE="refs/heads/working")):
            with self.subTest(event=event.get("EVENT", "pull_request")):
                restore = [entry for entry in self.plan(**event)["restore"] if entry["name"].startswith("evidence-")]
                self.assertEqual(sorted((entry["base"], entry["name"]) for entry in restore), [
                    ("evidence-linux", "evidence-linux-2"), ("evidence-linux-x64", "evidence-linux-x64-2"),
                    ("evidence-rust-linux-arm64", "evidence-rust-linux-arm64-2"),
                    ("evidence-rust-linux-x64", "evidence-rust-linux-x64-2"),
                    ("evidence-rust-win-arm64", "evidence-rust-win-arm64-2"),
                    ("evidence-rust-win-x64", "evidence-rust-win-x64-2"),
                    ("evidence-win-arm64", "evidence-win-arm64-2"), ("evidence-windows", "evidence-windows-2")],
                    "a working run's four .NET test legs and four Rust gate legs (no Mac), all proven: eight evidence "
                    "restores, each the proof's attempt's (the coverage legs' inputs are restored for them as before)")
                for entry in restore:
                    self.assertEqual((entry["origin_run"], entry["origin_attempt"], entry["origin_sha"]),
                                     (77, 2, "d" * 40), entry["name"])
                # Evidence is `attempt: true` too, but only a GPU unit's hardware results are read in place.
                self.assertEqual(self.written["hardware"], {})
        self.hits = {"windows": (hit, "matching passing proof")}
        self.assertEqual([entry["name"] for entry in self.plan()["restore"] if entry["name"].startswith("evidence-")],
                         ["evidence-windows-2"], "a leg that ran here uploads its own; only the proven one is restored")

    def restored_by_unit(self):
        found = {}
        for entry in self.written["restore"]:
            found.setdefault(entry["unit"], []).append(entry["name"])
        return found

    def test_a_unit_that_runs_here_never_also_restores_its_release_artifacts(self):
        """docs/feature-release-tracking-spec.html: "In plan.py, a unit that is scheduled in this run never also restores
        its for: release artifacts." A signing unit runs on a releasing push with its tests proven and uploads its own
        recording (two uploads named diagnostics-macos reached one run) and its install layout; what its proven tests
        skip, which is what its proof recorded (ci.yml saves it only when the tests ran), is still restored: its evidence
        (the ledger's and the release's only copy) and its coverage for a coverage leg that runs here."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        # As each proof records them: the evidence as its attempt (2) uploaded it, <name>-<attempt> (`attempt: true`).
        recorded = {"macos/osx-arm64": ["coverage-osx-arm64", "evidence-macos-osx-arm64-2"],
                    "windows": ["coverage-win-x64", "evidence-windows-2"], "linux": ["coverage-linux-arm64", "evidence-linux-2"]}
        self.hits = {uid: ({**hit, "artifacts": recorded.get(uid, [])}, "matching passing proof")
                     for uid in ("macos/osx-arm64", "windows", "linux", "target-tests/linux-x64", "gpu-linux")}
        self.output_restore = self.plan(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF="")["restore"]
        restored = self.restored_by_unit()
        for uid, names in recorded.items():
            self.assertTrue(self.written["units"][uid]["scheduled"], uid)
            self.assertEqual(sorted(restored[uid]), names, uid)
        # gpu-windows and gpu-linux run here; the windows and linux jobs upload the layouts they read themselves.
        self.assertTrue(self.written["units"]["gpu-windows"]["scheduled"])
        # A proven unit that does not run here still brings its release artifacts: the recording, its hardware run's
        # results (uploaded as hardware-tests-<rid>-<attempt>: the proof's attempt's, with its origin) and the evidence.
        self.assertEqual(restored["gpu-linux"], ["diagnostics-linux", "hardware-tests-linux-x64-2"])
        hardware = next(entry for entry in self.output_restore if entry["name"] == "hardware-tests-linux-x64-2")
        self.assertEqual((hardware["origin_run"], hardware["origin_attempt"], hardware["origin_sha"]), (77, 2, "d" * 40))
        # The restore job uploads its copy as <base>-<this attempt> (.github/actions/ci-proof-restore upload-name).
        self.assertEqual(hardware["base"], "hardware-tests-linux-x64")
        self.assertEqual(hardware["artifact_id"], FakeActions.of(self.hits).pin(77, "hardware-tests-linux-x64-2")["artifact_id"])
        self.assertIn("evidence-linux-x64-2", restored["target-tests/linux-x64"])
        kinds = {artifact["name"]: artifact for unit in self.catalog for artifact in unit.get("artifacts", [])}
        for entry in self.written["restore"]:
            if self.written["units"][entry["unit"]]["scheduled"]:
                artifact = kinds[entry.get("base", entry["name"])]
                self.assertTrue(artifact["for"] != "release" or artifact.get("ledger"), entry)

    def test_a_reused_gpu_unit_s_hardware_results_are_pinned_on_every_run_and_restored_only_for_a_release(self):
        """Each reused GPU unit's hardware run's results, hardware-tests-<rid>-<attempt> from its proof's own attempt,
        are pinned for the ledger and record jobs to read in place (.github/actions/ci-proof-read) on an ordinary run as
        on a releasing one; only a releasing run also restores them, as the release reads them. The proof here was saved
        before a proof recorded the name of its hardware results (artifacts []), so the name falls back to its own
        attempt's, and so does the origin."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"gpu-linux": (hit, "matching passing proof")}
        pin = FakeActions.of(self.hits).pin(77, "hardware-tests-linux-x64-2")
        expected = {"gpu-linux": {"name": "hardware-tests-linux-x64-2", "run_id": "77", "origin_run": 77,
                                  "origin_attempt": 2, "origin_sha": "d" * 40, **pin}}
        for event, restores in ((dict(), False), (dict(EVENT="push", GITHUB_REF="refs/heads/working", BASE_REF=""), False),
                                (dict(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF=""), True)):
            with self.subTest(event=event.get("GITHUB_REF", "pull_request")):
                result = self.plan(**event)
                self.assertFalse(self.written["units"]["gpu-linux"]["scheduled"])
                self.assertEqual(result["hardware"], expected)
                self.assertEqual(self.written["hardware"], expected)
                self.assertEqual("hardware-tests-linux-x64-2" in self.restored_by_unit().get("gpu-linux", []), restores)

    def test_a_gpu_proof_saved_in_a_later_attempt_pins_the_upload_its_manifest_records(self):
        """gpu-linux passed in attempt 1 of run 77 and uploaded hardware-tests-linux-x64-1; gpu-proof-save failed there and
        reran alone in attempt 2, so the proof says attempt 2 and records hardware-tests-linux-x64-1 (ci-proof-save
        attempt-artifacts). The plan pins that upload, made in attempt 1's window, and names attempt 1 as its origin in
        the hardware pin and in the release's restore (origin.json): the file's own run block names attempt 1. The same
        name dated in attempt 2's window is not that upload: no pin, so no proof, and the unit runs here."""
        name = "hardware-tests-linux-x64-1"
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": [name]}
        self.hits = {"gpu-linux": (hit, "matching passing proof")}
        releasing = dict(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF="")
        made = FakeActions.made(77, name, 1)
        self.actions = FakeActions.of(self.hits, artifacts={(77, name): [made]})
        result = self.plan(**releasing)
        pin = {"artifact_id": made["id"], "digest": made["digest"], "expires_at": made["expires_at"]}
        self.assertEqual(result["hardware"], {"gpu-linux": {"name": name, "run_id": "77", "origin_run": 77,
                                                            "origin_attempt": 1, "origin_sha": "d" * 40, **pin}})
        restored = next(entry for entry in self.written["restore"] if entry["name"] == name)
        self.assertEqual((restored["unit"], restored["from"], restored["base"], restored["artifact_id"]),
                         ("gpu-linux", {"run": 77, "attempt": 1, "sha": "d" * 40}, "hardware-tests-linux-x64", made["id"]))
        leg = next(entry for entry in result["restore"] if entry["name"] == name)
        self.assertEqual((leg["artifact_id"], leg["origin_run"], leg["origin_attempt"]), (made["id"], 77, 1))
        self.assertNotIn("hardware-tests-linux-x64-2", [entry["name"] for entry in result["restore"]])

        self.actions = FakeActions.of(self.hits, artifacts={(77, name): [FakeActions.made(77, name, 2)]})
        result = self.plan(**releasing)
        self.assertNotIn("gpu-linux", result["proven"])
        self.assertEqual(result["hardware"], {})
        self.assertEqual((self.written["units"]["gpu-linux"]["scheduled"], self.written["units"]["gpu-linux"]["hit"]),
                         (True, None))
        self.assertNotIn("gpu-linux", self.restored_by_unit())

    def test_hardware_results_that_cannot_be_pinned_are_no_proof_as_for_any_unit(self):
        """The same handling as any other unit's artifact that cannot be pinned (test_a_proof_whose_artifact_cannot_be_
        pinned_is_no_proof): the proof is a miss and the GPU unit runs here, as on any miss, within the units the run
        already considers. A GPU unit outside them (gpu-windows on working) is never added."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"gpu-linux": (hit, "matching passing proof"), "gpu-windows": (hit, "matching passing proof")}
        name = "hardware-tests-linux-x64-2"
        for why, listed in (("expired", [FakeActions.made(77, name, 2, expires_at="2026-01-01T00:00:00Z")]),
                            ("no expiry", [FakeActions.made(77, name, 2, expires_at=None)]),
                            ("none uploaded", [])):
            with self.subTest(why=why):
                self.actions = FakeActions.of(self.hits, artifacts={(77, name): listed})
                result = self.plan()
                self.assertNotIn("gpu-linux", result["proven"])
                self.assertEqual((self.written["units"]["gpu-linux"]["scheduled"], self.written["units"]["gpu-linux"]["hit"]),
                                 (True, None))
                self.assertEqual(result["hardware"], {})
                self.assertNotIn("gpu-linux", self.restored_by_unit())
                self.assertNotIn("gpu-windows", self.written["units"])

    def test_a_gpu_unit_that_runs_here_is_not_pinned(self):
        """Its readers take this run's own upload (eng/ci-record.py hardware_sources)."""
        self.hits = {}
        self.assertEqual(self.plan(PR_BODY="CI: +gpu-windows")["hardware"], {})
        self.assertTrue(self.written["units"]["gpu-windows"]["scheduled"])
        self.assertEqual(self.written["hardware"], {})

    def test_each_restore_names_the_artifact_its_proofs_own_attempt_made(self):
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"windows": (hit, "matching passing proof")}
        name = "evidence-windows-2"  # `attempt: true`: the proof's attempt's name, and only that attempt's artifact
        made = FakeActions.made(77, name, 2)
        self.actions = FakeActions({77: {"sha": "d" * 40, "attempts": 3, "made_in": 2}}, artifacts={(77, name): [
            FakeActions.made(77, name, 1, id=1), made, FakeActions.made(77, name, 3, id=3),
            FakeActions.made(77, name, 2, id=4, expired=True), FakeActions.made(77, name, 2, id=5, workflow_run={"id": 78})]})
        result = self.plan()
        entry = next(entry for entry in result["restore"] if entry["name"] == name)
        self.assertEqual((entry["artifact_id"], entry["digest"]), (made["id"], made["digest"]))
        self.assertEqual(next(entry for entry in self.written["restore"] if entry["name"] == name)["artifact_id"], made["id"])

    def test_a_proof_whose_artifact_cannot_be_pinned_is_no_proof(self):
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"windows": (hit, "matching passing proof")}
        name = "evidence-windows-2"  # `attempt: true`: pinned as the proof's attempt's
        refused = {
            "no artifact": FakeActions.of(self.hits, artifacts={(77, name): []}),
            "two in the attempt": FakeActions.of(self.hits, artifacts={(77, name): [
                FakeActions.made(77, name, 2, id=1), FakeActions.made(77, name, 2, id=2)]}),
            "no digest": FakeActions.of(self.hits, artifacts={(77, name): [
                FakeActions.made(77, name, 2, digest=None)]}),
            "expired": FakeActions.of(self.hits, artifacts={(77, name): [
                FakeActions.made(77, name, 2, expires_at="2026-01-01T00:00:00Z")]}),
            "no expiry": FakeActions.of(self.hits, artifacts={(77, name): [
                FakeActions.made(77, name, 2, expires_at=None)]}),
            "another commit": FakeActions({77: {"sha": "e" * 40, "attempts": 2}}),
            "no such attempt": FakeActions({77: {"sha": "d" * 40, "attempts": 1}}),
            "run unreadable": FakeActions({}),
        }
        for why, actions in refused.items():
            with self.subTest(why=why):
                self.actions = actions
                result = self.plan()
                self.assertNotIn("windows", result["proven"])
                self.assertEqual((self.written["units"]["windows"]["scheduled"], self.written["units"]["windows"]["hit"]),
                                 (True, None))
                self.assertNotIn("windows", self.restored_by_unit())
        # A pull request run built a merge commit GitHub made and no run record holds: its run and attempt are checked.
        self.actions = FakeActions({77: {"sha": "e" * 40, "attempts": 2, "event": "pull_request"}})
        self.assertIn("windows", self.plan()["proven"])
        self.assertIn(name, self.restored_by_unit()["windows"])

    def test_every_matrix_leg_is_scalar_values_and_the_plan_keeps_each_jobs_legs(self):
        """GitHub names a leg `<job> (<values>)` and does not document how it shows an object, so every value the plan
        gives a matrix is a string or a number; plan.json keeps each job's legs exactly as the workflow receives them."""
        hit = {"run_id": "77", "attempt": "2", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {uid: (hit, "matching passing proof")
                     for uid in ("macos/osx-arm64", "windows", "target-tests/linux-x64", "gpu-linux", "rust-gate/linux-arm64")}
        for event in (dict(), dict(EVENT="push", GITHUB_REF="refs/heads/main", BASE_REF="")):
            with self.subTest(event=event.get("EVENT", "pull_request")):
                result = self.plan(**event)
                legs = {**result["matrices"], "restore": result["restore"]}
                self.assertTrue(result["restore"])
                self.assertEqual(self.written["legs"], legs)
                for job, values in legs.items():
                    for leg in values:
                        for value in leg.values():
                            self.assertTrue(isinstance(value, (str, int)) and not isinstance(value, bool), (job, leg))

    def test_restored_artifacts_leave_the_ci_line_in_the_plan(self):
        hit = {"run_id": "77", "attempt": "1", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {"linux": (hit, "matching passing proof")}
        result = self.plan(PR_BODY="CI: +osx-arm64")
        self.assertTrue(result["restore"], "the reused linux unit restores the artifacts its consumers need")
        self.assertEqual(self.written["ci_line"], ["osx-arm64"])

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

    def test_rust_requires_a_separate_native_proof_for_every_target_in_the_stage(self):
        runners = {rid: runner for choices in CHECK_RUNNERS.values() for rid, runner in choices}
        for stage in ("working", "fast", "dev", "main"):
            with self.subTest(stage=stage):
                result = self.plan(BASE_REF=stage)
                expected = {rid for rid in SYSTEMS if stage != "working" or not rid.startswith("osx-")}
                matrix = result["matrices"]["rust-gate"]
                self.assertCountEqual([leg["rid"] for leg in matrix], expected)
                self.assertEqual({leg["rid"]: leg["runner"] for leg in matrix},
                                 {rid: runners[rid] for rid in expected})
                keys = set()
                for rid in expected:
                    uid = f"rust-gate/{rid}"
                    self.assertTrue(result["units"][uid]["gate"])
                    keys.add(result["keys"][uid])
                self.assertEqual(len(keys), len(expected))

    def test_release_restores_only_the_rust_targets_with_reusable_proofs(self):
        hit = {"run_id": "987", "attempt": "1", "sha": "d" * 40, "result": "success", "outputs": {}, "artifacts": []}
        self.hits = {uid: (hit, "matched") for uid in ("rust-gate/osx-arm64", "rust-gate/win-arm64", "rust-gate/linux-x64")}
        result = self.plan(EVENT="push", GITHUB_REF="refs/heads/fast", BASE_REF="")
        self.assertEqual({leg["rid"] for leg in result["matrices"]["rust-gate"]}, {"osx-x64", "win-x64", "linux-arm64"})
        self.assertCountEqual([(entry["name"], entry["run_id"], entry["origin_run"]) for entry in result["restore"]],
                              [(f"evidence-rust-{rid}-1", "987", 987) for rid in ("osx-arm64", "win-arm64", "linux-x64")],
                              "each the proof's attempt's upload (`attempt: true`)")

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

    def test_a_key_holds_what_its_job_s_actions_import_from_outside_their_folders(self):
        """The files a job's actions run or import from outside their own folders, named in the unit's `paths:`
        (.github/ci-units.yml), are in its key. A change to the proof lookup that ci-test-reuse restores a test project's
        results through (proofs.py) changes the key of each unit whose job uses ci-test-reuse, and of the units
        downstream of those; a change to a script install-pinned-rust runs through eng/devsetup.sh changes the key of each
        unit whose job uses install-pinned-rust and whose source is narrowed to a folder (the Rust gate legs: every other
        unit's source holds eng/ already). A file no unit names changes no key."""
        real = plan.obj

        def changed_keys(path):
            with patch.object(plan, "obj", side_effect=lambda name: "changed" if name == path else real(name)):
                after = self.plan()["keys"]
            return {uid for uid, key in after.items() if key != before[uid]}

        def users(action, narrowed=False):
            """The units whose job uses the action (only those with a `source:` folder when `narrowed`), with every
            unit downstream of them."""
            workflow = load_yaml(str(ROOT / ".github/workflows/ci.yml"))
            jobs = {job for job, block in workflow["jobs"].items() for step in block.get("steps") or []
                    if step.get("uses") == f"./.github/actions/{action}"}
            found = {unit["id"] for unit in self.catalog if unit["job"] in jobs and (not narrowed or "source" in unit)}
            while grown := {unit["id"] for unit in self.catalog if found & set(unit.get("upstream", []))} - found:
                found |= grown
            return found

        with patch.object(plan, "obj", side_effect=real):
            before = self.plan()["keys"]
        test_legs = users("ci-test-reuse")
        self.assertTrue({"macos/osx-arm64", "windows", "linux", "target-tests/linux-x64", "coverage/win-x64"} <= test_legs)
        self.assertEqual(changed_keys(".github/actions/ci-proof-plan/proofs.py"), test_legs)
        rust_legs = users("install-pinned-rust", narrowed=True)
        self.assertEqual(rust_legs, {unit["id"] for unit in self.catalog if unit["job"] == "rust-gate"})
        for path in ("eng/install-cargo-tool.sh", "eng/download-pinned.sh"):
            with self.subTest(path=path):
                self.assertEqual(changed_keys(path), rust_legs)
        self.assertEqual(changed_keys("eng/unrelated.sh"), set())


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
        return self.outcome_of(units, needs, names)

    def outcome_of(self, units, needs, names):
        """(exit code, probe-outcome.json) of outcome.py in attempt 2 of run 1, whose artifacts are `names`."""
        listing = json.dumps([{"artifacts": [{"name": name, "id": index, "expired": False} for index, name in enumerate(names)]}])
        with tempfile.TemporaryDirectory() as directory, patch.dict(os.environ, {
            "PROBE_UNITS": json.dumps(units), "PROBE_NEEDS": json.dumps(needs), "GITHUB_REPOSITORY": "test/repo",
            "GITHUB_RUN_ID": "1", "GITHUB_RUN_ATTEMPT": "2", "GITHUB_SHA": SHA, "GITHUB_WORKFLOW_SHA": SHA,
            "RUNNER_TEMP": directory,
            "GITHUB_STEP_SUMMARY": f"{directory}/summary",
        }), patch.object(outcome, "run", side_effect=lambda *args, **_: self.answer(args, listing)), \
                contextlib.redirect_stdout(io.StringIO()):
            code = outcome.main()
            return code, json.loads(Path(directory, "probe-outcome.json").read_text())

    plan = {"work": {"issue": 410}}

    def answer(self, args, listing):
        # gh api lists this run's artifacts; gh run download fetches its probe-request (plan.json), when it exists.
        if args[:3] == ("gh", "run", "download"):
            if self.plan is None:
                raise subprocess.CalledProcessError(1, args)
            Path(args[-1], "plan.json").write_text(json.dumps(self.plan))
            return ""
        return listing

    def test_the_requested_work_is_kept_with_the_outcome(self):
        self.assertEqual(self.check("success", gpu_passed="true", diagnostics_passed="true")[1]["work"], {"issue": 410})
        self.plan = {"work": None}
        self.assertIsNone(self.check("success", gpu_passed="true", diagnostics_passed="true")[1]["work"])
        self.plan = None
        code, result = self.check("success", gpu_passed="true", diagnostics_passed="true")
        self.assertEqual(result["work"], "unavailable")
        self.assertEqual(code, 0, result["failures"])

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


    def test_an_attempt_artifact_is_the_newest_upload_up_to_this_attempt(self):
        """A test leg's evidence is uploaded as <name>-<attempt> (attempt_artifacts): attempt 2 takes evidence-linux-x64-1
        from a leg it did not rerun, never attempt 3's, and with no upload of its own the bare name does not count."""
        needs = {name: {"result": "skipped", "outputs": {}} for name in ("windows-start", "windows-stop", "linux-start", "linux-stop")}
        needs.update({"version": {"result": "success", "outputs": {}}, "target-tests": {"result": "success", "outputs": {}}})
        units = {"target-tests/linux-x64": {"job": "target-tests", "key": "e" * 64, "hit": None, "selection": "selected",
                                            "artifacts": ["evidence-linux-x64"], "attempt_artifacts": ["evidence-linux-x64"]}}
        code, result = self.outcome_of(units, needs, ["evidence-linux-x64-1", "evidence-linux-x64-3"])
        self.assertEqual(code, 0, result["failures"])
        self.assertEqual(list(result["units"]["target-tests/linux-x64"]["artifacts"]), ["evidence-linux-x64-1"])
        code, result = self.outcome_of(units, needs, ["evidence-linux-x64", "evidence-linux-x64-3"])
        self.assertEqual(code, 1)
        self.assertIn("target-tests/linux-x64: success; missing evidence-linux-x64-<attempt>", result["failures"])


class ProofLookup(unittest.TestCase):
    def do_lookup(self, *, head_sha=SHA, present=None, **changes):
        expected = dict(unit="requirements", key=KEY, result="success", run_id="9", run_attempt="2", sha=SHA,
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

    def test_a_hit_carries_the_proofs_run_attempt_and_commit(self):
        hit = self.do_lookup()
        self.assertEqual((hit["run_id"], hit["attempt"], hit["sha"]), ("9", "2", SHA))
        self.assertEqual(origin(hit), {"run": 9, "attempt": 2, "sha": SHA})
        # A manifest written before run_attempt was recorded has no attempt.
        self.assertEqual(origin(self.do_lookup(run_attempt=None)), {"run": 9, "attempt": None, "sha": SHA})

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


class ProofSave(unittest.TestCase):
    """The name a proof records for each `attempt: true` artifact (.github/actions/ci-proof-save attempt-artifacts, which
    runs eng/ci-record.py newest --run on each, with --this-attempt unless the save asks for earlier attempts): this
    attempt's upload of it, or, only where the save asks for earlier attempts (gpu-proof-save), the newest upload the run
    holds; never a name derived from the saving job's attempt that the run does not hold."""

    @classmethod
    def setUpClass(cls):
        spec = importlib.util.spec_from_file_location("ci_record", ROOT / "eng/ci-record.py")
        cls.record = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(cls.record)

    def save(self, held, name, attempt=2, earlier=False, reads=1):
        """(exit code, the recorded name, stderr) of the save's call for `name` in that attempt of run 1, whose live
        artifacts are `held` (None: GitHub did not answer), or each read's answer in turn when `held` is a list: with
        --this-attempt unless `earlier`. It reads them `reads` times, pausing THIS_ATTEMPT_PAUSE seconds before each
        read after the first."""
        answers = {"side_effect": held} if isinstance(held, list) else {"return_value": held}
        with patch.dict(os.environ, {"GITHUB_REPOSITORY": "test/repo"}), \
                patch.object(self.record, "live_artifacts", **answers) as listed, \
                patch.object(self.record.time, "sleep") as paused, \
                contextlib.redirect_stdout(io.StringIO()) as out, contextlib.redirect_stderr(io.StringIO()) as err:
            code = self.record.main(["newest", "--run", "1", "--prefix", name, "--attempt", str(attempt),
                                     *([] if earlier else ["--this-attempt"])])
            self.assertEqual(listed.call_args_list, [call("test/repo", "1", self.record.gh_api)] * reads)
            self.assertEqual(paused.call_args_list, [call(self.record.THIS_ATTEMPT_PAUSE)] * (reads - 1))
            return code, out.getvalue().strip(), err.getvalue()

    def test_a_save_asking_for_earlier_attempts_records_the_upload_of_the_attempt_that_made_it(self):
        """gpu-linux uploaded hardware-tests-linux-x64-1 in attempt 1; gpu-proof-save reran alone in attempt 2. Attempt
        3's upload is never this attempt's, and the bare name is no upload of an `attempt: true` artifact."""
        held = {"hardware-tests-linux-x64-1", "hardware-tests-linux-x64-3", "hardware-tests-linux-x64",
                "evidence-linux-x64-1", "evidence-linux-x64-2"}
        self.assertEqual(self.save(held, "hardware-tests-linux-x64", earlier=True), (0, "hardware-tests-linux-x64-1", ""))
        self.assertEqual(self.save(held, "evidence-linux-x64", earlier=True), (0, "evidence-linux-x64-2", ""))

    def test_a_save_in_the_attempt_that_uploaded_records_its_own_attempt(self):
        for earlier in (False, True):
            with self.subTest(earlier=earlier):
                self.assertEqual(self.save({"evidence-windows-1", "evidence-windows-2"}, "evidence-windows",
                                           earlier=earlier), (0, "evidence-windows-2", ""))

    def test_by_default_an_upload_missing_from_this_attempt_fails_the_save_and_names_it(self):
        """The evidence upload only warns when it has no files, so attempt 2's job may have uploaded nothing: its proof
        never points at attempt 1's evidence, which may be a failed attempt's."""
        held = {"evidence-linux-x64-1", "evidence-linux-x64-3", "evidence-linux-x64", "hardware-tests-linux-x64-2"}
        reads = self.record.THIS_ATTEMPT_READS
        code, recorded, err = self.save(held, "evidence-linux-x64", reads=reads)
        self.assertEqual((code, recorded), (1, ""))
        self.assertIn("run 1 holds no evidence-linux-x64-2 uploaded by attempt 2 (its artifacts read "
                      f"{reads} times, {self.record.THIS_ATTEMPT_PAUSE} s apart)", err)
        self.assertEqual(self.save(held, "hardware-tests-linux-x64"), (0, "hardware-tests-linux-x64-2", ""))

    def test_this_attempt_s_upload_listed_late_is_recorded_once_github_lists_it(self):
        """Run 52322807547: evidence-linux-1 finalized 0.8 s before the save read the run's artifacts without it. The
        save reads them again while that one upload is missing, and records it once it is listed; an earlier attempt's
        upload or the bare name never stands in for it."""
        late = {"evidence-linux-1", "evidence-linux", "coverage-linux-arm64"}
        answers = [late - {"evidence-linux-1"}, late - {"evidence-linux-1"}, late]
        self.assertEqual(self.save(answers, "evidence-linux", attempt=1, reads=3), (0, "evidence-linux-1", ""))
        older = [{"evidence-linux-1", "evidence-linux"}] * 2 + [{"evidence-linux-1", "evidence-linux-2"}]
        self.assertEqual(self.save(older, "evidence-linux", reads=3), (0, "evidence-linux-2", ""))

    def test_a_read_github_does_not_answer_while_waiting_fails_the_save(self):
        code, recorded, err = self.save([{"evidence-linux-1"}, None], "evidence-linux", reads=2)
        self.assertEqual((code, recorded), (1, ""))
        self.assertIn("the artifacts of run 1 could not be read", err)

    def test_only_this_attempt_s_save_reads_the_artifacts_again(self):
        """A save asking for earlier attempts takes the newest upload the run holds on the first read; it waits for
        no particular one."""
        code, recorded, err = self.save({"hardware-tests-linux-x64"}, "hardware-tests-linux-x64", earlier=True)
        self.assertEqual((code, recorded), (1, ""))
        self.assertIn("run 1 holds no hardware-tests-linux-x64-<attempt> up to attempt 2", err)

    def test_an_upload_the_run_does_not_hold_fails_a_save_asking_for_earlier_attempts(self):
        code, recorded, err = self.save({"hardware-tests-linux-x64", "hardware-tests-linux-x64-3", "evidence-linux-x64-2"},
                                        "hardware-tests-linux-x64", earlier=True)
        self.assertEqual((code, recorded), (1, ""))
        self.assertIn("run 1 holds no hardware-tests-linux-x64-<attempt> up to attempt 2", err)

    def test_a_run_whose_artifacts_cannot_be_read_fails_the_save(self):
        for earlier in (False, True):
            with self.subTest(earlier=earlier):
                code, recorded, err = self.save(None, "evidence-linux-x64", earlier=earlier)
                self.assertEqual((code, recorded), (1, ""))
                self.assertIn("the artifacts of run 1 could not be read", err)

    def test_only_gpu_proof_save_asks_for_earlier_attempts(self):
        """Every other save requires its own attempt's upload: the earlier-attempt fallback is gpu-proof-save's alone."""
        workflow = load_yaml(str(ROOT / ".github/workflows/ci.yml"))
        asking = sorted({job for job, block in workflow["jobs"].items() for step in block.get("steps") or []
                         if (step.get("with") or {}).get("earlier-attempts") not in (None, False, "false")})
        self.assertEqual(asking, ["gpu-proof-save"])


class TestReuse(unittest.TestCase):
    """ci-test-reuse/reuse.py: a reused test project's restored results carry origin.json."""

    def test_restored_results_name_the_run_attempt_and_commit_that_produced_them(self):
        with tempfile.TemporaryDirectory() as directory:
            work = Path(directory)
            projects = ("Denice.Analyzers.Tests", "Denice.Tests", "Denice.Engine.Tests")
            (work / "Denice.slnx").write_text("<Solution>" + "".join(
                f'<Project Path="tests/{name}/{name}.csproj" />' for name in projects) + "</Solution>")
            (work / "outputs.json").write_text(json.dumps({name: name for name in projects}))
            proof = work / "proof"
            (proof / "files").mkdir(parents=True)
            (proof / "files" / "results.trx").write_text("<TestRun />")
            hit = {"run_id": "9", "attempt": "2", "sha": SHA, "result": "success", "outputs": {}, "artifacts": [],
                   "dir": str(proof)}
            env = dict(UNIT="windows", JOB="windows", RID="win-x64", FILTER="", MATRIX="null", OUTPUTS=str(work / "outputs.json"),
                       TEST_INPUTS=json.dumps({"support": "s", "definitions": {"windows": "d"}}), RUNNER_TEMP=directory,
                       GITHUB_OUTPUT=str(work / "output"), GITHUB_STEP_SUMMARY=str(work / "summary"),
                       WORKFLOW=".github/workflows/ci.yml", GITHUB_WORKSPACE=str(ROOT), GITHUB_REPOSITORY="test/repo",
                       GITHUB_REPOSITORY_ID="1", GITHUB_RUN_ID="123")
            found = lambda uid, key, **options: (hit, "matching passing proof") if uid.endswith("/Denice.Engine.Tests") else (None, "no proof")
            with patch.dict(os.environ, env), patch.object(Lookup, "find", side_effect=found), \
                    contextlib.chdir(directory), contextlib.redirect_stdout(io.StringIO()):
                runpy.run_path(str(ROOT / ".github/actions/ci-test-reuse/reuse.py"))
            restored = work / "TestResults/win-x64/Denice.Engine.Tests"
            self.assertEqual(json.loads((restored / "origin.json").read_text()), {"run": 9, "attempt": 2, "sha": SHA})
            self.assertTrue((restored / "results.trx").is_file())
            self.assertFalse((work / "TestResults/win-x64/Denice.Tests").exists())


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

    def rerun(self, attempts, dry_run=False):
        """Runs the tool on run 9 with gh run view answering from attempts in turn; returns its gh run rerun calls."""
        views = iter(attempts)
        reruns = []

        def gh(*args):
            if args[:3] == ("gh", "run", "view"):
                return json.dumps(next(views))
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

    def test_refuses_a_running_run_or_one_with_nothing_failed(self):
        for shape, message in ((self.attempt(ci_job(1, "macos", "failure"), status="in_progress"), "in_progress"),
                               (self.attempt(ci_job(1, "macos", "success")), "no failed"),
                               (self.attempt(ci_job(2, "gpu-windows / windows", "failure")), "one windows-start")):
            with self.subTest(message), self.assertRaisesRegex(RequestError, message):
                self.rerun([shape])


class ReleaseWorkflow(unittest.TestCase):
    """ci.yml's release job, its steps run or read as CI runs them."""
    # Every kind an evidence-<build>-<attempt> artifact can hold, at its path in the artifact, and whether evidence.zip
    # takes it: revision 118, "Raw TRX stays in evidence.zip as now", and the origin.json a restored artifact carries at
    # its root (ci-proof-restore) and a reused test project beside its results (ci-test-reuse).
    KINDS = {
        "TestResults/{rid}/Denice.Tests/{build}.trx": True,
        "TestResults/{rid}/Denice.Tests/{build}.real-time.trx": True,
        "TestResults/{rid}/Denice.Tests/origin.json": True,
        "evidence/unstable-reruns/{build}/1/Denice.Tests/{build}.trx": True,
        "origin.json": True,
        "TestResults/{rid}/Denice.Tests/diag/vstest.log": False,
        "TestResults/{rid}/Denice.Tests/diag/vstest.host.20261219.log": False,
        "TestResults/{rid}/Denice.Tests/diag/vstest.datacollector.20261219.log": False,
        "TestResults/{rid}/Denice.Tests/0f8fad5b/coverage.cobertura.xml": False,
        "TestResults/{rid}/Denice.Tests/crash.dmp": False,
        "TestResults/{rid}/Denice.Tests/Sequence_0f8fad5b.xml": False,
        "evidence/{build}-build.binlog": False,
        "evidence/rust-coverage-{rid}.lcov": False,
        "evidence/graphics-{rid}.txt": False,
        "evidence/gpu-tests-discovered-{rid}.txt": False,
        "evidence/startup-times-{rid}.txt": False,
        "evidence/apt-browser-test-host.txt": False,
        "evidence/pactl-info.txt": False,
        "evidence/pulseaudio.log": False,
        "evidence/xvfb.log": False,
        "evidence/unstable-reruns/{build}.json": False,
        "evidence/unstable-reruns/{build}.real-time.json": False,
        "evidence/tests-{rid}.json": False,
        "evidence/test-catalogs/Denice.Tests.json": False,
        "evidence/loader-e2e/build.log": False,
        "evidence/loader-e2e/run.err": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/software-browser/execution.log": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/software-browser-audio/audio-left.f32": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/software-browser-audio/audio-packets.csv": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/desktop-recovery/hang-sample.txt": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/desktop-recovery/hang-sample-status.txt": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/TestArtifacts/desktop-recovery-audio/recovery.mp4": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/software-fixture-output/browser/.config/chromium.log": False,
        "tests/Denice.CrossPlatform.Tests/bin/Release/net10.0/software-fixture-output/browser/result.json": False,
    }
    # The builds the release is built from, each with the target its test results are under, and the attempt whose
    # upload is its newest up to attempt 2.
    BUILDS = {"macos-osx-arm64": ("osx-arm64", 2), "macos-osx-x64": ("osx-x64", 1), "windows": ("win-x64", 2),
              "linux": ("linux-arm64", 1)}

    @classmethod
    def setUpClass(cls):
        cls.steps = {step.get("name"): step for step in load_yaml(str(ROOT / ".github/workflows/ci.yml"))["jobs"]["release"]["steps"]}

    def every_kind(self, build, rid):
        return {path.format(build=build, rid=rid): taken for path, taken in self.KINDS.items()}

    def evidence(self):
        """{path under evidence-artifacts: text}: each build's newest artifact up to attempt 2 holding every kind, with
        an older and a later attempt's upload, a Rust gate's, a target-tests build's, a GPU hardware run's and the test
        ledger's beside them; and the zip entries the step must write for it."""
        layout, expected = {}, set()
        for build, (rid, attempt) in self.BUILDS.items():
            for path, taken in self.every_kind(build, rid).items():
                layout[f"evidence-{build}-{attempt}/{path}"] = f"{build} attempt {attempt}: {path}"
                if taken:
                    expected.add(f"{build}/{path}")
        for name in ("evidence-macos-osx-arm64-1", "evidence-windows-3", "evidence-linux-x64-2",
                     "hardware-tests-linux-x64-2"):
            layout[f"{name}/TestResults/stale/stale.trx"] = name
        layout["evidence-rust-osx-arm64-2/rust-coverage-osx-arm64.lcov"] = "lcov"
        layout["evidence-rust-osx-arm64-2/coverage.junit.xml"] = "junit"
        layout["evidence-rust-osx-arm64-2/rust-tests-osx-arm64.json"] = "{}"
        layout["test-ledger/test-ledger.json"] = "{}"
        return layout, expected

    def pack(self, layout):
        """Runs the "Package the evidence zip" step as CI runs it at attempt 2, in a folder holding `layout` under
        evidence-artifacts and the repository's eng/ (so its `ci-record.py newest` is this one): (exit code, stderr,
        the file entries of evidence.zip, or None when it wrote none)."""
        step = self.steps["Package the evidence zip (release-zip-layout)"]
        self.assertEqual(sorted(step["env"]), ["MAC_MATRIX"], "the test sets each variable the step reads")
        self.assertNotIn("${{", step["run"], "the step uses no workflow expression")
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            (root / "eng").symlink_to(ROOT / "eng", target_is_directory=True)
            (root / "dist").mkdir()
            for path, text in layout.items():
                (root / "evidence-artifacts" / path).parent.mkdir(parents=True, exist_ok=True)
                (root / "evidence-artifacts" / path).write_text(text)
            env = dict(os.environ, GITHUB_RUN_ATTEMPT="2", MAC_MATRIX=json.dumps([{"rid": "osx-arm64"}, {"rid": "osx-x64"}]))
            result = subprocess.run(["bash", "-c", step["run"]], cwd=root, env=env, capture_output=True, text=True)
            archive = root / "dist/evidence.zip"
            if not archive.is_file():
                return result.returncode, result.stderr, None
            with zipfile.ZipFile(archive) as packed:
                entries = {info.filename: packed.read(info).decode() for info in packed.infolist() if not info.is_dir()}
        return result.returncode, result.stderr, entries

    def test_the_evidence_zip_holds_only_each_build_s_trx_and_origin_files(self):
        """Each build's newest artifact up to this attempt, as <build>/ with each file at its path in the artifact: every
        TRX report (both passes and an unstable-test rerun's) and each origin.json, and nothing else. No older or later
        attempt's upload, Rust gate, target-tests build or GPU hardware run is packed."""
        layout, expected = self.evidence()
        code, err, entries = self.pack(layout)
        self.assertEqual(code, 0, err)
        self.assertEqual(sorted(entries), sorted(expected))
        for name, text in entries.items():
            build = name.split("/", 1)[0]
            self.assertEqual(text, f"{build} attempt {self.BUILDS[build][1]}: {name.split('/', 1)[1]}", name)

    def test_a_build_without_trx_or_without_its_artifact_fails(self):
        """A build whose artifact holds no TRX report fails the step, naming it, and so does a build with no artifact up
        to this attempt; neither writes evidence.zip."""
        layout, _ = self.evidence()
        no_trx = {path: text for path, text in layout.items()
                  if not (path.startswith("evidence-linux-1/") and path.endswith(".trx"))}
        code, err, entries = self.pack(no_trx)
        self.assertEqual((code, entries), (1, None))
        self.assertIn("evidence-artifacts/evidence-linux-1 holds no TRX test results", err)
        no_artifact = {path: text for path, text in layout.items() if not path.startswith("evidence-windows-2/")}
        code, err, entries = self.pack(no_artifact)
        self.assertEqual((code, entries), (1, None))
        self.assertIn("missing evidence-artifacts/evidence-windows-<attempt> up to attempt 2", err)

    def test_the_record_step_gives_every_argument_release_py_record_requires(self):
        """The "Write and sign the release record" step's `release.py record` command gives each option the record
        parser requires, as the parser itself names them when given none, each with a value; its --diagnostics is the
        folder the steps before it leave the diagnostics-<os> artifacts in, one folder each (eng/ci-record.py
        download_folders: through the place step)."""
        refused = subprocess.run([sys.executable, "-IB", str(ROOT / "eng/work/release.py"), "record"],
                                 capture_output=True, text=True)
        self.assertEqual(refused.returncode, 2, refused.stderr)
        named = re.search(r"the following arguments are required: (.+)", refused.stderr)
        self.assertIsNotNone(named, refused.stderr)
        required = named.group(1).strip().split(", ")
        self.assertIn("--diagnostics", required)
        script = self.steps["Write and sign the release record"]["run"]
        command = re.search(r"release\.py record\b((?:[^\n]*\\\n)*[^\n]*)", script)
        self.assertIsNotNone(command, script)
        words = shlex.split(command.group(1).replace("\\\n", " ").split("|")[0])
        given = {word: value for word, value in zip(words, words[1:] + [None]) if word.startswith("--")}
        for option in required:
            with self.subTest(option=option):
                self.assertIn(option, given)
                self.assertTrue(given[option] and not given[option].startswith("--"), f"{option} has no value")
        job = load_yaml(str(ROOT / ".github/workflows/ci.yml"))["jobs"]["release"]
        before = job["steps"][:next(at for at, step in enumerate(job["steps"])
                                    if step.get("name") == "Write and sign the release record")]
        spec = importlib.util.spec_from_file_location("ci_record", ROOT / "eng/ci-record.py")
        record = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(record)
        folders = record.download_folders(before, job.get("env"))
        diagnostics = [pattern for pattern in folders if str(pattern).startswith("diagnostics-")]
        self.assertEqual(len(diagnostics), 1, diagnostics)
        self.assertEqual(folders[diagnostics[0]], given["--diagnostics"])


class PrePublicationInstall(unittest.TestCase):
    """ci.yml's windows job installs the exact signed win-x64 setup that goes into dist on every push, its tests proven
    or not (revision 119, "Verify the exact staged packages and installation on each required platform before
    publication.")."""
    SIGN = "Signing hand-off 2 of 2 — sign the setup programs and put them back"
    INSTALL = ("Install, run and uninstall the win-x64 setup silently as this user (no admin; user PATH per "
               "pkg-d4e90c3ce176; rust/REQUIREMENTS.md I1 I2)")
    STANDARD_USER = "Install and run the win-x64 setup as a standard (non-administrator) user (rust/REQUIREMENTS.md I1 I10)"
    STAGE = "Checksum, cosign and verify the installers (push only)"
    SETUP = 'Get-ChildItem installers -Filter "denice-setup-v*-win-x64.exe" | Select-Object -First 1 -ExpandProperty FullName'

    @classmethod
    def setUpClass(cls):
        cls.steps = load_yaml(str(ROOT / ".github/workflows/ci.yml"))["jobs"]["windows"]["steps"]
        cls.names = [step.get("name") for step in cls.steps]

    def step(self, name):
        self.assertEqual(self.names.count(name), 1, name)
        return self.steps[self.names.index(name)]

    def test_both_setup_installs_run_on_every_push_whatever_the_tests(self):
        """Each install step runs on a push even when TESTS_PROVEN is true, and otherwise only when the tests run, as
        the installer build does."""
        for name in (self.INSTALL, self.STANDARD_USER):
            with self.subTest(step=name):
                self.assertEqual(self.step(name)["if"], "env.TESTS_PROVEN != 'true' || github.event_name == 'push'")

    def test_both_installs_run_the_signed_setup_the_checksum_step_puts_into_dist(self):
        """The signing hand-off puts the signed setups back into installers/; both installs then run the win-x64 one
        from there, silently and per user (the standard user's through a copy), and no step between them and the
        checksum step, which copies installers/ into dist, touches installers/ again."""
        sign, stage = self.names.index(self.SIGN), self.names.index(self.STAGE)
        self.assertEqual(self.steps[sign]["with"]["restore-to"], "${{ github.workspace }}/installers")
        self.assertIn('cp "$setup" "dist/$name"', self.steps[stage]["run"])
        self.assertIn("for setup in installers/denice-setup-*.exe; do", self.steps[stage]["run"])
        install, standard = self.step(self.INSTALL)["run"], self.step(self.STANDARD_USER)["run"]
        for run in (install, standard):
            self.assertIn(f"$setup = {self.SETUP}", run)
        self.assertIn("Start-Process -FilePath $setup -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"
                      "'/CURRENTUSER' -Wait -PassThru", install)
        self.assertIn("Copy-Item $setup $copy", standard)
        self.assertIn('"`"$copy`" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER /LOG=`"$log`""', standard)
        between = [name for name, step in zip(self.names[sign + 1:stage], self.steps[sign + 1:stage])
                   if "installers" in str(step.get("run", "")) + str(step.get("with", ""))]
        self.assertEqual(between, [self.INSTALL, self.STANDARD_USER])



class ChangeRecordsAreNoCode(unittest.TestCase):
    """#319's change records (validate.py CHANGES_DIR, docs/changes/<change>.json): adding one leaves every proof input
    (the source and test-support hashes) and the ship step's answer exactly as they were, for a docs-only change and for
    a code change alike; the code itself still changes them."""

    def repository(self):
        root = tempfile.mkdtemp()
        self.addCleanup(shutil.rmtree, root)
        git = lambda *args: subprocess.run(["git", "-C", root, "-c", "user.name=t", "-c", "user.email=t@example.com",
                                            *args], capture_output=True, text=True, check=True).stdout
        git("init", "-q")
        for name, text in (("src/app.cs", "class App {}\n"), ("docs/guide.md", "guide\n")):
            Path(root, name).parent.mkdir(parents=True, exist_ok=True)
            Path(root, name).write_text(text)
        git("add", "-A")
        git("commit", "-q", "-m", "base")
        return root, git

    def hashes(self, root):
        with contextlib.chdir(root):
            return plan.tree_hash(plan.not_source), plan.tree_hash(plan.not_test_support)

    @staticmethod
    def ships(changed):
        """The ship step's own rule (ci.yml, step ship): nothing but docs/, design/ and *.md changed ships nothing."""
        step = (ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        pattern = re.search(r"grep -vE '([^']+)'", step[step.index("- id: ship"):]).group(1)
        return any(not re.search(pattern, path) for path in changed)

    def test_adding_a_record_changes_no_proof_input_and_ships_nothing_by_itself(self):
        record = "docs/changes/" + "a" * 64 + ".json"
        for kind, edit, changes_code in (("docs only", ("docs/guide.md", "guide, revised\n"), False),
                                         ("code", ("src/app.cs", "class App { int x; }\n"), True)):
            with self.subTest(kind):
                root, git = self.repository()
                before = self.hashes(root)
                Path(root, edit[0]).write_text(edit[1])
                git("add", "-A")
                git("commit", "-q", "-m", kind)
                without = self.hashes(root)
                Path(root, "docs/changes").mkdir(parents=True, exist_ok=True)
                Path(root, record).write_text("{}\n")
                git("add", "-A")
                git("commit", "-q", "-m", kind + " and its record")
                self.assertEqual(self.hashes(root), without, "adding the record changed a proof input")
                self.assertEqual(without != before, changes_code)
                self.assertEqual(self.ships([edit[0], record]), self.ships([edit[0]]))
                self.assertEqual(self.ships([edit[0]]), changes_code)
                self.assertFalse(self.ships([record]))

if __name__ == "__main__":
    unittest.main()
