#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests eng/release-archive.py with a fake `az` first on PATH that records its arguments and keeps the container's
blobs in a JSON file, so nothing reaches Azure. The script runs as CI runs it, a separate process, and its output, exit
code, the fake's calls and the blobs left behind are checked: a published version's second copy, a closed attempt's
record from an untrusted artifact (or GitHub's answer for an attempt closed without one), the preflight, the gathering
of result files, replays, retries and verification. The CI workflows that run it are read with the repository's own
YAML reader (yq, eng/devsetup.sh install probe) and checked for where the preflight, the write and the archive's trust
boundary sit.

Usage: eng/test-release-archive.py
"""
import base64
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
SCRIPT = ROOT / "eng" / "release-archive.py"
CI, CI_ARCHIVE = ROOT / ".github/workflows/ci.yml", ROOT / ".github/workflows/ci-archive.yml"
REPOSITORY = "denice-aios/denice"
TAG = "0.2.117-pre-release"
RELEASE = f"{REPOSITORY}/releases/{TAG}/"
RUN, ATTEMPT, EARLIER_RUN = 51172792938, 2, 51156049455
ATTEMPT_FOLDER = f"{REPOSITORY}/runs/{RUN}/{ATTEMPT}/"
RELEASE_FILES = ["coverage-linux-x64.json", "diagnostics-linux.json", "release-record.json",
                 "release-record.json.cosign.bundle", "releases.json", "releases.json.cosign.bundle",
                 "rust-coverage-linux-x64.json", "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"]
ATTEMPT_FILES = ["attempt.json", "ci-record.json", "coverage-linux-x64.json", "diagnostics-linux.json",
                 "rust-coverage-linux-x64.json", "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"]
MEDIA = (".zip", ".exe", ".mp4", ".txt")

# The fake az, shared with eng/test-ledger-history.py (list, upload and download, with its failure switches).
_spec = importlib.util.spec_from_file_location("test_ledger_history", ROOT / "eng" / "test-ledger-history.py")
ledger_history_tests = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger_history_tests)
FAKE_AZ = ledger_history_tests.FAKE_AZ


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def write_json(path, document):
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    Path(path).write_text(json.dumps(document, sort_keys=True, indent=1) + "\n", encoding="utf-8")


LEDGER = {"schema": 1, "commit": "a" * 40, "run": {"id": EARLIER_RUN, "attempt": 1}, "history": "ancestor",
          "tests": [{"project": "Denice.Tests", "method": "Denice.Tests.RestoreTabsTests.DuplicateAddresses"}]}


def result_files(folder):
    """One target's .NET and Rust tests and coverage and one recording sidecar, each naming what its name says, and
    the build's test ledger."""
    for name in ("tests-linux-x64.json", "rust-tests-linux-x64.json", "coverage-linux-x64.json", "rust-coverage-linux-x64.json"):
        write_json(Path(folder) / name, {"target": "linux-x64", "file": name})
    write_json(Path(folder) / "diagnostics-linux.json", {"os": "linux", "result": "PASS"})
    write_json(Path(folder) / "test-ledger.json", LEDGER)


class ArchiveTests(unittest.TestCase):
    def setUp(self):
        self.work = tempfile.TemporaryDirectory()
        self.root = Path(self.work.name)
        bin_folder = self.root / "bin"
        bin_folder.mkdir()
        fake = bin_folder / "az"
        fake.write_text(f"#!{sys.executable} -IB\n{FAKE_AZ}", encoding="utf-8")
        fake.chmod(0o755)
        self.log, self.state = self.root / "az.log", self.root / "state.json"
        self.environment = {**os.environ, "PATH": f"{bin_folder}{os.pathsep}{os.environ['PATH']}",
                            "FAKE_AZ_LOG": str(self.log), "FAKE_AZ_STATE": str(self.state)}

    def tearDown(self):
        self.work.cleanup()

    def archive(self, *arguments, tier="Cold", **environment):
        result = subprocess.run([sys.executable, "-IB", str(SCRIPT), "--repository", REPOSITORY, "--account", "testaccount",
                                 "--container", "testcontainer", "--tier", tier, *arguments],
                                capture_output=True, text=True, env={**self.environment, **environment})
        return result.returncode, result.stdout + result.stderr

    def calls(self, command=None):
        if not self.log.exists():
            return []
        return [arguments for arguments in map(json.loads, self.log.read_text(encoding="utf-8").splitlines())
                if command is None or arguments[:3] == ["storage", "blob", command]]

    def blobs(self):
        return json.loads(self.state.read_text(encoding="utf-8"))["blobs"] if self.state.exists() else {}

    def assert_no_media(self):
        self.assertEqual([name for name in self.blobs() if name.endswith(MEDIA)], [])


class ReleaseTests(ArchiveTests):
    """A published version's second copy, from the release job's dist folder and the published signed list."""

    def setUp(self):
        super().setUp()
        self.dist, self.listing = self.root / "dist", self.root / "release-list"
        self.dist.mkdir()
        for name in ("denice-v0.2.117-pre-release+abc1234-linux-x64.zip", "denice-v0.2.117-pre-release+abc1234-linux-x64.zip.sha256",
                     "denice-setup-v0.2.117-pre-release+abc1234-win-x64.exe", "evidence.zip", "diagnostics-linux.mp4",
                     "diagnostics-linux.txt", "install.sh", "denice-windows-public.cer"):
            (self.dist / name).write_text(f"{name} contents\n", encoding="utf-8")
        write_json(self.dist / "coverage-osx-x64.json", {"target": "osx-x64"})
        (self.dist / "versions" / TAG).mkdir(parents=True)
        (self.dist / "versions" / TAG / "SHA256SUMS").write_text("layout\n", encoding="utf-8")
        result_files(self.dist)
        # Reused results: the tests and coverage came from an earlier run, which each entry names as its origin.
        reused = {"run": EARLIER_RUN, "attempt": 1, "sha": "a" * 40}
        entry = lambda name, **more: {"file": name, "sha256": sha256(self.dist / name), "origin": reused, **more}
        self.record = {"schema": 1, "tag": TAG, "version": TAG,
                       "targets": {"linux-x64": {"asset": "denice-v0.2.117-pre-release+abc1234-linux-x64.zip",
                                                 "sha256": sha256(self.dist / "denice-v0.2.117-pre-release+abc1234-linux-x64.zip")}},
                       "tests": {"linux-x64": entry("tests-linux-x64.json")},
                       "rust_tests": {"linux-x64": entry("rust-tests-linux-x64.json")},
                       "coverage": {"linux-x64": entry("coverage-linux-x64.json", covered=1, testable=2)},
                       "rust_coverage": {"linux-x64": entry("rust-coverage-linux-x64.json", covered=1, testable=2)},
                       "test_ledger": entry("test-ledger.json"),
                       "recordings": [{"os": "linux", "asset": "diagnostics-linux.mp4",
                                       "sha256": sha256(self.dist / "diagnostics-linux.mp4")}],
                       "evidence": {"asset": "evidence.zip", "sha256": sha256(self.dist / "evidence.zip")}}
        write_json(self.dist / "release-record.json", self.record)
        (self.dist / "release-record.json.cosign.bundle").write_text("record bundle\n", encoding="utf-8")
        write_json(self.listing / "releases.json", [{"tag_name": TAG, "assets": []}])
        (self.listing / "releases.json.cosign.bundle").write_text("list bundle\n", encoding="utf-8")

    def release(self, tier="Cold", **environment):
        return self.archive("release", "--tag", TAG, "--dist", str(self.dist), "--list", str(self.listing),
                            "--retry-delay", "0", tier=tier, **environment)

    def test_selection_is_exactly_the_metadata_and_refuses_binaries_videos_logs_and_layouts(self):
        spec = importlib.util.spec_from_file_location("release_archive", SCRIPT)
        module = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(module)
        selection = module.select_release(self.dist, self.listing, TAG)
        self.assertEqual(sorted(selection.files), RELEASE_FILES)
        refused = dict(selection.refused)
        for name in ("denice-v0.2.117-pre-release+abc1234-linux-x64.zip", "denice-setup-v0.2.117-pre-release+abc1234-win-x64.exe",
                     "evidence.zip", "diagnostics-linux.mp4", "diagnostics-linux.txt"):
            self.assertEqual(refused[name], "a binary, video or log, kept out of Azure")
        self.assertEqual(refused["versions"], "a folder, such as an install layout")
        self.assertEqual(refused["coverage-osx-x64.json"], "not named by the signed release record")
        self.assertEqual(refused["denice-windows-public.cer"], "not release metadata")

    def test_a_release_with_reused_results_is_archived_in_the_given_tier_without_executables_or_video(self):
        code, output = self.release(tier="Cool")
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(self.blobs()), [RELEASE + name for name in RELEASE_FILES])
        self.assert_no_media()
        self.assertEqual({blob["tier"] for blob in self.blobs().values()}, {"Cool"})
        for arguments in self.calls("upload"):
            for flag, value in (("--auth-mode", "login"), ("--tier", "Cool"), ("--overwrite", "false")):
                self.assertEqual(arguments[arguments.index(flag) + 1], value, arguments)
            self.assertIn("--validate-content", arguments)
        self.assertEqual(len(self.calls("list")), 2, "listed once before uploading and once to read it back")
        self.assertIn(f"{len(RELEASE_FILES)} files in testaccount/testcontainer/{RELEASE} read back", output)

    def test_a_missing_required_file_uploads_nothing(self):
        for folder, name in ((self.dist, "tests-linux-x64.json"), (self.dist, "diagnostics-linux.json"),
                             (self.dist, "release-record.json.cosign.bundle"), (self.listing, "releases.json.cosign.bundle")):
            with self.subTest(name=name):
                content = (folder / name).read_bytes()
                (folder / name).unlink()
                code, output = self.release()
                (folder / name).write_bytes(content)
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {name}", output)
                self.assertIn(f"PROBLEM MISSING {REPOSITORY} release {TAG} is not in the archive", output)
                self.assertEqual(self.calls(), [])

    def test_a_file_unlike_the_record_a_list_without_the_tag_or_a_result_without_its_origin_uploads_nothing(self):
        (self.dist / "coverage-linux-x64.json").write_text("changed after signing\n", encoding="utf-8")
        write_json(self.listing / "releases.json", [{"tag_name": "0.2.116-pre-release"}])
        del self.record["tests"]["linux-x64"]["origin"]["attempt"]
        write_json(self.dist / "release-record.json", self.record)
        code, output = self.release()
        self.assertEqual(code, 1, output)
        self.assertIn("PROBLEM coverage-linux-x64.json does not match the record", output)
        self.assertIn(f"PROBLEM The signed release list releases.json does not hold {TAG}.", output)
        self.assertIn("PROBLEM The record's tests for linux-x64 does not name the run and attempt that produced it.", output)
        self.assertEqual(self.calls(), [])

    def test_the_test_ledger_is_required_with_its_origin_and_its_shape(self):
        for case, spoil, problem in (
                ("not listed", lambda: self.record.pop("test_ledger"), "The record lists no test-ledger.json."),
                ("no origin", lambda: self.record["test_ledger"].pop("origin"),
                 "The record's test_ledger does not name the run and attempt that produced it."),
                ("not a ledger", lambda: (write_json(self.dist / "test-ledger.json", {"schema": 1, "tests": []}),
                                          self.record["test_ledger"].update(sha256=sha256(self.dist / "test-ledger.json"))),
                 "test-ledger.json names no commit.")):
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                spoil()
                write_json(self.dist / "release-record.json", self.record)
                code, output = self.release()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {problem}", output)
                self.assertEqual(self.calls(), [])

    def test_missing_settings_never_give_a_backup(self):
        code, output = self.release(tier="")
        self.assertEqual(code, 1, output)
        self.assertIn("PROBLEM --tier is not set.", output)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} release {TAG} is not in the archive.", output)
        self.assertEqual(self.calls(), [])

    def test_an_existing_different_version_is_never_overwritten(self):
        existing = {RELEASE + "coverage-linux-x64.json": {"size": 3, "md5": "b3RoZXI=", "tier": "Cold"}}
        write_json(self.state, {"blobs": existing, "failed": 0})
        code, output = self.release()
        self.assertEqual(code, 1, output)
        self.assertIn("already holds a different copy, which is never overwritten; nothing is uploaded", output)
        self.assertEqual(self.calls("upload"), [])
        self.assertEqual(self.blobs(), existing)

    def test_the_read_back_catches_a_blob_that_does_not_match_its_file(self):
        code, output = self.release(FAKE_AZ_CORRUPT=RELEASE + "tests-linux-x64.json")
        self.assertEqual(code, 1, output)
        size = (self.dist / "tests-linux-x64.json").stat().st_size
        self.assertIn(f"PROBLEM tests-linux-x64.json in Azure is {size + 1} bytes", output)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} release {TAG}", output)

    def test_a_passing_outage_is_retried_from_the_original_files(self):
        code, output = self.release(FAKE_AZ_FAIL="2")
        self.assertEqual(code, 0, output)
        self.assertEqual(output.count("RETRY "), 2)
        self.assertEqual(sorted(self.blobs()), [RELEASE + name for name in RELEASE_FILES])

    def test_an_outage_that_lasts_reports_the_missing_version(self):
        code, output = self.release(FAKE_AZ_FAIL="9")
        self.assertEqual(code, 2, output)
        self.assertEqual(output.count("RETRY "), 2)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} release {TAG} is not in the archive testaccount/testcontainer/{RELEASE}.",
                      output)
        self.assertEqual(self.blobs(), {})


class PreflightTests(ArchiveTests):
    def test_every_preflight_creates_a_new_probe_blob(self):
        for _ in range(2):
            code, output = self.archive("preflight", "--probe", f"{RUN}-{ATTEMPT}")
            self.assertEqual(code, 0, output)
        blobs = self.blobs()
        self.assertEqual(len(blobs), 2, "a second preflight of the same attempt creates its own blob")
        for name, blob in blobs.items():
            self.assertRegex(name, rf"^{REPOSITORY}/preflight/{RUN}-{ATTEMPT}-[0-9a-f]{{32}}/probe$")
            self.assertEqual(blob, {"size": 0, "md5": "1B2M2Y8AsgTpgAmY7PhCfg==", "tier": "Cold"})
        self.assertEqual(self.calls("list")[0][self.calls("list")[0].index("--num-results") + 1], "1")

    def test_writes_are_single_create_only_uploads(self):
        """The identity may only create and read: each file is one upload that refuses an existing blob (Put Blob with
        If-None-Match: *), with its tier set at creation, and nothing deletes, overwrites, copies or re-tiers a blob."""
        self.archive("preflight", "--probe", f"{RUN}-{ATTEMPT}")
        commands = {tuple(arguments[:3]) for arguments in self.calls()}
        self.assertLessEqual(commands, {("storage", "blob", "upload"), ("storage", "blob", "list")}, commands)
        for upload in self.calls("upload"):
            self.assertEqual(upload[upload.index("--overwrite") + 1], "false")
            self.assertEqual(upload[upload.index("--if-none-match") + 1], "*")
            self.assertIn("--tier", upload)

    def test_the_preflight_fails_without_settings_or_permission(self):
        code, output = self.archive("preflight", tier="Frozen")
        self.assertEqual(code, 1, output)
        self.assertIn("PROBLEM --tier 'Frozen' is not one of Azure's access tiers Hot, Cool, Cold, Archive.", output)
        self.assertEqual(self.calls(), [])
        code, output = self.archive("preflight", "--probe", "x", FAKE_AZ_DENY="1")
        self.assertEqual(code, 2, output)
        self.assertIn("not authorized", output)


class AttemptTests(ArchiveTests):
    """A closed attempt's record, from its downloaded ci-record artifact, which a pull request's own code may write."""

    def setUp(self):
        super().setUp()
        self.artifact = self.root / "ci-record"
        result_files(self.artifact / "results")
        self.record = {"schema": 1, "run": {"id": RUN, "attempt": ATTEMPT, "event": "pull_request"},
                       "units": {"tests/linux-x64": {"result": "reused", "from": {"run": EARLIER_RUN, "attempt": 1}},
                                 "tests/win-x64": {"result": "reused", "from": {"run": EARLIER_RUN, "attempt": None}}},
                       "tests": {"linux-x64": "tests-linux-x64.json"},
                       "rust_tests": {"linux-x64": "rust-tests-linux-x64.json", "evidence-rust-Windows": "unavailable"},
                       "coverage": {"linux-x64": {"covered": 1, "testable": 2, "file": "coverage-linux-x64.json"}},
                       "rust_coverage": {"linux-x64": {"covered": 1, "testable": 2, "file": "rust-coverage-linux-x64.json"},
                                         "evidence-rust-Windows": "unavailable"},
                       "recordings": {"linux": "diagnostics-linux.json", "windows": "unavailable"},
                       "ledger": "test-ledger.json"}
        write_json(self.artifact / "ci-record.json", self.record)
        self.info = self.root / "attempt.json"
        write_json(self.info, {"id": RUN, "run_attempt": ATTEMPT, "status": "completed", "conclusion": "success"})
        self.listing = self.root / "artifacts.json"
        self.list_artifact()

    def list_artifact(self, *, listed=True, expired=False):
        """GitHub's answer for the run's artifacts named ci-record-<attempt>."""
        artifacts = [{"name": f"ci-record-{ATTEMPT}", "expired": expired, "created_at": "2026-12-26T10:00:00Z"}]
        write_json(self.listing, {"total_count": int(listed), "artifacts": artifacts if listed else []})

    def close(self, conclusion):
        write_json(self.info, {"id": RUN, "run_attempt": ATTEMPT, "status": "completed", "conclusion": conclusion})

    def attempt(self, run=RUN, attempt=ATTEMPT, *more, **environment):
        return self.archive("run", "--run", str(run), "--attempt", str(attempt), "--artifact", str(self.artifact),
                            "--attempt-info", str(self.info), "--artifact-list", str(self.listing),
                            "--retry-delay", "0", *more, **environment)

    def test_a_closed_attempt_is_archived_under_the_run_and_attempt_github_reported(self):
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(self.blobs()), [ATTEMPT_FOLDER + name for name in ATTEMPT_FILES])
        self.assert_no_media()
        self.assertIn("NOTE tests/win-x64 is reused without the attempt that produced it.", output)
        self.assertIn(f"{len(ATTEMPT_FILES)} files in testaccount/testcontainer/{ATTEMPT_FOLDER} read back", output)

    def push(self, branch="working"):
        write_json(self.info, {"id": RUN, "run_attempt": ATTEMPT, "status": "completed", "conclusion": "success",
                               "event": "push", "head_sha": "c" * 40, "head_branch": branch})

    def test_the_commit_index_is_written_only_with_its_option_and_last(self):
        self.push()
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertFalse([name for name in self.blobs() if "/commits/" in name], "nothing in CI passes --commit-index")
        self.state.unlink()
        self.log.unlink()
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index")
        self.assertEqual(code, 0, output)
        names = [arguments[arguments.index("--name") + 1] for arguments in self.calls("upload")]
        self.assertIn("/commits/", names[-1], "the index entry is the last blob written")
        self.assertTrue(all("/commits/" not in name for name in names[:-1]))

    def test_an_index_write_cut_off_after_the_attempt_is_completed_by_a_re_run(self):
        self.push()
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index", FAKE_AZ_REFUSE="/commits/")
        self.assertEqual(code, 2, output)
        self.assertEqual(sorted(name[len(ATTEMPT_FOLDER):] for name in self.blobs() if name.startswith(ATTEMPT_FOLDER)),
                         ATTEMPT_FILES, "the attempt's folder was written and read back first")
        self.assertFalse([name for name in self.blobs() if "/commits/" in name])
        self.assertIn("MISSING the commit index entry", output)
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index")
        self.assertEqual(code, 0, output)
        self.assertEqual(output.count("KEPT "), len(ATTEMPT_FILES), "the identical blobs are kept")
        self.assertIn(f"{REPOSITORY}/commits/{'c' * 40}/working/{RUN}-{ATTEMPT}/attempt.json", self.blobs())

    def test_a_push_attempt_whose_record_lists_a_ledger_is_indexed_under_its_commit(self):
        sha = "c" * 40
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index")
        self.assertEqual(code, 0, output)
        self.assertFalse([name for name in self.blobs() if "/commits/" in name], "a pull request attempt is not indexed")
        self.state.unlink()
        self.push()
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index")
        self.assertEqual(code, 0, output)
        entry = f"{REPOSITORY}/commits/{sha}/working/{RUN}-{ATTEMPT}/attempt.json"
        self.assertIn(entry, self.blobs())
        self.assertEqual(self.blobs()[entry]["md5"], self.blobs()[ATTEMPT_FOLDER + "attempt.json"]["md5"])
        self.assertIn(f"ARCHIVED {entry}", output)
        uploads = [arguments for arguments in self.calls("upload") if "commits/" in arguments[arguments.index("--name") + 1]]
        self.assertEqual(len(uploads), 1)
        self.assertEqual(uploads[0][uploads[0].index("--if-none-match") + 1], "*", "create only")
        self.state.unlink()
        self.push("release/x")
        code, output = self.attempt(RUN, ATTEMPT, "--commit-index")
        self.assertEqual(code, 0, output)
        self.assertIn("is not indexed: its branch 'release/x' is not a plain name", output)
        self.assertFalse([name for name in self.blobs() if "/commits/" in name])

    def test_untrusted_files_outside_the_allowed_names_or_shapes_upload_nothing(self):
        cases = {
            "a video in the results": (lambda: (self.artifact / "results" / "diagnostics-linux.mp4").write_bytes(b"video"),
                                       "results/diagnostics-linux.mp4 is not an allowed file."),
            "a log at the root": (lambda: (self.artifact / "run.txt").write_text("log\n"), "run.txt is not an allowed file."),
            "a nested folder": (lambda: write_json(self.artifact / "results" / "deeper" / "tests-osx-x64.json",
                                                   {"target": "osx-x64"}), "results/deeper/ is not an allowed folder."),
            "a link": (lambda: (self.artifact / "results" / "tests-osx-x64.json").symlink_to("/etc/hosts"),
                       "results/tests-osx-x64.json is a link"),
            "a file over the cap": (lambda: (self.artifact / "results" / "tests-linux-x64.json").write_bytes(b" " * (8 * 1024 * 1024 + 1)),
                                    "tests-linux-x64.json is 8388609 bytes, over the 8388608-byte cap."),
            "a file of the wrong target": (lambda: write_json(self.artifact / "results" / "tests-linux-x64.json",
                                                              {"target": "win-x64"}),
                                           "tests-linux-x64.json does not record target linux-x64."),
            "a file the record does not name": (lambda: write_json(self.artifact / "results" / "tests-osx-x64.json",
                                                                   {"target": "osx-x64"}),
                                                "tests-osx-x64.json is not named by ci-record.json."),
            "a ledger the record does not name": (lambda: (self.record.update(ledger=None),
                                                           write_json(self.artifact / "ci-record.json", self.record)),
                                                  "test-ledger.json is not named by ci-record.json."),
            "a ledger the record names but the artifact lacks": (lambda: (self.artifact / "results" / "test-ledger.json").unlink(),
                                                                 "test-ledger.json, which the record names, is not in"),
            "a ledger of the wrong shape": (lambda: write_json(self.artifact / "results" / "test-ledger.json", [1]),
                                            "test-ledger.json is not a schema 1 test ledger."),
            "an attempt still running": (lambda: write_json(self.info, {"id": RUN, "run_attempt": ATTEMPT, "status": "in_progress"}),
                                         f"Run {RUN} attempt {ATTEMPT} has not closed"),
        }
        for case, (spoil, problem) in cases.items():
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                spoil()
                code, output = self.attempt()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {problem}", output)
                self.assertIn(f"PROBLEM MISSING {REPOSITORY} run {RUN} attempt {ATTEMPT} is not in the archive", output)
                self.assertEqual(self.calls("upload"), [])

    def test_the_folder_comes_from_github_never_from_the_artifact(self):
        # Another attempt's artifact replayed for this one: its record names attempt 1, and nothing is uploaded anywhere.
        self.record["run"]["attempt"] = 1
        write_json(self.artifact / "ci-record.json", self.record)
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn(f"PROBLEM ci-record.json is for run {RUN} attempt 1, not the closed run {RUN} attempt {ATTEMPT} "
                      "GitHub reported.", output)
        self.assertEqual(self.blobs(), {})

    def test_a_replayed_event_finds_the_same_files_and_succeeds_while_different_content_fails(self):
        self.assertEqual(self.attempt()[0], 0)
        archived = self.blobs()
        self.log.unlink()
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(output.count("KEPT "), len(ATTEMPT_FILES))
        self.assertEqual(self.calls("upload"), [])
        write_json(self.artifact / "results" / "tests-linux-x64.json", {"target": "linux-x64", "changed": True})
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("already holds a different copy, which is never overwritten; nothing is uploaded", output)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} run {RUN} attempt {ATTEMPT}", output)
        self.assertEqual(self.calls("upload"), [])
        self.assertEqual(self.blobs(), archived)


    def test_an_attempt_cancelled_before_its_record_was_uploaded_is_archived_from_githubs_answer(self):
        for conclusion in ("cancelled", "startup_failure"):
            with self.subTest(conclusion=conclusion):
                self.tearDown()
                self.setUp()
                shutil.rmtree(self.artifact)
                self.close(conclusion)
                self.list_artifact(listed=False)
                code, output = self.attempt()
                self.assertEqual(code, 0, output)
                self.assertEqual(sorted(self.blobs()), [ATTEMPT_FOLDER + "attempt.json", ATTEMPT_FOLDER + "no-ci-record.json"])
                self.assertIn(f"NOTE GitHub lists no ci-record-{ATTEMPT} artifact for run {RUN} attempt {ATTEMPT}, which "
                              f"GitHub concluded {conclusion}: the attempt ended before CI's record job uploaded its record.",
                              output)
                # A replayed event finds the same two files, byte for byte, and succeeds without uploading.
                uploads = len(self.calls("upload"))
                code, output = self.attempt()
                self.assertEqual(code, 0, output)
                self.assertEqual(len(self.calls("upload")), uploads)
                self.assertEqual(output.count("KEPT "), 2)

    def test_an_attempt_that_should_have_a_record_but_has_none_is_missing_and_fails(self):
        cases = {
            "listed but not downloaded after the tries": (lambda: shutil.rmtree(self.artifact),
                                                          f"GitHub lists ci-record-{ATTEMPT}, but it was not downloaded"),
            "listed but expired": (lambda: self.list_artifact(expired=True),
                                   f"ci-record-{ATTEMPT} of run {RUN} has expired"),
            "not listed though the attempt was not cancelled": (
                lambda: (shutil.rmtree(self.artifact), self.list_artifact(listed=False)),
                f"GitHub lists no ci-record-{ATTEMPT} artifact for run {RUN} attempt {ATTEMPT}, which GitHub concluded "
                "'success': CI's record job should have uploaded it."),
            "cancelled after the record was uploaded, but not downloaded": (
                lambda: (shutil.rmtree(self.artifact), self.close("cancelled")),
                f"GitHub lists ci-record-{ATTEMPT}, but it was not downloaded"),
        }
        for case, (spoil, problem) in cases.items():
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                spoil()
                code, output = self.attempt()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {problem}", output)
                self.assertIn(f"PROBLEM MISSING {REPOSITORY} run {RUN} attempt {ATTEMPT} is not in the archive", output)
                self.assertEqual(self.calls(), [])


class GatherTests(ArchiveTests):
    def test_gather_copies_only_result_files_flat_and_stops_on_two_different_files_of_one_name(self):
        downloads = self.root / "downloads"
        result_files(downloads / "evidence-linux" / "evidence")
        (downloads / "diagnostics-linux").mkdir()
        (downloads / "diagnostics-linux" / "diagnostics-linux.mp4").write_bytes(b"video")
        (downloads / "diagnostics-linux" / "diagnostics-linux.txt").write_text("log\n")
        (downloads / "evidence-linux" / "build.binlog").write_bytes(b"log")
        target = self.root / "results"
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(target))
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(path.name for path in target.iterdir()),
                         ["coverage-linux-x64.json", "diagnostics-linux.json", "rust-coverage-linux-x64.json",
                          "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"])
        write_json(downloads / "evidence-linux-x64" / "tests-linux-x64.json", {"target": "linux-x64", "other": 1})
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(self.root / "again"))
        self.assertEqual(code, 1, output)
        self.assertIn("differs from another tests-linux-x64.json already gathered", output)
        self.assertEqual(self.calls(), [])


def module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    loaded = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(loaded)
    return loaded


class LedgerTests(ArchiveTests):
    """Narrow recovery of a gap in the test history (eng/test-ledger.py), against the story of eng/test-test-ledger.py:
    P before the script, then A, B, C and D on working, X on a branch that left at A. Each archived attempt holds
    attempt.json (GitHub's answer, with the provenance fields ci-archive.yml keeps) and test-ledger.json, as `run`
    archives them, and a push attempt is indexed under its commit. Only what the gaps name is listed or downloaded."""

    def setUp(self):
        super().setUp()
        self.story = module("test_test_ledger", ROOT / "eng" / "test-test-ledger.py")
        self.ledger = self.story.ledger
        self.history = self.story.History()
        self.addCleanup(self.history.__exit__)
        self.history.chain("C")
        self.history.build("X", [self.history.candidate("A")])
        self.downloads = self.root / "ledgers"

    def archive_attempt(self, name, event="push", damage=None, branch=None, run=None, index=True, ledger_file=None,
                        **change):
        """Puts build `name`'s attempt into the fake archive: attempt.json and its ledger, each with its bytes, and its
        commit index entry; `run` archives the same commit as another run, `change` alters attempt.json."""
        history, story = self.history, self.story
        run = run or story.RUNS[name]
        branch = branch or ("side" if name == "X" else "working")
        info = {"id": run, "run_attempt": 1, "head_sha": history.commits[name], "event": event, "head_branch": branch,
                "path": ".github/workflows/ci.yml", "repository": REPOSITORY, "status": "completed",
                "conclusion": "success", "created_at": story.DATES[name]}
        info = {key: value for key, value in {**info, **change}.items() if value is not None}
        files = {f"runs/{run}/1/attempt.json": (json.dumps(info) + "\n").encode(),
                 f"runs/{run}/1/test-ledger.json": Path(ledger_file or history.work / f"ledger-{name}-1.json").read_bytes()}
        if index:
            files[f"commits/{history.commits[name]}/{branch}/{run}-1/attempt.json"] = files[f"runs/{run}/1/attempt.json"]
        state = json.loads(self.state.read_text()) if self.state.exists() else {"blobs": {}, "failed": 0, "contents": {}}
        for file, data in files.items():
            blob = f"{REPOSITORY}/{file}"
            md5 = base64.b64encode(hashlib.md5(data).digest()).decode()
            if damage and file.endswith(damage):
                data = data + b" "
            state["blobs"][blob] = {"size": len(data), "md5": md5, "tier": "Cold"}
            state["contents"][blob] = base64.b64encode(data).decode()
        write_json(self.state, state)

    def ledgers(self, *named, head="D", gaps=None, branch="working", commit_index=False, **environment):
        out = self.root / f"archive-{head}.json"
        if out.exists():
            out.unlink()
        self.log.unlink(missing_ok=True)
        arguments = [argument for attempt in named for argument in ("--attempt", attempt)]
        if gaps is not None:
            arguments += ["--gaps", str(gaps)]
        if commit_index:
            arguments.append("--commit-index")
        code, output = self.archive("ledgers", "--head", self.history.commits[head], "--branch", branch, *arguments,
                                    "--to", str(self.downloads), "--out", str(out), "--git", str(self.history.git_dir),
                                    "--retry-delay", "0", **environment)
        if not out.exists():
            return code, output, None
        # Its ledger paths are relative to the file; the answer is handed on as a document, so they are made whole.
        return code, output, dict(json.loads(out.read_text()), runs=self.ledger.history.read_candidates([out])[0])

    def listed(self):
        """The prefix of every list call, in order."""
        return [arguments[arguments.index("--prefix") + 1][len(REPOSITORY) + 1:] for arguments in self.calls("list")]

    def downloaded(self):
        return [arguments[arguments.index("--name") + 1][len(REPOSITORY) + 1:] for arguments in self.calls("download")]

    def lost(self, name):
        return self.history.candidate(name, status=self.ledger.LOST, reason="ci-record-1 has expired")

    def assert_read_only(self):
        self.assertEqual({tuple(arguments[:3]) for arguments in self.calls()} - {("storage", "blob", "list"),
                                                                                 ("storage", "blob", "download")}, set())
        for arguments in self.calls():
            self.assertEqual(arguments[arguments.index("--auth-mode") + 1], "login")

    def test_the_ledgers_command_recovers_a_named_attempt_as_prepare_does(self):
        for name in ("A", "B", "C"):
            self.archive_attempt(name)
        github = [self.lost("C"), self.history.candidate("B")]
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps)
        self.assertEqual(code, 3, "the gap stops the first try")
        self.assertIn(f"GAP attempt run=300 attempt=1 commit={self.history.commits['C']} :: ", err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual(code, 0, output)
        self.assert_read_only()
        self.assertEqual(self.listed(), ["runs/300/1/"], "no list call spans more than the named attempt's folder")
        self.assertEqual(self.downloaded(), ["runs/300/1/attempt.json", "runs/300/1/test-ledger.json"])
        self.assertEqual([(c["run"], c["status"], c["commit"]) for c in answer["runs"]],
                         [(300, "ledger", self.history.commits["C"])])
        self.assertNotIn("archived", answer, "the first ledger is decided from git and GitHub; the archive is not counted")
        code, document, err = self.history.build("D", github, archive=answer, recovered=True)
        self.assertEqual(code, 0, err)
        self.assertEqual((document["history"], document["ancestor"]["run"]), ("ancestor", 300))
        story = self.story
        self.assertEqual(story.test(document, story.P, story.SEL)["introduced"], self.history.facts("D"))
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"))

    def test_a_named_attempt_missing_from_the_archive_leaves_a_history_gap(self):
        code, output, answer = self.ledgers("300:1")
        self.assertEqual((code, answer["runs"], len(answer["unrecoverable"])), (0, [], 1), output)
        self.assertEqual(self.listed(), ["runs/300/1/"])
        code, document, err = self.history.build("D", [self.lost("C"), self.history.candidate("B")], archive=answer,
                                                 recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(self.story.test(document, self.story.P, self.story.SEL)["introduced-unknown"], self.ledger.GAP)

    def test_history_github_no_longer_lists_is_found_through_the_commit_index_one_commit_at_a_time(self):
        """GitHub lists none of A, B, C: D's gap names them as commits, nearest first."""
        self.archive_attempt("A")
        self.archive_attempt("B")
        again = self.history.work / "ledger-B-run600.json"  # B built again later: a newer run on an older commit
        code, _, err = self.history.build("B", [self.history.candidate("A")], record=self.history.record("B", run=600),
                                          out=again)
        self.assertEqual(code, 0, err)
        self.archive_attempt("B", run=600, ledger_file=again)
        self.archive_attempt("C", index=False)  # its index entry was never written
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual(code, 0, output)
        commits = self.history.commits
        self.assertEqual(self.listed(), [f"commits/{commits['C']}/working/", f"commits/{commits['B']}/working/",
                                         "runs/600/1/"], "every list call is one commit's prefix or one attempt's folder")
        self.assertEqual(answer["unindexed"], [commits["C"]])
        self.assertEqual([c["run"] for c in answer["runs"]], [600], "the newest attempt on the nearest indexed commit")
        code, document, err = self.history.build("D", [], archive=answer, recovered=True)
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (1, self.ledger.GAP, 600), err)
        self.assertEqual(len(document["gaps"]), 1, "C, unindexed and older than anything GitHub lists, is unknown")
        self.assertIn(commits["C"], document["gaps"][0])

    def test_the_same_commit_archived_from_two_branches_counts_only_on_the_base_branch(self):
        self.archive_attempt("C", run=700, branch="fast")
        self.archive_attempt("C")
        gaps = self.root / "gaps.json"
        gaps.write_text(json.dumps({"schema": 1, "gaps": [{"kind": "commits", "commits": [self.history.commits["C"]],
                                                           "text": "x"}]}))
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), output)
        self.assertNotIn("runs/700/1/", self.listed())
        code, output, answer = self.ledgers("700:1")
        self.assertEqual((answer["runs"], answer["refused"][0]["run"]), ([], 700), output)

    def test_nothing_in_the_index_within_the_walk_leaves_a_history_gap(self):
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [], archive=None, gaps=gaps)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, answer["runs"], len(answer["unindexed"])), (0, [], 3), output)
        self.assertTrue(all(prefix.startswith("commits/") and prefix.count("/") == 3 for prefix in self.listed()))
        code, document, err = self.history.build("D", [], archive=answer, recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)

    def test_without_the_commit_index_option_no_commit_is_looked_up(self):
        self.archive_attempt("C")
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [self.history.candidate("B")], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, answer, self.calls()), (1, None, []), output)
        self.assertIn("Name the attempts to recover", output)

    def test_an_index_entry_missing_while_github_still_lists_the_run_is_recovered_through_runs(self):
        """C's attempt is archived but its index entry was never written; GitHub still lists C's run, whose artifact
        expired: the gap names the attempt, fetched from runs/300/1/ directly."""
        self.archive_attempt("C", index=False)
        gaps = self.root / "gaps.json"
        github = [self.lost("C"), self.history.candidate("B")]
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps, oldest="A")
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, [c["run"] for c in answer["runs"]], self.listed()), (0, [300], ["runs/300/1/"]), output)
        code, document, err = self.history.build("D", github, archive=answer, recovered=True, oldest="A")
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
        story = self.story
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"),
                         "C's test keeps C's date")

    def test_an_index_entry_missing_after_github_forgot_the_run_is_a_gap(self):
        """The same archive, but GitHub no longer lists any run that old: C is unknown, and the index holds nothing."""
        self.archive_attempt("C", index=False)
        gaps = self.root / "gaps.json"
        code, _, err = self.history.build("D", [self.history.candidate("B")], archive=None, gaps=gaps)
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, answer["runs"], answer["unindexed"]), (0, [], [self.history.commits["C"]]), output)
        self.assertEqual(self.listed(), [f"commits/{self.history.commits['C']}/working/"])
        code, document, err = self.history.build("D", [self.history.candidate("B")], archive=answer, recovered=True)
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(self.story.test(document, self.story.P, self.story.REUSED)["introduced-unknown"],
                         self.ledger.GAP, "never D's date")

    def test_a_deleted_run_hides_c_from_the_approved_archive_and_the_pending_index_recovers_it(self):
        """B listed, C built and archived, then its run deleted (run number 4 missing), D builds. The approved archive
        (runs/<run>/<attempt>/) is keyed by run id, which nothing lists any more: C stays a gap. The pending commit
        index finds C by its commit."""
        self.archive_attempt("C")
        github, gaps = [self.history.candidate("B")], self.root / "gaps.json"
        code, _, err = self.history.build("D", github, archive=None, gaps=gaps, oldest="A", deleted=[4])
        self.assertEqual(code, 3, err)
        code, output, answer = self.ledgers(gaps=gaps)
        self.assertEqual((code, answer), (1, None), "without --commit-index there is nothing to ask the archive")
        code, document, err = self.history.build("D", github, archive=None, recovered=True, oldest="A", deleted=[4])
        story = self.story
        self.assertEqual((code, document["history"]), (1, self.ledger.GAP), err)
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced-unknown"], self.ledger.GAP)
        code, output, answer = self.ledgers(gaps=gaps, commit_index=True)
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), output)
        self.assertEqual(self.listed(), [f"commits/{self.history.commits['C']}/working/", "runs/300/1/"])
        code, document, err = self.history.build("D", github, archive=answer, recovered=True, oldest="A", deleted=[4])
        self.assertEqual((code, document["history"], document["ancestor"]["run"]), (0, "ancestor", 300), err)
        self.assertEqual(story.test(document, story.P, story.REUSED)["introduced"], self.history.facts("C"))

    def test_nothing_named_lists_nothing(self):
        code, output, answer = self.ledgers()
        self.assertEqual((code, answer, self.calls()), (1, None, []), output)
        self.assertIn("Name the attempts to recover", output)

    def test_a_missing_setting_or_a_failing_az_is_unrecoverable_never_no_history(self):
        self.archive_attempt("C")
        code, output, answer = self.ledgers("300:1", FAKE_AZ_DENY="1")
        self.assertEqual((code, answer), (2, None), output)
        self.assertEqual(output.count("RETRY "), 2)
        self.assertIn("PROBLEM UNRECOVERABLE the archive testaccount/testcontainer could not be read", output)
        self.assertIn("this is not an answer of no history", output)
        code, output, answer = self.ledgers("300:1", FAKE_AZ_FAIL="1")
        self.assertEqual((code, [c["run"] for c in answer["runs"]]), (0, [300]), "a passing outage is retried")
        self.log.unlink()
        out = self.root / "unset.json"
        result = subprocess.run([sys.executable, "-IB", str(SCRIPT), "--repository", REPOSITORY, "--container", "c",
                                 "ledgers", "--head", "a" * 40, "--branch", "working", "--attempt", "1:1", "--to",
                                 str(self.downloads), "--out", str(out)],
                                capture_output=True, text=True, env=self.environment)
        self.assertEqual(result.returncode, 1, result.stdout)
        self.assertIn("PROBLEM --account is not set.", result.stdout)
        self.assertIn("PROBLEM UNRECOVERABLE", result.stdout)
        self.assertNotIn("--tier is not set", result.stdout, "reading needs no tier")
        self.assertFalse(out.exists())
        self.assertEqual(self.calls(), [])


def workflow(path):
    """A workflow as the repository's own YAML reader reads it (yq; `on` stays the key "on")."""
    sys.path.insert(0, str(ROOT / ".github/actions/ci-proof-plan"))
    return importlib.import_module("proofs").load_yaml(path)


class WorkflowTests(unittest.TestCase):
    """Where CI calls the archive: the release job's preflight before anything is built or published and its write
    after; the record job's artifact; and ci-archive.yml's trust boundary."""

    @classmethod
    def setUpClass(cls):
        cls.ci, cls.archive = workflow(CI), workflow(CI_ARCHIVE)

    @staticmethod
    def names(job):
        return [step.get("name") or step.get("uses") or step.get("run") for step in job["steps"]]

    def test_the_release_preflight_comes_before_anything_is_built_or_published_and_the_write_after(self):
        release = self.ci["jobs"]["release"]
        self.assertEqual(release["environment"], "release-archive")
        names = self.names(release)
        preflight = names.index("Check the release archive's settings and that this identity can list and write it")
        self.assertEqual(names[preflight - 1], "Sign in to Azure for the release archive (OIDC), before anything is published")
        for later in ("Download all six signed install layouts", "Package the evidence zip (release-zip-layout)",
                      "Write and sign the release record", "Create the GitHub release", "Publish the signed release list"):
            self.assertLess(preflight, names.index(later), later)
        step = release["steps"][preflight]
        self.assertNotIn("if", step)
        self.assertNotIn("continue-on-error", step)
        self.assertIn("preflight --probe", step["run"])
        write = names.index("Keep the second copy of this version in the Azure archive, and read it back")
        self.assertGreater(write, names.index("Publish the signed release list"))
        self.assertIn("release --tag", release["steps"][write]["run"])
        self.assertIn("exit 1", release["steps"][write]["run"])

    def test_the_record_job_uploads_its_attempts_record_with_the_result_files(self):
        record = self.ci["jobs"]["record"]
        self.assertNotIn("id-token", record["permissions"], "the record job runs pull request code and holds no identity")
        upload = next(step for step in record["steps"] if step.get("uses", "").startswith("actions/upload-artifact"))
        self.assertEqual(upload["with"]["name"], "ci-record-${{ github.run_attempt }}")
        self.assertEqual(upload["with"]["path"], "${{ runner.temp }}/ci-record/")
        self.assertTrue(any("release-archive.py gather" in step.get("run", "") for step in record["steps"]))
        fixtures = " ".join(step.get("run", "") for step in self.ci["jobs"]["devsetup-checks"]["steps"])
        self.assertIn("python3 -IB eng/test-release-archive.py", fixtures)

    def test_the_archive_workflow_runs_only_trusted_code_on_a_closed_ci_attempt(self):
        self.assertEqual(self.archive["on"], {"workflow_run": {"workflows": [self.ci["name"]], "types": ["completed"]}})
        self.assertEqual(self.archive["permissions"], {})
        (job,) = self.archive["jobs"].values()
        self.assertEqual(job["environment"], "ci-archive")
        self.assertEqual(job["permissions"], {"contents": "read", "actions": "read", "id-token": "write"})
        uses = [step["uses"] for step in job["steps"] if "uses" in step]
        self.assertEqual([action.split("@")[0] for action in uses], ["actions/checkout", "azure/login"])
        checkout = job["steps"][0]
        self.assertTrue(checkout["uses"].startswith("actions/checkout@"))
        self.assertFalse({"ref", "repository"} & set(checkout.get("with", {})), "checks out the default branch only")
        self.assertEqual(job["env"]["RUN"], "${{ github.event.workflow_run.id }}")
        self.assertEqual(job["env"]["ATTEMPT"], "${{ github.event.workflow_run.run_attempt }}")

    def test_the_archive_workflow_never_runs_anything_from_the_artifact(self):
        (job,) = self.archive["jobs"].values()
        allowed = ('rm -rf "$ARTIFACT"', 'mkdir -p "$ARTIFACT"', '-D "$ARTIFACT"', '--artifact "$ARTIFACT"')
        scripts = [step["run"] for step in job["steps"] if "run" in step]
        for script in scripts:
            rest = script
            for use in allowed:
                rest = rest.replace(use, "")
            self.assertIsNone(re.search(r"\$\{?ARTIFACT\b(?!_)", rest), script)
            self.assertNotIn("${{ github.event.workflow_run.head", script, "nothing from the pull request's head")
            for line in script.splitlines():
                for program in ("python3 ", "bash ", "sh ", "source ", ". ./"):
                    if line.strip().startswith(program) or f" {program}" in line:
                        self.assertIn("eng/release-archive.py", line, line)


if __name__ == "__main__":
    unittest.main()
