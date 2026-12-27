# The names a proof records for the artifacts its unit uploads as <name>-<attempt> (.github/ci-units.yml `attempt: true`,
# the action's attempt-artifacts): the upload the proof vouches for, which the run must hold live. By default that is
# this attempt's own <name>-<attempt>: a job that uploads and saves in one attempt records its own upload, never an
# earlier attempt's, which may be a failed attempt's evidence. Only a save that runs in a later attempt than the job that
# uploaded (ci.yml gpu-proof-save, rerun alone by "re-run failed jobs" after the GPU job passed) asks for the earlier
# attempts too (--earlier-attempts, the action's earlier-attempts): it records the newest <name>-<n>, n up to this
# attempt. One the run does not hold fails the save: a proof never records an artifact that is not there.
#   uploaded.py [--earlier-attempts] <output file> <name>...   writes the recorded names, space-separated, to the file
import os
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ci-proof-plan"))
from proofs import live_artifacts, newest_attempt  # noqa: E402


def recorded(held, name, attempt, earlier):
    """The upload of `name` a proof saved in `attempt` records: this attempt's <name>-<attempt>, or with `earlier` the
    newest <name>-<n>, n up to this attempt; None when the run holds no such upload."""
    made = newest_attempt(held, name, attempt)
    return made if earlier or made == f"{name}-{attempt}" else None


def uploaded(names, held, attempt, earlier=False):
    """(the recorded name of each of `names` the run holds, the names it holds none of)."""
    found = {name: recorded(held, name, attempt, earlier) for name in names}
    return [made for made in found.values() if made], [name for name, made in found.items() if not made]


def unheld(run, name, attempt, earlier):
    """The error for a save whose run holds no upload of `name` it may record."""
    upload = f"{name}-<n> uploaded by attempt {attempt} or an earlier one" if earlier else \
        f"{name}-{attempt} uploaded by this attempt"
    return f"::error::run {run} holds no live {upload}, so no proof can record it"


def main(argv):
    earlier = bool(argv) and argv[0] == "--earlier-attempts"
    output, names = argv[earlier], argv[earlier + 1:]
    env = os.environ
    run, attempt = env["GITHUB_RUN_ID"], int(env["GITHUB_RUN_ATTEMPT"])
    held = live_artifacts(env["GITHUB_REPOSITORY"], run)
    if held is None:
        print(f"::error::the artifacts of run {run} could not be read, so the proof cannot name its uploads of {' '.join(names)}")
        return 1
    names_recorded, missing = uploaded(names, held, attempt, earlier)
    for name in missing:
        print(unheld(run, name, attempt, earlier))
    if missing:
        return 1
    Path(output).write_text(" ".join(names_recorded), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
