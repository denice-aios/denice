"""Check that each scheduled probe unit and reused result produced its declared evidence."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from proofs import newest_attempt, run  # noqa: E402

# The requester's test filters selected no hardware test on that GPU machine. The machine's other work
# (its diagnostics recording) decides its result.
EMPTY_SELECTION = "no hardware tests selected by the requested filters"
PASSED = {"success", "reused", EMPTY_SELECTION}


def requested_work(repo, run_id):
    """The probe request's `work` from this run's plan.json (the probe-request artifact), or "unavailable" when the
    plan cannot be read."""
    with tempfile.TemporaryDirectory() as directory:
        try:
            run("gh", "run", "download", run_id, "--repo", repo, "-n", "probe-request", "-D", directory)
            return json.loads(Path(directory, "plan.json").read_text(encoding="utf-8"))["work"]
        except (subprocess.CalledProcessError, OSError, ValueError, KeyError, TypeError):
            return "unavailable"


def main():
    env = os.environ
    units = json.loads(env["PROBE_UNITS"])
    needs = json.loads(env["PROBE_NEEDS"])
    repo, run_id, attempt = env["GITHUB_REPOSITORY"], env["GITHUB_RUN_ID"], int(env["GITHUB_RUN_ATTEMPT"])
    pages = json.loads(run("gh", "api", "--paginate", "--slurp",
                           f"repos/{repo}/actions/runs/{run_id}/artifacts?per_page=100"))
    run_url = f"https://github.com/{repo}/actions/runs/{run_id}"
    artifacts = {item["name"]: f"{run_url}/artifacts/{item['id']}" for page in pages for item in page["artifacts"]
                 if not item["expired"]}
    failures = []
    outcomes = {}
    for name, unit in units.items():
        job = needs[unit["job"]]
        state = job["result"]
        proof_name = "probe-proof-" + unit["key"]
        if unit["hit"]:
            state = "reused"
        elif name in {"gpu-linux", "gpu-windows"}:
            if job["outputs"].get("gpu_passed") == "true":
                state = "success"
            elif job["outputs"].get("hardware_selection_empty") == "true":
                # The fixtures step finished with nothing selected; a later failure in the job belongs to the recording.
                state = EMPTY_SELECTION
            elif state == "success":
                state = "hardware tests produced no passing result"
        elif proof_name in artifacts:
            # An independent phase in a bundled job can succeed before a different phase fails.
            state = "success"
        # An artifact uploaded as <name>-<attempt> (the task's attempt_artifacts, `attempt: true` in .github/ci-units.yml)
        # by each attempt that makes it, built or restored: the newest up to this attempt is the unit's.
        declared = [(newest_attempt(artifacts, name, attempt) or f"{name}-<attempt>")
                    if name in unit.get("attempt_artifacts", ()) else name for name in unit["artifacts"]]
        missing = sorted(set(declared) - artifacts.keys())
        if state not in PASSED or missing:
            failures.append(f"{name}: {state}" + (f"; missing {', '.join(missing)}" if missing else ""))
        outcomes[name] = {
            "status": state, "job": unit["job"], "selection": unit["selection"],
            "reused_from": f"https://github.com/{repo}/actions/runs/{unit['hit']['run_id']}" if unit["hit"] else None,
            "artifacts": {artifact: artifacts.get(artifact) for artifact in declared},
        }
    for name, result in needs.items():
        if result["result"] not in {"success", "skipped"}:
            failures.append(f"{name}: {result['result']}")
    if needs["version"]["result"] != "success":
        failures.append("version did not succeed")
    for os_name in ("windows", "linux"):
        if needs[f"{os_name}-start"]["result"] != "skipped" and needs[f"{os_name}-stop"]["result"] != "success":
            failures.append(f"{os_name}-stop did not complete successfully after {os_name}-start")
    Path(env["RUNNER_TEMP"], "probe-outcome.json").write_text(json.dumps({
        "sha": env["GITHUB_SHA"], "workflow_sha": env["GITHUB_WORKFLOW_SHA"], "run": run_url,
        "work": requested_work(repo, run_id), "units": outcomes, "failures": failures,
    }, indent=2) + "\n", encoding="utf-8")
    with open(env["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        summary.write("### Probe outcomes\n\n| Unit | Result | Evidence |\n|---|---|---|\n")
        for name, outcome in outcomes.items():
            links = [f"[{artifact}]({url})" for artifact, url in outcome["artifacts"].items() if url]
            if outcome["reused_from"]:
                links.insert(0, f"[prior run]({outcome['reused_from']})")
            summary.write(f"| {name} | {outcome['status']} | {', '.join(links)} |\n")
    for failure in failures:
        print(f"::error::{failure}")
    return int(bool(failures))


if __name__ == "__main__":
    sys.exit(main())
