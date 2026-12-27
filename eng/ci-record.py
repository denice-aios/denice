#!/usr/bin/env python3
"""ci-record.json: what happened in one attempt of a CI run (docs/feature-release-tracking-spec.html, "What happened in
this build?", 7.1). The record job of .github/workflows/ci.yml runs it last, after every other job, whatever their results.

It joins what the run already keeps: GitHub's run and its jobs and steps for this attempt, the needs of each job
(ci.yml; GitHub's API does not return them), ci-source.json (the version job), plan.json (the plan job: the units this
run considered, ran, reused or left out) and gate.json (the gate's verdicts), and, for a probe, probe-outcome.json.
The source's work items and pull requests come from work-check's record (eng/work/validate.py --record): the pull
request's Work: block, or every pull request a push or merge-queue group brings with the work each promotion or
back-merge carries; a probe's come from its request.

A part it cannot read is recorded as "unavailable"; a missing file is never recorded as a failure. A unit is a failure
only when its job reports one. It publishes job and step names, results and times only, never log text.

    python3 -IB eng/ci-record.py --output <ci-record.json> [--results <folder>]
    python3 -IB eng/ci-record.py --output <ci-record-source.json> --parts run,source

--results names a folder holding this run's tests-<rid>.json, rust-tests-<rid>.json, coverage-<rid>.json,
diagnostics-<os>.json and test-ledger.json files; each one present is listed in the record by file name.

--parts run,source writes a partial record, {"schema", "run", "source"}, from the same functions, while the run is still
going: eng/test-ledger.py --ci-record takes it for its source facts before the record job runs. It reads no gate, jobs
or results; the whole record still comes from the record job.
"""
import argparse
import importlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[1]
# Python started with -I searches no script folder; the planning modules this record shares sit in ci-proof-plan.
sys.path.insert(0, str(ROOT / ".github/actions/ci-proof-plan"))
probe = importlib.import_module("probe")
proofs = importlib.import_module("proofs")
sys.path.insert(0, str(ROOT / "eng/work"))
validate = importlib.import_module("validate")
SYSTEMS, WORKFLOW = probe.SYSTEMS, probe.WORKFLOW
gh_api, load_yaml, origin = proofs.gh_api, proofs.load_yaml, proofs.origin

SCHEMA = 1
UNAVAILABLE = "unavailable"
# The parts a partial record (--parts) may hold: what this run is and the change it builds, known before its jobs end,
# so eng/test-ledger.py can take its source facts (commit, date, run, attempt, pr, work) before the record job runs.
PARTS = ("run", "source")
# What GitHub reports for a job or step that has not finished, as the record names it.
PENDING = {"queued": "queued", "waiting": "queued", "pending": "queued", "requested": "queued", "in_progress": "running"}
# The result files the record lists by name: a target's tests (eng/test-results.py), its .NET coverage summary
# (eng/coverage-gate.sh), a system's recording sidecars (eng/run-diagnostics.sh: validate.SIDECAR, at the artifact's root
# or in a probe's numbered script folders) and the test ledger.
TESTS = re.compile(r"tests-(?P<rid>[a-z0-9]+-[a-z0-9]+)\.json")
COVERAGE = re.compile(r"coverage-(?P<rid>[a-z0-9]+-[a-z0-9]+)\.json")
RECORDING = validate.SIDECAR
LEDGER = "test-ledger.json"
# What the record says of the test ledger when the ledger job uploaded one that this job could not download (PROVISIONAL
# names): the ledger job's result and whether this run's artifacts list test-ledger decide it (ledger_part).
LEDGER_ARTIFACT = "test-ledger"
# This run's artifacts that carry them: each target's coverage record (the coverage job) and each system's recording
# with its sidecar (eng/run-diagnostics.sh).
COVERAGE_ARTIFACT = re.compile(r"coverage-json-(?P<rid>[a-z0-9]+-[a-z0-9]+)")
RECORDING_ARTIFACT = re.compile(r"diagnostics-(?P<os>macos|linux|windows)")
# Each Rust gate leg's evidence (evidence-rust-<OS> for the three OS legs, evidence-rust-<rid> for the per-target legs)
# holds its per-crate coverage record (eng/rust-checks.sh), rust-coverage-<rid>.json, and, once the gate runs its tests
# under nextest, its test results (eng/rust-test-results.py), rust-tests-<rid>.json.
RUST_ARTIFACT = re.compile(r"evidence-rust-(?:macOS|Windows|Linux|[a-z]+-[a-z0-9]+)")
RUST_COVERAGE = re.compile(r"rust-coverage-(?P<rid>[a-z0-9]+-[a-z0-9]+)\.json")
RUST_TESTS = re.compile(r"rust-tests-(?P<rid>[a-z0-9]+-[a-z0-9]+)\.json")


class GitHub:
    """The GitHub reads the record makes for one repository. Each returns None when GitHub cannot answer."""

    def __init__(self, repo, work):
        self.repo, self.work = repo, Path(work)

    def one(self, path):
        pages = gh_api(f"repos/{self.repo}/{path}")
        return pages[0] if pages else None

    def attempt(self, run_id, attempt):
        return self.one(f"actions/runs/{run_id}/attempts/{attempt}")

    def jobs(self, run_id, attempt):
        pages = gh_api(f"repos/{self.repo}/actions/runs/{run_id}/attempts/{attempt}/jobs?per_page=100")
        return None if pages is None else [job for page in pages for job in page["jobs"]]

    def artifacts(self, run_id):
        pages = gh_api(f"repos/{self.repo}/actions/runs/{run_id}/artifacts?per_page=100")
        return None if pages is None else {a["name"] for page in pages for a in page["artifacts"] if not a["expired"]}

    def download(self, run_id, name):
        """The folder the artifact was downloaded into, or None."""
        destination = self.work / name
        r = subprocess.run(["gh", "run", "download", str(run_id), "--repo", self.repo, "-n", name, "-D", str(destination)],
                           capture_output=True, text=True)
        return destination if r.returncode == 0 else None

    def tree(self, commit):
        found = self.one(f"git/commits/{commit}")
        return None if found is None else found["tree"]["sha"]


def read_json(folder, name):
    """A downloaded artifact's JSON file, or UNAVAILABLE when the artifact or the file cannot be read."""
    if folder is None:
        return UNAVAILABLE
    try:
        return json.loads(Path(folder, name).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return UNAVAILABLE


def newest_attempt(names, prefix, attempt):
    """The artifact `<prefix>-<n>` with the highest n up to this attempt: a job a later attempt did not rerun keeps the
    file its own attempt wrote."""
    found = [int(name[len(prefix) + 1:]) for name in names
             if name.startswith(prefix + "-") and name[len(prefix) + 1:].isdigit()]
    found = [n for n in found if n <= attempt]
    return f"{prefix}-{max(found)}" if found else None


def available(part):
    return part != UNAVAILABLE


def run_part(env, attempt_info):
    run = {"id": int(env["GITHUB_RUN_ID"]), "attempt": int(env["GITHUB_RUN_ATTEMPT"]), "event": env["GITHUB_EVENT_NAME"],
           "workflow_sha": env["GITHUB_WORKFLOW_SHA"]}
    if attempt_info is None:
        return dict(run, number=UNAVAILABLE, created=UNAVAILABLE, started=UNAVAILABLE, completed=UNAVAILABLE,
                    conclusion=UNAVAILABLE)
    # The record job runs inside the attempt, so the attempt is not complete yet: GitHub's completed attempt holds the
    # final times and conclusion.
    done = attempt_info.get("status") == "completed"
    return dict(run, number=attempt_info["run_number"], created=attempt_info["created_at"],
                started=attempt_info.get("run_started_at"), completed=attempt_info["updated_at"] if done else None,
                conclusion=attempt_info.get("conclusion"))


def work_part(event, plan, work_check):
    """The issues this run works on: a probe request's work, or the issue lines work-check found."""
    if event == "workflow_dispatch":
        if not available(plan):
            return UNAVAILABLE
        return [plan["work"]] if plan.get("work") else []
    if not available(work_check):
        return UNAVAILABLE
    return [{key: line[key] for key in ("pr", "issue", "role", "requirements")} for line in work_check["work"]]


def source_part(env, source, plan, work_check, github):
    work = work_part(env["GITHUB_EVENT_NAME"], plan, work_check)
    pull_requests = None
    if env["GITHUB_EVENT_NAME"] != "workflow_dispatch":
        pull_requests = work_check["pull_requests"] if available(work_check) else UNAVAILABLE
    stage = plan["stage"] if available(plan) else UNAVAILABLE
    probe = None
    if env["GITHUB_EVENT_NAME"] == "workflow_dispatch":
        probe = {"run_type": plan["mode"], "systems": plan["systems"]} if available(plan) else UNAVAILABLE
    if not available(source):
        return {"pr": UNAVAILABLE, "pull_requests": pull_requests, "head": UNAVAILABLE, "base": UNAVAILABLE,
                "checkout": UNAVAILABLE, "tree": UNAVAILABLE, "stage": stage, "probe": probe, "work": work}
    tree = github.tree(source["checkout_sha"])
    return {"pr": int(source["pr"]) or None, "pull_requests": pull_requests,
            "head": source["head_sha"], "base": source["base_sha"], "checkout": source["checkout_sha"],
            "tree": UNAVAILABLE if tree is None else tree, "stage": stage, "probe": probe, "work": work}


def targets_part(plan):
    """The targets (OS and CPU) this run covers, in the probe's SYSTEMS order: a probe's selected systems, or the targets
    whose test unit the plan holds."""
    if not available(plan):
        return UNAVAILABLE
    if plan.get("systems") is not None:
        return [rid for rid in SYSTEMS if rid in plan["systems"]]
    return [rid for rid, (_, tests, _) in SYSTEMS.items() if tests in plan["units"]]


def workflow_job(name, workflow):
    """The ci.yml job a GitHub job belongs to: GitHub names it `<name>`, a matrix leg `<name> (<values>)` and a called
    workflow's job `<name> / <job>`, where <name> is the job's `name:` or its id."""
    matches = []
    for job, definition in workflow.items():
        display = definition.get("name", job)
        if name == display or name.startswith((display + " (", display + " / ")):
            matches.append((len(display), job))
    return max(matches)[1] if matches else None


def needs_of(job, workflow):
    if job is None or not available(workflow):
        return UNAVAILABLE
    needs = workflow[job].get("needs", [])
    return [needs] if isinstance(needs, str) else list(needs)


def state(item):
    """A job's or step's result: its conclusion once it completed, else queued or running."""
    return item.get("conclusion") if item.get("status") == "completed" else PENDING.get(item.get("status"), item.get("status"))


def jobs_part(jobs, workflow):
    if jobs is None:
        return UNAVAILABLE
    records = []
    for job in jobs:
        steps = [{"number": step["number"], "name": step["name"], "status": step["status"], "conclusion": step["conclusion"],
                  "started": step.get("started_at"), "completed": step.get("completed_at")} for step in job.get("steps", [])]
        record = {"id": job["id"], "name": job["name"], "attempt": job.get("run_attempt"),
                  "needs": needs_of(workflow_job(job["name"], workflow) if available(workflow) else None, workflow),
                  "status": job["status"], "conclusion": job["conclusion"], "started": job.get("started_at"),
                  "completed": job.get("completed_at"), "steps": steps}
        failed = next((step["name"] for step in steps if step["conclusion"] == "failure"), None)
        if failed:
            record["failure"] = f"{failed} failed"
        records.append(record)
    return records


def leg_name(unit, workflow):
    job = unit["job"]
    display = workflow.get(job, {}).get("name", job) if available(workflow) else job
    matrix = unit.get("matrix")
    return f"{display} ({', '.join(str(value) for value in matrix.values())})" if matrix else display


def ran(unit, jobs, workflow, needs):
    """A unit that ran here: its own job leg's result, else its job's result as the jobs that need it saw it."""
    if jobs is not None:
        legs = [job for job in jobs if job["name"] == leg_name(unit, workflow)]
        if len(legs) == 1:
            return state(legs[0])
    result = (needs.get(unit["job"]) or {}).get("result") if available(needs) else None
    return result or UNAVAILABLE


def units_part(plan, gate, outcome, jobs, workflow, needs):
    if not available(plan):
        return UNAVAILABLE
    units = {}
    for uid, unit in plan["units"].items():
        hit = unit.get("hit")
        probe_status = outcome["units"].get(uid, {}).get("status") if available(outcome) else None
        if probe_status:
            entry = {"result": probe_status}
        elif hit and not unit["scheduled"]:
            entry = {"result": "reused"}
        else:
            entry = {"result": ran(unit, jobs, workflow, needs)}
        if hit:
            entry["from"] = origin(hit)
        if available(gate) and uid in gate.get("units", {}):
            entry["gate"] = gate["units"][uid]
        units[uid] = entry
    for uid, reason in plan.get("omitted", {}).items():
        units[uid] = {"result": "omitted", "reason": reason}
    return units


def coverage_entry(summary, file):
    """A coverage record's totals by file name; totals unavailable when the file cannot be read."""
    totals = {key: summary.get(key, UNAVAILABLE) if isinstance(summary, dict) else UNAVAILABLE
              for key in ("covered", "testable")}
    return {**totals, "file": file}


def recording_key(match):
    """A recording sidecar's key in the record (PROVISIONAL for the numbered form): its system ("linux") for the one at
    its artifact's root, or the system and the script's folder ("linux/002") for each script of a probe that runs
    several. The value is the sidecar's path within the results, the same folder and name."""
    return match["os"] if match["script"] is None else f"{match['os']}/{match['script']}"


def sidecars(folder):
    """{key: path within the folder} for each recording sidecar in a folder, at its root or in a numbered script folder
    (validate.SIDECAR)."""
    found = {}
    for path in sorted(Path(folder).rglob("*.json")):
        relative = path.relative_to(folder).as_posix()
        if match := RECORDING.fullmatch(relative):
            found[recording_key(match)] = relative
    return found


def ledger_part(found, needs, names):
    """The test ledger's entry and why it is there or not (PROVISIONAL names): `ledger` is test-ledger.json when the
    results hold it; "unavailable" when the ledger job ran (succeeded, or failed after writing) and this run's artifacts
    list test-ledger, or cannot be listed, but the file is not here: an upload that could not be downloaded is a lost
    ledger, never none; null only when the artifacts are listed and hold no test-ledger, or the ledger job never ran.
    `ledger_job` names the ledger job's result as this run's needs report it and whether its artifact is listed."""
    job = needs.get("ledger") if isinstance(needs, dict) else None
    result = job.get("result", UNAVAILABLE) if isinstance(job, dict) else UNAVAILABLE
    uploaded = UNAVAILABLE if names is None else LEDGER_ARTIFACT in names
    if found:
        ledger = LEDGER
    elif result == "skipped" or uploaded is False:
        ledger = None
    else:
        ledger = UNAVAILABLE
    return {"ledger": ledger, "ledger_job": {"result": result, "uploaded": uploaded}}


def results_part(folder, github=None, run_id=None, names=None):
    """The result files of this run, by file name: the coverage records and recording sidecars from this run's
    artifacts, and any result file in the results folder. A target or system without a file has no entry (its job has
    not written one). An artifact the run holds that cannot be downloaded or read is listed as unavailable, never left
    out; when GitHub cannot list the run's artifacts, coverage and recordings are unavailable. A recording artifact of
    several scripts lists each script's sidecar (recording_key). `ledger` here says only whether the results hold the
    ledger (ledger_part decides the record's entry)."""
    parts = {"tests": {}, "rust_tests": {}, "coverage": {}, "rust_coverage": {}, "recordings": {}, "ledger": None}
    if github is not None:
        if names is None:
            parts["coverage"] = parts["rust_coverage"] = parts["rust_tests"] = parts["recordings"] = UNAVAILABLE
        else:
            for name in sorted(names):
                if coverage := COVERAGE_ARTIFACT.fullmatch(name):
                    file = f"coverage-{coverage['rid']}.json"
                    parts["coverage"][coverage["rid"]] = coverage_entry(read_json(github.download(run_id, name), file), file)
                elif recording := RECORDING_ARTIFACT.fullmatch(name):
                    downloaded = github.download(run_id, name)
                    found = {} if downloaded is None else sidecars(downloaded)
                    if not found:
                        parts["recordings"][recording["os"]] = UNAVAILABLE
                    for key, file in found.items():
                        parts["recordings"][key] = file if available(read_json(downloaded, file)) else UNAVAILABLE
                elif RUST_ARTIFACT.fullmatch(name):
                    folder = github.download(run_id, name)
                    if folder is None:
                        parts["rust_coverage"][name] = parts["rust_tests"][name] = UNAVAILABLE
                        continue
                    for path in sorted(Path(folder).glob("rust-*.json")):
                        if rust := RUST_COVERAGE.fullmatch(path.name):
                            parts["rust_coverage"][rust["rid"]] = coverage_entry(read_json(folder, path.name), path.name)
                        elif rust := RUST_TESTS.fullmatch(path.name):
                            readable = available(read_json(folder, path.name))
                            parts["rust_tests"][rust["rid"]] = path.name if readable else UNAVAILABLE
    if folder is None:
        return parts
    if isinstance(parts["recordings"], dict):
        parts["recordings"].update(sidecars(folder))
    for path in sorted(Path(folder).rglob("*.json")):
        if tests := TESTS.fullmatch(path.name):
            parts["tests"][tests["rid"]] = path.name
        elif (rust := RUST_TESTS.fullmatch(path.name)) and isinstance(parts["rust_tests"], dict):
            parts["rust_tests"][rust["rid"]] = path.name
        elif (coverage := COVERAGE.fullmatch(path.name)) and isinstance(parts["coverage"], dict):
            parts["coverage"][coverage["rid"]] = coverage_entry(read_json(path.parent, path.name), path.name)
        elif path.name == LEDGER:
            parts["ledger"] = LEDGER
    return parts


def build_record(env, github, workflow, needs, results=None, parts=None):
    """The run record; with `parts` (a sequence of PARTS), only those parts and the schema, read by the same functions
    and without reading the gate, the jobs or the results."""
    run_id, attempt = env["GITHUB_RUN_ID"], int(env["GITHUB_RUN_ATTEMPT"])
    names = github.artifacts(run_id)

    def artifact_json(name, file):
        return UNAVAILABLE if names is None or name not in names else read_json(github.download(run_id, name), file)

    plan_name = newest_attempt(names or (), "ci-plan", attempt)
    work_name = newest_attempt(names or (), "work-check", attempt)
    plan = artifact_json(plan_name, "plan.json") if plan_name else UNAVAILABLE
    source = artifact_json("ci-source", "source.json")
    record = {
        "schema": SCHEMA,
        "run": run_part(env, github.attempt(run_id, attempt)),
        "source": source_part(env, source, plan, artifact_json(work_name, "work.json") if work_name else UNAVAILABLE, github),
    }
    if parts is not None:
        return {key: record[key] for key in ("schema", *parts)}
    gate_name = newest_attempt(names or (), "gate", attempt)
    gate = artifact_json(gate_name, "gate.json") if gate_name else UNAVAILABLE
    outcome = artifact_json("probe-outcome", "probe-outcome.json") if env["GITHUB_EVENT_NAME"] == "workflow_dispatch" else UNAVAILABLE
    jobs = github.jobs(run_id, attempt)
    record.update({
        "version": env.get("VERSION") or UNAVAILABLE,
        "targets": targets_part(plan),
        "jobs": jobs_part(jobs, workflow),
        "units": units_part(plan, gate, outcome, jobs, workflow, needs),
        **results_part(results, github, run_id, names),
    })
    record.update(ledger_part(record["ledger"] == LEDGER, needs, names))
    return record


def read_workflow(path):
    try:
        return load_yaml(path)["jobs"]
    except (subprocess.CalledProcessError, OSError, ValueError, KeyError, TypeError):
        return UNAVAILABLE


def read_needs(text):
    try:
        needs = json.loads(text or "")
    except ValueError:
        return UNAVAILABLE
    return needs if isinstance(needs, dict) else UNAVAILABLE


def read_parts(text):
    """The --parts list: names from PARTS, comma separated, each once, in PARTS order."""
    names = [name.strip() for name in text.split(",") if name.strip()]
    unknown = sorted(set(names) - set(PARTS))
    if not names or unknown or len(set(names)) != len(names):
        raise argparse.ArgumentTypeError(f"--parts takes {' and '.join(PARTS)}, comma separated, each once; given {text!r}")
    return [name for name in PARTS if name in names]


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--output", required=True)
    parser.add_argument("--results")
    parser.add_argument("--parts", type=read_parts, help="write only these parts: run,source (no gate, jobs or results)")
    args = parser.parse_args(argv)
    if args.parts is not None and args.results is not None:
        parser.error("--parts writes the run and source parts only; --results belongs to the whole record")
    env = os.environ
    with tempfile.TemporaryDirectory() as work:
        whole = args.parts is None
        record = build_record(env, GitHub(env["GITHUB_REPOSITORY"], work), read_workflow(ROOT / WORKFLOW) if whole else None,
                              read_needs(env.get("NEEDS")) if whole else None, args.results, args.parts)
    Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    Path(args.output).write_text(json.dumps(record, indent=1) + "\n", encoding="utf-8")
    unavailable = sorted(key for key, value in record.items() if value == UNAVAILABLE)
    print(f"{args.output}: run {record['run']['id']} attempt {record['run']['attempt']}"
          + (f"; unavailable: {', '.join(unavailable)}" if unavailable else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
