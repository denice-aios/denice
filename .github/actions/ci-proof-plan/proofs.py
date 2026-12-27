# The one owner of CI proof keys and proof lookup (#83), shared by the plan job (.github/actions/ci-proof-plan, per-unit
# source keys) and the test legs (.github/actions/ci-test-reuse, per-test-project output keys). A proof is the
# proof-<key> artifact .github/actions/ci-proof-save uploads when a unit passes.
import hashlib, importlib.util, json, os, subprocess
from pathlib import Path

# The GitHub read's owner, eng/ledger-history.py (Prepare's self-contained history script).
_spec = importlib.util.spec_from_file_location("ledger_history",
                                               Path(__file__).resolve().parents[3] / "eng" / "ledger-history.py")
ledger_history = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger_history)
gh_api = ledger_history.gh_api


def run(*args, stdin=None):
    return subprocess.run(args, input=stdin, capture_output=True, encoding="utf-8", check=True).stdout


def load_yaml(path):
    return json.loads(run("yq", "-o=json", "-I=0", ".", path))


def obj(path):  # the git object id of a file or directory at HEAD ("" when it does not exist)
    r = subprocess.run(["git", "rev-parse", "--verify", "--quiet", "HEAD:" + path], capture_output=True, text=True)
    return r.stdout.strip() if r.returncode == 0 else ""


def sha(value):
    return hashlib.sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def tree_hash(skip):
    """The hash of every tracked file at HEAD (mode, object id, path) except the paths `skip` returns True for."""
    h = hashlib.sha256()
    for entry in subprocess.run(["git", "ls-tree", "-r", "-z", "--full-tree", "HEAD"], capture_output=True, check=True).stdout.split(b"\0"):
        if not entry:
            continue
        if skip(entry.split(b"\t", 1)[1].decode()):
            continue
        h.update(entry + b"\0")
    return h.hexdigest()


def local_uses(node, acc):
    if isinstance(node, dict):
        for k, v in node.items():
            if k == "uses" and isinstance(v, str) and v.startswith("./"):
                acc.add(v[2:].rstrip("/"))
            else:
                local_uses(v, acc)
    elif isinstance(node, list):
        for x in node:
            local_uses(x, acc)


def closure(paths):  # every local action / called workflow reached, with what they use in turn
    seen, stack = set(), list(paths)
    while stack:
        p = stack.pop()
        if p in seen:
            continue
        seen.add(p)
        acc = set()
        local_uses(load_yaml(p if p.endswith((".yml", ".yaml")) else p + "/action.yml"), acc)
        stack.extend(acc)
    return sorted(seen)


class Definitions:
    """A job's definition hash: its YAML block, the workflow's env/permissions/defaults, and every local action or called
    workflow it uses (by git object id)."""

    def __init__(self, workflow):
        self.wf = load_yaml(workflow)
        self.shared = {k: self.wf.get(k) for k in ("env", "permissions", "defaults")}
        self.cache = {}

    def __call__(self, job):
        if job not in self.cache:
            block = self.wf["jobs"][job]
            acc = set()
            local_uses(block, acc)
            self.cache[job] = sha({"job": block, "workflow": self.shared, "local": {p: obj(p) for p in closure(acc)}})
        return self.cache[job]

    def env(self, job):
        return {**(self.wf.get("env") or {}), **(self.wf["jobs"][job].get("env") or {})}


def per_attempt(units):
    """The names of the artifacts the CI units (.github/ci-units.yml, as read) mark `attempt: true`: each attempt that
    makes one uploads it as <name>-<attempt>."""
    return frozenset(artifact["name"] for unit in units for artifact in unit.get("artifacts") or [] if artifact.get("attempt"))


def newest_attempt(names, prefix, attempt):
    """The artifact (or downloaded folder) `<prefix>-<n>` with the highest n up to this attempt: a job a later attempt
    did not rerun keeps the file its own attempt wrote. eng/ci-record.py, the plan's probe outcome and the readers of an
    `attempt: true` artifact (.github/ci-units.yml) share it."""
    found = [int(name[len(prefix) + 1:]) for name in names
             if name.startswith(prefix + "-") and name[len(prefix) + 1:].isdigit()]
    found = [n for n in found if n <= attempt]
    return f"{prefix}-{max(found)}" if found else None


def live_artifacts(repo, run_id, api=None):
    """The names of the run's unexpired artifacts, or None when GitHub did not answer. The proof lookup (Lookup) and the
    CI record's reads of a run's artifacts (eng/ci-record.py, whose newest --run is the proof save's check of what it
    records, .github/actions/ci-proof-save) share it."""
    pages = (api or gh_api)(f"repos/{repo}/actions/runs/{run_id}/artifacts?per_page=100")
    return None if pages is None else {a["name"] for page in pages for a in page["artifacts"] if not a["expired"]}


def origin(hit):
    """Where a reused proof's result was produced: {run, attempt, sha} from its manifest, in origin.json's shape
    (eng/ledger-history.py origin). A field an older manifest does not record is None."""
    attempt = str(hit.get("attempt") or "")
    return ledger_history.origin(hit["run_id"], int(attempt) if attempt.isdigit() else None, hit.get("sha"))


def proof_prefix(probe):
    return "probe-proof-" if probe else "proof-"


class Lookup:
    """Finds the newest unexpired proof-<key> from this repository's workflow whose manifest is a pass of this unit and
    key, whose learned inputs still match and whose recorded artifacts still exist. Anything unreadable is a miss: the
    unit runs. It never guesses."""

    def __init__(self, workflow, work, job_env=None):
        env = os.environ
        self.workflow = workflow
        self.work = work
        self.job_env = job_env or (lambda: {})
        self.repo, self.repo_id, self.self_run = env["GITHUB_REPOSITORY"], int(env["GITHUB_REPOSITORY_ID"]), int(env["GITHUB_RUN_ID"])
        self.runs, self.run_artifacts = {}, {}

    def api(self, path):
        return gh_api(path)

    def ci_run(self, run_id):
        if run_id not in self.runs:
            r = self.api(f"repos/{self.repo}/actions/runs/{run_id}")
            self.runs[run_id] = bool(r) and r[0].get("path") == self.workflow and r[0]["repository"]["full_name"] == self.repo
        return self.runs[run_id]

    def artifacts_of(self, run_id):
        if run_id not in self.run_artifacts:
            self.run_artifacts[run_id] = live_artifacts(self.repo, run_id, self.api)
        return self.run_artifacts[run_id]

    def find(self, uid, key, *, probe_commit=None, required_artifacts=()):
        """(hit, note): hit is {run_id, attempt, sha, result, outputs, artifacts, dir} (dir: the downloaded proof) or
        None."""
        name = proof_prefix(probe_commit is not None) + key
        listing = self.api(f"repos/{self.repo}/actions/artifacts?name={name}&per_page=100")
        if listing is None:
            return None, "artifacts API did not answer"
        candidates = []
        for page in listing:
            for artifact in page["artifacts"]:
                workflow_run = artifact.get("workflow_run") or {}
                if artifact["expired"] or workflow_run.get("head_repository_id") != self.repo_id:
                    continue
                if workflow_run.get("id") in (None, self.self_run):
                    continue
                if probe_commit is not None and workflow_run.get("head_sha") != probe_commit:
                    continue
                candidates.append(artifact)
        candidates.sort(key=lambda artifact: artifact["created_at"], reverse=True)
        note = "no proof" if not candidates else "no acceptable proof"
        for a in candidates:
            run_id = a["workflow_run"]["id"]
            if not self.ci_run(run_id):
                print(f"{uid}: run {run_id} is not a {self.workflow} run of {self.repo}")
                continue
            dest = os.path.join(self.work, str(run_id), name)
            if subprocess.run(["gh", "run", "download", str(run_id), "--repo", self.repo, "-n", name, "-D", dest]).returncode != 0:
                print(f"{uid}: run {run_id}: {name} could not be downloaded")
                continue
            try:
                with open(os.path.join(dest, "manifest.json"), encoding="utf-8") as manifest:
                    m = json.load(manifest)
            except (OSError, ValueError) as e:
                print(f"{uid}: run {run_id}: unreadable manifest ({e})")
                continue
            if not isinstance(m, dict) or (m.get("unit"), m.get("key"), m.get("result"), str(m.get("run_id"))) != (uid, key, "success", str(run_id)):
                print(f"{uid}: run {run_id}: the manifest is not a pass of this unit and key")
                continue
            artifacts = m.get("artifacts", [])
            if not isinstance(artifacts, list) or any(not isinstance(artifact, str) for artifact in artifacts):
                print(f"{uid}: run {run_id}: unreadable artifact declaration")
                continue
            if probe_commit is not None and (
                m.get("event") != "workflow_dispatch" or m.get("sha") != probe_commit
                or m.get("probe_scope_key") != key
                or not set(required_artifacts).issubset(artifacts)
            ):
                print(f"{uid}: run {run_id}: probe scope, source or artifact declaration differs")
                continue
            # Inputs the unit learned on its passing run (the Rust gate's dep-info): each must still match.
            learned = m.get("learned") or {}
            if not isinstance(learned, dict) or any(
                not isinstance(learned.get(field, {}), dict) for field in ("files", "env")
            ):
                print(f"{uid}: run {run_id}: unreadable learned inputs")
                continue
            changed = [f for f, oid in learned.get("files", {}).items() if obj(f) != oid]
            if learned.get("env"):
                job_env = self.job_env()
                changed += ["$" + n for n, v in learned["env"].items() if str(job_env.get(n, "")) != v]
            if changed:
                print(f"{uid}: run {run_id}: learned inputs changed: {changed}")
                continue
            present = self.artifacts_of(run_id)
            missing = [n for n in artifacts if present is None or n not in present]
            if missing:
                print(f"{uid}: run {run_id}: its artifacts {missing} are gone")
                continue
            return {"run_id": str(run_id), "attempt": m.get("run_attempt"), "sha": m.get("sha"), "result": m["result"],
                    "outputs": m.get("outputs", {}), "artifacts": artifacts, "dir": dest}, "matching passing proof"
        return None, note
