"""Schedule ordinary CI and pinned probes using the same proof store and workflow definitions."""
import datetime
import json
import os
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from probe import (CATALOG, GPU_TARGETS, RequestError, Source, in_stage, placed, read_ci_line,  # noqa: E402
                   read_request, resolve, system_units)
from proofs import (Definitions, Lookup, load_yaml, newest_attempt, obj, origin, per_attempt as attempt_artifacts,  # noqa: E402
                    run, sha, tree_hash)


env = os.environ

# The folders that hold no code: a change only there (or only to *.md files) builds nothing again.
NO_CODE = ("docs/", "design/")
# Under RUNNER_TEMP: every run's plan.json (the ci-plan artifact), and a probe's request, resolved plan and plan.json (the
# probe-request artifact).
PLAN_DIRECTORY = "ci-plan"
PROBE_DIRECTORY = "ci-probe"


class Pins:
    """The exact artifact a restore takes, read from the artifacts API: the one live artifact of that name that the
    proof's own run uploaded during the attempt that made it (created at or after that attempt started and before the
    next one did; the source's attempt, run_plan's made), from a run that built the proof's commit, with the SHA-256 digest GitHub recorded for it at upload
    (the API's `digest`), and that GitHub keeps past now (its `expires_at`, also recorded). The restore job, and the
    ledger and record jobs that read a reused GPU unit's hardware results in place (.github/actions/ci-proof-read),
    take that artifact by id, refuse it unless GitHub still records that digest for it and has not let it expire, and
    download-artifact refuses bytes that do not hash to it. A pull request run's commit is the
    merge commit GitHub made, which no run record holds, so only the run and attempt are checked for one. Anything
    GitHub cannot answer, or more or fewer than one such artifact, is no pin."""

    def __init__(self, lookup, now=None):
        self.lookup, self.answers = lookup, {}
        self.now = now or datetime.datetime.now(datetime.timezone.utc)

    def read(self, path):
        if path not in self.answers:
            self.answers[path] = self.lookup.api(f"repos/{self.lookup.repo}/{path}")
        return self.answers[path]

    def started(self, run_id, attempt):
        pages = self.read(f"actions/runs/{run_id}/attempts/{attempt}")
        started = pages[0].get("run_started_at") if pages else None
        return datetime.datetime.fromisoformat(started) if started else None

    def __call__(self, source, name):
        """({artifact_id, digest, expires_at}, None), or (None, why there is no pin). `source` is where the proof's run
        made the artifact, {run, attempt, sha} (origin's shape, run_plan's made)."""
        run_id, attempt, commit = source["run"], source["attempt"], source["sha"]
        if attempt is None or commit is None:
            return None, "its proof records no attempt or no commit"
        pages = self.read(f"actions/runs/{run_id}")
        if not pages:
            return None, f"run {run_id} could not be read"
        record = pages[0]
        if record.get("event") != "pull_request" and record.get("head_sha") != commit:
            return None, f"run {run_id} built {record.get('head_sha')}, not the proof's commit {commit}"
        attempts = record.get("run_attempt")
        if not isinstance(attempts, int) or attempt > attempts:
            return None, f"run {run_id} has no attempt {attempt}"
        start = self.started(run_id, attempt)
        end = self.started(run_id, attempt + 1) if attempt < attempts else None
        if start is None or (attempt < attempts and end is None):
            return None, f"the start of run {run_id} attempt {attempt} or the next could not be read"
        listed = self.read(f"actions/runs/{run_id}/artifacts?name={name}&per_page=100")
        if listed is None:
            return None, f"the artifacts of run {run_id} could not be read"
        made = [artifact for page in listed for artifact in page["artifacts"]
                if artifact["name"] == name and not artifact["expired"]
                and (artifact.get("workflow_run") or {}).get("id") == run_id
                and start <= datetime.datetime.fromisoformat(artifact["created_at"])
                and (end is None or datetime.datetime.fromisoformat(artifact["created_at"]) < end)]
        if len(made) != 1:
            return None, f"run {run_id} attempt {attempt} holds {len(made)} live {name} artifacts, not one"
        digest = made[0].get("digest")
        if not isinstance(digest, str) or not digest.startswith("sha256:"):
            return None, f"GitHub records no SHA-256 digest for {name} (artifact {made[0]['id']}) of run {run_id}"
        expires = made[0].get("expires_at")
        if not isinstance(expires, str) or datetime.datetime.fromisoformat(expires) <= self.now:
            return None, (f"{name} (artifact {made[0]['id']}) of run {run_id} " + (f"expired at {expires}"
                          if isinstance(expires, str) else "has no expiry time GitHub gives"))
        return {"artifact_id": made[0]["id"], "digest": digest, "expires_at": expires}, None


def outputs(values):
    with open(env["GITHUB_OUTPUT"], "a", encoding="utf-8") as f:
        for name, value in values.items():
            f.write(f"{name}={value if isinstance(value, str) else json.dumps(value, separators=(',', ':'))}\n")


def prepare_request(directory):
    commit = run("git", "rev-parse", "HEAD").strip()
    if (commit != env.get("PROBE_SHA") or commit != env["GITHUB_SHA"]
            or commit != env.get("GITHUB_WORKFLOW_SHA") or not env["GITHUB_REF"].startswith("refs/heads/probe/")):
        raise RequestError("dispatch the probe workflow on a probe/* ref at the exact requested source SHA")
    raw = env["PROBE_REQUEST"]
    source = Source(commit)
    probe = resolve(read_request(raw), source.catalog(), source)
    directory.mkdir(parents=True, exist_ok=True)
    (directory / "request.yaml").write_text(raw, encoding="utf-8")
    (directory / "resolved-plan.json").write_text(json.dumps(probe, indent=2) + "\n", encoding="utf-8")
    outputs({"channel": probe["channel"], "version_tests": str(probe["version_tests"]).lower()})


# Source excludes .github/ (each job hashes the definitions it uses) and what is no code (the ship step's rule): the docs
# (the change records, docs/changes, among them), the design pages and every *.md, so a commit that changes only those
# reuses every unit's proof.
def not_source(path):
    return path.startswith((".github/",) + NO_CODE) or path.endswith(".md")


def not_test_support(path):
    return path.startswith((".github/", "src/", "tests/", "analyzers/", "rust/") + NO_CODE) or path.endswith(".md")


def run_plan(probe=None):
    legacy = env["EVENT"] == "workflow_dispatch" and probe is None
    units = probe["units"] if probe else load_yaml(CATALOG)
    by_id = {u["id"]: u for u in units}
    assert len(by_id) == len(units), "duplicate unit ids"
    source = tree_hash(not_source)
    test_support = tree_hash(not_test_support)
    definitions = Definitions(env["WORKFLOW"])

    def is_ref(name):
        return (env["GITHUB_REF"] == "refs/heads/" + name or env["BASE_REF"] == name
                or env["MERGE_GROUP_BASE"] == "refs/heads/" + name)

    stage = probe["stage"] if probe else next((s for s in ("main", "dev", "fast") if is_ref(s)), "working")
    push = env["EVENT"] == "push"
    releasing = push and env["GITHUB_REF"] in ("refs/heads/fast", "refs/heads/dev", "refs/heads/main")
    # A pull request's CI line adds units to its own run only: they keep their ordinary proof keys, so a later stage
    # reuses what they proved. Other events have no description (PR_BODY is empty) and take the stage's defaults.
    names = [] if probe or legacy else read_ci_line(env.get("PR_BODY"))
    added = system_units(names, units)
    relevant = [uid for uid, unit in by_id.items() if in_stage(unit, stage) or uid in added]
    if legacy:
        relevant = ["gpu-windows"]

    keys = {}
    gpu_runners = {"gpu-linux": env.get("PROBE_GPU_LINUX"), "gpu-windows": env.get("PROBE_GPU_WINDOWS")}

    def key(uid):
        if uid not in keys:
            unit = by_id[uid]
            scope = obj(unit["source"]) if "source" in unit else source
            assert scope, f"{uid}: source {unit.get('source')} does not exist"
            inputs = {"v": 1, "source": scope, "definition": definitions(unit["job"]),
                      "matrix": unit.get("matrix"), "paths": {p: obj(p) for p in unit.get("paths", [])},
                      "upstream": {dep: key(dep) for dep in unit.get("upstream", [])}}
            if probe:
                inputs["probe"] = {"commit": probe["commit"], "type": probe["run_type"], "stage": stage,
                                   "version": env["PROBE_VERSION"], "unit": uid, "scope": unit["scope"]}
                if unit["kind"] == "build":
                    inputs["probe"]["public_signing_key"] = sha(env.get("PROBE_PUBLIC_KEY", ""))
                if unit["job"] in gpu_runners:
                    inputs["probe"]["runner"] = gpu_runners[unit["job"]]
            keys[uid] = sha(inputs)
        return keys[uid]

    if not legacy:
        for uid in by_id:
            key(uid)
    # Each restored artifact with the unit, the proof's run, attempt and commit it comes from, and the exact artifact
    # (its id and digest, Pins) (plan.json); the restore job's matrix takes the name, the run, the id and the digest,
    # and, for an artifact the catalog marks `origin: true`, the origin, which it writes into the artifact as
    # origin.json. A probe's units name their artifacts only, by the catalog's names, so the marks come from the catalog
    # either way.
    catalog = load_yaml(Path(__file__).resolve().parents[3] / CATALOG)
    marked = {artifact["name"] for unit in catalog for artifact in unit.get("artifacts", []) if artifact.get("origin")}
    # An artifact the catalog marks `attempt: true` (a leg's evidence, evidence-<build>, ci.yml; a GPU unit's hardware
    # run's results, hardware-tests-<rid>, desktop-capability.yml) is uploaded as <name>-<attempt> by each attempt that
    # makes it, and a proof that records it records that name (.github/actions/ci-proof-save attempt-artifacts): the
    # plan pins that upload, from the attempt its name gives (made, below). Its restore matrix entry also carries the catalog's name as
    # `base`, so the restore job uploads its copy into this run as <base>-<this attempt> (.github/actions/
    # ci-proof-restore upload-name): <name>-<n> always means "uploaded by attempt n of the run it is in", and each reader
    # takes the newest n up to its own attempt (eng/ci-record.py newest_attempt).
    per_attempt = attempt_artifacts(catalog)

    def made(base, hit):
        """(name, producer): the name the proof's run uploaded the catalog's artifact `base` under, and where it was made,
        {run, attempt, sha} (origin's shape), the one answer the pin (Pins), the restore's origin (origin.json) and the
        hardware pin's origin take. Any artifact but an `attempt: true` one is `base`, from the proof's own attempt. An
        `attempt: true` one is <base>-<n>, which means "uploaded by attempt n of the run it is in" (.github/ci-units.yml),
        so it was made in attempt n: the name the proof's manifest records (.github/actions/ci-proof-save
        attempt-artifacts: the upload its run held, n up to the proof's attempt, which need not be the proof's own when a
        later attempt reran the save alone, ci.yml gpu-proof-save). A proof saved before it recorded that name, or one
        that does not record the artifact, gives <base>-<the proof's own attempt>."""
        producer = origin(hit)
        if base not in per_attempt:
            return base, producer
        recorded = newest_attempt(hit["artifacts"], base, producer["attempt"]) if producer["attempt"] is not None else None
        if recorded is None:
            return f"{base}-{hit['attempt']}", producer
        return recorded, origin({**hit, "attempt": recorded[len(base) + 1:]})

    lookup = Lookup(env["WORKFLOW"], os.path.join(env["RUNNER_TEMP"], "ci-proof-plan"))
    hits, notes = {}, {}
    for uid in relevant:
        unit = by_id[uid]
        if legacy or (probe and unit["execution"] == "fresh"):
            notes[uid] = "legacy fixture dispatch" if legacy else "fresh execution requested"
            continue
        lookup.job_env = lambda unit=unit: definitions.env(unit["job"])
        # A probe's proof must record the artifacts the probe's unit names. Its `attempt: true` ones it records as
        # <name>-<the attempt that uploaded it>, which no name here can say before the proof is found: the pin of each
        # (below, Pins: the one live artifact of that name the proof's own run uploaded during that attempt) is their
        # check.
        options = {"probe_commit": probe["commit"],
                   "required_artifacts": [name for name in unit["artifacts"] if name not in per_attempt]} if probe else {}
        hit, notes[uid] = lookup.find(uid, keys[uid], **options)
        if hit:
            hits[uid] = {k: v for k, v in hit.items() if k != "dir"}

    def restored_names(uid, scheduled):
        if probe:
            # Retain evidence as well as any artifact another job consumes.
            return by_id[uid]["artifacts"]
        if uid in scheduled and not by_id[uid].get("signs"):
            return []
        if uid in scheduled:
            # A unit that runs here never also restores its `for: release` artifacts (docs/feature-release-tracking-spec.html,
            # "In plan.py, a unit that is scheduled in this run never also restores its for: release artifacts"): a signing
            # unit runs on a push with its tests proven and uploads its recording and install layouts itself. It restores
            # only what its proven tests skip, which is what its proof recorded (the job saves that proof only when its
            # tests ran): its coverage, for a coverage leg that runs here, and its evidence, the test ledger's and the
            # release's only copy (`ledger: true`).
            return [artifact["name"] for artifact in by_id[uid].get("artifacts", [])
                    if made(artifact["name"], hits[uid])[0] in hits[uid]["artifacts"]
                    and (artifact.get("ledger") or (artifact["for"] != "release" and artifact["for"] in scheduled))]
        # A proven test leg skips its tests and its evidence upload, so the artifact the test ledger reads (marked
        # `ledger: true`: the leg's test catalogs and results) is restored on every run the ledger job runs on, every one
        # but a probe (eng/test-ledger.py, the ledger job in ci.yml).
        return [artifact["name"] for artifact in by_id[uid].get("artifacts", [])
                if artifact.get("ledger") or artifact["for"] in scheduled or (artifact["for"] == "release" and releasing)]

    pins = Pins(lookup)
    # Each reused GPU unit's `attempt: true` artifact (its hardware run's results, hardware-tests-<rid>-<attempt>) is
    # pinned on every run but a probe, not only on a releasing one, for the ledger and record jobs to read in place by
    # that id (.github/actions/ci-proof-read); it is restored only as restored_names says (for a release). Its pin is
    # checked with the artifacts the unit restores, so one that cannot be made is handled as theirs is: no proof (below).
    # Only a GPU unit's (GPU_TARGETS, the units the ledger and record read hardware results of): a test leg's evidence,
    # also `attempt: true`, is restored for the ledger instead. A probe's GPU unit names its own evidence artifact
    # (probe-<gpu>-evidence, probe.py), which it restores with the others, and no hardware-tests artifact.
    read_in_place = {unit["id"]: [artifact["name"] for artifact in unit.get("artifacts", []) if artifact.get("attempt")]
                     for unit in catalog if unit["id"] in GPU_TARGETS}
    while True:
        scheduled = {uid for uid in relevant if uid not in hits or (push and by_id[uid].get("signs"))}
        for uid in sorted(scheduled):
            scheduled.update(by_id[uid].get("forces", []))
        restored, hardware, refused = [], {}, {}
        for uid, hit in hits.items():
            restoring = restored_names(uid, scheduled)
            reading = read_in_place.get(uid, []) if uid not in scheduled and not probe else []
            for base in dict.fromkeys([*restoring, *reading]):
                name, producer = made(base, hit)
                pin, why = pins(producer, name)
                if pin is None:
                    refused.setdefault(uid, f"its artifact {name} cannot be restored exactly: {why}")
                    continue
                if base in restoring:
                    restored.append({"name": name, "run_id": hit["run_id"], "unit": uid, "from": producer, **pin,
                                     **({"base": base} if base in per_attempt else {})})
                    if base in marked:
                        marked.add(name)
                if base in reading:
                    hardware[uid] = {"name": name, "run_id": hit["run_id"], "origin_run": producer["run"],
                                     "origin_attempt": producer["attempt"], "origin_sha": producer["sha"], **pin}
        if not refused:
            break
        # A proof whose artifacts cannot be pinned is no proof: the unit runs here, which can change what the others
        # restore, so the plan is made again without it.
        for uid, why in refused.items():
            print(f"{uid}: run {hits.pop(uid)['run_id']}: {why}")
            notes[uid] = why
    # Every matrix value is a string or a number: GitHub names each leg `restore (<values>)`, and how it shows an object
    # there is not documented, so the origin goes as three values (written into origin.json unchanged). `name` is the
    # proof's artifact the restore reads; `base`, for an `attempt: true` one, the name its copy takes in this run with
    # this attempt (above).
    restore = [{"name": entry["name"], "run_id": entry["run_id"], "artifact_id": entry["artifact_id"],
                "digest": entry["digest"], **({"base": entry["base"]} if "base" in entry else {}),
                **({"origin_run": entry["from"]["run"], "origin_attempt": entry["from"]["attempt"],
                    "origin_sha": entry["from"]["sha"]} if entry["name"] in marked else {})}
               for entry in restored]

    matrices, jobs_run = {}, []
    for uid, unit in by_id.items():
        job = unit["job"]
        if "matrix" in unit:
            legs = matrices.setdefault(job, [])
            if uid in scheduled and unit["matrix"] not in legs:
                legs.append(unit["matrix"])
        if uid in scheduled and job not in jobs_run:
            jobs_run.append(job)

    assert "restore" not in matrices, "a unit's job is named restore"
    legs = {**matrices, "restore": restore}

    unit_results = {uid: {"job": by_id[uid]["job"], "gate": bool(by_id[uid].get("gate")),
                          "scheduled": uid in scheduled, "hit": hits.get(uid)} for uid in relevant}
    tasks, test_inputs = {}, {"support": test_support,
                             "definitions": {by_id[uid]["job"]: definitions(by_id[uid]["job"]) for uid in relevant}}
    if probe:
        test_inputs["probe"] = {"commit": probe["commit"], "scopes": {}}
        for uid, unit in by_id.items():
            kind = unit["kind"]
            # The artifacts the unit's job uploads, by the catalog's names; those it uploads as <name>-<attempt>
            # (`attempt: true`) again in attempt_artifacts, for its proof to record so (ci.yml, ci-proof-save).
            task = {"unit": uid, "run": uid in scheduled, "scope": unit["scope"], "artifacts": unit["artifacts"],
                    "attempt_artifacts": [name for name in unit["artifacts"] if name in per_attempt]}
            if kind == "diagnostics":
                task["timeout"] = 20 + 4 * len(unit["scope"]["scripts"])
                task["script_paths"] = "\n".join(sorted(unit["scope"]["scripts"]))
            tasks.setdefault(unit["ci_unit"], {})[kind] = task
            unit_results[uid].update(task, execution=unit["execution"], selection=unit["selection"],
                                     lookup=notes[uid], key=keys[uid])
            if kind in {"tests", "target-tests"}:
                test_inputs["probe"]["scopes"][unit["ci_unit"]] = {
                    "execution": unit["execution"], "key": keys[uid],
                }

    out = {
        "stage": stage, "run": jobs_run, "matrices": matrices,
        "mac_matrix": [u["matrix"] for u in units if u["job"] == "macos"] if not probe else [],
        "proven": sorted(hits), "restore": restore, "hardware": hardware, "units": unit_results, "keys": keys,
        "test_inputs": test_inputs, "tasks": tasks,
        "need_version": str(not legacy and any(by_id[uid].get("version") for uid in scheduled)).lower(),
        "mode": "probe" if probe else "legacy" if legacy else "normal",
        "gpu_proof_save": probe["gpu_proof_save"] if probe else "",

    }
    outputs(out)
    # Every run keeps its plan (the ci-plan artifact, .github/actions/ci-proof-plan/action.yml): the units it considered,
    # which ran here, which reused a proof and from where, the restored artifacts and the units left out with the reason.
    # A probe also keeps it with its request.
    # Each unit it considered and each entry it left out carries its system and target (probe.placed, the lookup the run
    # record places its jobs with: the unit's own matrix and job against the CI units, and a probe build unit's scope),
    # and a probe's left-out entry the target it was left out for (probe.resolve omitted_places). Never from a name.
    planned = {uid: {**result, "matrix": by_id[uid].get("matrix")} for uid, result in unit_results.items()}

    def where(uid):
        system, target = placed(by_id[uid]["job"], by_id[uid].get("matrix"), catalog, planned.values())
        return {"system": system, "target": target}

    if probe:
        omitted = {name: {"reason": reason, **probe["omitted_places"][name]} for name, reason in probe["omitted"].items()}
    else:
        reason = "a legacy fixture dispatch plans gpu-windows only" if legacy else f"not in stage {stage}"
        omitted = {uid: {"reason": reason, **where(uid)} for uid in by_id if uid not in relevant}
    document = json.dumps({
        "run_id": env["GITHUB_RUN_ID"], "run_attempt": env.get("GITHUB_RUN_ATTEMPT"),
        "source_sha": probe["commit"] if probe else env["GITHUB_SHA"], "workflow_sha": env["GITHUB_WORKFLOW_SHA"],
        "version": env["PROBE_VERSION"] if probe else None, "mode": probe["run_type"] if probe else out["mode"],
        "stage": stage, "systems": probe["systems"] if probe else None, "ci_line": names,
        "work": probe["work"] if probe else None, "omitted": omitted,
        # A matrix unit's values name its job leg (GitHub names a leg `<job> (<values>)`).
        "units": {uid: {**unit, **where(uid)} for uid, unit in planned.items()},
        "restore": restored,
        # Each reused GPU unit's hardware results, pinned for the ledger and record jobs to read in place (see above).
        "hardware": hardware,
        # The exact legs each matrix job that takes its matrix from this plan receives (ci.yml `include: ${{
        # fromJSON(needs.plan.outputs.matrices).<job> }}`, and the restore job's `restore`): {job: [leg, ...]}, each leg
        # the values the job's matrix gets, in their order.
        "legs": legs,
    }, indent=2) + "\n"
    for directory in [PLAN_DIRECTORY] + ([PROBE_DIRECTORY] if probe else []):
        Path(env["RUNNER_TEMP"], directory).mkdir(parents=True, exist_ok=True)
        Path(env["RUNNER_TEMP"], directory, "plan.json").write_text(document, encoding="utf-8")
    with open(env["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as f:
        if probe:
            f.write(f"### Probe source and workflow\n\n`{probe['commit']}` · {probe['run_type']} · {env['PROBE_VERSION']}\n\n")
            f.write("Systems: " + ", ".join(probe["systems"]) + "\n\n")
        if names:
            f.write("CI line adds: " + " ".join("+" + name for name in names) + "\n\n")
        f.write(f"### Run plan ({stage} stage, source {source[:12]})\n\n| unit | key | proof | this run |\n|---|---|---|---|\n")
        for uid in relevant:
            hit = hits.get(uid)
            proof = f"[run {hit['run_id']}](https://github.com/{lookup.repo}/actions/runs/{hit['run_id']})" if hit else notes[uid]
            mode = ("signs (tests proven)" if hit else "runs") if uid in scheduled else "skips (proven)"
            f.write(f"| {uid} | `{keys.get(uid, '')[:12]}` | {proof} | {mode} |\n")
        if probe:
            for unit, reason in probe["omitted"].items():
                f.write(f"\n- `{unit}`: {reason}\n")
    print(json.dumps(out, indent=1))


if __name__ == "__main__":
    folder = Path(env["RUNNER_TEMP"], PROBE_DIRECTORY)
    try:
        if sys.argv[1:] == ["--prepare-request"]:
            prepare_request(folder)
        else:
            probe = json.loads((folder / "resolved-plan.json").read_text()) if env.get("PROBE_REQUEST") else None
            run_plan(probe)
    except (RequestError, subprocess.CalledProcessError) as error:
        sys.exit(f"::error::{error}")
