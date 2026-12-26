"""What the .NET coverage record (eng/coverage-gate.sh --json), the Rust per-crate record (eng/rust-checks.sh) and the
.NET test results (eng/test-results.py) share: the GitHub run block, how the file is written, and how a target's
TestResults/<rid>/ folder is read (which reports count, and where each test project's results were produced). The two
shell scripts run their Python with eng/ on PYTHONPATH; eng/test-results.py adds eng/ to its own path."""
import json
import os
from pathlib import Path


def number(value):
    """A GitHub run id or attempt as a number; None where it is not set (a local run)."""
    return int(value) if value else None


def run_block(environ=os.environ):
    """The run, attempt and job that wrote the record; each None in a local run."""
    return {"id": number(environ.get("GITHUB_RUN_ID")), "attempt": number(environ.get("GITHUB_RUN_ATTEMPT")),
            "job": environ.get("GITHUB_JOB") or None}


def write(path, document):
    with open(path, "w") as out:
        json.dump(document, out, indent=2)
        out.write("\n")


def attachment_copy(path):
    """True for a copy the vstest TRX logger makes of a run's attachment in RESULTS/DEPLOYMENT/In/HOST/; the original
    is elsewhere, so a copy is never read."""
    parts = os.path.normpath(path).split(os.sep)
    return len(parts) >= 3 and parts[-3] == "In"


def newest(paths, group):
    """Of the reports that group(path) puts in one group, the newest by modification time, the first given when two are
    as new: ({group: path}, [every other report, stale])."""
    chosen, stale = {}, []
    for path in paths:
        key, mtime = group(path), os.path.getmtime(path)
        if key not in chosen:
            chosen[key] = (mtime, path)
        elif mtime > chosen[key][0]:
            stale.append(chosen[key][1])
            chosen[key] = (mtime, path)
        else:
            stale.append(path)
    return {key: path for key, (_mtime, path) in chosen.items()}, stale


def project_origin(project_dir):
    """Where a test project's results (TestResults/RID/PROJECT/) were produced, as written; None when the run that reads
    them produced them. A project reused by its test job carries origin.json beside its results (ci-test-reuse); an
    artifact restored whole from an earlier run carries one at its root, three levels up (ci-proof-restore), which
    covers each project without its own."""
    for path in (os.path.join(project_dir, "origin.json"),
                 os.path.join(project_dir, os.pardir, os.pardir, os.pardir, "origin.json")):
        if os.path.isfile(path):
            with open(path) as source:
                return json.load(source)
    return None


def expected_test_projects(repository):
    """The test projects every target's test run must report on: each tests/<name>/<name>.Tests.csproj, by name."""
    return sorted(path.stem for path in Path(repository).glob("tests/*/*.Tests.csproj"))
