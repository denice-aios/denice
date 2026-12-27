#!/usr/bin/env python3
"""Temporary, for one approved probe only (never merged): does cargo-nextest report the same Rust tests as the runner it
replaces, on the same build? Run by the rust-gate job's comparison step right after eng/rust-checks.sh, which left each
pass's test list (<pass>.nextest-list.json), JUnit report (<pass>.junit.xml), the coverage pass's LCOV and
rust-tests-<rid>.json in the evidence folder.

    python3 -IB eng/rust-parity.py run <rid> <evidence> <out>

Passes. Every target runs one, coverage; Windows ARM64 runs two, both required, in the gate's order: msvc (the default
MSVC linker, no coverage), then rust-lld (coverage, linked with rust-lld: CARGO_TARGET_AARCH64_PC_WINDOWS_MSVC_LINKER).

Runs (from rust/, each pass under its own linker setting, on the build the gate left):
- msvc: the old runner once, `cargo test --workspace --locked`;
- a coverage pass: nextest's coverage run once more, exactly as the gate runs it, then the old runner twice, exactly as
  eng/rust-checks.sh ran it before nextest (`cargo llvm-cov --workspace --locked --ignore-filename-regex ...
  --fail-under-lines 75 --lcov`), each after `cargo llvm-cov clean --workspace`.
Each run's output goes to <out>/<pass>.<run>.log and its LCOV to <out>/<pass>.<run>.lcov.

Checks, per pass; any failure fails the step (exit 1):
- runs: every run exited 0 and left its files;
- names: each old run's test names (its `test <name> ... ok|FAILED` lines) are nextest's (the JUnit testcases), as a
  multiset: a name in two test binaries counts twice;
- outcomes: each name has the same result (passed or failed) under both runners, and in nextest's repeat;
- ignored: the old runner's ignored tests are the tests the list says the run skips as ignored;
- accounted: the list's test-count is its tests; every test the list says runs has exactly one JUnit result and every
  JUnit result is a listed test; rust-tests-<rid>.json has this pass's result for every listed test, the same as the
  JUnit's, and none is unavailable;
- coverage (a coverage pass): the covered lines (LCOV DA lines with a count above 0, by file and line) and the measured
  lines are identical in all four LCOVs (the gate's, nextest's repeat and the old runner's two), and each covers at least
  75% of its measured lines.

Writes <out>/parity-<rid>.json: the target, whether it passed, each pass's counts and each check's result with the
differing names or lines (at most 50 of each). Names and counts only: no test output.
"""
import argparse
from collections import Counter
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import xml.etree.ElementTree as ElementTree

IGNORE = r"(_tests\.rs|/tests/)"
THRESHOLD = 75.0
LINKER = "CARGO_TARGET_AARCH64_PC_WINDOWS_MSVC_LINKER"
# Where nextest writes the run's JUnit report (rust/.config/nextest.toml), relative to rust/.
JUNIT = Path("target/nextest/default/junit.xml")
LIMIT = 50
# libtest's result line: "test version::tests::higher_height_wins ... ok", "... FAILED", "... ignored[, reason]".
RESULT_LINE = re.compile(r"^test (?P<name>\S.*?) \.\.\. (?P<result>ok|FAILED|ignored)(?:, .*)?$")
OLD_OUTCOME = {"ok": "passed", "FAILED": "failed"}


def passes(rid):
    """The target's passes in the gate's order, each (name, linker or None, coverage)."""
    if rid == "win-arm64":
        return [("msvc", None, False), ("rust-lld", "rust-lld", True)]
    return [("coverage", None, True)]


def runs(test_pass, out):
    """The runs of one pass, each (run name, [commands], LCOV or None, JUnit copy or None)."""
    name, _, coverage = test_pass
    if not coverage:
        return [("old-1", [["cargo", "test", "--workspace", "--locked"]], None, None)]
    clean = ["cargo", "llvm-cov", "clean", "--workspace"]
    measured = ["--ignore-filename-regex", IGNORE, "--fail-under-lines", "75", "--lcov", "--output-path"]
    found = [("nextest-2", [clean, ["cargo", "llvm-cov", "nextest", "--workspace", "--locked", "--no-fail-fast",
                                    *measured, str(out / f"{name}.nextest-2.lcov")]],
              out / f"{name}.nextest-2.lcov", out / f"{name}.nextest-2.junit.xml")]
    for n in (1, 2):
        found.append((f"old-{n}", [clean, ["cargo", "llvm-cov", "--workspace", "--locked", *measured,
                                           str(out / f"{name}.old-{n}.lcov")]], out / f"{name}.old-{n}.lcov", None))
    return found


# --- readers -------------------------------------------------------------------------------------------------------------

class Missing(Exception):
    """A file a check needs is missing or cannot be read."""


def read_text(path):
    try:
        return Path(path).read_text(encoding="utf-8", errors="replace")
    except OSError as error:
        raise Missing(f"{path} cannot be read: {error}") from error


def old_results(log):
    """(Counter of (name, passed|failed), Counter of ignored names) from the old runner's output."""
    results, ignored = Counter(), Counter()
    for line in read_text(log).splitlines():
        found = RESULT_LINE.match(line.rstrip("\r"))
        if not found:
            continue
        if found["result"] == "ignored":
            ignored[found["name"]] += 1
        else:
            results[(found["name"], OLD_OUTCOME[found["result"]])] += 1
    return results, ignored


def junit_results(path):
    """{(binary id, test name): passed|failed|skipped} from a nextest JUnit report."""
    try:
        root = ElementTree.fromstring(read_text(path))
    except ElementTree.ParseError as error:
        raise Missing(f"{path} is not a JUnit report: {error}") from error
    found = {}
    for suite in root.iter("testsuite"):
        for case in suite.iter("testcase"):
            tags = {child.tag for child in case}
            key = (suite.get("name"), case.get("name"))
            if key in found:
                raise Missing(f"{path} reports {key[0]} {key[1]!r} twice")
            found[key] = ("failed" if tags & {"failure", "error"} else "skipped" if "skipped" in tags else "passed")
    return found


def listed(path):
    """(test-count, {(binary id, test name): None when the run runs it, else the skip reason}) from a nextest list."""
    try:
        document = json.loads(read_text(path))
        tests = {}
        for binary, suite in document["rust-suites"].items():
            for name, case in suite["testcases"].items():
                match = case["filter-match"]
                tests[(binary, name)] = None if match["status"] == "matches" else match.get("reason", "unknown")
        return document["test-count"], tests
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise Missing(f"{path} is not a nextest list: {error!r}") from error


def lcov(path):
    """(covered, measured): sets of (file, line), the file relative to rust/."""
    covered, measured, source = set(), set(), None
    for line in read_text(path).splitlines():
        line = line.strip()
        if line.startswith("SF:"):
            source = line[3:].replace("\\", "/").split("/rust/", 1)[-1]
        elif line.startswith("DA:"):
            number, count = line[3:].split(",")[:2]
            measured.add((source, int(number)))
            if int(count) > 0:
                covered.add((source, int(number)))
    if not measured:
        raise Missing(f"{path} measures no line")
    return covered, measured


def rust_test_runs(path, rid, test_pass):
    """{(project, method): outcome} of one pass in rust-tests-<rid>.json."""
    try:
        document = json.loads(read_text(path))
        if document["target"] != rid:
            raise Missing(f"{path} is for {document['target']}, not {rid}")
        return {(test["project"], test["method"]): test["runs"][test_pass]["outcome"]
                for test in document["tests"] if test_pass in test["runs"]}
    except (ValueError, KeyError, TypeError, AttributeError) as error:
        raise Missing(f"{path} is not a rust-tests-<rid>.json: {error!r}") from error


# --- the comparison ------------------------------------------------------------------------------------------------------

def check(ok, detail=()):
    detail = sorted(str(item) for item in detail)
    return {"ok": bool(ok), "detail": detail[:LIMIT], "more": max(0, len(detail) - LIMIT)}


def difference(left, right):
    """The items of two multisets that are not in both, each with the side it is on."""
    return [f"only nextest: {item}" for item in (left - right).elements()] + [
        f"only old: {item}" for item in (right - left).elements()]


def compare_pass(rid, test_pass, evidence, out, statuses):
    """One pass's counts and checks."""
    name, _, coverage = test_pass
    checks, counts = {}, {}
    failed_runs = [f"{run}: exit {status}" for run, status in statuses.items() if status != 0]
    checks["runs"] = check(not failed_runs, failed_runs)
    try:
        count, tests = listed(evidence / f"{name}.nextest-list.json")
        junit = junit_results(evidence / f"{name}.junit.xml")
        runs_found = [(run, old_results(out / f"{name}.{run}.log")) for run in statuses if run.startswith("old-")]
        if not runs_found:
            raise Missing(f"the {name} pass has no old-runner run")
        nextest = Counter((test, outcome) for (_, test), outcome in junit.items() if outcome != "skipped")
        names, outcomes, ignored = [], [], []
        list_ignored = Counter(test for (_, test), skip in tests.items() if skip == "ignored")
        for run, (old, old_ignored) in runs_found:
            nextest_names = Counter(test for test, _ in nextest.elements())
            old_names = Counter(test for test, _ in old.elements())
            names += [f"{run} {item}" for item in difference(nextest_names, old_names)]
            outcomes += [f"{run} {item}" for item in difference(nextest, old)]
            ignored += [f"{run} {item}" for item in difference(list_ignored, old_ignored)]
        if coverage:
            repeat = junit_results(out / f"{name}.nextest-2.junit.xml")
            outcomes += [f"nextest repeat {key}: {junit.get(key)} then {repeat.get(key)}"
                         for key in sorted(set(junit) | set(repeat)) if junit.get(key) != repeat.get(key)]
        checks["names"] = check(not names, names)
        checks["outcomes"] = check(not outcomes, outcomes)
        checks["ignored"] = check(not ignored, ignored)
        accounted = []
        if count != len(tests):
            accounted.append(f"the list's test-count is {count}, but it lists {len(tests)} tests")
        accounted += [f"no JUnit result for {key}" for key, skip in tests.items() if skip is None and key not in junit]
        accounted += [f"a JUnit result for {key}, which the list does not have" for key in junit if key not in tests]
        accounted += [f"a JUnit result for {key}, which the list says the run skips ({tests[key]})"
                      for key, outcome in junit.items() if key in tests and tests[key] is not None and outcome != "skipped"]
        joined = rust_test_runs(evidence / f"rust-tests-{rid}.json", rid, name)
        for key, skip in sorted(tests.items()):
            expected = "skipped" if skip is not None else junit.get(key)
            got = joined.get(key)
            if got is None:
                accounted.append(f"rust-tests-{rid}.json has no {name} result for {key}")
            elif got == "unavailable":
                accounted.append(f"rust-tests-{rid}.json marks {key} unavailable in {name}")
            elif got != expected:
                accounted.append(f"rust-tests-{rid}.json says {key} {got} in {name}; the JUnit says {expected}")
        checks["accounted"] = check(not accounted, accounted)
        counts = {"listed": len(tests), "test-count": count, "skipped": sum(skip is not None for skip in tests.values()),
                  "junit": len(junit), "failed": sum(outcome == "failed" for outcome in junit.values()),
                  "old": {run: sum(old.values()) for run, (old, _) in runs_found},
                  "old-ignored": {run: sum(ignored_.values()) for run, (_, ignored_) in runs_found}}
        if coverage:
            files = [("nextest-1", evidence / f"rust-coverage-{rid}.lcov")] + [
                (run, out / f"{name}.{run}.lcov") for run in ("nextest-2", "old-1", "old-2")]
            read = {label: lcov(path) for label, path in files}
            (first_label, (first_covered, first_measured)) = next(iter(read.items()))
            lines, below = [], []
            counts["coverage"] = {}
            for label, (covered, measured) in read.items():
                percent = 100.0 * len(covered) / len(measured)
                counts["coverage"][label] = {"covered": len(covered), "measured": len(measured),
                                             "percent": round(percent, 2)}
                if percent < THRESHOLD:
                    below.append(f"{label} covers {percent:.2f}% of its measured lines, under {THRESHOLD:.0f}%")
                lines += [f"{label} does not cover {item}, which {first_label} covers" for item in first_covered - covered]
                lines += [f"{label} covers {item}, which {first_label} does not" for item in covered - first_covered]
                lines += [f"{label} measures {item}, which {first_label} does not" for item in measured - first_measured]
                lines += [f"{label} does not measure {item}, which {first_label} does" for item in first_measured - measured]
            checks["coverage"] = check(not lines and not below, below + lines)
    except Missing as error:
        checks["evidence"] = check(False, [str(error)])
    return {"counts": counts, "checks": checks, "passed": all(result["ok"] for result in checks.values())}


def compare(rid, evidence, out, statuses):
    """The parity document; statuses {pass: {run: exit status}} for the runs that took place."""
    found = {}
    for test_pass in passes(rid):
        name = test_pass[0]
        if name not in statuses:
            found[name] = {"counts": {}, "checks": {"evidence": check(False, [f"the {name} pass did not run"])},
                           "passed": False}
        else:
            found[name] = compare_pass(rid, test_pass, Path(evidence), Path(out), statuses[name])
    return {"schema": 1, "target": rid, "passed": all(entry["passed"] for entry in found.values()), "passes": found}


# --- the runs ------------------------------------------------------------------------------------------------------------

def execute(rid, rust, out):
    """Runs every pass's runs from rust/; {pass: {run: exit status}}. A run's status is its first failing command's."""
    statuses = {}
    for test_pass in passes(rid):
        name, linker, _ = test_pass
        environment = {key: value for key, value in os.environ.items() if key != LINKER}
        if linker:
            environment[LINKER] = linker
        statuses[name] = {}
        for run, commands, _, junit_copy in runs(test_pass, out):
            log = out / f"{name}.{run}.log"
            status = 0
            if junit_copy is not None:
                # The gate's report is at the same place: never take it for this run's.
                (rust / JUNIT).unlink(missing_ok=True)
            print(f"rust-parity: {rid} {name} {run}", flush=True)
            with log.open("w", encoding="utf-8") as stream:
                for command in commands:
                    stream.write("$ " + " ".join(command) + "\n")
                    stream.flush()
                    status = subprocess.run(command, cwd=rust, env=environment, stdout=stream,
                                            stderr=subprocess.STDOUT).returncode
                    if status != 0:
                        break
            if junit_copy is not None and (rust / JUNIT).is_file():
                shutil.copyfile(rust / JUNIT, junit_copy)
            statuses[name][run] = status
            if status != 0:
                print(f"::error::rust-parity: {rid} {name} {run} exited {status}; the end of its output:", file=sys.stderr)
                print("\n".join(read_text(log).splitlines()[-40:]), file=sys.stderr)
    return statuses


def report(document):
    for name, entry in document["passes"].items():
        print(f"rust-parity: {document['target']} {name}: {'PASS' if entry['passed'] else 'FAIL'} {json.dumps(entry['counts'])}")
        for label, result in entry["checks"].items():
            if not result["ok"]:
                more = f" (and {result['more']} more)" if result["more"] else ""
                print(f"::error::rust-parity: {document['target']} {name} {label}: {'; '.join(result['detail'])}{more}",
                      file=sys.stderr)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    running = commands.add_parser("run", help="run the old runner and nextest's repeat on the gate's build, then compare")
    running.add_argument("rid")
    running.add_argument("evidence", help="the folder eng/rust-checks.sh wrote the lists, JUnit reports and LCOV into")
    running.add_argument("out", help="the folder for the runs' output and parity-<rid>.json")
    args = parser.parse_args(argv)
    evidence, out = Path(args.evidence).resolve(), Path(args.out).resolve()
    out.mkdir(parents=True, exist_ok=True)
    rust = Path(__file__).resolve().parents[1] / "rust"
    document = compare(args.rid, evidence, out, execute(args.rid, rust, out))
    (out / f"parity-{args.rid}.json").write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
    report(document)
    return 0 if document["passed"] else 1


if __name__ == "__main__":
    sys.exit(main())
