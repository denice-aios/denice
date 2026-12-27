# The names a proof records for the artifacts its unit uploads as <name>-<attempt> (.github/ci-units.yml `attempt: true`,
# the action's attempt-artifacts): each the newest <name>-<n>, n up to this attempt, that this run holds live, the upload
# the proof vouches for. The job that saves a proof can run in a later attempt than the job that uploaded (ci.yml
# gpu-proof-save, rerun alone by "re-run failed jobs" after the GPU job passed), so the name comes from what the run
# holds, never from this attempt's number; a job that saves in the attempt it uploads in gets its own attempt's. One the
# run does not hold fails the save: a proof never records an artifact that is not there.
#   uploaded.py <output file> <name>...   writes the recorded names, space-separated, to the output file
import os
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "ci-proof-plan"))
from proofs import live_artifacts, newest_attempt  # noqa: E402


def uploaded(names, held, attempt):
    """(the recorded name of each of `names` the run holds, the names it holds none of)."""
    found = {name: newest_attempt(held, name, attempt) for name in names}
    return [made for made in found.values() if made], [name for name, made in found.items() if not made]


def main(argv):
    output, names = argv[0], argv[1:]
    env = os.environ
    run, attempt = env["GITHUB_RUN_ID"], int(env["GITHUB_RUN_ATTEMPT"])
    held = live_artifacts(env["GITHUB_REPOSITORY"], run)
    if held is None:
        print(f"::error::the artifacts of run {run} could not be read, so the proof cannot name its uploads of {' '.join(names)}")
        return 1
    recorded, missing = uploaded(names, held, attempt)
    for name in missing:
        print(f"::error::run {run} holds no live {name}-<n> uploaded by attempt {attempt} or an earlier one, so no proof "
              f"can record it")
    if missing:
        return 1
    Path(output).write_text(" ".join(recorded), encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
