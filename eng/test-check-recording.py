#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests eng/check-recording.py on sidecars written for the purpose, against a temporary git repository whose history
is: base, then the pull request's head, then a later commit on top of it, and a side commit off base that does not
contain the head. The script runs as CI runs it, a separate process, and its printed problems and exit code are checked.

Usage: eng/test-check-recording.py
"""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parent / "check-recording.py"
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
        Path(cls.repository, "changed.txt").write_text("other source")
        git(cls.repository, "add", "changed.txt")
        cls.other_source = commit("a commit that changes the source")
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
                   "tree_sha": git(self.repository, "rev-parse", f"{self.head}^{{tree}}"),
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

    def test_a_recording_of_this_builds_source_passes_the_release_check(self):
        # The pull request's head and the later commit hold the same source tree (both commits are empty).
        self.assertEqual(self.check(self.sidecar(), "--source", self.later)[:2], (0, []))

    def test_a_recording_made_from_other_source_fails_the_release_check(self):
        code, lines, _ = self.check(self.sidecar(), "--source", self.other_source)
        self.assertEqual(code, 1)
        tree = git(self.repository, "rev-parse", f"{self.head}^{{tree}}")
        self.assertEqual(lines, [f"the recording's build checked out source tree {tree}, not {self.other_source}'s"])

    def test_the_tree_that_was_built_counts_not_the_pull_requests_head(self):
        # A pull request run builds GitHub's merge of the head and the base: its tree is what was recorded.
        built = git(self.repository, "rev-parse", f"{self.other_source}^{{tree}}")
        self.assertEqual(self.check(self.sidecar(tree_sha=built), "--source", self.other_source)[:2], (0, []))

    def test_a_source_git_does_not_know_cannot_be_checked(self):
        code, _, error = self.check(self.sidecar(), "--source", "f" * 40)
        self.assertEqual(code, 2)
        self.assertIn("cannot read the source tree", error)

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
        self.assertIn("cannot read the recording", error)

    def test_a_sidecar_without_a_field_cannot_be_checked(self):
        path = self.sidecar()
        sidecar = json.loads(path.read_text(encoding="utf-8"))
        del sidecar["head_sha"]
        path.write_text(json.dumps(sidecar), encoding="utf-8")
        code, lines, error = self.feature(path)
        self.assertEqual((code, lines), (2, []))
        self.assertIn("has no valid head_sha", error)

    def test_the_feature_arguments_go_together(self):
        code, _, error = self.check(self.sidecar(), "--feature", str(FEATURE))
        self.assertEqual(code, 2)
        self.assertIn("--feature, --pull-request and --head go together", error)


if __name__ == "__main__":
    unittest.main()
