"""Verify the exact built skill + Windows ZIP in an isolated, disposable directory.

--desktop additionally starts this project's packaged program and sends synthetic
WorkBuddy events through the packaged bridge. No live WorkBuddy settings change.
"""
from __future__ import annotations

import argparse
from datetime import datetime, timezone
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import zipfile

DISTRIBUTION = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location("dou_installer_validation", DISTRIBUTION / "dou-desktop-pet" / "scripts" / "install.py")
installer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installer)


def decode(data: bytes) -> str:
    try:
        return data.decode("utf-8-sig")
    except UnicodeDecodeError:
        return data.decode("mbcs" if os.name == "nt" else "utf-8", errors="replace")


def run(arguments: list[str], cwd: Path, payload: bytes | None = None) -> dict:
    process = subprocess.run(arguments, cwd=cwd, input=payload, capture_output=True, timeout=30)
    result = {"arguments": arguments, "exitCode": process.returncode,
              "stdout": decode(process.stdout), "stderr": decode(process.stderr)}
    if process.returncode:
        raise RuntimeError(json.dumps(result, ensure_ascii=False))
    return result


def wait_info(path: Path, predicate, timeout: float = 8) -> dict:
    deadline, last = time.monotonic() + timeout, None
    while time.monotonic() < deadline:
        try:
            last = json.loads(path.read_bytes())
            if predicate(last):
                return last
        except (OSError, ValueError):
            pass
        time.sleep(0.1)
    raise RuntimeError(f"Timed out waiting for packaged runtime state: {last}")


def cmd_launcher_command(launcher: Path, argument: Path | None = None) -> str:
    # cmd.exe 的 /c 使用自身引号规则；普通 Windows argv 转义会破坏带空格的第二个路径。
    paths = [str(launcher), *([str(argument)] if argument is not None else [])]
    if any(any(char in path for char in ('"', '\r', '\n', '%')) for path in paths):
        raise ValueError("Launcher validation paths must not contain quotes, controls, or percent expansion.")
    quoted = " ".join('"' + path + '"' for path in paths)
    return '"' + os.environ.get("COMSPEC", "cmd.exe") + '" /d /s /v:off /c "' + quoted + '"'


def skill_file_names(packed_skill: zipfile.ZipFile) -> tuple[str, ...]:
    files = ("SKILL.md", "LICENSE.md", "release.json", "scripts/install.py")
    entries = set(packed_skill.namelist())
    skill_member = "dou-desktop-pet/SKILL.md"
    guide = "references/setup-guide.md"
    # Older packages keep setup instructions in SKILL.md.
    if skill_member in entries and guide.encode("ascii") in packed_skill.read(skill_member):
        files += (guide,)
    if entries != {f"dou-desktop-pet/{name}" for name in files}:
        raise ValueError("Skill ZIP inventory differs from the expected files.")
    return files


def verify_release_metadata(release: Path, manifest: dict) -> dict:
    archive = release / manifest["assetName"]
    skill_zip = release / f"dou-desktop-pet-skill-{manifest['version']}.zip"
    digests = {path.name: installer.digest_file(path) for path in (archive, skill_zip)}
    sums = {}
    for line in (release / "SHA256SUMS.txt").read_text(encoding="ascii").splitlines():
        digest, name = line.split("  ", 1)
        if name in sums:
            raise ValueError("Duplicate checksum record.")
        sums[name] = digest
    if sums != digests or manifest["sha256"] != digests[archive.name]:
        raise ValueError("Release ZIPs, checksum file, and pinned manifest disagree.")
    build = installer.parse_json((release / "build-report.json").read_bytes())
    if build.get("version") != manifest["version"] or build.get("sha256") != manifest["sha256"]:
        raise ValueError("Build report does not describe this pinned release.")
    for field in ("giteeRepository", "giteeReleasePage", "mirrorDownloadUrl"):
        if build.get(field) != manifest.get(field):
            raise ValueError(f"Build report and release manifest disagree on {field}.")
    with zipfile.ZipFile(archive) as packed:
        entries, records = installer.archive_plan(packed, manifest)
        package = installer.parse_json(packed.read(entries["package.json"]))
        motions = installer.parse_json(packed.read(entries["art/motions/motions.json"]))
        for path, key in (
            ("runtime/DouDesktopPet.exe", "sourceRuntimeSha256"),
            ("art/motions/standing.png", "sourceImageSha256"),
            ("art/reference/03-note-warm-white.png", "sourceReferenceImageSha256"),
            ("art/motions/motions.json", "sourceMotionManifestSha256"),
            ("LICENSE.md", "sourceLicenseSha256"),
        ):
            if records[path]["sha256"] != build.get(key):
                raise ValueError(f"Build report source digest does not match the packaged file: {path}")
        if (package.get("staticImage") != "art/motions/standing.png"
                or package.get("referenceImage") != "art/reference/03-note-warm-white.png"
                or len(motions["actions"]) != manifest["motionCount"]
                or package.get("motionCount") != manifest["motionCount"]
                or build.get("motionCount") != manifest["motionCount"]):
            raise ValueError("Packaged artwork entries or action counts are inconsistent.")
    with zipfile.ZipFile(skill_zip) as packed_skill:
        files = skill_file_names(packed_skill)
        if installer.parse_json(packed_skill.read("dou-desktop-pet/release.json")) != manifest:
            raise ValueError("Skill ZIP and standalone release manifest disagree.")
        for name in files:
            member = f"dou-desktop-pet/{name}"
            if (release / member).read_bytes() != packed_skill.read(member):
                raise ValueError("Generated skill directory and skill ZIP differ.")
    return {
        "archiveSha256": digests[archive.name], "skillSha256": digests[skill_zip.name],
        "motionCount": manifest["motionCount"], "checksumFileVerified": True,
        "buildReportMatchesPackage": True, "skillManifestMatchesRelease": True,
        "generatedSkillDirectoryMatchesZip": True, "sourceImageSize": build["sourceImageSize"],
    }


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release_directory", type=Path)
    parser.add_argument("--desktop", action="store_true")
    parser.add_argument("--evidence-dir", type=Path, required=True)
    parser.add_argument("--source-motion-pack", type=Path, help="Compare the installed manifest and every atlas with frozen source art.")
    parser.add_argument("--source-image", type=Path, help="Compare the installed static fallback with the frozen source PNG.")
    args = parser.parse_args()
    release = args.release_directory.resolve()
    evidence = installer.assert_no_links(args.evidence_dir)
    if evidence.exists():
        parser.error("Evidence directory already exists; preserve it and use another path.")
    report = {
        "checkedAt": datetime.now(timezone.utc).isoformat(), "passed": False,
        "remoteDownloadVerified": False, "workBuddyImportVerified": False,
        "liveWorkBuddyClientVerified": False, "syntheticLocalEvents": args.desktop,
        "desktopVisualAppearanceVerified": False, "projectHooksModified": False,
        "globalSettingsModified": False, "temporaryInstallRemoved": False,
    }
    temporary_base = DISTRIBUTION / "tmp"
    temporary_base.mkdir(exist_ok=True)
    try:
        manifest = installer.read_manifest(release / "release.json")
        archive = release / manifest["assetName"]
        skill_zip = release / f"dou-desktop-pet-skill-{manifest['version']}.zip"
        report["version"] = manifest["version"]
        report.update(verify_release_metadata(release, manifest))
        with tempfile.TemporaryDirectory(prefix="release-e2e-", dir=temporary_base) as temporary:
            base = Path(temporary)
            project = base / "isolated project"
            project.mkdir()
            # Read only the exact, known skill files from the generated archive.
            with zipfile.ZipFile(skill_zip) as packed_skill:
                for name in skill_file_names(packed_skill):
                    target = base / "skill" / name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(packed_skill.read("dou-desktop-pet/" + name))
            packaged_installer = base / "skill" / "scripts" / "install.py"
            command = [sys.executable, "-B", str(packaged_installer), "--archive", str(archive),
                       "--install-root", str(base / "安装目录 with spaces")]
            first = run(command, project)
            installed = json.loads(first["stdout"])
            second = json.loads(run(command, project)["stdout"])
            if installed["downloadPerformed"] is not False or second["downloadPerformed"] is not False:
                raise RuntimeError("The explicit offline installation reported a download.")
            if installed["alreadyInstalled"] or not second["alreadyInstalled"]:
                raise RuntimeError("Idempotent installation check failed.")
            report["installation"] = installed
            report["sameArchiveReinstallVerified"] = True
            destination = Path(installed["installedDirectory"])
            native = destination / "runtime" / "DouDesktopPet.exe"
            motion_pack = destination / "art" / "motions"
            image = motion_pack / "standing.png"
            reference = destination / "art" / "reference" / "03-note-warm-white.png"
            state = Path(installed["stateDirectory"])
            report["installedRuntimeSha256"] = installer.digest_file(native)
            report["installedStaticImageSha256"] = installer.digest_file(image)
            report["installedReferenceSha256"] = installer.digest_file(reference)
            if args.source_motion_pack:
                source_pack = installer.assert_no_links(args.source_motion_pack)
                motion_manifest = installer.parse_json((motion_pack / "motions.json").read_bytes())
                names = {"motions.json", *(action["atlas"] for action in motion_manifest["actions"])}
                source_records = {}
                for name in sorted(names):
                    source = installer.assert_no_links(source_pack / installer.safe_relative(name))
                    if source.read_bytes() != (motion_pack / name).read_bytes():
                        raise ValueError(f"Installed motion art differs from the frozen source: {name}")
                    source_records[name] = installer.digest_file(source)
                report["sourceMotionArtworkMatchesPackage"] = True
                report["frozenMotionArtworkSha256"] = source_records
            if args.source_image:
                if installer.assert_no_links(args.source_image).read_bytes() != image.read_bytes():
                    raise ValueError("Installed standing image differs from the frozen source.")
                report["sourceStaticArtworkMatchesPackage"] = True
            report["nativeChecks"] = [
                run([str(native), "--validate", "--motion-pack", str(motion_pack), "--state-dir", str(state)], project),
                run([str(native), "--self-test", "--motion-pack", str(motion_pack), "--state-dir", str(state)], project),
                run([str(native), "--self-test", "--image", str(image), "--state-dir", str(state)], project),
                run([str(native), "--self-test", "--state-dir", str(state)], project),
                run([str(native), "--self-test", "--image", str(reference), "--state-dir", str(state)], project),
            ]
            report["packagedDefaultStaticEntryVerified"] = True
            report["explicitLegacyImageOptionVerified"] = True
            if args.desktop:
                if os.name != "nt":
                    raise ValueError("The desktop check requires Windows.")
                info_path = state / "runtime-info.json"
                snapshots, launched = [], False
                try:
                    with (base / "launcher.log").open("wb") as log:
                        subprocess.run(cmd_launcher_command(Path(installed["startLauncher"])),
                                       cwd=project, stdout=log, stderr=log, timeout=15,
                                       creationflags=subprocess.CREATE_NO_WINDOW, check=True)
                    launched = True
                    initial = wait_info(info_path, lambda info: info.get("running") and info.get("windowHandle", 0) != 0
                                        and info.get("artMode") == "motion-pack")
                    if Path(initial["motionPack"]) != motion_pack:
                        raise RuntimeError("The installed launcher selected an unexpected motion pack.")
                    snapshots.append({"event": "startup", "runtime": initial})
                    for event, expected_state, action in (
                        ("UserPromptSubmit", "thinking", "03-thinking"),
                        ("PreToolUse", "working", "04-notes"),
                        ("Stop", "responded", "08-memo"),
                    ):
                        payload = {"hook_event_name": event, "session_id": "local-release-synthetic-test",
                                   "cwd": str(project), "tool_name": "Read", "tool_use_id": "local-test-call"}
                        bridge_result = run([
                            sys.executable, "-I", "-S", installed["bridgePath"], event,
                            "--state-dir", str(state), "--expected-cwd", str(project),
                        ], project, installer.json_bytes(payload))
                        if bridge_result["stdout"].strip():
                            raise RuntimeError("The event bridge unexpectedly returned output.")
                        observed = wait_info(info_path, lambda info: info.get("lastRenderedState") == expected_state
                                             and info.get("actionId") == action)
                        snapshots.append({"event": event, "kind": "synthetic-local-hook", "runtime": observed})
                    previous = snapshots[-1]["runtime"]
                    advanced = wait_info(info_path, lambda info: info.get("animationTickCount", 0) > previous["animationTickCount"]
                                         and info.get("renderedFrameCount", 0) > previous["renderedFrameCount"])
                    snapshots.append({"event": "animation-progress", "runtime": advanced})
                    with (base / "stop-launcher.log").open("wb") as log:
                        subprocess.run(cmd_launcher_command(Path(installed["stopLauncher"])),
                                       cwd=project, stdout=log, stderr=log, timeout=15,
                                       creationflags=subprocess.CREATE_NO_WINDOW, check=True)
                    snapshots.append({"event": "shutdown", "runtime": wait_info(info_path, lambda info: not info.get("running", True))})
                    report["packagedLaunchersVerified"] = True
                    report["runtimeSnapshots"] = snapshots
                finally:
                    if launched:
                        run([str(native), "--shutdown", "--state-dir", str(state)], project)
                portable_state = base / "portable state"
                portable_info = portable_state / "runtime-info.json"
                try:
                    with (base / "portable-launcher.log").open("wb") as log:
                        subprocess.run(cmd_launcher_command(destination / "start-dou.cmd", portable_state),
                                       cwd=project, stdout=log, stderr=log, timeout=15,
                                       creationflags=subprocess.CREATE_NO_WINDOW, check=True)
                    initial = wait_info(portable_info, lambda info: info.get("running") and info.get("artMode") == "motion-pack")
                    if Path(initial["motionPack"]) != motion_pack:
                        raise RuntimeError("The portable launcher selected an unexpected motion pack.")
                    with (base / "portable-stop.log").open("wb") as log:
                        subprocess.run(cmd_launcher_command(destination / "stop-dou.cmd", portable_state),
                                       cwd=project, stdout=log, stderr=log, timeout=15,
                                       creationflags=subprocess.CREATE_NO_WINDOW, check=True)
                    stopped = wait_info(portable_info, lambda info: not info.get("running", True))
                    report["portableLaunchersVerified"] = True
                    report["portableRuntimeSnapshots"] = [initial, stopped]
                finally:
                    run([str(native), "--shutdown", "--state-dir", str(portable_state)], project)
                static_state = base / "default static state"
                static_info = static_state / "runtime-info.json"
                process = subprocess.Popen([str(native), "--state-dir", str(static_state)], cwd=project,
                                           creationflags=subprocess.CREATE_NO_WINDOW)
                try:
                    observed = wait_info(static_info, lambda info: info.get("running") and info.get("artMode") == "image"
                                         and info.get("windowHandle", 0) != 0)
                    if [observed["imageWidth"], observed["imageHeight"]] != report["sourceImageSize"]:
                        raise RuntimeError("The packaged default image has unexpected source dimensions.")
                    report["defaultStaticDesktopVerified"] = True
                    report["defaultStaticRuntimeSnapshot"] = observed
                finally:
                    run([str(native), "--shutdown", "--state-dir", str(static_state)], project)
                    process.wait(timeout=8)
            report["passed"] = True
        report["temporaryInstallRemoved"] = True
    except (OSError, ValueError, RuntimeError, KeyError, zipfile.BadZipFile, subprocess.SubprocessError) as exc:
        report["error"] = str(exc)
    finally:
        if temporary_base.exists() and not any(temporary_base.iterdir()):
            temporary_base.rmdir()
        evidence.mkdir(parents=True)
        (evidence / "local-release-validation.json").write_bytes(installer.json_bytes(report))
    print(json.dumps(report, ensure_ascii=False, indent=2))
    return 0 if report["passed"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
