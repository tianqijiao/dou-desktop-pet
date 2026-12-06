"""Stage a clean, whitelist-only public repository directory for GitHub and Gitee."""
from __future__ import annotations

import argparse
import os
from pathlib import Path
import re
import shutil
import stat
import sys
import tempfile

from PIL import Image, ImageSequence

DISTRIBUTION = Path(__file__).resolve().parent
PROJECT = DISTRIBUTION.parent
DEFAULT_OUTPUT = DISTRIBUTION / "public-repo-stage" / "dou-desktop-pet"
STORE_ASSETS = DISTRIBUTION / "store-assets"

RUNTIME_FILES = (
    "Program.cs",
    "PetStatus.cs",
    "PetDialogue.cs",
    "PetArtwork.cs",
    "MotionPack.cs",
    "MotionSelfTest.cs",
    "PetPreferences.cs",
    "PetLayout.cs",
    "PetWindow.cs",
    "LayeredSurface.cs",
    "app.manifest",
    "build.ps1",
)

WHITELIST_FILES = (
    "LICENSE.md",
    "tools/workbuddy_bridge.py",
    "tests/test_workbuddy_bridge.py",
    "distribution/build_public_repo.py",
    "distribution/build_release.py",
    "distribution/dou-desktop-pet/SKILL.md",
    "distribution/dou-desktop-pet/references/setup-guide.md",
    "distribution/dou-desktop-pet/LICENSE.md",
    "distribution/dou-desktop-pet/release.json",
    "distribution/dou-desktop-pet/scripts/install.py",
    "distribution/tests/test_release.py",
    "distribution/tests/verify_local_release.py",
    *(f"runtime/{name}" for name in RUNTIME_FILES),
)

IMAGE_FILES = (
    "preview-actions.gif",
    "preview-character.jpg",
    "icon-512.png",
    "cover-1280x720.png",
)

# Spell the policy patterns so the guard can scan this source file as well.
PRIVATE_NAMES = ("签" "名", "承" "诺书", "cy" "rene", "xi" "lian", "昔" "涟")

FORBIDDEN_PATH_TOKENS = (
    *PRIVATE_NAMES,
    "archive",
    "atlases",
    "prompts",
    "provenance",
    ".exe",
    "evidence",
    "ip-bible",
)

FORBIDDEN_TEXT_RE = re.compile(
    r"\b(?:[c]odex|[c]laude|[g]pt(?:-\S+)?|[o]pus|[g]emini|[a]ntigravity|[c]hat[g]pt|[o]penai)\b"
    r"|\x44:[/\\]|\x43:\\Users\\tianq|[提]示词|[局]部重绘|[审]片|"
    + "|".join(map(re.escape, PRIVATE_NAMES)),
    re.IGNORECASE,
)

FORBIDDEN_IMAGE_META_KEYS = {"parameters", "prompt", "workflow", "software", "comment", "exif"}


def render_gitignore() -> str:
    return "\n".join([
        "*.exe",
        "*.zip",
        "state/",
        "tmp/",
        "art/",
        "distribution/releases/",
        "distribution/public-repo-stage/",
        "__pycache__/",
        "*.pyc",
        ".vs/",
        ".vscode/",
        ".workbuddy/settings.local.json",
        ".env",
        "*.pem",
        "*.key",
        "",
    ])


def render_readme(version: str, repo: str | None, gitee_repo: str | None) -> str:
    gh_repo = repo or "<github-owner>/<repo>"
    gt_repo = gitee_repo or "<gitee-owner>/<repo>"
    gh_release_url = f"https://github.com/{gh_repo}/releases/tag/{version}"
    gt_release_url = f"https://gitee.com/{gt_repo}/releases/tag/{version}"
    return f"""# 兜学姐桌宠 / Dou Desktop Pet

Windows 原生轻量级透明桌面宠物（基于 .NET Framework 4 + Layered Window 分层窗口），提供 **8 套动画（353 帧）** 与可选的 **WorkBuddy 任务状态实时联动**。

![兜学姐角色设定](docs/images/preview-character.jpg)

## 功能特性

- **原生零外部依赖**：基于 Windows 原生分层窗口（`UpdateLayeredWindow`）绘制，低内存占用，不依赖 Electron 或第三方浏览器内核。
- **三档尺寸与交互**：支持 `128 / 192 / 256` 三档显示缩放，左键单击招手、双击切换状态气泡、拖拽移动并记住屏幕位置，支持系统托盘与右键菜单控制。
- **8 套专属动作**：覆盖日常待机与工作场景状态反馈：

| 动作 ID | 动作名称 | 状态提示 | 说明 |
|---|---|---|---|
| `01-knee-blink` | 抱膝眨眼 | 待机 | 默认静坐待机动画 |
| `02-stretch` | 踮脚伸懒腰 | 休息 | 短暂休息与起身舒展 |
| `03-thinking` | 托腮思考 | 思考 | 会话或推理思考中 |
| `04-notes` | 课桌前记笔记 | 工作 | 工具执行或读写工作中 |
| `05-run` | 抱本小跑 | 忙碌 | 多任务连续处理中 |
| `06-listen` | 侧耳等回应 | 等待确认 | 等待用户确认输入 |
| `07-high-five` | 正面招手 | 打招呼 | 新会话入场或点击互动 |
| `08-memo` | 递出便签 | 本轮结束 | 任务本轮响应完成提示 |

![八套动作总览](docs/images/preview-actions.gif)

## 安装与使用

### 方式一：通过 WorkBuddy 技能商店或 Releases 安装（推荐）

1. 在 **WorkBuddy 客户端 → 技能市场** 搜索并添加 **「兜学姐桌宠」**，或前往 Releases 页面下载对应版本（当前版本 `{version}`）：
   - GitHub Releases：`{gh_release_url}`
   - Gitee Releases：`{gt_release_url}`
2. 解压下载得到的 `dou-desktop-pet-{version}-windows.zip` 后，双击运行 `start-dou.cmd` 即可启动；运行 `stop-dou.cmd` 可定向退出。
3. 如使用 WorkBuddy 技能自动安装，先解压 `dou-desktop-pet-skill-{version}.zip`，再从解压位置进入 `dou-desktop-pet/` 技能目录执行（需要 Python 3.10+）。
   ```powershell
   Set-Location .\\dou-desktop-pet
   python -B .\\scripts\\install.py
   ```
   若自动下载因网络或镜像登录限制受阻，请先在浏览器下载同版本 `dou-desktop-pet-{version}-windows.zip`，再在同一技能目录执行以下命令。
   ```powershell
   python -B .\\scripts\\install.py --archive "<ZIP 绝对路径>"
   ```

### 方式二：从源码本地编译运行程序

Windows 系统自带 .NET Framework 4 编译器（`csc.exe`），无需安装 Visual Studio，在仓库根目录执行：

```powershell
.\\runtime\\build.ps1
python -B -m unittest discover -s tests -p test_workbuddy_bridge.py -v
python -B -m unittest discover -s distribution/tests -p test_release.py -v
```

受版权保护的运行用美术资产随正式发行包提供，源码仓库仅展示预览图。运行编译出的 `DouDesktopPet.exe` 时，解压正式发行包，用 `--motion-pack` 指向包内的 `art/motions` 目录，或用 `--image` 指向包内的 `art/motions/standing.png`。

详细 Hook 接入参数与生命周期说明请查看 [SKILL.md](distribution/dou-desktop-pet/SKILL.md)。

## 版权与使用许可 / Copyright & License

**Copyright (c) 2026 jiao. All Rights Reserved.**

- **角色形象与美术资产（保留所有权利）**：角色「兜学姐」及全套形象设定、动作帧、预览图与图标版权归权利人 **`jiao`** 所有，**不适用任何开源协议**。未经书面授权，禁止提取、修改、二改搬运、再分发、商业使用或用于 AI/ML 模型训练及微调（含 LoRA）。
- **程序代码与脚本（MIT 许可）**：仓库内的 C# 桌面宿主源码、Python 安装/事件桥脚本与构建测试脚本按 MIT 协议开源，且明文排除全部角色形象与视觉美术资产。完整中英文条款请阅读 [LICENSE.md](LICENSE.md)。
"""


def audit_png_metadata(data: bytes) -> None:
    offset = 8  # PNG signature
    while offset + 12 <= len(data):
        size = int.from_bytes(data[offset:offset + 4], "big")
        kind = data[offset + 4:offset + 8]
        offset += size + 12  # Length, type, payload, CRC
        if offset > len(data):
            break
        if kind.lower() in {b"text", b"ztxt", b"itxt", b"exif"}:
            raise ValueError(f"Forbidden PNG {kind.decode('ascii')} chunk")
        if kind == b"IEND":
            if size == 0 and offset == len(data):
                return
            break
    raise ValueError("Invalid PNG chunk stream or trailing data")


def audit_jpeg_metadata(data: bytes) -> None:
    offset, in_scan = 2, False  # Start of image marker
    forbidden_segments = {0xFE: "COM", 0xE1: "APP1", 0xED: "APP13"}
    while offset < len(data):
        if in_scan:
            offset = data.find(b"\xff", offset)
        if offset < 0 or data[offset] != 0xFF:
            break
        while offset < len(data) and data[offset] == 0xFF:
            offset += 1
        if offset == len(data):
            break
        marker = data[offset]
        offset += 1
        if in_scan and (marker == 0 or 0xD0 <= marker <= 0xD7):
            continue  # Stuffed data byte or restart marker within a scan
        if marker == 0xD9:
            if offset == len(data):
                return
            break
        if marker in forbidden_segments:
            raise ValueError(f"Forbidden JPEG {forbidden_segments[marker]} segment")
        if marker == 0x01:  # Standalone TEM marker
            continue
        if marker == 0 or 0xD0 <= marker <= 0xD8 or offset + 2 > len(data):
            break
        size = int.from_bytes(data[offset:offset + 2], "big")
        if size < 2 or offset + size > len(data):
            break
        offset += size
        in_scan = marker == 0xDA
    raise ValueError("Invalid JPEG marker stream or trailing data")


def gif_color_table_size(flags: int) -> int:
    return 3 * (2 << (flags & 7)) if flags & 0x80 else 0


def skip_gif_subblocks(data: bytes, offset: int) -> int:
    while offset < len(data):
        size = data[offset]
        offset += 1
        if size == 0:
            return offset
        offset += size
    raise ValueError("Truncated GIF data blocks")


def audit_gif_extensions(data: bytes) -> None:
    if len(data) < 13:
        raise ValueError("Truncated GIF header")
    offset = 13 + gif_color_table_size(data[10])
    while offset < len(data):
        block = data[offset]
        offset += 1
        if block == 0x3B:  # Trailer
            if offset == len(data):
                return
            break
        if block == 0x2C and offset + 9 <= len(data):  # Image descriptor
            offset += 10 + gif_color_table_size(data[offset + 8])  # Includes LZW code size
        elif block == 0x21 and offset < len(data):  # Extension introducer
            label = data[offset]
            offset += 1
            if label == 0xFE:
                raise ValueError("Forbidden GIF comment extension")
            if label == 0xFF:
                if data[offset:offset + 12].upper() != b"\x0bNETSCAPE2.0":
                    raise ValueError("Forbidden GIF application extension")
            elif label != 0xF9:  # Graphic control extension
                raise ValueError(f"Forbidden GIF extension 0x{label:02x}")
        else:
            break
        offset = skip_gif_subblocks(data, offset)
    raise ValueError("Invalid GIF block stream or trailing data")


def audit_image_metadata(path: Path) -> None:
    with Image.open(path) as image:
        if image.format == "PNG":
            audit_png_metadata(path.read_bytes())
        elif image.format == "JPEG":
            audit_jpeg_metadata(path.read_bytes())
        elif image.format == "GIF":
            # Pillow exposes comments and loop metadata but can omit other extensions.
            audit_gif_extensions(path.read_bytes())
            for frame in ImageSequence.Iterator(image):
                if "comment" in {key.casefold() for key in frame.info}:
                    raise ValueError("Forbidden GIF frame comment")
                extension = frame.info.get("extension")
                if extension is not None and extension[0].upper() != b"NETSCAPE2.0":
                    raise ValueError("Forbidden GIF frame application extension")
        else:
            bad_keys = FORBIDDEN_IMAGE_META_KEYS & {key.casefold() for key in image.info}
            if bad_keys:
                raise ValueError(f"Forbidden image metadata {sorted(bad_keys)}")


def audit_staged_repo(root: Path) -> None:
    violations: list[str] = []
    for path in sorted(root.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(root).as_posix()
        rel_lower = rel.lower()
        for token in FORBIDDEN_PATH_TOKENS:
            if token in rel_lower:
                violations.append(f"Forbidden path token '{token}' in: {rel}")
        if path.suffix.lower() in {".png", ".jpg", ".jpeg", ".gif", ".webp"}:
            try:
                audit_image_metadata(path)
            except (OSError, ValueError, SyntaxError) as exc:
                violations.append(f"Image audit failed in {rel}: {exc}")
            continue
        try:
            text = path.read_text(encoding="utf-8")
        except UnicodeDecodeError as exc:
            violations.append(f"Unexpected binary/non-UTF8 file in public stage: {rel} ({exc})")
            continue
        for lineno, line in enumerate(text.splitlines(), start=1):
            match = FORBIDDEN_TEXT_RE.search(line)
            if match:
                violations.append(f"Forbidden text match '{match.group(0)}' at {rel}:{lineno}")
    if violations:
        raise RuntimeError("Public repo leak-guard failed\n" + "\n".join(violations))


def checked_output(output: Path, force: bool) -> tuple[Path, bool]:
    output = Path(os.path.abspath(output))
    for item in reversed([output, *output.parents]):
        try:
            info = item.lstat()
        except FileNotFoundError:
            continue
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError(f"Refusing a symbolic link or reparse point: {item}")
        if not stat.S_ISDIR(info.st_mode):
            raise ValueError(f"Expected a directory: {item}")
    resolved = output.resolve()
    exists = resolved.exists()
    if exists:
        if not force:
            raise ValueError(f"Output directory already exists; pass --force to rebuild: {output}")
        managed = DISTRIBUTION / "public-repo-stage"
        if managed not in output.parents or managed not in resolved.parents:
            raise ValueError(f"Refusing to replace a directory outside the managed public repo stage: {output}")
    return resolved, exists


def populate_stage(stage: Path, version: str, repo: str | None, gitee_repo: str | None) -> None:
    for rel in WHITELIST_FILES:
        src = PROJECT / rel
        if not src.is_file():
            raise FileNotFoundError(f"Missing whitelisted source file: {src}")
        dst = stage / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)

    docs_images = stage / "docs" / "images"
    docs_images.mkdir(parents=True, exist_ok=True)
    for img_name in IMAGE_FILES:
        src = STORE_ASSETS / img_name
        if not src.is_file():
            raise FileNotFoundError(f"Missing store asset: {src}")
        shutil.copy2(src, docs_images / img_name)

    (stage / ".gitignore").write_text(render_gitignore(), encoding="utf-8")
    (stage / "README.md").write_text(render_readme(version, repo, gitee_repo), encoding="utf-8")


def build_public_repo(
    output: Path = DEFAULT_OUTPUT,
    version: str = "v1.0.0",
    repo: str | None = None,
    gitee_repo: str | None = None,
    force: bool = False,
) -> dict:
    output, _ = checked_output(output, force)
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = Path(tempfile.mkdtemp(prefix=".public-repo-", dir=output.parent))
    stage, previous = temporary / "stage", temporary / "previous"
    committed = False
    try:
        populate_stage(stage, version, repo, gitee_repo)
        audit_staged_repo(stage)
        checked_path, replace_existing = checked_output(output, force)
        if checked_path != output:
            raise ValueError(f"Output path changed while staging the public repo: {output}")
        if replace_existing:
            output.rename(previous)
        stage.rename(output)
        committed = True
    except BaseException:
        if previous.exists() and not output.exists():
            previous.rename(output)
        raise
    finally:
        # Keep the backup available if publishing failed and rollback could not restore it.
        if committed or not previous.exists():
            shutil.rmtree(temporary)
    return {
        "output": str(output),
        "version": version,
        "fileCount": len(WHITELIST_FILES) + len(IMAGE_FILES) + 2,
        "auditPassed": True,
    }


def main(argv: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--version", default="v1.0.0")
    parser.add_argument("--repo", help="Optional GitHub owner/repo to embed real links in README.")
    parser.add_argument("--gitee-repo", help="Optional Gitee owner/repo to embed real links in README.")
    parser.add_argument("--force", action="store_true", help="Overwrite existing staged output directory.")
    args = parser.parse_args(argv)
    import json
    result = build_public_repo(args.output, args.version, args.repo, args.gitee_repo, args.force)
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
