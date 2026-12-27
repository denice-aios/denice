#!/usr/bin/env python3
"""rust-tests-<rid>.json: the outcome of every Rust test one target listed (docs/feature-release-tracking-spec.html,
"How the website gets each Rust result" and "Implementation and local test results"), in the schema of the .NET file
tests-<rid>.json (eng/test-results.py). eng/rust-checks.sh runs it after the target's test passes, whether the tests
passed or failed.

    python3 -IB eng/rust-test-results.py <rid> <rust-tests-rid.json> --monikers <rust-monikers.json> \
        --pass <name> <nextest-list.json> <junit.xml> ...

Passes. One --pass for each test run of the target, each with its own two files: the test list (cargo nextest list
--message-format json, run with the same target, test selection and build configuration as that run) and the run's
JUnit report (the nextest profile's junit.path). Windows ARM64 runs two, both required: msvc (the ordinary run with the
default MSVC linker) and rust-lld (the coverage run, linked with rust-lld); every other target runs one, coverage (the
coverage run with the default linker).

The join. The JUnit report omits the tests the run did not run, so the list says which tests there are. Each listed test
is matched to its JUnit result by test binary (the list's binary id, the JUnit testsuite's name) and full test name (the
list's test case name, the JUnit testcase's name). Entries: one for each listed test, sorted by test binary and test
name, written through eng/test-results.py's entries, so the shape is tests-<rid>.json's; each carries:
- method and project: the full test name and the test binary (nextest's binary id: the crate for its library's tests,
  crate::name for an integration test, crate::bin/name for a binary's);
- monikers: the requirement ids the test's `/// Checks:` doc lines name, from eng/rust-test-monikers.py's report
  (--monikers), joined by test binary and full test name. A test the report does not name keeps [] (a binary with no
  entry, a custom harness's case). "unavailable" when the report cannot vouch for them: the test has a malformed
  Checks line, or the report could not read a module, so a test it does not name may have lines it never saw. A
  moniker is never guessed from a test's name, and a malformed one is never dropped silently;
- outcome: the worst of its passes' outcomes (eng/test-results.py SEVERITY: failed, then unavailable, then
  passed-on-retry, then passed, then skipped);
- runs: each pass's result of it, by the pass's name (msvc and rust-lld on win-arm64, coverage elsewhere), each with:
  - outcome: passed, failed (a JUnit failure or error), passed-on-retry (JUnit flakyFailure or flakyError attempts,
    then a pass), skipped, or unavailable. skipped is for a test the list says this run skips (its filter-match is a
    mismatch, as for a test marked #[ignore]), with or without a JUnit skipped result. unavailable is for a test the
    list says the run was to run that has no JUnit result: a missing result is never taken for a pass or a skip.
    not-run (a confirmed unstarted test) is never written: nothing in a JUnit report confirms that a test did not
    start;
  - attempts: each reported attempt in order, with its outcome: a retried failure's first attempt and each rerun
    (rerunFailure, rerunError), a flaky test's failed attempts and its last attempt, one skipped attempt for a JUnit
    skipped result; empty when there is no JUnit result;
  - skip-reason: for a skipped test, why the list says the run skips it (nextest's filter-match reason: ignored,
    string, expression, partition, rerun-already-passed, not-benchmark or default-filter); null otherwise;
  - cases: always empty: a Rust test is one result under its own name;
  - origin: the run, attempt and commit that produced the pass's files, as an origin.json beside its test list says
    (eng/coverage_record.py project_origin); null when the run that writes this file produced them.
No failure message, test output or other JUnit text is read or written: the spec allows no raw runner output.

Failure. A monikers report that is missing or cannot be read, a test list or JUnit report that is missing or cannot be
read, a list whose test count disagrees with its
tests, a pass missing or extra for the target, and a JUnit report that disagrees with its list (a result for a test the
list does not have, a run of a test the list says is skipped, a skip of a test the list says runs) are each an error:
no file is written and it exits 1. A listed test with no result, or with monikers "unavailable", keeps the rest: the
file is written, so the results that exist can be read, and it exits 1, because required evidence is missing.
"""
import argparse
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
# The .NET file's schema version, refusal and entries (one per test, with each run under it), shared so both files stay
# one schema.
_spec = importlib.util.spec_from_file_location("test_results", HERE / "test-results.py")
test_results = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(test_results)
Refused = test_results.Refused

# The passes each target runs (docs/feature-release-tracking-spec.html: "On win-arm64 both passes are recorded, msvc and
# rust-lld"), in the order eng/rust-checks.sh runs them.
PASSES = {"win-arm64": ("msvc", "rust-lld")}
ONE_PASS = ("coverage",)
UNAVAILABLE = test_results.UNAVAILABLE

# nextest 0.9.154's test list (cargo nextest list --message-format json). The shape is nextest-metadata's
# TestListSummary, from nextest-runner/jsonschemas/test-list.json and the expected JSON in
# nextest-runner/src/list/test_list.rs at tag cargo-nextest-0.9.154 (github.com/nextest-rs/nextest):
#   {"rust-build-meta": {...}, "test-count": N, "rust-suites": {"<binary-id>": {"binary-id": "<binary-id>",
#    "status": "listed" | "skipped" | "skipped-default-filter", "testcases": {"<test name>": {"kind": "test" | "bench",
#    "ignored": bool, "filter-match": {"status": "matches"} | {"status": "mismatch", "reason": "<reason>"}}}, ...}}}
# A skipped suite (a binary no filter selects) lists no test cases.
SUITE_STATUSES = {"listed", "skipped", "skipped-default-filter"}

# nextest 0.9.154's JUnit report, written by quick-junit 0.8.0 (nextest's Cargo.lock at that tag): one <testsuite> per
# test binary, named by its binary id; one <testcase> per test, named by its full test name, with the binary id as its
# classname (nextest-runner/src/reporter/aggregator/junit.rs; fixtures/fixture-project-junit.xml). A passing test has no
# status element; a failing one a <failure> or <error> (the first attempt) and a <rerunFailure> or <rerunError> for each
# retry; a test that passed on a retry a <flakyFailure> or <flakyError> for each failed attempt, beside a <failure> only
# when the profile's flaky-result is "fail"; a reported skip a <skipped> (junit.report-skipped). The tag names are
# quick-junit 0.8.0's (crates/quick-junit/src/serialize.rs).
MAIN = {"failure": "failed", "error": "failed", "skipped": "skipped"}
FLAKY = {"flakyFailure", "flakyError"}
RERUN = {"rerunFailure", "rerunError"}
# What else a testcase can hold: its output and properties, never read.
OTHER = {"system-out", "system-err", "properties"}


def read_list(path):
    """Every test one test list names: {(binary id, test name): the reason the run skips it, or None when it runs}."""
    try:
        with open(path, encoding="utf-8") as source:
            summary = json.load(source)
        listed = {}
        for binary_id, suite in summary["rust-suites"].items():
            if suite["binary-id"] != binary_id or suite["status"] not in SUITE_STATUSES:
                raise Refused(f"{path}: the suite {binary_id!r} is not one nextest lists (binary id "
                              f"{suite['binary-id']!r}, status {suite['status']!r})")
            for name, case in suite["testcases"].items():
                match = case["filter-match"]
                if not isinstance(case["ignored"], bool) or match["status"] not in ("matches", "mismatch"):
                    raise Refused(f"{path}: the test {binary_id} {name!r} has no ignored flag or filter match")
                listed[(binary_id, name)] = None if match["status"] == "matches" else str(match["reason"])
        count = summary["test-count"]
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise Refused(f"{path} cannot be read as a nextest test list: {error!r}") from error
    if count != len(listed):
        raise Refused(f"{path} says it lists {count} tests but names {len(listed)}")
    if not listed:
        raise Refused(f"{path} lists no test, so there is no verdict")
    return listed


def result_of(path, key, case):
    """One JUnit testcase's (outcome, attempts)."""
    tags = [child.tag for child in case]
    unknown = [tag for tag in tags if tag not in MAIN and tag not in FLAKY and tag not in RERUN and tag not in OTHER]
    main = [MAIN[tag] for tag in tags if tag in MAIN]
    flaky, reruns = sum(tag in FLAKY for tag in tags), sum(tag in RERUN for tag in tags)
    if unknown or len(main) > 1 or (flaky and reruns) or (main == ["skipped"] and (flaky or reruns)) \
            or (not main and reruns):
        raise Refused(f"{path}: the result of {key[0]} {key[1]!r} holds {tags}, which nextest does not write for a test")
    if main == ["skipped"]:
        return "skipped", [{"attempt": 1, "outcome": "skipped"}]
    if flaky:
        # Failed attempts, then a pass: passed on a retry, or failed when the profile counts a flaky test failed.
        tries = ["failed"] * flaky + ["passed"]
        outcome = "failed" if main else "passed-on-retry"
    elif main:
        tries, outcome = ["failed"] * (1 + reruns), "failed"
    else:
        tries, outcome = ["passed"], "passed"
    return outcome, [{"attempt": number, "outcome": result} for number, result in enumerate(tries, start=1)]


def read_junit(path):
    """Every result of one JUnit report: {(binary id, test name): (outcome, attempts)}."""
    try:
        root = ElementTree.parse(path).getroot()
    except (ElementTree.ParseError, OSError) as error:
        raise Refused(f"{path} cannot be read as a JUnit report: {error}") from error
    if root.tag != "testsuites":
        raise Refused(f"{path} is not a nextest JUnit report: its root element is {root.tag}")
    results = {}
    for suite in root.findall("testsuite"):
        for case in suite.findall("testcase"):
            key = (suite.get("name"), case.get("name"))
            if None in key or case.get("classname") != key[0]:
                raise Refused(f"{path}: a result in the suite {key[0]!r} has no test name or another binary's classname")
            if key in results:
                raise Refused(f"{path}: {key[0]} {key[1]!r} has two results")
            results[key] = result_of(path, key, case)
    return results


def read_monikers(path):
    """eng/rust-test-monikers.py's report as a lookup: monikers(binary id, test name) gives the test's monikers, [] for a
    test the report does not name, or UNAVAILABLE for a test with a malformed Checks line and, when the report could not
    read a module, for every test it does not name."""
    try:
        with open(path, encoding="utf-8") as source:
            report = json.load(source)
        if report["schema"] != 1:
            raise Refused(f"{path} is schema {report['schema']!r}, not the monikers report's schema 1")
        found = {(binary, name): [str(moniker) for moniker in monikers]
                 for binary, tests in report["tests"].items() for name, monikers in tests.items()}
        for bad in report["malformed"]:
            found[(bad["binary"], bad["test"])] = UNAVAILABLE
        unread = bool(report["problems"])
    except (OSError, ValueError, KeyError, TypeError, AttributeError) as error:
        raise Refused(f"{path} cannot be read as eng/rust-test-monikers.py's report: {error!r}") from error
    return lambda binary, name: found.get((binary, name), UNAVAILABLE if unread else [])


def run_result(origin, outcome, attempts, skip_reason):
    """One pass's result of one test."""
    return {"attempts": attempts, "cases": [], "origin": origin, "outcome": outcome, "skip-reason": skip_reason}


def join(test_pass, listing, junit):
    """One pass's results: (binary id, test name, pass, result) for each listed test, with its JUnit result."""
    listed, reported = read_list(listing), read_junit(junit)
    unlisted = sorted(set(reported) - set(listed))
    if unlisted:
        raise Refused(f"{junit} has a result for {unlisted[0][0]} {unlisted[0][1]!r}, which {listing} does not list: the "
                      f"list and the run do not match")
    origin = coverage_record.project_origin(os.path.dirname(os.path.abspath(listing)))
    results = []
    for (binary_id, name), skip in sorted(listed.items()):
        result = reported.get((binary_id, name))
        if result is None:
            outcome, attempts = ("skipped", []) if skip is not None else (UNAVAILABLE, [])
        else:
            outcome, attempts = result
            if (outcome == "skipped") != (skip is not None):
                says = f"skipped ({skip})" if skip is not None else "run"
                raise Refused(f"{junit} says {binary_id} {name!r} was {outcome}, but {listing} says it is {says}")
        results.append((binary_id, name, test_pass,
                        run_result(origin, outcome, attempts, skip if outcome == "skipped" else None)))
    return results


def build(rid, passes, monikers, environ=os.environ):
    """The rust-tests-<rid>.json document for one target from its passes, [(name, test list, JUnit report)], and the
    monikers report."""
    names, required = [name for name, _, _ in passes], PASSES.get(rid, ONE_PASS)
    if sorted(names) != sorted(required):
        raise Refused(f"{rid} runs the passes {', '.join(required)}; given {', '.join(names) or 'none'}")
    lookup = read_monikers(monikers)
    tests = test_results.entries([result for name, listing, junit in passes for result in join(name, listing, junit)],
                                 lookup)
    return {"run": coverage_record.run_block(environ), "schema": test_results.SCHEMA, "target": rid, "tests": tests}


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("rid", help="the target the tests ran on")
    parser.add_argument("output", help="the file to write, rust-tests-<rid>.json")
    parser.add_argument("--monikers", required=True, help="eng/rust-test-monikers.py's report of the Checks doc lines")
    parser.add_argument("--pass", dest="passes", nargs=3, action="append", default=[],
                        metavar=("NAME", "LIST", "JUNIT"), help="one test run: its name, test list and JUnit report")
    args = parser.parse_args(argv)
    try:
        document = build(args.rid, [tuple(test_pass) for test_pass in args.passes], args.monikers)
    except Refused as error:
        sys.exit(f"::error::rust-test-results {args.rid}: {error}")
    Path(args.output).parent.mkdir(parents=True, exist_ok=True)
    coverage_record.write(args.output, document)
    print(f"rust-test-results: wrote {args.output}: {len(document['tests'])} tests on {args.rid}", file=sys.stderr)
    missing = [f"{test['project']} {test['method']!r} ({name})" for test in document["tests"]
               for name, result in test["runs"].items() if result["outcome"] == UNAVAILABLE]
    if missing:
        print(f"::error::rust-test-results {args.rid}: {len(missing)} listed tests that the run was to run have no "
              f"result, so their result is unavailable: {'; '.join(missing[:10])}", file=sys.stderr)
    unvouched = sorted({f"{test['project']} {test['method']!r}" for test in document["tests"]
                        if test["monikers"] == UNAVAILABLE})
    if unvouched:
        print(f"::error::rust-test-results {args.rid}: the monikers of {len(unvouched)} tests are unavailable (a "
              f"malformed Checks line, or a module the monikers report could not read): {'; '.join(unvouched[:10])}",
              file=sys.stderr)
    return 1 if missing or unvouched else 0


if __name__ == "__main__":
    sys.exit(main())
