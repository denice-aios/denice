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


if __name__ == "__main__":
    try:
        print(pinned_yq(install=True))
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(str(error))
