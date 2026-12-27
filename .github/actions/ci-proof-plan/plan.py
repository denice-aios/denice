"""Schedule ordinary CI and pinned probes using the same proof store and workflow definitions."""
import json
import os
from pathlib import Path
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from probe import (CATALOG, RequestError, Source, in_stage, read_ci_line, read_request, resolve,  # noqa: E402
                   system_units)
from proofs import Definitions, Lookup, load_yaml, obj, origin, run, sha, tree_hash  # noqa: E402


env = os.environ

# The folders that hold no code: a change only there (or only to *.md files) builds nothing again.
NO_CODE = ("docs/", "design/")
# Under RUNNER_TEMP: every run's plan.json (the ci-plan artifact), and a probe's request, resolved plan and plan.json (the
# probe-request artifact).
PLAN_DIRECTORY = "ci-plan"
PROBE_DIRECTORY = "ci-probe"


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


def run_plan(probe=None):
    legacy = env["EVENT"] == "workflow_dispatch" and probe is None
    units = probe["units"] if probe else load_yaml(CATALOG)
    by_id = {u["id"]: u for u in units}
    assert len(by_id) == len(units), "duplicate unit ids"
    # Source excludes .github/ (each job hashes the definitions it uses) and what is no code (the ship step's rule): the
    # docs, the design pages and every *.md, so a commit that changes only those reuses every unit's proof.
    source = tree_hash(lambda path: path.startswith((".github/",) + NO_CODE) or path.endswith(".md"))
    test_support = tree_hash(lambda path: path.startswith(
        (".github/", "src/", "tests/", "analyzers/", "rust/") + NO_CODE) or path.endswith(".md"))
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
    lookup = Lookup(env["WORKFLOW"], os.path.join(env["RUNNER_TEMP"], "ci-proof-plan"))
    hits, notes = {}, {}
    for uid in relevant:
        unit = by_id[uid]
        if legacy or (probe and unit["execution"] == "fresh"):
            notes[uid] = "legacy fixture dispatch" if legacy else "fresh execution requested"
            continue
        lookup.job_env = lambda unit=unit: definitions.env(unit["job"])
        options = {"probe_commit": probe["commit"], "required_artifacts": unit["artifacts"]} if probe else {}
        hit, notes[uid] = lookup.find(uid, keys[uid], **options)
        if hit:
            hits[uid] = {k: v for k, v in hit.items() if k != "dir"}

    scheduled = {uid for uid in relevant if uid not in hits or (push and by_id[uid].get("signs"))}
    for uid in sorted(scheduled):
        scheduled.update(by_id[uid].get("forces", []))

    # Each restored artifact with the unit and the proof's run, attempt and commit it comes from (plan.json); the restore
    # job's matrix takes the name and the run to download from, and, for an artifact the catalog marks `origin: true`,
    # that origin, which it writes into the artifact as origin.json. A probe's units name their artifacts only, so the
    # marks come from the catalog either way.
    marked = {artifact["name"] for unit in load_yaml(Path(__file__).resolve().parents[3] / CATALOG)
              for artifact in unit.get("artifacts", []) if artifact.get("origin")}
    restored = []
    for uid, hit in hits.items():
        if probe:
            # Retain evidence as well as any artifact another job consumes.
            artifact_names = by_id[uid]["artifacts"]
        elif uid not in scheduled or by_id[uid].get("signs"):
            # A proven test leg skips its tests and its evidence upload, so the artifact the test ledger reads (marked
            # `ledger: true`: the leg's test catalogs and results) is restored on every run the ledger job runs on,
            # every one but a probe (eng/test-ledger.py, the ledger job in ci.yml).
            artifact_names = [artifact["name"] for artifact in by_id[uid].get("artifacts", [])
                              if (artifact["for"] == "release" and releasing) or artifact["for"] in scheduled
                              or artifact.get("ledger")]
        else:
            artifact_names = []
        restored.extend({"name": name, "run_id": hit["run_id"], "unit": uid, "from": origin(hit)} for name in artifact_names)
    restore = [{"name": entry["name"], "run_id": entry["run_id"], **({"from": entry["from"]} if entry["name"] in marked else {})}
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

    unit_results = {uid: {"job": by_id[uid]["job"], "gate": bool(by_id[uid].get("gate")),
                          "scheduled": uid in scheduled, "hit": hits.get(uid)} for uid in relevant}
    tasks, test_inputs = {}, {"support": test_support,
                             "definitions": {by_id[uid]["job"]: definitions(by_id[uid]["job"]) for uid in relevant}}
    if probe:
        test_inputs["probe"] = {"commit": probe["commit"], "scopes": {}}
        for uid, unit in by_id.items():
            kind = unit["kind"]
            task = {"unit": uid, "run": uid in scheduled, "scope": unit["scope"], "artifacts": unit["artifacts"]}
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
        "proven": sorted(hits), "restore": restore, "units": unit_results, "keys": keys,
        "test_inputs": test_inputs, "tasks": tasks,
        "need_version": str(not legacy and any(by_id[uid].get("version") for uid in scheduled)).lower(),
        "mode": "probe" if probe else "legacy" if legacy else "normal",
        "gpu_proof_save": probe["gpu_proof_save"] if probe else "",

    }
    outputs(out)
    # Every run keeps its plan (the ci-plan artifact, .github/actions/ci-proof-plan/action.yml): the units it considered,
    # which ran here, which reused a proof and from where, the restored artifacts and the units left out with the reason.
    # A probe also keeps it with its request.
    if probe:
        omitted = probe["omitted"]
    else:
        reason = "a legacy fixture dispatch plans gpu-windows only" if legacy else f"not in stage {stage}"
        omitted = {uid: reason for uid in by_id if uid not in relevant}
    document = json.dumps({
        "run_id": env["GITHUB_RUN_ID"], "run_attempt": env.get("GITHUB_RUN_ATTEMPT"),
        "source_sha": probe["commit"] if probe else env["GITHUB_SHA"], "workflow_sha": env["GITHUB_WORKFLOW_SHA"],
        "version": env["PROBE_VERSION"] if probe else None, "mode": probe["run_type"] if probe else out["mode"],
        "stage": stage, "systems": probe["systems"] if probe else None, "ci_line": names,
        "work": probe["work"] if probe else None, "omitted": omitted,
        # A matrix unit's values name its job leg (GitHub names a leg `<job> (<values>)`).
        "units": {uid: {**result, "matrix": by_id[uid].get("matrix")} for uid, result in unit_results.items()},
        "restore": restored,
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
