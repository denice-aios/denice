"""The `gate` of a pull request description edit that left the CI line as it was (issue #241).

Branch protection reads the required `gate` check from the newest check suite on the pull request's head commit, so an
edit run, which runs nothing, must still report a `gate` there. It mirrors the real `gate` of the same commit: it waits
while that gate has not finished, passes when it passed and fails with its result otherwise. It never passes without a
real `gate` for the commit. Another edit run's mirrored gate is never taken for the real one: a mirror is a `gate` job
whose MIRROR_STEP did not skip.
"""
import json
import os
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from proofs import run  # noqa: E402

POLL_SECONDS = 60


def is_mirror(job, mirror_step):
    return any(step["name"] == mirror_step and step.get("conclusion") != "skipped" for step in job.get("steps") or [])


def decide(check_runs, jobs, own_run_id, mirror_step):
    """("pass" | "fail" | "wait", reason) for the newest real `gate` among this commit's `gate` check runs.

    jobs maps a check run id to its Actions job (an Actions job's id is its check run's id); a check run with no job is
    not an Actions gate and is ignored, as are this run's own gate and other edit runs' mirrors."""
    real = [check for check in check_runs if check["id"] in jobs and str(jobs[check["id"]]["run_id"]) != str(own_run_id)
            and not is_mirror(jobs[check["id"]], mirror_step)]
    if not real:
        return "wait", "no real gate check exists for this commit yet"
    gate = max(real, key=lambda check: check["id"])
    where = gate.get("details_url") or f"check run {gate['id']}"
    if gate["status"] != "completed":
        return "wait", f"the real gate is {gate['status']} ({where})"
    if gate["conclusion"] == "success":
        return "pass", f"the real gate passed ({where})"
    return "fail", f"the real gate concluded {gate['conclusion']} ({where})"


def read(repo, sha, jobs):
    """This commit's `gate` check runs, and their Actions jobs (added to the jobs cache; a finished job never changes)."""
    pages = json.loads(run("gh", "api", "--paginate", "--slurp",
                           f"repos/{repo}/commits/{sha}/check-runs?check_name=gate&filter=all&per_page=100"))
    checks = [check for page in pages for check in page["check_runs"] if check["app"]["slug"] == "github-actions"]
    for check in checks:
        if check["id"] not in jobs or jobs[check["id"]]["status"] != "completed":
            jobs[check["id"]] = json.loads(run("gh", "api", f"repos/{repo}/actions/jobs/{check['id']}"))
    return checks


def main(sleep=time.sleep, clock=time.monotonic):
    env = os.environ
    repo, sha, own_run_id, mirror_step = env["GITHUB_REPOSITORY"], env["HEAD_SHA"], env["GITHUB_RUN_ID"], env["MIRROR_STEP"]
    deadline = clock() + int(env["WAIT_MINUTES"]) * 60
    jobs = {}
    while True:
        verdict, reason = decide(read(repo, sha, jobs), jobs, own_run_id, mirror_step)
        print(f"{sha}: {reason}", flush=True)
        if verdict != "wait":
            break
        if clock() + POLL_SECONDS > deadline:
            verdict, reason = "fail", f"waited {env['WAIT_MINUTES']} minutes and {reason}"
            break
        sleep(POLL_SECONDS)
    with open(env["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
        summary.write(f"A description edit that left the CI line as it was mirrors the real gate of {sha}: {reason}.\n")
    if verdict == "fail":
        print(f"::error::{reason}")
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
