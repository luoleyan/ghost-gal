<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="./docs/assets/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="./docs/assets/hero-light.svg" />
  <img alt="GhostGal — Zero-Injection Floating Visual Projection Shell" src="./docs/assets/hero-dark.svg" width="100%" />
</picture>

<br />

**简体中文** · [English](./README.en.md)

[![Release v0.5.0](https://img.shields.io/badge/Release-v0.5.0-0EA5E9.svg?style=flat-square)](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0)
[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg?style=flat-square)](./LICENSE)
[![.NET 10 LTS](https://img.shields.io/badge/.NET-10%20LTS-512BD4.svg?style=flat-square)](https://dotnet.microsoft.com/)
[![Platform: Windows 10/11 x64](https://img.shields.io/badge/Windows-10%2019041%2B%20%2F%2011%20x64-0284C7.svg?style=flat-square)](#环境要求与构建)
[![Single-File PWS: 59.1 MB](https://img.shields.io/badge/Release%20PWS-59.1%20MB-059669.svg?style=flat-square)](#实测性能与诚实边界)
[![Steady CPU: 0.51%](https://img.shields.io/badge/Steady%20CPU-0.51%25-10B981.svg?style=flat-square)](#实测性能与诚实边界)
[![WinRT OCR P95: 8 ms](https://img.shields.io/badge/WinRT%20OCR%20P95-8%20ms-8B5CF6.svg?style=flat-square)](#实测性能与诚实边界)

<p>
  <a href="https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0">下载 v0.5.0 单文件版</a> ·
  <a href="#30-秒快速上手">30 秒上手</a> ·
  <a href="#核心能力">核心能力</a> ·
  <a href="#系统架构与恢复管线">系统架构</a> ·
  <a href="#默认全局热键">快捷键</a> ·
  <a href="#路线图">路线图</a> ·
  <a href="#常见问题-faq">FAQ</a> ·
  <a href="#安全与能力边界">安全边界</a> ·
  <a href="./docs/AI_DEVELOPMENT.md">AI 开发警示</a>
</p>

</div>

---

`GhostGal` 是一款面向 Windows 10/11 的 C# 桌面悬浮投影外壳，灵感参考自 [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv)。通过 **Windows Graphics Capture (WGC)** 与 **Direct3D 11 / DirectComposition** 零回读 GPU 管线，将本机运行的原生 Galgame（Steam 或硬盘版）画面低开销投射到无边框悬浮窗中，兼顾**上班低调推剧情**与**其他无边框游戏途中顺带推进**两种高频场景。

> [!IMPORTANT]
> **工程红线（Zero-Injection & Layer 1 Zero-Readback）**：`src/` 全程严守零 DLL 注入、零 DirectX/Vulkan Hook、零进程内存读写、零底层键鼠钩子（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`）、零 `SendInput`、零 `GWLP_HWNDPARENT`；Layer 1 渲染器（`D3D11ProjectionRenderer.cs`）严守零 `Staging` 纹理、零 `CopyResource` 与零 GPU→CPU `Map` 回读，仅在用户主动切入 Layer 2 `TextDisguise` 时由独立的 `RoiDiffSampler` 按 8Hz 仅局部回读对话框 ROI。

---

## 核心能力

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🪟 原生 Win32 玻璃宿主 + 品牌视觉与零开销动效</h3>
      无 <code>CS_OWNDC</code>、无 WPF <code>AllowsTransparency</code> 的原生 <code>WS_EX_LAYERED</code> 分层宿主；配备「灵境幻窗」8 档超采样图标与 4 态动态托盘图标，自动同步 Windows 深浅主题、强调色与 Windows 11 Mica，采用纯事件驱动 GPU 缓存极光背景与微动效（静止 0% CPU，遵循系统减弱动态效果设置）。
    </td>
    <td width="50%" valign="top">
      <h3>⚡ WGC + D3D11 零回读投影、双 ROI 框选与 GPU 压暗/柔焦</h3>
      优先使用 <code>DirectComposition</code> 合成（自动降级 <code>FlipDiscard</code>），内置零回读 <strong>双 ROI 裁切编辑器</strong>（同屏框选青色对话区 + 翠绿角色名框、<code>FullVisual</code> ↔ <code>CroppedStrip</code> 独立几何记忆）以及零回读 GPU <strong>低饱和度 + 亮度压暗 (0–75%) + 16:9 等向 9-Tap 隐私柔焦</strong>；<code>v0.5.0</code> 框架依赖单文件实测 PWS <code>59.12 MB</code> / CPU <code>0.51%</code>，当前 M6 Release 实测 PWS <code>69.92 MB</code> / CPU <code>1.07%</code>。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🕵️ 4 套伪装皮肤、持久化译文缓存、静止重扫与 OCR 降噪</h3>
      仅在 <code>TextDisguise</code> 启用无锁 8Hz ROI 差分、纯 C# 图像增强（<code>HighContrast</code> / <code>AutoInvert</code> / <code>Binarize</code>）与<strong>字面量 OCR 噪声过滤</strong>；支持 <strong>WinRT OCR</strong>（P95 <code>8 ms</code>）、懒加载 <strong>ONNX PP-OCR</strong> 与 <strong>静止画面 WGC 即时重扫</strong>（<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>O</kbd>）；具备<strong>按游戏 2,000 条持久化 LRU 译文缓存</strong>（读档/重开 0ms 秒出、零密钥）、术语表 + 主/备双源回退、<strong>4 套办公伪装皮肤</strong>（含 <code>SpreadsheetLog</code> 监控数据表 + WCAG 角色名语义色 + 快捷切肤）、悬停自隐顶栏、200 条可搜索抽屉与 <code>.txt</code> / <code>.md</code> 导出。
    </td>
    <td width="50%" valign="top">
      <h3>👀 Peek Visual 闪看选分支 &amp; 老板键全链路联动</h3>
      在文本伪装态按 <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>P</kbd> 瞬间展开完整游戏画面并临时解锁穿透，点击分支后 <code>150ms</code> 自动切回伪装与锁定态；老板键立刻中止 Peek、停止 ROI 采样、取消在途翻译、排空 WGC 并静音隐藏目标。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🛡️ 独立音量控制 + 预写式崩溃恢复（Fail-Closed）</h3>
      默认 <code>ZBottomAndHideTaskbar</code> 收纳策略，支持按游戏独立 <strong>WASAPI 音量调节（0–100%）</strong>；每项窗口/样式/任务栏/静音/音量改动遵循 <code>Intent → Applied → Restored</code> 原子落盘，四重进程身份校验防句柄复用误写，解绑或崩溃重启自动还原原音量与原窗口。
    </td>
    <td width="50%" valign="top">
      <h3>🚀 智能选窗、只读引擎识别与一键重连</h3>
      选窗器自动置顶上次游玩与已配置游戏，提供严格只读的窗口类名/进程名引擎提示（含真机验证的 <code>CatSystem2</code>、<code>KirikiriZ</code>、<code>Unity</code>、<code>Ren'Py</code>）；支持选窗器与托盘<strong>一键重连上次游戏</strong>（受未恢复日志与 UIPI 严格门禁保护）。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>👻 老板键、鼠标穿透与 FPS 躲避抑制</h3>
      老板键先暂停排空 WGC 再隐藏目标并按进程 WASAPI 静音；锁定后真实 OS 点击穿透且 30Hz 虚化躲避，自动识别隐藏光标与 FPS <code>ClipCursor (&lt;=8×8)</code> 避免误躲避。
    </td>
    <td width="50%" valign="top">
      <h3>🎯 去标题栏偏移的后台输入转发 &amp; UIPI 识别</h3>
      基于 <code>DWMWA_EXTENDED_FRAME_BOUNDS</code> 与 WGC 帧尺寸精确逆映射 Tier 1 <code>PerMonitorV2</code> <code>PostMessage</code> 点击、回车与滚轮回看，点在标题栏上不误触；通过 <code>TokenIntegrityLevel</code> 主动标注管理员提权窗口。
    </td>
  </tr>
</table>

---

## 30 秒快速上手

1. **下载预编译单文件（推荐）**：前往 [**Releases v0.5.0**](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0) 直接下载：
   - **免运行库自包含版**：`GhostGal-v0.5.0-win-x64-standalone.exe`（或 `.zip`）—— 下载后直接双击运行，无需安装 `.NET`（空白目录实测 PWS `127.81 MB` / CPU `0.64%`）。
   - **极致低内存框架依赖版**：`GhostGal-v0.5.0-win-x64-framework-dependent.exe`（需已安装 `.NET 10 Desktop Runtime x64`，空白目录实测 PWS `59.12 MB` / CPU `0.51%`）。
2. **启动目标游戏**：将 Galgame 设为**窗口化**或**无边框全屏**（独占全屏会绕过 Windows DWM 合成）。
3. **附着并开始投影**：在选窗器中搜索或双击目标游戏窗口（默认 `ZBottom 置底并隐身`，支持实时过滤与 UIPI 权限提示）；按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>C</kbd> 切换局部对话条，或按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>T</kbd> 切入办公文本伪装。
4. **锁定穿透 / 闪看分支 / 一键隐身**：按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>L</kbd> 锁定鼠标穿透与 30Hz 躲避；文本伪装态遇分支按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd> 闪看选分支；随时按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> 触发老板键隐身与独立静音，按 <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>R</kbd> 一键应急还原。

---

## 默认全局热键

所有全局热键严格基于 Windows `RegisterHotKey` 注册，发生冲突时非致命降级并在顶栏按键聚合提示：

| 动作 | 默认快捷键 | 说明 |
|---|---|---|
| **老板键（隐身 / 恢复）** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> | 排空 WGC → 隐藏悬浮窗 → 按策略矩阵隐藏/静音目标 |
| **切换鼠标穿透（锁定 / 解锁）** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>L</kbd> | 锁定时折叠顶栏、启用真实点击穿透与 30Hz 虚化躲避 |
| **后台推进下一句** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Space</kbd> | 通过 Tier 1 `PostMessage` 向目标窗发送 `VK_RETURN` |
| **向上回看 Backlog** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>↑</kbd> | 向目标窗客户区中心发送上滚轮消息 |
| **向下回看 Backlog** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>↓</kbd> | 向目标窗客户区中心发送下滚轮消息 |
| **应急全量还原** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>R</kbd> | 立刻解绑并按 `OriginalSnapshot` 还原窗口与音量 |
| **切换局部对话裁切** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>C</kbd> | 在 `FullVisual` 与 `CroppedStrip` 间切换（未配置 ROI 自动拉起框选） |
| **切换文本伪装模式** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>T</kbd> | 切换 `TextDisguise`（8Hz ROI 差分 + OCR + 翻译 + 办公伪装皮肤） |
| **Peek 闪看原画面** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd> | 伪装态瞬间展开完整画面选分支，点击后 150ms 自动切回伪装与穿透锁 |
| **四角瞬移 / 切换显示器** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>N</kbd> / <kbd>M</kbd> | 顺时针瞬移到屏幕四角，或在多显示器工作区间等比切换 |
| **Auto / Skip / 隐界面** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>A</kbd> / <kbd>S</kbd> / <kbd>H</kbd> | 按游戏 Profile 映射的 Tier 1 `PostMessage` 动作键转发 |
| **透明度微调 (+10% / -10%)** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>+</kbd> / <kbd>-</kbd> | 实时调节常态透明度并持久化至当前游戏配置档 |
| **循环切换伪装皮肤** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>K</kbd> | 在终端日志 / 代码注释 / 极简阅读 / 监控数据表 4 套皮肤间一键轮切 |
| **强制重扫当前句 (OCR)** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>O</kbd> | 主动触发 WGC 静止画面刷新并立即重扫当前对话框 ROI |

> 可在「控制中心 → 快捷键与预设」中一键切换 **安全默认 / 小键盘 (`Alt+Num`) / F 键 (`Alt+F6~F12`)** 三套预设，或点击单键录键自由定制并实时高亮冲突。

---

## 系统架构与恢复管线

```mermaid
flowchart LR
    Game["Native Galgame Window"] -->|"WGC GPU Texture"| WGC["WgcCaptureSession\n(CallbackPauseBarrier)"]
    WGC -->|"Layer 1 (0 Readback)"| D3D["D3D11ProjectionRenderer\n(DirectComposition · Desat/Dim/Blur)"]
    WGC -.->|"Layer 2 TextDisguise Only (8Hz ROI)"| Diff["RoiDiffSampler\n(200ms Debounce + Force Rescan)"]
    Diff --> OCR["WinRT OCR / Lazy ONNX PP-OCR\n(+ Preprocess & Noise Filter)"]
    OCR --> Trans["TranslationCoordinator\n(2000-Entry Persistent LRU + DPAPI)"]
    Trans --> Disguise["Child 3 WPF HwndSource\n(StealthTextView 4 Skins · .txt/.md)"]

    D3D --> Stage["Child Win32 Stage HWND"]
    Chrome["Child WPF HwndSource\n(DPI-Scaled Fluent Chrome)"] --> Host["NativeOverlayWindowHost\n(WS_EX_LAYERED, No CS_OWNDC)"]
    Stage --> Host
    Disguise --> Host

    Coord["AppLifecycleCoordinator"] -->|"Intent → Applied → Restored"| Journal[("active-session.json\nAtomic Journal")]
    Coord -->|"ZBottom / Taskbar / WASAPI Mute+Vol"| Stower["TargetWindowStower"]
    Coord -->|"PerMonitorV2 PostMessage"| Input["InputForwarder (Tier 1)"]
    Stower -.->|"4-Way Identity Fail-Closed"| Game
    Input -.->|"No Focus Steal"| Game
```

<details>
<summary><strong>📂 查看项目目录结构</strong></summary>

```text
ghost-gal/
├── GhostGal.sln                        # 正式生产解决方案（与 spikes/ 完全解耦）
├── scripts/
│   └── publish-release.ps1             # 一键打包 win-x64 自包含/框架依赖单文件与 SHA256SUMS.txt
├── src/
│   ├── GhostGal.Core/                  # 纯领域逻辑（net10.0，零 Win32/WPF 依赖）
│   ├── GhostGal.Platform.Win32/        # 零注入 CsWin32 / Shell COM / WASAPI / DPAPI 平台层
│   ├── GhostGal.Capture/               # WGC 线程安全捕获、内嵌 HLSL 零回读 D3D11 渲染器与隔离的 ROI 采样器
│   ├── GhostGal.OcrAndTranslate/       # WinRT OCR、按需懒加载 ONNX PP-OCR、多服务商异步翻译管线
│   └── GhostGal.App/                   # Win32 分层宿主、品牌图标/4态托盘、Fluent 极光动效、控制中心与 4 套伪装皮肤
├── tests/
│   ├── GhostGal.Core.Tests/            # 纯逻辑与高并发屏障单元测试 (xUnit)
│   ├── GhostGal.OcrAndTranslate.Tests/ # 真实 WinRT 中/日 OCR、ONNX SHA-256 校验与翻译 Provider 测试
│   ├── GhostGal.TestDummy/             # 动画 / 横排 ADV 对话脚本 / 静音 WASAPI / 崩溃恢复测试替身
│   └── GhostGal.Platform.Win32.Tests/  # 跨进程崩溃恢复、WASAPI、WGC、点击穿透与 M3 E2E 集成测试
├── docs/
│   ├── AI_DEVELOPMENT.md               # AI 辅助开发规范、供应商风险警示与 Anthropic（A÷）锐评
│   ├── assets/                         # 品牌图标 SVG 与自适应明暗主题 Hero 视觉资源
│   └── superpowers/                    # 冻结设计规格、实施计划与实测报告
└── spikes/                             # 已归档的 Phase 0 独立验证原型（只读）
```

</details>

---

## 实测性能与诚实边界

| 指标 | 最新实测（`v0.5.0` 发布包 / `M6 v0.6.0` 分支） | 规格预算 | 状态 |
|---|---|---|---|
| **Framework-Dependent 单文件 PWS / CPU (`v0.5.0`)** | **`59.12 MB`** / **`0.51%`**（空白目录，共享系统 `.NET 10`） | `45–75 MB` / `< 2%` | 达标 |
| **标准 Release 目录版 PWS / CPU (`M6 v0.6.0`)** | **`69.92 MB`** / **`1.07%`**（`DirectComposition`，`98` 帧 0 错，含压暗/柔焦着色器） | `45–75 MB` / `< 2%` | 达标 |
| **Standalone 自包含单文件 PWS / CPU (`v0.5.0`)** | `127.81 MB`（空白目录，私有映射 `.NET 10` 运行时）/ **`0.64%`** | 免运行库开箱即用 | 通过 |
| **WinRT OCR 延迟（50 样本实测）** | Avg **`4.9 ms`** · P50 **`4 ms`** · P95 **`8 ms`** | P95 `< 150 ms` | 远优达标 |
| **真机商业引擎抽检 (`CatSystem2` / `CoreSystem2`, `144 DPI`)** | `ZBottom` 稳态 **`51.26 FPS`**（`206` 帧 0 错），WASAPI 调音+老板键+静止重扫+还原全通过 | 非破坏性真机验证 | 通过 |
| **Layer 1 GPU 回读 / 静止 2.5s 额外 OCR 触发** | `0` 次回读 / `0` 次误触发 | `0` / `0` | 通过 |
| **自动化构建、发布与测试 (`M6 v0.6.0`)** | Debug/Release/单文件发布均为 **`0` 警告** · Core `99/99` · OCR/Trans `20/20` · Win32/E2E `69/69` | **`188/188`** | 通过 |

> [!NOTE]
> **诚实范围声明**：上述指标涵盖自建测试替身 `GhostGal.TestDummy`、隔离单文件发布校验、实机 Windows 11 WinRT OCR，以及 `M6` 对本地 `CatSystem2`（`CoreSystem2`）与 100% 静止 `#32770` 弹窗的非破坏性实机抽检（详见 [M6 验证报告](./docs/superpowers/m6/m6-verification-report.md)、[M5 验证报告](./docs/superpowers/m5/m5-verification-report.md)、[M4 验证报告](./docs/superpowers/m4/m4-verification-report.md)、[M3 验证报告](./docs/superpowers/m3/m3-verification-report.md)、[M2 验证报告](./docs/superpowers/m2/m2-verification-report.md) 与 [M1 真机测试报告](./docs/superpowers/m1/m1-real-game-verification-report.md)）。经 Steam 客户端拉起的 `KirikiriZ`（`TVPMainWindow`）实机对局、外部 ONNX 权重下载后的推理内存曲线、公网/本地 Ollama 端到端调用、连续 10 分钟真机稳定性、物理蓝牙耳机热插拔音频会话重建、WGC 去黄框肉眼效果与真实 OBS/会议软件 `WDA_EXCLUDEFROMCAPTURE` 实测仍明确标记为 `NotExecuted`。

---

## 环境要求与构建

- **系统**：Windows 10 Build `19041`（2004）及以上 / Windows 11 `x64`（WGC 去黄框 API 需 Build `20348+`；Mica 材质需 Windows 11 `22621+`，Win10 自动降级为半透明主题背景）。
- **最终用户运行**：下载 [Release v0.5.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0) 自包含单文件 `standalone.exe` **无需安装 `.NET`**；框架依赖版需 `.NET 10 LTS` Desktop Runtime (`x64`)。
- **源码构建**：支持 `net10.0-windows10.0.26100.0` 的 .NET SDK；显卡需支持 Direct3D 11 (`FeatureLevel 11.0+`)。

```powershell
# 构建 Debug / Release
dotnet build GhostGal.sln -c Debug
dotnet build GhostGal.sln -c Release

# 运行全部 3 个自动化测试套件（Win32/E2E 请在空闲交互桌面执行）
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug
dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug

# 本地一键打包 win-x64 自包含单文件、框架依赖单文件与 SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -Version 0.5.0
```

---

## 路线图

| 阶段 | 状态 | 核心范围 |
|---|---|---|
| **Phase 0 Spikes** | 已完成并归档 (`spikes/`) | WGC 收纳、Win32/WPF/D3D11 合成、跨进程崩溃恢复、WASAPI 与多 DPI 验证 |
| **M1: Core Visual Projection MVP** | **已合入 `main` (PR #1)** | 目标发现与附着、三种收纳与崩溃恢复、WGC + D3D11 零回读投影、穿透/躲避/置顶/老板键/托盘、原生明暗主题与 Release 校准 |
| **M2: Crop, Profiles & Ergonomics** | **已合入 `main` (PR #2)** | 零回读 ROI 裁切编辑器、`FullVisual`/`CroppedStrip` 独立几何切换、GPU 低饱和度滤镜、Fluent 控制中心、三套热键预设+录键与冲突高亮、四角瞬移/多屏/边缘吸附、按游戏 Profile 与 4 套引擎按键模板 |
| **M3: Text Disguise OCR & Translation** | **已合入 `main` (PR #3)** | 隔离的 8Hz ROI 差分采样、横排中/日 WinRT & 懒加载 ONNX PP-OCR、DPAPI 加密密钥与 4 后端异步翻译（7 维上下文缓存）、终端/代码/极简文档三套伪装皮肤、Peek Visual 闪看与 150ms 自动切回 |
| **v0.3.0 品牌视觉与单文件发布** | **已发布 ([Release v0.3.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.3.0), PR #4)** | 「灵境幻窗」多分辨率应用图标与 4 态托盘图标、零常驻开销 Fluent 极光背景/微动效、内嵌 HLSL 单文件自包含与框架依赖发布包 |
| **M4 (`v0.4.0`): 伪装体验深化与加固** | **已发布 ([Release v0.4.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.4.0), PR #5)** | 同屏角色名+对话区双 ROI 框选、200 条可搜索可导出 `.txt` 历史抽屉、伪装字号/行距与自定义假标题/状态栏、DeepLX 自定义反代、DPAPI 损坏取证备份、WinRT 语言标签、DXGI 4-bpp 守卫、600ms 翻页快探窗、全套 Fluent 控件走查优化与 0 警告单文件发布 |
| **M5 (`v0.5.0`): 翻译质量、隐蔽深化与工作流增强** | **已发布 ([Release v0.5.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0), PR #6)** | 按游戏术语表+自定义 Prompt 与无碰撞缓存、测试连接探针与主/备双源自动回退、独立重译泳道、伪装顶栏悬停自隐与右键菜单、Layer 2 纯 C# OCR 预处理、无密钥配置档导入导出、托盘三态勾选与脱敏诊断包、Fluent `ComboBox`/`ContextMenu`/`ToolTip` 与 3 层极光/滑动 Tab 指示条 |
| **M6 (`v0.6.0`): 沉浸降噪、持久化缓存与智能快连** | **开发与全流程验收完成（待合入发版，[M6 报告](./docs/superpowers/m6/m6-verification-report.md)）** | 按游戏 WASAPI 独立音量控制与 fail-closed `AudioVolume` 崩溃恢复、零回读 GPU 压暗+16:9 等向 9-Tap 隐私柔焦、按游戏 2,000 条持久化 LRU 译文缓存、智能选窗置顶+只读引擎识别（含实机验证 `CatSystem2`）+一键重连、第 4 套 `SpreadsheetLog` 皮肤+WCAG 角色着色+快捷切肤+`.md` 导出、静止画面 WGC 刷新+`ForceOcrRescan`+OCR 噪声过滤与 150% DPI 全流程视觉走查打磨 |

---

## 常见问题（FAQ）

<details>
<summary><strong>为什么某些管理员运行的游戏在选窗器中显示「UIPI 受限」无法附着？</strong></summary>

Windows 用户界面特权隔离（UIPI）禁止标准权限进程向高权限（管理员）窗口发送 `PostMessage` 或调整窗口样式。请取消游戏的“以管理员身份运行”属性，或在受信任场景下同步以管理员权限启动 GhostGal。

</details>

<details>
<summary><strong>为什么全屏游戏画面盖住了悬浮窗，或者切换后台后游戏停止出帧？</strong></summary>

- **独占全屏**会绕过 Windows DWM 合成器，请将主游戏与 Galgame 均设为**窗口化**或**无边框全屏**。
- 部分引擎在移出屏幕（`OffscreenAndHideTaskbar`）后会暂停渲染，因此默认采用 `ZBottomAndHideTaskbar`（原地置底并隐藏任务栏/Alt+Tab）。

</details>

<details>
<summary><strong>如果 GhostGal 意外崩溃或被任务管理器强杀，被收纳的游戏窗口会丢失吗？</strong></summary>

不会。每次修改窗口位置、样式、任务栏、静音或独立音量状态前都会先原子写入 `%LOCALAPPDATA%\GhostGal\active-session.json`。重新打开 GhostGal 后，顶部会自动出现「安全恢复上次会话」拦截横幅，校验四重进程身份后一键安全还原，且在恢复完成前阻止覆盖日志或一键重连。

</details>

---

## 安全与能力边界

> [!WARNING]
> - **防录屏（`WDA_EXCLUDEFROMCAPTURE`）** 是尽力而为的系统显示亲和性选项，不构成对所有驱动、硬件采集卡或第三方会议/录屏工具的绝对隐身保证；`KeepInPlace` 策略下老板键不会隐藏原游戏窗口。
> - **零注入 ≠ 反作弊免检承诺**：零注入旨在遵循最小权限原则并降低误报风险，请勿对受内核反作弊保护的进程使用本工具。
> - 更多安全声明与漏洞上报流程见 [SECURITY.md](./SECURITY.md)，贡献规范见 [CONTRIBUTING.md](./CONTRIBUTING.md)，AI 辅助开发规范与闭源模型供应商风险警示（含对 Anthropic「A÷」生态/政策/隐私/风控问题的核验锐评）见 [docs/AI_DEVELOPMENT.md](./docs/AI_DEVELOPMENT.md)。

---

## 致谢与协议

- **致谢**：悬浮窗零注入设计理念与部分交互体验参考自 [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv)。
- **软件协议（Source-Available，非 OSI 开源）**：本项目当前源码采用最新 **MIT + No Capture License ([MITNC-1.1](./LICENSE), `LicenseRef-MITNC-1.1`)**（参考 [the-shop/mitnc](https://github.com/the-shop/mitnc)）。`NC` 表示 **No Capture**（**并非**禁止商用）：所有非排除方均可自由商用、修改、分发与再授权，独立用户也可按第 2(d) 条使用第三方 AI 工具进行临时会话推理；但对存在不对称研究限制或 VIP 门控的 AI 实体及其受控集团保留全部版权与 TDM 权利（EU 2019/790 Art. 4(3)）。因含群体排除条款，`MITNC-1.1` 属于源码可用协议而非 [OSI](https://opensource.org/osd) 认证开源协议，且与 GPL/AGPL 不兼容。历史已发布的 `v0.3.0`–`v0.5.0` 制品仍适用其发布时随附的 `GPL-3.0` 协议。
