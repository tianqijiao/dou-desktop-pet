"""Build a portable Windows ZIP and a pinned WorkBuddy installer skill.

No upload, publication, installation, or dependency download is performed.
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import shutil
import struct
import sys
import tempfile
import zipfile

DISTRIBUTION = Path(__file__).resolve().parent
PROJECT = DISTRIBUTION.parent
SKILL_SOURCE = DISTRIBUTION / "dou-desktop-pet"
MAX_ATLAS_FRAMES = 64
MAX_PACK_FRAMES = 512
DEFAULT_MOTION_PACK = PROJECT / "art" / "series-01-classic" / "motion-pack"
REFERENCE_IMAGE = PROJECT / "art" / "ip-bible" / "palette-reference-03-note-warm-white.png"
LICENSE_FILE = PROJECT / "LICENSE.md"
spec = importlib.util.spec_from_file_location("dou_installer", SKILL_SOURCE / "scripts" / "install.py")
installer = importlib.util.module_from_spec(spec)
spec.loader.exec_module(installer)


def source_bytes(path: Path) -> bytes:
    path = installer.assert_no_links(path)
    if not path.is_file():
        raise ValueError(f"Required input file is missing: {path}")
    return path.read_bytes()


def png_size(data: bytes) -> tuple[int, int]:
    if len(data) < 24 or data[:8] != b"\x89PNG\r\n\x1a\n" or data[12:16] != b"IHDR":
        raise ValueError("Expected a PNG input.")
    return struct.unpack(">II", data[16:24])


def motion_files(directory: Path) -> tuple[dict[str, bytes], list[dict]]:
    manifest_bytes = source_bytes(directory / "motions.json")
    if not 1 <= len(manifest_bytes) <= 262144:
        raise ValueError("motions.json must be nonempty and no larger than the player's 256 KiB limit.")
    manifest = installer.parse_json(manifest_bytes)
    actions = manifest.get("actions")
    frame_size = manifest.get("frameSize")
    if manifest.get("schemaVersion") != 1 or frame_size != 256 or not isinstance(actions, list) or not 1 <= len(actions) <= 32:
        raise ValueError("Expected schemaVersion 1, frameSize 256, and 1 to 32 actions supported by the player.")
    files = {"art/motions/motions.json": manifest_bytes}
    seen, descriptions, loaded_frames = set(), [], 0
    for action in actions:
        if not isinstance(action, dict) or not isinstance(action.get("id"), str) or not re.fullmatch(r"[a-z0-9][a-z0-9-]{0,63}", action["id"]):
            raise ValueError("Every action needs a safe, explicit id.")
        if action["id"] in seen:
            raise ValueError("Action ids must be unique.")
        seen.add(action["id"])
        for key in ("name", "cue"):
            text = action.get(key)
            if not isinstance(text, str) or not text.strip() or len(text) > 40 or any(ord(c) < 32 or 127 <= ord(c) <= 159 for c in text):
                raise ValueError("Action name and cue must contain 1 to 40 characters without controls.")
        atlas = action.get("atlas")
        if not isinstance(atlas, str) or len(atlas) > 240 or not re.fullmatch(r"atlases/[A-Za-z0-9][A-Za-z0-9._-]*\.png", atlas):
            raise ValueError("Atlas references must be relative atlases/*.png paths.")
        frames, durations = action.get("frames"), action.get("durationsMs")
        if (not isinstance(frames, list) or not frames or not isinstance(durations, list)
                or len(frames) != len(durations) or len(frames) > 256
                or any(type(value) is not int or value < 0 for value in frames)
                or any(type(value) is not int or not 30 <= value <= 60000 for value in durations)
                or sum(durations) > 300000):
            raise ValueError("Frame indexes and positive durations must have the same length.")
        data = source_bytes(directory / atlas)
        width, height = png_size(data)
        if height != frame_size or width % frame_size or not frame_size <= width <= frame_size * MAX_ATLAS_FRAMES or max(frames) >= width // frame_size:
            raise ValueError(f"Frame indexes do not fit the atlas: {atlas}")
        loaded_frames += width // frame_size
        if loaded_frames > MAX_PACK_FRAMES:
            raise ValueError(f"The player supports at most {MAX_PACK_FRAMES} total loaded atlas frames per pack.")
        files[f"art/motions/{atlas}"] = data
        descriptions.append({"id": action["id"], "name": action.get("name", action["id"]), "atlas": atlas})
    return files, descriptions


def portable_launcher(shutdown: bool) -> bytes:
    arguments = '--shutdown ' if shutdown else (
        '--motion-pack "%~dp0art\\motions" '
    )
    prefix = "" if shutdown else 'start "" '
    return ("@echo off\r\nsetlocal DisableDelayedExpansion\r\n"
            "set \"DOU_STATE=%~dp0state\"\r\n"
            "if not \"%~1\"==\"\" set \"DOU_STATE=%~f1\"\r\n"
            + prefix + f'"%~dp0runtime\\DouDesktopPet.exe" {arguments}--state-dir "%DOU_STATE%"\r\n').encode("ascii")


def zip_bytes(path: Path, root: str, files: dict[str, bytes]) -> None:
    with zipfile.ZipFile(path, "x", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name, data in sorted(files.items()):
            installer.safe_relative(f"{root}/{name}")
            info = zipfile.ZipInfo(f"{root}/{name}", date_time=(2026, 11, 20, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.create_system = 3
            info.external_attr = 0o100644 << 16
            archive.writestr(info, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=9)


def build_release(version: str, output: Path, runtime: Path, motions: Path, image: Path,
                  bridge: Path, repository: str | None = None, author: str = "jiao",
                  reference: Path = REFERENCE_IMAGE, gitee_repository: str | None = None) -> dict:
    version = installer.safe_version(version)
    if repository:
        repository = installer.safe_repository(repository)
    if gitee_repository:
        if not repository:
            raise ValueError("--gitee-repo requires --repo.")
        gitee_repository = installer.safe_repository(gitee_repository)
    if not author.strip() or len(author) > 100 or any(ord(char) < 32 for char in author):
        raise ValueError("Provide a nonempty author name without control characters.")
    output = installer.assert_no_links(output)
    if output.exists():
        raise ValueError(f"Output already exists; use a new output directory: {output}")
    files, descriptions = motion_files(motions)
    image_data, runtime_data, reference_data = source_bytes(image), source_bytes(runtime), source_bytes(reference)
    license_data = source_bytes(LICENSE_FILE)
    image_size = png_size(image_data)
    png_size(reference_data)
    if not runtime_data.startswith(b"MZ"):
        raise ValueError("Runtime input must be a Windows executable.")
    files.update({
        "runtime/DouDesktopPet.exe": runtime_data,
        "art/motions/standing.png": image_data,
        "art/reference/03-note-warm-white.png": reference_data,
        "tools/workbuddy_bridge.py": source_bytes(bridge),
        "start-dou.cmd": portable_launcher(False), "stop-dou.cmd": portable_launcher(True),
        "LICENSE.md": license_data,
        "README.txt": (
            f"兜学姐桌宠 {version} · Windows 便携版\n\n"
            "桌宠在 Windows 桌面使用 .NET Framework 4 运行。安装技能和 WorkBuddy 事件桥需要 Python 3.10 或更高版本。\n"
            "1. 使用便携版时，完整解压 ZIP 并双击 start-dou.cmd。保留 runtime/、art/ 和脚本的相对位置。\n"
            "2. 单击角色可依次击掌、伸懒腰、侧耳听和递便签。按住拖动可移动角色，松手后角色会击掌。\n"
            "   双击切换常驻气泡。右键可选择动作、轮播预览、恢复智能伴随，或缩放至 128、192、256 像素。\n"
            "   默认大小为 192 像素。系统托盘菜单可恢复默认位置、调整尺寸和退出，双击托盘图标可置顶并招手。\n"
            "   也可对同一状态目录运行 runtime/DouDesktopPet.exe --size 128、--size 192 或 --size 256，临时调整显示尺寸。\n"
            "3. stop-dou.cmd 定向关闭同一状态目录对应的实例。\n"
            "4. 便携模式默认使用本目录 state/。如需指定状态目录，请将同一路径作为启动和停止脚本的第一个参数。\n"
            "5. 使用同版 WorkBuddy 技能接入所有会话时，在技能目录的 Windows 命令提示符中运行：\n"
            '   python -B scripts/install.py --install-root "%LOCALAPPDATA%\\DouDesktopPet" --install-hooks --desktop-shortcut\n'
            "   安装完成后，重启 WorkBuddy 一次，再在桌面双击“启动兜学姐桌宠”图标。\n"
            "   程序在 versions/<版本>，启动和停止脚本在 launchers/<版本>，各会话共用安装根目录的 state/。\n"
            "   要移除桌宠的挂钩，请在同一技能目录运行 scripts/install.py，指定相同安装根目录并传入 --uninstall-hooks。\n\n"
            "静态备用：runtime/DouDesktopPet.exe --image <art/motions/standing.png 的绝对路径> --state-dir <状态目录>。\n"
            "旧暖白配色原图保留在 art/reference/03-note-warm-white.png；显式 --image 选择该文件仍可查看。\n"
            "--image 与 --motion-pack 是二选一的显示模式，不能同时传入。\n\n"
            f"本版含静态站姿、{len(descriptions)} 个动作、暖白配色参考图、播放器和 WorkBuddy 事件桥。\n"
            "智能伴随模式下，空闲时角色会偶尔伸懒腰、记便签或做其他小动作。SessionStart 触发入场问候。\n"
            "思考、工具运行和等待确认会切换动作并显示气泡。Stop 或 FinalStop 结束本轮回复后，角色先击掌两轮，\n"
            "再递便签两轮，最后回到静坐。安装与移除事件挂钩的完整方法见同版技能的 SKILL.md。\n\n"
            "版权与许可：详见包内 LICENSE.md。角色「兜学姐」与全部美术视觉资产保留所有权利\n"
            "（Copyright (c) 2026 jiao. All Rights Reserved.），仅限合法获取者在个人 Windows 电脑运行，\n"
            "未经书面授权禁止提取、修改、再分发、商用或用于 AI 训练；程序与脚本代码按 MIT 许可（明文排除美术资产）。\n\n"
            "本包不包含本机状态、用户对话、凭据、全局配置或历史测试文件。\n"
        ).encode("utf-8"),
    })
    records = {name: {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()} for name, data in sorted(files.items())}
    files["package.json"] = installer.json_bytes({
        "schemaVersion": 1, "product": installer.PRODUCT, "version": version,
        "motionCount": len(descriptions), "actions": descriptions,
        "staticImage": "art/motions/standing.png", "referenceImage": "art/reference/03-note-warm-white.png",
        "files": records,
    })
    asset_name = f"{installer.PRODUCT}-{version}-windows.zip"
    root_directory = f"{installer.PRODUCT}-{version}"
    output.parent.mkdir(parents=True, exist_ok=True)
    stage = Path(tempfile.mkdtemp(prefix=".build-", dir=output.parent))
    try:
        archive_path = stage / asset_name
        zip_bytes(archive_path, root_directory, files)
        archive_digest = installer.digest_file(archive_path)
        manifest = {
            "schemaVersion": 1, "product": installer.PRODUCT, "version": version,
            "mode": "github-release" if repository else "local-test", "repository": repository,
            "downloadUrl": f"https://github.com/{repository}/releases/download/{version}/{asset_name}" if repository else None,
            "assetName": asset_name, "rootDirectory": root_directory,
            "sha256": archive_digest, "motionCount": len(descriptions),
        }
        if gitee_repository:
            manifest["giteeRepository"] = gitee_repository
            manifest["giteeReleasePage"] = f"https://gitee.com/{gitee_repository}/releases/tag/{version}"
            manifest["mirrorDownloadUrl"] = f"https://gitee.com/{gitee_repository}/releases/download/{version}/{asset_name}"
        manifest_data = installer.json_bytes(manifest)
        (stage / "release.json").write_bytes(manifest_data)
        skill_text = source_bytes(SKILL_SOURCE / "SKILL.md").decode("utf-8")
        metadata = (
            '\ndisplay_name: "兜学姐桌宠安装助手"'
            '\ndisplay_name_en: "Dou Desktop Pet Installer"'
            '\ndescription_zh: "一句话在 Windows 上装好兜学姐桌宠：自动从官方源下载绿色版，校验 SHA-256 哈希并安全解压，'
            '自动配置 WorkBuddy 状态联动与桌面快捷方式。技能包本身不含任何二进制与素材，'
            '无需折腾额外环境，支持已装检测、离线包兜底、一键关闭与无残留卸载。"'
            '\ndescription_en: "One-click Windows installer for Dou Desktop Pet: automatically downloads the portable '
            'release from official mirrors (Gitee primary, GitHub fallback), verifies SHA-256 checksums, configures '
            'WorkBuddy status hooks, and creates a desktop shortcut. Contains no binaries or media assets, requires no '
            'extra runtime dependencies, and supports idempotent re-checks, offline archive install, stop, and clean uninstall."'
            '\nexamples_zh:'
            '\n  - "帮我安装兜学姐桌宠"'
            '\n  - "帮我关闭兜学姐桌宠"'
            '\n  - "帮我卸载兜学姐桌宠"'
            '\nexamples_en:'
            '\n  - "Install Dou Desktop Pet on Windows"'
            '\n  - "Close Dou Desktop Pet"'
            '\n  - "Uninstall Dou Desktop Pet"'
            f'\nversion: {json.dumps(version.removeprefix("v"))}\nauthor: {json.dumps(author, ensure_ascii=False)}'
        )
        skill_text = skill_text.replace("\n---\n", metadata + "\n---\n", 1)
        skill_files = {
            "SKILL.md": skill_text.encode("utf-8"), "LICENSE.md": license_data,
            "release.json": manifest_data,
            "references/setup-guide.md": source_bytes(SKILL_SOURCE / "references" / "setup-guide.md"),
            "scripts/install.py": source_bytes(SKILL_SOURCE / "scripts" / "install.py"),
        }
        skill_name = f"{installer.PRODUCT}-skill-{version}.zip"
        zip_bytes(stage / skill_name, installer.PRODUCT, skill_files)
        # Also retain the exact skill directory for local execution without an import UI.
        skill_directory = stage / installer.PRODUCT
        for name, data in skill_files.items():
            target = skill_directory / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        (stage / "SHA256SUMS.txt").write_text(
            f"{archive_digest}  {asset_name}\n{installer.digest_file(stage / skill_name)}  {skill_name}\n", encoding="ascii",
        )
        report = {
            "version": version, "mode": manifest["mode"], "motionCount": len(descriptions),
            "archive": str(output / asset_name), "skillZip": str(output / skill_name),
            "skillDirectory": str(output / installer.PRODUCT), "manifest": str(output / "release.json"),
            "sha256": archive_digest, "downloadUrl": manifest["downloadUrl"],
            "giteeRepository": gitee_repository,
            "giteeReleasePage": manifest.get("giteeReleasePage"),
            "mirrorDownloadUrl": manifest.get("mirrorDownloadUrl"),
            "remoteDownloadVerified": False, "workBuddyImportVerified": False,
            "publicationRequired": bool(repository),
            "sourceRuntimeSha256": hashlib.sha256(runtime_data).hexdigest(),
            "sourceImageSha256": hashlib.sha256(image_data).hexdigest(),
            "sourceImageSize": list(image_size),
            "sourceReferenceImageSha256": hashlib.sha256(reference_data).hexdigest(),
            "sourceMotionManifestSha256": hashlib.sha256(files["art/motions/motions.json"]).hexdigest(),
            "sourceLicenseSha256": hashlib.sha256(license_data).hexdigest(),
        }
        (stage / "build-report.json").write_bytes(installer.json_bytes(report))
        os.rename(stage, output)
        return report
    finally:
        if stage.exists():
            shutil.rmtree(stage)


def main(argv: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default="v1.0.0")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--repo", help="Explicit GitHub owner/repo; generates a fixed URL but does not publish or verify it.")
    parser.add_argument("--gitee-repo", help="Optional Gitee owner/repo mirror; requires --repo and never publishes automatically.")
    parser.add_argument("--author", default="jiao", help="WorkBuddy skill author metadata; review before publication.")
    parser.add_argument("--runtime", type=Path, default=PROJECT / "runtime" / "DouDesktopPet.exe")
    parser.add_argument("--motion-pack", type=Path, default=DEFAULT_MOTION_PACK)
    parser.add_argument("--image", type=Path, default=DEFAULT_MOTION_PACK / "standing.png",
                        help="Static fallback image; the original warm-white reference is retained separately.")
    parser.add_argument("--reference", type=Path, default=REFERENCE_IMAGE, help="Preserved original palette reference.")
    parser.add_argument("--bridge", type=Path, default=PROJECT / "tools" / "workbuddy_bridge.py")
    args = parser.parse_args(argv)
    try:
        report = build_release(args.version, args.output or DISTRIBUTION / "releases" / args.version,
                               args.runtime, args.motion_pack, args.image, args.bridge, args.repo, args.author, args.reference, args.gitee_repo)
        print(json.dumps(report, ensure_ascii=False, indent=2))
        return 0
    except (OSError, ValueError, KeyError, RuntimeError) as exc:
        print(f"Build failed: {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
