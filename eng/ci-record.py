#!/usr/bin/env python3
"""ci-record.json: what happened in one attempt of a CI run (docs/feature-release-tracking-spec.html, "What happened in
this build?", 7.1). The record job of .github/workflows/ci.yml runs it last, after every other job, whatever their results.

It joins what the run already keeps: GitHub's run and its jobs and steps for this attempt, each job's workflow job,
matrix leg, needs (as job ids), system and target (from ci.yml, the workflows it calls, .github/ci-units.yml and the plan;
GitHub's API returns none of them: see "the jobs" below), ci-source.json (the version job), plan.json (the plan job: the units this
run considered, ran, reused or left out, each with the system and target the plan recorded for it, null when
unknown; a reused unit's proof key, its commit's tree, read from GitHub, and the artifacts the plan pinned from it, and
a unit run here's own job, each only when known) and gate.json (the gate's verdicts), and, for a probe,
probe-outcome.json.
The source's work items and pull requests come from work-check's record (eng/work/validate.py --record): the pull
request's Work: block, or every pull request a push or merge-queue group brings with the work each promotion or
back-merge carries; a probe's come from its request.

A part it cannot read is recorded as "unavailable"; a missing file is never recorded as a failure. A unit is a failure
only when its job reports one. It publishes job and step names, results and times only, never log text.

    python3 -IB eng/ci-record.py --output <ci-record.json> [--results <folder>] [--hardware <folder>]
    python3 -IB eng/ci-record.py --output <ci-record-source.json> --parts run,source
    python3 -IB eng/ci-record.py newest (--folder <dir> | --run <id>) --prefix <name> --attempt <n> [--this-attempt]
    python3 -IB eng/ci-record.py place --run <id> --download <pattern> <download folder> <into folder> <outcome> [...]

--results names a folder holding this run's tests-<rid>.json, rust-tests-<rid>.json, coverage-<rid>.json,
diagnostics-<os>.json and test-ledger.json files; each one present is listed in the record by file name.

hardware_tests lists each GPU unit's hardware run's results in the shape the release record uses ({rid: [{file, sha256,
origin, runs, counts}]}, eng/work/release.py hardware_entry), each file copied into --results for the archive: a unit
run here, this run's own upload; a reused one, its proof's artifact the plan pinned (plan.json `hardware`), which the
record job read into --hardware <folder>/<artifact> (.github/actions/ci-proof-read). One it cannot read and verify is
"unavailable".

--parts run,source writes a partial record, {"schema", "run", "source"}, from the same functions, while the run is still
going: eng/test-ledger.py --ci-record takes it for its source facts before the record job runs. It reads no gate, jobs
or results; the whole record still comes from the record job.

newest prints the entry of <dir> that attempt <n> reads of an artifact each attempt uploads as <name>-<attempt>
(newest_attempt: the highest attempt up to <n>), for a workflow step that takes it from a download of one folder per
artifact; it exits 1, saying so, when there is none. With --run it reads run <id>'s live artifacts in
$GITHUB_REPOSITORY (proofs.live_artifacts) in place of a folder, and exits 1 when GitHub does not answer: a proof save
names the upload it records so (.github/actions/ci-proof-save attempt-artifacts). --this-attempt takes attempt <n>'s
own <name>-<n> only, never an earlier attempt's; with --run it reads the list again while it lacks that upload, at most
THIS_ATTEMPT_READS times, THIS_ATTEMPT_PAUSE seconds apart, as GitHub can list an upload a moment after it finished.

place puts each artifact a workflow step downloaded by pattern (actions/download-artifact) into a folder of its name
under <into folder>, the one-folder-per-artifact layout that newest, entries_read, the ledger and the release record read
by name. download-artifact gives that layout itself only when several artifacts match: it extracts a lone match straight
into its path (src/download-artifact.ts at the pinned v8.0.2: `artifacts.length === 1`). Which of the two a download
holds is read from run <id>'s live artifacts that the same pattern matches. <outcome> is the download step's outcome:
only a download that succeeded is placed. It exits 1, naming each, when a download holds something else, a download
that did not succeed left files, or GitHub does not answer; a download folder that is missing or empty is nothing to
place.
"""
import argparse
from dataclasses import dataclass
import fnmatch
import functools
import importlib
import itertools
import json
import os
from pathlib import Path
import re
import shlex
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = Path(__file__).resolve().parents[1]
# Python started with -I searches no script folder; the planning modules this record shares sit in ci-proof-plan.
sys.path.insert(0, str(ROOT / ".github/actions/ci-proof-plan"))
probe = importlib.import_module("probe")
proofs = importlib.import_module("proofs")
sys.path.insert(0, str(ROOT / "eng/work"))
validate = importlib.import_module("validate")
SYSTEMS, WORKFLOW = probe.SYSTEMS, probe.WORKFLOW
gh_api, load_yaml, newest_attempt, origin = proofs.gh_api, proofs.load_yaml, proofs.newest_attempt, proofs.origin
live_artifacts = proofs.live_artifacts
# GitHub can list a run's artifacts a moment before an upload that just finished shows in the list (run 52322807547:
# evidence-linux-1 finalized 0.8 s before the proof save read the list without it). newest --run --this-attempt reads
# the list again, this many times at most and this many seconds apart, while it lacks that one expected upload.
THIS_ATTEMPT_READS, THIS_ATTEMPT_PAUSE = 6, 5
COMMIT = proofs.ledger_history.COMMIT
# A proof key (proofs.sha: a SHA-256 in hex), as the plan computes it and a proof's manifest records it.
PROOF_KEY = re.compile(r"[0-9a-f]{64}")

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
# names): the ledger job's result and whether this run's artifacts list this attempt's test-ledger-<attempt> (each
# attempt's ledger job uploads its own, ci.yml) decide it (ledger_part).
LEDGER_ARTIFACT = "test-ledger"
# This run's artifacts that carry them: each target's coverage record (the coverage job) and each system's recording
# with its sidecar (eng/run-diagnostics.sh).
COVERAGE_ARTIFACT = re.compile(r"coverage-json-(?P<rid>[a-z0-9]+-[a-z0-9]+)")
RECORDING_ARTIFACT = re.compile(r"diagnostics-(?P<os>macos|linux|windows)")
# Each Rust gate leg's evidence (evidence-rust-<rid>, one per target leg) holds its per-crate coverage record
# (eng/rust-checks.sh), rust-coverage-<rid>.json, and its test results (eng/rust-test-results.py), rust-tests-<rid>.json,
# beside the raw files they were made from (each pass's test list and JUnit report, and rust-monikers.json), which the
# record does not list. Each attempt that makes it uploads it as <name>-<attempt>; the record reads the newest up to its
# own attempt (newest_attempt). The ledger names a leg's test lists by the target this gives (eng/test-ledger.py
# discover).
RUST_ARTIFACT = re.compile(r"(?P<base>evidence-rust-(?P<rid>(?:osx|win|linux)-(?:x64|arm64)))-\d+")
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
        return live_artifacts(self.repo, run_id, gh_api)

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


def artifact_json(github, run_id, names, name, file):
    """A JSON file of the run's artifact `name` (read_json from GitHub.download), or UNAVAILABLE when there is no such
    name or the run's artifacts (`names`, GitHub.artifacts; None when they could not be listed) do not list it. The
    record and the test ledger (eng/test-ledger.py, the work-check record) read this run's files through it."""
    if names is None or name is None or name not in names:
        return UNAVAILABLE
    return read_json(github.download(run_id, name), file)


@functools.lru_cache(maxsize=None)
def attempt_artifacts(catalog=ROOT / probe.CATALOG):
    """The names of the artifacts the CI units mark `attempt: true` (.github/ci-units.yml), read once per process
    (entries_read reads them for each folder; plan.py reads the same marks)."""
    return proofs.per_attempt(load_yaml(catalog))


def entries_read(names, attempt, catalog=ROOT / probe.CATALOG):
    """{entry: the attempt that uploaded it, or None}: the entries among `names` (a download of one folder per artifact)
    that an attempt reads. An artifact the CI units mark `attempt: true` (.github/ci-units.yml) is uploaded as
    <name>-<n> by each attempt n that makes it, a restored copy too: of those, the newest up to this attempt
    (newest_attempt), with its n, so a job this attempt did not rerun keeps its earlier upload and neither an earlier
    upload of a rerun job nor a later attempt's is read. Every other entry is read, with None."""
    bases, names, newest = attempt_artifacts(catalog), list(names), {}
    for base in bases:
        if chosen := newest_attempt(names, base, attempt):
            newest[chosen] = int(chosen[len(base) + 1:])
    return {name: newest.get(name) for name in names
            if name in newest or not any(name.startswith(base + "-") and name[len(base) + 1:].isdigit() for base in bases)}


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


def selected_targets(systems):
    """A probe's selected systems as targets (RIDs, sorted), as plan.json now records them: a plan from before names a
    GPU system (gpu-linux, gpu-windows), which is its target (probe.target_of). None stays None."""
    return None if systems is None else sorted({probe.target_of(system) for system in systems})


def source_part(env, source, plan, work_check, github):
    work = work_part(env["GITHUB_EVENT_NAME"], plan, work_check)
    pull_requests = None
    if env["GITHUB_EVENT_NAME"] != "workflow_dispatch":
        pull_requests = work_check["pull_requests"] if available(work_check) else UNAVAILABLE
    stage = plan["stage"] if available(plan) else UNAVAILABLE
    selection = None
    if env["GITHUB_EVENT_NAME"] == "workflow_dispatch":
        selection = ({"run_type": plan["mode"], "systems": selected_targets(plan["systems"])} if available(plan)
                     else UNAVAILABLE)
    if not available(source):
        return {"pr": UNAVAILABLE, "pull_requests": pull_requests, "head": UNAVAILABLE, "base": UNAVAILABLE,
                "checkout": UNAVAILABLE, "tree": UNAVAILABLE, "stage": stage, "probe": selection, "work": work}
    tree = github.tree(source["checkout_sha"])
    return {"pr": int(source["pr"]) or None, "pull_requests": pull_requests,
            "head": source["head_sha"], "base": source["base_sha"], "checkout": source["checkout_sha"],
            "tree": UNAVAILABLE if tree is None else tree, "stage": stage, "probe": selection, "work": work}


def targets_part(plan):
    """The targets (OS and CPU) this run covers, in the probe's SYSTEMS order: a probe's selected systems, or the targets
    whose test unit the plan holds."""
    if not available(plan):
        return UNAVAILABLE
    if plan.get("systems") is not None:
        return [rid for rid in SYSTEMS if rid in selected_targets(plan["systems"])]
    return [rid for rid, (_, tests, _) in SYSTEMS.items() if tests in plan["units"]]


# --- the jobs: each GitHub job's workflow job and matrix leg ------------------------------------------------------------
#
# GitHub's jobs API gives each job's id, display name and attempt, but not the workflow job it runs, its matrix values or
# its needs. They are worked out from authoritative data only: the workflow YAML (job keys, `name:`, `uses:` and each
# called workflow's own jobs, strategy.matrix with include and exclude expanded), the CI units
# (.github/ci-units.yml) and the plan (plan.json `legs`: exactly the legs each matrix job received from it). GitHub
# names a job `<name>`, a matrix leg `<name> (<values>)` (each value in the leg's key order), a called workflow's job
# `<caller name> / <callee job name>`, and a job skipped before its matrix or its called workflow is expanded `<name>`
# alone; <name> is the job's `name:` or its key. Every expected name is computed, and each GitHub job must match exactly
# one expected job, its name used by no other job of the attempt. Anything else is "unavailable" with the reason: never
# a guess.

class Unknown(Exception):
    """A value the workflow and the plan do not fix: an expression this reader does not evaluate, an input given by an
    expression, or a matrix value GitHub's display of which is not known."""


EXPRESSION = re.compile(r"\$\{\{(.*?)\}\}", re.DOTALL)
TOKEN = re.compile(r"\s*(?:(?P<string>'(?:[^']|'')*')|(?P<number>-?\d+(?:\.\d+)?)|(?P<operator>==|!=|&&|\|\||[!(),])"
                   r"|(?P<name>[A-Za-z_][A-Za-z0-9_-]*(?:\.[A-Za-z_][A-Za-z0-9_-]*)*))")
# A plan output the matrix of a job takes its legs from (ci.yml: `include: ${{ fromJSON(needs.plan.outputs.<...>) }}`).
PLAN_MATRICES = re.compile(r"fromJSON\(needs\.plan\.outputs\.matrices\)(?:\.(?P<dot>[A-Za-z0-9_]+)|\['(?P<key>[A-Za-z0-9_-]+)'\])")
PLAN_RESTORE = re.compile(r"fromJSON\(needs\.plan\.outputs\.restore\)")


def evaluate(text, context):
    """A GitHub expression (the text inside ${{ }}) over `context` ({"inputs": {...}, "matrix": {...}}): string, number
    and boolean literals, context properties, !, ==, != (strings compared ignoring case, as GitHub does), && and ||
    (each giving one of its operands), parentheses and format(). Unknown for anything else or a value not known."""
    tokens, position = [], 0
    while position < len(text.rstrip()):
        match = TOKEN.match(text, position)
        if not match or match.end() == position:
            raise Unknown(f"the expression {text.strip()!r} has a part this reader does not evaluate")
        tokens.append(match)
        position = match.end()
    index = [0]

    def peek():
        return tokens[index[0]] if index[0] < len(tokens) else None

    def take(operator=None):
        token = peek()
        if token is None or (operator is not None and token["operator"] != operator):
            raise Unknown(f"the expression {text.strip()!r} is not one this reader evaluates")
        index[0] += 1
        return token

    def truthy(value):
        return value not in (None, False, 0, "")

    def same(left, right):
        if isinstance(left, str) and isinstance(right, str):
            return left.casefold() == right.casefold()
        return left == right

    def primary():
        token = take()
        if token["string"] is not None:
            return token["string"][1:-1].replace("''", "'")
        if token["number"] is not None:
            return float(token["number"]) if "." in token["number"] else int(token["number"])
        if token["operator"] == "!":
            return not truthy(primary())
        if token["operator"] == "(":
            value = either()
            take(")")
            return value
        name = token["name"]
        if name is None:
            raise Unknown(f"the expression {text.strip()!r} is not one this reader evaluates")
        if name in ("true", "false", "null"):
            return {"true": True, "false": False, "null": None}[name]
        if peek() is not None and peek()["operator"] == "(":
            take("(")
            arguments = [either()]
            while peek() is not None and peek()["operator"] == ",":
                take(",")
                arguments.append(either())
            take(")")
            if name != "format":
                raise Unknown(f"the expression {text.strip()!r} calls {name}(), which this reader does not evaluate")
            return re.sub(r"\{(\d+)\}", lambda m: shown(arguments[1 + int(m[1])]), arguments[0])
        scope, _, key = name.partition(".")
        values = context.get(scope)
        if not isinstance(values, dict) or "." in key or key not in values or isinstance(values[key], Unknown):
            raise Unknown(f"the expression {text.strip()!r} reads {name}, which is not known here")
        return values[key]

    def comparison():
        value = primary()
        while peek() is not None and peek()["operator"] in ("==", "!="):
            equal = take()["operator"] == "=="
            value = same(value, primary()) == equal
        return value

    def both():
        value = comparison()
        while peek() is not None and peek()["operator"] == "&&":
            take("&&")
            right = comparison()
            value = right if truthy(value) else value
        return value

    def either():
        value = both()
        while peek() is not None and peek()["operator"] == "||":
            take("||")
            right = both()
            value = value if truthy(value) else right
        return value

    result = either()
    if peek() is not None:
        raise Unknown(f"the expression {text.strip()!r} is not one this reader evaluates")
    return result


def shown(value):
    """A value as GitHub writes it into a name: a string as it is, a number, true or false. Unknown for anything else
    (an object or list: GitHub's display of it is not known)."""
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (str, int)):
        return str(value)
    raise Unknown(f"the matrix value {json.dumps(value, sort_keys=True)} is not a string, number or boolean, and how "
                  "GitHub writes it into a job name is not known")


def template(text, context):
    """A name with ${{ }} expressions, each evaluated (evaluate) and written in (shown)."""
    return EXPRESSION.sub(lambda match: shown(evaluate(match[1], context)), text)


def leg_display(display, matrix):
    """A matrix leg's name: `<display> (<value>, ...)`, in the leg's key order."""
    return f"{display} ({', '.join(shown(value) for value in matrix.values())})" if matrix else display


def expanded(matrix, plan):
    """The legs of strategy.matrix, each {key: value} in GitHub's order: the product of the base keys, less each
    exclude that matches, then each include added to every leg it does not change an original value of, or as a leg of
    its own when it fits none. An include given by an expression is the plan's (plan_legs). Unknown for a base value or
    an exclude given by an expression."""
    if isinstance(matrix, str):
        raise Unknown(f"the matrix {matrix!r} is an expression this reader does not evaluate")
    base = {key: value for key, value in matrix.items() if key not in ("include", "exclude")}
    if any(isinstance(value, str) or not isinstance(value, list) for value in base.values()):
        raise Unknown("a matrix key is given by an expression")
    legs = [dict(zip(base, values)) for values in itertools.product(*base.values())] if base else []
    exclude = matrix.get("exclude") or []
    if isinstance(exclude, str):
        raise Unknown("the matrix's exclude is given by an expression")
    legs = [leg for leg in legs if not any(all(leg.get(k) == v for k, v in entry.items()) for entry in exclude)]
    include = matrix.get("include") or []
    if isinstance(include, str):
        include = plan_legs(include, plan)
    originals = [dict(leg) for leg in legs]
    for entry in include:
        fits = [i for i, original in enumerate(originals)
                if all(original.get(k, v) == v for k, v in entry.items() if k in original)]
        for i in fits:
            legs[i].update({k: v for k, v in entry.items() if k not in originals[i]})
        if not fits:
            legs.append(dict(entry))
    return legs


def plan_legs(expression, plan):
    """The legs an include expression takes from the plan, as plan.json `legs` records them ({job: [leg, ...]}, written
    by .github/actions/ci-proof-plan/plan.py from the very values it outputs): `matrices.<job>` gives legs[<job>], and
    `restore` gives legs["restore"]. Unknown when the plan, or its legs (a plan made before plan.py recorded them), or
    the job's entry is missing."""
    if not available(plan):
        raise Unknown("the plan is unavailable, so the legs it scheduled are not known")
    legs = plan.get("legs")
    if not isinstance(legs, dict):
        raise Unknown("plan.json records no legs, so the legs each job received are not known")
    inner = EXPRESSION.fullmatch(expression.strip())
    inner = inner[1].strip() if inner else ""
    if match := PLAN_MATRICES.fullmatch(inner):
        job = match["dot"] or match["key"]
    elif PLAN_RESTORE.fullmatch(inner):
        job = "restore"
    else:
        raise Unknown(f"the matrix include {expression!r} is not one of the plan's outputs this reader knows")
    if not isinstance(legs.get(job), list):
        raise Unknown(f"plan.json's legs have no list for {job}")
    return legs[job]


@dataclass
class Workflow:
    """ci.yml's jobs, how to read a workflow file of the checkout by its path (the called workflows), the repository
    (a workflow called as <repository>/<path>@<ref> is read from the checkout's <path>) and the CI units."""
    jobs: dict
    load: object
    repository: str
    units: list


def called(definition, workflow):
    """The workflow file a job calls, read: (path, document); Unknown when it is in another repository."""
    uses = definition["uses"]
    if uses.startswith("./"):
        path = uses[2:]
    else:
        place, _, _ref = uses.partition("@")
        if not place.startswith(workflow.repository + "/"):
            raise Unknown(f"it calls {uses}, a workflow of another repository")
        path = place[len(workflow.repository) + 1:]
    try:
        return path, workflow.load(path)
    except (subprocess.CalledProcessError, OSError, ValueError, KeyError, TypeError) as error:
        raise Unknown(f"its called workflow {path} cannot be read: {error}") from error


def as_list(needs):
    return [needs] if isinstance(needs, str) else list(needs or [])


def expected_jobs(workflow, plan):
    """Every job GitHub may list for this attempt, each {"name", "job", "top", "matrix", "needs"}, with "name" None and
    "why" for one whose name cannot be computed. "job" is the workflow job key (`<caller>/<callee>` for a called
    workflow's job), "top" its ci.yml job, "needs" the job keys it waits for (a called job: its own needs within the
    called workflow, then its caller's)."""
    found = []

    def add(name, job, top, needs, matrix=None, why=None):
        found.append({"name": name, "job": job, "top": top, "matrix": matrix, "needs": needs, "why": why})

    for key, definition in workflow.jobs.items():
        needs = as_list(definition.get("needs"))
        try:
            display = template(definition.get("name", key), {})
        except Unknown as error:
            add(None, key, key, needs, why=f"{key}: {error}")
            continue
        add(display, key, key, needs)  # the job as GitHub lists it before any matrix or called workflow is expanded
        if "uses" in definition:
            try:
                path, document = called(definition, workflow)
                declared = ((document.get("on") or {}).get("workflow_call") or {}).get("inputs") or {}
                given = definition.get("with") or {}
                inputs = {name: given.get(name, spec.get("default") if isinstance(spec, dict) else None)
                          for name, spec in declared.items()}
                inputs = {name: Unknown() if isinstance(value, str) and EXPRESSION.search(value) else value
                          for name, value in inputs.items()}
                callees = document["jobs"]
            except (Unknown, KeyError, TypeError, AttributeError) as error:
                add(None, key, key, needs, why=f"{key}: {error}")
                continue
            for callee, inner in callees.items():
                job, own = f"{key}/{callee}", [f"{key}/{need}" for need in as_list(inner.get("needs"))] + needs
                try:
                    if "uses" in inner:
                        raise Unknown(f"{path} job {callee} calls another workflow")
                    name = f"{display} / {template(inner.get('name', callee), {'inputs': inputs})}"
                    legs = expanded(inner["strategy"]["matrix"], plan) if "matrix" in (inner.get("strategy") or {}) else [None]
                    for leg in legs:
                        try:
                            add(leg_display(name, leg), job, key, own, leg)
                        except Unknown as error:
                            add(None, job, key, own, leg, f"{job}: {error}")
                except Unknown as error:
                    add(None, job, key, own, why=f"{job}: {error}")
        elif "matrix" in (definition.get("strategy") or {}):
            try:
                legs = expanded(definition["strategy"]["matrix"], plan)
                if "name" in definition and EXPRESSION.search(definition["name"]):
                    raise Unknown("its matrix job's name holds an expression")
            except Unknown as error:
                add(None, key, key, needs, why=f"{key}: {error}")
                continue
            for leg in legs:
                try:
                    add(leg_display(display, leg), key, key, needs, leg)
                except Unknown as error:
                    add(None, key, key, needs, leg, f"{key} leg {json.dumps(leg, sort_keys=True)}: {error}")
    return found


def placed(expected, units, plan):
    """(system, target) of a job: probe.placed, the one lookup plan.py also records each plan unit's system and target
    with, from the job's matrix leg and workflow job against the CI units, and the plan's units for a probe's build."""
    planned = (plan.get("units") or {}).values() if available(plan) else ()
    return probe.placed(expected["top"], expected["matrix"], units, planned)


def map_jobs(jobs, workflow, plan):
    """[(GitHub job, its expected job or None, [reasons])]: each job matched by its exact name to exactly one expected
    job (expected_jobs) whose name no other job of the attempt shares."""
    if not isinstance(workflow, Workflow):
        return [(job, None, ["the workflow cannot be read"]) for job in jobs]
    expected = expected_jobs(workflow, plan)
    by_name, counts = {}, {}
    for entry in expected:
        if entry["name"] is not None:
            by_name.setdefault(entry["name"], []).append(entry)
    for job in jobs:
        counts[job["name"]] = counts.get(job["name"], 0) + 1
    uncomputed = [entry["why"] for entry in expected if entry["name"] is None]
    mapped = []
    for job in jobs:
        candidates = by_name.get(job["name"], [])
        if counts[job["name"]] > 1:
            mapped.append((job, None, [f"{counts[job['name']]} jobs of this attempt are named {job['name']!r}"]))
        elif len(candidates) > 1:
            mapped.append((job, None, [f"the name {job['name']!r} is that of " + " and of ".join(
                c["job"] + (f" leg {json.dumps(c['matrix'], sort_keys=True)}" if c["matrix"] else "") for c in candidates)
                + ": a display-name collision"]))
        elif not candidates:
            mapped.append((job, None, [f"no job of the workflow is named {job['name']!r}"
                                       + (f" (names not computed: {'; '.join(uncomputed)})" if uncomputed else "")]))
        else:
            mapped.append((job, candidates[0], []))
    return mapped


def state(item):
    """A job's or step's result: its conclusion once it completed, else queued or running."""
    return item.get("conclusion") if item.get("status") == "completed" else PENDING.get(item.get("status"), item.get("status"))


def jobs_part(mapped, workflow, run_id, stage, plan):
    """Each job of this attempt: its run, attempt and id; its workflow job (`job`), the ids of every job of this attempt
    its needs name, its system and target (placed) and the run's stage; its result, times and steps. What cannot be
    worked out exactly is "unavailable", with each reason in "unavailable"."""
    if mapped is None:
        return UNAVAILABLE
    ids = {}
    for job, expected, _ in mapped:
        if expected is not None:
            ids.setdefault(expected["job"], []).append(job["id"])
            if expected["top"] != expected["job"]:
                ids.setdefault(expected["top"], []).append(job["id"])
    records = []
    for job, expected, reasons in mapped:
        steps = [{"number": step["number"], "name": step["name"], "status": step["status"], "conclusion": step["conclusion"],
                  "started": step.get("started_at"), "completed": step.get("completed_at")} for step in job.get("steps", [])]
        reasons = list(reasons)
        if expected is None:
            key = needs = system = target = UNAVAILABLE
        else:
            key, (system, target) = expected["job"], placed(expected, workflow.units, plan)
            missing = [need for need in expected["needs"] if not ids.get(need)]
            reasons += [f"it needs {need}, which no job of this attempt is" for need in missing]
            needs = UNAVAILABLE if missing else sorted({i for need in expected["needs"] for i in ids[need]})
        record = {"run": int(run_id), "attempt": job.get("run_attempt"), "id": job["id"], "name": job["name"], "job": key,
                  "needs": needs, "system": system, "target": target, "stage": stage, "status": job["status"],
                  "conclusion": job["conclusion"], "started": job.get("started_at"), "completed": job.get("completed_at"),
                  "steps": steps}
        failed = next((step["name"] for step in steps if step["conclusion"] == "failure"), None)
        if failed:
            record["failure"] = f"{failed} failed"
        if reasons:
            record["unavailable"] = reasons
        records.append(record)
    return records


def unmapped(records):
    """The check: each job of the record whose workflow job or needs are unavailable, with why ([] when every job maps
    exactly)."""
    if not isinstance(records, list):
        return [("jobs", ["the jobs are unavailable"])]
    return [(record["name"], record["unavailable"]) for record in records if record.get("unavailable")]


def leg_of(unit, mapped):
    """The GitHub job that ran a plan unit: the one job mapped to its workflow job and matrix leg, else None."""
    legs = [job for job, expected, _ in mapped or () if expected is not None and expected["job"] == unit["job"]
            and expected["top"] == unit["job"] and expected["matrix"] == unit.get("matrix")]
    return legs[0] if len(legs) == 1 else None


def ran(unit, mapped, needs):
    """A unit that ran here: its own job leg's result, else its job's result as the jobs that need it saw it."""
    leg = leg_of(unit, mapped)
    if leg is not None:
        return state(leg)
    result = (needs.get(unit["job"]) or {}).get("result") if available(needs) else None
    return result or UNAVAILABLE


def recorded_place(entry):
    """{system, target} of a plan's unit or left-out entry, as the plan recorded them (plan.py, probe.placed: the lookup
    jobs_part places jobs with); both null when the plan records none (a plan from before it did), never worked out
    from the unit's id."""
    entry = entry if isinstance(entry, dict) else {}
    return {"system": entry.get("system"), "target": entry.get("target")}


def plan_output(needs, name):
    """An output of the plan job as this run's needs carry it (ci.yml record job, NEEDS: toJSON(needs), each output a
    JSON string), read; None when the needs, the output or its JSON cannot be read."""
    plan_job = needs.get("plan") if isinstance(needs, dict) else None
    outputs = plan_job.get("outputs") if isinstance(plan_job, dict) else None
    try:
        return json.loads(outputs.get(name)) if isinstance(outputs, dict) else None
    except (TypeError, ValueError):
        return None


def compared_key(uid, unit, needs):
    """The proof key the plan compared for a unit it found a proof of: the key it looked up proof-<key> by
    (probe-proof-<key> for a probe), which the proof's manifest must record (proofs.Lookup.find). A probe's plan.json
    records it with the unit (plan.py `key`); an ordinary plan.json does not, so it is the plan job's `keys` output,
    only when that output's plan holds this very hit for the unit (its `units` output), so a plan of another attempt
    never lends its key. None when neither gives one."""
    key = unit.get("key")
    if not (isinstance(key, str) and PROOF_KEY.fullmatch(key)):
        keys, planned = plan_output(needs, "keys"), plan_output(needs, "units")
        mine = planned.get(uid) if isinstance(planned, dict) else None
        same = isinstance(mine, dict) and mine.get("hit") == unit["hit"]
        key = keys.get(uid) if same and isinstance(keys, dict) else None
    return key if isinstance(key, str) and PROOF_KEY.fullmatch(key) else None


def origin_tree(commit, github, trees):
    """The Git tree of the commit a reused proof's manifest records (its `sha`: GitHub's head commit for a push, the
    merge commit GitHub made for a pull request run), read from GitHub (GitHub.tree, as the source's own tree), once per
    commit (`trees`). None when the manifest records no full commit or GitHub does not give its tree: never another
    commit's, such as a pull request's head."""
    if not (isinstance(commit, str) and COMMIT.fullmatch(commit)):
        return None
    if commit not in trees:
        trees[commit] = github.tree(commit)
    return trees[commit]


def pinned(entry):
    """Whether a plan.json entry holds the pin the plan made (Pins): GitHub's artifact id and the SHA-256 digest GitHub
    recorded for the artifact at upload."""
    return (isinstance(entry, dict) and isinstance(entry.get("name"), str) and type(entry.get("artifact_id")) is int
            and isinstance(entry.get("digest"), str) and entry["digest"].startswith("sha256:"))


def restored_pins(plan, uid):
    """Each artifact the plan restored for a unit from its proof (plan.json `restore`, the unit's entries), with its pin
    (pinned) and the run, attempt and commit that made it (`from`): [{name, artifact_id, digest, from}], an entry
    without a pin left out (a plan from before it pinned them pinned none)."""
    return [{key: entry[key] for key in ("name", "artifact_id", "digest", "from")}
            for entry in plan.get("restore") or []
            if pinned(entry) and entry.get("unit") == uid and isinstance(entry.get("from"), dict)]


def pin_origin(pin):
    """{run, attempt, sha} of the artifact a hardware pin names (plan.json `hardware`: origin_run, origin_attempt,
    origin_sha), the attempt the one that uploaded it, which a proof saved by a later attempt keeps (plan.py made)."""
    return {"run": pin["origin_run"], "attempt": pin["origin_attempt"], "sha": pin["origin_sha"]}


def hardware_pin(plan, uid):
    """The artifact of a reused GPU unit's proof that the plan pinned for the ledger and record jobs to read in place
    (plan.json `hardware`, .github/actions/ci-proof-read): {name, artifact_id, digest, from}, or None when the plan
    pinned none (a unit that ran here, a probe, or a plan from before it pinned them)."""
    pins = plan.get("hardware")
    pin = pins.get(uid) if isinstance(pins, dict) else None
    if not pinned(pin) or not all(field in pin for field in ("origin_run", "origin_attempt", "origin_sha")):
        return None
    return {"name": pin["name"], "artifact_id": pin["artifact_id"], "digest": pin["digest"], "from": pin_origin(pin)}


def reuse_evidence(uid, unit, commit, plan, needs, github, trees):
    """What the record keeps beside a reused proof's origin, each only when it is known: the proof key the plan compared
    (`key`, compared_key), the tree of the proof's commit (`from_tree`, origin_tree), the artifacts restored from it
    with their pins (`restored`, restored_pins) and a GPU unit's hardware results read in place with theirs
    (`hardware_pin`); `commit` is the proof's (its origin's sha). The job that made the result is not among them: the
    manifest names none, and a job of the proof's run found by its name would be a guess; the record of the proof's
    own run names it (producing_job) when it could."""
    evidence = {"key": compared_key(uid, unit, needs), "from_tree": origin_tree(commit, github, trees),
                "restored": restored_pins(plan, uid), "hardware_pin": hardware_pin(plan, uid)}
    return {name: value for name, value in evidence.items() if value}


def producing_job(unit, mapped):
    """GitHub's own id and conclusion of the one job of this attempt that ran a unit (leg_of), for a later run that
    reuses the unit's proof to look up in this record: {job_id, job_conclusion}, the conclusion only once the job
    completed. Empty when no single job of this attempt is the unit's: a unit whose job calls a workflow runs as several
    jobs (gpu-linux / prepare, gpu-linux / linux, ...), none of them the unit's alone, and a name two jobs share maps to
    neither (map_jobs)."""
    leg = leg_of(unit, mapped)
    if leg is None:
        return {}
    found = {"job_id": leg["id"]}
    if leg.get("status") == "completed" and isinstance(leg.get("conclusion"), str):
        found["job_conclusion"] = leg["conclusion"]
    return found


def units_part(plan, gate, outcome, mapped, needs, github):
    """Each unit the plan considered, {result, system, target, from, gate}, and each entry it left out, {result:
    omitted, reason, system, target}: a reused unit's result is "reused" with its proof's origin, and with the proof's
    key, commit tree and pinned artifacts where known (reuse_evidence); a unit run here (scheduled, a hit or not) has
    the id and conclusion of the one job that ran it where there is one (producing_job). The system (macos, windows
    or linux) and target (RID) are the plan's (recorded_place): null when unknown."""
    if not available(plan):
        return UNAVAILABLE
    units, trees = {}, {}
    for uid, unit in plan["units"].items():
        hit = unit.get("hit")
        reused = bool(hit) and not unit["scheduled"]
        probe_status = outcome["units"].get(uid, {}).get("status") if available(outcome) else None
        if probe_status:
            entry = {"result": probe_status}
        elif reused:
            entry = {"result": "reused"}
        else:
            entry = {"result": ran(unit, mapped, needs)}
        entry.update(recorded_place(unit))
        if hit:
            entry["from"] = origin(hit)
        # A unit the plan scheduled ran here, a signing unit with a proof hit on a push too (plan.py: it runs and signs
        # afresh, its tests proven): it carries its own job, never the proof's reuse evidence.
        if reused:
            entry.update(reuse_evidence(uid, unit, entry["from"]["sha"], plan, needs, github, trees))
        elif unit["scheduled"]:
            entry.update(producing_job(unit, mapped))
        if available(gate) and uid in gate.get("units", {}):
            entry["gate"] = gate["units"][uid]
        units[uid] = entry
    for uid, left in plan.get("omitted", {}).items():
        reason = left.get("reason") if isinstance(left, dict) else left  # an older plan wrote the reason alone
        units[uid] = {"result": "omitted", "reason": reason, **recorded_place(left)}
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


def ledger_part(found, needs, names, attempt):
    """The test ledger's entry and why it is there or not (PROVISIONAL names): `ledger` is test-ledger.json when the
    results hold it; "unavailable" when the ledger job ran (succeeded, or failed after writing) and this run's artifacts
    list this attempt's test-ledger-<attempt>, or cannot be listed, but the file is not here: an upload that could not
    be downloaded is a lost ledger, never none; null only when the artifacts are listed and hold no test-ledger of this
    attempt (an earlier attempt's is never this attempt's), or the ledger job never ran. `ledger_job` names the ledger
    job's result as this run's needs report it and whether this attempt's artifact is listed."""
    job = needs.get("ledger") if isinstance(needs, dict) else None
    result = job.get("result", UNAVAILABLE) if isinstance(job, dict) else UNAVAILABLE
    uploaded = UNAVAILABLE if names is None else f"{LEDGER_ARTIFACT}-{attempt}" in names
    if found:
        ledger = LEDGER
    elif result == "skipped" or uploaded is False:
        ledger = None
    else:
        ledger = UNAVAILABLE
    return {"ledger": ledger, "ledger_job": {"result": result, "uploaded": uploaded}}


# --- the GPU hardware runs' results -------------------------------------------------------------------------------------

# A GPU hardware run's results artifact (desktop-capability.yml), hardware-tests-<rid>-<attempt>, named for the attempt
# that made it, with hardware-tests-<rid>.json at its root.
HARDWARE = "hardware-tests-"


@dataclass
class HardwareSource:
    """One GPU unit's hardware run's results as this attempt reads them: its target, the artifact (None when there is
    none to read), the attempt of this run that made it for a unit run here, the proof's origin {run, attempt, sha} for
    a reused one, and why they are unavailable (None when they can be read)."""
    unit: str
    target: str
    artifact: str | None
    attempt: int | None
    origin: dict | None
    unavailable: str | None


def hardware_sources(units, pins, attempt, names):
    """Each GPU unit's hardware run's results this attempt reads, the one choice the ledger and the record share
    (HardwareSource, in GPU_TARGETS' order). A GPU unit the plan ran here: its own upload, the newest
    hardware-tests-<rid>-<n> among `names` (this run's artifacts) up to this attempt, so a rerun that did not run it
    again keeps the earlier attempt's. One it reused: the artifact the plan pinned from the proof's own run and attempt
    on every run (plan.py `hardware`, Pins), read in place by its id (.github/actions/ci-proof-read), never
    restored; a proof whose results cannot be pinned is no proof, so the plan runs that unit here (plan.py). Unavailable,
    with why, when the unit uploaded none, or the plan pinned none (a plan from before it pinned them, or a probe, whose
    GPU unit restores its own evidence): a gap in the results. `units` and `pins` are the plan's units and hardware; a
    unit the plan left out has none."""
    found = []
    for uid, rid in probe.GPU_TARGETS.items():
        unit, base = units.get(uid), HARDWARE + rid
        if not isinstance(unit, dict):
            continue
        if unit.get("scheduled"):
            name = newest_attempt(names, base, attempt)
            found.append(HardwareSource(uid, rid, name, int(name[len(base) + 1:]) if name else None, None,
                                        None if name else f"this run uploaded no {base}-<attempt> up to attempt {attempt}"))
        elif unit.get("hit"):
            pin = pins.get(uid) if isinstance(pins, dict) else None
            if not isinstance(pin, dict) or not pin.get("artifact_id"):
                found.append(HardwareSource(uid, rid, None, None, None, "the plan pinned no hardware results of its proof"))
            else:
                found.append(HardwareSource(uid, rid, pin["name"], None, pin_origin(pin), None))
    return found


def verified_hardware(root, source, run):
    """(path, document) of the hardware results file in the artifact folder `root` (hardware-tests-<rid>.json), or None
    when it is not the file `source` names (HardwareSource), the one check the ledger and the record share. A reused
    unit's: the folder its pinned artifact was read into, whose origin.json (.github/actions/ci-proof-read writes it last,
    once every check passed) must name the proof's origin; without it, or naming another, the read did not complete. The
    file must name its target and, in its own run block, the run and attempt that made it (the proof's, or this run
    `run` and the attempt of its own upload), and hold its tests, each with an outcome and its runs."""
    if root is None:
        return None
    if source.origin is not None and read_json(root, "origin.json") != source.origin:
        return None
    path = Path(root) / f"{HARDWARE}{source.target}.json"
    made = (source.origin["run"], source.origin["attempt"]) if source.origin is not None else (int(run), source.attempt)
    document = read_json(root, path.name)
    own = document.get("run") if isinstance(document, dict) else None
    tests = document.get("tests") if isinstance(document, dict) else None
    if (not isinstance(own, dict) or document.get("target") != source.target or not isinstance(tests, list)
            or not all(isinstance(test, dict) and isinstance(test.get("outcome"), str)
                       and isinstance(test.get("runs") or {}, dict) for test in tests)
            or (own.get("id"), own.get("attempt")) != made):
        return None
    return path, document


def hardware_part(plan, github, run_id, attempt, names, read, results, commit):
    """{rid: [entry] | "unavailable"}: each GPU unit's hardware run's results this attempt reads (hardware_sources), in
    the shape the release lists them (eng/work/release.py hardware_entry: {file, sha256, origin, runs, counts}, the file
    copied into `results` as hardware-tests-<rid>-<run>-<attempt>.json for the archive, media-free). A unit run here:
    its own upload, downloaded from this run, origin this run, that attempt and `commit`. A reused one: the folder the
    record job read its pinned artifact into (`read`/<artifact>, .github/actions/ci-proof-read), origin its proof.
    Anything missing, unreadable or not matching (verified_hardware) is "unavailable"."""
    if not available(plan):
        return UNAVAILABLE
    release = importlib.import_module("release")
    part = {}
    for source in hardware_sources(plan.get("units") or {}, plan.get("hardware"), attempt, names or ()):
        if source.unavailable or results is None:
            part[source.target] = UNAVAILABLE
            continue
        if source.origin is None:
            root = github.download(run_id, source.artifact)
            origin_ = {"run": int(run_id), "attempt": source.attempt, "sha": commit if available(commit) else None}
        else:
            root, origin_ = (Path(read) / source.artifact if read else None), source.origin
        found = verified_hardware(root, source, run_id)
        part[source.target] = UNAVAILABLE if found is None else [
            release.hardware_entry(origin_, found[0], found[1], HARDWARE + source.target, results)]
    return part


def results_part(folder, github=None, run_id=None, names=None, attempt=None):
    """The result files of this run, by file name: the coverage records and recording sidecars from this run's
    artifacts (each Rust gate leg's evidence, the newest up to `attempt`), and any result file in the results folder. A
    target or system without a file has no entry (its job has not written one). An artifact the run holds that cannot be
    downloaded or read is listed as unavailable, never left out; when GitHub cannot list the run's artifacts, coverage
    and recordings are unavailable. A recording artifact of several scripts lists each script's sidecar
    (recording_key). `ledger` here says only whether the results hold the ledger (ledger_part decides the record's
    entry)."""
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
                elif (rust := RUST_ARTIFACT.fullmatch(name)) and newest_attempt(names, rust["base"], attempt) == name:
                    downloaded = github.download(run_id, name)
                    if downloaded is None:
                        parts["rust_coverage"][name] = parts["rust_tests"][name] = UNAVAILABLE
                        continue
                    for path in sorted(Path(downloaded).glob("rust-*.json")):
                        if rust := RUST_COVERAGE.fullmatch(path.name):
                            parts["rust_coverage"][rust["rid"]] = coverage_entry(read_json(downloaded, path.name), path.name)
                        elif rust := RUST_TESTS.fullmatch(path.name):
                            readable = available(read_json(downloaded, path.name))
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


def build_record(env, github, workflow, needs, results=None, parts=None, hardware=None):
    """The run record; with `parts` (a sequence of PARTS), only those parts and the schema, read by the same functions
    and without reading the gate, the jobs or the results. `hardware` is the folder the record job read each reused GPU
    unit's pinned hardware results into (hardware_part)."""
    run_id, attempt = env["GITHUB_RUN_ID"], int(env["GITHUB_RUN_ATTEMPT"])
    names = github.artifacts(run_id)

    def artifact(name, file):
        return artifact_json(github, run_id, names, name, file)

    plan = artifact(newest_attempt(names or (), "ci-plan", attempt), "plan.json")
    source = artifact("ci-source", "source.json")
    record = {
        "schema": SCHEMA,
        "run": run_part(env, github.attempt(run_id, attempt)),
        "source": source_part(env, source, plan, artifact(newest_attempt(names or (), "work-check", attempt), "work.json"),
                              github),
    }
    if parts is not None:
        return {key: record[key] for key in ("schema", *parts)}
    gate = artifact(newest_attempt(names or (), "gate", attempt), "gate.json")
    outcome = artifact("probe-outcome", "probe-outcome.json") if env["GITHUB_EVENT_NAME"] == "workflow_dispatch" else UNAVAILABLE
    jobs = github.jobs(run_id, attempt)
    mapped = None if jobs is None else map_jobs(jobs, workflow, plan)
    record.update({
        "version": env.get("VERSION") or UNAVAILABLE,
        "targets": targets_part(plan),
        "jobs": jobs_part(mapped, workflow, run_id, record["source"]["stage"], plan),
        "units": units_part(plan, gate, outcome, mapped, needs, github),
        **results_part(results, github, run_id, names, attempt),
        "hardware_tests": hardware_part(plan, github, run_id, attempt, names, hardware, results, record["source"]["checkout"]),
    })
    record.update(ledger_part(record["ledger"] == LEDGER, needs, names, attempt))
    return record


def read_workflow(root, repository):
    """The checkout's ci.yml, the reader of its called workflows and the CI units (Workflow); unavailable when ci.yml or
    the units cannot be read."""
    root = Path(root)
    try:
        return Workflow(load_yaml(root / WORKFLOW)["jobs"], lambda path: load_yaml(root / path), repository,
                        load_yaml(root / probe.CATALOG))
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


def newest_command(argv):
    """The newest command (the module's docstring): 0 with the entry's name printed, 1 when there is none."""
    parser = argparse.ArgumentParser(prog="ci-record.py newest", description="the entry of a folder that an attempt "
                                     "reads of an artifact each attempt uploads as <name>-<attempt>")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--folder", help="a download of one folder per artifact")
    source.add_argument("--run", help="a run of $GITHUB_REPOSITORY whose live artifacts to read in place of a folder")
    parser.add_argument("--prefix", required=True, help="the artifact's name before -<attempt>")
    parser.add_argument("--attempt", required=True, type=int, help="the attempt that reads it")
    parser.add_argument("--this-attempt", action="store_true", help="only the attempt's own <name>-<attempt>")
    args = parser.parse_args(argv)
    if args.run is None:
        folder = Path(args.folder)
        names, held = [path.name for path in folder.iterdir()] if folder.is_dir() else [], str(folder)
    else:
        held = f"run {args.run}"
        for read in range(1, (THIS_ATTEMPT_READS if args.this_attempt else 1) + 1):
            if read > 1:
                time.sleep(THIS_ATTEMPT_PAUSE)
            names = live_artifacts(os.environ["GITHUB_REPOSITORY"], args.run, gh_api)
            if names is None:
                print(f"ci-record: the artifacts of run {args.run} could not be read", file=sys.stderr)
                return 1
            if not args.this_attempt or f"{args.prefix}-{args.attempt}" in names:
                break
    name = newest_attempt(names, args.prefix, args.attempt)
    if args.this_attempt and name != f"{args.prefix}-{args.attempt}":
        reads = f" (its artifacts read {THIS_ATTEMPT_READS} times, {THIS_ATTEMPT_PAUSE} s apart)" if args.run else ""
        print(f"ci-record: {held} holds no {args.prefix}-{args.attempt} uploaded by attempt {args.attempt}{reads}",
              file=sys.stderr)
        return 1
    if name is None:
        print(f"ci-record: {held} holds no {args.prefix}-<attempt> up to attempt {args.attempt}", file=sys.stderr)
        return 1
    print(name)
    return 0


def pattern_globs(pattern):
    """The fnmatch patterns a download-artifact pattern spells: each {a,b} choice written out (the one minimatch form
    beside * that the workflow's patterns use), so the artifact names it matches can be read from the run's list."""
    choice = re.search(r"\{([^{}]*)\}", pattern)
    if choice is None:
        return [pattern]
    return [glob for option in choice[1].split(",")
            for glob in pattern_globs(pattern[:choice.start()] + option + pattern[choice.end():])]


def place_download(names, pattern, download, into, outcome):
    """The problems with moving the pattern download in the folder `download` into `into`, one folder per artifact named
    for it, moving it when there are none (the place command, the module's docstring). `outcome` is the download step's
    (steps.<id>.outcome): only a download that succeeded is placed. One that did not run places nothing and must have
    left nothing; one that failed or was cancelled is left where it is, named when it left files (download-artifact
    extracts before it checks the digest), so the reader of `into` names what it lacks, as for a missing download.
    `names` are the run's artifacts: those `pattern` matches say which layout download-artifact gave. One matched: the
    download is that artifact's contents, unless it holds a folder the pattern matches (a file may: hardware-tests-*
    matches the one artifact's own hardware-tests-linux-x64.json; a folder would be an artifact of the other layout).
    Several: the download holds exactly one folder for each. A missing or empty download (it matched nothing) places
    nothing."""
    download, into = Path(download), Path(into)
    entries = sorted(download.iterdir()) if download.is_dir() else []
    held = ", ".join(entry.name for entry in entries)
    if outcome in ("", "skipped"):
        return [f"{download} holds {held}, but its download step did not run"] if entries else []
    if outcome != "success":
        return [f"{download} holds {held}, but its download step ended {outcome}, so none of it is placed"] if entries else []
    if not entries:
        return []
    globs = pattern_globs(pattern)
    matched = sorted(name for name in names if any(fnmatch.fnmatchcase(name, glob) for glob in globs))
    if not matched:
        return [f"{download} holds {held}, but the run holds no artifact matching {pattern}"]
    if len(matched) == 1:
        if any(entry.is_dir() and any(fnmatch.fnmatchcase(entry.name, glob) for glob in globs) for entry in entries):
            return [f"{download} holds {held}, not the contents of {matched[0]}, the one artifact matching {pattern}"]
        moves = [(download, into / matched[0])]
    elif all(entry.is_dir() for entry in entries) and [entry.name for entry in entries] == matched:
        moves = [(download / name, into / name) for name in matched]
    else:
        return [f"{download} holds {held}, not one folder for each artifact matching {pattern}: {', '.join(matched)}"]
    taken = [str(target) for _, target in moves if target.exists()]
    if taken:
        return [f"{', '.join(taken)} already exists, so {download} was not placed"]
    into.mkdir(parents=True, exist_ok=True)
    for source, target in moves:
        shutil.move(source, target)
    return []


PLACE = "eng/ci-record.py place"
PLACE_RUN = ["python3", "-IB", PLACE.split()[0], "place", "--run", "$GITHUB_RUN_ID"]


def download_folders(steps, env=None):
    """{download: folder}: where a job's steps, in their order, leave what each download step fetches, keyed by its
    pattern (or its name, for a download by name): the step's own path, or, when a later place step moves it, that
    step's folder. A place step counts only as the workflow writes it: exactly PLACE_RUN followed by --download
    quadruples and nothing else (no prefix, other run or `|| true`), with no `if` or `working-directory`, and a
    non-empty GH_TOKEN (its env over the job's `env`), which reading the run's artifacts needs. It moves a download
    only when its --download gives the step's pattern and path and the step's own outcome (steps.<id>.outcome). The
    workflow tests read the ledger and release jobs' handoffs with it, so a place step above its downloads, changed,
    without its token, or given another path or outcome leaves the download in its own path. A step's
    ${{ runner.temp }} is its script's $RUNNER_TEMP."""
    folders, ids = {}, {}
    for step in steps:
        given = step.get("with") or {}
        if str(step.get("uses", "")).startswith("actions/download-artifact@"):
            key = given.get("pattern") or given.get("name")
            folders[key] = str(given.get("path")).replace("${{ runner.temp }}", "$RUNNER_TEMP")
            ids[key] = step.get("id")
            continue
        if PLACE not in str(step.get("run", "")) or step.keys() & {"if", "working-directory"}:
            continue
        if not {**(env or {}), **(step.get("env") or {})}.get("GH_TOKEN"):
            continue
        words = shlex.split(step["run"])
        given = words[len(PLACE_RUN):]
        if words[:len(PLACE_RUN)] != PLACE_RUN or len(given) % 5 or any(word != "--download" for word in given[::5]):
            continue
        for at in range(0, len(given), 5):
            pattern, folder, into, outcome = given[at + 1:at + 5]
            if (folders.get(pattern) == folder and ids.get(pattern)
                    and outcome == f"${{{{ steps.{ids[pattern]}.outcome }}}}"):
                folders[pattern] = into
    return folders


def place_command(argv):
    """The place command (the module's docstring): 0 when every download is placed, 1 naming each problem."""
    parser = argparse.ArgumentParser(prog="ci-record.py place", description="put each artifact a step downloaded by "
                                     "pattern into a folder of its name")
    parser.add_argument("--run", required=True, help="the run of $GITHUB_REPOSITORY the downloads came from")
    parser.add_argument("--download", nargs=4, action="append", required=True,
                        metavar=("PATTERN", "FOLDER", "INTO", "OUTCOME"),
                        help="the step's pattern, the path it downloaded into, the folder to place each artifact in, and "
                             "the step's outcome (success, failure, cancelled or skipped)")
    args = parser.parse_args(argv)
    names = set()
    if any(outcome == "success" and Path(folder).is_dir() and any(Path(folder).iterdir())
           for _, folder, _, outcome in args.download):
        names = live_artifacts(os.environ["GITHUB_REPOSITORY"], args.run, gh_api)
        if names is None:
            print(f"ci-record: the artifacts of run {args.run} could not be read, so no download was placed",
                  file=sys.stderr)
            return 1
    problems = [problem for pattern, folder, into, outcome in args.download
                for problem in place_download(names, pattern, folder, into, outcome)]
    for problem in problems:
        print(f"ci-record: {problem}", file=sys.stderr)
    return 1 if problems else 0


def main(argv=None):
    argv = sys.argv[1:] if argv is None else list(argv)
    if argv[:1] == ["newest"]:
        return newest_command(argv[1:])
    if argv[:1] == ["place"]:
        return place_command(argv[1:])
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--output", required=True)
    parser.add_argument("--results")
    parser.add_argument("--parts", type=read_parts, help="write only these parts: run,source (no gate, jobs or results)")
    parser.add_argument("--hardware", help="the folder each reused GPU unit's pinned hardware results were read into, "
                                           "one folder per artifact (.github/actions/ci-proof-read)")
    args = parser.parse_args(argv)
    if args.parts is not None and (args.results is not None or args.hardware is not None):
        parser.error("--parts writes the run and source parts only; --results and --hardware belong to the whole record")
    env = os.environ
    with tempfile.TemporaryDirectory() as work:
        whole = args.parts is None
        record = build_record(env, GitHub(env["GITHUB_REPOSITORY"], work),
                              read_workflow(ROOT, env["GITHUB_REPOSITORY"]) if whole else None,
                              read_needs(env.get("NEEDS")) if whole else None, args.results, args.parts, args.hardware)
    Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    Path(args.output).write_text(json.dumps(record, indent=1) + "\n", encoding="utf-8")
    unavailable = sorted(key for key, value in record.items() if value == UNAVAILABLE)
    for name, reasons in unmapped(record["jobs"]) if whole else ():
        print(f"::warning::ci-record: job {name!r}: {'; '.join(reasons)}", file=sys.stderr)
    print(f"{args.output}: run {record['run']['id']} attempt {record['run']['attempt']}"
          + (f"; unavailable: {', '.join(unavailable)}" if unavailable else ""))
    return 0


if __name__ == "__main__":
    sys.exit(main())
