"""Release safety and idempotency checks; fixtures never execute a binary or access the network."""
from __future__ import annotations

from contextlib import redirect_stdout
from email.message import Message
import hashlib
from http.client import IncompleteRead
import importlib.util
from io import BytesIO, StringIO
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import Mock, patch
from urllib import request as urllib_request
import zipfile
import zlib

from PIL import Image

DISTRIBUTION = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("dou_builder", DISTRIBUTION / "build_release.py")
builder = importlib.util.module_from_spec(spec)
spec.loader.exec_module(builder)
installer = builder.installer
validation_spec = importlib.util.spec_from_file_location("dou_release_validation", DISTRIBUTION / "tests" / "verify_local_release.py")
validation = importlib.util.module_from_spec(validation_spec)
validation_spec.loader.exec_module(validation)
public_spec = importlib.util.spec_from_file_location("dou_public_builder", DISTRIBUTION / "build_public_repo.py")
public_builder = importlib.util.module_from_spec(public_spec)
public_spec.loader.exec_module(public_builder)


def png_chunk(kind: bytes, data: bytes) -> bytes:
    return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xffffffff)


def png(width: int, height: int) -> bytes:
    return (b"\x89PNG\r\n\x1a\n" + png_chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + png_chunk(b"IDAT", zlib.compress((b"\0" + b"\0" * width * 4) * height)) + png_chunk(b"IEND", b""))


def jpeg_comment_or_app(payload: bytes, marker: int = 0xFE) -> bytes:
    buffer = BytesIO()
    Image.new("RGB", (4, 4), "white").save(buffer, "JPEG", progressive=True)
    data = buffer.getvalue()
    segment = bytes((0xFF, marker)) + struct.pack(">H", len(payload) + 2) + payload
    return data[:-2] + segment + data[-2:]  # Between the last scan and the end marker.


def redirect(handler, code: int, source: str, location: str):
    request = urllib_request.Request(source)
    request.timeout = 30
    headers = Message()
    headers["Location"] = location
    with BytesIO() as response:
        return getattr(handler, f"http_error_{code}")(request, response, code, "Moved", headers)


class FakeDownloadResponse(BytesIO):
    def __init__(self, payload: bytes, url: str, *, incomplete: bool = False):
        super().__init__(payload)
        self.url = url
        self.incomplete = incomplete

    def geturl(self) -> str:
        return self.url

    def read(self, size: int = -1) -> bytes:
        data = super().read(size)
        if not data and self.incomplete:
            raise IncompleteRead(b"", 1)
        return data


class ReleaseTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temporary_base = DISTRIBUTION / "tmp" / "release-tests"
        cls.temporary_base.mkdir(parents=True, exist_ok=True)
        cls.temporary = tempfile.TemporaryDirectory(prefix="fixtures-", dir=cls.temporary_base)
        cls.base = Path(cls.temporary.name)
        inputs = cls.base / "inputs"
        cls.motions = inputs / "motions"
        (cls.motions / "atlases").mkdir(parents=True)
        cls.runtime, cls.image, cls.bridge = inputs / "DouDesktopPet.exe", inputs / "standing.png", inputs / "workbuddy_bridge.py"
        cls.reference = inputs / "reference.png"
        cls.runtime.write_bytes(b"MZfixture-only-no-execution")
        cls.image.write_bytes(png(256, 256))
        cls.reference.write_bytes(png(96, 128))
        cls.bridge.write_bytes((DISTRIBUTION.parent / "tools" / "workbuddy_bridge.py").read_bytes())
        (inputs / ".credentials.md").write_text("DO NOT PACKAGE THIS FIXTURE", encoding="utf-8")
        actions = []
        for index in range(8):
            atlas = f"atlases/{index + 1:02d}-action.png"
            (cls.motions / atlas).write_bytes(png(768, 256))
            actions.append({"id": f"action-{index + 1}", "name": f"动作{index + 1}", "cue": "fixture", "atlas": atlas,
                            "frames": [0, 1, 2, 1], "durationsMs": [900, 110, 140, 110]})
        (cls.motions / "motions.json").write_bytes(installer.json_bytes({"schemaVersion": 1, "frameSize": 256, "actions": actions}))
        cls.release = cls.base / "release"
        cls.report = builder.build_release("v0.8.0-test.1", cls.release, cls.runtime, cls.motions, cls.image, cls.bridge,
                                           reference=cls.reference)
        cls.manifest = installer.read_manifest(cls.release / "release.json")
        cls.archive = cls.release / cls.manifest["assetName"]

    @classmethod
    def tearDownClass(cls):
        cls.temporary.cleanup()
        if not any(cls.temporary_base.iterdir()):
            cls.temporary_base.rmdir()
        if not any((DISTRIBUTION / "tmp").iterdir()):
            (DISTRIBUTION / "tmp").rmdir()

    def setUp(self):
        self.case = self.base / self.id().split(".")[-1]
        self.case.mkdir()
        self.root = self.case / "安装目录 with spaces"

    def modified_archive(self, name: str, data: bytes = b"payload", mode: int = 0o100644) -> tuple[Path, dict]:
        target = self.case / "modified.zip"
        with zipfile.ZipFile(self.archive) as original, zipfile.ZipFile(target, "x") as modified:
            for info in original.infolist():
                modified.writestr(info, original.read(info))
            extra = zipfile.ZipInfo(self.manifest["rootDirectory"] + "/" + name)
            extra.create_system = 3
            extra.external_attr = mode << 16
            modified.writestr(extra, data)
        manifest = dict(self.manifest, sha256=installer.digest_file(target))
        return target, manifest

    def build_dual_source_release(self, output: Path) -> dict:
        return builder.build_release("v1.0.0", output, self.runtime, self.motions, self.image, self.bridge,
                                     "gh-owner/gh-repo", reference=self.reference, gitee_repository="gitee-owner/gitee-repo")

    def download_manifest(self) -> dict:
        version, asset_name = self.manifest["version"], self.manifest["assetName"]
        github, gitee = "https://github.com/fixture-owner/fixture-repo", "https://gitee.com/fixture-owner/fixture-repo"
        return dict(self.manifest, mode="github-release", repository="fixture-owner/fixture-repo",
                    giteeRepository="fixture-owner/fixture-repo", giteeReleasePage=f"{gitee}/releases/tag/{version}",
                    downloadUrl=f"{github}/releases/download/{version}/{asset_name}",
                    mirrorDownloadUrl=f"{gitee}/releases/download/{version}/{asset_name}")

    def test_portable_contents_and_local_pin(self):
        self.assertEqual("local-test", self.manifest["mode"])
        self.assertIsNone(self.manifest["downloadUrl"])
        self.assertEqual(installer.digest_file(self.archive), self.manifest["sha256"])
        with zipfile.ZipFile(self.archive) as archive:
            entries, files = installer.archive_plan(archive, self.manifest)
            self.assertEqual(8, sum(name.startswith("art/motions/atlases/") for name in entries))
            self.assertTrue(installer.REQUIRED <= set(files))
            self.assertFalse(any("credentials" in name or "/state/" in name for name in entries))
            self.assertEqual(self.image.read_bytes(), archive.read(entries["art/motions/standing.png"]))
            self.assertEqual(self.reference.read_bytes(), archive.read(entries["art/reference/03-note-warm-white.png"]))
            self.assertNotEqual(archive.read(entries["art/motions/standing.png"]), archive.read(entries["art/reference/03-note-warm-white.png"]))
            metadata = json.loads(archive.read(entries["package.json"]))
            self.assertEqual("art/motions/standing.png", metadata["staticImage"])
            self.assertEqual("art/reference/03-note-warm-white.png", metadata["referenceImage"])
            launcher = archive.read(entries["start-dou.cmd"]).decode("ascii")
            self.assertIn('--motion-pack "%~dp0art\\motions"', launcher)
            self.assertNotIn(str(self.base), launcher)
            readme = archive.read(entries["README.txt"]).decode("utf-8")
            for feature in ("缩放", "单击", "系统托盘", "SessionStart", "LICENSE.md", "All Rights Reserved"):
                self.assertIn(feature, readme)
            license_text = archive.read(entries["LICENSE.md"]).decode("utf-8")
            for clause in ("Copyright (c) 2026 jiao. All Rights Reserved.", "兜学姐", "MIT License"):
                self.assertIn(clause, license_text)

    def test_default_version_and_polished_inputs(self):
        output = self.case / "unused-output"
        with patch.object(builder, "build_release", return_value={}) as build, redirect_stdout(StringIO()):
            self.assertEqual(builder.main(["--output", str(output)]), 0)
        pack = builder.PROJECT / "art" / "series-01-classic" / "motion-pack"
        version, destination, _, motions, image = build.call_args.args[:5]
        author = build.call_args.args[7]
        self.assertEqual((version, destination, motions, image, author),
                         ("v1.0.0", output, pack, pack / "standing.png", "jiao"))

    def test_generated_skill_is_self_contained_with_workbuddy_metadata(self):
        guide = "references/setup-guide.md"
        with zipfile.ZipFile(self.report["skillZip"]) as skill:
            self.assertEqual(
                {"dou-desktop-pet/SKILL.md", "dou-desktop-pet/LICENSE.md",
                 "dou-desktop-pet/release.json", "dou-desktop-pet/scripts/install.py", f"dou-desktop-pet/{guide}"},
                set(skill.namelist()),
            )
            text = skill.read("dou-desktop-pet/SKILL.md").decode("utf-8")
            metadata, closing, _ = text.partition("\n---\n")
            self.assertEqual("\n---\n", closing)
            for field in ("name", "description"):
                self.assertIn(f"\n{field}:", metadata)
            source_text = (builder.SKILL_SOURCE / "SKILL.md").read_text(encoding="utf-8")
            source_metadata = source_text.partition("\n---\n")[0]
            self.assertEqual(
                [
                    *source_metadata.splitlines(),
                    'display_name: "兜学姐桌宠安装助手"',
                    'display_name_en: "Dou Desktop Pet Installer"',
                    'description_zh: "一句话在 Windows 上装好兜学姐桌宠：自动从官方源下载绿色版，校验 SHA-256 哈希并安全解压，'
                    '自动配置 WorkBuddy 状态联动与桌面快捷方式。技能包本身不含任何二进制与素材，'
                    '无需折腾额外环境，支持已装检测、离线包兜底、一键关闭与无残留卸载。"',
                    'description_en: "One-click Windows installer for Dou Desktop Pet: automatically downloads the portable '
                    'release from official mirrors (Gitee primary, GitHub fallback), verifies SHA-256 checksums, configures '
                    'WorkBuddy status hooks, and creates a desktop shortcut. Contains no binaries or media assets, requires no '
                    'extra runtime dependencies, and supports idempotent re-checks, offline archive install, stop, and clean uninstall."',
                    'examples_zh:',
                    '  - "帮我安装兜学姐桌宠"',
                    '  - "帮我关闭兜学姐桌宠"',
                    '  - "帮我卸载兜学姐桌宠"',
                    'examples_en:',
                    '  - "Install Dou Desktop Pet on Windows"',
                    '  - "Close Dou Desktop Pet"',
                    '  - "Uninstall Dou Desktop Pet"',
                    'version: "0.8.0-test.1"',
                    'author: "jiao"',
                ],
                metadata.splitlines(),
            )
            self.assertNotIn("python -B", text)
            self.assertIn(guide, text)
            self.assertIn("All Rights Reserved", text)
            self.assertIn("LICENSE.md", text)
            self.assertEqual((builder.SKILL_SOURCE / guide).read_bytes(), skill.read(f"dou-desktop-pet/{guide}"))
            self.assertEqual(builder.LICENSE_FILE.read_bytes(), skill.read("dou-desktop-pet/LICENSE.md"))
            self.assertEqual(builder.LICENSE_FILE.read_bytes(), (builder.SKILL_SOURCE / "LICENSE.md").read_bytes())
            self.assertEqual(self.manifest, json.loads(skill.read("dou-desktop-pet/release.json")))

    def test_release_metadata_closes_both_zips_and_source_digests(self):
        result = validation.verify_release_metadata(self.release, self.manifest)
        self.assertTrue(result["checksumFileVerified"])
        self.assertTrue(result["buildReportMatchesPackage"])
        self.assertTrue(result["skillManifestMatchesRelease"])
        self.assertTrue(result["generatedSkillDirectoryMatchesZip"])
        self.assertEqual([256, 256], result["sourceImageSize"])

    def test_release_metadata_validates_each_gitee_field(self):
        output = self.case / "dual-source"
        report = self.build_dual_source_release(output)
        manifest = installer.read_manifest(output / "release.json")
        self.assertTrue(validation.verify_release_metadata(output, manifest)["buildReportMatchesPackage"])
        for field in ("giteeRepository", "giteeReleasePage", "mirrorDownloadUrl"):
            with self.subTest(field=field):
                self.assertEqual(manifest[field], report[field])
                tampered = dict(report, **{field: "changed fixture value"})
                (output / "build-report.json").write_bytes(installer.json_bytes(tampered))
                with self.assertRaisesRegex(ValueError, field):
                    validation.verify_release_metadata(output, manifest)

    def test_local_verification_uses_explicit_archive_for_both_manifest_modes(self):
        dual_source = self.case / "dual-source"
        self.build_dual_source_release(dual_source)
        run = validation.run
        for release in (self.release, dual_source):
            manifest = installer.read_manifest(release / "release.json")
            archive = release / manifest["assetName"]
            evidence = self.case / f"results-{manifest['mode']}"

            def run_with_fixture_runtime(arguments, cwd, payload=None):
                if arguments[0] == sys.executable:
                    self.assertEqual(str(archive), arguments[arguments.index("--archive") + 1])
                    return run(arguments, cwd, payload)
                self.assertEqual("DouDesktopPet.exe", Path(arguments[0]).name)
                return {"exitCode": 0}

            argv = ["verify_local_release.py", str(release), "--evidence-dir", str(evidence)]
            stdout = StringIO()
            with self.subTest(mode=manifest["mode"]), patch.object(sys, "argv", argv), redirect_stdout(stdout):
                with patch.object(validation, "run", side_effect=run_with_fixture_runtime):
                    self.assertEqual(0, validation.main(), stdout.getvalue())
                report = json.loads((evidence / "local-release-validation.json").read_bytes())
                self.assertIs(report["remoteDownloadVerified"], False)
                self.assertIs(report["installation"]["downloadPerformed"], False)
                self.assertTrue(report["sameArchiveReinstallVerified"])

    def test_changed_checksum_record_is_rejected(self):
        release = self.case / "copied-release"
        shutil.copytree(self.release, release)
        sums = release / "SHA256SUMS.txt"
        text = sums.read_text(encoding="ascii")
        sums.write_text("0" * 64 + text[64:], encoding="ascii")
        with self.assertRaisesRegex(ValueError, "checksum file"):
            validation.verify_release_metadata(release, self.manifest)

    def test_changed_static_source_digest_is_rejected(self):
        release = self.case / "copied-release"
        shutil.copytree(self.release, release)
        path = release / "build-report.json"
        report = json.loads(path.read_bytes())
        report["sourceImageSha256"] = "0" * 64
        path.write_bytes(installer.json_bytes(report))
        with self.assertRaisesRegex(ValueError, "source digest"):
            validation.verify_release_metadata(release, self.manifest)

    @unittest.skipUnless(os.name == "nt", "Native cmd.exe quoting check requires Windows")
    def test_launcher_command_preserves_a_spaced_path_argument(self):
        directory = self.case / "cmd path with spaces"
        directory.mkdir()
        launcher = directory / "check.cmd"
        launcher.write_text('@echo off\nif "%~1"=="%~dp0expected state" exit /b 0\nexit /b 7\n', encoding="ascii")
        result = subprocess.run(validation.cmd_launcher_command(launcher, directory / "expected state"),
                                cwd=self.case, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(0, result.returncode, validation.decode(result.stderr))

    def test_action_count_can_shrink_or_expand_within_player_limits(self):
        motions = self.case / "motion-pack"
        shutil.copytree(self.motions, motions)
        value = json.loads((motions / "motions.json").read_bytes())
        original = value["actions"]
        for count in (1, 9):
            actions = [dict(original[index % len(original)], id=f"action-{index + 1}") for index in range(count)]
            (motions / "motions.json").write_bytes(installer.json_bytes(dict(value, actions=actions)))
            output = self.case / f"release-{count}"
            report = builder.build_release(f"v0.8.0-count.{count}", output, self.runtime, motions, self.image, self.bridge,
                                           reference=self.reference)
            self.assertEqual(count, report["motionCount"])
            self.assertEqual(count, installer.read_manifest(output / "release.json")["motionCount"])
        for count in (0, 33):
            actions = [dict(original[0], id=f"action-{index + 1}") for index in range(count)]
            (motions / "motions.json").write_bytes(installer.json_bytes(dict(value, actions=actions)))
            with self.assertRaisesRegex(ValueError, "1 to 32 actions"):
                builder.motion_files(motions)

    def test_dense_atlas_and_decoded_frame_limits(self):
        motions = self.case / "motion-pack"
        shutil.copytree(self.motions, motions)
        manifest = json.loads((motions / "motions.json").read_bytes())
        base = manifest["actions"][0]
        dense = dict(base, atlas="atlases/dense.png", frames=[63, 31, 0], durationsMs=[40, 50, 60])
        tail = dict(base, id="tail", atlas="atlases/tail.png", frames=[0], durationsMs=[50])
        manifest["actions"] = [dict(dense, id=f"dense-{i}") for i in range(8)]
        (motions / "motions.json").write_bytes(installer.json_bytes(manifest))
        (motions / dense["atlas"]).write_bytes(png(64 * 256, 256))
        self.assertEqual(len(builder.motion_files(motions)[1]), 8)
        manifest["actions"].append(tail)
        (motions / "motions.json").write_bytes(installer.json_bytes(manifest))
        (motions / tail["atlas"]).write_bytes(png(256, 256))
        with self.assertRaisesRegex(ValueError, "at most 512"):
            builder.motion_files(motions)
        (motions / dense["atlas"]).write_bytes(png(65 * 256, 256))
        with self.assertRaisesRegex(ValueError, "do not fit the atlas"):
            builder.motion_files(motions)

    def test_install_and_reinstall_preserve_state(self):
        first = installer.install_archive(self.manifest, self.archive, self.root)
        self.assertFalse(first["alreadyInstalled"])
        state = Path(first["stateDirectory"])
        state.mkdir()
        marker = state / "user-state.json"
        marker.write_text('{"keep":true}', encoding="utf-8")
        second = installer.install_archive(self.manifest, self.archive, self.root)
        self.assertTrue(second["alreadyInstalled"])
        self.assertEqual('{"keep":true}', marker.read_text(encoding="utf-8"))
        self.assertIn("..\\..\\state", Path(first["startLauncher"]).read_text())
        self.assertNotIn(str(self.base), Path(first["startLauncher"]).read_text())

    def test_modified_existing_file_is_not_overwritten(self):
        result = installer.install_archive(self.manifest, self.archive, self.root)
        target = Path(result["installedDirectory"]) / "runtime" / "DouDesktopPet.exe"
        target.write_bytes(b"user modification")
        with self.assertRaisesRegex(ValueError, "modified or is missing"):
            installer.install_archive(self.manifest, self.archive, self.root)
        self.assertEqual(b"user modification", target.read_bytes())

    def test_different_existing_launcher_is_not_overwritten(self):
        launcher = self.root / "launchers" / self.manifest["version"] / "start-dou.cmd"
        launcher.parent.mkdir(parents=True)
        launcher.write_bytes(b"user launcher")
        with self.assertRaisesRegex(ValueError, "existing launcher differs"):
            installer.install_archive(self.manifest, self.archive, self.root)
        self.assertEqual(b"user launcher", launcher.read_bytes())
        self.assertFalse((self.root / "versions").exists())

    def test_checksum_mismatch_extracts_nothing(self):
        manifest = dict(self.manifest, sha256="0" * 64)
        with self.assertRaisesRegex(ValueError, "SHA-256 mismatch"):
            installer.install_archive(manifest, self.archive, self.root)
        self.assertFalse(self.root.exists())

    def test_install_reads_the_verified_snapshot_after_the_source_changes(self):
        source = self.case / "external.zip"
        shutil.copyfile(self.archive, source)
        open_zip = zipfile.ZipFile

        def replace_source_before_opening_zip(snapshot):
            source.write_bytes(b"replacement after verification")
            return open_zip(snapshot)

        with patch.object(installer.zipfile, "ZipFile", side_effect=replace_source_before_opening_zip):
            result = installer.install_archive(self.manifest, source, self.root)
        installed = Path(result["installedDirectory"]) / "runtime" / "DouDesktopPet.exe"
        self.assertEqual(self.runtime.read_bytes(), installed.read_bytes())
        self.assertEqual(b"replacement after verification", source.read_bytes())

    def test_archive_over_size_limit_extracts_nothing(self):
        with patch.object(installer, "MAX_ARCHIVE", self.archive.stat().st_size - 1):
            with self.assertRaisesRegex(ValueError, "size limit"):
                installer.install_archive(self.manifest, self.archive, self.root)
        self.assertFalse(self.root.exists())

    def test_launcher_is_published_only_after_a_complete_write(self):
        launchers = self.root / "launchers" / self.manifest["version"]
        with patch.object(installer.os, "fsync", side_effect=OSError("fixture write interrupted")):
            with self.assertRaisesRegex(OSError, "write interrupted"):
                installer.install_archive(self.manifest, self.archive, self.root)
        self.assertEqual([], list(launchers.iterdir()))
        result = installer.install_archive(self.manifest, self.archive, self.root)
        self.assertTrue(result["alreadyInstalled"])
        self.assertEqual(installer.launcher_bytes(self.manifest["version"], False), Path(result["startLauncher"]).read_bytes())

    def test_traversal_is_rejected_before_install(self):
        archive, manifest = self.modified_archive("../../escaped.txt")
        with self.assertRaisesRegex(ValueError, "Unsafe archive member"):
            installer.install_archive(manifest, archive, self.root)
        self.assertFalse(self.root.exists())
        self.assertFalse((self.case / "escaped.txt").exists())

    def test_case_collision_is_rejected(self):
        archive, manifest = self.modified_archive("runtime/doudesktoppet.EXE")
        with self.assertRaisesRegex(ValueError, "case-colliding"):
            installer.install_archive(manifest, archive, self.root)
        self.assertFalse(self.root.exists())

    def test_corrupt_payload_leaves_no_partial_version(self):
        archive = self.case / "corrupt.zip"
        with zipfile.ZipFile(self.archive) as original, zipfile.ZipFile(archive, "x") as modified:
            for info in original.infolist():
                data = original.read(info)
                if info.filename.endswith("/runtime/DouDesktopPet.exe"):
                    data = b"X" * len(data)
                modified.writestr(info, data)
        manifest = dict(self.manifest, sha256=installer.digest_file(archive))
        with self.assertRaisesRegex(ValueError, "file verification failed"):
            installer.install_archive(manifest, archive, self.root)
        self.assertFalse((self.root / "versions" / self.manifest["version"]).exists())
        self.assertEqual([], list((self.root / "versions").iterdir()))

    def test_symbolic_link_member_is_rejected(self):
        archive, manifest = self.modified_archive("link", b"../../outside", 0o120777)
        with self.assertRaisesRegex(ValueError, "Unsupported archive member"):
            installer.install_archive(manifest, archive, self.root)

    def test_windows_special_paths_are_rejected(self):
        for member in ("AUX.txt", "trailing.", "folder\\escape", "data:stream", "folder//empty"):
            with self.subTest(member=member), self.assertRaises(ValueError):
                installer.safe_relative(member)

    def test_symlink_or_junction_install_root_is_rejected(self):
        target = self.case / "outside"
        target.mkdir()
        try:
            self.root.symlink_to(target, target_is_directory=True)
        except OSError:
            if os.name != "nt":
                self.skipTest("Symlink creation not available")
            result = subprocess.run(["cmd.exe", "/c", "mklink", "/J", str(self.root), str(target)], capture_output=True)
            if result.returncode:
                self.skipTest("Neither symlink nor junction creation is available")
        try:
            with self.assertRaisesRegex(ValueError, "reparse point"):
                installer.install_archive(self.manifest, self.archive, self.root)
            self.assertEqual([], list(target.iterdir()))
        finally:
            if self.root.is_symlink():
                self.root.unlink()
            else:
                self.root.rmdir()

    def test_invalid_pinned_remote_url_is_rejected(self):
        value = dict(self.manifest, mode="github-release", repository="fixture-owner/fixture-repo", downloadUrl="https://github.com/fixture-owner/fixture-repo/releases/latest/download/pet.zip")
        path = self.case / "release.json"
        path.write_bytes(installer.json_bytes(value))
        with self.assertRaisesRegex(ValueError, "exact pinned"):
            installer.read_manifest(path)

    def test_local_skill_refuses_implicit_remote_download(self):
        result = subprocess.run([
            sys.executable, "-B", str(Path(self.report["skillDirectory"]) / "scripts" / "install.py"),
            "--install-root", str(self.root),
        ], capture_output=True, text=True, encoding="utf-8")
        self.assertEqual(1, result.returncode)
        self.assertIn("Pass --archive explicitly", result.stderr)
        self.assertFalse(self.root.exists())

    def test_generated_skill_runs_from_an_unrelated_directory(self):
        result = subprocess.run([
            sys.executable, "-B", str(Path(self.report["skillDirectory"]) / "scripts" / "install.py"),
            "--archive", str(self.archive), "--install-root", str(self.root),
        ], cwd=self.case, capture_output=True, text=True, encoding="utf-8")
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertFalse(json.loads(result.stdout)["downloadPerformed"])

    def run_installer(self, *options):
        return subprocess.run([
            sys.executable, "-B", str(Path(self.report["skillDirectory"]) / "scripts" / "install.py"),
            "--archive", str(self.archive), "--install-root", str(self.root), *options,
        ], cwd=self.case, capture_output=True, text=True, encoding="utf-8", timeout=30)

    def test_default_install_keeps_hook_and_shortcut_setup_opt_in(self):
        settings = self.case / "settings.json"
        settings.write_bytes(b'{"keep":"settings"}\n')
        output = StringIO()
        with patch.object(installer, "configure_installed_hooks") as configure:
            with patch.object(installer, "desktop_directory") as desktop, redirect_stdout(output):
                self.assertEqual(0, installer.main(["--manifest", str(self.release / "release.json"),
                                                   "--archive", str(self.archive), "--install-root", str(self.root),
                                                   "--settings-path", str(settings)]))
        configure.assert_not_called()
        desktop.assert_not_called()
        result = json.loads(output.getvalue())
        self.assertFalse({"hooksInstalled", "hooksSettingsPath", "desktopShortcut"} & set(result))
        self.assertEqual(b'{"keep":"settings"}\n', settings.read_bytes())
        self.assertFalse((self.root / installer.SHORTCUT_RECEIPT).exists())

    def test_generated_installer_can_opt_in_to_hooks_and_a_temp_desktop_launcher(self):
        settings = self.case / "profile" / "settings.json"
        settings.parent.mkdir()
        foreign = {"type": "command", "command": "echo retain-this-hook", "timeout": 7}
        settings.write_bytes(installer.json_bytes({"theme": "keep", "hooks": {"Stop": [{"hooks": [foreign]}]}}))
        desktop = self.case / "桌面 with spaces"
        options = ("--install-hooks", "--settings-path", str(settings), "--desktop-shortcut", "--shortcut-dir", str(desktop))
        for index in range(2):
            result = self.run_installer(*options)
            self.assertEqual(0, result.returncode, result.stderr)
            summary = json.loads(result.stdout)
            self.assertTrue(summary["hooksInstalled"])
            self.assertEqual(str(settings), summary["hooksSettingsPath"])
            self.assertEqual(index == 0, summary["hooksChanged"])
            self.assertEqual(index != 0, summary["alreadyInstalled"])
            self.assertFalse(summary["downloadPerformed"])
            shortcut = desktop / installer.SHORTCUT_NAME
            self.assertEqual(str(shortcut), summary["desktopShortcut"])
            installed_dir = Path(summary["installedDirectory"])
            expected_shortcut = installer.windows_shortcut_bytes(
                installed_dir / "runtime" / "DouDesktopPet.exe",
                installed_dir / "art" / "motions",
                Path(summary["stateDirectory"]),
            )
            self.assertEqual(expected_shortcut, shortcut.read_bytes())
            self.assertTrue(shortcut.read_bytes().startswith(b"\x4c\x00\x00\x00"))
            configured = json.loads(settings.read_bytes())
            self.assertEqual("keep", configured["theme"])
            self.assertEqual({"hooks": [foreign]}, configured["hooks"]["Stop"][0])
            self.assertEqual(11, len(configured["hooks"]))
            self.assertEqual(2, len(configured["hooks"]["Stop"]))
            command = configured["hooks"]["SessionStart"][0]["hooks"][0]["command"]
            self.assertIn('"' + Path(summary["bridgePath"]).as_posix() + '" SessionStart', command)
            self.assertIn('--state-dir "' + Path(summary["stateDirectory"]).as_posix() + '"', command)
            self.assertNotIn("--expected-cwd", command)

    def test_uninstall_hooks_uses_the_existing_installation_without_manifest_or_network(self):
        settings = self.case / "settings.json"
        foreign = {"type": "command", "command": "echo retain-this-hook", "timeout": 7}
        retained = {"keep": True, "hooks": {"Stop": [{"hooks": [foreign]}]}}
        settings.write_bytes(installer.json_bytes(retained))
        first = self.run_installer("--install-hooks", "--settings-path", str(settings))
        self.assertEqual(0, first.returncode, first.stderr)
        output = StringIO()
        with patch.object(installer, "read_manifest") as manifest, patch.object(installer, "download_from_manifest") as download:
            with redirect_stdout(output):
                self.assertEqual(0, installer.main(["--uninstall-hooks", "--manifest", str(self.case / "missing.json"),
                                                   "--install-root", str(self.root), "--settings-path", str(settings)]))
        manifest.assert_not_called()
        download.assert_not_called()
        summary = json.loads(output.getvalue())
        self.assertEqual((summary["hooksInstalled"], summary["downloadPerformed"]), (False, False))
        self.assertEqual(str(settings), summary["hooksSettingsPath"])
        self.assertEqual(retained, json.loads(settings.read_bytes()))
        self.assertNotIn("desktopShortcut", summary)

    def test_uninstall_with_missing_settings_does_not_need_a_package_or_create_directories(self):
        settings = self.case / "missing" / "settings.json"
        output = StringIO()
        with patch.object(installer, "read_manifest") as manifest, patch.object(installer, "download_from_manifest") as download:
            with redirect_stdout(output):
                self.assertEqual(0, installer.main(["--uninstall-hooks", "--install-root", str(self.root),
                                                   "--settings-path", str(settings)]))
        manifest.assert_not_called()
        download.assert_not_called()
        self.assertFalse(json.loads(output.getvalue())["hooksInstalled"])
        self.assertFalse(settings.parent.exists())
        self.assertFalse(self.root.exists())

    def test_hook_setup_refuses_malformed_settings_without_overwriting_them(self):
        settings = self.case / "settings.json"
        settings.write_bytes(b'{"hooks":[] }\n')
        result = self.run_installer("--install-hooks", "--settings-path", str(settings),
                                    "--desktop-shortcut", "--shortcut-dir", str(self.case / "desktop"))
        self.assertEqual(1, result.returncode)
        self.assertIn("hook setup failed", result.stderr)
        self.assertEqual(b'{"hooks":[] }\n', settings.read_bytes())
        self.assertFalse((self.case / "desktop").exists())

    def test_offline_hook_removal_does_not_execute_a_modified_installed_bridge(self):
        installed = installer.install_archive(self.manifest, self.archive, self.root)
        bridge_path = Path(installed["bridgePath"])
        bridge_path.write_bytes(b"raise RuntimeError('modified fixture must not run')\n")
        with self.assertRaisesRegex(ValueError, "No verified installed bridge"):
            installer.find_installed_bridge(self.root)

    def test_default_desktop_destination_uses_the_windows_folder_api(self):
        if os.name != "nt":
            self.skipTest("The desktop folder API is available only on Windows")
        selected = self.case / "redirected desktop"

        def select_desktop(window, folder, token, flags, output):
            self.assertEqual((window, folder, token, flags), (None, 0x0010, None, 0))
            output.value = str(selected)
            return 0

        with patch("ctypes.windll.shell32.SHGetFolderPathW", side_effect=select_desktop):
            self.assertEqual(selected, installer.desktop_directory())
        installed = installer.install_archive(self.manifest, self.archive, self.root)
        with patch.object(installer, "desktop_directory", return_value=selected):
            self.assertEqual(str(selected / installer.SHORTCUT_NAME), installer.install_desktop_shortcut(installed))
        self.assertTrue((selected / installer.SHORTCUT_NAME).is_file())

    def test_owned_desktop_launcher_can_follow_a_version_upgrade(self):
        first = installer.install_archive(self.manifest, self.archive, self.root)
        desktop = self.case / "desktop"
        shortcut = Path(installer.install_desktop_shortcut(first, desktop))
        original = shortcut.read_bytes()
        release = self.case / "upgraded-release"
        report = builder.build_release("v0.8.0-test.2", release, self.runtime, self.motions, self.image, self.bridge,
                                       reference=self.reference)
        manifest = installer.read_manifest(release / "release.json")
        second = installer.install_archive(manifest, Path(report["archive"]), self.root)
        self.assertEqual(str(shortcut), installer.install_desktop_shortcut(second, desktop))
        self.assertNotEqual(original, shortcut.read_bytes())
        second_dir = Path(second["installedDirectory"])
        self.assertEqual(
            installer.windows_shortcut_bytes(second_dir / "runtime" / "DouDesktopPet.exe",
                                             second_dir / "art" / "motions", Path(second["stateDirectory"])),
            shortcut.read_bytes(),
        )

    def test_owned_legacy_cmd_shortcut_is_cleaned_up_when_migrating_to_lnk(self):
        installed = installer.install_archive(self.manifest, self.archive, self.root)
        desktop = self.case / "desktop"
        desktop.mkdir()
        legacy = desktop / installer.LEGACY_SHORTCUT_NAME
        legacy_bytes = installer.shortcut_bytes(Path(installed["startLauncher"]))
        legacy.write_bytes(legacy_bytes)
        (self.root / installer.SHORTCUT_RECEIPT).write_bytes(installer.json_bytes({
            "schemaVersion": 1, "product": installer.PRODUCT,
            "shortcutPath": str(legacy), "sha256": hashlib.sha256(legacy_bytes).hexdigest(),
        }))
        created = Path(installer.install_desktop_shortcut(installed, desktop))
        self.assertEqual(desktop / installer.SHORTCUT_NAME, created)
        self.assertTrue(created.is_file())
        self.assertFalse(legacy.exists())

    @unittest.skipUnless(os.name == "nt", "Native .lnk verification requires Windows")
    def test_windows_lnk_shortcut_resolves_target_arguments_and_icon(self):
        installed = installer.install_archive(self.manifest, self.archive, self.root)
        desktop = self.case / "桌面 shortcut with spaces"
        shortcut = Path(installer.install_desktop_shortcut(installed, desktop))
        probe = (
            "[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); "
            "$sh = New-Object -ComObject WScript.Shell; "
            f"$sc = $sh.CreateShortcut('{str(shortcut)}'); "
            "[PSCustomObject]@{Target=$sc.TargetPath; Args=$sc.Arguments; Dir=$sc.WorkingDirectory; Icon=$sc.IconLocation} | ConvertTo-Json -Compress"
        )
        result = subprocess.run(["powershell", "-NoProfile", "-Command", probe], capture_output=True,
                                creationflags=subprocess.CREATE_NO_WINDOW, check=True)
        parsed = json.loads(result.stdout.decode("utf-8"))
        exe = Path(installed["installedDirectory"]) / "runtime" / "DouDesktopPet.exe"
        self.assertEqual(str(exe), parsed["Target"])
        self.assertIn(str(Path(installed["installedDirectory"]) / "art" / "motions"), parsed["Args"])
        self.assertIn(installed["stateDirectory"], parsed["Args"])
        self.assertEqual(str(exe.parent), parsed["Dir"])
        self.assertEqual(f"{exe},0", parsed["Icon"])

    def test_desktop_setup_preserves_unrelated_and_user_modified_launchers(self):
        installed = installer.install_archive(self.manifest, self.archive, self.root)
        desktop = self.case / "desktop"
        desktop.mkdir()
        shortcut = desktop / installer.SHORTCUT_NAME
        shortcut.write_bytes(b"user shortcut fixture\r\n")
        with self.assertRaisesRegex(ValueError, "unrelated or modified"):
            installer.install_desktop_shortcut(installed, desktop)
        self.assertEqual(b"user shortcut fixture\r\n", shortcut.read_bytes())
        shortcut.unlink()
        installer.install_desktop_shortcut(installed, desktop)
        shortcut.write_bytes(b"user changed the generated launcher\r\n")
        with self.assertRaisesRegex(ValueError, "unrelated or modified"):
            installer.install_desktop_shortcut(installed, desktop)
        self.assertEqual(b"user changed the generated launcher\r\n", shortcut.read_bytes())

    def test_unencodable_shortcut_paths_use_a_windows_short_path(self):
        target = self.case / "扩展字符" / "start-dou.cmd"
        with patch.object(installer, "command_encoding", return_value="ascii"):
            with patch.object(installer, "short_command_path", return_value="C:/short/start-dou.cmd"):
                self.assertEqual(b'@echo off\r\ncall "C:/short/start-dou.cmd"\r\n', installer.shortcut_bytes(target))

    @unittest.skipUnless(os.name == "nt", "Native cmd.exe shortcut quoting check requires Windows")
    def test_shortcut_call_handles_spaces_chinese_and_literal_percent_signs(self):
        directory = self.case / "本地 launcher with spaces"
        directory.mkdir()
        launcher = directory / "%SHORTCUT_CHECK%.cmd"
        launcher.write_bytes(b"@echo off\r\necho shortcut-fixture-ok\r\n")
        shortcut = self.case / "shortcut.cmd"
        with patch.object(installer, "short_command_path", return_value=str(launcher)):
            shortcut.write_bytes(installer.shortcut_bytes(launcher))
        command = validation.cmd_launcher_command(shortcut)
        result = subprocess.run(command, cwd=self.case, env=dict(os.environ, SHORTCUT_CHECK="WRONG"),
                                capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(0, result.returncode, validation.decode(result.stderr))
        self.assertEqual(b"shortcut-fixture-ok\r\n", result.stdout)

    def test_hook_install_and_remove_flags_are_mutually_exclusive(self):
        settings = self.case / "settings.json"
        result = self.run_installer("--install-hooks", "--uninstall-hooks", "--settings-path", str(settings))
        self.assertNotEqual(0, result.returncode)
        self.assertFalse(self.root.exists())
        self.assertFalse(settings.exists())

    def test_repository_mode_is_explicit_and_never_claims_download_success(self):
        output = self.case / "remote-configured"
        report = builder.build_release("v0.8.0-test.2", output, self.runtime, self.motions, self.image, self.bridge,
                                       "fixture-owner/fixture-repo", reference=self.reference)
        manifest = installer.read_manifest(output / "release.json")
        self.assertEqual("github-release", manifest["mode"])
        self.assertIn("/releases/download/v0.8.0-test.2/", manifest["downloadUrl"])
        self.assertFalse(report["remoteDownloadVerified"])
        self.assertFalse(report["workBuddyImportVerified"])
        self.assertTrue(report["publicationRequired"])

    def test_existing_build_output_is_preserved(self):
        marker = self.case / "existing-output"
        marker.mkdir()
        (marker / "user-file").write_bytes(b"keep")
        with self.assertRaisesRegex(ValueError, "Output already exists"):
            builder.build_release("v0.8.0-test.3", marker, self.runtime, self.motions, self.image, self.bridge,
                                  reference=self.reference)
        self.assertEqual(b"keep", (marker / "user-file").read_bytes())

    def test_untrusted_redirect_host_is_rejected(self):
        for url in ("http://github.com/o/r", "https://example.com/file.zip", "https://github.com@evil.example/file.zip",
                    "https://@github.com/o/r", "https://:@github.com/o/r", "https://gitee.com/o/r/releases/download/v1/f.zip"):
            with self.subTest(url=url), self.assertRaises(ValueError):
                installer._allowed_download_url(url)
        installer._allowed_download_url("https://gitee.com/login-team/repo/releases/download/v1.0.0/pet.zip", allow_gitee=True)
        for bad_gitee in ("https://gitee.com/login", "https://gitee.com/login/step",
                          "https://gitee.com/users/sign_in", "https://gitee.com/users/sign_in/step",
                          "https://example.com/pet.zip"):
            with self.subTest(bad_gitee=bad_gitee), self.assertRaises(ValueError):
                installer._allowed_download_url(bad_gitee, allow_gitee=True)

    def test_302_and_308_redirects_apply_the_correct_download_allowlist(self):
        manifest = self.download_manifest()
        for code in (302, 308):
            for source, allow_gitee, location in (
                (manifest["downloadUrl"], False, manifest["mirrorDownloadUrl"]),
                (manifest["mirrorDownloadUrl"], True, manifest["downloadUrl"]),
                (manifest["mirrorDownloadUrl"], True, "/login"),
                (manifest["mirrorDownloadUrl"], True, "/users/sign_in/step"),
            ):
                handler = installer.ReleaseRedirects(allow_gitee=allow_gitee)
                parent = Mock()
                handler.add_parent(parent)
                with self.subTest(code=code, location=location), self.assertRaises(ValueError):
                    redirect(handler, code, source, location)
                parent.open.assert_not_called()

            handler = installer.ReleaseRedirects(allow_gitee=True)
            parent = Mock()
            handler.add_parent(parent)
            location = "/login-team/repo/releases/download/v1/pet.zip"
            with self.subTest(code=code, location=location):
                self.assertIs(parent.open.return_value, redirect(handler, code, manifest["mirrorDownloadUrl"], location))
                self.assertEqual("https://gitee.com" + location, parent.open.call_args.args[0].full_url)

    def test_308_redirect_also_works_with_a_legacy_handler_without_308(self):
        current_handler = urllib_request.HTTPRedirectHandler

        class LegacyRedirects(urllib_request.BaseHandler):
            http_error_302 = current_handler.http_error_302

            def redirect_request(self, request, fp, code, message, headers, location):
                if code == 308:
                    raise AssertionError("Legacy handler does not recognize 308.")
                return current_handler.redirect_request(self, request, fp, code, message, headers, location)

        legacy_spec = importlib.util.spec_from_file_location("dou_legacy_installer", installer.__file__)
        legacy_installer = importlib.util.module_from_spec(legacy_spec)
        with patch.object(urllib_request, "HTTPRedirectHandler", LegacyRedirects):
            legacy_spec.loader.exec_module(legacy_installer)

        handler = legacy_installer.ReleaseRedirects(allow_gitee=True)
        parent = Mock()
        handler.add_parent(parent)
        source = self.download_manifest()["mirrorDownloadUrl"]
        with self.assertRaisesRegex(ValueError, "login page"):
            redirect(handler, 308, source, "/login")
        parent.open.assert_not_called()
        self.assertIs(parent.open.return_value, redirect(handler, 308, source, "https://foruda.gitee.com/pet.zip"))

    def test_dual_source_gitee_mirror_manifest_and_validation(self):
        with self.assertRaisesRegex(ValueError, "--gitee-repo requires --repo"):
            builder.build_release("v1.0.0-bad", self.case / "bad-gitee", self.runtime, self.motions, self.image, self.bridge,
                                  reference=self.reference, gitee_repository="gitee-owner/gitee-repo")
        output = self.case / "dual-source"
        report = self.build_dual_source_release(output)
        manifest = installer.read_manifest(output / "release.json")
        self.assertEqual("gitee-owner/gitee-repo", manifest["giteeRepository"])
        self.assertEqual("https://gitee.com/gitee-owner/gitee-repo/releases/tag/v1.0.0", manifest["giteeReleasePage"])
        self.assertEqual(
            "https://gitee.com/gitee-owner/gitee-repo/releases/download/v1.0.0/dou-desktop-pet-v1.0.0-windows.zip",
            manifest["mirrorDownloadUrl"],
        )
        self.assertEqual(manifest["mirrorDownloadUrl"], report["mirrorDownloadUrl"])
        tampered = dict(manifest, mirrorDownloadUrl="https://gitee.com/evil/repo/releases/download/v1.0.0/dou-desktop-pet-v1.0.0-windows.zip")
        tampered_path = self.case / "tampered-mirror.json"
        tampered_path.write_bytes(installer.json_bytes(tampered))
        with self.assertRaisesRegex(ValueError, "pinned Gitee"):
            installer.read_manifest(tampered_path)

    def test_download_archive_rejects_html_login_response_and_cleans_up(self):
        target = self.case / "downloaded.zip"
        url = self.download_manifest()["mirrorDownloadUrl"]
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.return_value = FakeDownloadResponse(b"<html>login required</html>", url)
            with self.assertRaisesRegex(ValueError, "not a valid ZIP"):
                installer.download_archive(url, target, allow_gitee=True)
        self.assertFalse(target.exists())

    def test_downloads_preserve_a_preexisting_target(self):
        manifest = self.download_manifest()
        target = self.case / "existing.zip"
        target.write_bytes(b"keep this target")
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.side_effect = [
                FakeDownloadResponse(b"PK\x03\x04fixture", manifest[key])
                for key in ("downloadUrl", "mirrorDownloadUrl", "downloadUrl")
            ]
            with self.assertRaises(FileExistsError):
                installer.download_archive(manifest["downloadUrl"], target)
            with self.assertRaisesRegex(RuntimeError, "Automatic download failed"):
                installer.download_from_manifest(manifest, target)
        self.assertEqual(b"keep this target", target.read_bytes())

    def test_download_prefers_gitee_and_falls_back_to_github_on_wrong_digest(self):
        manifest = self.download_manifest()
        target = self.case / "fallback.zip"
        wrong_zip = BytesIO()
        with zipfile.ZipFile(wrong_zip, "w") as archive:
            archive.writestr("wrong.txt", b"valid ZIP, different content")
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.side_effect = [
                FakeDownloadResponse(wrong_zip.getvalue(), manifest["mirrorDownloadUrl"]),
                FakeDownloadResponse(self.archive.read_bytes(), manifest["downloadUrl"]),
            ]
            self.assertEqual("github", installer.download_from_manifest(manifest, target))
        self.assertEqual(manifest["sha256"], installer.digest_file(target))

    def test_download_falls_back_to_github_when_gitee_raises_incomplete_read(self):
        manifest = self.download_manifest()
        target = self.case / "fallback.zip"
        payload = self.archive.read_bytes()
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.side_effect = [
                FakeDownloadResponse(payload[:64], manifest["mirrorDownloadUrl"], incomplete=True),
                FakeDownloadResponse(payload, manifest["downloadUrl"]),
            ]
            self.assertEqual("github", installer.download_from_manifest(manifest, target))
        self.assertEqual(manifest["sha256"], installer.digest_file(target))

    def test_download_uses_gitee_first_when_valid(self):
        manifest = self.download_manifest()
        target = self.case / "gitee-first.zip"
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.return_value = FakeDownloadResponse(
                self.archive.read_bytes(), manifest["mirrorDownloadUrl"]
            )
            self.assertEqual("gitee", installer.download_from_manifest(manifest, target))
        self.assertEqual(1, opener.return_value.open.call_count)
        self.assertEqual(manifest["sha256"], installer.digest_file(target))

    def test_download_rejects_a_fallback_with_the_wrong_digest_and_reports_manual_hint(self):
        manifest = self.download_manifest()
        target = self.case / "wrong-fallback.zip"
        with patch.object(installer, "build_opener") as opener:
            opener.return_value.open.side_effect = [
                OSError("fixture network timeout"),
                FakeDownloadResponse(b"PK\x03\x04wrong github", manifest["downloadUrl"]),
            ]
            with self.assertRaisesRegex(RuntimeError, "SHA-256 mismatch.*--archive") as failure:
                installer.download_from_manifest(manifest, target)
            self.assertIn(manifest["giteeReleasePage"], str(failure.exception))
        self.assertFalse(target.exists())

    def test_public_audit_finds_all_png_metadata_chunks_after_image_data(self):
        image = self.case / "fixture.PNG"
        clean = png(4, 4)
        for kind, data in (
            (b"tEXt", b"Prompt\0fixture text"),
            (b"zTXt", b"Prompt\0\0" + zlib.compress(b"fixture text")),
            (b"iTXt", b"Prompt\0\0\0\0\0fixture text"),
            (b"eXIf", b"II\x2a\x00\x08\x00\x00\x00\x00\x00\x00\x00\x00\x00"),
            (b"TEXT", b"Prompt\0fixture text"),
        ):
            image.write_bytes(clean[:-12] + png_chunk(kind, data) + clean[-12:])
            with self.subTest(kind=kind), self.assertRaisesRegex(RuntimeError, f"PNG {kind.decode('ascii')} chunk"):
                public_builder.audit_staged_repo(self.case)

    def test_public_audit_finds_jpeg_metadata_segments_after_scan_data(self):
        image = self.case / "fixture.JPG"
        for marker, name in ((0xFE, "COM"), (0xE1, "APP1"), (0xED, "APP13")):
            image.write_bytes(jpeg_comment_or_app(b"fixture metadata", marker))
            with self.subTest(name=name), self.assertRaisesRegex(RuntimeError, f"JPEG {name} segment"):
                public_builder.audit_staged_repo(self.case)

    def test_public_audit_finds_gif_comments_and_unlisted_application_extensions(self):
        buffer = BytesIO()
        first = Image.new("RGB", (4, 4), "red")
        second = Image.new("RGB", (4, 4), "blue")
        first.save(buffer, "GIF", save_all=True, append_images=[second], loop=0, duration=50)
        clean = buffer.getvalue()
        image = self.case / "fixture.gif"
        image.write_bytes(clean)
        public_builder.audit_staged_repo(self.case)
        second_frame = clean.rindex(b"\x21\xf9\x04")
        for offset, extension, reason in (
            (second_frame, b"\x21\xfe\x07fixture\x00", "comment"),
            (second_frame, b"\x21\xff\x0bFIXTURE1.00\x03abc\x00", "application"),
            (len(clean) - 1, b"\x21\xfe\x00", "comment"),
        ):
            image.write_bytes(clean[:offset] + extension + clean[offset:])
            with self.subTest(offset=offset, reason=reason), self.assertRaisesRegex(RuntimeError, f"GIF {reason}"):
                public_builder.audit_staged_repo(self.case)

    def test_public_rebuild_keeps_existing_output_when_image_audit_fails(self):
        output = self.case / "public-repo-stage" / "existing"
        output.mkdir(parents=True)
        marker = output / "README.md"
        marker.write_bytes(b"previous stage")
        assets = self.case / "fixture-assets"
        assets.mkdir()
        clean = png(4, 4)
        (assets / "fixture.png").write_bytes(clean[:-12] + png_chunk(b"tEXt", b"Prompt\0fixture") + clean[-12:])
        (assets / "fixture.jpg").write_bytes(jpeg_comment_or_app(b"fixture comment"))
        with patch.multiple(public_builder, DISTRIBUTION=self.case, STORE_ASSETS=assets,
                            IMAGE_FILES=("fixture.png", "fixture.jpg")):
            with self.assertRaisesRegex(RuntimeError, "PNG tEXt") as failure:
                public_builder.build_public_repo(output, force=True)
            self.assertIn("JPEG COM", str(failure.exception))
        self.assertEqual(b"previous stage", marker.read_bytes())
        self.assertEqual([marker], list(output.iterdir()))
        self.assertEqual([output], list(output.parent.iterdir()))

    def test_public_rebuild_rejects_force_for_the_stage_root_or_an_outside_directory(self):
        with patch.object(public_builder, "DISTRIBUTION", self.case):
            for output in (self.case / "outside", self.case / "public-repo-stage"):
                output.mkdir()
                marker = output / "keep.txt"
                marker.write_bytes(b"keep")
                with self.subTest(output=output), self.assertRaisesRegex(ValueError, "outside the managed"):
                    public_builder.build_public_repo(output, force=True)
                self.assertEqual(b"keep", marker.read_bytes())

    def test_public_rebuild_rejects_a_directory_link_and_its_descendants(self):
        target = self.case / "outside"
        target.mkdir()
        (target / "descendant").mkdir()
        output = self.case / "public-repo-stage" / "linked"
        output.parent.mkdir()
        try:
            output.symlink_to(target, target_is_directory=True)
        except OSError:
            if os.name != "nt":
                raise
            subprocess.run(["cmd.exe", "/c", "mklink", "/J", str(output), str(target)], capture_output=True, check=True)
        self.addCleanup(output.unlink if output.is_symlink() else output.rmdir)
        with patch.object(public_builder, "DISTRIBUTION", self.case):
            for linked in (output, output / "descendant"):
                with self.subTest(linked=linked), self.assertRaisesRegex(ValueError, "reparse point"):
                    public_builder.build_public_repo(linked, force=True)
        self.assertTrue((target / "descendant").is_dir())

    def test_public_rebuild_restores_previous_output_if_publication_fails(self):
        output = self.case / "public-repo-stage" / "existing"
        output.mkdir(parents=True)
        marker = output / "keep.txt"
        marker.write_bytes(b"previous stage")
        rename = Path.rename

        def fail_publishing(stage, target):
            if stage.name == "stage" and target == output:
                raise OSError("fixture publication failed")
            return rename(stage, target)

        with patch.multiple(public_builder, DISTRIBUTION=self.case, IMAGE_FILES=()), patch.object(Path, "rename", fail_publishing):
            with self.assertRaisesRegex(OSError, "publication failed"):
                public_builder.build_public_repo(output, force=True)
        self.assertEqual(b"previous stage", marker.read_bytes())
        self.assertEqual([output], list(output.parent.iterdir()))

    def test_already_installed_github_release_skips_download_and_restores_shortcut(self):
        output = self.case / "reuse-release"
        self.build_dual_source_release(output)
        manifest_path = output / "release.json"
        archive_path = output / installer.read_manifest(manifest_path)["assetName"]
        settings = self.case / "workbuddy-settings.json"
        desktop = self.case / "desktop"
        first_out = StringIO()
        with redirect_stdout(first_out):
            self.assertEqual(0, installer.main([
                "--manifest", str(manifest_path), "--archive", str(archive_path),
                "--install-root", str(self.root), "--install-hooks", "--settings-path", str(settings),
                "--desktop-shortcut", "--shortcut-dir", str(desktop),
            ]))
        shortcut = desktop / installer.SHORTCUT_NAME
        self.assertTrue(shortcut.is_file())
        shortcut.unlink()
        second_out = StringIO()
        with patch.object(installer, "download_from_manifest", side_effect=AssertionError("should not download")), redirect_stdout(second_out):
            self.assertEqual(0, installer.main([
                "--manifest", str(manifest_path),
                "--install-root", str(self.root), "--install-hooks", "--settings-path", str(settings),
                "--desktop-shortcut", "--shortcut-dir", str(desktop),
            ]))
        summary = json.loads(second_out.getvalue())
        self.assertTrue(summary["alreadyInstalled"])
        self.assertFalse(summary["downloadPerformed"])
        self.assertTrue(summary["hooksInstalled"])
        self.assertFalse(summary["hooksChanged"])
        self.assertTrue(shortcut.is_file())


if __name__ == "__main__":
    unittest.main(verbosity=2)
