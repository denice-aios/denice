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
            "malformed": [], "problems": [], "renamed-from": {}, "renamed-from-problems": [], "schema": 1,
            "tests": {
                "denice-core": {"version::tests::higher_height_wins": [],
                                "version::tests::nested::deep": ["version-r3"],
                                "version::tests::release_outranks_its_own_pre_release": ["version-r1", "version-r2"]},
                "denice-entry::bin/denice-entry": {"hosting::tests::nul_in_an_argument_is_refused": ["hosting-r1"]},
                "denice-entry::real_entry": {"the_entry_starts": ["entry-r1"]}}})

    def test_each_moniker_s_place_is_kept_for_messages_and_never_written(self):
        """read_report keeps the file and line of each test's first line naming a moniker (work-check names them);
        the written document is the same as before."""
        report = monikers.read_report(FIXTURE)
        root = FIXTURE.resolve()
        self.assertEqual(sorted((binary, test, str(Path(file).relative_to(root)), line, name)
                                for binary, test, file, line, name in report.places), [
            ("denice-core", "version::tests::nested::deep", "crates/denice-core/src/version_tests.rs", 19, "version-r3"),
            ("denice-core", "version::tests::release_outranks_its_own_pre_release",
             "crates/denice-core/src/version_tests.rs", 12, "version-r1"),
            ("denice-core", "version::tests::release_outranks_its_own_pre_release",
             "crates/denice-core/src/version_tests.rs", 13, "version-r2"),
            ("denice-entry::bin/denice-entry", "hosting::tests::nul_in_an_argument_is_refused",
             "crates/denice-entry/src/hosting.rs", 5, "hosting-r1"),
            ("denice-entry::real_entry", "the_entry_starts", "crates/denice-entry/tests/real_entry.rs", 1, "entry-r1")])
        self.assertEqual(report.document(), monikers.read(FIXTURE))
        self.assertNotIn("places", json.dumps(report.document()))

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


class RenamedFrom(unittest.TestCase):
    """The spec's Rust rename marker: "a /// RenamedFrom: <old test path> comment immediately above the test, beside its
    /// Checks: lines". At most one per test; a malformed, second or misplaced line is a problem, never dropped."""

    def read(self, source):
        with tempfile.TemporaryDirectory() as work:
            root = workspace(Path(work), {"src/lib.rs": source})
            out = root / "out.json"
            code, _, err = run("--rust", str(root), "--out", str(out))
            return code, json.loads(out.read_text()), err

    def test_the_previous_name_is_read_beside_the_checks_lines(self):
        code, document, err = self.read("""
mod session {
    /// Duplicate addresses reopen as separate tabs.
    ///
    /// Checks: tabs-r3
    /// RenamedFrom: session::duplicate_addresses
    #[test]
    fn duplicate_tabs() {}

    #[doc = "RenamedFrom: session::keeps_the_order"]
    #[test]
    fn keeps_order() {}

    #[test]
    fn never_renamed() {}
}
""")
        self.assertEqual(code, 0, err)
        self.assertEqual(document["renamed-from"], {"denice-core": {"session::duplicate_tabs": "session::duplicate_addresses",
                                                                    "session::keeps_order": "session::keeps_the_order"}})
        self.assertEqual(document["tests"]["denice-core"]["session::duplicate_tabs"], ["tabs-r3"])
        self.assertEqual(document["renamed-from-problems"], [])
        self.assertIn("2 renamed tests; 0 RenamedFrom problems", err)

    def test_a_second_line_a_malformed_name_and_a_misplaced_line_are_problems(self):
        code, document, err = self.read("""
/// RenamedFrom: on_a_module
mod session {
    /// RenamedFrom: session::first
    /// RenamedFrom: session::second
    #[test]
    fn twice() {}

    /// RenamedFrom: duplicate addresses
    #[test]
    fn spaced() {}

    /// RenamedFrom:
    #[test]
    fn empty() {}

    /// RenamedFrom: session::helper_name
    fn helper() {}

    /// RenamedFrom: session::on_a_struct
    struct Holder;
}
/// RenamedFrom: at_the_end
""")
        self.assertEqual(code, 1, "the file is written and the run fails")
        self.assertEqual(document["renamed-from"], {}, "a test whose RenamedFrom lines are wrong gets no previous name")
        self.assertEqual([(bad["test"], bad["text"], bad["line"]) for bad in document["renamed-from-problems"]], [
            (None, "on_a_module", 2),
            ("session::twice", "session::first", 4), ("session::twice", "session::second", 5),
            ("session::spaced", "duplicate addresses", 9), ("session::empty", "", 13),
            (None, "session::helper_name", 17), (None, "session::on_a_struct", 20), (None, "at_the_end", 23)])
        problems = {bad["text"]: bad["problem"] for bad in document["renamed-from-problems"]}
        self.assertEqual(problems["session::first"], "the test has 2 RenamedFrom lines; a test is renamed from one name")
        self.assertIn("is not a test path within its test binary", problems["duplicate addresses"])
        self.assertEqual(problems["session::helper_name"], "a RenamedFrom line is not directly above a #[test] function")
        self.assertEqual(set(document["tests"]["denice-core"]), {"session::twice", "session::spaced", "session::empty"})
        self.assertIn('RenamedFrom "duplicate addresses"', err)


class QualifiedRenamedFrom(unittest.TestCase):
    """A test moved from another binary names its old path fully qualified by that binary's crate name, which for a
    [[bin]] is its name and may hold "-"; a "-" anywhere after the crate name is malformed."""

    def test_a_crate_qualified_previous_name_is_read(self):
        with tempfile.TemporaryDirectory() as work:
            root = workspace(Path(work), {"src/lib.rs": """
/// RenamedFrom: denice_core::session::tests::restores
#[test]
fn from_the_library() {}

/// RenamedFrom: denice-entry::tests::starts
#[test]
fn from_a_binary() {}

/// RenamedFrom: denice-entry::bad-module::starts
#[test]
fn hyphen_after_the_crate() {}
"""})
            code, out, err = run("--rust", str(root))
        document = json.loads(out)
        self.assertEqual(code, 1, err)
        self.assertEqual(document["renamed-from"], {"denice-core": {"from_a_binary": "denice-entry::tests::starts",
                                                                    "from_the_library": "denice_core::session::tests::restores"}})
        self.assertEqual([(bad["test"], bad["text"]) for bad in document["renamed-from-problems"]],
                         [("hyphen_after_the_crate", "denice-entry::bad-module::starts")])


class RealTree(unittest.TestCase):
    """The repository's own rust/ tree: every #[test] function is found under the name nextest lists for it."""

    def test_every_test_function_of_the_workspace_is_found(self):
        document = monikers.read(HERE.parent / "rust")
        self.assertEqual((document["malformed"], document["problems"], document["renamed-from-problems"]), ([], [], []))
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
