#!/usr/bin/env python3
"""tests-<rid>.json: the outcome of every .NET test method one target ran (docs/feature-release-tracking-spec.html,
"Which test checked which promise?", the Join). Each .NET test job runs it after its test run, whether the tests passed
or failed.

    python3 -IB eng/test-results.py <rid> <TestResults/rid> <tests-rid.json> --pass <report name> ... [--reruns <path>]
        [--project <name> ...] [--catalog <file> ... --selection <report name>=<filter> ... [--always-filter <filter>]]

Reports. Each test project writes its TRX reports into TestResults/<rid>/<project>/ (Directory.Build.props), one for
each test run of the job: the macOS legs run two (macos-<rid>.trx, every test with coverage, and
macos-<rid>.real-time.trx, the real-time tests again without it), the other jobs one, and the always-run classes of a
reused project write theirs to TestResults/<rid>/<project>.always/ (ci-test-reuse). The GPU hardware run
(desktop-capability.yml) writes evidence/hardware.trx, which its job lays out as TestResults/<rid>/<project>/
hardware.trx, covering only that project (--project). Every run's report counts. The copies the vstest TRX logger makes
under In/ are skipped, and of several reports with one name in one project folder only the newest counts, the rule
eng/coverage-gate.sh applies to coverage reports (both from eng/coverage_record.py).

Entries. One for each test method (its project, the test assembly, and its class and method, from the report's test
definition), sorted by project and method; a reused project's always-run classes (<project>.always) are the project's
own methods. Each carries:
- outcome: the worst of its runs' outcomes: failed, then not-run, then passed-on-retry, then passed, then skipped; or
  unavailable for a method of a project with no catalog (see Catalogs);
- monikers: the requirement ids the test checks, its [Checks] monikers as the catalogs list them; "unavailable" for a
  project with no catalog; empty without catalogs (a local run). A moniker is never guessed from a test's name;
- runs: each test run's result of it, by the run's name (its report's name without .trx: the job's run, such as
  macos-osx-arm64, linux-x64 or hardware, or <project>.always), each with:
  - outcome: passed, failed, passed-on-retry (failed, then passed when eng/rerun-unstable-tests.py ran it again),
    skipped (the TRX outcome NotExecuted, which xUnit reports for a skipped test) or not-run (see Selections); over
    several results in one run the worst counts;
  - attempts: the first attempt's outcome and, when a result was run again, the second's, from the retry report; empty
    for not-run, which no attempt started;
  - cases: for a data-driven method, each result under it, with its own outcome and attempts, named by a hash of the
    name the runner reported (that name holds the data row's arguments, which are test inputs); empty for a method with
    one result under its own name;
  - origin: the run, attempt and commit that produced the run's results, as its project folder's origin.json says
    (eng/coverage_record.py project_origin); null when the run that writes this file produced them. It is kept for each
    run because two runs of one method can come from different builds: a reused project's results from an earlier run,
    its always-run classes from this one;
  - skip-reason: for a skipped run, why the test was skipped ("Record explicit skip reasons separately"), the field
    eng/rust-test-results.py writes for a Rust test: the reason the test's [Fact(Skip = ...)] or [Theory(Skip = ...)]
    declares in its source, which the xUnit adapter reports for the NotExecuted result and the TRX logger writes as the
    result's message (several distinct reasons of one run's results, in order, joined by "; "); null for any other
    outcome, or a skip with no reason.
No failure message is written. A TRX failure message is free text: xUnit's assertion text holds the values the test
compared, and an exception's message can hold paths and test data. Nothing in the report marks a message as safe
structured text, so none can be told safe, and the spec allows no logs, stack traces or test inputs. A skip reason is
not runtime output: the xUnit version the tests use (xunit 2, Directory.Packages.props) has no dynamic skip, so the only
skip is an attribute's constant, written in the test's source; the message of a result that is not NotExecuted is
never read.

Retries. eng/rerun-unstable-tests.py writes one JSON report per test run, into evidence/unstable-reruns/ for the test
jobs and as evidence/unstable-reruns.json for the GPU hardware run (--reruns, a folder of reports or one report), and
each rerun's own results into the folder of the same name, numbered from 1 in the order of its failures. A failure is
joined to its first-run result by that run's TRX report (by its place under TestResults/<rid>/, or, for a report outside
TestResults, by its name), the method and the name the runner reported. The rerun passed only when the retry report says
so, and its own TRX must then hold that pass.

Catalogs. Each test project's entry point writes its test catalog when started with `test-catalog`
(Denice.TestHelpers TestCatalog): {"assembly", "schema": 1, "tests": [{"method", "monikers", "traits", ...}]}.
eng/test-catalogs.py writes one for each test assembly the target's reports name, as <folder>/<assembly>.json; each
--catalog is one such file.
A method's monikers are joined by its project and method (class and method, which its results carry too); a project's
always-run classes (<project>.always) take the project's catalog. Given selections, a project with results and no
catalog has every method it reported written as unavailable, with its runs as reported and no not-run: "A missing
catalog makes the build's results "unavailable" for that test project, not passed" (the spec). The other projects keep
their record, and the file is still written.

Selections. Each test run of the job (--pass) ran the tests its VSTest filter selected, given as --selection
<report name>=<filter>; several for one run all apply (the macOS real-time run: the job's filter and the real-time
classes), and an empty filter selects every test, as `dotnet test` without --filter. The always-run classes of a reused
project ran under the job's filter (--always-filter) and their classes (.github/actions/ci-test-reuse/reuse.py
ALWAYS_RUN_CLASSES), as ci-test-reuse runs them. Each filter is evaluated against the catalog as the xUnit test adapter
evaluates it (Filter). A catalogued method its run selected that has no result in that run's report is not-run: the
runner was asked to start it and reported nothing. A method no run selected has no entry: the spec's outcomes name no
state for it, and it was never meant to run. A result the catalog does not list, or that its run's filter does not
select, means the catalog or the evaluator disagrees with the runner, so nothing is written.

Catalogs need selections: given catalogs, every test run of a catalogued project needs a selection. Without catalogs
or selections (a local run) no entry is not-run or unavailable and every monikers list is empty.

Failure. With no TRX report, a test project (tests/<name>/<name>.Tests.csproj, or each --project) with no report for one
of the job's test runs (--pass), a report, retry report or catalog that cannot be read, a retry report naming a report
outside TestResults that is not one of this target's, two catalogs of one assembly, catalogs without selections, a test
run of a catalogued project without a selection, a filter the evaluator cannot read, a result its catalog or its filter
does not account for, two results of one run of a method (a project folder and its .always), or reports that hold no test result, it writes no file
and exits 1: a missing result gives no verdict, never an empty pass, and a test is never read as passed for want of
evidence.
"""
import argparse
import ast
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
# The test catalog's format this script reads (Denice.TestHelpers TestCatalog.SchemaVersion).
CATALOG_SCHEMA = 1
# The folder suffix of a reused project's always-run classes (ci-test-reuse), which run from the project's own assembly.
ALWAYS = ".always"
# Where ci-test-reuse names the always-run classes of each reused project (ALWAYS_RUN_CLASSES), its one owner.
REUSE = HERE.parent / ".github" / "actions" / "ci-test-reuse" / "reuse.py"
# The outcomes the vstest TRX logger writes for one result, as this file names them. Any other is refused.
OUTCOMES = {"Passed": "passed", "Failed": "failed", "NotExecuted": "skipped"}
# A method of a project with no catalog: its project's record is incomplete (which tests should have run is unknown).
# A Rust run's test with no result is unavailable too (eng/rust-test-results.py).
UNAVAILABLE = "unavailable"
# The worst first: over several results or runs, the first of these that any has is the outcome. A run whose result is
# unavailable, or that selected a method and reported nothing for it (not-run), gives no verdict, so it outweighs the
# method's passes in other runs.
SEVERITY = ["failed", UNAVAILABLE, "not-run", "passed-on-retry", "passed", "skipped"]


class Refused(Exception):
    """Evidence that cannot give a verdict: no file is written."""


def read_report(path):
    """Each result of one TRX report, in its order: (method, the name the runner reported, outcome, skip reason). The
    skip reason is a NotExecuted result's message (Output/ErrorInfo/Message), the reason its Skip attribute declares, or
    None; no other result's message is read."""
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
        reason = result.findtext(f"{NS}Output/{NS}ErrorInfo/{NS}Message") if outcome == "skipped" else None
        results.append((method, result.get("testName"), outcome, reason.strip() or None if reason else None))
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


def first_run_report(trx, rid, reports):
    """The (project folder, report name) of the first-run report a retry report's failure names: by its place under
    TestResults (report_key), or, for a report outside TestResults (the GPU hardware run's evidence/hardware.trx, which
    its job lays out as TestResults/<rid>/<project>/hardware.trx for this script), the one of `reports` with its name."""
    parts = trx.replace("\\", "/").split("/")
    if "TestResults" in parts:
        return report_key(trx, rid)
    named = [key for key in reports if key[1] == parts[-1]]
    if len(named) != 1:
        raise Refused(f"a retry report names {trx}, and {len(named)} of this target's reports have its name, not one")
    return named[0]


def rerun_outcome(failure, folder, report):
    """The second attempt of one rerun failure: passed only when the retry report says so and the rerun's own TRX holds
    the pass."""
    if failure["rerun"]["outcome"] != "Passed":
        return "failed"
    # The retry script's own match: the method, and for one case of a data-driven method, that case's name.
    case = failure["test"] if failure["test"] != failure["full_name"] else None
    mine = [outcome for path in sorted(folder.rglob("*.trx")) for method, test, outcome, _ in read_report(path)
            if method == failure["full_name"] and (case is None or test == case)]
    if not mine or any(outcome != "passed" for outcome in mine):
        raise Refused(f"{report} says the rerun of {failure['test']!r} passed, but the rerun's results in {folder} do "
                      f"not hold that pass")
    return "passed"


def read_reruns(reruns, rid, reports):
    """Every rerun of this target's failed results: {(project folder, report name, method, name): outcome}, from the
    retry reports in the folder `reruns`, or the one retry report `reruns` is."""
    found = {}
    path = Path(reruns)
    for report in [path] if path.is_file() else sorted(path.glob("*.json")):
        try:
            failures = json.loads(report.read_text(encoding="utf-8"))["failures"]
            # The folder eng/rerun-unstable-tests.py keeps each rerun's own results in, named as its report.
            work = report.with_suffix("")
            for number, failure in enumerate(failures, start=1):
                key = first_run_report(failure["trx"], rid, reports)
                if "rerun" in failure and key is not None:
                    found[key + (failure["full_name"], failure["test"])] = rerun_outcome(failure, work / str(number), report)
        except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
            raise Refused(f"the retry report {report} cannot be read: {error!r}") from error
    return found


class Filter:
    """A VSTest test case filter, read as the test platform reads it for the xUnit adapter (xunit.runner.visualstudio),
    and evaluated against a catalog entry. Conditions are <property><operator><value> with the operators = (equals),
    != (equals none), ~ (contains) and !~ (contains none), joined by & and |, & first, with parentheses; a condition
    with no operator is FullyQualifiedName~<value>; \\ escapes ( ) & | = ! ~ and itself. Names and values compare
    ignoring case. FullyQualifiedName is the method's class and name; any other property is a trait, which a method
    may lack: then = and ~ select nothing and != and !~ select it. The adapter knows no Name or ClassName, so they are
    traits too (`dotnet test --filter ClassName=<a test class>` starts nothing). DisplayName is refused: for a
    data-driven method it names each case with its data, which the catalog does not hold. A ! alone is refused: the test
    platform has no such operator (`A&!(B)` starts nothing even where A&B starts none)."""

    OPERATORS = ("!=", "!~", "=", "~")
    ESCAPED = set("()&|=!~\\")

    def __init__(self, text):
        self.text = text
        self.tokens = list(self.tokenize(text))
        self.position = 0
        self.tree = self.either() if self.tokens else None
        if self.position != len(self.tokens):
            self.refuse(f"unexpected {self.tokens[self.position]!r}")

    def refuse(self, why):
        raise Refused(f"the test filter {self.text!r} cannot be evaluated: {why}")

    def tokenize(self, text):
        """The filter's parentheses, & and | and the raw text of each condition between them, escapes kept."""
        condition, index = "", 0
        while index < len(text):
            char = text[index]
            if char == "\\":
                if index + 1 >= len(text) or text[index + 1] not in self.ESCAPED:
                    self.refuse(f"a \\ at {index} escapes nothing VSTest escapes")
                condition += text[index:index + 2]
                index += 2
                continue
            if char in "()&|":
                if condition.strip():
                    yield condition.strip()
                condition = ""
                yield char
            else:
                condition += char
            index += 1
        if condition.strip():
            yield condition.strip()

    def take(self):
        token = self.tokens[self.position] if self.position < len(self.tokens) else None
        self.position += 1
        return token

    def either(self):
        terms = [self.both()]
        while self.position < len(self.tokens) and self.tokens[self.position] == "|":
            self.take()
            terms.append(self.both())
        return ("or", terms) if len(terms) > 1 else terms[0]

    def both(self):
        factors = [self.one()]
        while self.position < len(self.tokens) and self.tokens[self.position] == "&":
            self.take()
            factors.append(self.one())
        return ("and", factors) if len(factors) > 1 else factors[0]

    def one(self):
        token = self.take()
        if token == "(":
            inner = self.either()
            if self.take() != ")":
                self.refuse("a ( is not closed")
            return inner
        if token is None or token in ")&|":
            self.refuse(f"a condition is missing where {token or 'the end'!r} is")
        return self.condition(token)

    def condition(self, raw):
        """(property, operator, value) of one condition; its value unescaped."""
        cuts = []
        index = 0
        while index < len(raw):
            if raw[index] == "\\":
                index += 2
                continue
            operator = next((op for op in self.OPERATORS if raw.startswith(op, index)), None)
            if operator:
                cuts.append((index, operator))
                index += len(operator)
            else:
                index += 1
        if not cuts:
            name, operator, value = "FullyQualifiedName", "~", raw
        elif len(cuts) == 1:
            at, operator = cuts[0]
            name, value = raw[:at].strip(), raw[at + len(operator):].strip()
        else:
            self.refuse(f"the condition {raw!r} has more than one operator")
        if raw.startswith("!") and not cuts or name.startswith("!"):
            self.refuse(f"the condition {raw!r} starts with !, which VSTest does not read as not")
        if not name or "\\" in name or not value:
            self.refuse(f"the condition {raw!r} needs a property and a value")
        if name.casefold() == "displayname":
            self.refuse("DisplayName names each case of a data-driven method with its data, which the catalog does not hold")
        unescaped, index = "", 0
        while index < len(value):
            index += value[index] == "\\"
            unescaped += value[index]
            index += 1
        return ("is", name.casefold(), operator, unescaped.casefold())

    def selects(self, method, traits):
        """Whether the filter selects the method (its class and name) with its traits ({name: [value]})."""
        folded = {name.casefold(): [value.casefold() for value in values] for name, values in traits.items()}
        return self.tree is None or self.evaluate(self.tree, method.casefold(), folded)

    def evaluate(self, node, method, traits):
        kind = node[0]
        if kind == "or":
            return any(self.evaluate(child, method, traits) for child in node[1])
        if kind == "and":
            return all(self.evaluate(child, method, traits) for child in node[1])
        _, name, operator, value = node
        values = [method] if name == "fullyqualifiedname" else traits.get(name)
        if operator == "=":
            return values is not None and value in values
        if operator == "!=":
            return values is None or value not in values
        if operator == "~":
            return values is not None and any(value in each for each in values)
        return values is None or not any(value in each for each in values)


def read_catalogs(paths):
    """Every catalog, by assembly: {assembly: {method: {"monikers": [...], "traits": {name: [value]}}}}."""
    catalogs = {}
    for path in paths:
        try:
            catalog = json.loads(Path(path).read_text(encoding="utf-8"))
            if catalog["schema"] != CATALOG_SCHEMA:
                raise ValueError(f"schema {catalog['schema']!r}, not {CATALOG_SCHEMA}")
            assembly, tests = catalog["assembly"], {}
            for test in catalog["tests"]:
                method, names, traits = test["method"], test["monikers"], test["traits"]
                if (not isinstance(method, str) or not isinstance(names, list) or not all(isinstance(name, str) for name in names)
                        or not isinstance(traits, dict) or not all(isinstance(values, list) for values in traits.values())):
                    raise ValueError(f"the entry {test!r} has no method name, list of monikers or traits")
                tests[method] = {"monikers": names, "traits": traits}
        except (OSError, ValueError, KeyError, TypeError) as error:
            raise Refused(f"the catalog {path} cannot be read: {error!r}") from error
        if assembly in catalogs:
            raise Refused(f"two catalogs of {assembly} are given, so its methods are not known for certain")
        catalogs[assembly] = tests
    return catalogs


def always_run_classes(reuse=REUSE):
    """ci-test-reuse's always-run classes of each reused project: {project: [class]}, read from its one owner."""
    try:
        tree = ast.parse(Path(reuse).read_text(encoding="utf-8"))
        return next(ast.literal_eval(node.value) for node in tree.body if isinstance(node, ast.Assign)
                    and any(isinstance(target, ast.Name) and target.id == "ALWAYS_RUN_CLASSES" for target in node.targets))
    except (OSError, SyntaxError, ValueError, StopIteration) as error:
        raise Refused(f"the always-run classes cannot be read from {reuse}: {error!r}") from error


def always_filter(leg, classes):
    """The filter ci-test-reuse runs a reused project's always-run classes with: the job's filter and the classes."""
    names = "|".join("FullyQualifiedName~" + name + "." for name in classes)
    return f"({leg})&({names})" if leg else names


def selections_of(folders_and_passes, given, always):
    """Each test run's filters: {(project folder, pass): [Filter]}; every one must be known."""
    filters, classes = {}, None
    for folder, test_pass in folders_and_passes:
        if folder.endswith(ALWAYS):
            if always is None:
                raise Refused(f"{folder} holds always-run results, but no --always-filter says what the job ran them under")
            classes = always_run_classes() if classes is None else classes
            project = folder.removesuffix(ALWAYS)
            if project not in classes:
                raise Refused(f"{folder} holds always-run results, but ci-test-reuse names no always-run classes of {project}")
            filters[(folder, test_pass)] = [Filter(always_filter(always, classes[project]))]
        elif test_pass in given:
            filters[(folder, test_pass)] = [Filter(text) for text in given[test_pass]]
        else:
            raise Refused(f"no --selection for the test run {test_pass}: which tests it started is unknown")
    return filters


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


def run_result(method, origin, results, skip_reasons=()):
    """One test run's result of a method from its results there: [(name, first outcome, rerun outcome or None)], and the
    reasons its skipped results give (skip_reasons, in order)."""
    data_driven = len(results) > 1 or results[0][0] != method
    # A case is named by a hash of the name the runner reported: that name carries the data row's arguments, and the
    # spec allows no test inputs in the results. The hash still tells the same case apart from run to run.
    cases = sorted(({"attempts": attempts([first], [second] if second else []), "id": case_id(name),
                     "outcome": result_outcome(first, second)} for name, first, second in results),
                   key=lambda case: case["id"]) if data_driven else []
    outcome = worst([result_outcome(first, second) for _, first, second in results])
    reasons = list(dict.fromkeys(reason for reason in skip_reasons if reason))
    return {
        "attempts": attempts([first for _, first, _ in results], [second for _, _, second in results if second]),
        "cases": cases,
        "origin": origin,
        "outcome": outcome,
        "skip-reason": "; ".join(reasons) if outcome == "skipped" and reasons else None,
    }


def not_run(origin):
    """The result of a test run that selected a catalogued method and reported nothing for it: no attempt started."""
    return {"attempts": [], "cases": [], "origin": origin, "outcome": "not-run", "skip-reason": None}


def entries(runs, monikers, unavailable=()):
    """One entry per method, sorted by project and method, from each test run's result of it: `runs` is
    [(project, method, run name, result)], each result a dict with its outcome; monikers(project, method) gives the
    requirement ids the test checks (never guessed from names). The entry's outcome is the worst of its runs', or
    UNAVAILABLE for a method of a project in `unavailable`. eng/rust-test-results.py writes its entries through this
    too, so both files keep one shape."""
    found = {}
    for project, method, name, result in runs:
        mine = found.setdefault((project, method), {})
        if name in mine:
            raise Refused(f"{project} {method!r} has two results of the test run {name}")
        mine[name] = result
    return [{"method": method, "monikers": monikers(project, method),
             "outcome": UNAVAILABLE if project in unavailable else worst([run["outcome"] for run in mine.values()]),
             "project": project, "runs": dict(sorted(mine.items()))}
            for (project, method), mine in sorted(found.items())]


def missing_reports(reports, projects, passes):
    """Each (project, pass) of the target's test runs with no report: every test project (eng/coverage_record.py
    expected_test_projects, or the projects the job's runs cover) writes one report per test run of the job, so a
    missing one is a run whose results are unknown, never a project with nothing to say."""
    present = {(project, Path(name).stem) for project, name in reports}
    return [f"{project} ({test_pass})" for project in projects for test_pass in passes if (project, test_pass) not in present]


def build(rid, results, reruns, passes, projects, catalogs=(), selections=None, always=None, environ=os.environ):
    """The tests-<rid>.json document for one target, whose job ran the test runs `passes` (each run's report name
    without .trx) over the test projects `projects`, joined to the test catalogs `catalogs` by the filters each run
    selected with ({report name: [filter]}; `always`, the job's filter for the always-run classes). Given selections, a
    project with results and no catalog is UNAVAILABLE."""
    reports = select_reports(results) if Path(results).is_dir() else {}
    if not reports:
        raise Refused(f"no TRX report under {results}: the target's tests wrote no result, so there is no verdict")
    missing = missing_reports(reports, projects, passes)
    if missing:
        raise Refused(f"no report under {results} for {', '.join(missing)}: those test runs' results are unknown, so "
                      "the target has no complete verdict")
    if catalogs and selections is None:
        raise Refused("catalogs need the selections of the test runs: without them, which tests should have run is unknown")
    known = read_catalogs(catalogs)
    joined = selections is not None
    catalogued = sorted({(folder, Path(name).stem) for folder, name in reports if folder.removesuffix(ALWAYS) in known})
    filters = selections_of(catalogued, selections, always) if joined else {}
    retried = read_reruns(reruns, rid, reports)
    methods, origins = {}, {}
    for (folder, name), path in sorted(reports.items()):
        origin = origins[folder] = coverage_record.project_origin(os.path.join(results, folder))
        for method, test, first, reason in read_report(path):
            second = retried.get((folder, name, method, test)) if first == "failed" else None
            found = methods.setdefault((folder, Path(name).stem, method), {"origin": origin, "results": [], "skips": []})
            found["results"].append((test, first, second))
            found["skips"].append(reason)
    if not methods:
        raise Refused(f"the TRX reports under {results} hold no test result, so there is no verdict")

    for folder, test_pass, method in methods:
        if (folder, test_pass) not in filters:
            continue
        test = known[folder.removesuffix(ALWAYS)].get(method)
        if test is None:
            raise Refused(f"{folder} reported {method}, which its catalog does not list: the catalog is not this build's")
        if not all(selection.selects(method, test["traits"]) for selection in filters[(folder, test_pass)]):
            raise Refused(f"{folder} reported {method} in {test_pass}, but its filter does not select it: the evaluator "
                          "disagrees with the runner")
    # One entry per method: a reused project's always-run classes (<project>.always) are the project's own methods.
    runs = [(folder.removesuffix(ALWAYS), method, test_pass,
             run_result(method, found["origin"], found["results"], found["skips"]))
            for (folder, test_pass, method), found in methods.items()]
    for (folder, test_pass), run_filters in filters.items():
        for method, test in known[folder.removesuffix(ALWAYS)].items():
            if (folder, test_pass, method) not in methods and all(f.selects(method, test["traits"]) for f in run_filters):
                runs.append((folder.removesuffix(ALWAYS), method, test_pass, not_run(origins[folder])))
    uncatalogued = {project for project, _, _, _ in runs if project not in known} if joined else set()

    def monikers(project, method):
        if not joined:
            return []
        return UNAVAILABLE if project in uncatalogued else known[project][method]["monikers"]

    tests = entries(runs, monikers, uncatalogued)
    return {"run": coverage_record.run_block(environ), "schema": SCHEMA, "target": rid, "tests": tests}


def selection_arguments(values):
    """--selection <report name>=<filter> arguments as {report name: [filter]}."""
    selections = {}
    for value in values:
        name, separator, text = value.partition("=")
        if not separator or not name:
            raise Refused(f"--selection {value!r} is not <report name>=<filter>")
        selections.setdefault(name, []).append(text)
    return selections


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("rid", help="the target the tests ran on")
    parser.add_argument("results", help="the target's TestResults/<rid> folder")
    parser.add_argument("output", help="the file to write, tests-<rid>.json")
    parser.add_argument("--reruns", default="evidence/unstable-reruns",
                        help="the folder of eng/rerun-unstable-tests.py's retry reports, or one retry report")
    parser.add_argument("--pass", dest="passes", action="append", required=True,
                        help="a test run of the job, by its report name without .trx; every test project needs its report")
    parser.add_argument("--catalog", dest="catalogs", action="append", default=[],
                        help="a test project's catalog, as its entry point writes it for test-catalog; once per project")
    parser.add_argument("--selection", dest="selections", action="append",
                        help="<report name>=<filter>: the VSTest filter a test run selected its tests with; empty for all")
    parser.add_argument("--always-filter",
                        help="the job's filter the always-run classes of a reused project ran under (empty for none)")
    parser.add_argument("--repository", default=str(HERE.parent),
                        help="the checkout whose tests/<name>/<name>.Tests.csproj are the projects every run reports on")
    parser.add_argument("--project", dest="projects", action="append",
                        help="a test project the job's runs cover, when they cover fewer than every one in the checkout")
    args = parser.parse_args(argv)
    try:
        selections = selection_arguments(args.selections) if args.selections is not None else None
        projects = args.projects or coverage_record.expected_test_projects(args.repository)
        document = build(args.rid, args.results, args.reruns, args.passes, projects, args.catalogs, selections,
                         args.always_filter)
    except Refused as error:
        sys.exit(f"::error::test-results {args.rid}: {error}")
    Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    coverage_record.write(args.output, document)
    print(f"test-results: wrote {args.output}: {len(document['tests'])} test methods on {args.rid}", file=sys.stderr)
    for project in sorted({test["project"] for test in document["tests"] if test["outcome"] == UNAVAILABLE}):
        print(f"test-results: no catalog for {project}: its methods are written as {UNAVAILABLE}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
