#!/usr/bin/env python3
"""Tests for eng/rust-test-monikers.py: the fixture workspace eng/fixtures/test-ledger/rust/ (a library whose tests sit
in a #[path] file with an inline module, a binary with an inline test module, an integration test), malformed Checks
lines written as rust/lints R13's own examples, a module file that is missing, and the repository's real rust/ tree.

Usage: python3 -IB eng/test-rust-test-monikers.py
"""
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "rust-test-monikers.py"
FIXTURE = HERE / "fixtures/test-ledger/rust"
_spec = importlib.util.spec_from_file_location("rust_test_monikers", SCRIPT)
monikers = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(monikers)


def run(*arguments):
    result = subprocess.run([sys.executable, "-IB", str(SCRIPT), *arguments], capture_output=True, text=True)
    return result.returncode, result.stdout, result.stderr


def workspace(root, files):
    """A one-crate workspace, denice-core, with the given files under its folder."""
    (root / "Cargo.toml").write_text('[workspace]\nmembers = ["crates/denice-core"]\n')
    crate = root / "crates/denice-core"
    crate.mkdir(parents=True)
    (crate / "Cargo.toml").write_text('[package]\nname = "denice-core"\nversion = "0.0.0"\n')
    for name, text in files.items():
        (crate / name).parent.mkdir(parents=True, exist_ok=True)
        (crate / name).write_text(text)
    return root


class Fixture(unittest.TestCase):
    def test_each_test_is_keyed_as_nextest_names_it_with_its_monikers(self):
        code, out, err = run("--rust", str(FIXTURE))
        self.assertEqual(code, 0, err)
        self.assertEqual(json.loads(out), {
            "malformed": [], "problems": [], "schema": 1,
            "tests": {
                "denice-core": {"version::tests::higher_height_wins": [],
                                "version::tests::nested::deep": ["version-r3"],
                                "version::tests::release_outranks_its_own_pre_release": ["version-r1", "version-r2"]},
                "denice-entry::bin/denice-entry": {"hosting::tests::nul_in_an_argument_is_refused": ["hosting-r1"]},
                "denice-entry::real_entry": {"the_entry_starts": ["entry-r1"]}}})

    def test_the_file_is_written_where_asked(self):
        with tempfile.TemporaryDirectory() as work:
            out = Path(work) / "out" / "rust-monikers.json"
            code, _, err = run("--rust", str(FIXTURE), "--out", str(out))
            self.assertEqual(code, 0, err)
            self.assertEqual(json.loads(out.read_text())["tests"]["denice-entry::real_entry"], {"the_entry_starts": ["entry-r1"]})


class Malformed(unittest.TestCase):
    """R13's own cases (rust/lints/denice_rules/ui/r13_checks_moniker.rs): each bad line is reported with its test,
    file and line, and the test keeps its valid monikers."""

    SOURCE = """
/// Checks: tabs-r3
#[test]
fn one_requirement() {}

/// Duplicate addresses reopen as separate tabs.
///
/// Checks: tabs-r3
/// Checks: restore-all-browser-tabs-r12
#[test]
fn two_requirements_on_two_lines() {}

/// Checks: tabs-r3, tabs-r4
#[test]
fn two_requirements_on_one_line() {}

/// Checks: Tabs_R3
/// Checks: tabs
/// Checks: tabs-r
/// Checks: tabs--r3
/// Checks: -r3
/// Checks:
/// checks: lower-case is not the Checks line.
/// Checks: tabs-r5
#[test]
fn every_bad_form() {}

#[doc = "Checks: tabs r3"]
#[test]
fn written_as_a_doc_attribute() {}

/// Checks: TABS-R3
fn not_a_test_with_an_invalid_moniker() {}
"""

    def test_every_malformed_moniker_is_reported_and_none_dropped(self):
        with tempfile.TemporaryDirectory() as work:
            root = workspace(Path(work), {"src/lib.rs": self.SOURCE})
            out = root / "out.json"
            code, _, err = run("--rust", str(root), "--out", str(out))
            document = json.loads(out.read_text())
        self.assertEqual(code, 1, "a malformed moniker fails the run, and the file is still written")
        self.assertEqual(document["tests"]["denice-core"], {
            "every_bad_form": ["tabs-r5"], "one_requirement": ["tabs-r3"],
            "two_requirements_on_one_line": [], "two_requirements_on_two_lines": ["tabs-r3", "restore-all-browser-tabs-r12"],
            "written_as_a_doc_attribute": []})
        self.assertEqual([(bad["test"], bad["text"], bad["line"]) for bad in document["malformed"]], [
            ("two_requirements_on_one_line", "tabs-r3, tabs-r4", 13),
            ("every_bad_form", "Tabs_R3", 17), ("every_bad_form", "tabs", 18), ("every_bad_form", "tabs-r", 19),
            ("every_bad_form", "tabs--r3", 20), ("every_bad_form", "-r3", 21), ("every_bad_form", "", 22),
            ("written_as_a_doc_attribute", "tabs r3", 28)])
        self.assertTrue(all(bad["binary"] == "denice-core" and bad["file"].endswith("src/lib.rs")
                            for bad in document["malformed"]))
        self.assertIn('"tabs-r3, tabs-r4" is not a valid moniker', err)
        self.assertNotIn("TABS-R3", json.dumps(document), "a non-test function's doc lines are dylint R13's, not a test's")

    def test_a_module_file_that_is_missing_is_a_problem(self):
        with tempfile.TemporaryDirectory() as work:
            root = workspace(Path(work), {"src/lib.rs": "mod gone;\n#[test]\nfn stays() {}\n"})
            code, out, err = run("--rust", str(root))
        self.assertEqual(code, 1, err)
        document = json.loads(out)
        self.assertEqual(document["tests"]["denice-core"], {"stays": []})
        self.assertEqual(len(document["problems"]), 1)
        self.assertIn("the module gone is in none of", document["problems"][0])

    def test_mod_rs_and_nested_file_modules_resolve_as_rustc_resolves_them(self):
        with tempfile.TemporaryDirectory() as work:
            root = workspace(Path(work), {
                "src/lib.rs": "pub mod outer;\n",
                "src/outer/mod.rs": "mod inner;\nmod block { mod leaf; }\n",
                "src/outer/inner.rs": "/// Checks: outer-r1\n#[test]\nfn a() {}\n",
                "src/outer/block/leaf.rs": "#[test]\nfn b() {}\n",
                "src/bin/tool.rs": "fn main() {}\n#[cfg(test)]\nmod tests {\n    #[test]\n    fn c() {}\n}\n"})
            code, out, err = run("--rust", str(root))
        self.assertEqual(code, 0, err)
        self.assertEqual(json.loads(out)["tests"], {"denice-core": {"outer::block::leaf::b": [], "outer::inner::a": ["outer-r1"]},
                                                     "denice-core::bin/tool": {"tests::c": []}})


class RealTree(unittest.TestCase):
    """The repository's own rust/ tree: every #[test] function is found under the name nextest lists for it."""

    def test_every_test_function_of_the_workspace_is_found(self):
        document = monikers.read(HERE.parent / "rust")
        self.assertEqual((document["malformed"], document["problems"]), ([], []))
        found = {(binary, test) for binary, tests in document["tests"].items() for test in tests}
        written = sum(len(re.findall(r"^\s*#\[test\]", path.read_text(encoding="utf-8"), re.MULTILINE))
                      for path in (HERE.parent / "rust/crates").rglob("*.rs"))
        self.assertEqual(len(found), written)
        listed = json.loads((HERE / "fixtures/rust-test-results/win-arm64/msvc.nextest-list.json").read_text())
        harness = {binary for binary, suite in listed["rust-suites"].items() if binary.endswith("::real_processes")}
        for binary, suite in listed["rust-suites"].items():
            for name in suite["testcases"]:
                if binary not in harness:  # real_processes has its own harness: its cases are no #[test] functions
                    self.assertIn((binary, name), found)


if __name__ == "__main__":
    unittest.main()
