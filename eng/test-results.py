#!/usr/bin/env python3
"""tests-<rid>.json: the outcome of every .NET test method one target ran (docs/feature-release-tracking-spec.html,
"Which test checked which promise?", the Join). Each .NET test job runs it after its test run, whether the tests passed
or failed.

    python3 -IB eng/test-results.py <rid> <TestResults/rid> <tests-rid.json> --pass <report name> ... [--reruns <folder>]

Reports. Each test project writes its TRX reports into TestResults/<rid>/<project>/ (Directory.Build.props), one for
each test run of the job: the macOS legs run two (macos-<rid>.trx, every test with coverage, and
macos-<rid>.real-time.trx, the real-time tests again without it), the other jobs one, and the always-run classes of a
reused project write theirs to TestResults/<rid>/<project>.always/ (ci-test-reuse). Every run's report counts. The
copies the vstest TRX logger makes under In/ are skipped, and of several reports with one name in one project folder
only the newest counts, the rule eng/coverage-gate.sh applies to coverage reports (both from eng/coverage_record.py).

Entries. One for each test project folder, pass (one test run of the job: its report's name without .trx) and test
method (class and method, from the report's test definition), sorted by project, method and pass. Each carries:
- outcome: passed, failed, passed-on-retry (failed, then passed when eng/rerun-unstable-tests.py ran it again), skipped
  (the TRX outcome NotExecuted, which xUnit reports for a skipped test) or not-run. Over several results the worst
  counts: failed, then passed-on-retry, then passed, then skipped. not-run is for a test the build lists that has no
  result; the test catalog that lists them does not exist yet, so no entry here is not-run;
- attempts: the first attempt's outcome and, when a result was run again, the second's, from the retry report;
- cases: for a data-driven method, each result under it, with its own outcome and attempts, named by a hash of the
  name the runner reported (that name holds the data row's arguments, which are test inputs); empty for a method with
  one result under its own name;
- monikers: the requirement ids the test checks. There is no Checks attribute in the repository yet, so this is always
  empty: a moniker is never guessed from a test's name;
- origin: the run, attempt and commit that produced the project's results, as its origin.json says (eng/coverage_record.py
  project_origin); null when the run that writes this file produced them.
No failure message is written. A TRX failure message is free text: xUnit's assertion text holds the values the test
compared, and an exception's message can hold paths and test data. Nothing in the report marks a message as safe
structured text, so none can be told safe, and the spec allows no logs, stack traces or test inputs.

Retries. eng/rerun-unstable-tests.py writes one JSON report per test run into evidence/unstable-reruns/ (--reruns), and
each rerun's own results into the folder of the same name, numbered from 1 in the order of its failures. A failure is
joined to its first-run result by that run's TRX report, the method and the name the runner reported. The rerun passed
only when the retry report says so, and its own TRX must then hold that pass.

Failure. With no TRX report, a test project (tests/<name>/<name>.Tests.csproj) with no report for one of the job's
test runs (--pass), a report or retry report that cannot be read, or reports that hold no test result, it writes no
file and exits 1: a missing result gives no verdict, never an empty pass.
"""
import argparse
import hashlib
import importlib
import importlib.util
import json
import os
from pathlib import Path
import sys
import xml.etree.ElementTree as ElementTree

HERE = Path(__file__).resolve().parent
# Python started with -I searches no script folder; the record helpers this file shares sit beside it.
sys.path.insert(0, str(HERE))
coverage_record = importlib.import_module("coverage_record")
# The TRX namespace, as the retry script that reads the same reports names it.
_spec = importlib.util.spec_from_file_location("rerun_unstable_tests", HERE / "rerun-unstable-tests.py")
rerun_unstable_tests = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(rerun_unstable_tests)
NS = rerun_unstable_tests.NS

SCHEMA = 1
# The outcomes the vstest TRX logger writes for one result, as this file names them. Any other is refused.
OUTCOMES = {"Passed": "passed", "Failed": "failed", "NotExecuted": "skipped"}
# The worst first: over several results, the first of these that any result has is the outcome.
SEVERITY = ["failed", "passed-on-retry", "passed", "skipped"]


class Refused(Exception):
    """Evidence that cannot give a verdict: no file is written."""


def read_report(path):
    """Each result of one TRX report, in its order: (method, the name the runner reported, outcome)."""
    try:
        root = ElementTree.parse(path).getroot()
    except (ElementTree.ParseError, OSError) as error:
        raise Refused(f"{path} cannot be read as a TRX report: {error}") from error
    if root.tag != NS + "TestRun":
        raise Refused(f"{path} is not a TRX report: its root element is {root.tag}")
    methods = {}
    for unit in root.iter(NS + "UnitTest"):
        method = unit.find(NS + "TestMethod")
        if method is not None:
            methods[unit.get("id")] = method.get("className") + "." + method.get("name")
    results = []
    for result in root.iter(NS + "UnitTestResult"):
        method, outcome = methods.get(result.get("testId")), OUTCOMES.get(result.get("outcome"))
        if method is None:
            raise Refused(f"{path}: the result {result.get('testName')!r} has no test definition")
        if outcome is None:
            raise Refused(f"{path}: the result {result.get('testName')!r} has the outcome {result.get('outcome')!r}, "
                          f"which the TRX logger does not write for a test")
        results.append((method, result.get("testName"), outcome))
    return results


def select_reports(results):
    """This target's TRX reports that count: {(project folder, report name): path}."""
    found = []
    for path in sorted(Path(results).rglob("*.trx")):
        if coverage_record.attachment_copy(path):
            print(f"test-results: skipping TRX attachment copy {path}", file=sys.stderr)
            continue
        if len(path.relative_to(results).parts) < 2:
            raise Refused(f"{path} is not in a test project's folder ({results}/<project>/)")
        found.append(path)
    chosen, stale = coverage_record.newest(found, lambda path: (path.relative_to(results).parts[0], path.name))
    for path in stale:
        print(f"test-results: skipping older report {path}", file=sys.stderr)
    return chosen


def report_key(trx, rid):
    """The (project folder, report name) of a first-run report as a retry report names it (TestResults/<rid>/<project>/
    <name>, relative to where the run ran, with the separators of its OS); None for another target's report."""
    parts = trx.replace("\\", "/").split("/")
    for i in range(len(parts) - 3, -1, -1):
        if parts[i] == "TestResults" and parts[i + 1] == rid:
            return tuple(parts[i + 2:]) if len(parts) - i == 4 else None
    return None


def rerun_outcome(failure, folder, report):
    """The second attempt of one rerun failure: passed only when the retry report says so and the rerun's own TRX holds
    the pass."""
    if failure["rerun"]["outcome"] != "Passed":
        return "failed"
    # The retry script's own match: the method, and for one case of a data-driven method, that case's name.
    case = failure["test"] if failure["test"] != failure["full_name"] else None
    mine = [outcome for path in sorted(folder.rglob("*.trx")) for method, test, outcome in read_report(path)
            if method == failure["full_name"] and (case is None or test == case)]
    if not mine or any(outcome != "passed" for outcome in mine):
        raise Refused(f"{report} says the rerun of {failure['test']!r} passed, but the rerun's results in {folder} do "
                      f"not hold that pass")
    return "passed"


def read_reruns(reruns, rid):
    """Every rerun of this target's failed results: {(project folder, report name, method, name): outcome}."""
    found = {}
    for report in sorted(Path(reruns).glob("*.json")):
        try:
            failures = json.loads(report.read_text(encoding="utf-8"))["failures"]
            # The folder eng/rerun-unstable-tests.py keeps each rerun's own results in, named as its report.
            work = report.with_suffix("")
            for number, failure in enumerate(failures, start=1):
                key = report_key(failure["trx"], rid)
                if "rerun" in failure and key is not None:
                    found[key + (failure["full_name"], failure["test"])] = rerun_outcome(failure, work / str(number), report)
        except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
            raise Refused(f"the retry report {report} cannot be read: {error!r}") from error
    return found


def worst(outcomes):
    return min(outcomes, key=SEVERITY.index)


def attempts(firsts, seconds):
    """The first attempt and, when any result was run again, the second, each with the worst of its outcomes."""
    tries = [{"attempt": 1, "outcome": worst(firsts)}]
    if seconds:
        tries.append({"attempt": 2, "outcome": worst(seconds)})
    return tries


def result_outcome(first, second):
    """One result's outcome: as first reported, or after its rerun."""
    if second is None:
        return first
    return "passed-on-retry" if second == "passed" else "failed"


def case_id(name):
    """A data-driven case's id: sha256: and the first 16 hex digits of the SHA-256 of the name the runner reported."""
    return "sha256:" + hashlib.sha256(name.encode("utf-8")).hexdigest()[:16]


def entry(project, test_pass, method, origin, results):
    """One method's entry from its results: [(name, first outcome, rerun outcome or None)]."""
    data_driven = len(results) > 1 or results[0][0] != method
    # A case is named by a hash of the name the runner reported: that name carries the data row's arguments, and the
    # spec allows no test inputs in the results. The hash still tells the same case apart from run to run.
    cases = sorted(({"attempts": attempts([first], [second] if second else []), "id": case_id(name),
                     "outcome": result_outcome(first, second)} for name, first, second in results),
                   key=lambda case: case["id"]) if data_driven else []
    return {
        "attempts": attempts([first for _, first, _ in results], [second for _, _, second in results if second]),
        "cases": cases,
        "method": method,
        # The requirement ids the test checks: none until the Checks attribute exists; never guessed from names.
        "monikers": [],
        "origin": origin,
        "outcome": worst([result_outcome(first, second) for _, first, second in results]),
        "pass": test_pass,
        "project": project,
    }


def missing_reports(reports, projects, passes):
    """Each (project, pass) of the target's test runs with no report: every test project (eng/coverage_record.py
    expected_test_projects) writes one report per test run of the job, so a missing one is a run whose results are
    unknown, never a project with nothing to say."""
    present = {(project, Path(name).stem) for project, name in reports}
    return [f"{project} ({test_pass})" for project in projects for test_pass in passes if (project, test_pass) not in present]


def build(rid, results, reruns, passes, projects, environ=os.environ):
    """The tests-<rid>.json document for one target, whose job ran the test runs `passes` (each run's report name
    without .trx) over the test projects `projects`."""
    reports = select_reports(results) if Path(results).is_dir() else {}
    if not reports:
        raise Refused(f"no TRX report under {results}: the target's tests wrote no result, so there is no verdict")
    missing = missing_reports(reports, projects, passes)
    if missing:
        raise Refused(f"no report under {results} for {', '.join(missing)}: those test runs' results are unknown, so "
                      "the target has no complete verdict")
    retried = read_reruns(reruns, rid)
    methods = {}
    for (project, name), path in sorted(reports.items()):
        origin = coverage_record.project_origin(os.path.join(results, project))
        for method, test, first in read_report(path):
            second = retried.get((project, name, method, test)) if first == "failed" else None
            found = methods.setdefault((project, method, Path(name).stem), {"origin": origin, "results": []})
            found["results"].append((test, first, second))
    if not methods:
        raise Refused(f"the TRX reports under {results} hold no test result, so there is no verdict")
    tests = [entry(project, test_pass, method, found["origin"], found["results"])
             for (project, method, test_pass), found in sorted(methods.items())]
    return {"run": coverage_record.run_block(environ), "schema": SCHEMA, "target": rid, "tests": tests}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("rid", help="the target the tests ran on")
    parser.add_argument("results", help="the target's TestResults/<rid> folder")
    parser.add_argument("output", help="the file to write, tests-<rid>.json")
    parser.add_argument("--reruns", default="evidence/unstable-reruns",
                        help="the folder of eng/rerun-unstable-tests.py's retry reports")
    parser.add_argument("--pass", dest="passes", action="append", required=True,
                        help="a test run of the job, by its report name without .trx; every test project needs its report")
    parser.add_argument("--repository", default=str(HERE.parent),
                        help="the checkout whose tests/<name>/<name>.Tests.csproj are the projects every run reports on")
    args = parser.parse_args(argv)
    try:
        document = build(args.rid, args.results, args.reruns, args.passes,
                         coverage_record.expected_test_projects(args.repository))
    except Refused as error:
        sys.exit(f"::error::test-results {args.rid}: {error}")
    Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    coverage_record.write(args.output, document)
    print(f"test-results: wrote {args.output}: {len(document['tests'])} test methods on {args.rid}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
