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
  --feature <issue> --pull-request <number> --head <sha>
                       the sidecar names the Feature in its features, and its head_sha is the pull request's head or a
                       descendant of it, checked with git merge-base --is-ancestor in --repository (default: the current
                       directory), which must hold both commits.
Each problem is printed on its own line; the exit code is 0 when there is none, 1 when there is any, and 2 when the
sidecar or the recording cannot be read or git cannot answer.

Usage: eng/check-recording.py <sidecar> [--recording <file>] [--feature <issue> --pull-request <number> --head <sha>]
       [--repository <dir>]
"""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import sys

# The ancestry check's owner, eng/ledger-history.py (Prepare's self-contained history script).
_spec = importlib.util.spec_from_file_location("ledger_history", Path(__file__).resolve().parent / "ledger-history.py")
ledger_history = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger_history)


class CheckError(Exception):
    """The sidecar or the recording cannot be read, or git cannot answer about the commits."""


def read_sidecar(path):
    """The sidecar's fields that the checks read, each required with its type."""
    try:
        sidecar = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise CheckError(f"cannot read the sidecar {path}: {error}") from error
    return read_sidecar_fields(sidecar, path)


def read_sidecar_fields(sidecar, where="the sidecar"):
    """The sidecar, once each field the checks read is present with its type (a sidecar already parsed, such as one
    read from an artifact)."""
    shapes = {"result": str, "features": list, "head_sha": str, "recording_sha256": (str, type(None))}
    if not isinstance(sidecar, dict):
        raise CheckError(f"{where} is not a JSON object")
    for field, shape in shapes.items():
        if field not in sidecar or not isinstance(sidecar[field], shape):
            raise CheckError(f"{where} has no valid {field}")
    return sidecar


def sha256_of(path):
    """The file's SHA-256, read in pieces."""
    digest = hashlib.sha256()
    try:
        with open(path, "rb") as file:
            for piece in iter(lambda: file.read(1 << 20), b""):
                digest.update(piece)
    except OSError as error:
        raise CheckError(f"cannot read {path}: {error}") from error
    return digest.hexdigest()


def contains(repository, ancestor, descendant):
    """Whether descendant is ancestor or a descendant of it (git merge-base --is-ancestor, eng/ledger-history.py
    ancestor_answer)."""
    found, error = ledger_history.ancestor_answer(repository, ancestor, descendant)
    if found is None:
        raise CheckError(f"git cannot tell whether {descendant} contains {ancestor}: {error}")
    return found


def problems(sidecar, recording=None, feature=None, pull_request=None, head=None, repository="."):
    """The checks' problems, in order; empty when the recording passes them."""
    found = []
    if sidecar["result"] != "PASS":
        found.append(f"the recording's result is {sidecar['result']}, not PASS")
    if recording is not None:
        if sidecar["recording_sha256"] is None:
            found.append("the sidecar names no recording")
        elif sha256_of(recording) != sidecar["recording_sha256"]:
            found.append(f"{Path(recording).name} is not the recording the sidecar names (sha256 {sidecar['recording_sha256']})")
    if feature is not None:
        found += feature_problems(sidecar, feature, pull_request, head, repository)
    return found


def feature_problems(sidecar, feature, pull_request, head, repository="."):
    """Whether the recording is one of `feature` made from the change under review: its script names the Feature and
    its build contains the pull request's head. The result is not part of it (problems checks that)."""
    found = []
    if feature not in sidecar["features"]:
        found.append(f"the recording's script does not name Feature #{feature}")
    if not contains(repository, head, sidecar["head_sha"]):
        found.append(f"the recording's build does not contain PR #{pull_request}'s head")
    return found


def main(arguments):
    parser = argparse.ArgumentParser(description="Checks a Diagnostics recording by its identity sidecar.")
    parser.add_argument("sidecar")
    parser.add_argument("--recording")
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
                         options.head, options.repository)
    except CheckError as error:
        print(f"check-recording: {error}", file=sys.stderr)
        return 2
    for problem in found:
        print(problem)
    return 1 if found else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
