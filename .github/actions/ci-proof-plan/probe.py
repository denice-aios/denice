"""Read the probe request and select units from the ordinary CI catalog."""
import collections
import json
from pathlib import PurePosixPath
import re
import subprocess

from proofs import run
import yaml_tool
from yaml_tool import pinned_yq


CATALOG = ".github/ci-units.yml"
WORKFLOW = ".github/workflows/ci.yml"
RUN_TYPES = {"pr": "working", "fast": "fast", "dev": "dev", "main": "main",
             "all": "main", "selected": "working"}
SYSTEMS = {
    "osx-arm64": ("macos/osx-arm64", "macos/osx-arm64", "macos"),
    "osx-x64": ("macos/osx-x64", "macos/osx-x64", None),
    "win-x64": ("windows", "windows", "gpu-windows"),
    "win-arm64": ("windows", "target-tests/win-arm64", None),
    "linux-x64": ("linux", "target-tests/linux-x64", "gpu-linux"),
    "linux-arm64": ("linux", "linux", None),
}
GPU_TARGETS = {"gpu-linux": "linux-x64", "gpu-windows": "win-x64"}
SYSTEM_NAMES = (*SYSTEMS, *GPU_TARGETS)


def target_of(system):
    """The target (RID) a selectable system name runs on: a hosted system is its RID, a GPU system its GPU_TARGETS RID."""
    return GPU_TARGETS.get(system, system)


# A target (RID) and the operating system a build's record names for it (plan.json and ci-record.json: system).
RID = re.compile(r"(?P<os>osx|win|linux)-(?:x64|arm64)")
SYSTEM_OF_RID = {"osx": "macos", "win": "windows", "linux": "linux"}
OPERATING_SYSTEMS = {"macos", "windows", "linux"}
# A pull request's own additions to its run: one line `CI: +name +name ...` in its description (Tim, 2026-12-09: "I want
# the PRs to specify this without A physical cange to the CI.yaml script becuase that needs to be conssitent all the time.").
CI_LINE = re.compile(r"^[ \t]*CI:(.*)$", re.MULTILINE)
# Per-OS checks can use any selected runner of their OS. Per-target checks keep their own RID and runner.
CHECK_RUNNERS = {
    "macOS": (("osx-arm64", "macos-latest"), ("osx-x64", "macos-15-intel")),
    "Windows": (("win-x64", "windows-latest"), ("win-arm64", "windows-11-arm")),
    "Linux": (("linux-arm64", "ubuntu-24.04-arm"), ("linux-x64", "ubuntu-24.04")),
}
CHECKS = ("rust-gate", "requirements", "release-checks", "backmerge-checks", "devsetup-checks")
TEST_JOBS = {"tests", "target-tests", "coverage", "gpu-linux", "gpu-windows",
             "rust-gate", "release-checks", "backmerge-checks", "devsetup-checks"}
JOB_TYPES = {"build", "diagnostics", "gpu-proof-save", "requirements"} | TEST_JOBS
ELIGIBILITY = "Category!=GpuHardware&Category!=Proof"
POLICIES = ("fresh", "reuse")


class RequestError(ValueError):
    """A request was rejected before CI could schedule any work."""


def read_yaml(text, name):
    return yaml_tool.read_yaml(text, name, RequestError)


def mapping(value, fields, name):
    if not isinstance(value, dict):
        raise RequestError(f"{name}: expected a mapping")
    extra = value.keys() - fields
    if extra:
        raise RequestError(f"{name}: unknown key {min(extra)!r}")
    return value


def choice(value, choices, name):
    if not isinstance(value, str) or value not in choices:
        raise RequestError(f"{name}: expected {' | '.join(choices)}")
    return value


def string(value, name):
    if not isinstance(value, str) or not value.strip() or any(ord(char) < 32 for char in value):
        raise RequestError(f"{name}: expected a nonempty string without control characters")
    return value


def string_list(value, name):
    if not isinstance(value, list) or not value:
        raise RequestError(f"{name}: expected a nonempty list")
    return list(dict.fromkeys(string(item, name) for item in value))


def schema_version(value, name):
    if type(value.get("version")) is not int or value["version"] != 1:
        raise RequestError(f"{name}.version: expected integer 1")


def set_mode(value, key, name):
    if isinstance(value, str):
        return choice(value, ("default", "none"), name), []
    return "override", string_list(mapping(value, {key}, name).get(key), f"{name}.{key}")


def read_request(text):
    request = mapping(read_yaml(text, "request"), {
        "version", "source", "run-type", "systems", "tests", "diagnostics", "jobs", "results", "work",
    }, "request")
    schema_version(request, "request")
    source = mapping(request.get("source"), {"ref"}, "source")
    source_ref = string(source.get("ref"), "source.ref")
    run_type = choice(request.get("run-type"), RUN_TYPES, "run-type")
    systems = request.get("systems", "default")
    if systems != "default":
        systems = string_list(systems, "systems")
        for system in systems:
            choice(system, SYSTEM_NAMES, "systems")
    tests = set_mode(request.get("tests", "default"), "filters", "tests")
    diagnostics = set_mode(request.get("diagnostics", "default"), "scripts", "diagnostics")
    jobs = request.get("jobs", "default")
    jobs = {} if jobs == "default" else mapping(jobs, {"execution", "overrides"}, "jobs")
    policy = choice(jobs.get("execution", "fresh"), POLICIES, "jobs.execution")
    overrides = mapping(jobs.get("overrides", {}), JOB_TYPES, "jobs.overrides")
    for name, value in overrides.items():
        field = f"jobs.overrides.{name}"
        value = mapping(value, {"selection", "execution"}, field)
        selection = choice(value.get("selection", "inherit"), ("inherit", "include", "exclude"), field + ".selection")
        if "execution" in value:
            choice(value["execution"], POLICIES, field + ".execution")
        if selection == "exclude" and ("execution" in value or name == "build"):
            raise RequestError(f"{field}: excluded work cannot require execution or exclude a required build")
    results = mapping(request.get("results", {}), {"wait", "directory"}, "results")
    wait = results.get("wait", True)
    if type(wait) is not bool:
        raise RequestError("results.wait: expected true or false")
    directory = results.get("directory")
    if directory is not None:
        string(directory, "results.directory")
    # The issue this probe works on (`work: {issue: <n>}`), kept in plan.json and probe-outcome.json.
    work = request.get("work")
    if work is not None:
        issue = mapping(work, {"issue"}, "work").get("issue")
        if type(issue) is not int or issue < 1:
            raise RequestError("work.issue: expected a positive integer issue number")
        work = {"issue": issue}
    # Naming a GPU system selects its work: its hardware tests, its diagnostics recording, or both.
    if run_type == "selected" and (systems == "default" or not (
        any(spec.get("selection") == "include" for spec in overrides.values())
        or tests[0] == "override" or diagnostics[0] == "override"
        or any(system in GPU_TARGETS for system in systems)
    )):
        raise RequestError("selected requires an explicit system list and an optional job, filter or diagnostics selection")
    return {
        "source_ref": source_ref, "run_type": run_type, "systems": systems, "tests": tests,
        "diagnostics": diagnostics, "policy": policy, "overrides": overrides,
        "results": {"wait": wait, "directory": directory}, "work": work,
    }


class Source:
    """Read blob bytes from the pinned Git tree, including when the local checkout differs."""
    def __init__(self, commit):
        self.commit = commit

    def file(self, path):
        string(path, "file path")
        clean = PurePosixPath(path)
        if (clean.is_absolute() or clean.as_posix() != path or "\\" in path
                or any(part in (".", "..", ".git") for part in clean.parts)):
            raise RequestError(f"{path!r}: expected a repository-relative file path")
        entry = run("git", "ls-tree", "-z", "--full-tree", self.commit, "--", f":(literal){path}").rstrip("\0")
        if not entry or not entry.startswith(("100644 blob ", "100755 blob ")):
            raise RequestError(f"{path!r}: expected a tracked regular file in commit {self.commit}")
        identity, _ = entry.split("\t", 1)
        oid = identity.split()[2]
        return oid, run("git", "cat-file", "blob", oid)

    def catalog(self):
        try:
            self.file("eng/probe.py")
            _, workflow = self.file(WORKFLOW)
            _, catalog = self.file(CATALOG)
        except RequestError as error:
            raise RequestError(f"{self.commit} predates the CI probe tooling: {error}") from error
        yq = pinned_yq()
        definition = json.loads(run(yq, "-o=json", "-I=0", ".", "-", stdin=workflow))
        if "probe_request" not in (definition["on"].get("workflow_dispatch") or {}).get("inputs", {}):
            raise RequestError(f"{self.commit} does not contain a dispatchable CI probe workflow")
        return json.loads(run(yq, "-o=json", "-I=0", ".", "-", stdin=catalog))


def checked_filter(value, field):
    # VSTest uses & and | to join conditions, with parentheses for grouping. A bare value selects by FQN.
    atom = re.compile(r"(?:[\w.]+\s*(?:!=|!~|=|~)\s*)?((?:\\[()&|=!~\\]|[^()&|=!~\\])+)", re.ASCII)
    depth, operand, index = 0, True, 0
    while index < len(value):
        char = value[index]
        match = atom.match(value, index) if operand and char not in " ()&|" else None
        if char == " ":
            index += 1
            continue
        if match and match.group(1).strip():
            index = match.end()
            operand = False
            continue
        if char == "(" and operand:
            depth += 1
        elif char == ")" and not operand and depth:
            depth -= 1
        elif char in "&|" and not operand:
            operand = True
        else:
            break
        index += 1
    if index != len(value) or depth or operand:
        raise RequestError(f"{field}: invalid VSTest filter {value!r}")
    return value


def test_files(paths, source):
    identities, filters = {}, set()
    for path in paths:
        oid, text = source.file(path)
        data = mapping(read_yaml(text, path), {"version", "filters"}, path)
        schema_version(data, path)
        for value in string_list(data.get("filters"), f"{path}.filters"):
            filters.add(checked_filter(value.strip(), f"{path}.filters"))
        identities[path] = oid
    return identities, sorted(filters)


def diagnostics_files(mode, paths, source):
    if mode == "default":
        _, name = source.file("diagnostics/this-build")
        paths = [f"diagnostics/{name.strip()}"]
    return {path: source.file(path)[0] for path in paths}


def effective_filter(eligible, filters):
    if not filters:
        return eligible
    return f"({eligible})&(" + "|".join(f"({value})" for value in filters) + ")"


def system_of(target):
    """The operating system of a target (RID), or None for a value that is no target."""
    rid = RID.fullmatch(target) if isinstance(target, str) else None
    return SYSTEM_OF_RID[rid["os"]] if rid else None


def located(target):
    """{system, target} of work done or left out for a target, both None for work that names none."""
    return {"system": system_of(target), "target": target}


def place(job, matrix, units):
    """(system, target) of a workflow job, or of a CI unit of that job (`matrix` its values, None for none), from the CI
    units (`units`) and fixed tables only, never a name: the target from the leg's `rid` or `target` value; for a job of
    a CI unit with no matrix, the target of the unit whose upstream it is that names a target (windows: coverage/win-x64);
    for a GPU check and its called jobs, its GPU target (GPU_TARGETS). The system follows from the target, else from the
    leg's `os` value. Both None for a job that names neither."""
    values = matrix or {}
    target = values.get("rid") or values.get("target")
    if target is None and matrix is None:
        own = [unit["id"] for unit in units if unit["job"] == job and "matrix" not in unit]
        named = [unit["matrix"]["target"] for unit in units if len(own) == 1 and own[0] in unit.get("upstream", [])
                 and "target" in (unit.get("matrix") or {})]
        target = named[0] if len(named) == 1 else GPU_TARGETS.get(job)
    if system_of(target):
        return system_of(target), target
    system = str(values.get("os", "")).lower()
    return (system if system in OPERATING_SYSTEMS else None), None


def built_targets(job, matrix, planned):
    """The targets a plan records a job built when the job runs a probe's build unit: that unit's scope.rids, the one
    scope that names rids (resolve, `add(uid, "build", {"rids": rids})`); None for a matrix leg, or when no unit of the
    job in `planned` (the plan's units) has rids (an ordinary run's units record no scope)."""
    if matrix is not None:
        return None
    built = [unit["scope"]["rids"] for unit in planned if unit.get("job") == job and unit.get("matrix") is None
             and isinstance((unit.get("scope") or {}).get("rids"), list)]
    return sorted({rid for rids in built for rid in rids}) if built else None


def placed(job, matrix, units, planned):
    """(system, target) of a job or unit (place), but for a job that runs a probe's build unit, whose target is what the
    plan records it built (built_targets): the one rid it built; place's target when that is one of several it built;
    else None, never a guess. Probe 1674's linux job built linux-x64 only, where place says linux-arm64 from the CI
    units."""
    system, target = place(job, matrix, units)
    built = built_targets(job, matrix, planned)
    if built is None:
        return system, target
    target = built[0] if len(built) == 1 else target if target in built else None
    return system_of(target) or system, target


def resolve(request, catalog, source):
    run_type = request["run_type"]
    stage = RUN_TYPES[run_type]
    baseline = run_type != "selected"
    default_systems = request["systems"] == "default"
    selected = set(SYSTEMS if default_systems else request["systems"])
    hosted_targets = selected & SYSTEMS.keys()
    overrides = request["overrides"]
    test_mode, filter_paths = request["tests"]
    diagnostic_mode, scripts = request["diagnostics"]
    for name in sorted(TEST_JOBS & overrides.keys()):
        if test_mode == "none" and overrides[name].get("selection") == "include":
            raise RequestError(f"{name} cannot be included with tests: none")
    # Each entry left out, with why, and the target it was left out for (omitted_places: located, None for an entry that
    # names no single target, such as coverage or diagnostics as a whole): plan.json records both.
    omitted, omitted_places = {}, {}
    units = {}
    available = {u["id"]: u for u in catalog}
    selection = lambda name: overrides.get(name, {}).get("selection", "inherit")

    def omit(name, reason, target=None):
        omitted[name] = reason
        omitted_places[name] = located(target)

    def include(name, default):
        control = selection(name)
        if test_mode == "none" and name in TEST_JOBS:
            if control == "include":
                raise RequestError(f"{name} cannot be included with tests: none")
            omit(name, "tests: none")
            return False
        return control == "include" or (control == "inherit" and default)

    def add(uid, kind, scope=None, *, upstream=(), artifacts=(), extra=None):
        base = available[uid]
        work = dict(base)
        key = uid if kind == base["job"] else f"{kind}/{uid}"
        work.update(id=key, ci_unit=uid, upstream=list(upstream), artifacts=list(artifacts), kind=kind,
                    execution=overrides.get(kind, {}).get("execution", request["policy"]),
                    selection="explicit include" if selection(kind) == "include" else
                              "required prerequisite" if kind in {"build", "linux-media"} else "inherited or selected by system",
                    scope=scope or {})
        work.update(extra or {})
        # Probe scheduling never signs, forces an already-restored complete producer, or participates in PR gates.
        for field in ("signs", "forces", "stages", "gate"):
            work.pop(field, None)
        units[key] = work
        return key

    gpu_tests = {}
    for gpu, rid in GPU_TARGETS.items():
        default_gpu = (gpu in selected or (default_systems and in_stage(available[gpu], stage))
                       or (selection("gpu-proof-save") == "include" and rid in hosted_targets))
        gpu_tests[gpu] = include(gpu, default_gpu)
        if gpu in omitted:
            # Only the machine's hardware tests are off. Its diagnostics recording is decided separately below.
            omitted_places.pop(gpu)
            omit(f"tests/{gpu}", omitted.pop(gpu), rid)
        if gpu_tests[gpu]:
            selected.update((gpu, rid))
        elif gpu in selected:
            selected.add(rid)
    test_ids, filters = test_files(filter_paths, source)
    if diagnostic_mode == "none" and selection("diagnostics") == "include":
        raise RequestError("diagnostics cannot be included with diagnostics: none")
    wants_diagnostics = diagnostic_mode != "none" and (
        selection("diagnostics") == "include" or (selection("diagnostics") == "inherit" and
        (baseline or diagnostic_mode == "override" or any(gpu in selected for gpu in GPU_TARGETS))))
    if diagnostic_mode == "override" and selection("diagnostics") == "exclude":
        raise RequestError("diagnostics.scripts conflicts with jobs.overrides.diagnostics.selection: exclude")
    diagnostics = {}
    if wants_diagnostics:
        # Record the explicit hosted systems and any graphics system selected for hardware tests.
        recording_targets = hosted_targets | {rid for gpu, rid in GPU_TARGETS.items() if gpu in selected}
        for rid in sorted(recording_targets):
            unit = SYSTEMS[rid][2]
            if unit:
                diagnostics[unit] = rid
            elif diagnostic_mode == "override" or selection("diagnostics") == "include":
                raise RequestError(f"diagnostics recording is unavailable for {rid}")
            else:
                omit(f"diagnostics/{rid}", "the normal CI job has no recording on this system", rid)
        if not diagnostics and (diagnostic_mode == "override" or selection("diagnostics") == "include"):
            raise RequestError("the selected systems have no supported diagnostics recording path")
    else:
        omit("diagnostics", "disabled or outside the selected jobs")
    script_ids = diagnostics_files(diagnostic_mode, scripts, source) if diagnostics else {}
    selected.update(unit for unit in diagnostics if unit in GPU_TARGETS)
    if any(gpu in selected and not gpu_tests[gpu] and gpu not in diagnostics for gpu in GPU_TARGETS):
        raise RequestError("a selected GPU system requires hardware tests or a diagnostics recording")

    builds = collections.defaultdict(list)
    for rid in sorted(selected & SYSTEMS.keys()):
        builds[SYSTEMS[rid][0]].append(rid)
    build_ids, media_keys = {}, {}
    for rid in sorted(selected & {"linux-x64", "linux-arm64"}):
        uid = f"linux-media/{rid}"
        retained = [a["name"] for a in available[uid]["artifacts"]]
        media_keys[rid] = add(uid, "linux-media", artifacts=retained, extra={"execution": overrides.get("build", {}).get("execution", request["policy"])})
    for uid, rids in builds.items():
        name = "probe-build-" + uid.replace("/", "-")
        artifacts = [name, f"build-log-{name}"] + [f"diagnostics-layout-{rid}" for rid in rids if
                              rid in ("linux-x64", "win-x64")]
        build_ids[uid] = add(uid, "build", {"rids": rids}, upstream=[media_keys[r] for r in rids if r in media_keys],
                             artifacts=artifacts)

    tests = {}
    for rid in sorted(hosted_targets):
        build_unit, test_unit, _ = SYSTEMS[rid]
        kind = "target-tests" if test_unit.startswith("target-tests/") else "tests"
        base = available[test_unit]
        test_default = baseline or test_mode == "override" or selection("coverage") == "include"
        # A specific selection and execution policy inherits each field independently from tests.
        test_enabled = include(kind, include("tests", test_default))
        if not test_enabled:
            omit(f"tests/{rid}", "disabled or outside the selected jobs", rid)
            continue
        policy = overrides.get(kind, {}).get("execution", overrides.get("tests", {}).get("execution", request["policy"]))
        eligibility = base.get("matrix", {}).get("filter", ELIGIBILITY)
        scope = {"rid": rid, "filter": effective_filter(eligibility, filters), "filter_files": test_ids, "filtered": bool(filters)}
        # Its coverage for the coverage leg, unless filters leave tests out, and its evidence (the leg's test catalogs and
        # results, `ledger: true`), by the CI units' names: the job uploads the evidence as <name>-<attempt> (`attempt:
        # true`), which plan.py pins and its proof save records from these names (plan.py made, attempt_artifacts).
        artifacts = [artifact["name"] for artifact in base["artifacts"]
                     if artifact.get("ledger") or (not filters and artifact["for"] == f"coverage/{rid}")]
        tests[rid] = add(test_unit, kind, scope, upstream=(build_ids[build_unit],), artifacts=artifacts,
                         extra={"execution": policy})
    if selection("target-tests") == "include" and not any(
        SYSTEMS[rid][1].startswith("target-tests/") for rid in hosted_targets
    ):
        raise RequestError("target-tests needs linux-x64 or win-arm64 in systems")
    if selection("tests") == "include" and not (tests or any(gpu_tests.values())):
        raise RequestError("tests has no compatible selected system")
    if filters and not tests and not any(gpu_tests.values()):
        raise RequestError("tests.filters selected no compatible test jobs")
    if include("coverage", baseline):
        if filters or not tests or tests.keys() != hosted_targets:
            if selection("coverage") == "include":
                raise RequestError("coverage requires full tests on every selected build target")
            omit("coverage", "full test evidence is unavailable")
        else:
            for rid, test_unit in tests.items():
                add(f"coverage/{rid}", "coverage", upstream=(test_unit,))
    # A per-target check leg (a matrix of its own rid and runner, no os: rust-gate's, one per target) runs when its
    # target is selected, on its own runner. A per-OS check leg (os: devsetup-checks') runs on the runner of a selected
    # system of its OS (CHECK_RUNNERS), and one whose matrix also names a target (rid) takes that runner's target with
    # it, so its matrix values, DENICE_EXPECT_RID, the rust-coverage-<rid>.json it writes and the record's place() all
    # name the system it ran on.
    runners = {os: select_runner(selected, *choices) for os, choices in CHECK_RUNNERS.items()}
    for check in CHECKS:
        if not include(check, baseline):
            continue
        for unit in catalog:
            if unit["job"] != check:
                continue
            matrix = unit.get("matrix")
            extra = {}
            if matrix and "rid" in matrix and "os" not in matrix:
                if matrix["rid"] not in selected:
                    continue
            elif matrix:
                chosen = runners[matrix["os"]]
                if not chosen:
                    continue
                rid, runner = chosen
                extra["matrix"] = dict(matrix, runner=runner, **({"rid": rid} if "rid" in matrix else {}))
            add(unit["id"], check, artifacts=[a["name"] for a in unit.get("artifacts", [])], extra=extra)

    for gpu, enabled in gpu_tests.items():
        if enabled:
            rid = GPU_TARGETS[gpu]
            upstream = [build_ids[SYSTEMS[rid][0]]]
            if rid in media_keys:
                upstream.append(media_keys[rid])
            add(gpu, gpu, {"rid": rid, "filter": effective_filter("Category=GpuHardware", filters),
                           "filter_files": test_ids, "filtered": bool(filters)}, upstream=upstream,
                artifacts=[f"probe-{gpu}-evidence"])
    for job, rid in diagnostics.items():
        uid = SYSTEMS[rid][0] if job == "macos" else job
        add(uid, "diagnostics", {"rid": rid, "scripts": script_ids}, upstream=(build_ids[SYSTEMS[rid][0]],),
            artifacts=[f"diagnostics-{job.removeprefix('gpu-')}"])
    save_gpu = include("gpu-proof-save", any(gpu_tests.values()))
    if save_gpu and not any(gpu_tests.values()):
        raise RequestError("gpu-proof-save requires an included hardware-test job")

    # The selected systems as targets (RIDs: plan.json `systems`, ci-record.json source.probe.systems): a GPU system is
    # its RID; which GPU work ran or was left out is each unit's and omitted entry's own target (placed, omit).
    return {
        "commit": source.commit, "stage": stage, "run_type": run_type,
        "channel": {"fast": "fast", "dev": "dev", "main": "", "all": ""}.get(run_type, "pr-0"),
        "units": list(units.values()), "systems": sorted({target_of(system) for system in selected}), "test_mode": test_mode,
        "omitted": omitted, "omitted_places": omitted_places, "gpu_proof_save": overrides.get("gpu-proof-save", {}).get("execution", request["policy"]) if save_gpu else "",
        "version_tests": bool(tests) and (baseline or selection("tests") == "include"), "work": request["work"],
    }


def in_stage(unit, stage):
    """A unit with `stages:` runs by default only on those stages; one without, on every stage."""
    return "stages" not in unit or stage in unit["stages"]


def read_ci_line(body):
    """The system names a pull request description's `CI: +name +name ...` line adds (none without a line)."""
    lines = CI_LINE.findall(body or "")
    if len(lines) > 1:
        raise RequestError("the pull request description has more than one CI: line")
    names = []
    for token in lines[0].split() if lines else ():
        if not token.startswith("+") or token[1:] not in SYSTEM_NAMES:
            raise RequestError(f"CI line: {token!r} is not one of " + " ".join("+" + name for name in SYSTEM_NAMES))
        names.append(token[1:])
    return list(dict.fromkeys(names))


def system_units(names, catalog):
    """The ordinary CI units the named systems add, with the units they need: a hosted system's build, its tests, its
    coverage and the check legs on its runner (CHECK_RUNNERS); a GPU system's job and its x64 system (as a probe resolves
    them)."""
    available = {unit["id"]: unit for unit in catalog}
    pending = []
    for name in names:
        rid = target_of(name)
        if name in GPU_TARGETS:
            pending.append(name)
        pending += [*SYSTEMS[rid][:2], f"coverage/{rid}"]
        for unit in catalog:
            matrix = unit.get("matrix") or {}
            if unit["job"] in CHECKS and (matrix.get("rid") == rid or
                                          (rid, matrix.get("runner")) in CHECK_RUNNERS.get(matrix.get("os"), ())):
                pending.append(unit["id"])
    units = set()
    while pending:
        uid = pending.pop()
        if uid in available and uid not in units:
            units.add(uid)
            pending += available[uid].get("upstream", [])
    return units


def select_runner(systems, *choices):
    """The first (rid, runner) of the choices whose rid is one of the systems, or None."""
    return next(((rid, runner) for rid, runner in choices if rid in systems), None)
