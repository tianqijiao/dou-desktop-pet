# 兜学姐桌宠 / Dou Desktop Pet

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

1. 在 **WorkBuddy 客户端 → 技能市场** 搜索并添加 **「兜学姐桌宠」**，或前往 Releases 页面下载对应版本（当前版本 `v1.1.2`）：
   - GitHub Releases：`https://github.com/tianqijiao/dou-desktop-pet/releases/tag/v1.1.2`
   - Gitee Releases：`https://gitee.com/jj13656634000/dou-desktop-pet/releases/tag/v1.1.2`
2. 解压下载得到的 `dou-desktop-pet-v1.1.2-windows.zip` 后，双击运行 `start-dou.cmd` 即可启动；运行 `stop-dou.cmd` 可定向退出。
3. 如使用 WorkBuddy 技能自动安装，先解压 `dou-desktop-pet-skill-v1.1.2.zip`，再从解压位置进入 `dou-desktop-pet/` 技能目录执行（需要 Python 3.10+）。
   ```powershell
   Set-Location .\dou-desktop-pet
   python -B .\scripts\install.py
   ```
   若自动下载因网络或镜像登录限制受阻，请先在浏览器下载同版本 `dou-desktop-pet-v1.1.2-windows.zip`，再在同一技能目录执行以下命令。
   ```powershell
   python -B .\scripts\install.py --archive "<ZIP 绝对路径>"
   ```

### 方式二：从源码本地编译运行程序

Windows 系统自带 .NET Framework 4 编译器（`csc.exe`），无需安装 Visual Studio，在仓库根目录执行：

```powershell
.\runtime\build.ps1
python -B -m unittest discover -s tests -p test_workbuddy_bridge.py -v
python -B -m unittest discover -s distribution/tests -p test_release.py -v
```

受版权保护的运行用美术资产随正式发行包提供，源码仓库仅展示预览图。运行编译出的 `DouDesktopPet.exe` 时，解压正式发行包，用 `--motion-pack` 指向包内的 `art/motions` 目录，或用 `--image` 指向包内的 `art/motions/standing.png`。

详细 Hook 接入参数与生命周期说明请查看 [SKILL.md](distribution/dou-desktop-pet/SKILL.md)。

## 版权与使用许可 / Copyright & License

**Copyright (c) 2026 jiao. All Rights Reserved.**

- **角色形象与美术资产（保留所有权利）**：角色「兜学姐」及全套形象设定、动作帧、预览图与图标版权归权利人 **`jiao`** 所有，**不适用任何开源协议**。未经书面授权，禁止提取、修改、二改搬运、再分发、商业使用或用于 AI/ML 模型训练及微调（含 LoRA）。
- **程序代码与脚本（MIT 许可）**：仓库内的 C# 桌面宿主源码、Python 安装/事件桥脚本与构建测试脚本按 MIT 协议开源，且明文排除全部角色形象与视觉美术资产。完整中英文条款请阅读 [LICENSE.md](LICENSE.md)。
