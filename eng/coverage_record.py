"""What the .NET coverage record (eng/coverage-gate.sh --json) and the Rust per-crate record (eng/rust-checks.sh) share:
the GitHub run block and how the file is written. Both scripts run their Python with eng/ on PYTHONPATH."""
import json
import os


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
