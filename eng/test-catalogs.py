#!/usr/bin/env python3
"""Each test assembly's catalog for one target (docs/feature-release-tracking-spec.html, "Which test checked which
promise?", the Catalog), which eng/test-results.py joins to the target's results. Each .NET test job runs it after its
test runs, before eng/test-results.py (.github/actions/test-results).

    python3 -IB eng/test-catalogs.py <TestResults/rid> <folder> [--dotnet <dotnet>] [--repository <checkout>]

Assemblies. One for each test project with a report under TestResults/<rid>/ (the reports eng/test-results.py reads):
the assembly its results name (the TRX test definition's codeBase, which eng/rerun-unstable-tests.py starts with
`unstable-tests` too). A project whose filter selected none of its tests has results that name nothing, so it takes the
one <project>.dll its build wrote under <checkout>/*/<project>/bin/Release/ (reference assemblies under ref/ aside). A
reused project's always-run classes (<project>.always) are the project's own assembly.

Catalogs. Each assembly is started once with `test-catalog` (Denice.TestHelpers TestCatalog), and what it writes is
saved as <folder>/<assembly>.json, the assembly named by the catalog itself.

Failure. A project whose reports name more than one assembly, or none and whose build wrote no one assembly, a test
assembly that cannot start, exits with an error or writes something that is not a catalog: it exits 1, and
eng/test-results.py, without that project's catalog, writes no results: a test is never read as passed for want of its
catalog.
"""
import argparse
import importlib.util
import json
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ElementTree

HERE = Path(__file__).resolve().parent
# The reports eng/test-results.py reads, chosen by its own rule, and the names it gives them.
_spec = importlib.util.spec_from_file_location("test_results", HERE / "test-results.py")
test_results = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(test_results)
Refused, select_reports, NS, ALWAYS = test_results.Refused, test_results.select_reports, test_results.NS, test_results.ALWAYS

# The test assembly's argument that writes its catalog (TestCatalog.Argument).
ARGUMENT = "test-catalog"
# The seconds a test assembly may take to write its catalog, as eng/rerun-unstable-tests.py allows its listing.
SECONDS = 120


def built_assembly(project, repository):
    """The test assembly a project built in this checkout (<folder>/<project>/bin/Release/.../<project>.dll), for a
    project whose reports hold no result to name it; None unless there is exactly one."""
    found = [path for path in Path(repository).glob(f"*/{project}/bin/Release/**/{project}.dll") if "ref" not in path.parts]
    return str(found[0]) if len(found) == 1 else None


def assemblies(results, repository):
    """Each test project's assembly: {project: path}."""
    named = {}
    for (project, _), path in sorted(select_reports(results).items()):
        root = ElementTree.parse(path).getroot()
        named.setdefault(project.removesuffix(ALWAYS), set()).update(
            method.get("codeBase") for method in root.iter(NS + "TestMethod"))
    found = {}
    for project, paths in sorted(named.items()):
        if not paths:
            paths = {built_assembly(project, repository)}
        if paths == {None}:
            raise Refused(f"{project} reported no result to name its test assembly, and its build output under "
                          f"{repository} holds no one {project}.dll")
        if len(paths) != 1 or None in paths:
            raise Refused(f"the reports of {project} name {sorted(map(str, paths))} as its test assembly, not one")
        found[project] = paths.pop()
    return found


def write(assembly, folder, dotnet):
    """Starts the assembly with test-catalog and saves what it writes as <folder>/<assembly>.json; returns that file."""
    try:
        run = subprocess.run([dotnet, assembly, ARGUMENT], capture_output=True, text=True, timeout=SECONDS, check=False)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise Refused(f"the catalog of {assembly} cannot be written: {error!r}") from error
    if run.returncode != 0:
        raise Refused(f"the catalog of {assembly} exited {run.returncode}: {run.stderr.strip()[:400]}")
    try:
        name = json.loads(run.stdout)["assembly"]
    except (ValueError, KeyError, TypeError) as error:
        raise Refused(f"the catalog of {assembly} is not a catalog: {error!r}") from error
    target = Path(folder) / f"{name}.json"
    target.write_text(run.stdout, encoding="utf-8")
    return str(target)


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("results", help="the target's TestResults/<rid> folder, whose reports name the test assemblies")
    parser.add_argument("folder", help="the folder to write <assembly>.json into")
    parser.add_argument("--dotnet", default="dotnet", help="the dotnet that starts each test assembly")
    parser.add_argument("--repository", default=str(HERE.parent),
                        help="the checkout whose build output holds a test assembly no result names")
    args = parser.parse_args(argv)
    try:
        found = assemblies(args.results, args.repository)
        Path(args.folder).mkdir(parents=True, exist_ok=True)
        written = [write(assembly, args.folder, args.dotnet) for assembly in found.values()]
    except Refused as error:
        sys.exit(f"::error::test-catalogs: {error}")
    for path in written:
        print(f"test-catalogs: wrote {path}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
