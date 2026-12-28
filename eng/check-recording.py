#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Checks a Diagnostics recording by its identity sidecar, diagnostics-<os>.json (eng/write-diagnostics-sidecar.sh).

docs/feature-release-tracking-spec.html, "How do we know the recording shows this change?":
  "Contains the change. CI establishes that the build contains the Feature when the recorded build's head commit is the
  Feature pull request's head or a descendant of it (git merge-base --is-ancestor). A recording made before the change
  fails this test, so an old recording cannot stand in (feature-demonstration)."
  "Verify the published file against the recorded hash."

Every check first requires the sidecar to be exactly one eng/write-diagnostics-sidecar.sh writes (check_sidecar: its
fields and no other, each in the form the writer gives it), and its result to be PASS. Then, as asked:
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
import re
import sys

# The ancestry check's owner, eng/ledger-history.py (Prepare's self-contained history script).
_spec = importlib.util.spec_from_file_location("ledger_history", Path(__file__).resolve().parent / "ledger-history.py")
ledger_history = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger_history)


class CheckError(Exception):
    """The sidecar or the recording cannot be read, or git cannot answer about the commits."""


def parse_sidecar(raw, where="the sidecar"):
    """The JSON object in a sidecar's raw bytes, read strictly: UTF-8, one JSON object, and no field named twice in any
    object at any depth. The one parse of the bytes a release copies or publishes unchanged (read_sidecar before ci.yml
    copies the file, eng/work/release.py before it publishes one): json.loads alone keeps a repeated field's last value,
    so a check of its result would pass bytes that still hold the earlier one. eng/write-diagnostics-sidecar.sh (JSON::PP
    canonical) never names a field twice. CheckError when the bytes are not such an object; check_sidecar then checks its
    fields."""
    def unique(pairs):
        names = [name for name, _ in pairs]
        repeated = sorted({name for name in names if names.count(name) > 1})
        if repeated:
            raise CheckError(f"{where} names the field{'s' if len(repeated) > 1 else ''} "
                             f"{', '.join(map(repr, repeated))} more than once")
        return dict(pairs)
    try:
        sidecar = json.loads(raw.decode("utf-8"), object_pairs_hook=unique)
    except ValueError as error:
        raise CheckError(f"cannot read {where} as a sidecar: {error}") from error
    if not isinstance(sidecar, dict):
        raise CheckError(f"{where} is not a JSON object")
    return sidecar


def read_sidecar(path):
    """The sidecar in the file, once its bytes are one JSON object (parse_sidecar) that is exactly one
    eng/write-diagnostics-sidecar.sh writes (check_sidecar)."""
    try:
        raw = Path(path).read_bytes()
    except OSError as error:
        raise CheckError(f"cannot read the sidecar {path}: {error}") from error
    return check_sidecar(parse_sidecar(raw, path), path)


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


# Each target eng/run-diagnostics.sh records (its <rid>: osx-arm64 | osx-x64 | win-x64 | win-arm64 | linux-x64 |
# linux-arm64), and the system it names for it (its case "$RID": osx-* macos, win-* windows, linux-* linux).
RID = re.compile(r"(?P<system>osx|win|linux)-(?:x64|arm64)")
SYSTEM_OF_RID = {"osx": "macos", "win": "windows", "linux": "linux"}
# A diagnostics script's repository path: relative, inside diagnostics/, each part a name (never empty, . or ..).
SCRIPT = re.compile(r"diagnostics(?:/(?!\.\.?(?:/|\Z))[^/\\]+)+")
# The one versions/<version> folder's name the install layout holds.
VERSION = re.compile(r"(?!\.\.?\Z)[^/\\]+")
# A GitHub event name (GITHUB_EVENT_NAME), such as push or pull_request.
EVENT = re.compile(r"[a-z]+(?:_[a-z]+)*")
SHA256 = re.compile(r"[0-9a-f]{64}")


def _whole(value):
    """Whether the value is a JSON whole number (true and false are not)."""
    return isinstance(value, int) and not isinstance(value, bool)


def _matches(form):
    """Whether a value is a string in the form (a compiled pattern, matched whole)."""
    return lambda value: isinstance(value, str) and form.fullmatch(value) is not None


# The identity sidecar's fields: exactly the ones eng/write-diagnostics-sidecar.sh writes (docs/feature-release-tracking-
# spec.html: "run-diagnostics.sh writes diagnostics-<os>.json: OS, RID, script path, script git blob id, features,
# version run, run, attempt, event, pull request head (not the temporary merge commit), checkout commit, recording
# sha256, result."), each as (whether a value has the form the writer gives it, that form in words). A commit or blob id
# is a git object id of this repository (eng/ledger-history.py COMMIT); run_id, run_attempt and event are null outside
# GitHub Actions, and recording_sha256 is null when the run left no recording.
SIDECAR_FIELDS = {
    "os": (lambda value: value in SYSTEM_OF_RID.values(), "macos, windows or linux"),
    "rid": (_matches(RID), "a target such as osx-arm64"),
    "script": (_matches(SCRIPT), "a script's path inside diagnostics/"),
    "script_blob": (_matches(ledger_history.COMMIT), "a git blob id"),
    "features": (lambda value: isinstance(value, list) and all(_whole(item) and item > 0 for item in value),
                 "a list of issue numbers"),
    "version": (_matches(VERSION), "a version folder's name"),
    "run_id": (lambda value: value is None or (_whole(value) and value >= 0), "a run id or null"),
    "run_attempt": (lambda value: value is None or (_whole(value) and value >= 0), "an attempt number or null"),
    "event": (lambda value: value is None or _matches(EVENT)(value), "a GitHub event name or null"),
    "head_sha": (_matches(ledger_history.COMMIT), "a commit id"),
    "checkout_sha": (_matches(ledger_history.COMMIT), "a commit id"),
    "recording_sha256": (lambda value: value is None or _matches(SHA256)(value), "a SHA-256 or null"),
    "result": (lambda value: value in ("PASS", "FAIL"), "PASS or FAIL"),
}


def check_sidecar(sidecar, where="the sidecar"):
    """The sidecar, when it is exactly one eng/write-diagnostics-sidecar.sh writes: every field of SIDECAR_FIELDS, no
    other, each in the writer's form, and its os the system of its rid. Otherwise CheckError naming every way it is not.
    The one check of a sidecar a release publishes or verifies (ci.yml's run of this script before it copies a sidecar
    into the release, eng/work/release.py), which publishes the sidecar's bytes unchanged ("Only information approved
    for publication reaches the user's browser"): a sidecar with anything else is refused, never rewritten."""
    if not isinstance(sidecar, dict):
        raise CheckError(f"{where} is not a JSON object")
    found = [f"it has the field {name!r}, which eng/write-diagnostics-sidecar.sh does not write"
             for name in sorted(set(sidecar) - set(SIDECAR_FIELDS))]
    for name, (fits, form) in SIDECAR_FIELDS.items():
        if name not in sidecar:
            found.append(f"it has no valid {name}")
        elif not fits(sidecar[name]):
            found.append(f"its {name} {sidecar[name]!r} is not {form}")
    rid = RID.fullmatch(sidecar["rid"]) if isinstance(sidecar.get("rid"), str) else None
    if rid and sidecar.get("os") in SYSTEM_OF_RID.values() and sidecar["os"] != SYSTEM_OF_RID[rid["system"]]:
        found.append(f"its os {sidecar['os']!r} is not the system of its rid {sidecar['rid']!r}")
    if found:
        raise CheckError(f"{where} is not a sidecar eng/write-diagnostics-sidecar.sh writes: {'; '.join(found)}")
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
