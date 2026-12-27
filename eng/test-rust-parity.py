#!/usr/bin/env python3
"""Tests for eng/rust-parity.py (temporary, for the one approved comparison probe): each check against small made-up
lists, JUnit reports, old-runner output, LCOVs and rust-tests-<rid>.json, and the runs it starts, through a stand-in
cargo.

Usage: python3 -IB eng/test-rust-parity.py
"""
import importlib.util
import json
import os
from pathlib import Path
import stat
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
_spec = importlib.util.spec_from_file_location("rust_parity", HERE / "rust-parity.py")
parity = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(parity)

# Two binaries; one name in both (counted twice); one ignored test.
TESTS = {("denice-core", "version::tests::higher_wins"): "passed", ("denice-core", "version::tests::release_first"): "passed",
         ("denice-entry::bin/denice-entry", "version::tests::higher_wins"): "passed",
         ("denice-loader::real_processes", "updates_in_place"): "passed"}
IGNORED = ("denice-core", "slow::tests::soak")
COVERED = [("crates/denice-core/src/version.rs", n) for n in range(1, 9)]
UNCOVERED = [("crates/denice-core/src/version.rs", 9), ("crates/denice-core/src/version.rs", 10)]


def listing(tests=TESTS, ignored=(IGNORED,), count=None):
    suites = {}
    for binary, name in tests:
        suites.setdefault(binary, {"testcases": {}})["testcases"][name] = {
            "ignored": False, "filter-match": {"status": "matches"}}
    for binary, name in ignored:
        suites.setdefault(binary, {"testcases": {}})["testcases"][name] = {
            "ignored": True, "filter-match": {"status": "mismatch", "reason": "ignored"}}
    total = len(tests) + len(ignored)
    return json.dumps({"test-count": total if count is None else count, "rust-suites": suites})


def junit(tests=TESTS):
    suites = {}
    for (binary, name), outcome in tests.items():
        body = '<failure message="assertion failed"/>' if outcome == "failed" else ""
        suites.setdefault(binary, []).append(f'<testcase name="{name}" classname="{binary}">{body}</testcase>')
    return "<testsuites>" + "".join(f'<testsuite name="{binary}">{"".join(cases)}</testsuite>'
                                     for binary, cases in suites.items()) + "</testsuites>"


def old_log(tests=TESTS, ignored=(IGNORED,)):
    lines = ["running 2 tests"]
    lines += [f"test {name} ... {'ok' if outcome == 'passed' else 'FAILED'}" for (_, name), outcome in tests.items()]
    lines += [f"test {name} ... ignored, needs an hour" for _, name in ignored]
    return "\n".join(lines + ["", "test result: ok."]) + "\n"


def lcov(covered=COVERED, uncovered=UNCOVERED, root="/home/runner/work/denice/denice/rust/"):
    files = {}
    for source, line in covered:
        files.setdefault(source, []).append(f"DA:{line},3")
    for source, line in uncovered:
        files.setdefault(source, []).append(f"DA:{line},0")
    return "".join(f"SF:{root}{source}\n" + "\n".join(lines) + "\nend_of_record\n" for source, lines in files.items())


def results(rid, passes, tests=TESTS, ignored=(IGNORED,), change=None):
    entries = [{"project": binary, "method": name, "runs": {p: {"outcome": outcome} for p in passes}}
               for (binary, name), outcome in tests.items()]
    entries += [{"project": binary, "method": name, "runs": {p: {"outcome": "skipped"} for p in passes}}
                for binary, name in ignored]
    for entry in entries:
        if change and (entry["project"], entry["method"]) == change[0]:
            entry["runs"][change[1]]["outcome"] = change[2]
    return json.dumps({"schema": 1, "target": rid, "tests": entries})


class Folders:
    """An evidence folder as eng/rust-checks.sh leaves it and an out folder as the runs leave it, all agreeing."""

    def __init__(self, rid):
        self.rid = rid
        self.temp = tempfile.TemporaryDirectory()
        self.evidence = Path(self.temp.name, "evidence")
        self.out = Path(self.temp.name, "evidence/parity")
        self.out.mkdir(parents=True)
        names = [p[0] for p in parity.passes(rid)]
        for name, _, coverage in parity.passes(rid):
            self.write(self.evidence / f"{name}.nextest-list.json", listing())
            self.write(self.evidence / f"{name}.junit.xml", junit())
            for run, _, lcov_file, junit_copy in parity.runs((name, None, coverage), self.out):
                self.write(self.out / f"{name}.{run}.log", old_log() if run.startswith("old-") else "")
                if lcov_file:
                    self.write(lcov_file, lcov())
                if junit_copy:
                    self.write(junit_copy, junit())
            if coverage:
                self.write(self.evidence / f"rust-coverage-{rid}.lcov", lcov())
        self.write(self.evidence / f"rust-tests-{rid}.json", results(rid, names))

    @staticmethod
    def write(path, text):
        Path(path).write_text(text, encoding="utf-8")

    def statuses(self, **failed):
        return {name: {run: failed.get(f"{name}.{run}", 0) for run, *_ in parity.runs((name, None, coverage), self.out)}
                for name, _, coverage in parity.passes(self.rid)}

    def compare(self, statuses=None):
        return parity.compare(self.rid, self.evidence, self.out, self.statuses() if statuses is None else statuses)

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.temp.cleanup()


def failing(document):
    return {(name, label) for name, entry in document["passes"].items()
            for label, result in entry["checks"].items() if not result["ok"]}


class Agreement(unittest.TestCase):
    def test_runners_that_agree_pass_with_their_counts(self):
        with Folders("osx-x64") as folders:
            document = folders.compare()
        self.assertTrue(document["passed"], document)
        counts = document["passes"]["coverage"]["counts"]
        self.assertEqual((counts["listed"], counts["test-count"], counts["skipped"], counts["junit"], counts["failed"]),
                         (5, 5, 1, 4, 0))
        self.assertEqual(counts["old"], {"old-1": 4, "old-2": 4})
        self.assertEqual(counts["old-ignored"], {"old-1": 1, "old-2": 1})
        self.assertEqual(counts["coverage"]["old-2"], {"covered": 8, "measured": 10, "percent": 80.0})
        self.assertEqual(set(counts["coverage"]), {"nextest-1", "nextest-2", "old-1", "old-2"})

    def test_windows_arm64_compares_its_two_passes_each_and_needs_both(self):
        with Folders("win-arm64") as folders:
            document = folders.compare()
            self.assertTrue(document["passed"], document)
            self.assertEqual(list(document["passes"]), ["msvc", "rust-lld"])
            self.assertNotIn("coverage", document["passes"]["msvc"]["checks"], "msvc measures no coverage")
            self.assertIn("coverage", document["passes"]["rust-lld"]["checks"])
            only_msvc = {"msvc": folders.statuses()["msvc"]}
            missing = folders.compare(only_msvc)
            self.assertFalse(missing["passed"])
            self.assertEqual(failing(missing), {("rust-lld", "evidence")})
            # A difference in one pass fails that pass only.
            folders.write(folders.out / "msvc.old-1.log", old_log(dict(TESTS, **{
                ("denice-core", "version::tests::release_first"): "failed"})))
            split = folders.compare()
        self.assertEqual(failing(split), {("msvc", "outcomes")})
        self.assertTrue(split["passes"]["rust-lld"]["passed"])


class Disagreement(unittest.TestCase):
    def test_a_test_only_one_runner_ran_fails_the_names(self):
        with Folders("linux-x64") as folders:
            folders.write(folders.out / "coverage.old-2.log", old_log(dict(TESTS, **{("x", "extra::case"): "passed"})))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "names"), ("coverage", "outcomes")})
        self.assertIn("old-2 only old: extra::case", document["passes"]["coverage"]["checks"]["names"]["detail"])

    def test_a_name_in_two_binaries_counts_twice(self):
        with Folders("linux-x64") as folders:
            once = {key: value for key, value in TESTS.items() if key[0] != "denice-entry::bin/denice-entry"}
            folders.write(folders.out / "coverage.old-1.log", old_log(once))
            document = folders.compare()
        self.assertIn("old-1 only nextest: version::tests::higher_wins",
                      document["passes"]["coverage"]["checks"]["names"]["detail"])

    def test_a_different_result_fails_the_outcomes(self):
        with Folders("win-x64") as folders:
            folders.write(folders.out / "coverage.old-1.log", old_log(dict(TESTS, **{
                ("denice-loader::real_processes", "updates_in_place"): "failed"})))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "outcomes")})

    def test_nextest_s_repeat_must_give_the_same_results(self):
        with Folders("win-x64") as folders:
            folders.write(folders.out / "coverage.nextest-2.junit.xml", junit(dict(TESTS, **{
                ("denice-core", "version::tests::higher_wins"): "failed"})))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "outcomes")})

    def test_an_ignored_test_the_old_runner_ran_fails_the_ignored_check(self):
        with Folders("osx-arm64") as folders:
            folders.write(folders.out / "coverage.old-1.log", old_log(ignored=()))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "ignored")})

    def test_a_covered_line_in_one_lcov_only_fails_the_coverage(self):
        with Folders("linux-arm64") as folders:
            folders.write(folders.out / "coverage.old-2.lcov", lcov(COVERED + UNCOVERED[:1], UNCOVERED[1:]))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "coverage")})
        self.assertIn("old-2 covers ('crates/denice-core/src/version.rs', 9), which nextest-1 does not",
                      document["passes"]["coverage"]["checks"]["coverage"]["detail"])

    def test_coverage_under_75_percent_fails_even_when_identical(self):
        with Folders("linux-x64") as folders:
            low = lcov(COVERED[:7], COVERED[7:] + UNCOVERED)
            for path in [folders.evidence / "rust-coverage-linux-x64.lcov"] + [
                    folders.out / f"coverage.{run}.lcov" for run in ("nextest-2", "old-1", "old-2")]:
                folders.write(path, low)
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "coverage")})
        self.assertEqual(document["passes"]["coverage"]["counts"]["coverage"]["old-1"]["percent"], 70.0)

    def test_a_run_that_failed_fails_the_runs(self):
        with Folders("linux-x64") as folders:
            document = folders.compare(folders.statuses(**{"coverage.old-2": 101}))
        self.assertEqual(failing(document), {("coverage", "runs")})


class Accounting(unittest.TestCase):
    def test_a_listed_test_without_a_junit_result_fails(self):
        with Folders("linux-x64") as folders:
            fewer = {key: value for key, value in TESTS.items() if key[1] != "updates_in_place"}
            folders.write(folders.evidence / "coverage.junit.xml", junit(fewer))
            document = folders.compare()
        detail = document["passes"]["coverage"]["checks"]["accounted"]["detail"]
        self.assertIn("no JUnit result for ('denice-loader::real_processes', 'updates_in_place')", detail)

    def test_an_unavailable_or_different_joined_result_fails(self):
        key = ("denice-core", "version::tests::release_first")
        for outcome, words in (("unavailable", "marks"), ("failed", "says")):
            with self.subTest(outcome=outcome), Folders("linux-x64") as folders:
                folders.write(folders.evidence / "rust-tests-linux-x64.json",
                              results("linux-x64", ["coverage"], change=(key, "coverage", outcome)))
                document = folders.compare()
                self.assertEqual(failing(document), {("coverage", "accounted")})
                self.assertTrue(any(words in line for line in
                                    document["passes"]["coverage"]["checks"]["accounted"]["detail"]))

    def test_a_list_whose_count_disagrees_fails(self):
        with Folders("linux-x64") as folders:
            folders.write(folders.evidence / "coverage.nextest-list.json", listing(count=9))
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "accounted")})

    def test_missing_evidence_fails_and_names_the_file(self):
        with Folders("linux-x64") as folders:
            (folders.evidence / "coverage.junit.xml").unlink()
            document = folders.compare()
        self.assertEqual(failing(document), {("coverage", "evidence")})
        self.assertIn("coverage.junit.xml", document["passes"]["coverage"]["checks"]["evidence"]["detail"][0])


class Runs(unittest.TestCase):
    def test_the_runs_are_the_old_runner_exactly_and_nextest_s_repeat(self):
        out = Path("/out")
        self.assertEqual([p[0] for p in parity.passes("win-arm64")], ["msvc", "rust-lld"])
        self.assertEqual(parity.passes("win-arm64")[1][1], "rust-lld")
        self.assertEqual(parity.runs(parity.passes("win-arm64")[0], out),
                         [("old-1", [["cargo", "test", "--workspace", "--locked"]], None, None)])
        coverage = parity.runs(parity.passes("osx-x64")[0], out)
        self.assertEqual([run for run, *_ in coverage], ["nextest-2", "old-1", "old-2"])
        clean = ["cargo", "llvm-cov", "clean", "--workspace"]
        self.assertEqual(coverage[1][1], [clean, ["cargo", "llvm-cov", "--workspace", "--locked", "--ignore-filename-regex",
                                                  r"(_tests\.rs|/tests/)", "--fail-under-lines", "75", "--lcov",
                                                  "--output-path", "/out/coverage.old-1.lcov"]])
        self.assertEqual(coverage[0][1][1][:6], ["cargo", "llvm-cov", "nextest", "--workspace", "--locked", "--no-fail-fast"])

    @unittest.skipIf(os.name == "nt", "the stand-in cargo is a POSIX shell script")
    def test_a_run_through_a_stand_in_cargo_writes_the_parity_file(self):
        """The runs start from rust/ with the pass's linker setting; the repeat's JUnit report is taken only when that
        run wrote one; the document says what each run did."""
        with Folders("win-arm64") as folders:
            root = Path(folders.temp.name)
            rust = root / "rust"
            (rust / "target/nextest/default").mkdir(parents=True)
            (rust / parity.JUNIT).write_text("the gate's report", encoding="utf-8")
            for path in list(folders.out.iterdir()):
                path.unlink()
            fixtures = root / "fixtures"
            fixtures.mkdir()
            Folders.write(fixtures / "old.log", old_log())
            Folders.write(fixtures / "junit.xml", junit())
            Folders.write(fixtures / "lcov.info", lcov())
            bin_folder = root / "bin"
            bin_folder.mkdir()
            cargo = bin_folder / "cargo"
            cargo.write_text(f"""#!/bin/sh
echo "cwd=$(pwd) linker=${{{parity.LINKER}:-none}} $*" >> "{root}/calls"
case "$*" in
  *"llvm-cov clean"*) exit 0 ;;
  *"llvm-cov nextest"*) cp "{fixtures}/junit.xml" target/nextest/default/junit.xml ;;
  *) cat "{fixtures}/old.log" ;;
esac
for last; do :; done
case "$*" in *--output-path*) cp "{fixtures}/lcov.info" "$last" ;; esac
""", encoding="utf-8")
            cargo.chmod(cargo.stat().st_mode | stat.S_IEXEC)
            path = os.environ["PATH"]
            os.environ["PATH"] = f"{bin_folder}{os.pathsep}{path}"
            os.environ[parity.LINKER] = "left-from-the-gate"
            try:
                statuses = parity.execute("win-arm64", rust, folders.out)
            finally:
                os.environ["PATH"] = path
                del os.environ[parity.LINKER]
            document = parity.compare("win-arm64", folders.evidence, folders.out, statuses)
            calls = (root / "calls").read_text(encoding="utf-8").splitlines()
        self.assertTrue(document["passed"], document)
        self.assertEqual(statuses, {"msvc": {"old-1": 0}, "rust-lld": {"nextest-2": 0, "old-1": 0, "old-2": 0}})
        self.assertTrue(all(line.startswith(f"cwd={rust}") or line.startswith(f"cwd={rust.resolve()}") for line in calls))
        self.assertIn("linker=none test --workspace --locked", calls[0])
        self.assertTrue(all("linker=rust-lld" in line for line in calls[1:]), calls)
        self.assertEqual(len(calls), 7)


if __name__ == "__main__":
    unittest.main()
