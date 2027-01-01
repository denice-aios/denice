#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests the diagnostics identity sidecar, diagnostics-<os>.json. No Denice runs.

  - eng/write-diagnostics-sidecar.sh on its own, against a temporary git repository and install layout: every field, the
    pull request's head read from a pull_request event's payload (not the merge commit checked out), the checkout
    elsewhere, the script's features line, the blob of the script that ran, and the refusals (a features line in another
    form, a layout without exactly one version, a pull_request payload without a head), which leave no sidecar.
  - eng/run-diagnostics.sh with a fake loader in a fake linux-x64 layout, as CI calls it: a passing run and a failing one
    each leave a sidecar whose result is the .txt's RESULT, whose recording hash is the .mp4's, and whose script, version
    and commits are the run's own; run in place, as the GPU jobs call it, it downloads no published release beside the
    layout (the fake loader does, as the real one's update check would, unless the run turns it off), and a layout that
    already holds two versions is still refused.

Usage: eng/test-diagnostics-sidecar.py
"""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile
import textwrap
import unittest

ENG = Path(__file__).resolve().parent
REPO_ROOT = ENG.parent
WRITER = ENG / "write-diagnostics-sidecar.sh"
RUN = ENG / "run-diagnostics.sh"
VERSION = "0.2.104+abc1234"
# The GitHub variables the sidecar reads; each test sets the ones its case has.
GITHUB = ("GITHUB_RUN_ID", "GITHUB_RUN_ATTEMPT", "GITHUB_EVENT_NAME", "GITHUB_EVENT_PATH", "GITHUB_SHA")


def git(repository, *arguments):
    """Runs git in the repository and returns its output, failing the test when git fails."""
    return subprocess.run(["git", "-C", str(repository), *arguments], capture_output=True, text=True,
                          check=True).stdout.strip()


def environment(**github):
    """This process's environment without its GitHub variables, with the ones given."""
    env = {name: value for name, value in os.environ.items() if name not in GITHUB}
    env.update(github)
    return env


def layout(folder, *versions):
    """An install layout holding the versions given, each an empty versions/<version> folder."""
    for version in versions:
        Path(folder, "versions", version).mkdir(parents=True)
    return folder


class WriterTests(unittest.TestCase):
    def setUp(self):
        self.work = tempfile.TemporaryDirectory()
        self.addCleanup(self.work.cleanup)
        self.repository = Path(self.work.name, "repository")
        (self.repository / "diagnostics").mkdir(parents=True)
        git(self.repository, "init", "--quiet")
        git(self.repository, "config", "user.email", "test@example.invalid")
        git(self.repository, "config", "user.name", "test")
        git(self.repository, "config", "commit.gpgsign", "false")
        self.write_script("language: denice-script/1\nfeatures: [410, 411]\nrun:\n- end:\n")
        git(self.repository, "add", ".")
        git(self.repository, "commit", "--quiet", "-m", "script")
        self.checkout = git(self.repository, "rev-parse", "HEAD")
        self.layout = layout(Path(self.work.name, "layout"), VERSION)
        self.recording = Path(self.work.name, "diagnostics-linux.mp4")
        self.recording.write_bytes(b"recording" * 300)
        self.sidecar = Path(self.work.name, "diagnostics-linux.json")

    def write_script(self, text):
        (self.repository / "diagnostics" / "restore-tabs.yaml").write_text(text, encoding="utf-8")

    def write(self, result="PASS", install=None, **github):
        """Runs the writer; returns the finished process."""
        return subprocess.run(["bash", str(WRITER), str(self.sidecar), "linux", "linux-x64", str(self.repository),
                               "diagnostics/restore-tabs.yaml", str(install or self.layout), str(self.recording), result],
                              capture_output=True, text=True, check=False, env=environment(**github))

    def written(self, **arguments):
        """Runs the writer, requires it to succeed, and returns the sidecar."""
        run = self.write(**arguments)
        self.assertEqual(run.returncode, 0, run.stderr)
        return json.loads(self.sidecar.read_text(encoding="utf-8"))

    def refused(self, message, **arguments):
        """Runs the writer, requires it to refuse with the message, and requires no sidecar."""
        run = self.write(**arguments)
        self.assertEqual(run.returncode, 2, run.stderr)
        self.assertIn(message, run.stderr)
        self.assertEqual(list(Path(self.work.name).glob("diagnostics-linux.json*")), [])

    def test_a_pull_request_run_names_the_pull_requests_head_and_every_field(self):
        head = "a" * 40
        payload = Path(self.work.name, "event.json")
        payload.write_text(json.dumps({"pull_request": {"number": 501, "head": {"sha": head}, "base": {"sha": "b" * 40}}}))
        sidecar = self.written(GITHUB_RUN_ID="123456", GITHUB_RUN_ATTEMPT="2", GITHUB_EVENT_NAME="pull_request",
                               GITHUB_EVENT_PATH=str(payload), GITHUB_SHA="c" * 40)
        self.assertEqual(sidecar, {
            "os": "linux", "rid": "linux-x64", "script": "diagnostics/restore-tabs.yaml",
            "script_blob": git(self.repository, "rev-parse", "HEAD:diagnostics/restore-tabs.yaml"),
            "features": [410, 411], "version": VERSION, "run_id": 123456, "run_attempt": 2, "event": "pull_request",
            "head_sha": head, "checkout_sha": self.checkout,
            "recording_sha256": hashlib.sha256(self.recording.read_bytes()).hexdigest(), "result": "PASS"})

    def test_a_push_names_the_checkout_as_its_head(self):
        sidecar = self.written(GITHUB_RUN_ID="7", GITHUB_RUN_ATTEMPT="1", GITHUB_EVENT_NAME="push")
        self.assertEqual((sidecar["event"], sidecar["head_sha"], sidecar["checkout_sha"]), ("push", self.checkout, self.checkout))

    def test_a_run_outside_github_actions_has_no_run_attempt_or_event(self):
        sidecar = self.written()
        self.assertEqual((sidecar["run_id"], sidecar["run_attempt"], sidecar["event"], sidecar["head_sha"]),
                         (None, None, None, self.checkout))

    def test_a_failed_run_without_a_recording_says_so(self):
        self.recording.unlink()
        sidecar = self.written(result="FAIL")
        self.assertEqual((sidecar["result"], sidecar["recording_sha256"]), ("FAIL", None))

    def test_a_script_that_names_no_features_has_none(self):
        self.write_script("language: denice-script/1\nrun:\n- end:\n")
        self.assertEqual(self.written()["features"], [])

    def test_the_blob_is_the_script_that_ran(self):
        self.write_script("language: denice-script/1\nfeatures: [412] # changed after the commit\nrun:\n- end:\n")
        sidecar = self.written()
        self.assertEqual(sidecar["features"], [412])
        self.assertEqual(sidecar["script_blob"], git(self.repository, "hash-object", "diagnostics/restore-tabs.yaml"))
        self.assertNotEqual(sidecar["script_blob"], git(self.repository, "rev-parse", "HEAD:diagnostics/restore-tabs.yaml"))

    def test_features_in_another_form_are_refused(self):
        self.write_script("language: denice-script/1\nfeatures:\n- 410\nrun:\n- end:\n")
        self.refused("names its Features as features: [<issue number>, ...]")

    def test_features_named_twice_are_refused(self):
        self.write_script("language: denice-script/1\nfeatures: [410]\nfeatures: [411]\nrun:\n- end:\n")
        self.refused("names features 2 times, not once")

    def test_a_layout_without_exactly_one_version_is_refused(self):
        self.refused("holds 2 versions", install=layout(Path(self.work.name, "two"), "0.2.1+a", "0.2.2+b"))
        self.refused("holds 0 versions", install=layout(Path(self.work.name, "none")))

    def test_a_pull_request_payload_without_a_head_is_refused(self):
        payload = Path(self.work.name, "event.json")
        payload.write_text(json.dumps({"pull_request": {"number": 501}}))
        self.refused("has no pull_request.head.sha", GITHUB_EVENT_NAME="pull_request", GITHUB_EVENT_PATH=str(payload))

    def test_a_result_other_than_pass_or_fail_is_refused(self):
        self.refused("the result is PASS or FAIL, not 'MAYBE'", result="MAYBE")


# The fake loader: writes a recording at --recording.outputPath and prints a run that meets eng/run-diagnostics.sh's
# checks for a script without a forced crash, or, with FAKE_FAIL set, ends at once with exit 1 and no recording. Like the
# real loader's background update check, unless --updates.enabled false is on its command line it puts the published
# release beside itself, as the Linux GPU run of PR 352 found 0.2.55+a5617b7 beside the build it ran.
PUBLISHED = "0.2.55+a5617b7"
FAKE_LOADER = textwrap.dedent("""\
    #!/usr/bin/env bash
    [ -z "${FAKE_FAIL:-}" ] || exit 1
    updates=true
    while [ $# -gt 0 ]; do
      [ "$1" != --recording.outputPath ] || video="$2"
      [ "$1" != --updates.enabled ] || updates="$2"
      shift
    done
    [ "$updates" = false ] || mkdir -p "$(dirname "$0")/versions/%s"
    head -c 4096 /dev/zero | tr '\\0' v > "$video"
    echo 'startup event=first-frame ms=1'
    echo 'startup owner lead status=Proven received=109440 heard-from=2000 misaligned-by=0 ms=2320'
    echo 'startup event=ready ms=2322'
    echo 'startup event=thump ms=2322'
    echo 'startup owner online attempt=1 boundary-frame=111440 boundary-ns=2321666666 transition-ms=2322 animation-turn-shown=true animation-behind-ms=8 animation-allowed-ms=33 lead-received=109440 lead-status=Proven evidence="mixer output: 232 cycles rendered" ms=2322'
    echo 'startup event=show-finished ms=2323'
    echo 'diagnostics step line=3 command="diagnostics.show card: os" state=Passed start-ms=2330 end-ms=2340'
    echo 'diagnostics run state=Passed stage="Run ended"'
    echo 'Renderer: 30 captured frames into the video at 1920x1080; 0 dropped'
    echo 'shutdown disposed=3 kept=0 failed=0 duration-ms=12'
    """).replace("%s", PUBLISHED)


class RunDiagnosticsTests(unittest.TestCase):
    SCRIPT = "diagnostics/show-os-and-chip.yaml"

    def setUp(self):
        self.work = tempfile.TemporaryDirectory()
        self.addCleanup(self.work.cleanup)
        self.layout = layout(Path(self.work.name, "layout"), VERSION)
        loader = self.layout / "denice"
        loader.write_text(FAKE_LOADER, encoding="utf-8")
        loader.chmod(0o755)
        self.out = Path(self.work.name, "out")

    def record(self, in_place=False, **fake):
        """Runs eng/run-diagnostics.sh on the fake layout as CI does; returns its exit code and the .txt's RESULT. In place:
        with no repository script, as the Linux and Windows GPU jobs call it, so the loader runs from the layout itself."""
        script = [] if in_place else [self.SCRIPT]
        run = subprocess.run(["bash", str(RUN), str(self.layout), "linux-x64", str(self.out), *script],
                             capture_output=True, text=True, check=False,
                             env=environment(GITHUB_RUN_ID="77", GITHUB_RUN_ATTEMPT="3", GITHUB_EVENT_NAME="push",
                                             GITHUB_SHA="d" * 40, **fake))
        result = (self.out / "diagnostics-linux.txt").read_text(encoding="utf-8").splitlines()[-1]
        return run.returncode, result, run.stdout + run.stderr

    def sidecar(self):
        return json.loads((self.out / "diagnostics-linux.json").read_text(encoding="utf-8"))

    def test_a_passing_run_leaves_a_sidecar_of_its_own_recording(self):
        code, result, output = self.record()
        self.assertEqual((code, result), (0, "RESULT: PASS"), output)
        checkout = git(REPO_ROOT, "rev-parse", "HEAD")
        self.assertEqual(self.sidecar(), {
            "os": "linux", "rid": "linux-x64", "script": self.SCRIPT,
            "script_blob": git(REPO_ROOT, "hash-object", self.SCRIPT), "features": [], "version": VERSION,
            "run_id": 77, "run_attempt": 3, "event": "push", "head_sha": checkout, "checkout_sha": checkout,
            "recording_sha256": hashlib.sha256((self.out / "diagnostics-linux.mp4").read_bytes()).hexdigest(),
            "result": "PASS"})

    def test_a_run_in_place_downloads_no_other_build_and_names_its_own_version(self):
        # With the update check on, the loader would put the published release beside the layout it runs from, and the
        # sidecar would refuse a layout of two versions: the run turns it off on its command line. The script in place is
        # this build's (diagnostics/this-build), whose own checks the fake loader's run need not meet: the sidecar is
        # written for a passing and a failing run alike. Either way the exit code, the .txt's result and the sidecar's
        # result agree exactly (0 and PASS, or 1 and FAIL), so a refused or broken run (exit 2) passes for neither.
        code, result, output = self.record(in_place=True)
        self.assertEqual(sorted(path.name for path in (self.layout / "versions").iterdir()), [VERSION],
                         "the run downloaded no other build beside the layout")
        sidecar = self.sidecar()
        self.assertIn((code, result, sidecar["result"]), ((0, "RESULT: PASS", "PASS"), (1, "RESULT: FAIL", "FAIL")), output)
        self.assertEqual(sidecar["version"], VERSION, output)

    def test_a_layout_that_already_holds_two_versions_is_still_refused(self):
        (self.layout / "versions" / PUBLISHED).mkdir()
        code, _, output = self.record(in_place=True)
        self.assertNotEqual(code, 0, output)
        self.assertIn("holds 2 versions", output)
        self.assertFalse((self.out / "diagnostics-linux.json").exists(), "a refused layout leaves no sidecar")

    def test_a_failing_run_leaves_a_sidecar_that_says_so(self):
        code, result, output = self.record(FAKE_FAIL="1")
        self.assertEqual((code, result), (1, "RESULT: FAIL"), output)
        sidecar = self.sidecar()
        self.assertEqual((sidecar["result"], sidecar["recording_sha256"], sidecar["script"]), ("FAIL", None, self.SCRIPT))


if __name__ == "__main__":
    unittest.main()
