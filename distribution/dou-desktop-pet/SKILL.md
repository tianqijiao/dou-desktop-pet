---
name: dou-desktop-pet
description: 在 Windows 本机安装、启动或检查兜学姐桌宠的固定版本发行包。支持校验 GitHub / Gitee 固定版本发行包或显式本地离线包；仅用于兜学姐桌宠。
---

# 兜学姐桌宠

这个技能负责下载、核验和安装独立的 Windows 桌宠。桌面窗口由本机程序运行。

## 安装

- 读取本技能目录的 `release.json`，保持版本、下载源地址和 SHA-256 原样固定；不使用 `latest`、分支链接或从下载物重新计算摘要来替代可信的固定摘要。
- 使用本机已有的 Python 3.10+，从本技能目录执行 `python -B scripts/install.py --install-root "<安装目录>"`。安装目录可用 `%LOCALAPPDATA%\DouDesktopPet`；用户已指定目录时采用其选择。脚本只使用标准库。
- 当 `release.json` 配置了远程仓库时，脚本会优先从固定的 GitHub Releases 链接下载；若访问失败且配置了 Gitee 镜像，将自动尝试从 Gitee Releases 下载并用同一固定 SHA-256 校验。若自动下载因网络或镜像需要登录而被拒绝，请提示用户在浏览器打开 `release.json` 中的 `downloadUrl` 或 `giteeReleasePage` 手动下载同版本 ZIP 后，再传入 `--archive "<下载的ZIP绝对路径>"` 完成校验与安装。
- 如果清单是 `local-test`，只在用户明确要试装该本地包时加 `--archive "<同版本发行 ZIP 的绝对路径>"`。这是本地校验试装，不代表远程下载通过。`unconfigured` 是源码模版，需先用制包器产生技能。
- 脚本先核验整个 ZIP 的 SHA-256，再拒绝越界路径、符号链接、Windows 重解析点、重复文件和大小写碰撞，逐文件校验后安装到 `versions/<固定版本>`。已有同版本只接受内容一致的安装；任何差异都停止并保留现状。不要删除或覆盖用户改动来让安装通过。
- 安装结果 JSON 给出启动、停止、状态目录和事件桥路径。记录实际结果，区分“本地离线包”“GitHub/Gitee 下载”“桌面启动”三种证据。

## 启动与停止

在用户的 Windows 桌面启动结果中的 `startLauncher`，它使用该固定版本的动作包和安装根目录的 `state/`，动作数量以 `release.json` 的 `motionCount` 为准。可从任意工作目录启动。用 `stopLauncher` 定向关闭共享状态目录对应的兜学姐实例。安装器不会自行执行下载的代码。

没有连接 WorkBuddy 事件时，可通过桌宠右键菜单查看和播放动作；任务状态联动需要项目级 Hooks。需要无窗口检查时，运行安装后的 `runtime/DouDesktopPet.exe --validate --motion-pack "<版本目录>/art/motions" --state-dir "<安装根目录>/state"`。静态备用站姿为 `art/motions/standing.png`；将 `--motion-pack` 参数换成 `--image "<版本目录>/art/motions/standing.png"` 即可选择静态模式，二者互斥。不带美术参数直接运行 EXE 也使用本版站姿。

固定暖白配色原图继续保存在 `art/reference/03-note-warm-white.png`，可显式传入 `--image "<版本目录>/art/reference/03-note-warm-white.png"` 查看。它是保留的旧图选项。

## 可选：接入当前 WorkBuddy 项目

发行包保留现有 `tools/workbuddy_bridge.py`，不自动安装 Hooks。仅在用户要求接入具体项目时，检查该项目 `.workbuddy/settings.local.json`，保留所有原有设置，将下列命令作为对应事件的 command hook 合并。不要改全局配置。

```text
"<本机 Python 绝对路径>" -I -S "<bridgePath>" "<事件名>" --state-dir "<stateDirectory>" --expected-cwd "<项目绝对路径>"
```

事件使用 `SessionStart`、`UserPromptSubmit`、`PreToolUse`、`PostToolUse`、`PostToolUseFailure`、`Stop` 和 `Notification`。新会话触发入场招手，工具开始、返回和失败事件更新活跃工具数。Hook 结构为 `{"hooks":{"事件名":[{"hooks":[{"type":"command","command":"上述实际命令","timeout":5}]}]}}`。工具及通知事件可加 `"matcher":".*"`。`--expected-cwd` 与当前项目一致，`--state-dir` 与启动器一致，才能进入同一个桌宠。先生成可审查的项目级合并结果，再按已有授权写入；不要整文件覆盖原设置。路径中若有 `%` 或其他宿主命令解释特殊字符，应先验证宿主的转义规则，不能直接拼接执行。

桥只读取事件元数据，状态 `responded` 表示本轮回复结束，不代表任务已经验收成功；桥不返回 allow/deny，也不代替宿主权限审批。接入后用一个小任务观察 `state/runtime-info.json` 和实际桌面，不用程序自检替代客户端联动验收。

本技能不创建远程仓库、不发布 Release、不收费、不改开机启动，也不调整执行策略。发布和上架是单独步骤，需按用户的明确授权和实际平台能力办理。

## 版权与美术资产许可

- **角色与美术资产（保留所有权利）**：角色「兜学姐」为开发者 **`jiao`** 的原创角色形象，本技能及配套发行包内的全部角色设定、8 套动作图集、静态站姿、参考原图、图标与预览图均归 `jiao` 所有（`Copyright (c) 2026 jiao. All Rights Reserved.`），不适用任何开源协议，无第三方 IP 侵权。
- **使用边界**：合法获取或购买用户仅限在个人 Windows 电脑运行本桌宠。未经 `jiao` 书面授权，禁止提取、修改、二次打包、公开传播（含 GitHub／Gitee／网盘）、商业复用或用于 AI／LoRA 模型训练。
- **代码分层**：程序与脚本代码按随包 `LICENSE.md` 中的 MIT 协议授权，且明文排除全部角色形象与美术资产。完整条款见 `LICENSE.md`。
