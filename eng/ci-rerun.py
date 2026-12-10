#!/usr/bin/env python3
"""Rerun a finished ci.yml run so that a failed GPU job gets its Azure VM back.

GitHub's "re-run failed jobs" reruns only failed jobs and their dependents. gpu-windows and gpu-linux run on a VM that
windows-start or linux-start boots, and the stop job deallocates it after, so rerunning only the failed GPU job queues
forever. Rerunning the start job instead reruns start, test and stop. Any other failure reruns the failed jobs only.
"""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import time

_spec = importlib.util.spec_from_file_location("probe_launcher", Path(__file__).resolve().parent / "probe.py")
_launcher = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(_launcher)
RequestError = _launcher.RequestError
repo_from_origin = _launcher.repo_from_origin
run = _launcher.run

# Each GPU test job and the job that starts its VM. Rerunning the start job reruns the test and stop jobs after it.
GPU_START = {"gpu-windows": "windows-start", "gpu-linux": "linux-start"}
FAILED = {"failure", "cancelled", "timed_out", "startup_failure"}
POLL_SECONDS = 60


def job_group(name):
    """Called workflows name their jobs "<caller job> / <job>"; the caller job name is what ci.yml declares."""
    return name.split(" / ", 1)[0].strip()


def read_run(repo, run_id, attempt=None):
    args = ["gh", "run", "view", str(run_id), "--repo", repo, "--json", "status,conclusion,attempt,url,jobs"]
    if attempt is not None:
        args += ["--attempt", str(attempt)]
    return json.loads(run(*args))


def start_job_id(jobs, start):
    matches = [job["databaseId"] for job in jobs if job_group(job["name"]) == start]
    if len(matches) != 1:
        raise RequestError(f"expected one {start} job in the run, found {len(matches)}")
    return matches[0]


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


def wait_for_completion(repo, run_id):
    while True:
        time.sleep(POLL_SECONDS)
        if read_run(repo, run_id)["status"] == "completed":
            return


def rerun(repo, run_id, dry_run, attempt=None):
    status = read_run(repo, run_id, attempt)
    starts = plan(status)
    prefix = "Would rerun" if dry_run else "Reran"
    if starts is None:
        if not dry_run:
            run("gh", "run", "rerun", str(run_id), "--repo", repo, "--failed")
        print(f"{prefix} the failed jobs of run {run_id}: {status['url']}")
        return 0
    for index, start in enumerate(starts):
        if index:
            # GitHub refuses a rerun while an attempt is running, so the second start job waits for the first rerun.
            # Job ids change with every attempt, so the start job is found again in the latest attempt.
            if not dry_run:
                print(f"Waiting for that attempt to finish before rerunning {start}", flush=True)
                wait_for_completion(repo, run_id)
                status = read_run(repo, run_id)
        job_id = start_job_id(status["jobs"], start)
        if not dry_run:
            run("gh", "run", "rerun", str(run_id), "--repo", repo, "--job", str(job_id))
        print(f"{prefix} {start} (job {job_id}) and the jobs after it in run {run_id}: {status['url']}", flush=True)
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
