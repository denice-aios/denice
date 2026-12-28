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

  The candidates and the history are listed by Prepare, eng/ledger-history.py history (and fetch), which this file
  imports for the nearest ancestor and the gaps: that logic exists only there.

  build --ci-record <file> --candidates <file> [--candidates <file>]... --out <test-ledger.json> [--catalog <rid> <file>]...
        [--rust-list <rid> <file>]... [--rust-monikers <file>] [--results <file>]... [--artifacts <folder> [--discover]]
        [--recovered] [--gaps <file>] [--git <checkout>] [--plan-units <JSON> --plan-hardware <JSON>]
        [--work-check | --work-record <work.json>]
      Writes test-ledger.json for this build from its catalogs (each C# test assembly's `test-catalog` JSON per target,
      tests/Denice.TestHelpers/TestCatalog.cs; each target's `cargo nextest list --message-format json`; the Checks doc
      lines eng/rust-test-monikers.py reads), its results (tests-<rid>.json, eng/test-results.py; rust-tests-<rid>.json,
      eng/rust-test-results.py), the candidates (GitHub's, after a gap the archive's, from eng/release-archive.py
      ledgers, and the ledger job's one reread of an attempt Prepare found in progress: eng/ledger-history.py reread),
      and the source facts of its ci-record.json (eng/ci-record.py, whole or --parts run,source): commit
      (source.checkout), date (run.created: when the CI run was created, never the commit's date), run (run.id),
      attempt (run.attempt), pr (source.pr) and work (source.work).
      With --discover, the catalogs, results, Rust test lists and monikers report are read from --artifacts, the folder
      the ledger job downloads every evidence artifact into, one folder each (discover): each C# catalog at
      test-catalogs/<rid>/*.json; each tests-*.json and rust-tests-*.json (never a GPU hardware run's: those come from
      the plan, --plan-units and --plan-hardware, hardware_results); each Rust gate leg's
      test lists, evidence-rust-<rid>-<attempt>/<pass>.nextest-list.json (win-arm64 has two: msvc and rust-lld), under
      the target its folder names; and the monikers report every leg made from the same Rust sources,
      evidence-rust-<rid>-<attempt>/rust-monikers.json, which must be one file in all of them. Of each leg's
      evidence-rust-<rid>-<attempt> folders only the newest up to this run's attempt is read (attempts_read).

      With --plan-units and --plan-hardware (the plan job's outputs) it also reads the GPU hardware runs' results the
      plan names (hardware_results): a GPU unit run here, its own upload; a reused one, its proof's pinned artifact as
      .github/actions/ci-proof-read read it in place. And it requires, under --artifacts, each `ledger: true` artifact
      (.github/ci-units.yml) of every unit the plan ran here or reused, with its test list or catalogs and its results
      (missing_ledger_inputs): one missing is a problem, and the ledger then removes no method, since a method no
      catalog read lists may be on the missing leg. A missing input never removes a method.

      With --work-check it reads this run's work-check record (work.json in the newest work-check-<n> artifact up to
      this attempt, the run and attempt its ci-record.json names, GITHUB_REPOSITORY's) through eng/ci-record.py's own
      artifact reads; --work-record gives that file directly. Every target's C# catalog [Checks] moniker must be a
      requirement name an issue holds and not a retired one (workitem.test_moniker_problems over the record's
      requirement_names, workitem.owner_from_record): an unknown or retired one is a problem naming its project, method
      and targets. Catalogs that list a moniker with no record, or a record without requirement_names, are a problem
      too: the monikers are never taken as checked. A record given that is not the shape eng/work/validate.py
      write_record writes (an object whose finishing is a list, whose enforced is true or false and whose
      requirement_names is the names' map; JSON null is none of these) is a problem: nothing is checked, and
      linked-checks.json says not checked (work_record_problem).
      Each Feature the record says the change finishes (`finishing`) needs a linked check, a C# [Checks] or Rust
      /// Checks: moniker of a test this build lists, for every active requirement of its approved text except those its
      approved exception names exactly in its verified evidence (linked_check_problems, step 8 of the merge check); before
      enforcement starts, a note only. Whenever it writes the ledger it also writes linked-checks.json beside --out
      (LINKED_CHECKS): those problems and notes, or null problems when it read no work-check record; a build that
      writes no ledger leaves none.

  linked-status --folder <folder> --ledger-result <result>
      The gate's summary lines (stdout) and annotations (stderr) for step 8's linked checks, read from the
      linked-checks.json in the ledger job's test-ledger artifact downloaded into <folder>, never by running the check
      again (linked_status): each problem beside the run's other failures, each note, or why there is no result (the
      ledger job skipped, wrote no ledger or its artifact was not downloaded; no work-check record read). Exit 0: the
      gate's verdict stays the ledger job's result.

The ancestor. A candidate is verified when its ledger can be read, names the run, attempt and commit the candidate
names, and git says its commit is an ancestor of this build's commit (git merge-base --is-ancestor, through
eng/check-recording.py `contains`). A commit that is not an ancestor is refused however new it is. The nearest is the
verified candidate whose commit every other verified commit is an ancestor of, the newest attempt on that commit; when
two verified commits are on different lines of history, there is no nearest.

The gap. The history has a gap when a ledger that was written cannot be read (its ci-record artifact expired, was not
downloaded, or names a ledger that is missing or wrong) on a commit between the nearest ancestor and this build, when
there is no nearest though such a lost ledger exists, when two verified ancestors leave no nearest, when a shallow
clone cannot say whether a candidate is an ancestor, or when an ancestor's push run between the nearest ancestor and
this build had not finished when Prepare listed the history (queued or running) or was cancelled before it left a
ledger, unless GitHub's complete jobs listing for that attempt shows no job with a step or a runner (it never started:
the same as no run there; a read failure or a partial listing keeps the gap): that commit had no build this ledger can
date from, never "no build ran", and never this build's date. A
verified ledger that records an unresolved gap ("history" "history-gap") is never the nearest ancestor: it is no
evidence that the history before it was complete. Between the nearest ancestor and this build it is a gap naming its run
and attempt, and only a successful rerun of that build replaces it; a rerun of that build itself is not stopped by it.
A lost ledger older than the nearest ancestor is no gap: the nearest ancestor's ledger carries everything before it. Without --recovered, a gap writes no file and exits 3, each
missing piece on its own machine-readable GAP line (gap_line), and with --gaps also in a gaps file:
  GAP attempt run=<id> attempt=<n> commit=<sha> :: ...   an attempt GitHub lists whose ledger cannot be read
  GAP commits count=<n> nearest=<sha> :: ...             ancestors that hold this script and that GitHub lists no run for
  GAP history :: ...                                     what only a deeper fetch of the history can settle
  GAP unfinished run=<id> number=<n> attempt=<n> status=<status> conclusion=<conclusion> commit=<sha> :: ...
                                                         an ancestor's attempt still queued or running, or cancelled
                                                         before it left a ledger and not shown never to have
                                                         started: nothing recovers it now
  GAP incomplete run=<id> attempt=<n> commit=<sha> :: ...  an ancestor's ledger that records an unresolved gap: a
                                                         successful rerun of that build is required
CI recovers it once, narrowly, in Prepare: it fetches the history the clone lacks, and eng/ledger-history.py fetch
fetches only the attempts the gaps name (each one's runs/<run>/<attempt>/ folder), then build runs with --recovered and
the archive's candidates. A gap of commits is not fetched (the commit index is PENDING approval and off): it stays.
An unfinished gap is not fetched or waited for (no wait, retry or archive read is approved): it stays, and a later
build that lists the history after that run has finished reads its ledger.
An archived copy of a lost attempt's ledger that verifies closes that piece of the gap. With --recovered, a gap that remains assigns no date:
each method new since the nearest ancestor (every method, with none) gets introduced null with introduced-unknown
"history-gap", and the file is written so the results can be read, with exit 1.

existing-working-history, from git and GitHub alone; the archive is not needed to decide it. A run whose commit does not
hold this script (git ls-tree <sha> -- eng/test-ledger.py) never wrote a ledger. With no verified ancestor, the build is
the first to keep a ledger when every listed ancestor run's commit predates the script and so does every first-parent
ancestor of this build that no candidate names: the history of the work already merged is left as it is, so every
method gets introduced null with introduced-unknown "existing-working-history" and no first-run, never this build's
date. A listed ancestor run whose commit holds the script but whose ledger cannot be read (lost, or no record or no
ledger in its record) is a gap of its attempt; an earlier attempt of this same commit is not. A first-parent ancestor
since the nearest that holds the script and that no candidate names is a gap of commits only when it is older than the
oldest push run GitHub still lists; at or after it, GitHub's listing is complete, so no build ran there. A commit the clone does not hold is a gap, never "no script".

Exit 0 when the ledger is written; 1 when it is written with a problem (a gap that remains, a RenamedFrom that matches
no former test or more than one, a rejected Rust RenamedFrom line, a project whose catalog is missing, a test leg's
evidence the plan requires that is missing, a Rust test whose monikers are unavailable, a C# moniker no issue holds or
a retired one, C# monikers left unchecked, a linked-check problem); 2 when an input cannot be read (no file); 3 when the history has a gap to recover first (no
file).
"""
import argparse
import importlib
import importlib.util
import json
import os
from pathlib import Path
import re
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


# The results' outcomes and their order (eng/test-results.py), the nextest list reader (eng/rust-test-results.py) and
# the run record's part names (eng/ci-record.py).
test_results = _load("test_results", "test-results.py")
rust_test_results = _load("rust_test_results", "rust-test-results.py")
ci_record = _load("ci_record", "ci-record.py")
# The requirement names' owner map and the moniker check work-check uses (eng/work/workitem.py, as the record imports it).
workitem = ci_record.validate.workitem
Refused = test_results.Refused

# The history this file shares with Prepare (eng/ledger-history.py): the candidates, the nearest ancestor, the gaps.
history = _load("ledger_history", "ledger-history.py")
SCHEMA, LEDGER, TOOL, COMMIT = history.SCHEMA, history.LEDGER, history.TOOL, history.COMMIT
UNAVAILABLE = ci_record.UNAVAILABLE
# The outcomes that say the runner ran the method; skipped, not-run and unavailable say it did not.
RAN = ("passed", "failed", "passed-on-retry")
# Why a method has no introduction (introduced is null).
EXISTING, GAP = history.EXISTING, history.GAP
UNRESOLVED = "rename-unresolved"
READABLE, NO_LEDGER, NO_RECORD, LOST = history.READABLE, history.NO_LEDGER, history.NO_RECORD, history.LOST
# Why an attempt gave its commit no build (a candidate's "unfinished").
RUNNING, CANCELLED, UNRECORDED = history.RUNNING, history.CANCELLED, history.UNRECORDED
GITHUB, ARCHIVE = history.GITHUB, history.ARCHIVE
GAP_ATTEMPT, GAP_COMMITS, GAP_HISTORY, GAP_UNFINISHED, GAP_INCOMPLETE, WALK_CAP = (
    history.GAP_ATTEMPT, history.GAP_COMMITS, history.GAP_HISTORY, history.GAP_UNFINISHED, history.GAP_INCOMPLETE,
    history.WALK_CAP)
gap, gap_line, read_gaps, read_json = history.gap, history.gap_line, history.read_gaps, history.read_json
git_answer, tool_check, ancestry, first_parent_walk = (history.git_answer, history.tool_check, history.ancestry,
                                                       history.first_parent_walk)
shape_problems, choose, read_candidates = history.shape_problems, history.choose, history.read_candidates

# The ledger's format, schema 1. PROVISIONAL where the spec does not fix it: the spec fixes introduced's and first-run's
# fields and the words removed and RenamedFrom; the outer shape, "schema", "tests", "project" and "method" follow
# tests-<rid>.json and the website's reader (src/Denice.Web/Records/Model/Ci/TestLedger.cs).
#   {"ancestor": {"attempt", "commit", "run"} | null,   the ledger compared with
#    "commit": this build's commit, "date": its run's creation time (run.created), never the commit's date,
#    "run": {"attempt", "id"},
#    "gaps": [sentences],                                 each piece of history still missing after recovery
#    "history": "ancestor" | "existing-working-history" | "history-gap",
#    "refused": [{"attempt", "commit", "reason", "run"}],  each candidate not taken, and why
#    "schema": 1,
#    "tests": [ one per method, sorted by project then method:
#      {"cases": [case ids under the method, from the results, sorted],
#       "first-run": {"attempt", "outcome", "run", "targets": {rid: outcome}} | null,
#       "introduced": {"attempt", "commit", "date", "pr", "run", "work"} | null, the build that first listed it: date
#                     is that build's run.created (when the CI run was created), never the commit's own date, which
#                     the spec does not ask for; work is source.work's lines, or only the one issue's lines that
#                     hold every moniker of a new test (work_of),
#       "introduced-unknown": null | "existing-working-history" | "history-gap" | "rename-unresolved",
#       "kind": "fact" | "theory" | "test", "language": "csharp" | "rust",
#       "method": the class's full name and the method (C#), the full test path (Rust),
#       "monikers": [sorted], "previous-names": [each earlier name as its RenamedFrom marker wrote it, each name once
#                     at its last use, oldest first, never the test's current name (PROVISIONAL until DeniceCloud
#                     approves: A to B to A gives A ["B"], A to B to C gives C ["A", "B"]; previous_names); a Rust
#                     name from another binary is fully qualified, <crate name>::<path>],
#       "project": the test assembly (C#), the nextest binary id (Rust: crate, crate::test, crate::bin/name),
#       "removed": null | {"attempt", "commit", "date", "pr", "run", "work"} | "unavailable", the build that no
#                  longer listed it, its date that build's run.created,
#       "renamed-from": the C# catalog's RenamedFrom or the Rust test's /// RenamedFrom: line, or null; "unavailable"
#                       for a Rust test whose RenamedFrom lines eng/rust-test-monikers.py rejected,
#       "targets": [the targets whose catalog lists it, sorted; empty once removed]}]}
# A removed method stays in the ledger with its history; "unavailable" is a removal inside a gap, whose build is unknown.


class Gap(Exception):
    """The history has a gap to recover before any date is assigned: each piece a gap (gap())."""

    def __init__(self, pieces, head=None):
        super().__init__("; ".join(piece["text"] for piece in pieces))
        self.pieces, self.head = pieces, head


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


def attempts_read(folder, attempt):
    """{entry: the attempt that uploaded it, or None}: the entries of `folder` (the downloaded artifacts, one folder
    each) that attempt `attempt` reads (eng/ci-record.py entries_read: of an artifact each attempt uploads as
    <name>-<attempt>, the newest up to this attempt). Refused when the run record names no attempt."""
    if type(attempt) is not int:
        raise Refused(f"the run record names no attempt ({attempt!r}), so this attempt's artifacts under {folder} cannot "
                      "be told from another attempt's")
    return ci_record.entries_read([path.name for path in Path(folder).iterdir()], attempt)


def this_attempts_inputs(args, facts_):
    """(catalogs, results, rust lists, monikers report, uploaded): the --catalog, --results, --rust-list and
    --rust-monikers inputs this attempt reads, and {artifact folder: origin} for each one an earlier attempt of this run
    uploaded. Each attempt uploads a leg's evidence as <name>-<attempt> (`attempt: true`, .github/ci-units.yml) and the
    job downloads every attempt's: an input in a folder under --artifacts that attempts_read does not select (an earlier
    upload of a leg rerun since, or a later attempt's) is left out (a monikers report left out is None), and a kept
    <name>-<n> without origin.json is attempt n's of this run (results). A file outside --artifacts (a catalog given on
    its own) is kept."""
    folder = Path(args.artifacts) if args.artifacts else None
    if folder is None or not folder.is_dir():
        return args.catalog, args.results, args.rust_list, args.rust_monikers, {}
    read = attempts_read(folder, facts_["attempt"])

    def kept(path):
        try:
            return history.artifact_root(folder, path).name in read
        except history.Refused:
            return True
    uploaded = {name: history.origin(facts_["run"], n, facts_["commit"]) for name, n in read.items()
                if n is not None and n != facts_["attempt"]}
    monikers_ = args.rust_monikers if args.rust_monikers is None or kept(args.rust_monikers) else None
    return ([c for c in args.catalog if kept(c[1])], [path for path in args.results if kept(path)],
            [listed for listed in args.rust_list if kept(listed[1])], monikers_, uploaded)


def results(paths, artifacts=None, uploaded=None):
    """{(project, method): {"cases": set, "runs": [(rid, outcome, origin)]}} from the targets' result files: each test
    run of a method, from its entry's runs (tests-<rid>.json and rust-tests-<rid>.json both hold one entry per method
    with each run under it, eng/test-results.py entries). Each file sits in an artifact downloaded into `artifacts`
    (the .NET results under evidence/ in it). An artifact restored from the run that produced it (a proven leg:
    .github/actions/ci-proof-restore) has origin.json at its root (ledger-history artifact_origin, as the release record
    reads it): a test that file says ran in its own run (origin null) ran in that origin's run and attempt, never in
    this build's (test-origin). Without one, an artifact `uploaded` names ({folder: origin}, this_attempts_inputs) is
    an earlier attempt's of this run, and its tests ran in that attempt. A test's own origin, from a project reused
    there, stays."""
    if paths and artifacts is None:
        raise Refused("--results needs --artifacts, the folder the artifacts were downloaded into: a restored result's "
                      "origin.json is at its artifact's root")
    found = {}
    for path in paths:
        document = read_json(path, "a test results file")
        restored = (history.artifact_origin(artifacts, path)
                    or (uploaded or {}).get(history.artifact_root(artifacts, path).name))
        try:
            rid = document["target"]
            for test in document["tests"]:
                entry = found.setdefault((test["project"], test["method"]), {"cases": set(), "runs": []})
                for run in test["runs"].values():
                    entry["runs"].append((rid, run["outcome"], run["origin"] or restored))
                    entry["cases"].update(case["id"] for case in run["cases"])
        except (KeyError, TypeError, AttributeError) as error:
            raise Refused(f"{path} is not a tests-<rid>.json or rust-tests-<rid>.json file: {error!r}") from error
    return found


# The ledger job's layout (ci.yml, the ledger job): every evidence artifact downloaded into a folder of its own. A Rust gate
# leg's artifact is evidence-rust-<rid>-<attempt> (eng/rust-checks.sh writes its files at the artifact's root), named as
# the run record reads it (eng/ci-record.py RUST_ARTIFACT).
RUST_ARTIFACT = ci_record.RUST_ARTIFACT
# The GPU hardware runs' results are never found by name: build reads the ones the plan names (hardware_results).
RESULT_NAMES = (re.compile(r"tests-.+\.json"), re.compile(r"rust-tests-.+\.json"))
MONIKERS_REPORT = "rust-monikers.json"


def discover(artifacts, attempt):
    """What the ledger reads from the folder the ledger job downloads every evidence artifact into, one folder each:
    {"catalog": [(rid, file)], "results": [file], "rust_list": [(rid, file)], "rust_monikers": file or None}, each list
    sorted by path. A Rust gate leg's lists (one per pass) are under the target its folder names; each attempt uploads a
    leg's evidence as evidence-rust-<rid>-<attempt>, and only the newest up to `attempt` is read (attempts_read). Every
    leg made its monikers report from the same Rust sources (each leg's proof is keyed on that tree), so the reports must
    be one file: two that differ are refused, and so are test lists with no report, whose tests' requirements would be
    unknown. The catalogs and results of every folder are given; build leaves out another attempt's
    (this_attempts_inputs)."""
    root = Path(artifacts)
    if not root.is_dir():
        raise Refused(f"{artifacts} is not the folder the artifacts were downloaded into")
    read = attempts_read(root, attempt)
    files = sorted(path for path in root.rglob("*.json") if path.is_file())
    catalogs = [(path.parent.name, path) for path in files if path.parent.parent.name == "test-catalogs"]
    results_ = [path for path in files if any(pattern.fullmatch(path.name) for pattern in RESULT_NAMES)]
    rust_lists, reports = [], []
    for folder in sorted(path for path in root.iterdir()
                         if path.is_dir() and path.name.startswith("evidence-rust-") and path.name in read):
        leg = RUST_ARTIFACT.fullmatch(folder.name)
        lists = sorted(folder.glob("*.nextest-list.json"))
        if lists and leg is None:
            raise Refused(f"{folder} holds test lists but names no target and attempt (evidence-rust-<rid>-<attempt>)")
        rust_lists += [(leg["rid"], path) for path in lists]
        if (folder / MONIKERS_REPORT).is_file():
            reports.append(folder / MONIKERS_REPORT)
    if any(report.read_bytes() != reports[0].read_bytes() for report in reports[1:]):
        raise Refused("the Rust gate legs' monikers reports differ (" + ", ".join(str(r) for r in reports) + "), so their "
                      "tests were read from different sources")
    if rust_lists and not reports:
        raise Refused("a Rust gate leg uploaded test lists but no rust-monikers.json, so its tests' requirements are "
                      "unknown")
    return {"catalog": catalogs, "results": results_, "rust_list": rust_lists,
            "rust_monikers": reports[0] if reports else None}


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

# --- the ledger ---------------------------------------------------------------------------------------------------------

def introduction(facts_, monikers=()):
    """The build's facts as a method's introduction or removal. For a new method, the work narrows to the work lines of
    one issue when its monikers all appear in that issue's line and in no other issue's (work_of)."""
    found = {key: facts_[key] for key in ("attempt", "commit", "date", "pr", "run", "work")}
    found["work"] = work_of(facts_["work"], monikers)
    return found


def work_of(work, monikers):
    """The work lines a new test was added for: every line (source.work as it is) unless the test names monikers and
    every one of them is among the requirements of the lines of exactly one issue, which are then the only lines kept.
    A test with no monikers, or whose monikers span issues, name one no line lists, or fit two issues' lines, keeps the
    full list: the build's work is never narrowed by a guess. The type stays a list of work lines."""
    if not monikers or not isinstance(work, list):
        return work
    wanted = set(monikers)
    fitting = [line for line in work if isinstance(line, dict) and wanted <= set(line.get("requirements") or ())]
    issues = {line.get("issue") for line in fitting}
    return fitting if len(issues) == 1 else work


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


def previous_names(former, renamed_from, project, method, language):
    """The renamed test's previous-names (PROVISIONAL rule, until DeniceCloud approves it): the former entry's earlier
    names and then the name it is renamed from (as its marker writes it), each name once, at its last use, oldest first,
    and never the test's own current name (a Rust name also counts as the current one when it is the current path
    qualified with its own binary's crate name). A to B to A gives A ["B"]; A to B to C gives C ["A", "B"]."""
    own = {method} | ({f"{crate_name(project)}::{method}"} if language == "rust" and crate_name(project) else set())
    names = [name for name in list(former.get("previous-names") or []) + [renamed_from] if name not in own]
    return [name for i, name in enumerate(names) if name not in names[i + 1:]]


def rename_scope(project, language):
    """Where a test's previous name is looked up in its plain form: a C# test's among every former C# test (RenamedFrom
    names a class and method, not a project); a Rust test's within its own test binary (the old path is a path within
    the binary)."""
    return ("rust", project) if language == "rust" else ("csharp",)


def crate_name(binary):
    """The Rust crate name a fully qualified RenamedFrom path starts with, from nextest's binary id: the package name
    with - as _ for its library (denice-core: denice_core), the [[bin]] name for a binary (denice-entry::bin/denice-entry:
    denice-entry), the file stem for an integration test (denice-entry::real_entry: real_entry). None for any other
    target (an example or a bench)."""
    package, separator, target = binary.partition("::")
    if not separator:
        return package.replace("-", "_")
    if target.startswith("bin/"):
        return target[len("bin/"):]
    return None if "/" in target else target


def renames(present, ancestor_tests, problems, gap=False):
    """{(project, method): the ancestor entry's key it was renamed from, or None when the reference fails} for each
    method new since the ancestor that names RenamedFrom, C# and Rust alike: the name must match exactly one former test,
    which this build no longer has and no other method claims ("the previous name must match exactly one former test, a
    wrong or ambiguous reference is rejected"). Its plain form is looked up in its scope (rename_scope); a Rust name may
    also be fully qualified, <crate name>::<path within that binary> (crate_name), to name a test of another binary: a
    crate name two former binaries share, or a name whose qualified and plain forms both match, is ambiguous. A method
    the ancestor already has keeps its history whatever marker it still carries ("the marker may stay on later builds
    without changing the history")."""
    by_name, crates = {}, {}
    for (project, method), old in ancestor_tests.items():
        if old["removed"] is None:
            by_name.setdefault((rename_scope(project, old.get("language")), method), []).append((project, method))
            if old.get("language") == "rust" and crate_name(project) is not None:
                crates.setdefault(crate_name(project), set()).add(project)
    claimed, found = {}, {}
    for key, method in sorted(present.items()):
        name, old = method["renamed-from"], ancestor_tests.get(key)
        if name is None or (old is not None and old["removed"] is None):
            continue
        what = f"{key[0]} {key[1]} names RenamedFrom {name!r}"
        if name == UNAVAILABLE:
            problems.append(f"{key[0]} {key[1]} has a RenamedFrom line the monikers report rejected, so its previous name "
                            "is unknown")
            found[key] = None
            continue
        matches = by_name.get((rename_scope(key[0], method["language"]), name), [])
        crate, qualified, rest = name.partition("::")
        binaries = sorted(crates.get(crate, ())) if method["language"] == "rust" and qualified else []
        problem = None
        if len(binaries) > 1:
            problem = f"{what}, whose crate name {crate} names {len(binaries)} former test binaries ({', '.join(binaries)})"
        elif binaries:
            elsewhere = by_name.get((("rust", binaries[0]), rest), [])
            if matches and elsewhere:
                problem = (f"{what}, which matches a former test as a path within {key[0]} and another as a path within "
                           f"{binaries[0]}")
            matches = matches + elsewhere
        if problem is None and any(match in present for match in matches):
            problem = f"{what}, which this build still has"
        if problem is None and not matches and gap:
            found[key] = None  # the former name may have lived inside the gap: no date, and the gap is the problem
            continue
        if problem is None and len(matches) != 1:
            problem = f"{what}, which matches {len(matches)} former tests, not exactly one"
        if problem is not None:
            problems.append(problem)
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
    code, output = git_answer(git, "ls-files", "--", "*.csproj")
    if code != 0:
        raise Refused(f"git cannot list the projects in {git}")
    return {Path(line).stem for line in output.splitlines()}


def removable(project, language, present, catalogs_given, projects):
    """Whether a method of the project that no catalog lists is removed: for Rust, a test list was read; for C#, the
    project's catalog was read, or the project is gone from the checkout. A missing catalog never removes a method."""
    if language == "rust":
        return catalogs_given["rust"]
    return any(p == project for p, _ in present) or project not in projects()


def ledger(facts_, present, outcomes, nearest, gaps, refused, catalogs_given, git, recovered, incomplete=False):
    """(document, problems). `incomplete`: an input this build requires is missing (missing_ledger_inputs), so no method
    is removed: a method no catalog read lists may be on the missing one."""
    problems = []
    if gaps and not recovered:
        raise Gap(gaps, facts_["commit"])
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
                current["previous-names"] = previous_names(former, found["renamed-from"], *key, found["language"])
        elif history == "ancestor":
            current = entry(*key, found, result, {"introduced": introduction(facts_, sorted(found["monikers"]))})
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
            if incomplete:
                problems.append(f"an input this build requires is missing, so {key[1]} of {key[0]} is neither present "
                                "nor removed; kept as the ancestor has it")
            elif not removable(key[0], old.get("language"), present, catalogs_given, projects):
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
        problems += [f"gap after recovery: {piece['text']}" for piece in gaps]
    near = nearest["candidate"] if nearest else None
    document = {
        "ancestor": {"attempt": near["attempt"], "commit": near["commit"], "run": near["run"]} if near else None,
        "commit": facts_["commit"],
        "date": facts_["date"],
        "gaps": [piece["text"] for piece in gaps] if recovered else [],
        "history": history,
        "refused": refused,
        "run": {"attempt": facts_["attempt"], "id": facts_["run"]},
        "schema": SCHEMA,
        "tests": tests,
    }
    return document, problems


def read_work_check(facts_, github):
    """This run's work-check record (work.json in the newest work-check-<n> artifact up to this attempt), read as
    eng/ci-record.py reads it (artifact_json, newest_attempt), or UNAVAILABLE."""
    names = github.artifacts(facts_["run"])
    return ci_record.artifact_json(github, facts_["run"], names,
                                   ci_record.newest_attempt(names or (), "work-check", facts_["attempt"]), "work.json")


def work_record_problem(work):
    """Why `work`, a work-check record that was given and read, is not the record eng/work/validate.py write_record
    writes, or None when it is: a JSON object whose `finishing` is a list of Feature entries (linked_check_entry, each an
    object), whose `enforced` is true or false and whose `requirement_names` is the owner map (workitem.owner_record,
    an object). Anything else, JSON null included, is never read as "nothing finishing"."""
    if not isinstance(work, dict):
        return f"is {'null' if work is None else type(work).__name__}, not a work-check record"
    wrong = [what for what, fits in (
        ("finishing is not a list of Feature entries",
         isinstance(work.get("finishing"), list) and all(isinstance(item, dict) for item in work["finishing"])),
        ("enforced is not true or false", isinstance(work.get("enforced"), bool)),
        ("requirement_names is not the requirement names' map", isinstance(work.get("requirement_names"), dict)))
        if not fits]
    return "; ".join(wrong) or None


def moniker_problems(catalogs, work):
    """The problems with the requirement names every target's C# catalog says its tests check: each must be a name the
    issues hold, not a retired one, by work-check's record (`work`, its requirement_names; None when no record was
    given), through workitem.test_moniker_problems; each problem names the test's project, method and targets."""
    cited = {}
    for rid, path in catalogs:
        assembly, tests = read_catalog(path)
        for test in tests:
            for name in test["monikers"]:
                cited.setdefault((assembly, test["method"], name), set()).add(rid)
    if not cited:
        return []
    if work is None:
        return ["the C# catalogs name requirement monikers, but no work-check record was given (--work-check or "
                "--work-record), so they were not checked"]
    try:
        owner = workitem.owner_from_record(work["requirement_names"])
    except (KeyError, TypeError, AttributeError) as error:
        return [f"the work-check record has no readable requirement_names ({error!r}), so the C# catalogs' monikers were "
                "not checked"]
    return workitem.test_moniker_problems(owner, [
        (f"C# test {method} (project {project}, targets {', '.join(sorted(targets))})", name)
        for (project, method, name), targets in sorted(cited.items())])


def linked_check_problems(present, work, sources):
    """(problems, notes): step 8's linked checks (docs/feature-release-tracking-spec.html 8.1: "a Feature pull request
    that completes a Feature fails step 8 of the merge check if a requirement has no linked check and no approved
    alternative evidence"). For each Feature work-check's record says the change finishes (`work`'s finishing,
    eng/work/validate.py linked_check_entry), every active requirement id of its approved public text must be a moniker
    of a test this build lists (`present`, methods: the C# catalogs' [Checks] and the Rust tests' /// Checks: lines),
    except the ids the entry lists as `exempt`: those the Feature's approved exception names exactly in its evidence,
    with that evidence verified. A demonstration exception exempts nothing by default (DeniceCloud's ruling: "Approved
    alternative evidence exempts only the exact requirements explicitly identified and covered by the approved
    evidence, never all by default. A demonstration exception does not waive required tests."). A Feature with no
    approved text, or a build without every source (`sources`: whether C# catalogs, a Rust test list and the Rust
    monikers report were given), cannot be checked and is a problem too, never a pass. Before enforcement starts (the
    record's enforced is false) each problem is a note only, as work-check reports it."""
    finishing = work.get("finishing") if isinstance(work, dict) else None
    if not finishing:
        return [], []
    linked = {name for entry in present.values() for name in entry["monikers"]}
    found = []
    for item in finishing:
        n, pr = item.get("feature"), item.get("pr")
        change = f"PR #{pr}" if pr else "this change"
        if not isinstance(item.get("requirements"), list):
            found.append(f"#{n}: {change} completes the Feature, but it has no approved public text, so its requirements' "
                         "linked checks cannot be checked")
            continue
        if not all(sources.values()):
            missing = ", ".join(name for name, given in sources.items() if not given)
            found.append(f"#{n}: {change} completes the Feature, but this build has no {missing}, so its requirements' "
                         "linked checks cannot be checked")
            continue
        found += [f"#{n}: {change} completes the Feature, but its requirement {name} has no linked check. Add "
                  f"[Checks(\"{name}\")] to the C# test that checks it or \"/// Checks: {name}\" above the Rust test, or "
                  "have the Feature's approved exception name it in its verified alternative evidence"
                  for name in item["requirements"] if name not in linked and name not in (item.get("exempt") or [])]
    if work.get("enforced"):
        return found, []
    return [], [f"REPORT ONLY (enforcement has not started): {line}" for line in found]


# Step 8's linked-check result, written beside test-ledger.json into the ledger job's test-ledger artifact whenever the
# ledger is written (its name and fields approved with the linked-check gate reporting), so the gate lists it with the run's other failures (linked_status)
# without running the check again and without changing the ledger's own format, which the release publishes:
#   {"notes": [each REPORT ONLY line before enforcement starts],
#    "problems": [each linked-check problem, as the ledger job fails on it] | null: no work-check record was read,
#    "schema": 1}
LINKED_CHECKS = "linked-checks.json"


def linked_checks_document(checked):
    """linked-checks.json for `checked`, linked_check_problems' (problems, notes), or None when the build read no
    work-check record (none given, or it could not be read): its problems are then null (not checked), never empty."""
    problems, notes = checked if checked is not None else (None, [])
    return {"notes": notes, "problems": problems, "schema": SCHEMA}


def read_linked_checks(folder):
    """The linked-checks.json the ledger job left in its test-ledger artifact, downloaded into `folder`; None when there
    is no folder or file, or it is not that file's shape."""
    try:
        found = json.loads((Path(folder) / LINKED_CHECKS).read_text(encoding="utf-8"))
    except (OSError, ValueError, TypeError):
        return None
    def lines(value):
        return isinstance(value, list) and all(isinstance(line, str) for line in value)

    if (not isinstance(found, dict) or found.get("schema") != SCHEMA or not lines(found.get("notes"))
            or not (found.get("problems") is None or lines(found["problems"]))):
        return None
    return found


def linked_status(folder, result):
    """(summary lines, annotations): what the gate's summary says of step 8's linked checks, read from the test-ledger
    artifact downloaded into `folder` as the ledger job, whose result was `result`, wrote it (LINKED_CHECKS), never by
    running the check again: each problem a FAIL line and an error annotation, each report-only note a NOTE line. No
    readable file (the ledger job was skipped, stopped before it wrote the ledger, or its artifact was not downloaded)
    and a ledger that read no work-check record are each said, never shown as nothing and never as a pass."""
    lines = ["### Linked checks (step 8 of the merge check, from the ledger job)"]
    found = read_linked_checks(folder)
    if found is None:
        said = (f"the ledger job ({result}) left no readable {LINKED_CHECKS} in its test-ledger artifact, so this run "
                "has no linked-check result (not a pass)")
        return lines + [f"- **NO EVIDENCE**: {said}"], [f"::warning title=Linked checks not reported::{said}"]
    if found["problems"] is None:
        said = (f"the ledger job ({result}) read no work-check record, so no linked check was checked (not a pass); its "
                "log names why")
        return lines + [f"- **NOT CHECKED**: {said}"], [f"::warning title=Linked checks not checked::{said}"]
    lines += [f"- FAIL: {line}" for line in found["problems"]] + [f"- NOTE: {line}" for line in found["notes"]]
    if not found["problems"] and not found["notes"]:
        lines.append("- PASS: no requirement of a Feature this change finishes lacks a linked check")
    return lines, [f"::error title=Linked check::{line}" for line in found["problems"]]


def build(args, github=None):
    """(ledger, problems, linked checks): the ledger, its problems and its linked_checks_document; `github` reads this
    run's artifacts for --work-check (eng/ci-record.py GitHub)."""
    if args.discover:
        if args.artifacts is None or args.catalog or args.results or args.rust_list or args.rust_monikers:
            raise Refused("--discover reads everything from --artifacts: give --artifacts and no --catalog, --results, "
                          "--rust-list or --rust-monikers")
    facts_ = facts(read_json(args.ci_record, "a run record"), args.ci_record)
    if args.discover:
        found = discover(args.artifacts, facts_["attempt"])
        args.catalog, args.results, args.rust_list = found["catalog"], found["results"], found["rust_list"]
        args.rust_monikers = found["rust_monikers"]
    args.catalog, args.results, args.rust_list, args.rust_monikers, uploaded = this_attempts_inputs(args, facts_)
    runs, oldest = read_candidates(args.candidates)
    problems = []
    rust_renames, rename_problems = read_renames(args.rust_monikers)
    problems += rename_problems
    present = methods([tuple(c) for c in args.catalog], [tuple(r) for r in args.rust_list],
                      read_monikers(args.rust_monikers), problems, rust_renames)
    units = read_plan_part(args.plan_units, "--plan-units")
    hardware, hardware_problems = hardware_results(units, read_plan_part(args.plan_hardware, "--plan-hardware"),
                                                   facts_["run"], facts_["attempt"], args.artifacts)
    problems += hardware_problems
    missing = missing_ledger_inputs(units, facts_["attempt"], args.artifacts)
    problems += missing
    work, checked = None, None
    if args.work_record:
        work = read_json(args.work_record, "a work-check record")
    elif args.work_check:
        repository = os.environ.get("GITHUB_REPOSITORY")
        if github is None and not repository:
            raise Refused("--work-check reads this run's artifacts, and GITHUB_REPOSITORY names no repository")
        work = read_work_check(facts_, github or ci_record.GitHub(repository, tempfile.mkdtemp()))
    if work == UNAVAILABLE:
        problems.append(f"run {facts_['run']} attempt {facts_['attempt']}'s work-check record could not be read, so the "
                        "C# catalogs' monikers were not checked")
    elif (args.work_record or args.work_check) and (malformed := work_record_problem(work)) is not None:
        problems.append(f"run {facts_['run']} attempt {facts_['attempt']}'s work-check record {malformed}, so neither the "
                        "C# catalogs' monikers nor the linked checks were checked")
    else:
        problems += moniker_problems([tuple(c) for c in args.catalog], work)
        linked, notes = linked_check_problems(present, work, {"C# test catalog": bool(args.catalog),
                                                              "Rust test list": bool(args.rust_list),
                                                              "Rust monikers report": bool(args.rust_monikers)})
        problems += linked
        for note in notes:
            print(f"NOTE {note}", file=sys.stderr)
        if work is not None:
            checked = linked, notes
    outcomes = results(args.results + hardware, args.artifacts, uploaded)
    nearest, refused, _lost, gaps = choose(runs, facts_["commit"], (facts_["run"], facts_["attempt"]), ancestry(args.git),
                                           tool_check(args.git), first_parent_walk(args.git), oldest)
    document, found = ledger(facts_, present, outcomes, nearest, gaps, refused,
                             {"csharp": bool(args.catalog), "rust": bool(args.rust_list)}, args.git, args.recovered,
                             incomplete=bool(missing))
    return document, problems + found, linked_checks_document(checked)


# --- the candidates -----------------------------------------------------------------------------------------------------

# --- the GPU hardware runs' results -------------------------------------------------------------------------------------

def read_plan_part(text, option):
    """A plan job output given on the command line (JSON), None when not given; Refused when it is not a JSON object."""
    if text is None:
        return None
    try:
        found = json.loads(text)
    except ValueError as error:
        raise Refused(f"{option} is not JSON: {error}") from error
    if not isinstance(found, dict):
        raise Refused(f"{option} is not a JSON object")
    return found


def hardware_results(units, pins, run, attempt, artifacts):
    """(results files, problems): the GPU hardware runs' results this build (run `run`, attempt `attempt`) reads, chosen
    from the plan's units and pins (eng/ci-record.py hardware_sources, the record's same choice), never by a name
    pattern, each from its artifact's own folder under `artifacts`: a GPU unit run here, its newest own upload up to this
    attempt (this build's); a reused one, the artifact the plan pinned from its proof, read in place
    (.github/actions/ci-proof-read). Each is checked as the record checks it (eng/ci-record.py verified_hardware): a
    reused one's origin.json, which the read writes last, once every check passed, must name the proof's origin
    (results then date its tests' first run to that run), and the file must name its target and, in its own run block,
    the run and attempt that made it (the proof's, or this run and its own upload's attempt). Results the plan did
    not pin (a plan from before the pins), that were not uploaded, or that were not read and verified in the job are a
    problem naming the unit (a pin the plan cannot make is no proof: the unit runs here, plan.py): the ledger is written with
    them missing, never with a date taken from elsewhere."""
    if units is None:
        return [], []
    folder = Path(artifacts) if artifacts else None
    names = sorted(path.name for path in folder.iterdir() if path.is_dir()) if folder and folder.is_dir() else []
    paths, problems = [], []
    for source in ci_record.hardware_sources(units, pins, attempt, names):
        where = f"the hardware results of {source.unit} ({source.target})"
        root = folder / source.artifact if folder and source.artifact else None
        if source.unavailable:
            problems.append(f"{where} are unavailable: {source.unavailable}")
        elif root is None or not (root / f"{ci_record.HARDWARE}{source.target}.json").is_file():
            problems.append(f"{where}: {source.artifact} was not downloaded or read")
        elif (verified := ci_record.verified_hardware(root, source, run)) is None:
            problems.append(f"{where}: {source.artifact} was not read and verified as the plan names it (a reused unit's "
                            "origin.json, which .github/actions/ci-proof-read writes only then, must name its proof; the "
                            "file must name its target and the run and attempt that made it)")
        else:
            paths.append(verified[0])
    return paths, problems


# --- the test legs' evidence the plan requires --------------------------------------------------------------------------

def ledger_artifacts(catalog=ROOT / ci_record.probe.CATALOG):
    """{unit id: [artifact name]}: the artifacts each CI unit marks `ledger: true` (.github/ci-units.yml), a test leg's
    test catalogs and results, which its job uploads when it runs here and the restore job when it is reused."""
    return {unit["id"]: [artifact["name"] for artifact in unit.get("artifacts") or [] if artifact.get("ledger")]
            for unit in ci_record.load_yaml(catalog)}


def missing_ledger_inputs(units, attempt, artifacts, catalog=ROOT / ci_record.probe.CATALOG):
    """The problems with the test legs' evidence this build (attempt `attempt`) requires: for every unit the plan
    (`units`, the plan's units output; None when not given) ran here or reused, each artifact it marks `ledger: true`
    must be in its own folder under `artifacts`, the newest up to this attempt of one each attempt uploads as
    <name>-<attempt> (eng/ci-record.py newest_attempt, as discover reads it), and hold its tests' list (a C# leg's
    test-catalogs/<rid>/ catalogs; a Rust gate leg's <pass>.nextest-list.json at its root) and its results file
    (tests-<rid>.json or rust-tests-<rid>.json). One missing is a problem naming the unit and the artifact: the ledger
    then removes no method (ledger, `incomplete`), since a method no catalog read lists may be on the missing leg."""
    if not units:
        return []
    if type(attempt) is not int:
        raise Refused(f"the run record names no attempt ({attempt!r}), so this attempt's test legs' evidence cannot be "
                      "told from another attempt's")
    folder = Path(artifacts) if artifacts else None
    names = sorted(path.name for path in folder.iterdir() if path.is_dir()) if folder and folder.is_dir() else []
    per_attempt = ci_record.attempt_artifacts(catalog)
    problems = []
    for uid, bases in sorted(ledger_artifacts(catalog).items()):
        unit = units.get(uid)
        if not bases or not isinstance(unit, dict) or not (unit.get("scheduled") or unit.get("hit")):
            continue
        how = "ran here" if unit.get("scheduled") else "was reused"
        for base in bases:
            name = ci_record.newest_attempt(names, base, attempt) if base in per_attempt else (base if base in names
                                                                                                 else None)
            if name is None:
                held = f"{base}-<attempt> up to attempt {attempt}" if base in per_attempt else base
                problems.append(f"{uid} {how}, but this build holds no {held} (.github/ci-units.yml `ledger: true`): its "
                                "tests' catalogs and results are missing, so no test is removed")
                continue
            root = folder / name
            files = [path for path in root.rglob("*.json") if path.is_file()]
            listed = (any(root.glob("*.nextest-list.json")) if RUST_ARTIFACT.fullmatch(name)
                      else any(path.parent.parent.name == "test-catalogs" for path in files))
            resulted = any(pattern.fullmatch(path.name) for path in files for pattern in RESULT_NAMES)
            lacking = [what for what, held in (("test list or catalog", listed), ("results file", resulted)) if not held]
            if lacking:
                problems.append(f"{uid} {how}, but its {name} holds no {' and no '.join(lacking)}, so no test is "
                                "removed")
    return problems


# --- the command line ---------------------------------------------------------------------------------------------------

def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    writing = commands.add_parser("build", help="write test-ledger.json for this build")
    writing.add_argument("--ci-record", required=True, help="this build's ci-record.json (its run and source parts)")
    writing.add_argument("--candidates", required=True, action="append",
                         help="a candidates file: GitHub's or the archive's (eng/ledger-history.py history or fetch)")
    writing.add_argument("--catalog", nargs=2, action="append", default=[], metavar=("RID", "FILE"),
                         help="a C# test assembly's catalog on a target")
    writing.add_argument("--rust-list", nargs=2, action="append", default=[], metavar=("RID", "FILE"),
                         help="a target's cargo nextest list JSON")
    writing.add_argument("--rust-monikers", help="eng/rust-test-monikers.py's output")
    writing.add_argument("--results", action="append", default=[], help="a tests-<rid>.json or rust-tests-<rid>.json")
    writing.add_argument("--artifacts", help="the folder the --results files' artifacts were downloaded into, each "
                                             "artifact a folder of its own (required with --results)")
    writing.add_argument("--discover", action="store_true",
                         help="read the catalogs, results, Rust test lists and monikers report from --artifacts (discover)")
    writing.add_argument("--recovered", action="store_true", help="the gap was recovered once; assign no date over one")
    writing.add_argument("--gaps", help="on a gap (exit 3), the gaps file to write for recovery: each piece's kind, the "
                                        "attempts and commits to recover, and its sentence")
    writing.add_argument("--out", required=True)
    writing.add_argument("--git", default=str(ROOT), help="the checkout whose history decides ancestry")
    writing.add_argument("--plan-units", help="the plan's units output (JSON): with --plan-hardware, the GPU hardware runs' "
                                              "results are read as the plan names them (hardware_results)")
    writing.add_argument("--plan-hardware", help="the plan's hardware output (JSON): each reused GPU unit's pinned results")
    work = writing.add_mutually_exclusive_group()
    work.add_argument("--work-check", action="store_true",
                      help="read this run's work-check record (work.json) from its artifacts, to check the C# monikers")
    work.add_argument("--work-record", help="a work-check record (work.json), to check the C# monikers")
    status = commands.add_parser("linked-status", help="the gate's summary of the ledger job's linked checks")
    status.add_argument("--folder", required=True, help="the folder the ledger job's test-ledger artifact was downloaded "
                                                        "into (it may be missing)")
    status.add_argument("--ledger-result", required=True, help="the ledger job's result (needs.ledger.result)")
    args = parser.parse_args(argv)
    if args.command == "linked-status":
        lines, annotations = linked_status(args.folder, args.ledger_result)
        print("\n".join(lines))
        for line in annotations:
            print(line, file=sys.stderr)
        return 0
    linked = Path(args.out).parent / LINKED_CHECKS
    linked.unlink(missing_ok=True)  # a build that writes no ledger leaves no linked-check result either
    try:
        document, problems, checked = build(args)
    except Gap as stopped:
        for piece in stopped.pieces:
            print(gap_line(piece), file=sys.stderr)
        if args.gaps:
            history.write_json(args.gaps, {"gaps": stopped.pieces, "head": stopped.head, "schema": SCHEMA})
        print("::error::test-ledger: the history has a gap; recover it once, then run again with --recovered",
              file=sys.stderr)
        return 3
    except (Refused, history.Refused) as error:
        print(f"::error::test-ledger: {error}", file=sys.stderr)
        return 2
    Path(args.out).parent.mkdir(parents=True, exist_ok=True)
    coverage_record.write(args.out, document)
    history.write_json(linked, checked)
    for line in problems:
        print(f"::error::test-ledger: {line}", file=sys.stderr)
    print(f"test-ledger: wrote {args.out}: {len(document['tests'])} methods, history {document['history']}",
          file=sys.stderr)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
