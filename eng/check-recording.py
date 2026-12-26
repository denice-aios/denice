#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Checks a Diagnostics recording by its identity sidecar, diagnostics-<os>.json (eng/write-diagnostics-sidecar.sh).

docs/feature-release-tracking-spec.html, "How do we know the recording shows this change?":
  "Contains the change. CI establishes that the build contains the Feature when the recorded build's head commit is the
  Feature pull request's head or a descendant of it (git merge-base --is-ancestor). A recording made before the change
  fails this test, so an old recording cannot stand in (feature-demonstration)."
  "Verify the published file against the recorded hash."

Every check requires the sidecar's result to be PASS. Then, as asked:
  --recording <file>   the file's SHA-256 is the sidecar's recording_sha256 (the release's check of what it publishes);
  --source <sha>       the sidecar's head_sha has the same source tree as <sha>, in --repository (the release's check that
                       it publishes this build's recording, never one made from other source);
  --feature <issue> --pull-request <number> --head <sha>
                       the sidecar names the Feature in its features, and its head_sha is the pull request's head or a
                       descendant of it, checked with git merge-base --is-ancestor in --repository (default: the current
                       directory), which must hold both commits.
Each problem is printed on its own line; the exit code is 0 when there is none, 1 when there is any, and 2 when the
sidecar or the recording cannot be read or git cannot answer.

Usage: eng/check-recording.py <sidecar> [--recording <file>] [--source <sha>] [--feature <issue> --pull-request <number> --head <sha>]
       [--repository <dir>]
"""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys


class CheckError(Exception):
    """The sidecar or the recording cannot be read, or git cannot answer about the commits."""


def read_sidecar(path):
    """The sidecar's fields that the checks read, each required with its type."""
    try:
        sidecar = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise CheckError(f"cannot read the sidecar {path}: {error}") from error
    shapes = {"result": str, "features": list, "head_sha": str, "recording_sha256": (str, type(None))}
    if not isinstance(sidecar, dict):
        raise CheckError(f"the sidecar {path} is not a JSON object")
    for field, shape in shapes.items():
        if field not in sidecar or not isinstance(sidecar[field], shape):
            raise CheckError(f"the sidecar {path} has no valid {field}")
    return sidecar


def sha256_of(path):
    """The file's SHA-256, read in pieces."""
    digest = hashlib.sha256()
    try:
        with open(path, "rb") as file:
            for piece in iter(lambda: file.read(1 << 20), b""):
                digest.update(piece)
    except OSError as error:
        raise CheckError(f"cannot read the recording {path}: {error}") from error
    return digest.hexdigest()


def contains(repository, ancestor, descendant):
    """Whether descendant is ancestor or a descendant of it (git merge-base --is-ancestor)."""
    answer = subprocess.run(["git", "-C", str(repository), "merge-base", "--is-ancestor", ancestor, descendant],
                            capture_output=True, text=True, check=False)
    if answer.returncode in (0, 1):
        return answer.returncode == 0
    raise CheckError(f"git cannot tell whether {descendant} contains {ancestor}: {answer.stderr.strip()}")


def tree(repository, commit):
    """The commit's source tree (git rev-parse <commit>^{tree})."""
    answer = subprocess.run(["git", "-C", str(repository), "rev-parse", "--verify", "--quiet", f"{commit}^{{tree}}"],
                            capture_output=True, text=True, check=False)
    if answer.returncode != 0:
        raise CheckError(f"git cannot read the source tree of {commit}")
    return answer.stdout.strip()


def problems(sidecar, recording=None, feature=None, pull_request=None, head=None, repository=".", source=None):
    """The checks' problems, in order; empty when the recording passes them."""
    found = []
    if sidecar["result"] != "PASS":
        found.append(f"the recording's result is {sidecar['result']}, not PASS")
    if recording is not None:
        if sidecar["recording_sha256"] is None:
            found.append("the sidecar names no recording")
        elif sha256_of(recording) != sidecar["recording_sha256"]:
            found.append(f"{Path(recording).name} is not the recording the sidecar names (sha256 {sidecar['recording_sha256']})")
    if source is not None and tree(repository, sidecar["head_sha"]) != tree(repository, source):
        found.append(f"the recording was made from {sidecar['head_sha']}, whose source differs from this build's ({source})")
    if feature is not None:
        if feature not in sidecar["features"]:
            found.append(f"the recording's script does not name Feature #{feature}")
        if not contains(repository, head, sidecar["head_sha"]):
            found.append(f"the recording's build does not contain PR #{pull_request}'s head")
    return found


def main(arguments):
    parser = argparse.ArgumentParser(description="Checks a Diagnostics recording by its identity sidecar.")
    parser.add_argument("sidecar")
    parser.add_argument("--recording")
    parser.add_argument("--source")
    parser.add_argument("--feature", type=int)
    parser.add_argument("--pull-request", type=int)
    parser.add_argument("--head")
    parser.add_argument("--repository", default=".")
    options = parser.parse_args(arguments)
    feature_check = (options.feature, options.pull_request, options.head)
    if any(value is not None for value in feature_check) and None in feature_check:
        parser.error("--feature, --pull-request and --head go together")
    try:
        found = problems(read_sidecar(options.sidecar), options.recording, options.feature, options.pull_request,
                         options.head, options.repository, options.source)
    except CheckError as error:
        print(f"check-recording: {error}", file=sys.stderr)
        return 2
    for problem in found:
        print(problem)
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
