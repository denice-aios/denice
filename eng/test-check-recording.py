#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests eng/check-recording.py on sidecars written for the purpose, against a temporary git repository whose history
is: base, then the pull request's head, then a later commit on top of it, and a side commit off base that does not
contain the head. The script runs as CI runs it, a separate process, and its printed problems and exit code are checked.

Usage: eng/test-check-recording.py
"""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parent / "check-recording.py"
WRITER = Path(__file__).resolve().parent / "write-diagnostics-sidecar.sh"
NOT_WRITTEN = "is not a sidecar eng/write-diagnostics-sidecar.sh writes: "
FEATURE = 482
PULL_REQUEST = 501
NOT_CONTAINED = f"the recording's build does not contain PR #{PULL_REQUEST}'s head"


def git(repository, *arguments):
    """Runs git in the repository and returns its output, failing the test when git fails."""
    return subprocess.run(["git", "-C", str(repository), *arguments], capture_output=True, text=True,
                          check=True).stdout.strip()


class CheckRecordingTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.work = tempfile.TemporaryDirectory()
        cls.repository = Path(cls.work.name, "repository")
        cls.repository.mkdir()
        git(cls.repository, "init", "--quiet", "--initial-branch=main")
        git(cls.repository, "config", "user.email", "test@example.invalid")
        git(cls.repository, "config", "user.name", "test")
        git(cls.repository, "config", "commit.gpgsign", "false")
        commit = lambda message: (git(cls.repository, "commit", "--quiet", "--allow-empty", "-m", message),
                                  git(cls.repository, "rev-parse", "HEAD"))[1]
        cls.base = commit("base")
        cls.head = commit("the pull request's head")
        cls.later = commit("a later commit on the head")
        git(cls.repository, "checkout", "--quiet", "-b", "side", cls.base)
        cls.side = commit("a side commit without the head")
        cls.recording = Path(cls.work.name, "diagnostics-linux.mp4")
        cls.recording.write_bytes(b"recording" * 200)

    @classmethod
    def tearDownClass(cls):
        cls.work.cleanup()

    def sidecar(self, **fields):
        """A sidecar as eng/write-diagnostics-sidecar.sh writes it, with the fields given replaced."""
        sidecar = {"os": "linux", "rid": "linux-x64", "script": "diagnostics/restore-tabs.yaml", "script_blob": "0" * 40,
                   "features": [FEATURE], "version": "0.2.104+abc1234", "run_id": 1, "run_attempt": 1,
                   "event": "pull_request", "head_sha": self.head, "checkout_sha": self.head,
                   "recording_sha256": hashlib.sha256(self.recording.read_bytes()).hexdigest(), "result": "PASS"}
        sidecar.update(fields)
        path = Path(self.work.name, f"sidecar-{self.id().rsplit('.', 1)[1]}.json")
        path.write_text(json.dumps(sidecar), encoding="utf-8")
        return path

    def check(self, sidecar, *arguments):
        """Runs the check; returns its exit code and printed lines."""
        run = subprocess.run([sys.executable, str(SCRIPT), str(sidecar), "--repository", str(self.repository), *arguments],
                             capture_output=True, text=True, check=False)
        return run.returncode, run.stdout.splitlines(), run.stderr

    def feature(self, sidecar, head=None):
        """Runs the Feature check against the pull request's head (or the head given)."""
        return self.check(sidecar, "--feature", str(FEATURE), "--pull-request", str(PULL_REQUEST),
                          "--head", head or self.head)

    def test_a_recording_of_the_pull_requests_head_passes(self):
        self.assertEqual(self.feature(self.sidecar())[:2], (0, []))

    def test_a_recording_of_a_descendant_of_the_head_passes(self):
        self.assertEqual(self.feature(self.sidecar(head_sha=self.later))[:2], (0, []))

    def test_a_recording_made_before_the_change_fails(self):
        self.assertEqual(self.feature(self.sidecar(head_sha=self.base))[:2], (1, [NOT_CONTAINED]))

    def test_a_recording_of_a_build_beside_the_head_fails(self):
        self.assertEqual(self.feature(self.sidecar(head_sha=self.side))[:2], (1, [NOT_CONTAINED]))

    def test_a_recording_whose_script_does_not_name_the_feature_fails(self):
        self.assertEqual(self.feature(self.sidecar(features=[410]))[:2],
                         (1, [f"the recording's script does not name Feature #{FEATURE}"]))

    def test_a_failed_recording_fails(self):
        self.assertEqual(self.feature(self.sidecar(result="FAIL"))[:2], (1, ["the recording's result is FAIL, not PASS"]))

    def test_every_problem_is_reported(self):
        code, lines, _ = self.feature(self.sidecar(result="FAIL", features=[], head_sha=self.base))
        self.assertEqual((code, lines), (1, ["the recording's result is FAIL, not PASS",
                                             f"the recording's script does not name Feature #{FEATURE}", NOT_CONTAINED]))

    def test_a_head_git_does_not_know_cannot_be_checked(self):
        code, lines, error = self.feature(self.sidecar(head_sha="f" * 40))
        self.assertEqual((code, lines), (2, []))
        self.assertIn("git cannot tell whether", error)

    def test_the_recording_the_sidecar_names_passes(self):
        self.assertEqual(self.check(self.sidecar(), "--recording", str(self.recording))[:2], (0, []))

    def test_another_recording_fails(self):
        code, lines, _ = self.check(self.sidecar(recording_sha256="0" * 64), "--recording", str(self.recording))
        self.assertEqual(code, 1)
        self.assertEqual(lines, [f"diagnostics-linux.mp4 is not the recording the sidecar names (sha256 {'0' * 64})"])

    def test_a_sidecar_without_a_recording_fails_the_recording_check(self):
        self.assertEqual(self.check(self.sidecar(recording_sha256=None), "--recording", str(self.recording))[:2],
                         (1, ["the sidecar names no recording"]))

    def test_a_missing_recording_cannot_be_checked(self):
        code, lines, error = self.check(self.sidecar(), "--recording", str(Path(self.work.name, "absent.mp4")))
        self.assertEqual((code, lines), (2, []))
        self.assertIn("cannot read ", error)

    def test_a_sidecar_without_a_field_cannot_be_checked(self):
        path = self.sidecar()
        sidecar = json.loads(path.read_text(encoding="utf-8"))
        del sidecar["head_sha"]
        path.write_text(json.dumps(sidecar), encoding="utf-8")
        code, lines, error = self.feature(path)
        self.assertEqual((code, lines), (2, []))
        self.assertIn("has no valid head_sha", error)

    def written(self, **github):
        """A sidecar eng/write-diagnostics-sidecar.sh writes of the recording, for a script in the repository that names
        the Feature, run from a layout holding one version, with only the GitHub variables given."""
        script = Path(self.repository, "diagnostics", "restore-tabs.yaml")
        script.parent.mkdir(exist_ok=True)
        script.write_text(f"features: [{FEATURE}]\n", encoding="utf-8")
        layout = Path(self.work.name, "layout")
        Path(layout, "versions", "0.2.104+abc1234").mkdir(parents=True, exist_ok=True)
        path = Path(self.work.name, f"written-{self.id().rsplit('.', 1)[1]}-{len(github)}.json")
        environment = {name: value for name, value in os.environ.items() if not name.startswith("GITHUB_")}
        run = subprocess.run(["bash", str(WRITER), str(path), "linux", "linux-x64", str(self.repository),
                              "diagnostics/restore-tabs.yaml", str(layout), str(self.recording), "PASS"],
                             capture_output=True, text=True, check=False, env={**environment, **github})
        self.assertEqual(run.returncode, 0, run.stderr)
        return path

    def test_a_sidecar_the_writer_writes_passes(self):
        """Every form the writer gives a field passes, null run, attempt and event outside GitHub Actions included."""
        for name, github in (("in GitHub Actions", {"GITHUB_RUN_ID": "77", "GITHUB_RUN_ATTEMPT": "3",
                                                     "GITHUB_EVENT_NAME": "push"}),
                             ("outside GitHub Actions", {})):
            with self.subTest(name):
                self.assertEqual(self.check(self.written(**github), "--recording", str(self.recording))[:2], (0, []))

    def test_a_field_the_writer_does_not_write_cannot_be_checked(self):
        code, lines, error = self.check(self.sidecar(token="secret"))
        self.assertEqual((code, lines), (2, []))
        self.assertIn(NOT_WRITTEN + "it has the field 'token', which eng/write-diagnostics-sidecar.sh does not write",
                      error)

    def test_a_sidecar_without_a_field_the_checks_do_not_read_cannot_be_checked(self):
        path = self.sidecar()
        sidecar = json.loads(path.read_text(encoding="utf-8"))
        del sidecar["event"]
        path.write_text(json.dumps(sidecar), encoding="utf-8")
        code, lines, error = self.check(path)
        self.assertEqual((code, lines), (2, []))
        self.assertIn(NOT_WRITTEN + "it has no valid event", error)

    def test_a_field_not_in_the_writer_s_form_cannot_be_checked(self):
        """One value of each kind of field in a form the writer never gives it."""
        for fields, wanted in (
                ({"os": "darwin"}, "its os 'darwin' is not macos, windows or linux"),
                ({"os": "macos"}, "its os 'macos' is not the system of its rid 'linux-x64'"),
                ({"rid": "linux-x86"}, "its rid 'linux-x86' is not a target such as osx-arm64"),
                ({"script": "diagnostics/../secrets.yaml"},
                 "its script 'diagnostics/../secrets.yaml' is not a script's path inside diagnostics/"),
                ({"head_sha": "A" * 40}, f"its head_sha '{'A' * 40}' is not a commit id"),
                ({"features": [str(FEATURE)]}, f"its features ['{FEATURE}'] is not a list of issue numbers"),
                ({"version": "versions/0.2.104"}, "its version 'versions/0.2.104' is not a version folder's name"),
                ({"run_attempt": "1"}, "its run_attempt '1' is not an attempt number or null"),
                ({"event": "Pull Request"}, "its event 'Pull Request' is not a GitHub event name or null"),
                ({"recording_sha256": "0" * 63}, f"its recording_sha256 '{'0' * 63}' is not a SHA-256 or null"),
                ({"result": "pass"}, "its result 'pass' is not PASS or FAIL")):
            with self.subTest(fields):
                code, lines, error = self.check(self.sidecar(**fields))
                self.assertEqual((code, lines), (2, []))
                self.assertIn(NOT_WRITTEN + wanted, error)

    def raw(self, content, name):
        """A sidecar file holding exactly the bytes given (json.dumps never names a field twice, so a sidecar that does
        is written as literal JSON text)."""
        path = Path(self.work.name, f"raw-{self.id().rsplit('.', 1)[1]}-{name}.json")
        path.write_bytes(content)
        return path

    def test_a_sidecar_naming_a_field_twice_cannot_be_checked(self):
        """json.loads keeps a repeated field's last value, but ci.yml copies the file's bytes, earlier value and all: a
        field named twice is refused even when its last value is valid, at any depth."""
        written = self.sidecar().read_bytes()
        for name, content, field in (("top-level", b'{"script": "SECRET-TOKEN", ' + written[1:], "script"),
                                     ("nested", b'{"token": {"a": 1, "a": 2}, ' + written[1:], "a")):
            with self.subTest(name):
                code, lines, error = self.check(self.raw(content, name), "--recording", str(self.recording))
                self.assertEqual((code, lines), (2, []))
                self.assertIn(f"names the field '{field}' more than once", error)
                self.assertNotIn("SECRET-TOKEN", error)

    def test_a_field_named_twice_with_the_same_value_cannot_be_checked(self):
        """The bytes are not a sidecar the writer writes even when both copies agree, so they are refused too."""
        content = b'{"script": "diagnostics/restore-tabs.yaml", ' + self.sidecar().read_bytes()[1:]
        code, lines, error = self.check(self.raw(content, "same"), "--recording", str(self.recording))
        self.assertEqual((code, lines), (2, []))
        self.assertIn("names the field 'script' more than once", error)

    def test_the_feature_arguments_go_together(self):
        code, _, error = self.check(self.sidecar(), "--feature", str(FEATURE))
        self.assertEqual(code, 2)
        self.assertIn("--feature, --pull-request and --head go together", error)


if __name__ == "__main__":
    unittest.main()
