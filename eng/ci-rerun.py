#!/usr/bin/env python3
"""Rerun a finished ci.yml run so that a failed GPU job gets its Azure VM back.

GitHub's "re-run failed jobs" reruns only failed jobs and their dependents. gpu-windows and gpu-linux run on a VM that
windows-start or linux-start boots, and the stop job deallocates it after, so rerunning only the failed GPU job queues
forever. Rerunning the start job instead reruns start, test and stop; once that attempt finishes, any jobs still
failed are rerun too. A run without a failed GPU job reruns its failed jobs only.

A pull request description edit that left the CI line as it was starts a run whose `gate` mirrors this commit's real
gate (.github/actions/ci-proof-plan/edit_gate.py), and branch protection reads that newest gate. When the real gate
failed, those mirrors failed with it; so once the real gate is running again, every failed mirror on the same commit is
rerun too, and it passes when the real gate passes.
"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
import time

_spec = importlib.util.spec_from_file_location("probe_launcher", Path(__file__).resolve().parent / "probe.py")
_launcher = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_launcher)
RequestError = _launcher.RequestError
repo_from_origin = _launcher.repo_from_origin
run = _launcher.run
from edit_gate import is_mirror  # noqa: E402  (probe.py put .github/actions/ci-proof-plan on the path)

# Each GPU test job and the job that starts its VM. Rerunning the start job reruns the test and stop jobs after it.
GPU_START = {"gpu-windows": "windows-start", "gpu-linux": "linux-start"}
FAILED = {"failure", "cancelled", "timed_out", "startup_failure"}
POLL_SECONDS = 60
# The step that makes a `gate` job a mirror; ci.yml names it once, in the gate job's MIRROR_STEP.
MIRROR_STEP = re.search(r"^\s*MIRROR_STEP:\s*(.+?)\s*$", (Path(__file__).resolve().parents[1] / ".github/workflows/ci.yml")
                        .read_text(encoding="utf-8"), re.MULTILINE).group(1)


def job_group(name):
    """Called workflows name their jobs "<caller job> / <job>"; the caller job name is what ci.yml declares."""
    return name.split(" / ", 1)[0].strip()


def read_run(repo, run_id, attempt=None):
    args = ["gh", "run", "view", str(run_id), "--repo", repo, "--json", "status,conclusion,attempt,url,headSha,jobs"]
    if attempt is not None:
        args += ["--attempt", str(attempt)]
    return json.loads(run(*args))


def start_job_id(jobs, start):
    matches = [job["databaseId"] for job in jobs if job_group(job["name"]) == start]
    if len(matches) != 1:
        raise RequestError(f"expected one {start} job in the run, found {len(matches)}")
    return matches[0]


def gates(status):
    return [job for job in status["jobs"] if job_group(job["name"]) == "gate"]


def failed_mirrors(repo, run_id, status):
    """The description-edit runs on this run's commit whose mirrored gate failed, when this run's real gate failed
    (rerunning this run reruns it); none when this run's own gate is a mirror."""
    own = gates(status)
    if not any(job["conclusion"] in FAILED for job in own) or any(is_mirror(job, MIRROR_STEP) for job in own):
        return []
    runs = json.loads(run("gh", "run", "list", "--repo", repo, "--workflow", "ci.yml", "--commit", status["headSha"],
                          "--event", "pull_request", "--json", "databaseId,status", "--limit", "100"))
    mirrors = []
    for other in runs:
        if other["databaseId"] == run_id or other["status"] != "completed":
            continue
        if any(is_mirror(job, MIRROR_STEP) and job["conclusion"] in FAILED for job in gates(read_run(repo, other["databaseId"]))):
            mirrors.append(other["databaseId"])
    return sorted(mirrors)


def rerun_mirrors(repo, run_id, mirrors, before, prefix, dry_run):
    """Reruns the failed mirrors once this run's real gate is running again (a later attempt than `before`, with its
    gate not finished, or finished): a mirror rerun earlier would read the old failed gate and fail at once."""
    if not mirrors:
        return
    if not dry_run:
        print(f"Waiting for the real gate of run {run_id} to run again before rerunning the description-edit runs' gates",
              flush=True)
        while True:
            status = read_run(repo, run_id)
            if status["attempt"] > before and (status["status"] == "completed"
                                               or any(job["status"] != "completed" for job in gates(status))):
                break
            time.sleep(POLL_SECONDS)
    for mirror in mirrors:
        if not dry_run:
            run("gh", "run", "rerun", str(mirror), "--repo", repo, "--failed")
        print(f"{prefix} the gate of description-edit run {mirror}, which mirrors the real gate of run {run_id}", flush=True)


def plan(status):
    """The start jobs to rerun (in order) for failed GPU jobs, or None to rerun the failed jobs only."""
    if status["status"] != "completed":
        raise RequestError(f"{status['url']} has status {status['status']}; rerun it after GitHub finishes the run")
    failed = {job_group(job["name"]) for job in status["jobs"] if job["conclusion"] in FAILED}
    if not failed:
        raise RequestError(f"{status['url']} has no failed or cancelled job to rerun")
    starts = [start for gpu, start in GPU_START.items() if gpu in failed]
    for start in starts:
        start_job_id(status["jobs"], start)  # fail before any rerun when a start job is missing
    return starts or None


def finished_attempt(repo, run_id, next_step):
    """Waits for the running attempt, then reads it. GitHub refuses a rerun while an attempt is running, and job ids
    change with every attempt, so each later step reads the latest attempt again."""
    print(f"Waiting for that attempt to finish before {next_step}", flush=True)
    while True:
        time.sleep(POLL_SECONDS)
        status = read_run(repo, run_id)
        if status["status"] == "completed":
            return status


def rerun_failed(repo, run_id, status, prefix, dry_run):
    if not dry_run:
        run("gh", "run", "rerun", str(run_id), "--repo", repo, "--failed")
    print(f"{prefix} the failed jobs of run {run_id}: {status['url']}")


def rerun(repo, run_id, dry_run, attempt=None):
    status = read_run(repo, run_id, attempt)
    starts = plan(status)
    mirrors = failed_mirrors(repo, run_id, status)
    prefix = "Would rerun" if dry_run else "Reran"
    if starts is None:
        rerun_failed(repo, run_id, status, prefix, dry_run)
        rerun_mirrors(repo, run_id, mirrors, status["attempt"], prefix, dry_run)
        return 0
    for index, start in enumerate(starts):
        if index and not dry_run:
            status = finished_attempt(repo, run_id, f"rerunning {start}")
        job_id = start_job_id(status["jobs"], start)
        if not dry_run:
            run("gh", "run", "rerun", str(run_id), "--repo", repo, "--job", str(job_id))
        print(f"{prefix} {start} (job {job_id}) and the jobs after it in run {run_id}: {status['url']}", flush=True)
    if dry_run:
        print(f"Then, once that attempt finishes, {prefix.lower()} any jobs still failed in run {run_id}")
        rerun_mirrors(repo, run_id, mirrors, status["attempt"], prefix, dry_run)
        return 0
    # Jobs that failed apart from the GPU chain (Tim, 2026-12-09: GPU start jobs first, then the remaining failed
    # jobs, in one command) are rerun once the GPU attempt is done. A GPU job that failed again is not rerun here:
    # --failed would rerun it without its VM.
    status = finished_attempt(repo, run_id, "rerunning the jobs still failed")
    failed = {job_group(job["name"]) for job in status["jobs"] if job["conclusion"] in FAILED}
    again = sorted(failed & GPU_START.keys())
    if again:
        raise RequestError(f"{', '.join(again)} failed again in {status['url']}; nothing else was rerun. "
                           "Run this command again to rerun the GPU job with its VM and the other failed jobs.")
    if failed:
        rerun_failed(repo, run_id, status, prefix, dry_run)
        rerun_mirrors(repo, run_id, mirrors, status["attempt"], prefix, dry_run)
    else:
        print(f"Run {run_id} passed: {status['url']}")
        rerun_mirrors(repo, run_id, mirrors, status["attempt"] - 1, prefix, dry_run)
    return 0


def main():
    cli = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    cli.add_argument("run_id", type=int, metavar="RUN_ID", help="the ci.yml run to rerun")
    cli.add_argument("--dry-run", action="store_true", help="print what would be rerun without rerunning anything")
    cli.add_argument("--attempt", type=int, help="with --dry-run, read this earlier attempt instead of the latest")
    args = cli.parse_args()
    if args.attempt is not None and not args.dry_run:
        cli.error("--attempt applies only to --dry-run; GitHub reruns the latest attempt")
    try:
        return rerun(repo_from_origin(), args.run_id, args.dry_run, args.attempt)
    except RequestError as error:
        print(f"ci-rerun: {error}", file=sys.stderr)
        return 1
    except subprocess.CalledProcessError as error:
        print(f"ci-rerun: {' '.join(map(str, error.cmd))} failed: {(error.stderr or '').strip()}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        print("ci-rerun: interrupted. Run it again once the current attempt finishes to rerun what is left.", file=sys.stderr)
        return 130


if __name__ == "__main__":
    sys.exit(main())
