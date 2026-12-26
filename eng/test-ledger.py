#!/usr/bin/env python3
"""test-ledger.json: when each test method first appeared, and for which work (docs/feature-release-tracking-spec.html,
"Which test checked which promise?", 8.2, the Ledger):

  "eng/test-ledger.py compares this build's catalogs with the nearest verified ancestor ledger on this branch. If the
  history has a gap, recover it once in CI before assigning an introduction date. Never take a newer ledger from an
  unrelated branch. A method new in this build gets introduced: {commit, date, run, attempt, pr, work}, where pr and work
  come from ci-record.source, and first-run: {run, attempt, outcome}. A method gone from every catalog gets removed.
  RenamedFrom carries the old entry's origin to the new name (test renames). Retries change the outcome, not the
  identity. Parameterized cases are listed under their method; the method is the unit."
  "A C# test names its previous name with [RenamedFrom("Namespace.Class.OldMethod")]; a Rust test names it with a
  /// RenamedFrom: <old test path> comment immediately above the test, beside its /// Checks: lines. Both follow the same
  rule: the previous name must match exactly one former test, a wrong or ambiguous reference is rejected, and the marker
  may stay on later builds without changing the history. A rename without its marker cannot be inferred reliably and
  appears as one removal and one new test"

Commands:

  candidates --repository <owner/name> --branch <branch> --head <sha> --run <id> --attempt <n> --out <file>
             [--work <folder>] [--git <checkout>]
      Lists the ledgers this build may compare with: every completed push run of ci.yml on the branch, newest first,
      read only through GitHub's API (gh api, gh run download), each attempt by its ci-record-<attempt> artifact
      (ci-record.json at its root, the result files in results/, as eng/release-archive.py archives it). It stops after
      the first readable ledger whose commit is an ancestor of --head. The commit of each run is GitHub's head_sha for
      it, never the artifact's word. Writes the candidates file that `build` reads.

  build --ci-record <file> --candidates <file> [--candidates <file>]... --out <test-ledger.json> [--catalog <rid> <file>]...
        [--rust-list <rid> <file>]... [--rust-monikers <file>] [--results <file>]... [--recovered] [--git <checkout>]
      Writes test-ledger.json for this build from its catalogs (each C# test assembly's `test-catalog` JSON per target,
      tests/Denice.TestHelpers/TestCatalog.cs; each target's `cargo nextest list --message-format json`; the Checks doc
      lines eng/rust-test-monikers.py reads), its results (tests-<rid>.json, eng/test-results.py; rust-tests-<rid>.json,
      eng/rust-test-results.py), the candidates (GitHub's, and after a gap the archive's, from eng/release-archive.py
      ledgers), and the source facts of its ci-record.json (eng/ci-record.py): commit
      (source.checkout), date (run.created), run (run.id), attempt (run.attempt), pr (source.pr) and work (source.work).

The ancestor. A candidate is verified when its ledger can be read, names the run, attempt and commit the candidate
names, and git says its commit is an ancestor of this build's commit (git merge-base --is-ancestor, through
eng/check-recording.py `contains`). A commit that is not an ancestor is refused however new it is. The nearest is the
verified candidate whose commit every other verified commit is an ancestor of, the newest attempt on that commit; when
two verified commits are on different lines of history, there is no nearest.

The gap. The history has a gap when a ledger that was written cannot be read (its ci-record artifact expired, was not
downloaded, or names a ledger that is missing or wrong) on a commit between the nearest ancestor and this build, when
there is no nearest though such a lost ledger exists, when two verified ancestors leave no nearest, or when a shallow
clone cannot say whether a candidate is an ancestor. Without --recovered, a gap writes no file and exits 3 with each
missing piece on its own GAP line: CI recovers it once (fetches the history the clone lacks, and adds the archive's
candidates, eng/release-archive.py ledgers, which hold every archived attempt's ledger with its run, attempt and commit
from GitHub's archived answer) and runs build again with --recovered. An archived copy of a lost attempt's ledger that
verifies closes that piece of the gap. With --recovered, a gap that remains
assigns no date: each method new since the nearest ancestor (every method, with none) gets introduced null with
introduced-unknown "history-gap", and the file is written so the results can be read, with exit 1.

existing-working-history. The build is the first to keep a ledger only when there is no verified ancestor, no lost
ledger, and the archive answered that it holds no ledger of any push run of this repository ("archived": 0 in its
candidates file). Then the history of the work already merged is left as it is: every method gets introduced null with
introduced-unknown "existing-working-history" and no first-run, never this build's date. With no ancestor and no lost
ledger but no answer from the archive, that cannot be told from every ledger artifact having expired, so it is a gap
to recover (read the archive); with ledgers in the archive and none of them an ancestor, it is a gap.

Exit 0 when the ledger is written; 1 when it is written with a problem (a gap that remains, a RenamedFrom that matches
no former test or more than one, a rejected Rust RenamedFrom line, a project whose catalog is missing, a Rust test
whose monikers are unavailable); 2 when an input cannot be read (no file); 3 when
the history has a gap to recover first (no file).
"""
import argparse
import importlib
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
# Python started with -I searches no script folder; the helpers this file shares sit beside it.
sys.path.insert(0, str(HERE))
coverage_record = importlib.import_module("coverage_record")


def _load(name, file):
    spec = importlib.util.spec_from_file_location(name, HERE / file)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


# The results' outcomes and their order (eng/test-results.py), the nextest list reader (eng/rust-test-results.py), the
# containment check (eng/check-recording.py) and the run record's GitHub reads and part names (eng/ci-record.py).
test_results = _load("test_results", "test-results.py")
rust_test_results = _load("rust_test_results", "rust-test-results.py")
check_recording = _load("check_recording", "check-recording.py")
ci_record = _load("ci_record", "ci-record.py")
Refused = test_results.Refused

SCHEMA = 1
LEDGER = ci_record.LEDGER
UNAVAILABLE = ci_record.UNAVAILABLE
COMMIT = re.compile(r"[0-9a-f]{40}")
# The outcomes that say the runner ran the method; skipped, not-run and unavailable say it did not.
RAN = ("passed", "failed", "passed-on-retry")
# Why a method has no introduction (introduced is null).
EXISTING = "existing-working-history"
GAP = "history-gap"
UNRESOLVED = "rename-unresolved"
# A candidate's status (the candidates file).
READABLE, NO_LEDGER, NO_RECORD, LOST = "ledger", "no-ledger", "no-record", "lost"
# Where a candidates file comes from: GitHub's artifacts (`candidates`) or the Azure archive (eng/release-archive.py
# ledgers), which also says how many ledgers of push runs it holds ("archived").
GITHUB, ARCHIVE = "github", "archive"

# The ledger's format, schema 1. PROVISIONAL where the spec does not fix it: the spec fixes introduced's and first-run's
# fields and the words removed and RenamedFrom; the outer shape, "schema", "tests", "project" and "method" follow
# tests-<rid>.json and the website's reader (src/Denice.Web/Records/Model/Ci/TestLedger.cs).
#   {"ancestor": {"attempt", "commit", "run"} | null,   the ledger compared with
#    "commit": this build's commit, "date": its run's creation time, "run": {"attempt", "id"},
#    "gaps": [sentences],                                 each piece of history still missing after recovery
#    "history": "ancestor" | "existing-working-history" | "history-gap",
#    "refused": [{"attempt", "commit", "reason", "run"}],  each candidate not taken, and why
#    "schema": 1,
#    "tests": [ one per method, sorted by project then method:
#      {"cases": [case ids under the method, from the results, sorted],
#       "first-run": {"attempt", "outcome", "run", "targets": {rid: outcome}} | null,
#       "introduced": {"attempt", "commit", "date", "pr", "run", "work"} | null,
#       "introduced-unknown": null | "existing-working-history" | "history-gap" | "rename-unresolved",
#       "kind": "fact" | "theory" | "test", "language": "csharp" | "rust",
#       "method": the class's full name and the method (C#), the full test path (Rust),
#       "monikers": [sorted], "previous-names": [each earlier name, oldest first],
#       "project": the test assembly (C#), the nextest binary id (Rust: crate, crate::test, crate::bin/name),
#       "removed": null | {"attempt", "commit", "date", "pr", "run", "work"} | "unavailable",
#       "renamed-from": the C# catalog's RenamedFrom or the Rust test's /// RenamedFrom: line, or null; "unavailable"
#                       for a Rust test whose RenamedFrom lines eng/rust-test-monikers.py rejected,
#       "targets": [the targets whose catalog lists it, sorted; empty once removed]}]}
# A removed method stays in the ledger with its history; "unavailable" is a removal inside a gap, whose build is unknown.


class Gap(Exception):
    """The history has a gap to recover before any date is assigned."""

    def __init__(self, lines):
        super().__init__("; ".join(lines))
        self.lines = lines


def read_json(path, what):
    try:
        return json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise Refused(f"{path} cannot be read as {what}: {error}") from error


# --- the source facts --------------------------------------------------------------------------------------------------

def facts(record, path="ci-record.json"):
    """This build's {commit, date, run, attempt, pr, work} from its run record; a part the record could not read stays
    "unavailable", never guessed. The commit is required: without it no ancestor can be checked."""
    if not isinstance(record, dict) or not isinstance(record.get("run"), dict):
        raise Refused(f"{path} is not a run record")
    run, source = record["run"], record.get("source")
    source = source if isinstance(source, dict) else {}
    commit = source.get("checkout")
    if not isinstance(commit, str) or not COMMIT.fullmatch(commit):
        raise Refused(f"{path} names no commit for this build (source.checkout is {commit!r}), so no ancestor can be "
                      "checked")
    return {"attempt": run.get("attempt"), "commit": commit, "date": run.get("created", UNAVAILABLE),
            "pr": source.get("pr", UNAVAILABLE), "run": run.get("id"), "work": source.get("work", UNAVAILABLE)}


# --- this build's methods -----------------------------------------------------------------------------------------------

def read_catalog(path):
    """A C# test assembly's catalog (TestCatalog.cs, schema 1): (assembly, [test entries])."""
    catalog = read_json(path, "a test catalog")
    try:
        if catalog["schema"] != 1 or not isinstance(catalog["assembly"], str) or not catalog["assembly"]:
            raise Refused(f"{path} is not a schema 1 test catalog")
        tests = [{"kind": test["kind"], "method": test["method"], "monikers": list(test["monikers"]),
                  "renamed-from": test["renamed-from"]} for test in catalog["tests"]]
    except (KeyError, TypeError) as error:
        raise Refused(f"{path} is not a schema 1 test catalog: {error!r}") from error
    if any(not isinstance(test["method"], str) or test["kind"] not in ("fact", "theory") for test in tests):
        raise Refused(f"{path} has a test with no method or kind")
    return catalog["assembly"], tests


def read_monikers(path):
    """The Rust tests' monikers, read as the Rust results read them (eng/rust-test-results.py read_monikers): a lookup
    giving a test's monikers, [] for a test the report does not name, or "unavailable"; with no report, [] for all."""
    return (lambda binary, name: []) if path is None else rust_test_results.read_monikers(path)


def read_renames(path):
    """({(binary id, test path): previous test path}, problems) from the RenamedFrom lines in eng/rust-test-monikers.py's
    report. A test whose RenamedFrom lines the report rejected (two on one test, a malformed name) gets UNAVAILABLE, so
    the rename logic rejects it rather than taking the test for new; every rejected line is a problem."""
    if path is None:
        return {}, []
    report = read_json(path, "the Rust test monikers")
    try:
        found = {(binary, test): previous for binary, tests in report["renamed-from"].items()
                 for test, previous in tests.items()}
        bad = [(line["binary"], line["test"], line["file"], line["line"], line["text"], line["problem"])
               for line in report["renamed-from-problems"]]
    except (KeyError, TypeError, AttributeError) as error:
        raise Refused(f"{path} has no readable RenamedFrom part (eng/rust-test-monikers.py): {error!r}") from error
    problems = []
    for binary, test, file, line, text, problem in bad:
        if test is not None:
            found[(binary, test)] = UNAVAILABLE
        problems.append(f"{file}:{line}: {binary} {test or '(no test)'} RenamedFrom {text!r}: {problem}")
    return found, problems


def methods(catalogs, rust_lists, monikers, problems, rust_renames=None):
    """Every method this build's catalogs list: {(project, method): entry}, each with the targets that list it and its
    RenamedFrom (the C# catalog's, or the Rust test's /// RenamedFrom: line, {(binary id, test path): previous path}). A
    Rust test whose monikers the report cannot vouch for (a malformed Checks line, an unread module) is a problem: its
    valid monikers alone are never passed off as all of them."""
    rust_renames = rust_renames or {}
    found = {}

    def add(project, method, rid, language, kind, names, renamed):
        entry = found.setdefault((project, method), {"kind": kind, "language": language, "monikers": set(),
                                                     "renamed-from": renamed, "targets": set()})
        if entry["renamed-from"] != renamed:
            raise Refused(f"{project} {method} names RenamedFrom {entry['renamed-from']!r} on one target and "
                          f"{renamed!r} on another")
        entry["targets"].add(rid)
        entry["monikers"].update(names)

    for rid, path in catalogs:
        assembly, tests = read_catalog(path)
        for test in tests:
            add(assembly, test["method"], rid, "csharp", test["kind"], test["monikers"], test["renamed-from"])
    unvouched = set()
    for rid, path in rust_lists:
        for binary, name in rust_test_results.read_list(path):
            names = monikers(binary, name)
            if names == UNAVAILABLE:
                unvouched.add((binary, name))
                names = []
            add(binary, name, rid, "rust", "test", names, rust_renames.get((binary, name)))
    problems += [f"the monikers of {binary} {name} are unavailable: the monikers report has a malformed Checks line for "
                 "it or could not read its module" for binary, name in sorted(unvouched)]
    return found


def results(paths):
    """{(project, method): {"cases": set, "runs": [(rid, outcome, origin)]}} from the targets' result files."""
    found = {}
    for path in paths:
        document = read_json(path, "a test results file")
        try:
            rid = document["target"]
            for test in document["tests"]:
                entry = found.setdefault((test["project"], test["method"]), {"cases": set(), "runs": []})
                entry["runs"].append((rid, test["outcome"], test["origin"]))
                entry["cases"].update(case["id"] for case in test["cases"])
        except (KeyError, TypeError) as error:
            raise Refused(f"{path} is not a tests-<rid>.json or rust-tests-<rid>.json file: {error!r}") from error
    return found


def first_run(runs, facts_):
    """The first run that ran the method among this build's results: the earliest producing run and attempt (this run,
    or the origin a reused result names), with the worst of its outcomes (failed, then passed-on-retry, then passed)
    and each target's. None when no result says the method ran."""
    groups = {}
    for rid, outcome, origin in runs:
        if outcome not in RAN:
            continue
        producer = (facts_["run"], facts_["attempt"]) if origin is None else (origin["run"], origin["attempt"])
        groups.setdefault(producer, []).append((rid, outcome))
    if not groups:
        return None
    (run, attempt), ran = min(groups.items(), key=lambda item: (item[0][0] or 0, item[0][1] or 0))
    targets = {}
    for rid, outcome in ran:
        targets[rid] = test_results.worst([outcome] + ([targets[rid]] if rid in targets else []))
    return {"attempt": attempt, "outcome": test_results.worst([outcome for _, outcome in ran]), "run": run,
            "targets": dict(sorted(targets.items()))}


# --- the ancestor -------------------------------------------------------------------------------------------------------

def shallow(git):
    answer = subprocess.run(["git", "-C", str(git), "rev-parse", "--is-shallow-repository"], capture_output=True,
                            text=True, check=False)
    return answer.stdout.strip() == "true"


def ancestry(git):
    """is_ancestor(ancestor, descendant): True, False, or None when a shallow clone cannot tell. In a full clone a
    commit git does not hold is no ancestor of anything it holds."""
    is_shallow = shallow(git)

    def is_ancestor(ancestor, descendant):
        try:
            return check_recording.contains(git, ancestor, descendant)
        except check_recording.CheckError:
            if is_shallow:
                return None
            return False
    return is_ancestor


def shape_problems(document, where=LEDGER):
    """What is wrong with a ledger's shape: a schema 1 object naming its commit and run, with a test list of methods."""
    if not isinstance(document, dict) or document.get("schema") != SCHEMA:
        return [f"{where} is not a schema {SCHEMA} test ledger."]
    problems = []
    if not isinstance(document.get("commit"), str) or not COMMIT.fullmatch(document["commit"]):
        problems.append(f"{where} names no commit.")
    run = document.get("run")
    if not isinstance(run, dict) or not isinstance(run.get("id"), int) or not isinstance(run.get("attempt"), int):
        problems.append(f"{where} names no run and attempt.")
    tests = document.get("tests")
    if not isinstance(tests, list) or any(not isinstance(test, dict) or not isinstance(test.get("method"), str)
                                          or not isinstance(test.get("project"), str) for test in tests):
        problems.append(f"{where} has no list of tests, each with its project and method.")
    return problems


def verified_ledger(candidate):
    """The candidate's ledger once it reads and names the candidate's run, attempt and commit; else why not."""
    try:
        ledger = json.loads(Path(candidate["ledger"]).read_text(encoding="utf-8"))
    except (OSError, ValueError, TypeError) as error:
        return None, f"its ledger cannot be read: {error}"
    problems = shape_problems(ledger)
    if problems:
        return None, " ".join(problems)
    named = (ledger["commit"], ledger["run"]["id"], ledger["run"]["attempt"])
    if named != (candidate["commit"], candidate["run"], candidate["attempt"]):
        return None, f"its ledger names commit {named[0]} run {named[1]} attempt {named[2]}"
    return ledger, None


def note(candidate, reason):
    return {"attempt": candidate["attempt"], "commit": candidate["commit"], "reason": reason, "run": candidate["run"]}


def choose(candidates, head, current, is_ancestor):
    """(nearest {candidate, ledger} or None, refused, lost, gap lines): every candidate checked against HEAD."""
    verified, refused, lost, unknown = [], [], [], []
    for candidate in candidates:
        if (candidate["run"], candidate["attempt"]) == current:
            continue
        answer = is_ancestor(candidate["commit"], head)
        if answer is None:
            unknown.append(candidate)
            continue
        if not answer:
            refused.append(note(candidate, f"{candidate['commit']} is not an ancestor of {head}"))
            continue
        if candidate["status"] == READABLE:
            ledger, why = verified_ledger(candidate)
            if ledger is None:
                lost.append(dict(candidate, reason=why))
            else:
                verified.append({"candidate": candidate, "ledger": ledger})
        elif candidate["status"] == LOST:
            lost.append(candidate)
    gaps = [f"the shallow clone cannot tell whether {c['commit']} (run {c['run']} attempt {c['attempt']}) is an "
            "ancestor: fetch the history" for c in unknown]
    nearest = None
    if verified:
        tops = [v for v in verified if all(is_ancestor(o["candidate"]["commit"], v["candidate"]["commit"]) for o in verified)]
        if tops:
            nearest = max(tops, key=lambda v: (v["candidate"]["run"], v["candidate"]["attempt"]))
        else:
            gaps.append("the verified ancestor ledgers are on different lines of history ("
                        + ", ".join(sorted({v["candidate"]["commit"] for v in verified})) + "), so none is nearest")
    recovered = {(v["candidate"]["run"], v["candidate"]["attempt"]) for v in verified}
    for candidate in lost:
        if (candidate["run"], candidate["attempt"]) in recovered:
            continue  # an archived copy of the same attempt's ledger was added and verified
        if nearest is not None:
            near = nearest["candidate"]
            same = candidate["commit"] == near["commit"]
            later = is_ancestor(near["commit"], candidate["commit"])
            if later is None:
                gaps.append(f"the shallow clone cannot place {candidate['commit']} against {near['commit']}: fetch "
                            "the history")
                continue
            if not later or (same and (candidate["run"], candidate["attempt"]) < (near["run"], near["attempt"])):
                continue
        gaps.append(f"the ledger of run {candidate['run']} attempt {candidate['attempt']} ({candidate['commit']}) is "
                    f"lost: {candidate.get('reason') or 'unreadable'}; recover it from the archive")
    refused.sort(key=lambda item: (item["run"], item["attempt"]))
    return nearest, refused, lost, gaps


# --- the ledger ---------------------------------------------------------------------------------------------------------

def introduction(facts_):
    return {key: facts_[key] for key in ("attempt", "commit", "date", "pr", "run", "work")}


def entry(project, method, found, result, previous=None):
    """One method's ledger entry: this build's catalog facts over the history it carries."""
    previous = previous or {}
    return {
        "cases": sorted(result["cases"]) if result else [],
        "first-run": previous.get("first-run"),
        "introduced": previous.get("introduced"),
        "introduced-unknown": previous.get("introduced-unknown"),
        "kind": found["kind"],
        "language": found["language"],
        "method": method,
        "monikers": sorted(found["monikers"]),
        "previous-names": list(previous.get("previous-names") or []),
        "project": project,
        "removed": None,
        "renamed-from": found["renamed-from"],
        "targets": sorted(found["targets"]),
    }


def rename_scope(project, language):
    """Where a test's previous name is looked up: a C# test's among every former C# test (RenamedFrom names a class and
    method, not a project); a Rust test's within its own test binary (the old path is a path within the binary)."""
    return ("rust", project) if language == "rust" else ("csharp",)


def renames(present, ancestor_tests, problems, gap=False):
    """{(project, method): the ancestor entry's key it was renamed from, or None when the reference fails} for each
    method new since the ancestor that names RenamedFrom, C# and Rust alike: the name must match exactly one former test
    in its scope (rename_scope), which this build no longer has and no other method claims ("the previous name must
    match exactly one former test, a wrong or ambiguous reference is rejected"). A method the ancestor already has keeps
    its history whatever marker it still carries ("the marker may stay on later builds without changing the
    history")."""
    by_name = {}
    for (project, method), old in ancestor_tests.items():
        if old["removed"] is None:
            by_name.setdefault((rename_scope(project, old.get("language")), method), []).append((project, method))
    names_now = {(rename_scope(project, found["language"]), method) for (project, method), found in present.items()}
    claimed, found = {}, {}
    for key, method in sorted(present.items()):
        name, old = method["renamed-from"], ancestor_tests.get(key)
        if name is None or (old is not None and old["removed"] is None):
            continue
        scope = rename_scope(key[0], method["language"])
        matches = by_name.get((scope, name), [])
        if name == UNAVAILABLE:
            problems.append(f"{key[0]} {key[1]} has a RenamedFrom line the monikers report rejected, so its previous name "
                            "is unknown")
            found[key] = None
        elif (scope, name) in names_now:
            problems.append(f"{key[0]} {key[1]} names RenamedFrom {name!r}, which this build still has")
            found[key] = None
        elif not matches and gap:
            found[key] = None  # the former name may have lived inside the gap: no date, and the gap is the problem
        elif len(matches) != 1:
            problems.append(f"{key[0]} {key[1]} names RenamedFrom {name!r}, which matches {len(matches)} former tests, "
                            "not exactly one")
            found[key] = None
        else:
            claimed.setdefault(matches[0], []).append(key)
    for source, keys in claimed.items():
        if len(keys) > 1:
            problems.append(" and ".join(f"{k[0]} {k[1]}" for k in keys) + f" all name RenamedFrom {source[1]!r}")
        for key in keys:
            found[key] = source if len(keys) == 1 else None
    return found


def tracked_projects(git):
    """The names of the C# projects the checkout tracks (git ls-files)."""
    answer = subprocess.run(["git", "-C", str(git), "ls-files", "--", "*.csproj"], capture_output=True, text=True,
                            check=False)
    if answer.returncode != 0:
        raise Refused(f"git cannot list the projects in {git}: {answer.stderr.strip()}")
    return {Path(line).stem for line in answer.stdout.splitlines()}


def removable(project, language, present, catalogs_given, projects):
    """Whether a method of the project that no catalog lists is removed: for Rust, a test list was read; for C#, the
    project's catalog was read, or the project is gone from the checkout. A missing catalog never removes a method."""
    if language == "rust":
        return catalogs_given["rust"]
    return any(p == project for p, _ in present) or project not in projects()


def ledger(facts_, present, outcomes, nearest, gaps, refused, catalogs_given, git, recovered):
    """(document, problems)."""
    problems = []
    if gaps and not recovered:
        raise Gap(gaps)
    ancestor_tests = {}
    if nearest is not None:
        ancestor_tests = {(t["project"], t["method"]): t for t in nearest["ledger"]["tests"]}
    history = GAP if gaps else ("ancestor" if nearest is not None else EXISTING)
    renamed = renames(present, ancestor_tests, problems, bool(gaps)) if nearest is not None else {}
    consumed = {old for old in renamed.values() if old is not None}
    known = {}

    def projects():
        if "projects" not in known:
            known["projects"] = tracked_projects(git)
        return known["projects"]

    tests = []
    for key, found in sorted(present.items()):
        result = outcomes.get(key)
        old = ancestor_tests.get(key)
        if old is not None and old["removed"] is None:
            current = entry(*key, found, result, old)
        elif key in renamed:
            source = renamed[key]
            if source is None:
                current = entry(*key, found, result, {"introduced-unknown": GAP if gaps else UNRESOLVED})
            else:
                former = ancestor_tests[source]
                current = entry(*key, found, result, former)
                current["previous-names"] = list(former.get("previous-names") or []) + [source[1]]
        elif history == "ancestor":
            current = entry(*key, found, result, {"introduced": introduction(facts_)})
        else:
            current = entry(*key, found, result, {"introduced-unknown": history})
        # A first run is filled once, for a method whose introduction is known, and never over a gap: the method may
        # have run first inside it.
        if history == "ancestor" and current["introduced"] is not None and current["first-run"] is None:
            current["first-run"] = first_run(result["runs"], facts_) if result else None
        tests.append(current)
    for key, old in sorted(ancestor_tests.items()):
        if key in present or key in consumed:
            continue
        kept = dict(old)
        if old["removed"] is None:
            if not removable(key[0], old.get("language"), present, catalogs_given, projects):
                problems.append(f"no catalog of {key[0]} was read, so {key[1]} is neither present nor removed; kept as "
                                "the ancestor has it")
            else:
                kept["removed"] = UNAVAILABLE if gaps else introduction(facts_)
                kept["targets"] = []
        tests.append(kept)
    for key in sorted(set(outcomes) - set(present)):
        print(f"NOTE {key[0]} {key[1]} has a result but no catalog lists it", file=sys.stderr)
    tests.sort(key=lambda t: (t["project"], t["method"]))
    if gaps:
        problems += [f"gap after recovery: {line}" for line in gaps]
    near = nearest["candidate"] if nearest else None
    document = {
        "ancestor": {"attempt": near["attempt"], "commit": near["commit"], "run": near["run"]} if near else None,
        "commit": facts_["commit"],
        "date": facts_["date"],
        "gaps": list(gaps) if recovered else [],
        "history": history,
        "refused": refused,
        "run": {"attempt": facts_["attempt"], "id": facts_["run"]},
        "schema": SCHEMA,
        "tests": tests,
    }
    return document, problems


def read_candidates(paths):
    """(every candidate of the files, the archive's count of push-run ledgers or None when no file is the archive's)."""
    runs, archived = [], None
    for path in paths:
        document = read_json(path, "the candidate ledgers")
        try:
            runs += list(document["runs"])
            if document.get("source") == ARCHIVE:
                archived = (archived or 0) + int(document["archived"])
        except (KeyError, TypeError, ValueError) as error:
            raise Refused(f"{path} is not a candidates file: {error!r}") from error
    return runs, archived


def history_gaps(nearest, gaps, archived):
    """The gaps, with the one the archive decides: with no ancestor and no lost ledger, the build is the first to keep a
    ledger only when the archive answered that it holds no ledger of this repository's push runs. Without the archive's
    answer that cannot be told from every ledger artifact having expired; with ledgers in the archive and none an
    ancestor, the history is missing."""
    if nearest is not None or gaps or archived == 0:
        return gaps
    if archived is None:
        return ["no ancestor ledger was found, and the archive has not said whether this repository holds earlier "
                "ledgers: read it (eng/release-archive.py ledgers)"]
    return [f"the archive holds {archived} ledgers of this repository's push runs and none of them is an ancestor"]


def build(args):
    facts_ = facts(read_json(args.ci_record, "a run record"), args.ci_record)
    runs, archived = read_candidates(args.candidates)
    problems = []
    rust_renames, rename_problems = read_renames(args.rust_monikers)
    problems += rename_problems
    present = methods([tuple(c) for c in args.catalog], [tuple(r) for r in args.rust_list],
                      read_monikers(args.rust_monikers), problems, rust_renames)
    outcomes = results(args.results)
    nearest, refused, _lost, gaps = choose(runs, facts_["commit"], (facts_["run"], facts_["attempt"]), ancestry(args.git))
    document, found = ledger(facts_, present, outcomes, nearest, history_gaps(nearest, gaps, archived), refused,
                             {"csharp": bool(args.catalog), "rust": bool(args.rust_list)}, args.git, args.recovered)
    return document, problems + found


# --- the candidates -----------------------------------------------------------------------------------------------------

class GitHub(ci_record.GitHub):
    """The run record's GitHub reads, with the two the candidates need: the branch's push runs and a run's artifacts
    with whether each expired."""

    def runs(self, branch):
        pages = ci_record.gh_api(f"repos/{self.repo}/actions/workflows/{Path(ci_record.WORKFLOW).name}/runs"
                                 f"?branch={branch}&event=push&status=completed&per_page=100")
        return None if pages is None else [run for page in pages for run in page["workflow_runs"]]

    def artifact_entries(self, run_id):
        pages = ci_record.gh_api(f"repos/{self.repo}/actions/runs/{run_id}/artifacts?per_page=100")
        return None if pages is None else [a for page in pages for a in page["artifacts"]]


def candidate(run, status, ledger_path=None, reason=None, attempt=None):
    """One candidate: an attempt of a run as GitHub describes it (its id, head_sha and created_at; the attempt is the
    run's run_attempt unless given), with what became of its ledger."""
    return {"attempt": int(attempt or run["run_attempt"]), "commit": run["head_sha"], "created": run.get("created_at"),
            "ledger": None if ledger_path is None else str(ledger_path), "reason": reason, "run": run["id"],
            "status": status}


def trusted_run(run):
    """Whether a run's ledger may be a candidate: a push run, whose commit is a commit of its branch and whose code is
    the branch's own. A pull request run's ledger is of its merge checkout, never an ancestor, and its code is the pull
    request's."""
    return run.get("event") == "push"


def attempt_candidate(github, run, attempt, entries):
    """One attempt's candidate from its ci-record-<attempt> artifact."""
    base = candidate(run, None, attempt=attempt)
    name = f"ci-record-{attempt}"
    found = [entry for entry in entries if entry.get("name") == name]
    if not found:
        return dict(base, status=NO_RECORD, reason=f"GitHub lists no {name} artifact")
    if any(entry.get("expired") for entry in found):
        return dict(base, status=LOST, reason=f"{name} has expired")
    folder = github.download(run["id"], name)
    if folder is None:
        return dict(base, status=LOST, reason=f"{name} could not be downloaded")
    record = ci_record.read_json(folder, "ci-record.json")
    own = record.get("run") if isinstance(record, dict) else None
    if not isinstance(own, dict) or (own.get("id"), own.get("attempt")) != (run["id"], attempt):
        return dict(base, status=LOST, reason=f"{name} holds no ci-record.json for run {run['id']} attempt {attempt}")
    if record.get("ledger") is None:
        return dict(base, status=NO_LEDGER, reason="its record lists no ledger")
    path = Path(folder) / "results" / LEDGER
    if record.get("ledger") != LEDGER or not path.is_file():
        return dict(base, status=LOST, reason=f"its record lists {record.get('ledger')!r}, which {name} does not hold")
    return candidate(run, READABLE, path, attempt=attempt)


def list_candidates(github, branch, head, current, is_ancestor):
    """The candidates file: the branch's completed push runs, newest first, every attempt of each, until the first
    readable ledger whose commit is an ancestor of HEAD."""
    runs = github.runs(branch)
    if runs is None:
        raise Refused(f"GitHub did not list the push runs of {branch}")
    found = []
    for run in sorted(runs, key=lambda r: r["id"], reverse=True):
        if not trusted_run(run) or run.get("head_branch") != branch:
            continue
        entries = github.artifact_entries(run["id"])
        if entries is None:
            found += [candidate(run, LOST, reason="GitHub did not list the run's artifacts", attempt=n)
                      for n in range(int(run.get("run_attempt") or 1), 0, -1)]
            continue
        stop = False
        for attempt in range(int(run.get("run_attempt") or 1), 0, -1):
            if (run["id"], attempt) == current:
                continue
            candidate = attempt_candidate(github, run, attempt, entries)
            found.append(candidate)
            stop = stop or (candidate["status"] == READABLE and is_ancestor(candidate["commit"], head) is True)
        if stop:
            break
    return {"branch": branch, "head": head, "runs": found, "schema": SCHEMA, "source": GITHUB}


# --- the command line ---------------------------------------------------------------------------------------------------

def main(argv=None, github=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    listing = commands.add_parser("candidates", help="list the ledgers of earlier push runs on the branch")
    listing.add_argument("--repository", required=True, help="the GitHub repository, owner/name")
    listing.add_argument("--branch", required=True)
    listing.add_argument("--head", required=True, help="this build's commit")
    listing.add_argument("--run", required=True, type=int)
    listing.add_argument("--attempt", required=True, type=int)
    listing.add_argument("--work", help="where the ci-record artifacts are downloaded (default: a new folder)")
    writing = commands.add_parser("build", help="write test-ledger.json for this build")
    writing.add_argument("--ci-record", required=True, help="this build's ci-record.json (its run and source parts)")
    writing.add_argument("--candidates", required=True, action="append",
                         help="a candidates file: GitHub's (candidates) or the archive's (eng/release-archive.py ledgers)")
    writing.add_argument("--catalog", nargs=2, action="append", default=[], metavar=("RID", "FILE"),
                         help="a C# test assembly's catalog on a target")
    writing.add_argument("--rust-list", nargs=2, action="append", default=[], metavar=("RID", "FILE"),
                         help="a target's cargo nextest list JSON")
    writing.add_argument("--rust-monikers", help="eng/rust-test-monikers.py's output")
    writing.add_argument("--results", action="append", default=[], help="a tests-<rid>.json or rust-tests-<rid>.json")
    writing.add_argument("--recovered", action="store_true", help="the gap was recovered once; assign no date over one")
    for command in (listing, writing):
        command.add_argument("--out", required=True)
        command.add_argument("--git", default=str(ROOT), help="the checkout whose history decides ancestry")
    args = parser.parse_args(argv)
    try:
        if args.command == "candidates":
            work = args.work or tempfile.mkdtemp(prefix="ledger-candidates-")
            document = list_candidates(github or GitHub(args.repository, work), args.branch, args.head,
                                       (args.run, args.attempt), ancestry(args.git))
            problems = []
        else:
            document, problems = build(args)
    except Gap as gap:
        for line in gap.lines:
            print(f"GAP {line}", file=sys.stderr)
        print("::error::test-ledger: the history has a gap; recover it once, then run again with --recovered",
              file=sys.stderr)
        return 3
    except Refused as error:
        print(f"::error::test-ledger: {error}", file=sys.stderr)
        return 2
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    coverage_record.write(args.out, document)
    for line in problems:
        print(f"::error::test-ledger: {line}", file=sys.stderr)
    print(f"test-ledger: wrote {args.out}" + (f": {len(document['tests'])} methods, history {document['history']}"
                                              if args.command == "build" else f": {len(document['runs'])} candidates"),
          file=sys.stderr)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
