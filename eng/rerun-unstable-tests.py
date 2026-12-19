#!/usr/bin/env python3
"""Rerun, once and alone, each failed test of a CI test run that failed for one of its known unstable causes.

Tim's design (approved as written): "we read the test logs and if the test was an unstable test and the conditions match
(the signature and any others we may apply in the future) we create a list of process execs to run each one of those
tests again and if they pass the second time we accept and pass the job with a positive exit code and sufficient
logging."

Every CI test step calls this right after its test run, with that run's exit code and the command that reruns one test.
A run that passed is passed through. Otherwise the run's TRX reports are read: each failed test is eligible only when
its test assembly lists it as unstable (UnstableAttribute in Denice.TestHelpers, read through the assembly's
`unstable-tests` listing) and, for at least one of its causes, every condition in CONDITIONS holds. When every failure
is eligible and nothing else went wrong in the run, each failed test runs again alone in a fresh process, exactly once.
The step passes only when every rerun passed; otherwise it fails with the run's own exit code. Every failure, the cause
it matched, the line that matched, the first run's failure and the rerun's result go to the job summary, a warning
annotation for each passed rerun, and a JSON report beside the reruns' own results.

A `dotnet test` step runs its test run through this script instead (the `dotnet-test` mode): the script runs the command
given after `--` (any launcher, then `dotnet test <solution or project> [options]`) with a TRX logger, then reruns each
eligible failure with the same launcher and options, on the failed test's own project, without building, with the
one test's filter and a fresh results directory. The run's reports are read from its --results-directory, or from
TestResults/<DENICE_COVERAGE_TARGET>/, where Directory.Build.props puts each project's.

Otherwise the rerun command is given after `--`, with these placeholders filled in for each rerun:
  {filter}   the VSTest filter that selects the one test: FullyQualifiedName=<class>.<method>, and for one case of a
             theory, DisplayName~ each piece of the case's name
  {results}  a fresh results directory for the rerun; its TRX is read from there
  {project}  the test project (.csproj) the test assembly was built from
  {assembly} the test assembly that ran the test
"""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import time
import xml.etree.ElementTree as ET

NS = "{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}"
LISTING = "unstable-tests"
# The ResultSummary outcomes of a run that completed, whether or not tests failed in it.
COMPLETED = {"Completed", "Failed"}
# The counters of a run that went wrong beyond failed tests: a test host that crashed, a test that hung, a run aborted.
RUN_PROBLEMS = ("error", "timeout", "aborted")
EXCERPT = 400
# The limit of one `dotnet test` rerun: the blame collector's 10 minutes for a hung test (Directory.Build.props), and
# the time `dotnet test` takes to start and end around it.
DOTNET_TEST_RERUN_SECONDS = 15 * 60
# xUnit's notice of a failed test, as VSTest records it among a run's messages: "[xUnit.net 00:01:36.93]     <test> [FAIL]".
XUNIT_FAIL = re.compile(r"^\[xUnit\.net [\d:.]+\]\s+(.+) \[FAIL\]$")


class Cause:
    """One cause of an unstable test, as its assembly's listing names it."""

    def __init__(self, test, cause, issue, signature):
        self.test, self.cause, self.issue, self.signature = test, cause, issue, signature


def signature_line(failure, cause):
    """The line of the failure's own message that carries the cause's signature, or None. Only the message the failing
    check wrote counts: the test's other output (its log, what other checks printed) never qualifies a failure."""
    for line in failure["message"].splitlines():
        if cause.signature in line:
            return line.strip()
    return None


# The conditions a failure must meet for one of its test's causes to be rerun: (name, check). Each check returns what
# matched, or None. Add a condition here and every test step applies it.
CONDITIONS = [
    ("signature", signature_line),
]


def local(element):
    return element.tag.rsplit("}", 1)[-1]


def text_of(element):
    return "\n".join(part for part in element.itertext() if part.strip()) if element is not None else ""


def read_trx(path):
    """The failed results and the run-level problems of one TRX report."""
    root = ET.parse(path).getroot()
    methods = {}
    for unit in root.iter(NS + "UnitTest"):
        method = unit.find(NS + "TestMethod")
        if method is not None:
            methods[unit.get("id")] = method
    failures, problems = [], []
    for result in root.iter(NS + "UnitTestResult"):
        outcome = result.get("outcome")
        if outcome in ("Passed", "NotExecuted"):
            continue
        method = methods.get(result.get("testId"))
        failure = {
            "test": result.get("testName"),
            "outcome": outcome,
            "full_name": method.get("className") + "." + method.get("name") if method is not None else None,
            "assembly": method.get("codeBase") if method is not None else None,
            "message": text_of(result.find(f"{NS}Output/{NS}ErrorInfo/{NS}Message")),
            "trx": str(path),
        }
        if outcome != "Failed":
            problems.append(f"{failure['test']} ended {outcome} in {path}")
        elif method is None:
            problems.append(f"{failure['test']} has no test definition in {path}")
        failures.append(failure)
    summary = root.find(NS + "ResultSummary")
    if summary is None or summary.get("outcome") not in COMPLETED:
        problems.append(f"the run in {path} did not complete (outcome {summary.get('outcome') if summary is not None else 'missing'})")
    else:
        counters = summary.find(NS + "Counters")
        for key in RUN_PROBLEMS:
            if counters is not None and int(counters.get(key, "0")) > 0:
                problems.append(f"the run in {path} counts {counters.get(key)} {key}")
        failed = {failure["test"] for failure in failures} | {failure["full_name"] for failure in failures}
        for info in summary.iter(NS + "RunInfo"):
            notice = XUNIT_FAIL.match(text_of(info).strip())
            # xUnit's own notice of a failed test, which VSTest records as an error, is that failure, not another problem.
            if info.get("outcome") == "Error" and not (notice and notice.group(1) in failed):
                problems.append(f"the run in {path} reported: {text_of(info)[:EXCERPT]}")
    return failures, problems


def solution_projects(solution):
    """The test projects (*.Tests) a solution or solution filter holds, by name."""
    path = Path(solution)
    if path.suffix == ".slnf":
        projects = json.loads(path.read_text(encoding="utf-8-sig"))["solution"]["projects"]
    else:
        projects = re.findall(r'^Project\("\{[^}]+\}"\) = "[^"]+", "([^"]+\.csproj)"', path.read_text(encoding="utf-8-sig"), re.MULTILINE)
    names = (Path(project.replace("\\", "/")).stem for project in projects)
    return sorted(name for name in names if name.endswith(".Tests"))


def project_of(assembly):
    """The .csproj the test assembly was built from: the nearest folder above it holding <assembly name>.csproj."""
    name = Path(assembly).stem
    for folder in Path(assembly).parents:
        candidate = folder / (name + ".csproj")
        if candidate.is_file():
            return str(candidate)
    return None


def read_listing(dotnet, assembly):
    """Each unstable test's causes, from the test assembly's own listing (one line per cause)."""
    run = subprocess.run([dotnet, assembly, LISTING], capture_output=True, text=True, timeout=120, check=False)
    if run.returncode != 0:
        raise ValueError(f"the unstable-test listing of {assembly} exited {run.returncode}: {run.stderr.strip()[:EXCERPT]}")
    causes = {}
    for line in run.stdout.splitlines():
        if not line.strip():
            continue
        fields = line.split("\t")
        if len(fields) != 4 or not all(field.strip() for field in fields):
            raise ValueError(f"the unstable-test listing of {assembly} has an invalid line: {line[:EXCERPT]}")
        causes.setdefault(fields[0], []).append(Cause(*fields))
    return causes


def match(failure, causes):
    """The first of the test's causes whose every condition holds, with what each condition matched; else None."""
    for cause in causes:
        matched = {}
        for name, check in CONDITIONS:
            found = check(failure, cause)
            if found is None:
                break
            matched[name] = found
        else:
            return cause, matched
    return None


def kill(process):
    if os.name == "nt":
        subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"], capture_output=True, check=False)
    else:
        os.killpg(process.pid, signal.SIGKILL)
    process.wait()


def filter_value(text):
    """Text as a VSTest filter value: its operator characters escaped."""
    return re.sub(r"([\\()&|=!~])", r"\\\1", text)


def test_filter(failure):
    """The VSTest filter that selects the failed test alone: its full name, and for one case of a theory, each piece of
    the case's display name between the characters `dotnet test` cannot pass in a filter (quotes, commas, semicolons)."""
    full_name = "FullyQualifiedName=" + filter_value(failure["full_name"])
    if failure["test"] == failure["full_name"]:
        return full_name
    pieces = [piece.strip() for piece in re.split(r'[",;]', failure["test"]) if piece.strip()]
    return "&".join([full_name] + ["DisplayName~" + filter_value(piece) for piece in pieces])


def rerun(failure, command, results, timeout, cwd):
    """Runs the one failed test again, alone, in a fresh process; its outcome from its own TRX report."""
    results.mkdir(parents=True)
    values = {"{filter}": test_filter(failure), "{results}": str(results.resolve()),
              "{assembly}": failure["assembly"], "{project}": failure.get("project") or ""}
    argv = []
    for argument in command:
        for key, value in values.items():
            argument = argument.replace(key, value)
        argv.append(argument)
    started = time.monotonic()
    with open(results / "console.txt", "w", encoding="utf-8") as console:
        console.write("$ " + subprocess.list2cmdline(argv) + "\n")
        console.flush()
        options = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if os.name == "nt" else {"start_new_session": True}
        process = subprocess.Popen(argv, stdout=console, stderr=subprocess.STDOUT, cwd=cwd, **options)
        try:
            exit_code = process.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            kill(process)
            exit_code = None
    seconds = round(time.monotonic() - started, 1)
    if exit_code is None:
        return {"outcome": "TimedOut", "detail": f"did not finish within {timeout} s", "seconds": seconds, "argv": argv}
    rows = []
    for report in sorted(results.rglob("*.trx")):
        root = ET.parse(report).getroot()
        methods = {unit.get("id"): unit.find(NS + "TestMethod") for unit in root.iter(NS + "UnitTest")}
        for result in root.iter(NS + "UnitTestResult"):
            method = methods.get(result.get("testId"))
            name = method.get("className") + "." + method.get("name") if method is not None else result.get("testName")
            rows.append((name, result.get("testName"), result.get("outcome"), text_of(result.find(f"{NS}Output/{NS}ErrorInfo/{NS}Message"))))
    # A theory case is rerun alone by its display name: its result must be that case's.
    case = failure["test"] if failure["test"] != failure["full_name"] else None
    mine = [row for row in rows if row[0] == failure["full_name"] and (case is None or row[1] == case)]
    others = [row for row in rows if row not in mine]
    if exit_code == 0 and mine and not others and all(outcome == "Passed" for _, _, outcome, _ in mine):
        return {"outcome": "Passed", "detail": f"{len(mine)} result(s) passed", "seconds": seconds, "argv": argv}
    if not mine:
        detail = f"exited {exit_code} with no result for the test"
    elif others:
        detail = f"exited {exit_code} and ran other tests too: {', '.join(sorted({row[0] for row in others}))[:EXCERPT]}"
    else:
        detail = f"exited {exit_code}: " + "; ".join(f"{outcome} {message}".strip() for _, _, outcome, message in mine if outcome != "Passed")[:EXCERPT]
    return {"outcome": "Failed", "detail": detail, "seconds": seconds, "argv": argv}


def cell(text):
    """Text for one Markdown table cell."""
    return (text or "").replace("|", "\\|").replace("\r", "").replace("\n", "<br>")[:EXCERPT] or " "


def summarize(report):
    lines = [f"### Unstable-test reruns: {report['label']}", ""]
    if not report["failures"] and not report["problems"]:
        lines.append(f"The test run exited {report['exit_code']} with no failed test.")
    lines += [f"- Not rerun: {problem}" for problem in report["problems"]]
    if report["failures"]:
        lines += [""] * (lines[-1] != "") + ["| Test | Cause (issue) | Signature line matched | First-run failure | Rerun | Duration |",
                  "|---|---|---|---|---|---|"]
        for failure in report["failures"]:
            cause = f"{failure['cause']} ({failure['issue']})" if failure.get("cause") else "none matched: " + failure["reason"]
            run = failure.get("rerun") or {}
            outcome = f"**{run['outcome']}** {run['detail']}" if run else "not rerun"
            seconds = f"{run['seconds']} s" if run else " "
            lines.append("| " + " | ".join([cell(failure["test"]), cell(cause), cell(failure.get("matched", {}).get("signature")),
                                             cell(failure["message"]), cell(outcome), seconds]) + " |")
    lines += ["", f"**{report['verdict']}**", ""]
    return "\n".join(lines)


def decide(args, command):
    """The report of one test run: its failures, whether each was eligible and rerun, and the verdict."""
    report = {"label": args.label, "exit_code": args.exit_code, "failures": [], "problems": [], "passed": args.exit_code == 0,
              "accepted": []}
    if args.exit_code == 0:
        report["verdict"] = "The test run passed: nothing to rerun."
        return report
    trxs = sorted(Path(args.results).rglob(args.trx_name)) if Path(args.results).is_dir() else []
    if args.solution:
        found = {path.parent.name for path in trxs}
        report["problems"] += [f"{name} wrote no {args.trx_name} under {args.results}" for name in solution_projects(args.solution) if name not in found]
    if not trxs:
        report["problems"].append(f"no {args.trx_name} under {args.results}")
    for path in trxs:
        failures, problems = read_trx(path)
        report["failures"] += failures
        report["problems"] += problems
    if not report["failures"] and not report["problems"]:
        report["problems"].append(f"the run exited {args.exit_code} without a failed test")
    listings = {}
    for failure in report["failures"]:
        failure["reason"] = ""
        if failure["outcome"] != "Failed" or failure["assembly"] is None:
            failure["reason"] = f"it ended {failure['outcome']}"
            continue
        if failure["assembly"] not in listings:
            try:
                listings[failure["assembly"]] = read_listing(args.dotnet, failure["assembly"])
            except (ValueError, OSError, subprocess.SubprocessError) as error:
                listings[failure["assembly"]] = error
        listing = listings[failure["assembly"]]
        if not isinstance(listing, dict):
            failure["reason"] = str(listing)
            continue
        causes = listing.get(failure["full_name"])
        if not causes:
            failure["reason"] = "the test is not flagged Unstable"
            continue
        found = match(failure, causes)
        if found is None:
            failure["reason"] = "its output matches none of its causes (" + "; ".join(cause.cause for cause in causes) + ")"
            continue
        cause, matched = found
        failure.update({"cause": cause.cause, "issue": cause.issue, "signature": cause.signature, "matched": matched})
        if "{project}" in " ".join(command):
            failure["project"] = project_of(failure["assembly"])
            if failure["project"] is None:
                failure["reason"] = f"no .csproj found for {failure['assembly']}"
                del failure["cause"]
    ineligible = [failure for failure in report["failures"] if not failure.get("cause")]
    if report["problems"] or ineligible:
        report["verdict"] = (f"Fails with exit code {args.exit_code}: {len(ineligible)} failure(s) not eligible for a rerun"
                             + (f" and {len(report['problems'])} other problem(s)" if report["problems"] else "")
                             + "; nothing was rerun.")
        return report
    work = Path(args.work)
    for number, failure in enumerate(report["failures"], start=1):
        failure["rerun"] = rerun(failure, command, work / str(number), args.timeout, args.cwd)
        if args.fixture_output:
            moved = Path(args.fixture_output)
            if moved.exists():
                shutil.move(str(moved), str(work / str(number) / "fixture-output"))
    failed = [failure for failure in report["failures"] if failure["rerun"]["outcome"] != "Passed"]
    report["passed"] = not failed
    # The one verdict the GPU result checks read: the failed tests the run is passed with.
    report["accepted"] = [failure["test"] for failure in report["failures"]] if not failed else []
    report["verdict"] = (f"Passes: every one of the {len(report['failures'])} failure(s) had a known unstable cause and passed its rerun."
                         if not failed else f"Fails with exit code {args.exit_code}: {len(failed)} rerun(s) did not pass.")
    return report


def option_value(options, name):
    """The value of a `dotnet test` option given as `name value`, or None."""
    return options[options.index(name) + 1] if name in options[:-1] else None


def dotnet_test(argv):
    """The `dotnet-test` mode: runs the test run, then decides on it with the rerun command derived from it."""
    split = argv.index("--")
    parser = argparse.ArgumentParser(prog="rerun-unstable-tests.py dotnet-test")
    parser.add_argument("--label", required=True, help="the test run's name in the summary and the report")
    parser.add_argument("--trx-name", required=True, help="the file name of the run's TRX reports")
    args = parser.parse_args(argv[:split])
    command = argv[split + 1:]
    at = next((i for i in range(len(command) - 1) if command[i] == "dotnet" and command[i + 1] == "test"), None)
    if at is None or at + 2 >= len(command):
        sys.exit("rerun-unstable-tests.py dotnet-test: the command after -- must be [launcher...] dotnet test <target> [options]")
    launcher, target, options = command[:at], command[at + 2], command[at + 3:]
    results = option_value(options, "--results-directory") or "TestResults/" + os.environ["DENICE_COVERAGE_TARGET"]
    kept, skip = [], False
    for option in options:
        if skip:
            skip = False
        elif option in ("--filter", "--results-directory"):
            skip = True
        elif option != "--no-build":
            kept.append(option)
    logger = ["--logger", "trx;LogFileName=" + args.trx_name]
    rerun_command = (launcher + ["dotnet", "test", "{project}"] + kept
                     + ["--no-build", "--filter", "{filter}", "--results-directory", "{results}"] + logger)
    sys.stdout.flush()
    exit_code = subprocess.call(command + logger)
    generic = ["--label", args.label, "--exit-code", str(exit_code), "--results", results, "--trx-name", args.trx_name,
               "--report", f"evidence/unstable-reruns/{args.label}.json", "--timeout", str(DOTNET_TEST_RERUN_SECONDS)]
    if Path(target).suffix in (".sln", ".slnf"):
        generic += ["--solution", target]
    return main(generic + ["--"] + rerun_command)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else argv
    if "--" not in argv:
        sys.exit("usage: rerun-unstable-tests.py [dotnet-test] [options] -- COMMAND (see --help)")
    if argv[0] == "dotnet-test":
        return dotnet_test(argv[1:])
    split = argv.index("--")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--label", required=True, help="the test run's name in the summary and the report")
    parser.add_argument("--exit-code", type=int, required=True, help="the test run's exit code")
    parser.add_argument("--results", required=True, help="the folder the run's TRX reports are under")
    parser.add_argument("--trx-name", required=True, help="the file name of the run's TRX reports")
    parser.add_argument("--solution", help="the solution or solution filter the run tested: each of its test projects must have a TRX report")
    parser.add_argument("--report", required=True, help="the JSON report; the reruns' own results go in a folder of the same name")
    parser.add_argument("--dotnet", default="dotnet", help="the dotnet that runs the test assembly's listing")
    parser.add_argument("--timeout", type=float, help="seconds each rerun may take")
    parser.add_argument("--cwd", help="the folder each rerun runs in")
    parser.add_argument("--fixture-output", help="a folder the tests write their evidence to: each rerun starts without it, "
                        "and its own goes into the rerun's folder; the first run's is restored after")
    args = parser.parse_args(argv[:split])
    command = argv[split + 1:]
    if not command:
        sys.exit("rerun-unstable-tests.py: no rerun command after --")
    report_path = Path(args.report)
    args.work = str(report_path.with_suffix(""))
    shutil.rmtree(args.work, ignore_errors=True)
    kept = None
    if args.fixture_output and args.exit_code != 0 and Path(args.fixture_output).exists():
        kept = Path(args.fixture_output + ".first-run")
        shutil.rmtree(kept, ignore_errors=True)
        shutil.move(args.fixture_output, kept)
    try:
        report = decide(args, command)
    finally:
        if kept is not None:
            shutil.rmtree(args.fixture_output, ignore_errors=True)
            shutil.move(str(kept), args.fixture_output)
    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    text = summarize(report)
    print(text)
    if os.environ.get("GITHUB_STEP_SUMMARY") and args.exit_code != 0:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
            summary.write(text + "\n")
    for failure in report["failures"]:
        if (failure.get("rerun") or {}).get("outcome") == "Passed":
            print(f"::warning title=Unstable test passed its rerun::{args.label}: {failure['test']} failed with "
                  f"{failure['cause']} ({failure['issue']}) and passed when rerun alone; see the job summary and {args.report}.")
    if args.exit_code != 0 and not report["passed"]:
        print(f"::error title=Test run failed::{args.label}: {report['verdict']}")
    return 0 if report["passed"] else (args.exit_code or 1)


if __name__ == "__main__":
    sys.exit(main())
