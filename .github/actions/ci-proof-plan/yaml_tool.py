"""Resolve the version of yq pinned for probe request parsing."""
import functools
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parents[3]


def bash():
    """The bash that runs eng/download-pinned.sh: on Windows Git Bash, where eng/devsetup.ps1 finds it (Get-GitBash),
    never the bash.exe of Windows' own folders."""
    if platform.system() != "Windows":
        return "bash"
    for root in (os.environ.get("ProgramW6432"), os.environ.get("ProgramFiles")):
        if root and Path(root, "Git", "bin", "bash.exe").is_file():
            return str(Path(root, "Git", "bin", "bash.exe"))
    raise ValueError("yq downloads under Git Bash (Git for Windows); install it first")


@functools.cache
def pinned_yq(install=False):
    pins = json.loads((ROOT / "eng/dev-tools.json").read_text())
    version = pins["yq"]
    operating_system = platform.system().lower()
    arch = {"x86_64": "amd64", "amd64": "amd64", "arm64": "arm64", "aarch64": "arm64"}.get(platform.machine().lower())
    if operating_system == "windows":
        asset = "yq_windows_amd64.exe"
        base = Path(os.environ["LOCALAPPDATA"])
        executable = "yq.exe"
    else:
        asset = f"yq_{operating_system}_{arch}"
        base = Path(os.environ.get("XDG_DATA_HOME", Path.home() / ".local/share"))
        executable = "yq"
    checksum = pins.get(asset + "-sha256")
    if not checksum:
        raise ValueError(f"no pinned yq release for {operating_system} {arch}")
    path = base / "denice-dev" / "yq" / version / executable
    on_path = shutil.which("yq")
    if on_path:
        result = subprocess.run([on_path, "--version"], capture_output=True, text=True)
        if result.returncode == 0 and "mikefarah/yq" in result.stdout and re.search(
            rf"\bversion v{re.escape(version)}\s*$", result.stdout
        ):
            return on_path
    if path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == checksum:
        return str(path)
    if not install:
        script = "eng/devsetup.ps1" if operating_system == "windows" else "eng/devsetup.sh"
        raise ValueError(f"yq v{version} is required. Run {script} install probe")
    path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=path.parent) as work:
        # Our copy first, then the project's release, kept only when its SHA-256 is the eng/dev-tools.json pin.
        download = Path(work, executable)
        subprocess.run([bash(), (ROOT / "eng/download-pinned.sh").as_posix(), "--tool", asset, download.as_posix()],
                       check=True, stdout=subprocess.DEVNULL)
        download.chmod(0o755)
        os.replace(download, path)
    return str(path)


def _run(*args, stdin=None):
    return subprocess.run(args, input=stdin, capture_output=True, encoding="utf-8", check=True).stdout


def read_yaml(text, name, error=ValueError, anchors=False):
    """One YAML document as JSON values, with duplicate keys, aliases, anchors, custom tags and merge keys refused.
    Each refusal raises `error` naming `name`. `anchors` allows anchors and their aliases, expanded, for a file of this
    repository's own that names one list several times (.github/ci-units.yml: the Rust gate's inputs); custom tags and
    merge keys stay refused."""
    def pairs(items):
        value = {}
        for key, item in items:
            if key in value:
                raise error(f"{name}: duplicate YAML key {key!r}")
            value[key] = item
        return value

    try:
        yq = pinned_yq()
    except ValueError as problem:
        raise error(str(problem)) from problem
    allowed = ("!!map", "!!seq", "!!str", "!!int", "!!bool", "!!null")
    try:
        # Inspect keys as well as values before yq expands aliases or merges on JSON export.
        tags = _run(yq, "-o=json", "-I=0", '... | [kind, tag, anchor]', "-", stdin=text)
        for line in tags.splitlines():
            kind, tag, anchor = json.loads(line)
            if not anchors and (kind == "alias" or anchor):
                raise error(f"{name}: YAML aliases, anchors, custom tags and merge keys are not supported")
            # An alias node carries no tag of its own (yq gives ""): what it names is the anchored node, checked where
            # it is defined. A merge key's `<<` is tagged !!merge, so it stays refused.
            if tag not in allowed and not (anchors and kind == "alias" and tag == ""):
                raise error(f"{name}: YAML custom tags and merge keys are not supported" if anchors else
                            f"{name}: YAML aliases, anchors, custom tags and merge keys are not supported")
        return json.loads(_run(yq, "-o=json", "-I=0", ".", "-", stdin=text), object_pairs_hook=pairs)
    except subprocess.CalledProcessError as problem:
        # yq names the line: "Error: bad file '-': yaml: line 3: did not find expected key".
        detail = problem.stderr.strip().rpartition("yaml: ")[2] if problem.stderr else ""
        raise error(f"{name}: expected one valid YAML document" + (f" ({detail})" if detail else "")) from problem
    except json.JSONDecodeError as problem:
        raise error(f"{name}: expected one valid YAML document") from problem


if __name__ == "__main__":
    try:
        print(pinned_yq(install=True))
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
