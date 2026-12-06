# 兜学姐桌宠 · WorkBuddy 助手执行指南

本文件仅供 WorkBuddy 助手在执行安装、打开、关闭或卸载操作时读取，请勿把其中的命令行或技术术语原样甩给用户。

## 执行铁律

- **零手敲命令**：安装、补建桌面图标、关闭桌宠或移除联动一律由助手直接执行，不要让用户自己开终端敲命令（仅按平台规则请用户点「允许」）。
- **用大白话回复**：对用户不要提「全局事件挂钩」「事件桥」「SHA-256」「hooksChanged」等技术词，直接用简短自然的话告诉用户点哪里即可。
- **一律使用本技能目录的绝对路径**：不要假设当前工作目录是技能目录，命令中必须写 `<本技能目录>\scripts\install.py`。
- **禁止从命令沙箱直接拉起桌宠窗口**：WorkBuddy 命令沙箱会在命令结束时回收图形子进程，切勿通过 `schtasks`、WMI、COM 或后台进程绕过沙箱启动 GUI；启动桌宠必须交给用户双击桌面图标完成。

## 场景一：安装或打开兜学姐（触发词：安装/打开/启动兜学姐、桌宠）

直接使用当前可用的 `python`（Python 3.8+ 标准库即可，WorkBuddy 内置 Python 可直接运行）执行：

```bat
python -B "<本技能目录>\scripts\install.py" --install-hooks --desktop-shortcut
```

补充说明：
- 默认安装到 `%LOCALAPPDATA%\DouDesktopPet`（仅当用户明确指定其他路径时追加 `--install-root "<目录>"`）。
- **幂等离线秒装**：若本机已安装同版本，`install.py` 会直接核验本地文件并跳过下载，瞬间补齐桌面图标与联动配置。
- **网络受限兜底**：安装器按同目录 `release.json` 优先从 Gitee 下载，失败时自动切换 GitHub。若用户处于受限内网导致自动下载失败，把 `release.json` 中的 `giteeReleasePage` 和 `downloadUrl` 发给用户，请用户用浏览器下载对应 ZIP 后直接拖进对话框，再执行离线安装：

```bat
python -B "<本技能目录>\scripts\install.py" --archive "<用户下载的 ZIP 绝对路径>" --install-hooks --desktop-shortcut
```

安装成功后读取返回 JSON 中的 `hooksChanged` 和 `desktopShortcut`，按以下两种情况用大白话回复用户：
- **`hooksChanged` 为 `true`（首次安装或版本升级）**：
  1. 请先**关闭并重新打开一次 WorkBuddy**（让兜学姐能感应你的任务状态，以后日常不用再重启）。
  2. 然后在桌面**双击带兜学姐头像的「启动兜学姐桌宠」图标**，她就会出现在桌角陪你干活啦。
- **`hooksChanged` 为 `false`（已经装好且联动早就生效）**：
  - 告诉用户：桌宠已经装好且联动正常，不需要重启 WorkBuddy，直接双击桌面的「启动兜学姐桌宠」图标即可（若已开着，再次双击会把她叫回最前面）。

## 场景二：关闭兜学姐（触发词：关闭/退出兜学姐）

运行对应版本的停止脚本（优先使用安装返回的 `stopLauncher` 路径）：

```bat
"%LOCALAPPDATA%\DouDesktopPet\launchers\<版本号>\stop-dou.cmd"
```

可顺带提醒用户平时也能右键点击兜学姐或右下角托盘图标选「退出兜学姐」。

## 场景三：取消联动或卸载（触发词：取消联动/卸载兜学姐）

先运行停止脚本关闭桌宠，再执行以下命令仅移除兜学姐的联动配置（不会影响用户其他插件或桌宠）：

```bat
python -B "<本技能目录>\scripts\install.py" --uninstall-hooks
```

提醒用户重启一次 WorkBuddy 使改动生效；若需彻底删除文件，告知可删除 `%LOCALAPPDATA%\DouDesktopPet` 目录及桌面的「启动兜学姐桌宠」快捷方式。
