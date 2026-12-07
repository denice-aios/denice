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
import urllib.request


@functools.cache
def pinned_yq(install=False):
    pins = json.loads((Path(__file__).resolve().parents[3] / "eng/dev-tools.json").read_text())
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
    url = f"https://github.com/mikefarah/yq/releases/download/v{version}/{asset}"
    with tempfile.TemporaryDirectory(dir=path.parent) as work:
        download = Path(work, executable)
        urllib.request.urlretrieve(url, download)
        if hashlib.sha256(download.read_bytes()).hexdigest() != checksum:
            raise ValueError(f"yq release file {asset} has a different SHA256 from eng/dev-tools.json")
        download.chmod(0o755)
        os.replace(download, path)
    return str(path)


if __name__ == "__main__":
    try:
        print(pinned_yq(install=True))
    except (OSError, ValueError) as error:
        sys.exit(str(error))
