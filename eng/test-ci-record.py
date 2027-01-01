#!/usr/bin/env python3
"""Fixture tests for eng/ci-record.py. No GitHub reads: a stand-in serves GitHub's answers and the run's artifacts.

eng/fixtures/ci-record/run-1657/ replays run 1657 (pull request #308, attempt 1), saved from GitHub: run.json and
jobs.json are GitHub's attempt and jobs answers trimmed to the fields the record reads; workflows/ is the checkout's
.github at the run's head (e7f7c0f0: ci.yml, the workflows it calls and the CI units, unchanged by the merge with its
base, an ancestor), from which each job's workflow job, leg and needs are worked out; artifacts/ci-source is the run's own artifact; artifacts/ci-plan-1/plan.json
is the plan job's recorded output (its log) with each reused proof's attempt and commit from that proof's manifest, and
`legs` as plan.py now writes it ({**matrices, "restore": restore}), from the `matrices` and `restore` outputs the same
log printed;
artifacts/gate-1/gate.json holds the verdicts the gate printed; needs.json is each job's result as the jobs list shows
it (the gate printed gpu-linux's as "gpu-linux failure")."""
import contextlib
import copy
import hashlib
import importlib.util
import io
import json
import shutil
from pathlib import Path
import tempfile
import types
import unittest
import unittest.mock

_spec = importlib.util.spec_from_file_location("ci_record", Path(__file__).resolve().parent / "ci-record.py")
record = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(record)

FIXTURE = Path(__file__).resolve().parent / "fixtures/ci-record/run-1657"
UNAVAILABLE = record.UNAVAILABLE
TREE = "46272392c3a46bcf286e8523b5a52a21dd7d4b69"
PROOF_RUN, PROOF_SHA = 50472690240, "09b56a2614f29213e0bc539ead7109aa76d7f118"


def load(name):
    return json.loads((FIXTURE / name).read_text(encoding="utf-8"))


SAVED = object()  # the saved answer of run 1657


class FakeGitHub:
    """GitHub's answers for one run: None stands for an answer GitHub did not give."""

    def __init__(self, artifacts, *, folder=FIXTURE / "artifacts", attempt=SAVED, jobs=SAVED, pulls=None, tree=TREE):
        self.names, self.folder = artifacts, Path(folder)
        self.attempt_info = load("run.json") if attempt is SAVED else attempt
        self.job_list = load("jobs.json") if jobs is SAVED else jobs
        self.pulls, self.commit_tree = pulls or {}, tree
        self.downloads, self.trees_read = [], []

    def attempt(self, run_id, attempt):
        return self.attempt_info

    def jobs(self, run_id, attempt):
        return self.job_list

    def artifacts(self, run_id):
        return self.names

    def download(self, run_id, name):
        self.downloads.append(name)
        folder = self.folder / name
        return folder if folder.is_dir() else None

    def tree(self, commit):
        """The tree GitHub gives for a commit: `tree` for every commit, or, given {commit: tree}, only for those."""
        self.trees_read.append(commit)
        return self.commit_tree.get(commit) if isinstance(self.commit_tree, dict) else self.commit_tree


def environment(**changes):
    env = {"GITHUB_RUN_ID": "51094888603", "GITHUB_RUN_ATTEMPT": "1", "GITHUB_EVENT_NAME": "pull_request",
           "GITHUB_WORKFLOW_SHA": "e70729f2f4f900527a8cdbdd178b6b0c769f3216", "VERSION": "0.2.21-pr-308+e7f7c0f"}
    env.update(changes)
    return env


REPOSITORY = "denice-aios/denice"
WORKFLOW = record.read_workflow(FIXTURE / "workflows", REPOSITORY)


def build(github, env=None, results=None, needs=None):
    return record.build_record(env or environment(), github, WORKFLOW,
                               load("needs.json") if needs is None else needs, results)


def job(result, name):
    return next(entry for entry in result["jobs"] if entry["name"] == name)


def ids(result, *names):
    return sorted(job(result, name)["id"] for name in names)


ALL = {"ci-source", "ci-plan-1", "gate-1"}


class Replay(unittest.TestCase):
    """Run 1657: the Rust gate was reused, so its job was skipped; gpu-linux / linux failed a step."""

    @classmethod
    def setUpClass(cls):
        cls.result = build(FakeGitHub(ALL))

    def test_the_reused_rust_gate_is_reused_with_its_origin_not_skipped(self):
        self.assertEqual(job(self.result, "rust-gate")["conclusion"], "skipped")
        for system in ("Linux", "Windows", "macOS"):
            with self.subTest(system=system):
                unit = self.result["units"][f"rust-gate/{system}"]
                self.assertEqual(unit["result"], "reused")
                self.assertEqual(unit["from"], {"run": PROOF_RUN, "attempt": 1, "sha": PROOF_SHA})
                self.assertEqual(unit["gate"], {"result": "PASS", "status": "success", "from": f"reused from run {PROOF_RUN}"})

    def test_the_failed_graphics_job_names_its_failing_step_and_its_needs(self):
        failed = job(self.result, "gpu-linux / linux")
        self.assertEqual(failed["conclusion"], "failure")
        self.assertEqual(failed["failure"], "Execute isolated linux-x64 hardware fixtures failed")
        self.assertEqual(failed["job"], "gpu-linux/linux")
        self.assertEqual(failed["needs"], ids(self.result, "gpu-linux / prepare", "gpu-linux / windows", "gpu-linux / linux-fixtures",
                                              "version", "linux-media (linux-x64, ubuntu-24.04)",
                                              "linux-media (linux-arm64, ubuntu-24.04-arm)", "plan",
                                              "linux-start / linux-start", "linux", "restore"))
        self.assertEqual(self.result["units"]["gpu-linux"]["result"], "failure")
        self.assertEqual(self.result["units"]["gpu-linux"]["gate"]["result"], "FAIL")
        self.assertNotIn("failure", job(self.result, "gpu-linux / prepare"))

    def test_each_matrix_unit_takes_its_own_legs_result(self):
        # Run 1657's plan predates the units' system and target, so each unit stays unidentified (null). Each unit run
        # here names GitHub's own id and conclusion of the one job that ran it.
        self.assertEqual(self.result["units"]["macos/osx-x64"], {
            "result": "success", "system": None, "target": None, "job_id": 157775178230, "job_conclusion": "success",
            "gate": {"result": "PASS", "status": "success", "from": "ran here"}})
        self.assertEqual(self.result["units"]["linux-media/linux-arm64"], {
            "result": "success", "system": None, "target": None, "job_id": 157775178242, "job_conclusion": "success"})
        self.assertEqual(self.result["units"]["coverage/win-arm64"]["result"], "success")
        mac = job(self.result, "macos (osx-arm64, \"macos-latest\", Arm64, Category!=SoftwareGraphics)")
        self.assertEqual((mac["job"], mac["system"], mac["target"], mac["needs"]),
                         ("macos", "macos", "osx-arm64", ids(self.result, "version", "plan")))
        self.assertIn(job(self.result, "plan")["id"], job(self.result, "gate")["needs"])

    def test_run_source_version_and_targets(self):
        self.assertEqual(self.result["schema"], 1)
        self.assertEqual(self.result["run"], {
            "id": 51094888603, "attempt": 1, "event": "pull_request", "workflow_sha": "e70729f2f4f900527a8cdbdd178b6b0c769f3216",
            "number": 1657, "created": "2026-12-22T15:23:33Z", "started": "2026-12-22T15:23:33Z",
            "completed": "2026-12-22T16:15:24Z", "conclusion": "failure"})
        self.assertEqual(self.result["source"], {
            "pr": 308, "pull_requests": UNAVAILABLE, "head": "e7f7c0f0c46bcc84ea09c980ef19f05078e5b407",
            "base": "a8411c3ffcb4924e8c0f1fba9f58f39d8f921f9c", "checkout": "e70729f2f4f900527a8cdbdd178b6b0c769f3216",
            "tree": TREE, "stage": "working", "probe": None, "work": UNAVAILABLE})
        self.assertEqual(self.result["version"], "0.2.21-pr-308+e7f7c0f")
        self.assertEqual(self.result["targets"], ["osx-arm64", "osx-x64", "win-x64", "win-arm64", "linux-x64", "linux-arm64"])
        self.assertEqual(len(self.result["jobs"]), 46)
        self.assertEqual((self.result["tests"], self.result["coverage"], self.result["recordings"], self.result["ledger"]),
                         ({}, {}, {}, None))

    def test_every_job_of_the_run_maps_exactly_to_its_workflow_job(self):
        """GitHub's own 46 job names of run 1657 against that run's ci.yml and the workflows it calls."""
        self.assertEqual(record.unmapped(self.result["jobs"]), [])
        self.assertEqual({entry["job"].split("/")[0] for entry in self.result["jobs"]}, set(WORKFLOW.jobs))
        for entry in self.result["jobs"]:
            self.assertEqual((entry["run"], entry["attempt"], entry["stage"]), (51094888603, 1, "working"))
        self.assertEqual([job(self.result, name)["job"] for name in ("linux-start / linux-start", "rust-gate", "restore")],
                         ["linux-start/vm", "rust-gate", "restore"], "a called job by its key; a skipped matrix job alone")
        self.assertEqual((job(self.result, "linux")["system"], job(self.result, "linux")["target"]), ("linux", "linux-arm64"))
        self.assertEqual((job(self.result, "gate")["system"], job(self.result, "gate")["target"]), (None, None))

    def test_jobs_carry_names_results_and_times_only(self):
        for entry in self.result["jobs"]:
            self.assertLessEqual(set(entry), {"run", "attempt", "id", "name", "job", "needs", "system", "target", "stage",
                                              "status", "conclusion", "started", "completed", "steps", "failure"})
            for step in entry["steps"]:
                self.assertEqual(set(step), {"number", "name", "status", "conclusion", "started", "completed"})


class MissingParts(unittest.TestCase):
    """A part the record cannot read is "unavailable"; nothing missing is recorded as a failure."""

    def test_no_artifacts(self):
        result = build(FakeGitHub(set()))
        for part in ("targets", "units"):
            self.assertEqual(result[part], UNAVAILABLE, part)
        self.assertEqual({key: value for key, value in result["source"].items() if key not in ("probe", "work")},
                         dict.fromkeys(("pr", "pull_requests", "head", "base", "checkout", "tree", "stage"), UNAVAILABLE))
        self.assertEqual(len(result["jobs"]), 46)

    def test_github_does_not_answer(self):
        result = build(FakeGitHub(None, attempt=None, jobs=None, tree=None))
        self.assertEqual(result["jobs"], UNAVAILABLE)
        self.assertEqual(result["units"], UNAVAILABLE)
        self.assertEqual(result["run"]["number"], UNAVAILABLE)
        self.assertEqual(result["run"]["id"], 51094888603)

    def test_an_unreadable_file_is_unavailable(self):
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "ci-source").mkdir()
            Path(folder, "ci-source", "source.json").write_text("{not json")
            Path(folder, "ci-plan-1").mkdir()
            result = build(FakeGitHub({"ci-source", "ci-plan-1"}, folder=folder))
        self.assertEqual(result["source"]["checkout"], UNAVAILABLE)
        self.assertEqual(result["units"], UNAVAILABLE)

    def test_a_tree_github_does_not_give_is_unavailable(self):
        self.assertEqual(build(FakeGitHub(ALL, tree=None))["source"]["tree"], UNAVAILABLE)

    def test_a_unit_without_a_job_or_result_is_unavailable_never_failed(self):
        result = build(FakeGitHub(ALL, jobs=[]), needs={})
        self.assertEqual(result["units"]["windows"]["result"], UNAVAILABLE)
        self.assertEqual(result["units"]["rust-gate/Linux"]["result"], "reused")
        self.assertEqual(build(FakeGitHub(ALL, jobs=[]), needs=UNAVAILABLE)["units"]["linux"]["result"], UNAVAILABLE)

    def test_a_job_still_running_is_running(self):
        jobs = copy.deepcopy(load("jobs.json"))
        windows = next(entry for entry in jobs if entry["name"] == "windows")
        windows.update(status="in_progress", conclusion=None, completed_at=None)
        self.assertEqual(build(FakeGitHub(ALL, jobs=jobs))["units"]["windows"]["result"], "running")


class Attempts(unittest.TestCase):
    def test_the_newest_file_up_to_this_attempt(self):
        names = {"ci-plan-1", "ci-plan-3", "gate-2", "ci-plan-x"}
        self.assertEqual(record.newest_attempt(names, "ci-plan", 1), "ci-plan-1")
        self.assertEqual(record.newest_attempt(names, "ci-plan", 2), "ci-plan-1")
        self.assertEqual(record.newest_attempt(names, "ci-plan", 3), "ci-plan-3")
        self.assertEqual(record.newest_attempt(names, "gate", 1), None)

    def test_the_entries_an_attempt_reads(self):
        """Of each artifact the CI units mark `attempt: true`, the newest <name>-<n> up to the attempt, with its n: a
        leg rerun in attempt 2 is read from attempt 2, one not rerun keeps attempt 1's, a later attempt's is not read,
        evidence-linux is never evidence-linux-x64; every other entry is read, with None."""
        names = ["evidence-linux-1", "evidence-linux-2", "evidence-linux-3", "evidence-linux-x64-1", "evidence-windows-1",
                 "hardware-tests-linux-x64-2", "coverage-json-linux-x64", "ci-plan-1", "evidence-linux", "tests-linux-x64.json"]
        self.assertEqual(record.entries_read(names, 2), {
            "evidence-linux-2": 2, "evidence-linux-x64-1": 1, "evidence-windows-1": 1, "hardware-tests-linux-x64-2": 2,
            "coverage-json-linux-x64": None, "ci-plan-1": None, "evidence-linux": None, "tests-linux-x64.json": None})
        self.assertEqual(record.entries_read(names, 1), {
            "evidence-linux-1": 1, "evidence-linux-x64-1": 1, "evidence-windows-1": 1, "coverage-json-linux-x64": None,
            "ci-plan-1": None, "evidence-linux": None, "tests-linux-x64.json": None})
        self.assertEqual(record.entries_read([], 1), {})

    def test_the_marks_come_from_the_catalog_given(self):
        with tempfile.TemporaryDirectory() as folder:
            catalog = Path(folder, "ci-units.yml")
            catalog.write_text("- id: a\n  artifacts:\n    - {name: kept, for: release, attempt: true}\n"
                               "    - {name: plain, for: release}\n")
            self.assertEqual(record.entries_read(["kept-1", "kept-2", "plain-1", "plain-2"], 1, catalog),
                             {"kept-1": 1, "plain-1": None, "plain-2": None})

    def test_the_newest_command_prints_the_folder_an_attempt_reads(self):
        """`ci-record.py newest`, as the release job's evidence.zip step runs it: the entry of a download of one folder
        per artifact with the highest attempt up to the given one; evidence-linux is never evidence-linux-x64. With
        --this-attempt, only the given attempt's own."""
        def newest(folder, prefix, attempt, *more):
            out, err = io.StringIO(), io.StringIO()
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
                code = record.main(["newest", "--folder", folder, "--prefix", prefix, "--attempt", str(attempt), *more])
            return code, out.getvalue(), err.getvalue()
        with tempfile.TemporaryDirectory() as folder:
            for name in ("evidence-linux-1", "evidence-linux-3", "evidence-linux-x64-2", "evidence-windows-2"):
                Path(folder, name).mkdir()
            self.assertEqual(newest(folder, "evidence-linux", 2), (0, "evidence-linux-1\n", ""))
            self.assertEqual(newest(folder, "evidence-linux", 3), (0, "evidence-linux-3\n", ""))
            self.assertEqual(newest(folder, "evidence-linux-x64", 3), (0, "evidence-linux-x64-2\n", ""))
            code, out, err = newest(folder, "evidence-windows", 1)
            self.assertEqual((code, out), (1, ""))
            self.assertIn("holds no evidence-windows-<attempt> up to attempt 1", err)
            code, out, err = newest(str(Path(folder, "none")), "evidence-linux", 1)
            self.assertEqual((code, out), (1, ""))
            self.assertEqual(newest(folder, "evidence-linux", 3, "--this-attempt"), (0, "evidence-linux-3\n", ""))
            code, out, err = newest(folder, "evidence-linux", 2, "--this-attempt")
            self.assertEqual((code, out), (1, ""))
            self.assertIn("holds no evidence-linux-2 uploaded by attempt 2", err)

    def test_place_puts_a_lone_match_and_several_matches_each_in_a_folder_of_its_name(self):
        """`ci-record.py place` after a pattern download: download-artifact extracts a lone match straight into its path
        (as run 52233824026's ledger job got hardware-tests-linux-x64-1: hardware-tests-linux-x64.json at the root), and
        several into one folder each; both end as <into>/<artifact>/. Other artifacts of the run that the pattern does
        not match do not count."""
        run = {"hardware-tests-linux-x64-1", "hardware-tests-win-x64-1", "hardware-tests-win-x64-2", "ci-plan-1",
               "diagnostics-macos", "diagnostics-linux", "diagnostics-probe"}
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            lone = root / "downloads/hardware-tests-linux-x64"
            lone.mkdir(parents=True)
            (lone / "hardware-tests-linux-x64.json").write_text("{}")
            several = root / "downloads/hardware-tests-win-x64"
            for name in ("hardware-tests-win-x64-1", "hardware-tests-win-x64-2"):
                (several / name).mkdir(parents=True)
                (several / name / "hardware-tests-win-x64.json").write_text(name)
            into = root / "inputs"
            (into / "evidence-linux-1").mkdir(parents=True)
            self.assertEqual(record.place_download(run, "hardware-tests-linux-x64-*", lone, into, "success"), [])
            self.assertEqual(record.place_download(run, "hardware-tests-win-x64-*", several, into, "success"), [])
            self.assertEqual(sorted(path.relative_to(into).as_posix() for path in into.rglob("*.json")),
                             ["hardware-tests-linux-x64-1/hardware-tests-linux-x64.json",
                              "hardware-tests-win-x64-1/hardware-tests-win-x64.json",
                              "hardware-tests-win-x64-2/hardware-tests-win-x64.json"])
            self.assertEqual((into / "hardware-tests-win-x64-2/hardware-tests-win-x64.json").read_text(),
                             "hardware-tests-win-x64-2")
            self.assertTrue((into / "evidence-linux-1").is_dir())
            # A lone match whose own file the pattern matches (as the release job's hardware-tests-* matches
            # hardware-tests-linux-x64-1's hardware-tests-linux-x64.json) is still that artifact's contents.
            alone = root / "downloads/hardware-tests"
            alone.mkdir(parents=True)
            (alone / "hardware-tests-linux-x64.json").write_text("{}")
            self.assertEqual(record.place_download({"hardware-tests-linux-x64-1", "ci-plan-1"}, "hardware-tests-*", alone,
                                          root / "evidence", "success"), [])
            self.assertTrue((root / "evidence/hardware-tests-linux-x64-1/hardware-tests-linux-x64.json").is_file())
            # A brace pattern matches its choices only: diagnostics-probe is not one of them.
            diagnostics = root / "downloads/diagnostics"
            for name in ("diagnostics-macos", "diagnostics-linux"):
                (diagnostics / name).mkdir(parents=True)
            self.assertEqual(record.place_download(run, "diagnostics-{macos,linux,windows}", diagnostics, root / "d", "success"), [])
            self.assertEqual(sorted(path.name for path in (root / "d").iterdir()), ["diagnostics-linux", "diagnostics-macos"])

    def test_place_moves_nothing_when_nothing_was_downloaded(self):
        """A missing or empty download (the step did not run, matched nothing or failed) is nothing to place, even when
        the run holds artifacts the pattern matches: the reader of <into> names what it lacks."""
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            (root / "empty").mkdir()
            for download in (root / "missing", root / "empty"):
                self.assertEqual(record.place_download({"ci-plan-1"}, "ci-plan-*", download, root / "into", "success"), [])
                self.assertEqual(record.place_download(set(), "ci-plan-*", download, root / "into", "success"), [])
            self.assertFalse((root / "into").exists())

    def test_place_takes_only_a_download_whose_step_succeeded(self):
        """A download step that failed or was cancelled can leave files (download-artifact extracts before it checks the
        digest): they stay where they are, named, and nothing reaches <into>. A step that did not run must have left
        nothing; with nothing downloaded, neither is a problem."""
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            download = root / "download"
            download.mkdir()
            (download / "hardware-tests-linux-x64.json").write_text("{}")
            for outcome in ("failure", "cancelled"):
                problems = record.place_download({"hardware-tests-linux-x64-1"}, "hardware-tests-linux-x64-*", download,
                                                 root / "into", outcome)
                self.assertEqual(problems, [f"{download} holds hardware-tests-linux-x64.json, but its download step "
                                            f"ended {outcome}, so none of it is placed"])
            for outcome in ("skipped", ""):
                problems = record.place_download({"hardware-tests-linux-x64-1"}, "hardware-tests-linux-x64-*", download,
                                                 root / "into", outcome)
                self.assertEqual(problems, [f"{download} holds hardware-tests-linux-x64.json, but its download step did "
                                            "not run"])
            self.assertFalse((root / "into").exists())
            self.assertTrue((download / "hardware-tests-linux-x64.json").is_file())
            for outcome in ("failure", "cancelled", "skipped", ""):
                self.assertEqual(record.place_download({"x-1"}, "x-*", root / "none", root / "into", outcome), [])

    def test_the_ledger_and_release_jobs_place_each_pattern_download_before_the_step_that_reads_it(self):
        """ci.yml as it is: before the ledger job's build step (--artifacts "$RUNNER_TEMP/ledger-inputs") its evidence
        and hardware downloads are in ledger-inputs, and before the release job's record step its pattern downloads are
        in the folders that step reads, each through the job's one place step as written, with a non-empty GH_TOKEN.
        A release that cannot place stops there (no continue-on-error); the ledger's place step continues, and the
        build step, which runs and fails on what is missing, does too. Each broken handoff leaves the download in its
        own path: the place step moved above its downloads or below its reader, its token removed or empty, run only
        `if: failure()`, from another folder, after another command, with `|| true` or another run, or given another
        path or another step's outcome."""
        jobs = record.load_yaml(record.ROOT / record.WORKFLOW)["jobs"]
        readers = {"ledger": "eng/test-ledger.py build", "release": "eng/work/release.py record"}
        expected = {
            "ledger": {pattern: "$RUNNER_TEMP/ledger-inputs"
                       for pattern in ("evidence-*", "hardware-tests-linux-x64-*", "hardware-tests-win-x64-*")},
            "release": {"evidence-*": "evidence-artifacts", "hardware-tests-*": "evidence-artifacts",
                        "ci-plan-*": "plan-artifacts", "coverage-json-*": "coverage-artifacts",
                        "diagnostics-{macos,linux,windows}": "diagnostics-artifacts"},
        }
        own = {"ledger": ("evidence-*", "$RUNNER_TEMP/ledger-downloads/evidence"),
               "release": ("ci-plan-*", "$RUNNER_TEMP/release-downloads/ci-plan")}

        def at(steps, text):
            return next(index for index, step in enumerate(steps) if text in str(step.get("run", "")))

        def handed(name, steps, env):
            return record.download_folders(steps[:at(steps, readers[name])], env)

        for name, job in ((name, jobs[name]) for name in readers):
            steps, env = job["steps"], job.get("env") or {}
            place, reader = at(steps, record.PLACE), at(steps, readers[name])
            self.assertLess(place, reader, name)
            if name == "ledger":
                self.assertIn('inputs="$RUNNER_TEMP/ledger-inputs"', steps[reader]["run"])
                self.assertIn('--artifacts "$inputs"', steps[reader]["run"])
            self.assertEqual({pattern: handed(name, steps, env)[pattern] for pattern in expected[name]}, expected[name])
            self.assertNotIn("continue-on-error", steps[reader], name)
            self.assertNotIn("if", steps[reader], name)
            self.assertEqual(steps[place].get("continue-on-error"), True if name == "ledger" else None, name)
            step = steps[place]
            run = step["run"]
            token = "job" if "GH_TOKEN" in env else "step"
            without_token = (({k: v for k, v in env.items() if k != "GH_TOKEN"}, step) if token == "job" else
                             (env, {k: v for k, v in step.items() if k != "env"}))
            empty_token = (({**env, "GH_TOKEN": ""}, step) if token == "job" else
                           (env, {**step, "env": {**step["env"], "GH_TOKEN": ""}}))
            pattern, folder = own[name]
            first_download = min(index for index, other in enumerate(steps)
                                 if str(other.get("uses", "")).startswith("actions/download-artifact@"))
            moved_up = steps[:first_download] + [step] + [other for other in steps[first_download:] if other is not step]
            rest = [other for other in steps if other is not step]
            moved_down = rest[:at(rest, readers[name]) + 1] + [step] + rest[at(rest, readers[name]) + 1:]
            ids = [other["id"] for other in steps[:place] if other.get("id")
                   and str(other.get("uses", "")).startswith("actions/download-artifact@")]
            own_id = next(other["id"] for other in steps[:place] if (other.get("with") or {}).get("pattern") == pattern)
            other_id = next(each for each in ids if each != own_id)

            def with_step(changed_step):
                return [changed_step if other is step else other for other in steps]

            broken = {
                "moved above its downloads": (env, moved_up),
                "moved below its reader": (env, moved_down),
                "without its token": (without_token[0], with_step(without_token[1])),
                "with an empty token": (empty_token[0], with_step(empty_token[1])),
                "run only if: failure()": (env, with_step({**step, "if": "failure()"})),
                "run from another folder": (env, with_step({**step, "working-directory": "sub"})),
                "after another command": (env, with_step({**step, "run": "echo " + run})),
                "with || true": (env, with_step({**step, "run": run + " || true"})),
                "for another run": (env, with_step({**step, "run": run.replace('--run "$GITHUB_RUN_ID"', "--run 1")})),
                "given another path": (env, with_step({**step, "run": run.replace(f'"{folder}"', '"$RUNNER_TEMP/other"')})),
                "given another step's outcome": (env, with_step({**step, "run": run.replace(
                    f"steps.{own_id}.outcome", f"steps.{other_id}.outcome")})),
            }
            for how, (changed_env, changed) in broken.items():
                with self.subTest(job=name, broken=how):
                    self.assertNotEqual((changed_env, changed), (env, steps))
                    self.assertEqual(handed(name, changed, changed_env)[pattern], folder)

    def test_place_names_a_download_that_does_not_fit_the_run_s_artifacts(self):
        """A download whose contents do not fit the artifacts the pattern matches stays where it is, named: files with no
        matching artifact; one artifact matched but the download holds a folder the pattern matches; several matched
        but not one folder each; a folder already in <into>."""
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            download = root / "download"
            (download / "ci-plan-1").mkdir(parents=True)
            problems = record.place_download(set(), "ci-plan-*", download, root / "into", "success")
            self.assertEqual(len(problems), 1)
            self.assertIn("the run holds no artifact matching ci-plan-*", problems[0])
            problems = record.place_download({"ci-plan-2"}, "ci-plan-*", download, root / "into", "success")
            self.assertIn("not the contents of ci-plan-2, the one artifact matching ci-plan-*", problems[0])
            (download / "plan.json").write_text("{}")
            problems = record.place_download({"ci-plan-1", "ci-plan-2"}, "ci-plan-*", download, root / "into", "success")
            self.assertIn("not one folder for each artifact matching ci-plan-*: ci-plan-1, ci-plan-2", problems[0])
            (download / "plan.json").unlink()
            (root / "into/ci-plan-1").mkdir(parents=True)
            (download / "ci-plan-2").mkdir()
            problems = record.place_download({"ci-plan-1", "ci-plan-2"}, "ci-plan-*", download, root / "into", "success")
            self.assertIn("already exists", problems[0])
            self.assertEqual(sorted(path.name for path in download.iterdir()), ["ci-plan-1", "ci-plan-2"])
            self.assertEqual(list((root / "into/ci-plan-1").iterdir()), [])

    def test_the_place_command_reads_the_run_s_artifacts_once_and_only_when_something_was_downloaded(self):
        """`ci-record.py place`: run <id>'s live artifacts are read once for every download given, and not at all when
        no download holds anything; GitHub not answering places nothing and exits 1."""
        def place(api, *argv):
            err = io.StringIO()
            with contextlib.redirect_stderr(err), unittest.mock.patch.dict(record.os.environ, {"GITHUB_REPOSITORY": "o/r"}), \
                    unittest.mock.patch.object(record, "gh_api", api):
                code = record.main(["place", "--run", "7", *argv])
            return code, err.getvalue()
        asked = []
        def api(path):
            asked.append(path)
            return [{"artifacts": [{"name": "ci-plan-1", "expired": False}, {"name": "ci-plan-0", "expired": True}]}]
        with tempfile.TemporaryDirectory() as root:
            root = Path(root)
            self.assertEqual(place(api, "--download", "ci-plan-*", str(root / "none"), str(root / "plans"), "success"), (0, ""))
            self.assertEqual(asked, [])
            (root / "plan").mkdir()
            (root / "plan/plan.json").write_text("{}")
            self.assertEqual(place(api, "--download", "ci-plan-*", str(root / "plan"), str(root / "plans"), "success",
                                   "--download", "coverage-json-*", str(root / "none"), str(root / "coverage"), "skipped"),
                             (0, ""))
            self.assertEqual(asked, ["repos/o/r/actions/runs/7/artifacts?per_page=100"])
            self.assertTrue((root / "plans/ci-plan-1/plan.json").is_file())
            (root / "again").mkdir()
            (root / "again/plan.json").write_text("{}")
            self.assertEqual(place(api, "--download", "ci-plan-*", str(root / "again"), str(root / "plans2"), "failure")[0], 1)
            self.assertEqual(len(asked), 1)
            code, err = place(lambda path: None, "--download", "ci-plan-*", str(root / "again"), str(root / "plans2"),
                              "success")
            self.assertEqual(code, 1)
            self.assertIn("the artifacts of run 7 could not be read", err)
            self.assertTrue((root / "again/plan.json").is_file())

    def test_a_rerun_reads_the_plan_of_the_attempt_that_planned(self):
        github = FakeGitHub({"ci-source", "ci-plan-1", "gate-1"})
        result = build(github, environment(GITHUB_RUN_ATTEMPT="2"))
        self.assertEqual(result["run"]["attempt"], 2)
        self.assertIn("ci-plan-1", github.downloads)
        self.assertEqual(result["units"]["rust-gate/Linux"]["result"], "reused")


class Plans(unittest.TestCase):
    def plan_folder(self, folder, **changes):
        plan = load("artifacts/ci-plan-1/plan.json")
        plan.update(changes)
        for name in ("ci-source", "gate-1"):
            Path(folder, name).mkdir()
            source = FIXTURE / "artifacts" / name
            for file in source.iterdir():
                Path(folder, name, file.name).write_bytes(file.read_bytes())
        Path(folder, "ci-plan-1").mkdir()
        Path(folder, "ci-plan-1", "plan.json").write_text(json.dumps(plan))

    def test_units_left_out_keep_their_reason(self):
        with tempfile.TemporaryDirectory() as folder:
            self.plan_folder(folder, omitted={"macos/osx-arm64": {"reason": "not in stage working", "system": "macos",
                                                                  "target": "osx-arm64"}})
            result = build(FakeGitHub(ALL, folder=folder))
        self.assertEqual(result["units"]["macos/osx-arm64"], {"result": "omitted", "reason": "not in stage working",
                                                               "system": "macos", "target": "osx-arm64"})

    def test_an_older_plan_s_units_and_left_out_entries_stay_unidentified(self):
        """A plan from before plan.py recorded system and target, its left-out entries reasons alone: every entry's system
        and target are null, never worked out from the unit's id (macos/osx-arm64 names macOS only in its name)."""
        with tempfile.TemporaryDirectory() as folder:
            self.plan_folder(folder, omitted={"macos/osx-arm64": "not in stage working"})
            result = build(FakeGitHub(ALL, folder=folder))
        self.assertEqual(result["units"]["macos/osx-arm64"], {"result": "omitted", "reason": "not in stage working",
                                                               "system": None, "target": None})
        for uid, unit in result["units"].items():
            with self.subTest(unit=uid):
                self.assertEqual((unit["system"], unit["target"]), (None, None))

    def test_each_unit_carries_the_system_and_target_its_plan_recorded(self):
        """Ran, reused and left out alike: an ordinary pull request whose Linux units reused a proof. A unit the plan
        records no target for (requirements) or only a system for (a check leg) keeps null there."""
        plan = load("artifacts/ci-plan-1/plan.json")
        units = copy.deepcopy(plan["units"])
        places = {"windows": ("windows", "win-x64"), "linux": ("linux", "linux-arm64"),
                  "target-tests/linux-x64": ("linux", "linux-x64"), "gpu-linux": ("linux", "linux-x64"),
                  "requirements": (None, None), "devsetup-checks/Windows": ("windows", None)}
        for uid, (system, target) in places.items():
            units[uid].update(system=system, target=target)
        for uid in ("linux", "target-tests/linux-x64"):
            units[uid].update(scheduled=False, hit={"run_id": PROOF_RUN, "attempt": "1", "sha": PROOF_SHA,
                                                    "result": "success", "outputs": {}, "artifacts": []})
        omitted = {"devsetup-checks/macOS": {"reason": "not in stage working", "system": "macos", "target": None},
                   "gpu-windows": {"reason": "not in stage working", "system": "windows", "target": "win-x64"}}
        with tempfile.TemporaryDirectory() as folder:
            self.plan_folder(folder, units=units, omitted=omitted)
            result = build(FakeGitHub(ALL, folder=folder))
        for uid, (system, target) in places.items():
            with self.subTest(unit=uid):
                self.assertEqual((result["units"][uid]["system"], result["units"][uid]["target"]), (system, target))
        self.assertEqual(result["units"]["linux"]["result"], "reused")
        self.assertEqual(result["units"]["target-tests/linux-x64"]["from"], {"run": PROOF_RUN, "attempt": 1, "sha": PROOF_SHA})
        self.assertEqual(result["units"]["devsetup-checks/macOS"],
                         {"result": "omitted", "reason": "not in stage working", "system": "macos", "target": None})
        self.assertEqual(result["units"]["gpu-windows"],
                         {"result": "omitted", "reason": "not in stage working", "system": "windows", "target": "win-x64"})

    def test_a_probe_keeps_its_request_work_systems_and_outcome(self):
        with tempfile.TemporaryDirectory() as folder:
            self.plan_folder(folder, mode="selected", systems=["linux-x64"], work={"issue": 410})
            Path(folder, "probe-outcome").mkdir()
            Path(folder, "probe-outcome", "probe-outcome.json").write_text(json.dumps(
                {"units": {"windows": {"status": "reused"}}}))
            result = build(FakeGitHub(ALL | {"probe-outcome"}, folder=folder), environment(GITHUB_EVENT_NAME="workflow_dispatch"))
        self.assertEqual(result["source"]["work"], [{"issue": 410}])
        self.assertEqual(result["source"]["probe"], {"run_type": "selected", "systems": ["linux-x64"]})
        self.assertEqual(result["targets"], ["linux-x64"])
        self.assertEqual(result["units"]["windows"]["result"], "reused")

    def test_an_older_probe_plan_s_gpu_systems_are_recorded_as_their_rids(self):
        """A probe plan from before plan.json recorded RIDs only names its GPU systems (gpu-linux beside linux-x64, or
        gpu-windows alone): the record gives every one as its target, and covers the target the GPU job's build made."""
        for systems, expected in ((["gpu-linux", "linux-x64"], ["linux-x64"]), (["gpu-windows"], ["win-x64"]),
                                  (["gpu-linux", "gpu-windows", "osx-arm64"], ["linux-x64", "osx-arm64", "win-x64"])):
            with self.subTest(systems=systems), tempfile.TemporaryDirectory() as folder:
                self.plan_folder(folder, mode="selected", systems=systems, work={"issue": 410})
                result = build(FakeGitHub(ALL, folder=folder), environment(GITHUB_EVENT_NAME="workflow_dispatch"))
                self.assertEqual(result["source"]["probe"], {"run_type": "selected", "systems": expected})
                self.assertEqual(result["targets"], [rid for rid in record.SYSTEMS if rid in expected])


class Work(unittest.TestCase):
    LINES = [{"pr": 482, "issue": 410, "role": "completes", "requirements": ["tabs-r1"]},
             {"pr": 470, "issue": 420, "role": "contributes", "requirements": []}]

    def with_work_check(self, event, attempts={1: [482, 470]}, attempt="1"):
        """A run whose work-check kept its record in each attempt given."""
        with tempfile.TemporaryDirectory() as folder:
            shutil.copytree(FIXTURE / "artifacts", folder, dirs_exist_ok=True)
            names = set(ALL)
            for number, pulls in attempts.items():
                Path(folder, f"work-check-{number}").mkdir()
                Path(folder, f"work-check-{number}", "work.json").write_text(json.dumps(
                    {"pull_requests": pulls, "work": self.LINES[:len(pulls)], "problems": [], "enforced": False}))
                names.add(f"work-check-{number}")
            return build(FakeGitHub(names, folder=folder), environment(GITHUB_EVENT_NAME=event, GITHUB_RUN_ATTEMPT=attempt))

    def test_the_work_comes_from_work_checks_record(self):
        for event in ("pull_request", "push", "merge_group"):
            with self.subTest(event=event):
                result = self.with_work_check(event)
                self.assertEqual(result["source"]["work"], self.LINES)
                self.assertEqual(result["source"]["pull_requests"], [482, 470])

    def test_the_newest_attempts_record_up_to_this_one_is_read(self):
        self.assertEqual(self.with_work_check("push", {1: [482], 2: [482, 470]}, "2")["source"]["pull_requests"], [482, 470])
        self.assertEqual(self.with_work_check("push", {1: [482], 2: [482, 470]}, "1")["source"]["pull_requests"], [482])

    def test_without_work_checks_record_the_work_is_unavailable(self):
        result = build(FakeGitHub(ALL), environment(GITHUB_EVENT_NAME="push"))
        self.assertEqual((result["source"]["work"], result["source"]["pull_requests"]), (UNAVAILABLE, UNAVAILABLE))


class HardwareResults(unittest.TestCase):
    """hardware_tests: each GPU unit's hardware run's results in the shape the release lists them ({rid: [{file,
    sha256, origin, runs, counts}]}, eng/work/release.py hardware_entry), each file copied into the results folder for
    the archive: a unit run here, this run's own newest upload up to this attempt; a reused one, its proof's artifact
    the plan pinned, as the record job read it (.github/actions/ci-proof-read); anything else "unavailable"."""
    RUN = 51094888603
    PIN = {"name": "hardware-tests-win-x64-2", "run_id": str(PROOF_RUN), "artifact_id": 7700001,
           "digest": "sha256:" + "e" * 64, "expires_at": "2099-12-31T00:00:00Z", "origin_run": PROOF_RUN,
           "origin_attempt": 2, "origin_sha": PROOF_SHA}
    REUSED = {"job": "gpu-windows", "gate": True, "scheduled": False, "matrix": None,
              "hit": {"run_id": str(PROOF_RUN), "attempt": "2", "sha": PROOF_SHA}}

    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())
        self.addCleanup(shutil.rmtree, self.folder, True)  # a subtest may remove it first
        self.read, self.results = self.folder / "hardware-read", self.folder / "results"
        self.results.mkdir()

    @staticmethod
    def results_file(root, rid, run, attempt, origin=None):
        """A hardware results artifact: two methods on the hardware run, one passed, one failed."""
        root.mkdir(parents=True)
        (root / f"hardware-tests-{rid}.json").write_text(json.dumps({
            "schema": 1, "target": rid, "run": {"id": run, "attempt": attempt},
            "tests": [{"method": "A", "outcome": "passed", "runs": {"hardware": {}}},
                      {"method": "B", "outcome": "failed", "runs": {"hardware": {}}}]}))
        if origin is not None:
            (root / "origin.json").write_text(json.dumps(origin))

    def record_of(self, units, hardware=None, names=()):
        units = {**load("artifacts/ci-plan-1/plan.json")["units"], **units}
        Plans.plan_folder(self, self.folder, units=units, **({} if hardware is None else {"hardware": hardware}))
        return record.build_record(environment(), FakeGitHub(ALL | set(names), folder=self.folder), WORKFLOW,
                                   load("needs.json"), self.results, None, self.read)

    def test_a_unit_run_here_lists_its_newest_own_upload_and_a_reused_one_its_proofs_pinned_artifact(self):
        for attempt in (1, 2):
            self.results_file(self.folder / f"hardware-tests-linux-x64-{attempt}", "linux-x64", self.RUN, attempt)
        self.results_file(self.read / self.PIN["name"], "win-x64", PROOF_RUN, 2,
                          origin={"run": PROOF_RUN, "attempt": 2, "sha": PROOF_SHA})
        result = self.record_of({"gpu-windows": self.REUSED}, {"gpu-windows": self.PIN},
                                {"hardware-tests-linux-x64-1", "hardware-tests-linux-x64-2"})
        own, reused = f"hardware-tests-linux-x64-{self.RUN}-1.json", f"hardware-tests-win-x64-{PROOF_RUN}-2.json"
        self.assertEqual(result["hardware_tests"], {
            "linux-x64": [{"file": own, "sha256": hashlib.sha256((self.results / own).read_bytes()).hexdigest(),
                           "origin": {"run": self.RUN, "attempt": 1, "sha": result["source"]["checkout"]},
                           "runs": ["hardware"], "counts": {"failed": 1, "passed": 1}}],
            "win-x64": [{"file": reused, "sha256": hashlib.sha256((self.results / reused).read_bytes()).hexdigest(),
                         "origin": {"run": PROOF_RUN, "attempt": 2, "sha": PROOF_SHA},
                         "runs": ["hardware"], "counts": {"failed": 1, "passed": 1}}]},
            "attempt 1 reads its own attempt's upload, never attempt 2's")
        self.assertEqual(sorted(path.name for path in self.results.iterdir()), [own, reused])

    def test_results_not_pinned_or_not_read_and_verified_are_unavailable(self):
        """A plan from before the pins, or a pinned read that failed verification in the job: a gap in the record. (A pin
        the plan cannot make is no proof: the unit runs here, plan.py.)"""
        proof = {"run": PROOF_RUN, "attempt": 2, "sha": PROOF_SHA}
        cases = {
            "a plan from before it pinned them": (None, proof, 2),
            "the read never finished its checks": ({"gpu-windows": self.PIN}, None, 2),
            "the file names another attempt": ({"gpu-windows": self.PIN}, proof, 1),
        }
        for case, (hardware, origin, attempt) in cases.items():
            with self.subTest(case=case):
                shutil.rmtree(self.folder)
                self.setUp()
                self.results_file(self.read / self.PIN["name"], "win-x64", PROOF_RUN, attempt, origin=origin)
                result = self.record_of({"gpu-windows": self.REUSED}, hardware)
                self.assertEqual(result["hardware_tests"]["win-x64"], UNAVAILABLE)
                self.assertEqual(list(self.results.iterdir()), [])

    def test_a_unit_run_here_that_uploaded_nothing_is_unavailable_and_a_record_without_a_plan_has_none(self):
        self.assertEqual(self.record_of({})["hardware_tests"], {"linux-x64": UNAVAILABLE, "win-x64": UNAVAILABLE})
        self.assertEqual(build(FakeGitHub(set()))["hardware_tests"], UNAVAILABLE)


class ReuseEvidence(unittest.TestCase):
    """Beside a reused unit's origin (`from`, unchanged), only what is known: the proof key the plan compared (`key`),
    the tree GitHub gives for the proof's own commit (`from_tree`), each artifact restored from the proof with the
    plan's pin (`restored`) and a GPU unit's hardware results read in place with theirs (`hardware_pin`); a unit run
    here names the one job that ran it (`job_id`, `job_conclusion`). Each is absent when its source lacks it, and none
    is ever taken from another run, job or commit."""
    UID = "rust-gate/Linux"
    KEY, OTHER_KEY = "c" * 64, "d" * 64
    PROOF_TREE = "7" * 40
    PIN = {"name": "evidence-rust-Linux", "run_id": str(PROOF_RUN), "unit": UID,
           "from": {"run": PROOF_RUN, "attempt": 1, "sha": PROOF_SHA}, "artifact_id": 901,
           "digest": "sha256:" + "a" * 64, "expires_at": "2099-12-31T00:00:00Z"}

    @staticmethod
    def plan_needs(plan, keys):
        """needs.json with the plan job's outputs as toJSON(needs) carries them: `keys` and `units`, each a JSON string,
        `units` the hits of `plan`'s units."""
        needs = load("needs.json")
        units = {uid: {"job": unit["job"], "gate": unit["gate"], "scheduled": unit["scheduled"], "hit": unit["hit"]}
                 for uid, unit in plan["units"].items()}
        needs["plan"] = {"result": "success", "outputs": {"keys": json.dumps(keys), "units": json.dumps(units)}}
        return needs

    def record_of(self, *, trees=None, needs=None, env=None, **plan):
        """The record of run 1657 with its plan changed as given; trees: {commit: tree} GitHub gives (default: the
        proof's commit and this run's checkout)."""
        if trees is None:
            trees = {PROOF_SHA: self.PROOF_TREE, "e70729f2f4f900527a8cdbdd178b6b0c769f3216": TREE}
        with tempfile.TemporaryDirectory() as folder:
            Plans.plan_folder(self, folder, **plan)
            github = FakeGitHub(ALL, folder=folder, tree=trees)
            return build(github, env, needs=needs), github

    def test_a_reused_unit_keeps_its_key_tree_and_pinned_artifacts_beside_its_origin(self):
        plan = load("artifacts/ci-plan-1/plan.json")
        result, github = self.record_of(needs=self.plan_needs(plan, {self.UID: self.KEY}), restore=[self.PIN])
        unit = result["units"][self.UID]
        self.assertEqual(unit["from"], {"run": PROOF_RUN, "attempt": 1, "sha": PROOF_SHA})
        self.assertEqual((unit["key"], unit["from_tree"]), (self.KEY, self.PROOF_TREE))
        self.assertEqual(unit["restored"], [{"name": "evidence-rust-Linux", "artifact_id": 901,
                                             "digest": "sha256:" + "a" * 64, "from": self.PIN["from"]}])
        self.assertNotIn("hardware_pin", unit)
        for absent in ("job_id", "job_conclusion"):
            self.assertNotIn(absent, unit, "the consuming run's skipped rust-gate job is never the proof's")
        self.assertNotIn("restored", result["units"]["rust-gate/Windows"], "another unit's restore is not its own")
        self.assertEqual(github.trees_read.count(PROOF_SHA), 1, "one read per commit, whatever the units sharing it")

    def test_what_the_sources_lack_is_absent(self):
        plan = load("artifacts/ci-plan-1/plan.json")
        def without(*fields):
            return {key: value for key, value in self.PIN.items() if key not in fields}

        older = copy.deepcopy(plan["units"])
        older[self.UID]["hit"] = {key: value for key, value in older[self.UID]["hit"].items() if key != "sha"}
        # Each case but run 1657's own (its plan restored nothing) gives the unit a restore entry the record must leave
        # out: one without a digest, without an artifact id, without either (a plan from before the pins), without its
        # origin, or another unit's pinned one.
        windows = dict(self.PIN, unit="rust-gate/Windows", name="evidence-rust-Windows")
        cases = {
            "the needs carry no plan outputs (run 1657's)": dict(),
            "the needs are unavailable": dict(needs=UNAVAILABLE, restore=[without("digest")]),
            "the plan output is not JSON": dict(needs=dict(load("needs.json"), plan={"outputs": {"keys": "{x"}}),
                                                restore=[without("artifact_id")]),
            "a plan from before the pins": dict(restore=[without("artifact_id", "digest")]),
            "GitHub gives no tree for the proof's commit": dict(trees={}, restore=[without("from"), windows]),
        }
        for case, changes in cases.items():
            with self.subTest(case=case):
                unit = self.record_of(**changes)[0]["units"][self.UID]
                self.assertEqual(unit["from"], {"run": PROOF_RUN, "attempt": 1, "sha": PROOF_SHA})
                self.assertNotIn("restored", unit)
                self.assertNotIn("key", unit)
                if case == "GitHub gives no tree for the proof's commit":
                    self.assertNotIn("from_tree", unit)
        result, github = self.record_of(units=older)
        self.assertEqual(result["units"][self.UID]["from"], {"run": PROOF_RUN, "attempt": 1, "sha": None})
        self.assertNotIn("from_tree", result["units"][self.UID], "a manifest that records no commit has no tree")
        self.assertEqual(github.trees_read.count(None), 0)

    def test_a_key_from_a_plan_that_did_not_find_this_hit_is_never_taken(self):
        """A rerun whose plan job planned again (its outputs) but whose ci-plan upload is the earlier attempt's: the
        output plan found another proof, so its key is not the one compared for this hit."""
        plan = load("artifacts/ci-plan-1/plan.json")
        other = copy.deepcopy(plan)
        other["units"][self.UID]["hit"] = dict(other["units"][self.UID]["hit"], run_id="50999999999")
        result, _ = self.record_of(needs=self.plan_needs(other, {self.UID: self.OTHER_KEY}),
                                   env=environment(GITHUB_RUN_ATTEMPT="2"))
        self.assertNotIn("key", result["units"][self.UID])
        result, _ = self.record_of(needs=self.plan_needs(plan, {self.UID: "not a key"}))
        self.assertNotIn("key", result["units"][self.UID])

    def test_a_rerun_reusing_a_proof_whose_artifacts_an_earlier_attempt_made(self):
        """Attempt 2 of this run reads attempt 1's plan, whose plan job it did not rerun (its outputs are attempt 1's).
        The GPU unit's proof was saved by attempt 3 of its run (gpu-proof-save rerun alone), its hardware results
        uploaded by attempt 2: the record keeps the unit's origin as the proof's attempt and each pin's own maker."""
        plan = load("artifacts/ci-plan-1/plan.json")
        units = copy.deepcopy(plan["units"])
        units["gpu-windows"] = dict(HardwareResults.REUSED, hit={"run_id": str(PROOF_RUN), "attempt": "3",
                                                                 "sha": PROOF_SHA, "result": "success", "outputs": {},
                                                                 "artifacts": []})
        made = {"run": PROOF_RUN, "attempt": 2, "sha": PROOF_SHA}
        restored = dict(self.PIN, unit="gpu-windows", name="hardware-tests-win-x64-2", base="hardware-tests-win-x64",
                        **{"from": made})
        changed = dict(plan, units=units)
        result, _ = self.record_of(needs=self.plan_needs(changed, {"gpu-windows": self.KEY}),
                                   env=environment(GITHUB_RUN_ATTEMPT="2"), units=units, restore=[restored],
                                   hardware={"gpu-windows": HardwareResults.PIN})
        unit = result["units"]["gpu-windows"]
        self.assertEqual((unit["result"], unit["from"]), ("reused", {"run": PROOF_RUN, "attempt": 3, "sha": PROOF_SHA}))
        self.assertEqual((unit["key"], unit["from_tree"]), (self.KEY, self.PROOF_TREE))
        self.assertEqual(unit["restored"], [{"name": "hardware-tests-win-x64-2", "artifact_id": 901,
                                             "digest": "sha256:" + "a" * 64, "from": made}])
        self.assertEqual(unit["hardware_pin"], {"name": "hardware-tests-win-x64-2", "artifact_id": 7700001,
                                                "digest": "sha256:" + "e" * 64, "from": made})
        self.assertNotIn("job_id", unit, "the consuming run's gpu-windows jobs are never the proof's")

    def test_a_pull_request_proof_s_merge_commit_tree_is_never_its_head_s(self):
        """Run 1657 is a pull request run: its checkout is the merge commit GitHub made, its head another commit. A
        proof saved by such a run records the merge commit; when GitHub gives no tree for it, there is none, never the
        head's or this run's."""
        head, checkout = "e7f7c0f0c46bcc84ea09c980ef19f05078e5b407", "e70729f2f4f900527a8cdbdd178b6b0c769f3216"
        result, github = self.record_of(trees={head: "1" * 40, checkout: TREE})
        self.assertEqual(result["source"]["tree"], TREE)
        for uid in ("rust-gate/Linux", "rust-gate/Windows", "rust-gate/macOS"):
            with self.subTest(unit=uid):
                self.assertNotIn("from_tree", result["units"][uid])
        self.assertEqual([commit for commit in github.trees_read if commit != checkout], [PROOF_SHA],
                         "the proof's tree is asked for its own commit only")

    def test_a_probe_s_key_is_its_plans_own(self):
        """probe-1674's plan.json records each unit's key: a unit it reused keeps that key, whatever the needs say."""
        probe = json.loads((PROBE_1674 / "plan.json").read_text(encoding="utf-8"))
        uid = "target-tests/linux-x64"
        probe["units"][uid].update(scheduled=False, hit={"run_id": str(PROOF_RUN), "attempt": "1", "sha": PROOF_SHA,
                                                         "result": "success", "outputs": {}, "artifacts": []})
        result, _ = self.record_of(needs=self.plan_needs(probe, {uid: self.OTHER_KEY}),
                                   env=environment(GITHUB_EVENT_NAME="workflow_dispatch"), **probe)
        self.assertEqual(result["units"][uid]["key"], probe["units"][uid]["key"])
        self.assertEqual(result["units"][uid]["from_tree"], self.PROOF_TREE)

    def test_a_signing_unit_with_a_proof_that_runs_on_a_push_carries_its_own_job_only(self):
        """On a push a signing unit (windows, `signs: true`) is scheduled even with a proof hit (plan.py): it runs and
        signs afresh here, restoring only its proven tests' artifacts. Its entry carries its own job's result, id and
        conclusion, never the proof's key, tree or pins; `from` (unchanged) still names the hit's origin."""
        plan, proof = load("artifacts/ci-plan-1/plan.json"), "f" * 40  # not the reused Rust gate's commit
        units = copy.deepcopy(plan["units"])
        units["windows"].update(scheduled=True, hit={"run_id": str(PROOF_RUN), "attempt": "1", "sha": proof,
                                                     "result": "success", "outputs": {},
                                                     "artifacts": ["evidence-windows-1"]})
        restore = [dict(self.PIN, unit="windows", name="evidence-windows-1", base="evidence-windows",
                        **{"from": {"run": PROOF_RUN, "attempt": 1, "sha": proof}})]
        result, github = self.record_of(needs=self.plan_needs(dict(plan, units=units), {"windows": self.KEY}),
                                        env=environment(GITHUB_EVENT_NAME="push"), units=units, restore=restore)
        unit = result["units"]["windows"]
        self.assertEqual((unit["result"], unit["job_id"], unit["job_conclusion"]), ("success", 157775178100, "success"))
        self.assertEqual(unit["from"], {"run": PROOF_RUN, "attempt": 1, "sha": proof})
        for absent in ("key", "from_tree", "restored", "hardware_pin"):
            self.assertNotIn(absent, unit)
        self.assertNotIn(proof, github.trees_read, "no proof's tree is read for a unit that ran here")

    def test_a_unit_run_here_names_its_one_job_only(self):
        """A unit whose job calls a workflow (run 1657's gpu-linux: gpu-linux / prepare, gpu-linux / linux, ...) has no
        one job: none is named. Two jobs of one name map to neither, so the unit names none; a job still running has an
        id and no conclusion yet."""
        result = build(FakeGitHub(ALL))
        self.assertEqual(result["units"]["gpu-linux"]["result"], "failure")
        self.assertNotIn("job_id", result["units"]["gpu-linux"])
        self.assertEqual((result["units"]["windows"]["job_id"], result["units"]["windows"]["job_conclusion"]),
                         (157775178100, "success"))
        jobs = copy.deepcopy(load("jobs.json"))
        twice = dict(next(entry for entry in jobs if entry["name"] == "windows"), id=157775178999)
        self.assertNotIn("job_id", build(FakeGitHub(ALL, jobs=jobs + [twice]))["units"]["windows"])
        next(entry for entry in jobs if entry["name"] == "windows").update(status="in_progress", conclusion=None)
        running = build(FakeGitHub(ALL, jobs=jobs))["units"]["windows"]
        self.assertEqual(running["job_id"], 157775178100)
        self.assertNotIn("job_conclusion", running)


class PartialRecord(unittest.TestCase):
    """--parts run,source: the run and source parts alone, from the same functions, for eng/test-ledger.py's source
    facts before the record job runs."""

    class Counting(FakeGitHub):
        def jobs(self, run_id, attempt):
            self.jobs_read = True
            return super().jobs(run_id, attempt)

    def test_the_parts_are_the_whole_records_own(self):
        github = self.Counting(ALL)
        partial = record.build_record(environment(), github, None, None, parts=["run", "source"])
        whole = build(FakeGitHub(ALL))
        self.assertEqual(list(partial), ["schema", "run", "source"])
        self.assertEqual((partial["schema"], partial["run"], partial["source"]), (whole["schema"], whole["run"], whole["source"]))
        self.assertFalse(hasattr(github, "jobs_read"), "the jobs are not read")
        self.assertNotIn("gate-1", github.downloads, "the gate is not read")

    def test_the_ledger_takes_its_source_facts_from_the_partial_file(self):
        partial = record.build_record(environment(), FakeGitHub(ALL), None, None, parts=["run", "source"])
        spec = importlib.util.spec_from_file_location("test_ledger", Path(__file__).resolve().parent / "test-ledger.py")
        test_ledger = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(test_ledger)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "ci-record-source.json"
            path.write_text(json.dumps(partial, indent=1) + "\n")
            facts = test_ledger.facts(test_ledger.read_json(path, "a run record"), path)
        self.assertEqual(facts, {"attempt": 1, "commit": "e70729f2f4f900527a8cdbdd178b6b0c769f3216",
                                 "date": "2026-12-22T15:23:33Z", "pr": 308, "run": 51094888603, "work": UNAVAILABLE})

    def test_only_run_and_source_can_be_asked_for_and_never_with_results(self):
        self.assertEqual(record.read_parts("source, run"), ["run", "source"])
        self.assertEqual(record.read_parts("run"), ["run"])
        for wrong in ("run,jobs", "", "run,run"):
            with self.subTest(parts=wrong), self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
                record.main(["--output", "x.json", "--parts", wrong])
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
            record.main(["--output", "x.json", "--parts", "run,source", "--results", "folder"])
        with self.assertRaises(SystemExit), contextlib.redirect_stderr(io.StringIO()):
            record.main(["--output", "x.json", "--parts", "run,source", "--hardware", "folder"])


class ResultFiles(unittest.TestCase):
    def test_present_files_are_listed_by_name(self):
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "tests-linux-x64").mkdir()
            Path(folder, "tests-linux-x64", "tests-linux-x64.json").write_text("{}")
            Path(folder, "coverage-linux-x64.json").write_text(json.dumps({"covered": 11597, "testable": 12056}))
            Path(folder, "coverage-win-x64.json").write_text("unreadable")
            Path(folder, "rust-coverage-linux-x64.json").write_text("{}")
            Path(folder, "diagnostics-macos.json").write_text("{}")
            Path(folder, "test-ledger.json").write_text("{}")
            result = build(FakeGitHub(ALL), results=folder)
        self.assertEqual(result["tests"], {"linux-x64": "tests-linux-x64.json"})
        self.assertEqual(result["coverage"], {
            "linux-x64": {"covered": 11597, "testable": 12056, "file": "coverage-linux-x64.json"},
            "win-x64": {"covered": UNAVAILABLE, "testable": UNAVAILABLE, "file": "coverage-win-x64.json"}})
        self.assertEqual(result["recordings"], {"macos": "diagnostics-macos.json"})
        self.assertEqual(result["ledger"], "test-ledger.json")

    def test_the_results_folder_is_read_beside_this_run_s_rust_evidence(self):
        """A run that lists Rust gate evidence (run here or restored) still names the .NET results and the ledger the
        results folder holds: each evidence download is read for its rust-*.json alone, and the results folder is read
        as itself, never as the last evidence folder downloaded (every download succeeds, as in push run 52265384311),
        nor skipped when the last one listed cannot be downloaded."""
        coverage = {"covered": 3, "testable": 4}
        for case, downloaded in (("every download succeeds", ("linux-x64", "win-x64")),
                                 ("the last one listed is not downloaded", ("linux-x64",))):
            with self.subTest(case), tempfile.TemporaryDirectory() as artifacts, \
                    tempfile.TemporaryDirectory() as results:
                for rid in downloaded:
                    evidence = Path(artifacts, f"evidence-rust-{rid}-1")
                    evidence.mkdir()
                    (evidence / f"rust-tests-{rid}.json").write_text(json.dumps({"target": rid, "tests": []}))
                    (evidence / f"rust-coverage-{rid}.json").write_text(json.dumps(coverage))
                for rid in ("linux-x64", "win-x64"):
                    Path(results, f"tests-{rid}.json").write_text("{}")
                Path(results, "test-ledger.json").write_text("{}")
                result = build(FakeGitHub(ALL | {"evidence-rust-linux-x64-1", "evidence-rust-win-x64-1"},
                                          folder=artifacts), results=results)
                rust_tests = {rid: f"rust-tests-{rid}.json" for rid in downloaded}
                rust_coverage = {rid: dict(coverage, file=f"rust-coverage-{rid}.json") for rid in downloaded}
                if "win-x64" not in downloaded:
                    rust_tests["evidence-rust-win-x64-1"] = rust_coverage["evidence-rust-win-x64-1"] = UNAVAILABLE
                self.assertEqual(result["tests"], {"linux-x64": "tests-linux-x64.json", "win-x64": "tests-win-x64.json"})
                self.assertEqual(result["ledger"], "test-ledger.json")
                self.assertEqual(result["rust_tests"], rust_tests)
                self.assertEqual(result["rust_coverage"], rust_coverage)

    def test_each_rust_target_s_test_results_come_from_its_gate_evidence(self):
        with tempfile.TemporaryDirectory() as folder:
            for artifact, rid in (("evidence-rust-linux-arm64-1", "linux-arm64"), ("evidence-rust-win-arm64-1", "win-arm64")):
                Path(folder, artifact).mkdir()
                Path(folder, artifact, f"rust-coverage-{rid}.json").write_text(json.dumps({"covered": 3, "testable": 4}))
                Path(folder, artifact, f"rust-tests-{rid}.json").write_text(json.dumps({"target": rid, "tests": []}))
            Path(folder, "evidence-rust-osx-x64-1").mkdir()
            Path(folder, "evidence-rust-osx-x64-1", "rust-tests-osx-x64.json").write_text("{ not json")
            github = FakeGitHub(ALL | {"evidence-rust-linux-arm64-1", "evidence-rust-win-arm64-1", "evidence-rust-osx-x64-1",
                                       "evidence-rust-linux-x64-1"}, folder=folder)
            result = build(github)
        self.assertEqual(result["rust_tests"], {"linux-arm64": "rust-tests-linux-arm64.json",
                                                "win-arm64": "rust-tests-win-arm64.json", "osx-x64": UNAVAILABLE,
                                                "evidence-rust-linux-x64-1": UNAVAILABLE})
        self.assertEqual(sorted(result["rust_coverage"]), ["evidence-rust-linux-x64-1", "linux-arm64", "win-arm64"])

    def test_each_rust_leg_s_evidence_is_the_newest_up_to_this_attempt(self):
        """Each attempt that runs a Rust gate leg uploads its evidence as evidence-rust-<leg>-<attempt>: the record reads
        the newest up to its own attempt, so a leg this attempt did not rerun keeps its earlier upload, and neither an
        earlier upload of a rerun leg nor a later attempt's is read."""
        with tempfile.TemporaryDirectory() as folder:
            for artifact, covered in (("evidence-rust-linux-arm64-1", 1), ("evidence-rust-linux-arm64-2", 2),
                                      ("evidence-rust-linux-arm64-3", 3), ("evidence-rust-win-x64-1", 4)):
                Path(folder, artifact).mkdir()
                rid = "win-x64" if "win-x64" in artifact else "linux-arm64"
                Path(folder, artifact, f"rust-coverage-{rid}.json").write_text(json.dumps({"covered": covered, "testable": 9}))
            github = FakeGitHub(ALL | {"evidence-rust-linux-arm64-1", "evidence-rust-linux-arm64-2",
                                       "evidence-rust-linux-arm64-3", "evidence-rust-win-x64-1"}, folder=folder)
            result = build(github, environment(GITHUB_RUN_ATTEMPT="2"))
        self.assertEqual(result["rust_coverage"], {
            "linux-arm64": {"covered": 2, "testable": 9, "file": "rust-coverage-linux-arm64.json"},
            "win-x64": {"covered": 4, "testable": 9, "file": "rust-coverage-win-x64.json"}})
        self.assertEqual(sorted(name for name in github.downloads if name.startswith("evidence-rust-")),
                         ["evidence-rust-linux-arm64-2", "evidence-rust-win-x64-1"])

    def test_a_two_pass_rust_leg_and_a_failed_one_each_give_their_results_file_and_no_raw_file(self):
        """The win-arm64 leg's evidence holds both passes' raw files (msvc and rust-lld: test list and JUnit report) and
        the monikers report beside its results and coverage record; a leg whose tests failed holds its results file and
        no coverage record (eng/rust-checks.sh writes that only for a passing coverage pass). The record names each
        target's results file, whatever its outcomes, and none of the raw files."""
        with tempfile.TemporaryDirectory() as folder:
            two = Path(folder, "evidence-rust-win-arm64-1")
            two.mkdir()
            for name in ("msvc", "rust-lld"):
                (two / f"{name}.nextest-list.json").write_text(json.dumps({"test-count": 0, "rust-suites": {}}))
                (two / f"{name}.junit.xml").write_text("<testsuites/>")
            (two / "rust-monikers.json").write_text(json.dumps({"schema": 1, "tests": {}}))
            (two / "rust-coverage-win-arm64.lcov").write_text("TN:\n")
            (two / "rust-coverage-win-arm64.json").write_text(json.dumps({"covered": 3, "testable": 4}))
            run = lambda outcome: {"attempts": [{"attempt": 1, "outcome": outcome}], "cases": [], "origin": None,
                                   "outcome": outcome, "skip-reason": None}
            (two / "rust-tests-win-arm64.json").write_text(json.dumps({"target": "win-arm64", "tests": [
                {"project": "denice-core", "method": "version::tests::higher_height_wins", "monikers": [],
                 "outcome": "passed", "runs": {"msvc": run("passed"), "rust-lld": run("passed")}}]}))
            failed = Path(folder, "evidence-rust-linux-x64-1")
            failed.mkdir()
            (failed / "coverage.nextest-list.json").write_text(json.dumps({"test-count": 0, "rust-suites": {}}))
            (failed / "coverage.junit.xml").write_text("<testsuites/>")
            (failed / "rust-monikers.json").write_text(json.dumps({"schema": 1, "tests": {}}))
            (failed / "rust-tests-linux-x64.json").write_text(json.dumps({"target": "linux-x64", "tests": [
                {"project": "denice-core", "method": "version::tests::higher_height_wins", "monikers": [],
                 "outcome": "failed", "runs": {"coverage": run("failed")}}]}))
            result = build(FakeGitHub(ALL | {"evidence-rust-win-arm64-1", "evidence-rust-linux-x64-1"}, folder=folder))
        self.assertEqual(result["rust_tests"], {"win-arm64": "rust-tests-win-arm64.json",
                                                "linux-x64": "rust-tests-linux-x64.json"})
        self.assertEqual(sorted(result["rust_coverage"]), ["win-arm64"])

    def test_coverage_records_and_recordings_come_from_this_runs_artifacts(self):
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "coverage-json-linux-x64").mkdir()
            Path(folder, "coverage-json-linux-x64", "coverage-linux-x64.json").write_text(json.dumps({"covered": 5, "testable": 8}))
            Path(folder, "diagnostics-linux").mkdir()
            Path(folder, "diagnostics-linux", "diagnostics-linux.json").write_text("{}")
            Path(folder, "evidence-rust-linux-arm64-1").mkdir()
            Path(folder, "evidence-rust-linux-arm64-1", "rust-coverage-linux-arm64.lcov").write_text("")
            Path(folder, "evidence-rust-linux-arm64-1", "rust-coverage-linux-arm64.json").write_text(json.dumps({"covered": 3, "testable": 4}))
            # coverage-json-win-x64, diagnostics-macos and evidence-rust-win-x64-1 are in the run but cannot be downloaded.
            github = FakeGitHub(ALL | {"coverage-json-linux-x64", "coverage-json-win-x64", "diagnostics-linux",
                                       "diagnostics-macos", "evidence-rust-linux-arm64-1", "evidence-rust-win-x64-1"}, folder=folder)
            result = build(github)
        self.assertEqual(result["coverage"], {
            "linux-x64": {"covered": 5, "testable": 8, "file": "coverage-linux-x64.json"},
            "win-x64": {"covered": UNAVAILABLE, "testable": UNAVAILABLE, "file": "coverage-win-x64.json"}})
        self.assertEqual(result["recordings"], {"linux": "diagnostics-linux.json", "macos": UNAVAILABLE})
        self.assertEqual(result["rust_coverage"], {
            "linux-arm64": {"covered": 3, "testable": 4, "file": "rust-coverage-linux-arm64.json"},
            "evidence-rust-win-x64-1": UNAVAILABLE})

    def test_a_probe_of_two_scripts_lists_each_scripts_sidecar(self):
        """eng/run-diagnostics.sh with several scripts: 001/ and 002/ each hold a diagnostics-linux.json (the layout
        validate.attempts_in reads), in the artifact and in the gathered results alike."""
        with tempfile.TemporaryDirectory() as folder, tempfile.TemporaryDirectory() as results:
            for script in ("001", "002"):
                for where in (Path(folder, "diagnostics-linux", script), Path(results, script)):
                    where.mkdir(parents=True)
                    (where / "diagnostics-linux.json").write_text(json.dumps({"os": "linux"}))
            Path(folder, "diagnostics-linux", "scripts.txt").write_text("a\nb\n")
            Path(folder, "diagnostics-macos").mkdir()
            Path(folder, "diagnostics-macos", "diagnostics-macos.json").write_text("{ not json")
            github = FakeGitHub(ALL | {"diagnostics-linux", "diagnostics-macos"}, folder=folder)
            from_artifacts = build(github)["recordings"]
            from_both = build(github, results=results)["recordings"]
        expected = {"linux/001": "001/diagnostics-linux.json", "linux/002": "002/diagnostics-linux.json",
                    "macos": UNAVAILABLE}
        self.assertEqual(from_artifacts, expected)
        self.assertEqual(from_both, expected)

    def test_unlisted_artifacts_make_coverage_and_recordings_unavailable(self):
        result = build(FakeGitHub(None))
        self.assertEqual((result["coverage"], result["rust_coverage"], result["recordings"]), (UNAVAILABLE,) * 3)


class Ledger(unittest.TestCase):
    """The record's ledger entry, from the ledger job's result and this run's artifact list, never from whether the
    record job's download worked: an uploaded ledger that cannot be downloaded is lost ("unavailable"), never none. Each
    attempt's ledger job uploads its own, test-ledger-<attempt>: only this attempt's counts."""

    def ledger(self, result, names, present, attempt=1):
        needs = dict(load("needs.json"), ledger={"result": result, "outputs": {}}) if result else load("needs.json")
        with tempfile.TemporaryDirectory() as folder:
            if present:
                Path(folder, "test-ledger.json").write_text("{}")
            found = build(FakeGitHub(names), env=environment(GITHUB_RUN_ATTEMPT=str(attempt)), results=folder, needs=needs)
        return found["ledger"], found["ledger_job"]

    def test_the_ledger_job_s_result_and_the_artifact_list_decide(self):
        listed = ALL | {"test-ledger-1"}
        cases = [
            ("success", listed, True, "test-ledger.json", {"result": "success", "uploaded": True}),
            ("success", listed, False, UNAVAILABLE, {"result": "success", "uploaded": True}),
            ("failure", listed, False, UNAVAILABLE, {"result": "failure", "uploaded": True}),
            ("success", None, False, UNAVAILABLE, {"result": "success", "uploaded": UNAVAILABLE}),
            ("failure", ALL, False, None, {"result": "failure", "uploaded": False}),
            ("cancelled", ALL, False, None, {"result": "cancelled", "uploaded": False}),
            ("skipped", listed, False, None, {"result": "skipped", "uploaded": True}),
            ("skipped", None, False, None, {"result": "skipped", "uploaded": UNAVAILABLE}),
            (None, None, False, UNAVAILABLE, {"result": UNAVAILABLE, "uploaded": UNAVAILABLE}),
        ]
        for result, names, present, ledger, job in cases:
            with self.subTest(result=result, names=names, present=present):
                self.assertEqual(self.ledger(result, names, present), (ledger, job))

    def test_only_this_attempt_s_ledger_counts(self):
        """A later attempt whose ledger job uploaded nothing (it wrote no ledger, or was not rerun) has no ledger of its
        own: the earlier attempt's test-ledger-1, or the old name test-ledger, is never this attempt's."""
        for names in (ALL | {"test-ledger-1"}, ALL | {"test-ledger"}, ALL | {"test-ledger-3"}):
            with self.subTest(names=names):
                self.assertEqual(self.ledger("success", names, False, attempt=2),
                                 (None, {"result": "success", "uploaded": False}))
        self.assertEqual(self.ledger("success", ALL | {"test-ledger-1", "test-ledger-2"}, True, attempt=2),
                         ("test-ledger.json", {"result": "success", "uploaded": True}))

    def test_a_lost_ledger_is_a_gap_for_the_next_build_s_history(self):
        spec = importlib.util.spec_from_file_location("ledger_history", Path(__file__).resolve().parent / "ledger-history.py")
        history = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(history)
        ledger, _ = self.ledger("success", ALL | {"test-ledger-1"}, False)
        with tempfile.TemporaryDirectory() as folder:
            Path(folder, "ci-record.json").write_text(json.dumps({"schema": 1, "run": {"id": 7, "attempt": 1},
                                                                  "ledger": ledger}))

            class Artifacts:
                def download(self, run_id, name):
                    return folder

            run = {"id": 7, "head_sha": "a" * 40, "created_at": "2026-12-26T09:00:00Z", "run_number": 3}
            found = history.attempt_candidate(Artifacts(), run, 1, [{"name": "ci-record-1", "expired": False}])
        self.assertEqual(found["status"], history.LOST)


ROOT = Path(__file__).resolve().parents[1]
# A working push of today's ci.yml in which every unit of the stage runs (no proof reused, so nothing is restored), as
# GitHub names its jobs: each skipped job, a matrix job with no leg and a skipped called workflow under its own name.
# The Rust gate runs one leg per target, named by its matrix values as GitHub named them in probes 51924480630 and
# 51925209180 ("rust-gate (win-arm64, windows-11-arm)"); the two Mac legs run from fast on, so a working push has four.
WORKING_PUSH = [
    "plan", "restore", "version", "macos", "windows", "linux-media (linux-x64, ubuntu-24.04)",
    "linux-media (linux-arm64, ubuntu-24.04-arm)", "linux",
    "target-tests (win-arm64, windows-11-arm, Arm64, Category!=GpuHardware&Category!=Proof)",
    "target-tests (linux-x64, ubuntu-24.04, X64, Category!=GpuHardware&Category!=Proof)",
    "rust-gate (win-x64, windows-latest)", "rust-gate (win-arm64, windows-11-arm)",
    "rust-gate (linux-arm64, ubuntu-24.04-arm)", "rust-gate (linux-x64, ubuntu-24.04)", "types",
    "coverage (win-x64)", "coverage (win-arm64)", "coverage (linux-x64)", "coverage (linux-arm64)", "probe-outcome",
    "work-check", "work-complete", "prepare / prepare", "ledger", "gate", "gpu-linux / prepare",
    "gpu-linux / windows-fixtures", "gpu-linux / windows", "gpu-linux / linux-fixtures", "gpu-linux / linux",
    "gpu-windows", "gpu-proof-save", "windows-start", "windows-stop", "linux-start / linux-start",
    "linux-stop / linux-stop", "requirements", "release-checks", "backmerge-checks", "devsetup-checks (Linux, ubuntu-latest)",
    "devsetup-checks (Windows, windows-latest)", "release", "release-proof-macos", "release-proof-linux",
    "release-proof-windows", "record"]
SKIPPED = {"restore", "macos", "probe-outcome", "gpu-windows", "windows-start", "windows-stop", "release", "release-proof-macos",
           "release-proof-linux", "release-proof-windows", "gpu-linux / windows-fixtures", "gpu-linux / windows"}


def working_plan(units, restore=()):
    """plan.json of a working push in which every unit of the stage was scheduled: its units, and `legs`, as plan.py
    writes them: every matrix job, with its scheduled units' matrices in the units' order, and the restore job's given
    legs."""
    stage = [unit for unit in units if "working" in unit.get("stages", ["working"])]
    legs = {}
    for unit in units:
        if "matrix" in unit:
            legs.setdefault(unit["job"], []).extend([unit["matrix"]] if unit in stage else [])
    return {"stage": "working", "legs": {**legs, "restore": list(restore)}, "units": {
        unit["id"]: {"job": unit["job"], "scheduled": True, "hit": None, "matrix": unit.get("matrix")} for unit in stage}}


def api_jobs(names, first=170000000000):
    """GitHub's jobs answer for one attempt of run 51200000000: each name a job, completed; the record job still
    running."""
    found = []
    for number, name in enumerate(names):
        skipped, running = name in SKIPPED, name == "record"
        steps = [] if skipped else [{"number": 1, "name": "Set up job", "status": "completed", "conclusion": "success",
                                     "started_at": "2026-12-26T15:00:00Z", "completed_at": "2026-12-26T15:00:05Z"}]
        found.append({"id": first + number, "name": name, "run_attempt": 1,
                      "status": "in_progress" if running else "completed",
                      "conclusion": None if running else "skipped" if skipped else "success",
                      "started_at": "2026-12-26T15:00:00Z", "completed_at": None if running else "2026-12-26T15:20:00Z",
                      "steps": steps})
    return found


def mapped_records(names, workflow, plan):
    return record.jobs_part(record.map_jobs(api_jobs(names), workflow, plan), workflow, "51200000000", plan["stage"], plan)


class JobMapping(unittest.TestCase):
    """Each GitHub job's workflow job, leg, needs, system and target, from today's ci.yml, the workflows it calls (the
    prepare workflow included) and the CI units: exact names only."""

    @classmethod
    def setUpClass(cls):
        cls.workflow = record.read_workflow(ROOT, REPOSITORY)
        cls.plan = working_plan(cls.workflow.units)
        cls.records = mapped_records(WORKING_PUSH, cls.workflow, cls.plan)

    def find(self, name):
        return next(entry for entry in self.records if entry["name"] == name)

    def test_every_job_of_todays_ci_maps_one_to_one(self):
        self.assertEqual(record.unmapped(self.records), [])
        self.assertEqual({entry["job"].split("/")[0] for entry in self.records}, set(self.workflow.jobs),
                         "every workflow job is one of this attempt's")
        self.assertEqual(len({entry["id"] for entry in self.records}), len(WORKING_PUSH))

    def test_matrix_legs_take_their_target_and_system_from_their_own_values_and_the_units(self):
        for name, expected in (("target-tests (win-arm64, windows-11-arm, Arm64, Category!=GpuHardware&Category!=Proof)",
                                ("target-tests", "windows", "win-arm64")),
                               ("rust-gate (linux-arm64, ubuntu-24.04-arm)", ("rust-gate", "linux", "linux-arm64")),
                               # One Windows ARM64 Rust job holds the MSVC and rust-lld passes: one leg of rust-gate.
                               ("rust-gate (win-arm64, windows-11-arm)", ("rust-gate", "windows", "win-arm64")),
                               ("coverage (win-arm64)", ("coverage", "windows", "win-arm64")),
                               ("devsetup-checks (Windows, windows-latest)", ("devsetup-checks", "windows", None)),
                               ("windows", ("windows", "windows", "win-x64")),
                               ("gpu-linux / linux", ("gpu-linux/linux", "linux", "linux-x64")),
                               ("plan", ("plan", None, None)), ("macos", ("macos", None, None))):
            with self.subTest(name=name):
                entry = self.find(name)
                self.assertEqual((entry["job"], entry["system"], entry["target"], entry["stage"]), (*expected, "working"))

    def test_the_prepare_workflow_and_its_dependants(self):
        prepare = self.find("prepare / prepare")
        self.assertEqual((prepare["job"], prepare["needs"]), ("prepare/prepare", []))
        self.assertIn(prepare["id"], self.find("ledger")["needs"], "ledger needs prepare: every job prepare calls")
        needed = ["plan", "macos", "windows", "linux", "restore", "gpu-windows",
                  "target-tests (win-arm64, windows-11-arm, Arm64, Category!=GpuHardware&Category!=Proof)",
                  "target-tests (linux-x64, ubuntu-24.04, X64, Category!=GpuHardware&Category!=Proof)",
                  "gpu-linux / prepare", "gpu-linux / windows-fixtures", "gpu-linux / windows", "gpu-linux / linux-fixtures",
                  "gpu-linux / linux"]
        self.assertEqual(self.find("coverage (linux-x64)")["needs"], sorted(self.find(name)["id"] for name in needed),
                         "every leg of a matrix job it needs, every job of a workflow it calls, a skipped job by its own id")

    def test_a_dependency_that_resolves_to_no_job_fails(self):
        records = mapped_records([name for name in WORKING_PUSH if name != "version"], self.workflow, self.plan)
        problems = dict(record.unmapped(records))
        self.assertEqual(self.find("windows")["needs"], sorted([self.find("version")["id"], self.find("plan")["id"]]))
        windows = next(entry for entry in records if entry["name"] == "windows")
        self.assertEqual(windows["needs"], UNAVAILABLE)
        self.assertEqual(problems["windows"], ["it needs version, which no job of this attempt is"])
        self.assertNotIn("plan", problems)

    def test_display_name_collisions_are_refused(self):
        jobs = dict(self.workflow.jobs, **{"lint": {"name": "types", "needs": "plan"}})
        workflow = record.Workflow(jobs, self.workflow.load, REPOSITORY, self.workflow.units)
        records = mapped_records(WORKING_PUSH + ["lint"], workflow, self.plan)
        types = next(entry for entry in records if entry["name"] == "types")
        self.assertEqual((types["job"], types["needs"], types["system"], types["target"]), (UNAVAILABLE,) * 4)
        self.assertEqual(types["unavailable"], ["the name 'types' is that of types and of lint: a display-name collision"])
        self.assertEqual(dict(record.unmapped(records))["lint"], ["no job of the workflow is named 'lint'"])
        twice = mapped_records(WORKING_PUSH + ["plan"], self.workflow, self.plan)
        self.assertEqual([entry["unavailable"] for entry in twice if entry["name"] == "plan"],
                         [["2 jobs of this attempt are named 'plan'"]] * 2)

    def test_each_restore_leg_maps_exactly_with_its_origin(self):
        """The restore job's legs as plan.json `legs` records them (plan.py: name, run, artifact id and digest, and an
        origin artifact's origin as three plain values): every leg, the origin ones included, is named and mapped."""
        restore = [{"name": "linux-media-linux-x64", "run_id": "78", "artifact_id": 901, "digest": "sha256:" + "a" * 64},
                   {"name": "coverage-win-x64", "run_id": "77", "artifact_id": 902, "digest": "sha256:" + "b" * 64,
                    "origin_run": 77, "origin_attempt": 1, "origin_sha": "d" * 40}]
        legs = [f"restore (linux-media-linux-x64, 78, 901, sha256:{'a' * 64})",
                f"restore (coverage-win-x64, 77, 902, sha256:{'b' * 64}, 77, 1, {'d' * 40})"]
        names = [name for name in WORKING_PUSH if name != "restore"] + legs
        records = mapped_records(names, self.workflow, working_plan(self.workflow.units, restore))
        self.assertEqual(record.unmapped(records), [])
        for name, leg in zip(legs, restore):
            entry = next(entry for entry in records if entry["name"] == name)
            self.assertEqual((entry["job"], entry["needs"]), ("restore", [self.find("plan")["id"]]))

    def test_a_plan_without_legs_leaves_its_matrix_jobs_unavailable(self):
        plan = {key: value for key, value in self.plan.items() if key != "legs"}
        problems = dict(record.unmapped(mapped_records(WORKING_PUSH, self.workflow, plan)))
        self.assertIn("plan.json records no legs, so the legs each job received are not known",
                      problems["coverage (win-x64)"][0])


PROBE_1674 = FIXTURE.parent / "probe-1674"


class ProbeBuildTargets(unittest.TestCase):
    """A probe's build unit's job takes its target from what the plan records it built (scope.rids), not from the CI
    units. probe-1674 is probe run 51924233005 (run number 1674): systems [linux-x64], tests filtered, diagnostics none.
    jobs.json holds the names GitHub gave its jobs (JARVIS ci_run); plan.json its units as the probe-outcome job's
    PROBE_UNITS shows them, each with the CI units' matrix plan.json adds, and the legs, restore and omitted entry
    plan.py writes for that request."""

    @classmethod
    def setUpClass(cls):
        cls.workflow = record.read_workflow(ROOT, REPOSITORY)

    def records(self, plan):
        names = json.loads((PROBE_1674 / "jobs.json").read_text(encoding="utf-8"))
        return {entry["name"]: entry for entry in mapped_records(names, self.workflow, plan)}

    def test_probe_1674_s_linux_job_built_linux_x64_only(self):
        plan = json.loads((PROBE_1674 / "plan.json").read_text(encoding="utf-8"))
        found = self.records(plan)
        self.assertEqual((found["linux"]["job"], found["linux"]["system"], found["linux"]["target"]),
                         ("linux", "linux", "linux-x64"), "the CI units alone would say linux-arm64")
        for name, placed in (("target-tests (linux-x64, ubuntu-24.04, X64, Category!=GpuHardware&Category!=Proof)",
                              ("linux", "linux-x64")),
                             ("linux-media (linux-x64, ubuntu-24.04)", ("linux", "linux-x64")),
                             ("gpu-linux", ("linux", "linux-x64")), ("windows", ("windows", "win-x64"))):
            with self.subTest(name=name):
                self.assertEqual((found[name]["system"], found[name]["target"]), placed)

    def test_a_build_of_several_targets_keeps_place_s_target_only_when_it_built_it(self):
        plan = json.loads((PROBE_1674 / "plan.json").read_text(encoding="utf-8"))
        for rids, target in ((["linux-arm64", "linux-x64"], "linux-arm64"), (["linux-x64", "linux-x64"], "linux-x64"),
                             ([], None)):
            with self.subTest(rids=rids):
                plan["units"]["build/linux"]["scope"]["rids"] = rids
                found = self.records(plan)["linux"]
                self.assertEqual((found["system"], found["target"]), ("linux", target))
        # Several targets, none of them the one the CI units name for the job: no guess.
        expected = {"job": "linux", "top": "linux", "matrix": None, "needs": []}
        plan["units"]["build/linux"]["scope"]["rids"] = ["linux-x64", "linux-riscv64"]
        self.assertEqual(record.placed(expected, self.workflow.units, plan), ("linux", None))

    def test_a_probe_s_rust_gate_leg_is_placed_on_its_runner_s_target(self):
        """Only linux-x64 selected: the probe runs rust-gate/linux-x64's leg, rid linux-x64 on ubuntu-24.04
        (.github/actions/ci-proof-plan/probe.py resolve), GitHub names the leg by those values, and the record places it
        on linux-x64, not linux-arm64."""
        request = record.probe.read_request("version: 1\nsource: {ref: HEAD}\nrun-type: pr\nsystems: [linux-x64]\n"
                                            "diagnostics: none")
        resolved = record.probe.resolve(request, record.load_yaml(ROOT / record.probe.CATALOG),
                                        types.SimpleNamespace(commit="a" * 40))
        plan = json.loads((PROBE_1674 / "plan.json").read_text(encoding="utf-8"))
        plan["legs"]["rust-gate"] = [unit["matrix"] for unit in resolved["units"] if unit["job"] == "rust-gate"]
        name = "rust-gate (linux-x64, ubuntu-24.04)"
        names = [job for job in json.loads((PROBE_1674 / "jobs.json").read_text(encoding="utf-8")) if job != "rust-gate"]
        found = {entry["name"]: entry for entry in mapped_records(names + [name], self.workflow, plan)}
        self.assertEqual((found[name]["job"], found[name]["system"], found[name]["target"]),
                         ("rust-gate", "linux", "linux-x64"))

    def test_an_ordinary_run_s_jobs_keep_the_ci_units_targets(self):
        """An ordinary plan's units record no scope, so the linux job keeps linux-arm64, the target it tests."""
        expected = {"job": "linux", "top": "linux", "matrix": None, "needs": []}
        plan = working_plan(self.workflow.units)
        self.assertEqual(record.placed(expected, self.workflow.units, plan), ("linux", "linux-arm64"))
        self.assertEqual(record.placed(expected, self.workflow.units, record.UNAVAILABLE), ("linux", "linux-arm64"))

class Names(unittest.TestCase):
    def test_a_static_matrix_expands_with_exclude_and_include(self):
        matrix = {"os": ["linux", "windows"], "node": [18, 20], "exclude": [{"os": "windows", "node": 18}],
                  "include": [{"os": "linux", "experimental": True}, {"os": "macos", "node": 22}]}
        legs = record.expanded(matrix, None)
        self.assertEqual(legs, [{"os": "linux", "node": 18, "experimental": True}, {"os": "linux", "node": 20, "experimental": True},
                                {"os": "windows", "node": 20}, {"os": "macos", "node": 22}])
        self.assertEqual([record.leg_display("test", leg) for leg in legs],
                         ["test (linux, 18, true)", "test (linux, 20, true)", "test (windows, 20)", "test (macos, 22)"])

    def test_a_called_jobs_name_is_evaluated_from_its_inputs(self):
        name = "${{ format('{0}-{1}', inputs.os, inputs.command == 'start' && 'start' || inputs.command == 'deallocate' && 'stop' || 'reap') }}"
        for command, shown in (("start", "linux-start"), ("Deallocate", "linux-stop"), ("reap", "linux-reap")):
            self.assertEqual(record.template(name, {"inputs": {"os": "linux", "command": command}}), shown)
        for context in ({"inputs": {"os": "linux"}}, {"inputs": {"os": "linux", "command": record.Unknown()}}):
            with self.assertRaises(record.Unknown):
                record.template(name, context)
        with self.assertRaises(record.Unknown):
            record.template("${{ toJSON(inputs.os) }}", {"inputs": {"os": "linux"}})


if __name__ == "__main__":
    unittest.main()
