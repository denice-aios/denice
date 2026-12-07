#!/usr/bin/env python3
"""Launch a pinned ci.yml probe and collect its evidence."""
import argparse
import json
import os
from pathlib import Path
import re
import shlex
import subprocess
import sys
import tempfile
import time
import uuid
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / ".github/actions/ci-proof-plan"))
from probe import RequestError, Source, read_request, resolve  # noqa: E402
from proofs import run  # noqa: E402


REF_PREFIX = "probe/"
MAX_INPUT_BYTES = 65535
DISPATCH_API = "2022-11-28"
REPO_PATH = re.compile(r"^(?:git@github\.com:|(?:https|ssh)://(?:git@)?github\.com/)([\w.-]+/[\w.-]+?)(?:\.git)?/?$")


def repo_from_origin():
    remote = run("git", "remote", "get-url", "origin").strip()
    match = REPO_PATH.fullmatch(remote)
    if not match:
        raise RequestError("origin must be a GitHub repository URL")
    return match[1]


def github_api(repo, path, *arguments, stdin=None):
    return json.loads(run("gh", "api", f"repos/{repo}/{path}", *arguments, stdin=stdin))


def exact_commit(value):
    result = subprocess.run(["git", "rev-parse", "--verify", "--end-of-options", f"{value}^{{commit}}"],
                            capture_output=True, text=True)
    if result.returncode:
        raise RequestError(f"source.ref {value!r} does not resolve to a local commit")
    return result.stdout.strip()


def remove_ref(ref, commit):
    full_ref = f"refs/heads/{ref}"
    recorded = run("git", "ls-remote", "--heads", "origin", full_ref).strip()
    if not recorded:
        return  # A previous collection already removed this ref.
    if recorded.split("\t", 1)[0] != commit:
        raise RequestError(f"temporary ref {ref} has moved. The GitHub run still records the original SHA.")
    # The lease also protects a ref repointed while this collector is running.
    subprocess.run(["git", "push", f"--force-with-lease={full_ref}:{commit}", "origin", f":{full_ref}"], check=True)


def retain_run_identity(destination, status):
    destination.mkdir(parents=True, exist_ok=True)
    marker = destination / "run.json"
    try:
        with marker.open("x", encoding="utf-8") as stream:
            json.dump(status, stream, indent=2)
            stream.write("\n")
    except FileExistsError:
        try:
            existing = json.loads(marker.read_text(encoding="utf-8"))
        except ValueError as error:
            raise RequestError(f"{marker} contains an unreadable result. Choose another results directory.") from error
        if not isinstance(existing, dict) or existing.get("url") != status["url"]:
            raise RequestError(f"{destination} already contains evidence for another run. Choose another results directory.")


def download_logs(repo, run_id, destination):
    with tempfile.TemporaryDirectory(prefix="probe-logs-", dir=destination) as work:
        text = Path(work, "workflow.log")
        with text.open("wb") as stream:
            result = subprocess.run(["gh", "run", "view", str(run_id), "--repo", repo, "--log"],
                                    stdout=stream, stderr=subprocess.PIPE)
        if result.returncode == 0:
            text.replace(destination / text.name)
            return
        # A cancelled job may never have started. gh run view then rejects the
        # entire text download even when its workflow archive has the other logs.
        archive = Path(work, "workflow-logs.zip")
        with archive.open("wb") as stream:
            result = subprocess.run(["gh", "api", f"repos/{repo}/actions/runs/{run_id}/logs"],
                                    stdout=stream, stderr=subprocess.PIPE)
        if result.returncode == 0 and zipfile.is_zipfile(archive):
            archive.replace(destination / archive.name)
            return
        if text.stat().st_size:
            text.replace(destination / "workflow-partial.log")
        detail = result.stderr.decode("utf-8", errors="replace").strip()
        raise RequestError(f"workflow logs ({detail or 'GitHub returned no log archive'})")



def download_artifacts(repo, run_id, destination, names):
    if destination.is_dir() or not names:
        return
    selectors = [argument for name in names for argument in ("--name", name)]
    # gh refuses to extract atop existing files. Only publish a successful download,
    # so an interrupted retry cannot leave an apparently complete directory.
    with tempfile.TemporaryDirectory(prefix="probe-artifacts-", dir=destination.parent) as work:
        staging = Path(work, "artifacts")
        subprocess.run(["gh", "run", "download", str(run_id), "--repo", repo,
                        "--dir", str(staging), *selectors], check=True)
        try:
            staging.rename(destination)
        except OSError:
            if not destination.is_dir():
                raise



def wait_and_collect(repo, run_id, directory=None):
    watch = subprocess.run(["gh", "run", "watch", str(run_id), "--repo", repo, "--exit-status", "-i", "120"])
    status = json.loads(run("gh", "run", "view", str(run_id), "--repo", repo,
                            "--json", "status,conclusion,headBranch,headSha,url,workflowName"))
    if status["status"] != "completed":
        raise RequestError(f"{status['url']} has status {status['status']}; collect it after GitHub finishes the run")
    destination = Path(directory or Path(".private/probe-results") / str(run_id))
    retain_run_identity(destination, status)
    print(f"Probe concluded {status['conclusion']}. Collecting files in {destination}", flush=True)
    errors = []
    try:
        download_logs(repo, run_id, destination)
    except (OSError, RequestError) as error:
        errors.append(str(error))
    try:
        pages = github_api(repo, f"actions/runs/{run_id}/artifacts?per_page=100", "--paginate", "--slurp")
        names = [artifact["name"] for page in pages for artifact in page["artifacts"] if not artifact["expired"]]
        requested = [name for name in names if not name.startswith(("probe-proof-", "probe-build-", "probe-version-"))]
        try:
            download_artifacts(repo, run_id, destination / "artifacts", requested)
        except (OSError, subprocess.CalledProcessError) as error:
            errors.append(f"workflow artifacts ({error})")
        if "probe-request" not in names or (status["conclusion"] == "success" and "probe-outcome" not in names):
            errors.append("required probe evidence artifacts")
    except (subprocess.CalledProcessError, ValueError) as error:
        errors.append(f"workflow artifact listing ({error})")
    branch = status["headBranch"]
    if not errors and re.fullmatch(r"probe/[0-9a-f]{32}", branch):
        remove_ref(branch, status["headSha"])
    if errors:
        raise RequestError("could not collect " + ", ".join(errors) + f" from {status['url']}")
    print(f"Results: {destination.resolve()}")
    return 0 if status["conclusion"] == "success" and watch.returncode == 0 else 1


def dispatch(repo, branch, commit, payload):
    try:
        dispatched = github_api(repo, "actions/workflows/ci.yml/dispatches", "-X", "POST",
                                "-H", f"X-GitHub-Api-Version: {DISPATCH_API}", "--input", "-",
                                stdin=json.dumps(payload))
        return dispatched["workflow_run_id"], dispatched["html_url"]
    except subprocess.CalledProcessError as error:
        failure = (error.stderr or "").strip()
        if re.search(r"HTTP (400|401|403|404|405|422)\b", failure):
            remove_ref(branch, commit)
            raise RequestError(f"GitHub rejected dispatch: {failure}") from error
    except (ValueError, KeyError):
        pass
    # The transport can lose a response after the POST succeeds. Look up this launcher's
    # unique branch without sending a second dispatch.
    for delay in (0, 1, 2, 4, 8):
        time.sleep(delay)
        try:
            result = github_api(repo, f"actions/workflows/ci.yml/runs?event=workflow_dispatch&branch={branch}")
        except (subprocess.CalledProcessError, ValueError):
            continue
        matches = [run for run in result["workflow_runs"] if
                   run["head_branch"] == branch and run["head_sha"] == commit]
        if len(matches) == 1:
            return matches[0]["id"], matches[0]["html_url"]
    raise RequestError(f"could not identify the dispatch for {branch} at {commit}. Its temporary ref is available for recovery.")



def launch(request_path, plan_only):
    raw = Path(request_path).read_bytes().decode("utf-8")
    request = read_request(raw)
    commit = exact_commit(request["source_ref"])
    source = Source(commit)
    resolved = resolve(request, source.catalog(), source)
    if plan_only:
        print(json.dumps(resolved, indent=2))
        return 0
    payload_inputs = {"probe_request": raw, "probe_sha": commit}
    if sum(len(text.encode("utf-8")) for text in payload_inputs.values()) > MAX_INPUT_BYTES:
        raise RequestError("probe request exceeds GitHub's dispatch input limit")
    referenced = set(request["tests"][1] + request["diagnostics"][1])
    for path in sorted(referenced):
        if run("git", "status", "--porcelain", "--", f":(top,literal){path}"):
            print(f"{path} has uncommitted local changes. CI uses its bytes in {commit}.", file=sys.stderr)
    repo = repo_from_origin()
    branch = REF_PREFIX + uuid.uuid4().hex
    subprocess.run(["git", "push", f"--force-with-lease=refs/heads/{branch}:", "origin",
                    f"{commit}:refs/heads/{branch}"], check=True)
    payload = {"ref": branch, "return_run_details": True, "inputs": payload_inputs}
    run_id, url = dispatch(repo, branch, commit, payload)
    print(f"Probe {url} at {commit}", flush=True)
    directory = request["results"]["directory"]
    if request["results"]["wait"]:
        return wait_and_collect(repo, run_id, directory)
    if os.name == "nt":
        command = rf".\eng\probe.ps1 --collect {run_id}"
        if directory:
            command += " --directory '" + directory.replace("'", "''") + "'"
    else:
        args = ["eng/probe.sh", "--collect", str(run_id)]
        if directory:
            args.extend(("--directory", directory))
        command = shlex.join(args)
    print("Collect results: " + command)
    return 0


def main():
    cli = argparse.ArgumentParser(description=__doc__)
    source = cli.add_mutually_exclusive_group(required=True)
    source.add_argument("request", nargs="?", help="path to a probe request YAML")
    source.add_argument("--collect", type=int, metavar="RUN_ID", help="wait for and download an earlier probe")
    cli.add_argument("--plan-only", action="store_true", help="validate and print the selected plan without GitHub writes")
    cli.add_argument("--directory", help="destination override for --collect")
    args = cli.parse_args()
    if args.collect and args.plan_only or args.request and args.directory:
        cli.error("--plan-only applies to a request and --directory applies to --collect")
    try:
        if args.collect is not None:
            return wait_and_collect(repo_from_origin(), args.collect, args.directory)
        return launch(args.request, args.plan_only)
    except (RequestError, FileNotFoundError, subprocess.CalledProcessError) as error:
        print(f"probe: {error}", file=sys.stderr)
        return 1
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
