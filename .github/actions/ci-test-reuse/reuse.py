# Layer 4 of #83 for one test leg: a proof key per test project from its build output, the lookup of each key's proof
# (the plan job's lookup, .github/actions/ci-proof-plan/proofs.py), the restore of the reused projects' results and
# retry reports (reruns.py), and the solution filter the leg's `dotnet test` runs.
#
# Reuse rule (Tim's decision D1 on #97, as recorded there): "reuse test results on a version/signature-only match, and
# the version-stamp and signing tests always run".
import json, os, shutil, sys
import xml.etree.ElementTree as ElementTree

sys.path.insert(0, os.path.join(os.environ["GITHUB_WORKSPACE"], ".github", "actions", "ci-proof-plan"))
from proofs import Lookup, origin, sha  # noqa: E402
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import reruns

# Never reused, so they run in every leg that tests:
# - the analyzer tests read the repository itself (RepositoryFiles: the .csproj files, the source tree, ci.yml), so
#   their build output says nothing about their inputs;
# - the version-stamp tests: VersionStampTests asserts this build's stamp, and BoundariesBuildInfoTests reads it through
#   the real BuildInfoReader. A reused project still runs these classes against this build.
# No test project tests the strong-name signature: signing is checked by the push-only signing steps, which are never
# reused.
ALWAYS_RUN_PROJECTS = ["Denice.Analyzers.Tests"]
ALWAYS_RUN_CLASSES = {"Denice.Tests": ["Denice.Tests.VersionStampTests", "Denice.Tests.BoundariesBuildInfoTests"]}

env = os.environ
leg, job, rid, test_filter = env["UNIT"], env["JOB"], env["RID"], env["FILTER"]
matrix = json.loads(env["MATRIX"])
inputs = json.loads(env["TEST_INPUTS"])
with open(env["OUTPUTS"]) as f:
    outputs = json.load(f)
work = os.path.join(env["RUNNER_TEMP"], "ci-test-reuse")
results = f"TestResults/{rid}"  # "/" on every OS: bash on Windows reads it too

unknown = [p for p in list(ALWAYS_RUN_PROJECTS) + list(ALWAYS_RUN_CLASSES) if p not in outputs]
if unknown:
    sys.exit(f"::error::ci-test-reuse: always-run test projects {unknown} are not in this build's output")

# The solution's projects: (name, path as the solution spells it). A .slnx project's name is its file's name.
SOLUTION = "Denice.slnx"
projects = [(os.path.splitext(os.path.basename(path.replace("\\", "/")))[0], path)
            for path in (p.get("Path") for p in ElementTree.parse(SOLUTION).getroot().iter("Project"))
            if path.endswith(".csproj")]
by_name = {name: path for name, path in projects}
missing = [p for p in outputs if p not in by_name]
if missing:
    sys.exit(f"::error::ci-test-reuse: test projects {missing} built but are not in {SOLUTION}")

runner = {k: env.get(k, "") for k in ("ImageOS", "ImageVersion", "RUNNER_OS", "RUNNER_ARCH")}
keys, hits, notes = {}, {}, {}
lookup = Lookup(env["WORKFLOW"], work)
probe = inputs.get("probe")
scope = probe["scopes"][leg] if probe else None
for project in sorted(outputs):
    uid = f"{leg}/test/{project}"
    if project in ALWAYS_RUN_PROJECTS:
        notes[uid] = "always runs"
        continue
    identity = {"v": 1, "unit": uid, "definition": inputs["definitions"][job], "matrix": matrix,
                "filter": test_filter, "runner": runner, "support": inputs["support"], "outputs": outputs[project]}
    if scope:
        identity["probe"] = scope["key"]
    keys[uid] = sha(identity)
    if scope and scope["execution"] == "fresh":
        notes[uid] = "fresh execution requested"
        continue
    options = {"probe_commit": probe["commit"]} if scope else {}
    hit, notes[uid] = lookup.find(uid, keys[uid], **options)
    if hit:
        files = os.path.join(hit["dir"], "files")
        if not os.path.isdir(files):
            notes[uid] = f"run {hit['run_id']}: its proof carries no results"
            continue
        target = f"{results}/{project}"
        shutil.rmtree(target, ignore_errors=True)
        shutil.copytree(files, target)
        # The restored results name the run, attempt and commit that produced them.
        with open(f"{target}/origin.json", "w", newline="\n") as f:
            json.dump(origin(hit), f)
        # The retry reports of its failures that passed on retry, which eng/test-results.py joins to those results.
        reruns.restore(hit["dir"], project)
        hits[uid] = hit

reused = {uid.rsplit("/", 1)[1] for uid in hits}
to_run = [p for p in sorted(outputs) if p not in reused]
always = [{"project": by_name[p].replace("\\", "/"), "name": p, "classes": ALWAYS_RUN_CLASSES[p]}
          for p in sorted(ALWAYS_RUN_CLASSES) if p in reused]

# `dotnet test` on a solution filter of every project but the reused test projects: the build stays the solution's.
solution = SOLUTION
if reused:
    solution = "Denice.ci-tests.slnf"
    with open(solution, "w") as f:
        json.dump({"solution": {"path": SOLUTION, "projects": [path for name, path in projects if name not in reused]}}, f, indent=1)


def save_item(uid):
    """What the save action needs for one test project that ran here: its results and, for its retry reports
    (reruns.py), the target and project."""
    project = uid.rsplit("/", 1)[1]
    return {"unit": uid, "files": f"{results}/{project}", "rid": rid, "project": project}


out = {
    "run": "true" if to_run else "false",
    "solution": solution,
    "keys": {uid: k for uid, k in keys.items() if uid not in hits},
    "save": [save_item(uid) for uid in keys if uid not in hits],
    "always": always,
}
with open(env["GITHUB_OUTPUT"], "a", newline="\n") as f:
    for k, v in out.items():
        f.write(f"{k}={v if isinstance(v, str) else json.dumps(v, separators=(',', ':'))}\n")
with open(env["GITHUB_STEP_SUMMARY"], "a", newline="\n") as f:
    f.write(f"### Test results reused by build output ({leg})\n\n| test project | key | proof | this run |\n|---|---|---|---|\n")
    for project in sorted(outputs):
        uid = f"{leg}/test/{project}"
        hit = hits.get(uid)
        proof = f"[run {hit['run_id']}](https://github.com/{lookup.repo}/actions/runs/{hit['run_id']})" if hit else notes[uid]
        mode = "reused" + (" (always-run classes run)" if project in ALWAYS_RUN_CLASSES else "") if hit else "runs"
        f.write(f"| {project} | `{keys.get(uid, '')[:12]}` | {proof} | {mode} |\n")
print(json.dumps(out, indent=1))
