# 版权与使用许可声明 / Copyright and License Notice

**产品名称 / Product**：兜学姐桌宠（Dou Desktop Pet）  
**权利人 / Copyright Holder**：`jiao`  
**适用范围 / Scope**：本文件适用于「兜学姐桌宠」源码仓库、WorkBuddy 技能包及 Windows 发行包内的全部文件。

> **核心原则（美术锁定，代码分层）**  
> 本项目的**角色形象与全部美术视觉资产**严格保留所有权利（**All Rights Reserved**），**不适用任何开源协议**；仅**程序源代码与脚本**采用 MIT 许可，且明文排除一切美术与角色资产。

---

## 一、角色形象与美术视觉资产（保留所有权利 / All Rights Reserved）

**Copyright (c) 2026 jiao. All Rights Reserved.**

### 1. 权利归属与原创声明
1. 角色「兜学姐」（Dou）为开发者 **`jiao`** 的原创角色形象，由权利人独立设计、绘制、精修并制作完成，不涉及任何第三方游戏、动漫或影视 IP 侵权。
2. 本条款保护的全部受限资产（以下统称**“美术与角色资产”**）包括但不限于：
   - 角色设定、造型比例、服装与配色规范、表情与动作设计；
   - 全部动作序列图集（如 `art/motions/atlases/*.png`）、静态站姿（`art/motions/standing.png`）、配色参考原图（`art/reference/*.png`）；
   - `art/` 与 `assets/` 目录下的全部概念稿、原画、分镜、透明帧、动图预览（`.gif` / `.apng`）、核验板、商店图标、封面图与宣传截图；
   - 发行包、技能包或文档中包含的其他全部图像与视觉文件（`*.png`、`*.gif`、`*.apng`、`*.webp`、`*.jpg`、`*.jpeg`、`*.ico`、`*.svg`、`*.bmp`、`*.psd` 等）。

### 2. 合法使用授权范围（Permitted Use）
通过 WorkBuddy 开放平台或 `jiao` 明确授权的官方渠道合法购买或获取本技能／发行包的用户，仅获得一项**有限的、非独占的、不可转让、不可转授权且可撤销的个人使用许可**：
- 允许在您个人使用的 Windows 电脑上安装、运行本桌宠，并与 WorkBuddy 进行本机桌面联动；
- 允许在个人设备本地查看随包附带的说明文档与预览素材。

### 3. 明确禁止事项（Prohibited Conduct）
未经权利人 `jiao` 事先书面授权，**严禁**任何个人、团队或机构对上述美术与角色资产实施以下行为：
1. **提取与二次创作**：从技能包、发行包、缓存或运行时内存中提取、拆帧、描改、改色、抠图复用、重新打包或制作角色衍生视觉作品；
2. **公开传播与再分发**：以任何形式向第三方分发、转售、出租、共享、搬运或公开托管完整包或任意美术文件（包括但不限于 GitHub、Gitee、网盘、群文件、论坛、第三方插件站或素材库）；
3. **商业及跨产品使用**：将角色形象、名称、立绘、动作帧或图标用于其他软件、桌宠、游戏、直播形象／虚拟主播素材、商业视频、广告宣传、付费课程或任何实体／数字周边；
4. **AI 模型训练与数据挖掘**：将本项目的任何角色图像、动作图集、单帧或衍生图用于人工智能／机器学习模型的训练、微调、蒸馏、风格提取或嵌入向量制作（包括但不限于 LoRA、DreamBooth、ControlNet、Textual Inversion 等）。

### 4. 协议隔离说明
本文件第二部分的 MIT 开源许可**绝不适用于**上述任何角色形象与美术视觉资产。任何人不得以使用或修改程序代码为由，主张对美术与角色资产享有复制、修改、再分发或商用权利；亦不得删除、篡改或隐匿本版权声明。

---

## 二、程序代码与脚本（MIT License — 明文排除美术与角色资产）

以下 MIT 许可**仅适用于**本项目的非视觉程序源代码、构建脚本、安装脚本、事件桥脚本及纯结构化配置模板（例如 `runtime/` 下的 C# 源码、`tools/*.py`、`distribution/*.py`、`distribution/dou-desktop-pet/scripts/*.py`、`tests/`、`*.cmd`、`*.ps1` 及不含图像数据的 `motions.json` 结构定义），**明确排除**第一部分所述的全部角色形象、图像与美术视觉资产。

```text
MIT License (Software Code and Scripts ONLY — Strictly Excluding Character IP & Visual Art Assets)

Copyright (c) 2026 jiao

Permission is hereby granted, free of charge, to any person obtaining a copy
of the software source code and associated script files in this project
(collectively, the "Software", explicitly excluding all character designs,
character names/likenesses, sprite atlases, artwork, images, icons, previews,
and files under art/ or assets/), to deal in the Software without restriction,
including without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following
conditions:

The above copyright notice, the Art Assets exclusion notice above, and this
permission notice shall be included in all copies or substantial portions of
the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## 三、English Summary of Proprietary Art Terms

- **Character & Art Ownership**: All visual assets and character designs for **"Dou" (兜学姐)**—an original character created by developer **`jiao`**—including all 8 motion sprite atlases, standing sprites, palette references, icons, concept art, and previews (`art/**`, `assets/**`, and all image files), are **Copyright (c) 2026 jiao. All Rights Reserved.**
- **License Grant**: Legitimate buyers/users via WorkBuddy Open Platform or channels expressly authorized by `jiao` are granted a limited, non-exclusive, non-transferable, personal license solely to run the desktop pet on their own Windows computer.
- **Restrictions**: Without prior written permission from `jiao`, you may NOT extract, modify, repackage, redistribute, publicly host (including GitHub, Gitee, or cloud drives), resell, commercially exploit, or use any artwork/frames for AI/ML model training or fine-tuning (including LoRA).
- **Code Separation**: The MIT License in Section II applies strictly to software source code and scripts and grants zero rights to any character IP or visual artwork.

---

## 四、授权联系与效力说明 / Contact & Severability

- 如需商业合作、二次创作授权或媒体使用许可，请通过 WorkBuddy 开放平台开发者主页联系 **`jiao`**。
- 若本声明中的任何条款依适用强制性法律被认定为部分无效，不影响其余条款的有效性与可执行性。
