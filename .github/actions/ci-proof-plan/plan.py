# The plan job's run plan (.github/actions/ci-proof-plan/action.yml): a proof key per unit, the lookup of each unit's
# proof (proofs.py), and which units run.
import json, os, sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from proofs import Definitions, Lookup, obj, sha, tree_hash  # noqa: E402

env = os.environ
units = json.load(open(sys.argv[1]))
by_id = {u["id"]: u for u in units}
assert len(by_id) == len(units), "duplicate unit ids"

# Source: the tree without .github/ (job definitions are keyed per job below) and docs (the ship step's rule).
source = tree_hash(lambda path: path.startswith((".github/", "docs/")) or path.endswith(".md"))
# What the test legs' per-test-project keys add to a test project's build output (.github/actions/ci-test-reuse): every
# repository file outside the sources that compile into the build output (src/, tests/, analyzers/), the Rust tree
# (rust/: no .NET test uses it), .github/ (keyed per job) and docs. eng/ is in it: the scripts that prepare the tests'
# machine and the files tests read from the checkout (eng/loader-protocol.json).
test_support = tree_hash(lambda path: path.startswith((".github/", "docs/", "src/", "tests/", "analyzers/", "rust/")) or path.endswith(".md"))

definition = Definitions(env["WORKFLOW"])

keys = {}
def key(uid):
    if uid not in keys:
        u = by_id[uid]
        # A unit with `source: <dir>` is keyed on that subtree instead of the whole source (the Rust gate: rust/).
        scope = obj(u["source"]) if "source" in u else source
        assert scope, f"{uid}: source {u.get('source')} does not exist"
        keys[uid] = sha({"v": 1, "source": scope, "definition": definition(u["job"]), "matrix": u.get("matrix"),
                         "paths": {p: obj(p) for p in u.get("paths", [])},
                         "upstream": {x: key(x) for x in u.get("upstream", [])}})
    return keys[uid]
for uid in by_id:
    key(uid)

def is_ref(name):
    return env["GITHUB_REF"] == "refs/heads/" + name or env["BASE_REF"] == name or env["MERGE_GROUP_BASE"] == "refs/heads/" + name
stage = next((s for s in ("main", "dev", "fast") if is_ref(s)), "working")
push = env["EVENT"] == "push"
releasing = push and env["GITHUB_REF"] in ("refs/heads/fast", "refs/heads/dev", "refs/heads/main")
relevant = [uid for uid, u in by_id.items() if "stages" not in u or stage in u["stages"]]

lookup = Lookup(env["WORKFLOW"], os.path.join(env["RUNNER_TEMP"], "ci-proof-plan"))
hits, notes = {}, {}
for uid in relevant:
    lookup.job_env = lambda uid=uid: definition.env(by_id[uid]["job"])
    hit, notes[uid] = lookup.find(uid, keys[uid])
    if hit:
        hits[uid] = {k: v for k, v in hit.items() if k != "dir"}

# Schedule: a unit runs when it has no proof, or to sign on a push; a unit that runs brings the units it forces.
scheduled = {uid for uid in relevant if uid not in hits or (push and by_id[uid].get("signs"))}
for uid in sorted(scheduled):
    scheduled.update(by_id[uid].get("forces", []))
def consumer_runs(target):
    return releasing if target == "release" else target in scheduled
restore = []
for uid, hit in hits.items():
    if uid in scheduled and not by_id[uid].get("signs"):
        continue  # it runs in full here and uploads its own outputs
    for a in by_id[uid].get("artifacts", []):
        if consumer_runs(a["for"]):
            restore.append({"name": a["name"], "run_id": hit["run_id"]})

matrices, jobs_run = {}, []
for uid, u in by_id.items():
    if "matrix" in u:
        matrices.setdefault(u["job"], [])
        if uid in scheduled:
            matrices[u["job"]].append(u["matrix"])
    if uid in scheduled and u["job"] not in jobs_run:
        jobs_run.append(u["job"])
out = {
    "stage": stage,
    "run": jobs_run,
    "matrices": matrices,
    "mac_matrix": [u["matrix"] for u in units if u["job"] == "macos"],
    "proven": sorted(hits),
    "restore": restore,
    "units": {uid: {"job": by_id[uid]["job"], "gate": bool(by_id[uid].get("gate")), "scheduled": uid in scheduled,
                    "hit": hits.get(uid)} for uid in relevant},
    "keys": keys,
    "test_inputs": {"support": test_support, "definitions": {by_id[uid]["job"]: definition(by_id[uid]["job"]) for uid in relevant}},
    "need_version": "true" if any(by_id[uid].get("version") for uid in scheduled) else "false",
}
with open(env["GITHUB_OUTPUT"], "a") as f:
    for k, v in out.items():
        f.write(f"{k}={v if isinstance(v, str) else json.dumps(v, separators=(',', ':'))}\n")
with open(env["GITHUB_STEP_SUMMARY"], "a") as f:
    f.write(f"### Run plan ({stage} stage, source {source[:12]})\n\n| unit | key | proof | this run |\n|---|---|---|---|\n")
    for uid in relevant:
        hit = hits.get(uid)
        proof = f"[run {hit['run_id']}](https://github.com/{lookup.repo}/actions/runs/{hit['run_id']})" if hit else notes.get(uid, "")
        mode = ("signs (tests proven)" if hit else "runs") if uid in scheduled else "skips (proven)"
        f.write(f"| {uid} | `{keys[uid][:12]}` | {proof} | {mode} |\n")
print(json.dumps(out, indent=1))
