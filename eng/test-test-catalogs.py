#!/usr/bin/env python3
"""Fixture tests for eng/test-catalogs.py. Each test lays out a target's TestResults/<rid>/ folder from
eng/test-results.py's fixture reports (cut down from real CI evidence, laid out by its fixture tests' helpers), and runs
the script as CI does with a stand-in dotnet that logs how each test assembly was started and writes an empty catalog.
  1. Each test assembly the reports name is started once with test-catalog, a reused project's always-run classes
     included, and its catalog is written as <assembly>.json.
  2. A project whose reports hold no result takes the one assembly it built, never its reference assembly.
  3. A project with no result and no one built assembly, and an assembly whose listing fails, are errors that name
     the project's assembly; every other project's catalog is still written."""
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import unittest

HERE = Path(__file__).resolve().parent
SCRIPT = HERE / "test-catalogs.py"
# eng/test-results.py's fixture tests: their fixtures and how they lay them out.
_spec = importlib.util.spec_from_file_location("test_results_fixtures", HERE / "test-test-results.py")
fixtures = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(fixtures)


class CatalogsTests(fixtures.TempDir):
    """With a stand-in dotnet that logs how it was started and writes an empty catalog for the assembly."""

    def write_catalogs(self, fail="", files=None, repository=None):
        fixtures.lay_out(self.root, fixtures.linux_leg() if files is None else files)
        dotnet, log = self.root / "dotnet", self.root / "started.txt"
        dotnet.write_text(f"""#!{sys.executable}
import json, os, sys
with open({str(log)!r}, "a") as out:
    out.write(" ".join(sys.argv[1:]) + "\\n")
name = os.path.basename(sys.argv[1])[:-len(".dll")]
if name == {fail!r}:
    sys.exit("no catalog")
print(json.dumps({{"assembly": name, "schema": 1, "tests": []}}))
""")
        dotnet.chmod(0o755)
        results = next(iter(files)).split("/")[1] if files else "linux-x64"
        process = subprocess.run([sys.executable, "-IB", str(SCRIPT), f"TestResults/{results}", "catalogs",
                                  "--dotnet", str(dotnet), "--repository", str(repository or self.root)],
                                 cwd=self.root, capture_output=True, text=True, check=False)
        return process, log.read_text().splitlines() if log.is_file() else []

    def test_each_assembly_writes_its_catalog_once(self):
        process, started = self.write_catalogs()
        self.assertEqual(process.returncode, 0, process.stderr)
        self.assertEqual(started, [
            "/home/runner/work/denice/denice/analyzers/Denice.Analyzers.Tests/bin/Release/net10.0/Denice.Analyzers.Tests.dll test-catalog",
            "/home/runner/work/denice/denice/tests/Denice.Tests/bin/Release/net10.0/Denice.Tests.dll test-catalog"])
        self.assertEqual(sorted(path.name for path in (self.root / "catalogs").iterdir()),
                         ["Denice.Analyzers.Tests.json", "Denice.Tests.json"])
        self.assertEqual(json.loads((self.root / "catalogs/Denice.Tests.json").read_text())["assembly"], "Denice.Tests")

    def test_a_project_with_no_result_takes_the_one_assembly_it_built(self):
        # The real-time run of Denice.Tests selected none of its tests, so its only report names no assembly.
        files = {"TestResults/osx-arm64/Denice.Tests/macos-osx-arm64.real-time.trx": fixtures.MAC / "Denice.Tests.real-time.trx"}
        built = self.root / "checkout/tests/Denice.Tests/bin/Release/net10.0/osx-arm64/Denice.Tests.dll"
        reference = self.root / "checkout/tests/Denice.Tests/bin/Release/net10.0/osx-arm64/ref/Denice.Tests.dll"
        for path in (built, reference):
            path.parent.mkdir(parents=True)
            path.write_bytes(b"")
        process, started = self.write_catalogs(files=files, repository=self.root / "checkout")
        self.assertEqual(process.returncode, 0, process.stderr)
        self.assertEqual(started, [f"{built} test-catalog"])

    def test_a_project_with_no_result_and_no_built_assembly_is_an_error(self):
        files = {"TestResults/osx-arm64/Denice.Tests/macos-osx-arm64.real-time.trx": fixtures.MAC / "Denice.Tests.real-time.trx"}
        process, started = self.write_catalogs(files=files, repository=self.root / "nowhere")
        self.assertEqual((process.returncode, started), (1, []), process.stderr)
        self.assertIn("Denice.Tests reported no result to name its test assembly, and its build output under", process.stderr)

    def test_a_listing_that_fails_is_an_error_and_the_others_are_written(self):
        # The first assembly fails; the one after it is still started and written.
        process, started = self.write_catalogs(fail="Denice.Analyzers.Tests")
        self.assertEqual(process.returncode, 1, process.stderr)
        self.assertIn("::error::test-catalogs: the catalog of /home/runner/work/denice/denice/analyzers/Denice.Analyzers.Tests/"
                      "bin/Release/net10.0/Denice.Analyzers.Tests.dll exited 1: no catalog", process.stderr)
        self.assertEqual(len(started), 2)
        self.assertEqual([path.name for path in (self.root / "catalogs").iterdir()], ["Denice.Tests.json"])


if __name__ == "__main__":
    unittest.main()
