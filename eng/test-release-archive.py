#!/usr/bin/env python3
# Copyright (c) Denice.ai. All rights reserved.
"""Tests eng/release-archive.py with a fake `az` first on PATH that records its arguments and keeps the container's
blobs in a JSON file, so nothing reaches Azure. The script runs as CI runs it, a separate process, and its output, exit
code, the fake's calls and the blobs left behind are checked: a published version's second copy, a closed attempt's
record from an untrusted artifact (or GitHub's answer for an attempt closed without one), kept compressed and entered in
the finding index by work item, pull request and date, the preflight, the gathering of result files, replays, retries
and verification. The CI workflows that run it are read with the repository's own
YAML reader (yq, eng/devsetup.sh install probe) and checked for where the preflight, the write and the archive's trust
boundary sit.

Usage: eng/test-release-archive.py
"""
import base64
import gzip
import hashlib
import importlib.util
import io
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
# A delivered Feature's approved recording the release publishes beside this build's own (eng/work/release.py UAT_ASSET).
TAKE = "diagnostics-linux-" + "d" * 12
RELEASE_FILES = ["coverage-linux-x64.json", f"{TAKE}.json", "diagnostics-linux.json", "release-record.json",
                 "release-record.json.cosign.bundle", "releases.json", "releases.json.cosign.bundle",
                 "rust-coverage-linux-x64.json", "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"]
# An attempt's files, and the names they keep in its folder: each gzip-compressed under its name and .gz, but for
# attempt.json and test-ledger.json, which eng/ledger-history.py fetch downloads by these names and reads as plain JSON.
SOURCE_FILES = ["attempt.json", "ci-record.json", "coverage-linux-x64.json", "diagnostics-linux.json",
                "rust-coverage-linux-x64.json", "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"]
PLAIN = ("attempt.json", "test-ledger.json")


def kept(name):
    return name if name in PLAIN else name + ".gz"


ATTEMPT_FILES = sorted(map(kept, SOURCE_FILES))
# The finding index, and the time GitHub created and started the attempt (attempt.json).
FIND = f"{REPOSITORY}/find/"
CREATED, STARTED, DAY = "2026-12-26T09:57:41Z", "2026-12-26T09:58:03Z", "2026-12-26"
ENTRY = f"{RUN}-{ATTEMPT}/attempt.json"
MEDIA = (".zip", ".exe", ".mp4", ".txt")
# The other files the release record lists by hash (eng/work/release.py target_entry, INSTALL, certificate_entries),
# with the reason the release copy keeps each out of Azure: an install zip or setup .exe is on the never list, and a
# checksum, the setup's cosign bundle, the install script, a test certificate and a trust script are not release
# metadata.
ASSET_VERSION = f"{TAG}+abc1234"
BINARY, NOT_METADATA = "a binary, video or log, kept out of Azure", "not release metadata"
PUBLISHED_ONLY = {
    f"denice-v{ASSET_VERSION}-linux-x64.zip": BINARY, f"denice-v{ASSET_VERSION}-linux-x64.zip.sha256": NOT_METADATA,
    f"denice-v{ASSET_VERSION}-win-x64.zip": BINARY, f"denice-v{ASSET_VERSION}-win-x64.zip.sha256": NOT_METADATA,
    f"denice-setup-v{ASSET_VERSION}-win-x64.exe": BINARY,
    f"denice-setup-v{ASSET_VERSION}-win-x64.exe.sha256": NOT_METADATA,
    f"denice-setup-v{ASSET_VERSION}-win-x64.exe.cosign.bundle": NOT_METADATA, "install.sh": NOT_METADATA,
    "denice-macos-public.cer": NOT_METADATA, "trust-cert.sh": NOT_METADATA,
    "denice-windows-public.cer": NOT_METADATA, "trust-cert.ps1": NOT_METADATA}

# The fake az, shared with eng/test-ledger-history.py (list, upload and download, with its failure switches).
_spec = importlib.util.spec_from_file_location("test_ledger_history", ROOT / "eng" / "test-ledger-history.py")
ledger_history_tests = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ledger_history_tests)
FAKE_AZ = ledger_history_tests.FAKE_AZ


def archive_module():
    """eng/release-archive.py loaded as a module, for what is checked without az."""
    spec = importlib.util.spec_from_file_location("release_archive", SCRIPT)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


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

    def under(self, prefix):
        """The blobs under the prefix, by the name after it, sorted."""
        return sorted(name[len(prefix):] for name in self.blobs() if name.startswith(prefix))

    def contents(self, name):
        """The bytes the fake keeps for a blob."""
        return base64.b64decode(json.loads(self.state.read_text(encoding="utf-8"))["contents"][name])


class ReleaseTests(ArchiveTests):
    """A published version's second copy, from the release job's dist folder and the published signed list."""

    def setUp(self):
        super().setUp()
        self.dist, self.listing = self.root / "dist", self.root / "release-list"
        self.dist.mkdir()
        for name in (*PUBLISHED_ONLY, "evidence.zip", "diagnostics-linux.mp4", "diagnostics-linux.txt", f"{TAKE}.mp4"):
            (self.dist / name).write_text(f"{name} contents\n", encoding="utf-8")
        write_json(self.dist / f"{TAKE}.json", {"os": "linux", "result": "PASS", "features": [410]})
        write_json(self.dist / "coverage-osx-x64.json", {"target": "osx-x64"})
        (self.dist / "versions" / TAG).mkdir(parents=True)
        (self.dist / "versions" / TAG / "SHA256SUMS").write_text("layout\n", encoding="utf-8")
        result_files(self.dist)
        # Reused results: the tests and coverage came from an earlier run, which each entry names as its origin.
        reused = {"run": EARLIER_RUN, "attempt": 1, "sha": "a" * 40}
        entry = lambda name, **more: {"file": name, "sha256": sha256(self.dist / name), "origin": reused, **more}
        # A recording's sidecar and this build's result log, listed by hash inside its entry (eng/work/release.py
        # SIDECAR_FIELD, LOG_FIELD).
        listed = lambda name: {"asset": name, "sha256": sha256(self.dist / name)}
        # Each published file with its .sha256, and a Windows target's setup .exe with its .sha256 and cosign bundle,
        # inside its entry (eng/work/release.py CHECKSUM_FIELD, SETUP_FIELD, BUNDLE_FIELD); each test certificate with
        # its trust script (TRUST_FIELD).
        checked = lambda name, **more: {**listed(name), "checksum": listed(f"{name}.sha256"), **more}
        setup = f"denice-setup-v{ASSET_VERSION}-win-x64.exe"
        self.record = {"schema": 1, "tag": TAG, "version": TAG,
                       "targets": {"linux-x64": checked(f"denice-v{ASSET_VERSION}-linux-x64.zip"),
                                   "win-x64": checked(f"denice-v{ASSET_VERSION}-win-x64.zip",
                                                      setup=checked(setup, bundle=listed(f"{setup}.cosign.bundle")))},
                       "install": listed("install.sh"),
                       "test_certificates": {"macos": {**listed("denice-macos-public.cer"),
                                                       "trust": listed("trust-cert.sh")},
                                             "windows": {**listed("denice-windows-public.cer"),
                                                         "trust": listed("trust-cert.ps1")}},
                       "tests": {"linux-x64": entry("tests-linux-x64.json")},
                       "rust_tests": {"linux-x64": entry("rust-tests-linux-x64.json")},
                       "coverage": {"linux-x64": entry("coverage-linux-x64.json", covered=1, testable=2)},
                       "rust_coverage": {"linux-x64": entry("rust-coverage-linux-x64.json", covered=1, testable=2)},
                       "test_ledger": entry("test-ledger.json"),
                       "recordings": [{"os": "linux", "asset": "diagnostics-linux.mp4",
                                       "sha256": sha256(self.dist / "diagnostics-linux.mp4"),
                                       "sidecar": listed("diagnostics-linux.json"), "log": listed("diagnostics-linux.txt")},
                                      {"os": "linux", "asset": f"{TAKE}.mp4", "sha256": sha256(self.dist / f"{TAKE}.mp4"),
                                       "features": [410], "source": {"run": EARLIER_RUN, "attempt": 1, "head": "c" * 40},
                                       "sidecar": listed(f"{TAKE}.json")}],
                       "evidence": {"asset": "evidence.zip", "sha256": sha256(self.dist / "evidence.zip")}}
        write_json(self.dist / "release-record.json", self.record)
        (self.dist / "release-record.json.cosign.bundle").write_text("record bundle\n", encoding="utf-8")
        write_json(self.listing / "releases.json", [{"tag_name": TAG, "assets": []}])
        (self.listing / "releases.json.cosign.bundle").write_text("list bundle\n", encoding="utf-8")

    def release(self, tier="Cold", **environment):
        return self.archive("release", "--tag", TAG, "--dist", str(self.dist), "--list", str(self.listing),
                            "--retry-delay", "0", tier=tier, **environment)

    def test_selection_is_exactly_the_metadata_and_refuses_binaries_videos_logs_and_layouts(self):
        selection = archive_module().select_release(self.dist, self.listing, TAG)
        self.assertEqual(sorted(selection.files), RELEASE_FILES)
        refused = dict(selection.refused)
        for name in ("evidence.zip", "diagnostics-linux.mp4", "diagnostics-linux.txt", f"{TAKE}.mp4"):
            self.assertEqual(refused[name], BINARY)
        self.assertEqual(refused["versions"], "a folder, such as an install layout")
        self.assertEqual(refused["coverage-osx-x64.json"], "not named by the signed release record")
        self.assertEqual({name: refused[name] for name in PUBLISHED_ONLY}, PUBLISHED_ONLY)

    def test_every_other_file_the_record_lists_stays_out_of_azure_named_as_refused(self):
        """The record lists by hash every file the release publishes (eng/work/release.py listed_files): beside the
        result files and recordings, each install zip and setup .exe with its .sha256, the setup's cosign bundle,
        install.sh, and each test certificate with its trust script. The release copy keeps its never list: a binary or
        installer is refused as one, as the build log is, and the rest are not release metadata, so no selection rule
        takes them. Each is named as refused, the copy still succeeds, and nothing of them reaches Azure."""
        module = archive_module()
        listed = {name for name, _ in module.release.listed_files(self.record)}
        self.assertLessEqual(set(PUBLISHED_ONLY), listed, "the record carries every kind")
        selection = module.select_release(self.dist, self.listing, TAG)
        refused = dict(selection.refused)
        self.assertEqual({name: refused.get(name) for name in PUBLISHED_ONLY}, PUBLISHED_ONLY)
        self.assertEqual(sorted(listed - set(selection.files) - set(PUBLISHED_ONLY)),
                         sorted(["diagnostics-linux.mp4", "diagnostics-linux.txt", "evidence.zip", f"{TAKE}.mp4"]),
                         "every other listed file is a result file the copy takes, or media it refuses")
        code, output = self.release()
        self.assertEqual(code, 0, output)
        self.assertNotIn("PROBLEM", output)
        for name, reason in PUBLISHED_ONLY.items():
            self.assertIn(f"REFUSED {name}: {reason}", output)
        self.assertEqual(sorted(self.blobs()), [RELEASE + name for name in RELEASE_FILES])
        self.assert_no_media()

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

    def test_an_approved_take_without_its_sidecar_or_with_another_system_s_uploads_nothing(self):
        (self.dist / f"{TAKE}.json").unlink()
        code, output = self.release()
        self.assertEqual(code, 1, output)
        self.assertIn(f"PROBLEM {TAKE}.json, which the record lists, is not in {self.dist}; nothing is uploaded.", output)
        write_json(self.dist / f"{TAKE}.json", {"os": "windows"})
        self.record["recordings"][1]["sidecar"]["sha256"] = sha256(self.dist / f"{TAKE}.json")
        write_json(self.dist / "release-record.json", self.record)
        code, output = self.release()
        self.assertEqual(code, 1, output)
        self.assertIn(f"PROBLEM {TAKE}.json does not record os linux.", output)
        self.assertEqual(self.calls(), [])

    def test_a_recording_sidecar_unlike_its_listed_hash_uploads_nothing(self):
        """Revision 118: "Verify every listed supporting file by its hash"; the copy is checked against the signed record."""
        for name in ("diagnostics-linux.json", f"{TAKE}.json"):
            with self.subTest(name=name):
                self.tearDown()
                self.setUp()
                write_json(self.dist / name, {**json.loads((self.dist / name).read_text(encoding="utf-8")), "changed": True})
                code, output = self.release()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {name} does not match the record: sha256 {sha256(self.dist / name)}", output)
                self.assertIn(f"PROBLEM MISSING {REPOSITORY} release {TAG} is not in the archive", output)
                self.assertEqual(self.calls(), [])

    def test_a_recording_that_does_not_list_its_sidecar_by_hash_uploads_nothing(self):
        for case, spoil in (("no sidecar", lambda entry: entry.pop("sidecar")),
                            ("no hash", lambda entry: entry["sidecar"].pop("sha256")),
                            ("another file", lambda entry: entry["sidecar"].update(asset="diagnostics-linux.json"))):
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                spoil(self.record["recordings"][1])
                write_json(self.dist / "release-record.json", self.record)
                code, output = self.release()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM The record's recording {TAKE}.mp4 does not list its sidecar {TAKE}.json by hash; "
                              "nothing is uploaded.", output)
                self.assertEqual(self.calls(), [])

    def test_each_uploaded_sidecar_is_the_file_its_listed_hash_names(self):
        code, output = self.release()
        self.assertEqual(code, 0, output)
        for recording in self.record["recordings"]:
            sidecar = recording["sidecar"]
            with self.subTest(name=sidecar["asset"]):
                self.assertEqual(hashlib.sha256(self.contents(RELEASE + sidecar["asset"])).hexdigest(), sidecar["sha256"])

    def test_the_build_log_the_record_lists_by_hash_stays_out_of_azure(self):
        """The record lists this build's result log diagnostics-<os>.txt by hash (eng/work/release.py LOG_FIELD); the
        archive's never list keeps every log out of Azure, so it is named as refused and never uploaded."""
        module = archive_module()
        self.assertIn(("diagnostics-linux.txt", sha256(self.dist / "diagnostics-linux.txt")),
                      list(module.release.listed_files(self.record)))
        self.assertEqual(dict(module.select_release(self.dist, self.listing, TAG).refused)["diagnostics-linux.txt"],
                         "a binary, video or log, kept out of Azure")
        code, output = self.release()
        self.assertEqual(code, 0, output)
        self.assertNotIn(RELEASE + "diagnostics-linux.txt", self.blobs())
        self.assertIn("REFUSED diagnostics-linux.txt: a binary, video or log, kept out of Azure", output)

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


    def hardware_runs(self):
        """Two GPU hardware runs of linux-x64 the record lists (eng/work/release.py hardware_entries): this build's
        attempt 2, and attempt 1, each its own file named for its run and attempt; {name: entry}."""
        entries = {}
        for attempt in (1, 2):
            name = f"hardware-tests-linux-x64-{RUN}-{attempt}.json"
            write_json(self.dist / name, {"schema": 1, "target": "linux-x64", "run": {"id": RUN, "attempt": attempt},
                                          "tests": [{"method": "M", "outcome": "passed", "runs": {"hardware": {}}}]})
            entries[name] = {"file": name, "sha256": sha256(self.dist / name), "runs": ["hardware"],
                             "origin": {"run": RUN, "attempt": attempt, "sha": "b" * 40}, "counts": {"passed": 1}}
        self.record["hardware_tests"] = {"linux-x64": list(entries.values())}
        write_json(self.dist / "release-record.json", self.record)
        return entries

    def test_each_hardware_run_the_record_lists_is_archived_apart_under_its_name(self):
        """A release that used compact hardware results includes them in its signed record and Azure copy, preserving
        the target, source build and attempt of each and keeping separate runs distinguishable; the repository owner
        approved this rule as written."""
        names = sorted(self.hardware_runs())
        code, output = self.release()
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(self.blobs()), sorted(RELEASE + name for name in RELEASE_FILES + names))
        self.assert_no_media()

    def test_a_hardware_run_unlike_the_record_or_its_name_uploads_nothing(self):
        for case, spoil, problem in (
                ("changed after signing", lambda entries, name: (self.dist / name).write_text("changed\n", encoding="utf-8"),
                 "does not match the record"),
                ("another attempt in its origin", lambda entries, name: entries[name]["origin"].update(attempt=3),
                 "which does not name its target and the run and attempt that produced it."),
                ("not in dist", lambda entries, name: (self.dist / name).unlink(), "which the record lists, is not in")):
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                entries = self.hardware_runs()
                name = sorted(entries)[0]
                spoil(entries, name)
                write_json(self.dist / "release-record.json", self.record)
                code, output = self.release()
                self.assertEqual(code, 1, output)
                self.assertIn(problem, output)
                self.assertEqual(self.calls(), [])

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
                       "rust_tests": {"linux-x64": "rust-tests-linux-x64.json", "evidence-rust-win-x64-1": "unavailable"},
                       "coverage": {"linux-x64": {"covered": 1, "testable": 2, "file": "coverage-linux-x64.json"}},
                       "rust_coverage": {"linux-x64": {"covered": 1, "testable": 2, "file": "rust-coverage-linux-x64.json"},
                                         "evidence-rust-win-x64-1": "unavailable"},
                       "recordings": {"linux": "diagnostics-linux.json", "windows": "unavailable"},
                       "ledger": "test-ledger.json"}
        write_json(self.artifact / "ci-record.json", self.record)
        self.info = self.root / "attempt.json"
        self.answer()
        self.listing = self.root / "artifacts.json"
        self.list_artifact()

    def list_artifact(self, *, listed=True, expired=False):
        """GitHub's answer for the run's artifacts named ci-record-<attempt>."""
        artifacts = [{"name": f"ci-record-{ATTEMPT}", "expired": expired, "created_at": "2026-12-26T10:00:00Z"}]
        write_json(self.listing, {"total_count": int(listed), "artifacts": artifacts if listed else []})

    def answer(self, **more):
        """GitHub's completed answer for the attempt, as ci-archive.yml keeps it (attempt.json): a run of CI's own
        workflow file."""
        write_json(self.info, {"id": RUN, "run_attempt": ATTEMPT, "status": "completed", "conclusion": "success",
                               "path": ".github/workflows/ci.yml", "created_at": CREATED, "run_started_at": STARTED,
                               **more})

    def close(self, conclusion):
        self.answer(conclusion=conclusion)

    def attempt(self, run=RUN, attempt=ATTEMPT, *more, **environment):
        return self.archive("run", "--run", str(run), "--attempt", str(attempt), "--artifact", str(self.artifact),
                            "--attempt-info", str(self.info), "--artifact-list", str(self.listing),
                            "--retry-delay", "0", *more, **environment)

    def test_a_probe_of_two_scripts_is_archived_with_each_scripts_sidecar_in_its_folder(self):
        for script in ("001", "002"):
            write_json(self.artifact / "results" / script / "diagnostics-linux.json", {"os": "linux"})
        self.record["recordings"] = {"linux/001": "001/diagnostics-linux.json", "linux/002": "002/diagnostics-linux.json",
                                     "windows": "unavailable"}
        (self.artifact / "results" / "diagnostics-linux.json").unlink()
        write_json(self.artifact / "ci-record.json", self.record)
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertIn(f"{ATTEMPT_FOLDER}001/diagnostics-linux.json.gz", self.blobs())
        self.assertIn(f"{ATTEMPT_FOLDER}002/diagnostics-linux.json.gz", self.blobs())
        write_json(self.artifact / "results" / "003" / "diagnostics-macos.json", {"os": "macos"})
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("003/diagnostics-macos.json is not named by ci-record.json.", output)
        write_json(self.artifact / "results" / "extra" / "tests-linux-x64.json", {"target": "linux-x64"})
        write_json(self.artifact / "results" / "004" / "tests-linux-x64.json", {"target": "linux-x64"})
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("results/extra/ is not an allowed folder.", output)
        self.assertIn("results/004/tests-linux-x64.json is not an allowed file.", output)

    def test_a_closed_attempt_is_archived_under_the_run_and_attempt_github_reported(self):
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(ATTEMPT_FOLDER), ATTEMPT_FILES)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"])
        self.assertEqual(sorted(self.blobs()), sorted([ATTEMPT_FOLDER + name for name in ATTEMPT_FILES]
                                                      + [f"{FIND}date/{DAY}/{ENTRY}"]))
        self.assert_no_media()
        self.assertIn("NOTE tests/win-x64 is reused without the attempt that produced it.", output)
        self.assertIn(f"{len(ATTEMPT_FILES)} files in testaccount/testcontainer/{ATTEMPT_FOLDER} read back", output)

    def hardware_run(self, run=EARLIER_RUN, attempt=2):
        """A reused GPU unit's hardware run's results the record lists (eng/ci-record.py hardware_part): its proof's
        file, named for its run and attempt, beside the other result files."""
        name = f"hardware-tests-linux-x64-{run}-{attempt}.json"
        path = self.artifact / "results" / name
        write_json(path, {"schema": 1, "target": "linux-x64", "run": {"id": run, "attempt": attempt},
                          "tests": [{"method": "M", "outcome": "passed", "runs": {"hardware": {}}}]})
        self.record["hardware_tests"] = {"linux-x64": [{"file": name, "sha256": sha256(path), "runs": ["hardware"],
                                                        "origin": {"run": run, "attempt": attempt, "sha": "b" * 40},
                                                        "counts": {"passed": 1}}],
                                         "win-x64": "unavailable"}
        write_json(self.artifact / "ci-record.json", self.record)
        return name

    def test_each_hardware_run_the_attempt_record_lists_is_archived_with_it_media_free(self):
        name = self.hardware_run()
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(ATTEMPT_FOLDER), sorted(ATTEMPT_FILES + [kept(name)]))
        self.assert_no_media()

    def test_a_hardware_run_the_attempt_record_does_not_list_or_that_differs_uploads_nothing(self):
        for case, spoil, problem in (
                ("not listed", lambda name: self.record.pop("hardware_tests"), "is not named by ci-record.json."),
                ("changed after the record", lambda name: (self.artifact / "results" / name).write_text("{}\n"),
                 "does not match the record"),
                ("another run in its origin", lambda name: self.record["hardware_tests"]["linux-x64"][0]["origin"].update(
                    attempt=3), "which does not name its target and the run and attempt that produced it.")):
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                name = self.hardware_run()
                spoil(name)
                write_json(self.artifact / "ci-record.json", self.record)
                code, output = self.attempt()
                self.assertEqual(code, 1, output)
                self.assertIn(problem, output)
                self.assertEqual(self.blobs(), {})

    def push(self, branch="working"):
        self.answer(event="push", head_sha="c" * 40, head_branch=branch, path=".github/workflows/ci.yml",
                    repository=REPOSITORY)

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
        (entry,) = [index for index, name in enumerate(names) if "/commits/" in name]
        self.assertTrue(all(name.startswith(ATTEMPT_FOLDER) for name in names[:entry]),
                        "the commit index entry is written after the attempt's folder")
        self.assertTrue(names[entry + 1:] and all(name.startswith(FIND) for name in names[entry + 1:]),
                        "and the finding index after it, last")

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
            "an attempt still running": (lambda: self.answer(status="in_progress"),
                                         f"Run {RUN} attempt {ATTEMPT} has not closed"),
            # The workflow_run event matches CI by its workflow's name, which another workflow file can share.
            "a run of another workflow file": (lambda: self.answer(path=".github/workflows/ci-copy.yml"),
                                               f"Run {RUN} attempt {ATTEMPT} is a run of '.github/workflows/ci-copy.yml', "
                                               "not of .github/workflows/ci.yml, so it is not archived as a CI attempt."),
            "a run naming no workflow file": (lambda: self.answer(path=None),
                                              f"Run {RUN} attempt {ATTEMPT} is a run of None, not of "
                                              ".github/workflows/ci.yml"),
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
        self.assertEqual(output.count("KEPT "), len(ATTEMPT_FILES) + len(self.under(FIND)),
                         "the compressed files give the same bytes again, and the finding index entries are kept")
        self.assertEqual(self.calls("upload"), [])
        write_json(self.artifact / "results" / "tests-linux-x64.json", {"target": "linux-x64", "changed": True})
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("already holds a different copy, which is never overwritten; nothing is uploaded", output)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} run {RUN} attempt {ATTEMPT}", output)
        self.assertEqual(self.calls("upload"), [])
        self.assertEqual(self.blobs(), archived)


    def original(self, name):
        """An attempt's file as the archive received it: GitHub's answer, the record, or a result file."""
        if name == "attempt.json":
            return self.info.read_bytes()
        return (self.artifact / (name if name == "ci-record.json" else f"results/{name}")).read_bytes()

    def test_one_compressed_record_per_attempt_that_opens_to_the_files_it_copies(self):
        """Spec 7: "Keep one compressed record per run and attempt, plus enough information to find it by work item,
        pull request and date." """
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        for name in SOURCE_FILES:
            with self.subTest(name=name):
                blob = ATTEMPT_FOLDER + kept(name)
                stored = self.contents(blob)
                if name in PLAIN:
                    self.assertEqual(stored, self.original(name), "eng/ledger-history.py fetch reads it as plain JSON")
                else:
                    self.assertEqual(stored[:2], b"\x1f\x8b", "a gzip stream")
                    self.assertEqual(gzip.decompress(stored), self.original(name))
                self.assertEqual(self.blobs()[blob]["size"], len(stored))
                self.assertEqual(self.blobs()[blob]["md5"], base64.b64encode(hashlib.md5(stored).digest()).decode())
        self.assert_no_media()

    def test_the_same_file_always_compresses_to_the_same_bytes(self):
        module = archive_module()
        record = self.artifact / "ci-record.json"
        first, second = (module.compressed(module.Selection(files={"ci-record.json": record, "attempt.json": self.info}),
                                           self.root / folder) for folder in ("one", "two"))
        self.assertEqual(sorted(first.files), ["attempt.json", "ci-record.json.gz"])
        self.assertEqual(first.files["attempt.json"], self.info)
        packed = first.files["ci-record.json.gz"].read_bytes()
        self.assertEqual(packed, second.files["ci-record.json.gz"].read_bytes())
        self.assertEqual(packed[4:8], b"\0\0\0\0", "no modification time")
        self.assertEqual(packed[3] & 0x08, 0, "no file name")

    def test_the_ledger_recovery_still_reads_an_archived_attempt(self):
        """eng/ledger-history.py fetch, the archive's one reader, lists the folder and downloads its attempt.json and
        test-ledger.json by name: both stay plain JSON, so it recovers the ledger from what the archive wrote."""
        self.push()
        self.assertEqual(self.attempt()[0], 0)
        out = self.root / "fetched" / "candidates.json"
        result = subprocess.run([sys.executable, "-IB", str(ROOT / "eng" / "ledger-history.py"), "fetch", "--attempt",
                                 f"{RUN}:{ATTEMPT}", "--out", str(out), "--repository", REPOSITORY, "--account",
                                 "testaccount", "--container", "testcontainer", "--branch", "working", "--head", "c" * 40,
                                 "--git", str(self.root), "--retry-delay", "0"],
                                capture_output=True, text=True, env=self.environment)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn(f"RECOVERED run {RUN} attempt {ATTEMPT}", result.stdout)
        (found,) = json.loads(out.read_text(encoding="utf-8"))["runs"]
        self.assertEqual((found["run"], found["attempt"], found["commit"]), (RUN, ATTEMPT, "c" * 40))
        self.assertEqual(json.loads((out.parent / found["ledger"]).read_text(encoding="utf-8")), LEDGER,
                         "the ledger's path is relative to the candidates file (write_candidates)")

    def record_source(self, source):
        self.record["source"] = source
        write_json(self.artifact / "ci-record.json", self.record)

    def test_an_attempt_is_found_by_each_work_item_and_pull_request_its_record_names_and_by_its_day(self):
        """Built only from what the attempt's files already hold: the record's source (eng/ci-record.py source_part:
        pr, pull_requests and each work line's pr and issue) and GitHub's start time in attempt.json."""
        self.record_source({"pr": 308, "pull_requests": [308, 309], "stage": "working", "probe": None,
                   "work": [{"pr": 308, "issue": 410, "role": "completes", "requirements": ["archive-index"]},
                            {"pr": 309, "issue": 411, "role": "contributes", "requirements": []},
                            {"pr": 309, "issue": 410, "role": "contributes", "requirements": []}]})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), sorted([f"date/{DAY}/{ENTRY}", f"pull-request/308/{ENTRY}",
                                                   f"pull-request/309/{ENTRY}", f"work-item/410/{ENTRY}",
                                                   f"work-item/411/{ENTRY}"]))
        for name in self.under(FIND):
            self.assertEqual(self.contents(FIND + name), self.info.read_bytes(), "a copy of GitHub's answer")
        names = [arguments[arguments.index("--name") + 1] for arguments in self.calls("upload")]
        folder = [index for index, name in enumerate(names) if name.startswith(ATTEMPT_FOLDER)]
        found = [index for index, name in enumerate(names) if name.startswith(FIND)]
        self.assertLess(max(folder), min(found), "every entry is written after the attempt's folder is read back")
        for upload in self.calls("upload"):
            self.assertEqual(upload[upload.index("--if-none-match") + 1], "*", "create only")

    def test_a_probe_is_found_by_the_work_item_its_request_names(self):
        self.record_source({"pr": None, "pull_requests": None, "stage": "working", "probe": {"run_type": "probe"},
                   "work": [{"issue": 410}]})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}", f"work-item/410/{ENTRY}"])

    def test_only_positive_whole_numbers_from_the_untrusted_record_name_an_entry(self):
        self.record_source({"pr": "unavailable", "pull_requests": ["308", True, -4, 0, 309.5, "../../runs"],
                   "work": [{"pr": "308/../x", "issue": "410"}, {"issue": False}, "#410", {"issue": None}]})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"])
        self.state.unlink()
        self.record_source({"pr": "unavailable", "pull_requests": "unavailable", "work": "unavailable"})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"])

    def test_values_that_are_not_numbers_or_too_large_name_no_entry_and_never_stop_the_archive(self):
        self.record_source({"pr": 10 ** 9, "pull_requests": [[1], {"pr": 2}, 999999999, 10 ** 2000],
                            "work": [{"issue": [410]}, {"issue": {"n": 411}}, {"pr": [308], "issue": 412}]})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}", f"pull-request/999999999/{ENTRY}",
                                            f"work-item/412/{ENTRY}"])

    def test_a_record_naming_too_many_is_found_by_its_day_alone(self):
        """A pull request's own code writes the record: naming more than the cap cannot keep the archive job failing."""
        self.record_source({"pull_requests": list(range(1, 102))})
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertIn(f"NOTE ci-record.json of run {RUN} attempt {ATTEMPT} names 101 work items and pull requests, over "
                      "the 100 the finding index takes, so it is found by its day alone.", output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"])
        keys = archive_module().finding_keys({"source": {"pull_requests": list(range(1, 101))}},
                                             {"run_started_at": STARTED}, RUN, ATTEMPT, io.StringIO())
        self.assertEqual(len(keys), 101, "at the cap: 100 pull requests and the day")

    def seed(self, name, content):
        """A blob already in the fake's container with the given bytes."""
        state = json.loads(self.state.read_text(encoding="utf-8")) if self.state.exists() else {"blobs": {}, "failed": 0}
        state["blobs"][name] = {"size": len(content), "md5": base64.b64encode(hashlib.md5(content).digest()).decode(),
                                "tier": "Cold"}
        state.setdefault("contents", {})[name] = base64.b64encode(content).decode()
        write_json(self.state, state)

    def test_a_compressed_blob_with_the_same_content_compressed_differently_is_kept(self):
        """A replayed event on a runner whose zlib compresses differently finds the same content: it is kept, never
        overwritten, and the folder reads back."""
        blob = ATTEMPT_FOLDER + "ci-record.json.gz"
        other = gzip.compress(self.original("ci-record.json"), compresslevel=1, mtime=1)
        self.seed(blob, other)
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertIn(f"NOTE {blob} holds the same content compressed differently.", output)
        self.assertIn(f"KEPT {blob}", output)
        self.assertEqual(self.contents(blob), other)
        self.assertEqual(self.under(ATTEMPT_FOLDER), ATTEMPT_FILES)

    def test_a_compressed_blob_with_other_content_is_never_overwritten(self):
        blob = ATTEMPT_FOLDER + "tests-linux-x64.json.gz"
        self.seed(blob, gzip.compress(b'{"target": "linux-x64", "changed": true}\n', mtime=0))
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("already holds a different copy, which is never overwritten; nothing is uploaded", output)
        self.assertEqual(self.calls("upload"), [])

    def test_a_folder_archived_before_compression_is_kept_as_it_is_and_still_indexed(self):
        """An attempt archived with plain names, re-archived after this change: its same files are already archived, so
        nothing in its folder is written again, and its finding index entries are still written."""
        self.record_source({"pr": 308, "pull_requests": [308], "work": [{"pr": 308, "issue": 410}]})
        for name in SOURCE_FILES:
            self.seed(ATTEMPT_FOLDER + name, self.original(name))
        before = {name: self.contents(ATTEMPT_FOLDER + name) for name in SOURCE_FILES}
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertIn(f"NOTE {ATTEMPT_FOLDER} was archived before compression", output)
        self.assertEqual(output.count(f"KEPT {ATTEMPT_FOLDER}"), len(SOURCE_FILES))
        self.assertEqual(self.under(ATTEMPT_FOLDER), sorted(SOURCE_FILES), "no compressed copy beside the plain files")
        self.assertEqual({name: self.contents(ATTEMPT_FOLDER + name) for name in SOURCE_FILES}, before)
        uploads = [arguments[arguments.index("--name") + 1] for arguments in self.calls("upload")]
        self.assertTrue(uploads and all(name.startswith(FIND) for name in uploads), "only the index entries are written")
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}", f"pull-request/308/{ENTRY}", f"work-item/410/{ENTRY}"])

    def test_a_folder_archived_before_compression_with_other_content_is_never_overwritten(self):
        for name in SOURCE_FILES:
            self.seed(ATTEMPT_FOLDER + name, self.original(name))
        self.seed(ATTEMPT_FOLDER + "tests-linux-x64.json", b'{"target": "linux-x64", "changed": true}\n')
        code, output = self.attempt()
        self.assertEqual(code, 1, output)
        self.assertIn("already holds a different copy, which is never overwritten; nothing is uploaded", output)
        self.assertIn(f"PROBLEM MISSING {REPOSITORY} run {RUN} attempt {ATTEMPT}", output)
        self.assertEqual(self.calls("upload"), [])

    def test_a_folder_cut_off_before_compression_is_completed_with_plain_names(self):
        self.seed(ATTEMPT_FOLDER + "ci-record.json", self.original("ci-record.json"))
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(ATTEMPT_FOLDER), sorted(SOURCE_FILES))
        self.assertEqual(output.count(f"KEPT {ATTEMPT_FOLDER}"), 1)

    def test_the_day_is_githubs_start_time_else_its_creation_time(self):
        self.answer(run_started_at="2026-12-31T23:59:59Z")
        self.assertEqual(self.attempt()[0], 0)
        self.assertEqual(self.under(FIND), [f"date/2026-12-31/{ENTRY}"])
        self.state.unlink()
        self.answer(run_started_at=None, created_at="2026-12-30T08:00:00.123Z")
        self.assertEqual(self.attempt()[0], 0)
        self.assertEqual(self.under(FIND), [f"date/2026-12-30/{ENTRY}"])

    def test_an_answer_without_a_start_time_leaves_the_entries_missing(self):
        for case, spoil, problem in (
                ("no start time", lambda: self.answer(run_started_at=None, created_at=None),
                 f"attempt.json gives no start time for run {RUN} attempt {ATTEMPT}, so it cannot be found by date."),
                ("not GitHub's time", lambda: self.answer(run_started_at="26 December 2026"),
                 f"attempt.json gives no start time for run {RUN} attempt {ATTEMPT}")):
            with self.subTest(case=case):
                self.tearDown()
                self.setUp()
                spoil()
                code, output = self.attempt()
                self.assertEqual(code, 1, output)
                self.assertIn(f"PROBLEM {problem}", output)
                self.assertIn(f"PROBLEM MISSING the finding index entries of {REPOSITORY} run {RUN} attempt {ATTEMPT} are "
                              "not in the archive.", output)
                self.assertEqual(self.under(ATTEMPT_FOLDER), ATTEMPT_FILES, "the attempt itself is archived")
                self.assertEqual(self.under(FIND), [])

    def test_a_finding_index_write_cut_off_after_the_attempt_is_completed_by_a_re_run(self):
        self.record_source({"pr": 308, "pull_requests": [308], "work": [{"pr": 308, "issue": 410}]})
        code, output = self.attempt(FAKE_AZ_REFUSE="/find/pull-request/")
        self.assertEqual(code, 2, output)
        self.assertEqual(self.under(ATTEMPT_FOLDER), ATTEMPT_FILES, "the attempt's folder was written and read back first")
        self.assertIn(f"PROBLEM MISSING the finding index entry pull-request 308 of {REPOSITORY} run {RUN} attempt "
                      f"{ATTEMPT} is not in the archive", output)
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}", f"pull-request/308/{ENTRY}", f"work-item/410/{ENTRY}"])

    def test_a_record_the_attempt_did_not_archive_names_no_entry(self):
        """An attempt GitHub closed without a ci-record artifact is archived from GitHub's answer alone; a ci-record.json
        left in the download folder is never read for its work."""
        self.record_source({"pr": 308, "pull_requests": [308], "work": [{"pr": 308, "issue": 410}]})
        self.close("cancelled")
        self.list_artifact(listed=False)
        code, output = self.attempt()
        self.assertEqual(code, 0, output)
        self.assertEqual(self.under(ATTEMPT_FOLDER), ["attempt.json", "no-ci-record.json.gz"])
        self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"])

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
                self.assertEqual(self.under(ATTEMPT_FOLDER), ["attempt.json", "no-ci-record.json.gz"])
                self.assertEqual(self.under(FIND), [f"date/{DAY}/{ENTRY}"], "found by its day alone")
                self.assertIn(f"NOTE GitHub lists no ci-record-{ATTEMPT} artifact for run {RUN} attempt {ATTEMPT}, which "
                              f"GitHub concluded {conclusion}: the attempt ended before CI's record job uploaded its record.",
                              output)
                # A replayed event finds the same two files and the entry, byte for byte, and succeeds without uploading.
                uploads = len(self.calls("upload"))
                code, output = self.attempt()
                self.assertEqual(code, 0, output)
                self.assertEqual(len(self.calls("upload")), uploads)
                self.assertEqual(output.count("KEPT "), 3)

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
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(target), "--attempt", "1")
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(path.name for path in target.iterdir()),
                         ["coverage-linux-x64.json", "diagnostics-linux.json", "rust-coverage-linux-x64.json",
                          "rust-tests-linux-x64.json", "test-ledger.json", "tests-linux-x64.json"])
        write_json(downloads / "evidence-linux-x64" / "tests-linux-x64.json", {"target": "linux-x64", "other": 1})
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(self.root / "again"), "--attempt", "1")
        self.assertEqual(code, 1, output)
        self.assertIn("differs from another tests-linux-x64.json already gathered", output)
        self.assertEqual(self.calls(), [])

    def test_gather_takes_a_lone_match_loose_in_its_download_as_it_takes_it_in_its_own_folder(self):
        """download-artifact extracts a pattern's lone match straight into the download path (the record job's
        diagnostics-{macos,linux,windows} on a run with only Linux's recording, as run 52233824026), and several into
        one folder each. gather names files by their own name, and only an attempt's <name>-<n> folder can be left
        out, so a lone loose match gathers the same files as the same artifact in its folder."""
        gathered = {}
        for layout in ("loose", "folder"):
            downloads = self.root / layout
            diagnostics = downloads / "diagnostics" / ("diagnostics-linux" if layout == "folder" else "")
            write_json(diagnostics / "diagnostics-linux.json", {"os": "linux"})
            (diagnostics / "diagnostics-linux.mp4").write_bytes(b"video")
            write_json(diagnostics / "001" / "diagnostics-linux.json", {"os": "linux", "script": 1})
            write_json(downloads / "coverage" / "coverage-json-linux-x64" / "coverage-linux-x64.json", {"target": "linux-x64"})
            target = self.root / f"results-{layout}"
            code, output = self.archive("gather", "--from", str(downloads), "--to", str(target), "--attempt", "1")
            self.assertEqual(code, 0, output)
            gathered[layout] = {path.relative_to(target).as_posix(): path.read_bytes()
                                for path in target.rglob("*") if path.is_file()}
        self.assertEqual(sorted(gathered["loose"]), ["001/diagnostics-linux.json", "coverage-linux-x64.json",
                                                    "diagnostics-linux.json"])
        self.assertEqual(gathered["loose"], gathered["folder"])

    def test_gather_takes_each_per_attempt_artifacts_newest_upload_up_to_its_attempt(self):
        """Each attempt uploads a leg's evidence as <name>-<attempt> and the record job downloads every attempt's:
        gather takes a rerun leg's from the newest attempt up to its own, a leg not rerun from its earlier attempt, none
        from a later attempt, evidence-linux-<n> apart from evidence-linux-x64-<n>, and every other folder (a coverage
        record's) as it is, so two attempts' files of one name never meet. --attempt is required."""
        downloads = self.root / "downloads"
        for attempt in (1, 2, 3):
            write_json(downloads / "evidence" / f"evidence-linux-{attempt}" / "evidence" / "tests-linux-arm64.json",
                       {"target": "linux-arm64", "attempt": attempt})
        write_json(downloads / "evidence" / "evidence-linux-x64-1" / "evidence" / "tests-linux-x64.json",
                   {"target": "linux-x64", "attempt": 1})
        write_json(downloads / "coverage" / "coverage-json-linux-x64" / "coverage-linux-x64.json", {"target": "linux-x64"})
        for attempt, wanted in ((2, 2), (1, 1), (5, 3)):
            with self.subTest(attempt=attempt):
                target = self.root / f"results-{attempt}"
                code, output = self.archive("gather", "--from", str(downloads), "--to", str(target), "--attempt", str(attempt))
                self.assertEqual(code, 0, output)
                self.assertEqual(sorted(path.name for path in target.iterdir()),
                                 ["coverage-linux-x64.json", "tests-linux-arm64.json", "tests-linux-x64.json"])
                self.assertEqual(json.loads((target / "tests-linux-arm64.json").read_text())["attempt"], wanted)
                self.assertEqual(json.loads((target / "tests-linux-x64.json").read_text())["attempt"], 1)
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(self.root / "none"))
        self.assertEqual(code, 2, output)
        self.assertIn("--attempt", output)
        self.assertEqual(self.calls(), [])

    def test_a_probe_of_two_scripts_keeps_each_scripts_sidecar_in_its_numbered_folder(self):
        """eng/run-diagnostics.sh with DIAGNOSTICS_SCRIPTS: 001/ and 002/ each hold that script's
        diagnostics-linux.json, and scripts.txt lists the scripts (the layout validate.attempts_in reads)."""
        downloads = self.root / "downloads"
        probe = downloads / "diagnostics" / "diagnostics-linux"
        for script in ("001", "002"):
            write_json(probe / script / "diagnostics-linux.json", {"os": "linux", "script": script})
            (probe / script / "diagnostics-linux.mp4").write_bytes(b"video")
        (probe / "scripts.txt").write_text("diagnostics/a.json\ndiagnostics/b.json\n")
        write_json(downloads / "evidence" / "evidence-linux" / "123" / "tests-linux-x64.json", {"target": "linux-x64"})
        target = self.root / "results"
        code, output = self.archive("gather", "--from", str(downloads), "--to", str(target), "--attempt", "1")
        self.assertEqual(code, 0, output)
        self.assertEqual(sorted(path.relative_to(target).as_posix() for path in target.rglob("*") if path.is_file()),
                         ["001/diagnostics-linux.json", "002/diagnostics-linux.json", "tests-linux-x64.json"],
                         "only a sidecar keeps a numbered folder")
        self.assertEqual(json.loads((target / "002/diagnostics-linux.json").read_text())["script"], "002")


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
