#!/usr/bin/env python3
"""The requirements each Rust test checks, from its `/// Checks: <moniker>` doc lines (docs/feature-release-tracking-
spec.html, 8.1 and 8.2: "Rust: cargo nextest list per target, plus the doc-line monikers read by a small script over the
test sources").

    python3 -IB eng/rust-test-monikers.py [--rust <folder>] [--out <file>]

It reads every test target of the workspace's member crates (rust/Cargo.toml [workspace] members): the library
(src/lib.rs or [lib] path), each binary (src/main.rs, src/bin/*.rs, [[bin]] path) and each integration test (tests/*.rs,
[[test]] path), and follows `mod name;` declarations, #[path] included, through the module tree as rustc does. A test is
a function with the attribute #[test]; its doc lines are the `///` comments and #[doc = "..."] attributes above it. Each
doc line that starts with `Checks:` names one moniker (rust/lints R13, C# DN0124): what follows, trimmed, must match
eng/work/workitem.py MONIKER whole. A doc line that starts with `RenamedFrom:` names the test's previous name, the
spec's Rust form of a test rename: "a Rust test names it with a /// RenamedFrom: <old test path> comment immediately
above the test, beside its /// Checks: lines". The old test path is the test's former path within its test binary, as
nextest names it (module path and function, e.g. version::tests::duplicate_addresses), or, for a test that moved from
another binary, that path fully qualified by the old binary's crate name (denice_core::session::tests::restores); a
test has at most one.

Output, schema 1 (PROVISIONAL), keyed the way cargo nextest list names a test, so the ledger and the results join by
(binary id, test name):
  {"schema": 1,
   "tests": {"<binary id>": {"<module path>::<function>": [valid monikers, in source order, each once]}},
   "malformed": [{"binary", "file", "line", "test", "text"}],   each Checks line whose text is no valid moniker
   "problems": [sentences],                                      a module file that cannot be found or read
   "renamed-from": {"<binary id>": {"<test path>": "<old test path>"}},   each test that names its previous name
   "renamed-from-problems": [{"binary", "file", "line", "problem", "test", "text"}]}
                                each RenamedFrom line that is malformed, a second one on a test, or not directly above
                                a #[test] function (test is then null)
The binary id is nextest's: the package name for its library's tests, <package>::bin/<name> for a binary's,
<package>::<name> for an integration test's. Every test is listed, with [] when it names no requirement. A malformed
moniker or RenamedFrom line is reported, never dropped silently and never guessed into a valid one; a test whose
RenamedFrom lines are wrong gets no renamed-from value, only its problems. The file is still written, and the exit code
is 1 when anything is malformed or misplaced or a module cannot be read, else 0.
"""
import argparse
import importlib
import json
from pathlib import Path
import re
import sys
import tomllib

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
# Python started with -I searches no script folder; the moniker pattern sits in eng/work.
sys.path.insert(0, str(HERE / "work"))
workitem = importlib.import_module("workitem")
sys.path.insert(0, str(HERE))
coverage_record = importlib.import_module("coverage_record")

SCHEMA = 1
CHECKS_LINE = "Checks:"
RENAMED_LINE = "RenamedFrom:"
# A test's previous name: its path within its test binary, as nextest names a #[test] function (module names and the
# function, by "::"), or that path fully qualified by the crate name of the binary it moved from, which for a [[bin]]
# is the bin's name and may hold "-" (eng/test-ledger.py crate_name).
TEST_PATH = re.compile(r"[A-Za-z_][A-Za-z0-9_-]*(?:::[A-Za-z_][A-Za-z0-9_]*)*")


class Report:
    """What the reading finds, in the output's parts."""

    def __init__(self):
        self.tests, self.malformed, self.problems, self.renamed, self.renamed_problems = {}, [], [], {}, []
        # Where each valid moniker is named, for messages only (never written): [(binary, test, file, line, moniker)].
        self.places = []

    def renamed_problem(self, binary, path, line, test, text, problem):
        self.renamed_problems.append({"binary": binary, "file": str(path), "line": line, "problem": problem, "test": test,
                                      "text": text})

    def document(self):
        return {"malformed": self.malformed, "problems": self.problems,
                "renamed-from": {binary: dict(sorted(tests.items())) for binary, tests in sorted(self.renamed.items())},
                "renamed-from-problems": self.renamed_problems, "schema": SCHEMA,
                "tests": {binary: dict(sorted(tests.items())) for binary, tests in sorted(self.tests.items())}}


def doc_line(text, start):
    """What follows `start` on a doc line that begins with it, trimmed; None for any other line."""
    named = text.strip()
    return named[len(start):].strip() if named.startswith(start) else None


# --- tokens -------------------------------------------------------------------------------------------------------------

def tokens(text):
    """The file's tokens as (kind, value, line): "doc" for an outer doc comment's text, "ident", "string" (its value),
    "punct"; ordinary comments, inner doc comments, numbers, characters and lifetimes are skipped."""
    i, line, n = 0, 1, len(text)
    out = []
    while i < n:
        c = text[i]
        if c == "\n":
            line += 1
            i += 1
        elif c.isspace():
            i += 1
        elif text.startswith("//", i):
            end = text.find("\n", i)
            end = n if end < 0 else end
            body = text[i:end]
            if body.startswith("///") and not body.startswith("////"):
                out.append(("doc", body[3:], line))
            i = end
        elif text.startswith("/*", i):
            start_line, depth, j = line, 1, i + 2
            while j < n and depth:
                if text.startswith("/*", j):
                    depth, j = depth + 1, j + 2
                elif text.startswith("*/", j):
                    depth, j = depth - 1, j + 2
                else:
                    line += text[j] == "\n"
                    j += 1
            body = text[i:j]
            if body.startswith("/**") and not body.startswith("/***") and body != "/**/":
                for offset, piece in enumerate(body[3:-2].split("\n")):
                    out.append(("doc", piece.strip().removeprefix("*"), start_line + offset))
            i = j
        elif c == '"' or (c in "bc" and text.startswith('"', i + 1)):
            j = i + (1 if c == '"' else 2)
            value = []
            while j < n and text[j] != '"':
                if text[j] == "\\" and j + 1 < n:
                    escaped = text[j + 1]
                    value.append({"n": "\n", "t": "\t", "\\": "\\", '"': '"', "\n": ""}.get(escaped, escaped))
                    line += escaped == "\n"
                    j += 2
                    continue
                line += text[j] == "\n"
                value.append(text[j])
                j += 1
            out.append(("string", "".join(value), line))
            i = j + 1
        elif c in "rbc" and (raw := _raw_string(text, i)) is not None:
            j, value = raw
            out.append(("string", value, line))
            line += value.count("\n")
            i = j
        elif c == "'":
            # A character literal ('x', '\n', '\u{1F600}') or a lifetime ('a): both skipped.
            if i + 2 < n and text[i + 1] == "\\":
                i = text.index("'", i + 3) + 1
            elif i + 2 < n and text[i + 2] == "'":
                i += 3
            else:
                i += 1
                while i < n and (text[i].isalnum() or text[i] == "_"):
                    i += 1
        elif c.isalpha() or c == "_":
            j = i
            while j < n and (text[j].isalnum() or text[j] == "_"):
                j += 1
            if text[i:j] == "r" and text.startswith("#", j) and j + 1 < n and (text[j + 1].isalpha() or text[j + 1] == "_"):
                k = j + 1
                while k < n and (text[k].isalnum() or text[k] == "_"):
                    k += 1
                out.append(("ident", text[j + 1:k], line))
                i = k
                continue
            out.append(("ident", text[i:j], line))
            i = j
        elif c.isdigit():
            while i < n and (text[i].isalnum() or text[i] in "._"):
                i += 1
        else:
            out.append(("punct", c, line))
            i += 1
    return out


def _raw_string(text, i):
    """(end, value) of a raw string literal (r"..", r#".."#, br"..", cr"..") starting at i, or None."""
    j = i + (2 if text[i] in "bc" and text.startswith("r", i + 1) else 1)
    if text[i] in "bc" and j == i + 1:
        return None
    hashes = 0
    while text.startswith("#", j + hashes):
        hashes += 1
    if not text.startswith('"', j + hashes):
        return None
    start = j + hashes + 1
    close = '"' + "#" * hashes
    end = text.find(close, start)
    if end < 0:
        return None
    return end + len(close), text[start:end]


# --- the module tree ----------------------------------------------------------------------------------------------------

class Source:
    """One source file's tests and the module files it declares."""

    def __init__(self, path, module, owns_directory):
        self.path, self.module, self.owns_directory = Path(path), list(module), owns_directory

    def directory(self, inline):
        """The folder of the modules declared inside the inline modules `inline` of this file."""
        base = self.path.parent if self.owns_directory else self.path.parent / self.path.stem
        return base.joinpath(*inline)

    def unclaimed(self, binary, docs, report):
        """Reports each RenamedFrom line of a doc block that no #[test] function takes: it is misplaced."""
        for text, line in docs:
            named = doc_line(text, RENAMED_LINE)
            if named is not None:
                report.renamed_problem(binary, self.path, line, None, named,
                                       "a RenamedFrom line is not directly above a #[test] function")

    def read(self, binary, report):
        try:
            items = tokens(self.path.read_text(encoding="utf-8"))
        except (OSError, UnicodeDecodeError) as error:
            report.problems.append(f"{self.path} cannot be read: {error}")
            return
        inline, scopes, attributes, docs = [], [], [], []
        i = 0
        while i < len(items):
            kind, value, line = items[i]
            if kind == "doc":
                docs.append((value, line))
            elif (kind, value) == ("punct", "#"):
                inner = i + 1 < len(items) and items[i + 1][1] == "!"
                start = i + (2 if inner else 1)
                if start < len(items) and items[start][1] == "[":
                    end = _closing(items, start, "[", "]")
                    body = items[start + 1:end]
                    if not inner:
                        if [v for _, v, _ in body[:2]] == ["doc", "="] and len(body) == 3 and body[2][0] == "string":
                            docs.extend((piece, body[2][2]) for piece in body[2][1].split("\n"))
                        else:
                            attributes.append(body)
                    i = end
            elif (kind, value) == ("ident", "mod") and i + 1 < len(items) and items[i + 1][0] == "ident":
                name = items[i + 1][1]
                after = items[i + 2][1] if i + 2 < len(items) else None
                self.unclaimed(binary, docs, report)
                if after == ";":
                    self.declare(name, attributes, inline, binary, report)
                    i += 2
                elif after == "{":
                    inline.append(name)
                    scopes.append(name)
                    i += 2
                attributes, docs = [], []
            elif (kind, value) == ("ident", "fn") and i + 1 < len(items) and items[i + 1][0] == "ident":
                name = items[i + 1][1]
                if any([(k, v) for k, v, _ in body] == [("ident", "test")] for body in attributes):
                    self.add_test(binary, "::".join(self.module + inline + [name]), docs, report)
                else:
                    self.unclaimed(binary, docs, report)
                i = _skip_function(items, i + 2)
                attributes, docs = [], []
            elif (kind, value) == ("punct", "{"):
                scopes.append(None)
                self.unclaimed(binary, docs, report)
                attributes, docs = [], []
            elif (kind, value) == ("punct", "}"):
                if scopes and scopes.pop() is not None:
                    inline.pop()
                self.unclaimed(binary, docs, report)
                attributes, docs = [], []
            elif (kind, value) == ("punct", ";"):
                self.unclaimed(binary, docs, report)
                attributes, docs = [], []
            i += 1
        self.unclaimed(binary, docs, report)

    def declare(self, name, attributes, inline, binary, report):
        path_attribute = next((body[2][1] for body in attributes
                               if [v for _, v, _ in body[:2]] == ["path", "="] and len(body) == 3 and body[2][0] == "string"),
                              None)
        if path_attribute is not None:
            base = self.path.parent if not inline else self.directory(inline)
            candidates = [base / path_attribute]
        else:
            folder = self.directory(inline)
            candidates = [folder / f"{name}.rs", folder / name / "mod.rs"]
        target = next((path for path in candidates if path.is_file()), None)
        if target is None:
            report.problems.append(f"{self.path}: the module {name} is in none of "
                                   f"{', '.join(str(p) for p in candidates)}")
            return
        Source(target, self.module + inline + [name], target.name == "mod.rs").read(binary, report)

    def add_test(self, binary, test, docs, report):
        monikers, renamed = [], []
        for text, line in docs:
            named = doc_line(text, CHECKS_LINE)
            if named is not None:
                if not workitem.MONIKER.fullmatch(named):
                    report.malformed.append({"binary": binary, "file": str(self.path), "line": line, "test": test,
                                             "text": named})
                elif named not in monikers:
                    monikers.append(named)
                    report.places.append((binary, test, str(self.path), line, named))
            previous = doc_line(text, RENAMED_LINE)
            if previous is not None:
                renamed.append((previous, line))
        report.tests.setdefault(binary, {})[test] = monikers
        for previous, line in renamed:
            if len(renamed) > 1:
                report.renamed_problem(binary, self.path, line, test, previous,
                                       f"the test has {len(renamed)} RenamedFrom lines; a test is renamed from one name")
            elif not TEST_PATH.fullmatch(previous):
                report.renamed_problem(binary, self.path, line, test, previous,
                                       "the previous name is not a test path within its test binary, such as "
                                       "version::tests::duplicate_addresses")
            else:
                report.renamed.setdefault(binary, {})[test] = previous


def _closing(items, start, opening, closing):
    depth = 0
    for j in range(start, len(items)):
        if items[j][1] == opening and items[j][0] == "punct":
            depth += 1
        elif items[j][1] == closing and items[j][0] == "punct":
            depth -= 1
            if depth == 0:
                return j
    return len(items) - 1


def _skip_function(items, i):
    """The index of the last token of a function whose signature starts at i: its body's closing brace or its `;`."""
    depth = 0
    while i < len(items):
        kind, value, _ = items[i]
        if kind == "punct" and value in "([":
            depth += 1
        elif kind == "punct" and value in ")]":
            depth -= 1
        elif kind == "punct" and depth == 0 and value == ";":
            return i
        elif kind == "punct" and depth == 0 and value == "{":
            return _closing(items, i, "{", "}")
        i += 1
    return i


# --- the crates ---------------------------------------------------------------------------------------------------------

def targets(crate):
    """[(binary id, root file)] of a crate's library, binaries and integration tests, as cargo names and finds them."""
    manifest = tomllib.loads((crate / "Cargo.toml").read_text(encoding="utf-8"))
    package = manifest["package"]["name"]
    found = {}
    lib = crate / (manifest.get("lib", {}).get("path") or "src/lib.rs")
    if lib.is_file():
        found[lib.resolve()] = package
    bins = [(entry["name"], crate / (entry.get("path") or f"src/bin/{entry['name']}.rs"))
            for entry in manifest.get("bin", [])]
    if manifest["package"].get("autobins", True):
        bins += [(package, crate / "src/main.rs")] + [(path.stem, path) for path in sorted((crate / "src/bin").glob("*.rs"))]
    tests = [(entry["name"], crate / (entry.get("path") or f"tests/{entry['name']}.rs"))
             for entry in manifest.get("test", [])]
    if manifest["package"].get("autotests", True):
        tests += [(path.stem, path) for path in sorted((crate / "tests").glob("*.rs"))]
    for name, path in bins:
        if path.is_file():
            found.setdefault(path.resolve(), f"{package}::bin/{name}")
    for name, path in tests:
        if path.is_file():
            found.setdefault(path.resolve(), f"{package}::{name}")
    return sorted((binary, path) for path, binary in found.items())


def read(rust):
    """The output document for the workspace at `rust`."""
    return read_report(rust).document()


def read_report(rust):
    """What the reading of the workspace at `rust` finds (Report), with where each moniker is named (its places), which
    eng/work/validate.py check_test_monikers names in its messages."""
    workspace = tomllib.loads((Path(rust) / "Cargo.toml").read_text(encoding="utf-8"))
    report = Report()
    for member in workspace["workspace"]["members"]:
        for binary, root in targets(Path(rust) / member):
            report.tests.setdefault(binary, {})
            Source(root, [], True).read(binary, report)
    return report


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--rust", default=str(ROOT / "rust"), help="the Cargo workspace (default: rust/)")
    parser.add_argument("--out", default="-", help="the file to write (default: standard output)")
    args = parser.parse_args(argv)
    document = read(args.rust)
    if args.out == "-":
        print(json.dumps(document, indent=2))
    else:
        Path(args.out).parent.mkdir(parents=True, exist_ok=True)
        coverage_record.write(args.out, document)
    for bad in document["malformed"]:
        print(f"::error file={bad['file']},line={bad['line']}::rust-test-monikers: {bad['binary']} {bad['test']}: "
              f"\"{bad['text']}\" is not a valid moniker. {workitem.MONIKER_FORMAT}", file=sys.stderr)
    for problem in document["problems"]:
        print(f"::error::rust-test-monikers: {problem}", file=sys.stderr)
    for bad in document["renamed-from-problems"]:
        print(f"::error file={bad['file']},line={bad['line']}::rust-test-monikers: {bad['binary']} "
              f"{bad['test'] or '(no test)'}: RenamedFrom \"{bad['text']}\": {bad['problem']}.", file=sys.stderr)
    count = sum(len(tests) for tests in document["tests"].values())
    renamed = sum(len(tests) for tests in document["renamed-from"].values())
    print(f"rust-test-monikers: {count} tests in {len(document['tests'])} test binaries; "
          f"{len(document['malformed'])} malformed Checks lines; {renamed} renamed tests; "
          f"{len(document['renamed-from-problems'])} RenamedFrom problems", file=sys.stderr)
    return 1 if document["malformed"] or document["problems"] or document["renamed-from-problems"] else 0


if __name__ == "__main__":
    sys.exit(main())
