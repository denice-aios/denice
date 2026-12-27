# The unstable-test retry reports of one test project, saved with its proof and restored when the project is reused.
#
# eng/rerun-unstable-tests.py writes one JSON report per test run into evidence/unstable-reruns/<label>.json, covering
# every project the run tested, and each rerun's own results into evidence/unstable-reruns/<label>/<n>/, numbered from 1
# in the order of the report's failures. eng/test-results.py joins a failure to its first-run result by the failure's
# TRX path (TestResults/<rid>/<project>/<name>.trx) and reads the n-th rerun's TRX from <label>/<n>/.
#
# A project's proof carries, under reruns/, the same layout cut down to that project: each report with only the
# project's failures, renumbered from 1, and each of those reruns' TRX reports. A reused project's reports are restored
# into evidence/unstable-reruns/ as reused.<project>.<label>, a name no test run's label takes, so this run's own
# reports stay as they are, and eng/test-results.py reads both.
import importlib.util
import json
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parents[3]
# Where eng/rerun-unstable-tests.py's dotnet-test mode writes its reports, and where eng/test-results.py reads them.
REPORTS = "evidence/unstable-reruns"
# The folder of a proof that holds the project's retry reports (.github/actions/ci-proof-save, its reruns input).
PROOF_FOLDER = "reruns"

# eng/test-results.py's own reading of a failure's TRX path.
_spec = importlib.util.spec_from_file_location("test_results", ROOT / "eng" / "test-results.py")
test_results = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(test_results)


def belongs(failure, rid, project):
    """Whether a retry report's failure is one of the project's results on this target."""
    key = test_results.report_key(failure["trx"], rid)
    return key is not None and key[0] == project


def stage(rid, project, dest, reports=REPORTS):
    """Writes into dest the retry reports of the project's failures and their reruns' TRX reports; returns dest, or ""
    when no report has a failure of the project (nothing is written)."""
    dest = Path(dest)
    shutil.rmtree(dest, ignore_errors=True)
    staged = ""
    for path in sorted(Path(reports).glob("*.json")):
        report = json.loads(path.read_text(encoding="utf-8"))
        mine = [(number, failure) for number, failure in enumerate(report["failures"], start=1)
                if belongs(failure, rid, project)]
        if not mine:
            continue
        work = path.with_suffix("")
        kept = dest / work.name
        for new, (old, _failure) in enumerate(mine, start=1):
            for trx in sorted((work / str(old)).rglob("*.trx")):
                target = kept / str(new) / trx.relative_to(work / str(old))
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(trx, target)
        tests = {failure["test"] for _number, failure in mine}
        # The run's other fields (its exit code, problems and verdict) stay as the run wrote them.
        report["failures"] = [failure for _number, failure in mine]
        report["accepted"] = [test for test in report.get("accepted", []) if test in tests]
        dest.mkdir(parents=True, exist_ok=True)
        (dest / path.name).write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
        staged = str(dest)
    return staged


def restore(proof, project, reports=REPORTS):
    """Copies the retry reports a reused project's proof carries into reports, each as reused.<project>.<label>; returns
    the reports written."""
    saved = Path(proof) / PROOF_FOLDER
    written = []
    for path in sorted(saved.glob("*.json")) if saved.is_dir() else []:
        report = Path(reports) / f"reused.{project}.{path.name}"
        # The reruns' folder is named as its report, as eng/rerun-unstable-tests.py names it.
        folder = report.with_suffix("")
        report.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(path, report)
        shutil.rmtree(folder, ignore_errors=True)
        if path.with_suffix("").is_dir():
            shutil.copytree(path.with_suffix(""), folder)
        written.append(str(report))
    return written
