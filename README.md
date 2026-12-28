# GhostGal

> **Zero-injection, borderless C# (.NET 10) floating visual projection shell for playing native Windows Galgames while working or gaming.**

[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10%20LTS-512BD4.svg)](https://dotnet.microsoft.com/)
[![Platform: Windows 10/11 x64](https://img.shields.io/badge/Platform-Windows%2010%2019041%2B%20%2F%2011%20x64-0078D6.svg)](#环境要求)

`GhostGal` 是一款面向 Windows 10/11 的 C# 桌面悬浮投影外壳，灵感参考自 [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv)。它通过 **Windows Graphics Capture (WGC)** 与 **Direct3D 11 / DirectComposition** 零回读 GPU 管线，将本机运行的原生 Galgame 画面投射到支持无边框、透明虚化躲避与鼠标穿透的悬浮窗中，并提供后台收纳、老板键状态机、按进程独立静音及预写崩溃恢复能力。

---

## 核心特性（M1 Core Visual Projection MVP）

- **严格零注入工程边界**：`src/` 生产代码全程零 DLL 注入、零 DirectX/Vulkan Hook、零内存读写（`ReadProcessMemory` / `WriteProcessMemory`）、零底层键鼠钩子（`WH_KEYBOARD_LL` / `WH_MOUSE_LL`）、零 `SendInput`、零 `GWLP_HWNDPARENT`；全局热键仅使用系统标准 `RegisterHotKey`。
- **零回读 GPU 投影管线**：`WgcCaptureSession` 直接将捕获纹理送入 `D3D11ProjectionRenderer`（`DirectComposition` 优先、`FlipDiscard` 回退），在 `GhostGal.Capture` 中严守零 `Staging` 纹理、零 `CopyResource`、零 CPU `Map` 回读。
- **原生 Win32 分层宿主 + DPI 自适应顶栏**：采用无 `CS_OWNDC`、无 WPF `AllowsTransparency` 的原生 Win32 `WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW` 顶层容器，内置 PerMonitorV2 DPI 缩放的子 WPF 顶栏与子 D3D11 渲染舞台。
- **后台收纳与预写式崩溃恢复**：
  - 默认策略 `ZBottomAndHideTaskbar`（另有 `OffscreenAndHideTaskbar` 与 `KeepInPlace`），附着前持久化原始窗口快照与四重进程身份指纹（PID、启动时间、规范化路径、HWND + 窗口类名）。
  - 所有窗口/任务栏/样式/音频改动遵循 `Intent → Applied → Restored` 原子落盘，异常中断后重启可安全恢复；损坏或残缺日志与身份不匹配场景严格 fail-closed 拒绝盲写。
- **老板键与 WASAPI 按进程独立静音**：进入老板键严格按“暂停并排空 WGC 回调 → 隐藏悬浮窗 → 按策略矩阵隐藏并静音目标进程”顺序执行；解除老板键尊重原本静音/原本隐藏与中途手动唤出状态。
- **点击穿透、30Hz 鼠标躲避与置顶守护**：锁定后支持真实 OS 点击穿透且不抢焦点；自动识别隐藏光标与 FPS `ClipCursor (<=8×8)` 锁定并抑制误躲避；`TopmostGuard` 对系统瞬态窗（托盘、IME、右键菜单）免干扰，并在连续遮挡时自动退避。
- **Tier 1 后台输入转发与 UIPI 预警**：支持去标题栏偏移的 `PerMonitorV2` `PostMessage` 点击/回车/滚轮转发；目标窗口选择器通过进程令牌完整性级别（`TokenIntegrityLevel`）主动识别 UAC 管理员进程并给出 UIPI 提示。

---

## 里程碑路线图

| 阶段 | 状态 | 范围 |
|---|---|---|
| **Phase 0 Spikes** | 已完成并归档 (`spikes/`) | WGC 收纳、Win32/WPF/D3D11 合成、跨进程崩溃恢复、WASAPI 与多 DPI 输入验证 |
| **M1: Core Visual Projection MVP** | **已合入 `main`** | 目标发现与附着、三种收纳与崩溃恢复、WGC + D3D11 零回读投影、穿透/躲避/置顶/老板键/托盘、Release 内存与 CPU 校准 |
| **M2: Crop, Profiles & Input Ergonomics** | 规划中 | ROI 裁切编辑器、`FullVisual`/`CroppedStrip` 切换、多预设热键录制、四角瞬移、多屏切换、按游戏 Profile 持久化、实验性 Tier 2 键盘回退（默认关闭） |
| **M3: Text Disguise OCR & Async Translation** | 规划中 | 8Hz 事件驱动 ROI 差分、横排中/日 WinRT & ONNX OCR、异步多服务商翻译与多维缓存、终端/代码/文档伪装皮肤、Peek Visual |

> **诚实边界说明**：当前 M1 自动化构建、29/29 单元测试、18/18 跨进程集成测试及 Release 实机校准（Private Working Set `55.70 MB`、稳态多核 CPU `1.07%`）均基于自建测试替身 `GhostGal.TestDummy` 实测完成。真实商业 Galgame 连续 10 分钟运行、WGC 去黄框肉眼确认、`WDA_EXCLUDEFROMCAPTURE` 录屏/会议共享实测及多屏跨 DPI 验证保留为交互验收门控，详见 [docs/superpowers/m1/m1-verification-report.md](docs/superpowers/m1/m1-verification-report.md)。

---

## 架构与目录结构

```text
ghost-gal/
├── GhostGal.sln                  # 正式生产解决方案（与 spikes/ 完全解耦）
├── src/
│   ├── GhostGal.Core/            # 纯领域逻辑（net10.0，零 Win32/WPF 依赖）
│   ├── GhostGal.Platform.Win32/  # 零注入 CsWin32 / Shell COM / WASAPI 平台层
│   ├── GhostGal.Capture/         # WGC 线程安全捕获与零回读 D3D11 渲染器
│   └── GhostGal.App/             # 原生 Win32 分层宿主、WPF 顶栏、目标选择器与托盘
├── tests/
│   ├── GhostGal.Core.Tests/      # 纯逻辑与高并发屏障单元测试 (xUnit)
│   ├── GhostGal.TestDummy/       # 可控动画/静音 WASAPI/崩溃恢复测试替身
│   └── GhostGal.Platform.Win32.Tests/  # 真实跨进程崩溃恢复、WASAPI、WGC 与穿透集成测试
├── docs/
│   └── superpowers/              # 冻结设计规格、实施计划与验证报告
└── spikes/                       # 已归档的 Phase 0 独立验证原型（只读参考）
```

---

## 环境要求

- **操作系统**：Windows 10 Build `19041`（2004）及以上 / Windows 11（`x64`）；WGC 去黄框 API 需 Windows Build `20348+`。
- **运行时 / SDK**：`.NET 10 LTS` Desktop Runtime（构建需支持 `net10.0-windows10.0.26100.0` 的 .NET SDK）。
- **显卡**：支持 Direct3D 11 (`FeatureLevel 11.0+`) 的硬件 GPU。

---

## 快速开始

### 构建解决方案

```powershell
# Debug 构建
dotnet build GhostGal.sln -c Debug

# Release 构建
dotnet build GhostGal.sln -c Release
```

### 运行自动化测试

```powershell
# 纯领域单元测试（无需交互桌面）
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug

# Win32 / WASAPI / WGC / 真实桌面点击穿透集成测试（需在空闲交互桌面运行）
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug
```

### 运行应用

```powershell
dotnet run --project src/GhostGal.App/GhostGal.App.csproj -c Release
```

---

## 默认 M1 全局热键

| 动作 | 默认快捷键 | 说明 |
|---|---|---|
| **老板键（隐藏 / 恢复）** | `` Alt + ` `` | 暂停 WGC、隐藏悬浮窗并按策略隐藏/静音目标游戏 |
| **切换鼠标穿透（锁定 / 解锁）** | `Alt + L` | 锁定时折叠顶栏、启用真实点击穿透与 30Hz 躲避 |
| **后台推进下一句** | `Alt + Space` | 通过 Tier 1 `PostMessage` 向目标窗发送回车键 |
| **向上回看 Backlog** | `Alt + Up` | 通过 `PostMessage` 向目标窗客户区中心发送上滚轮 |
| **向下回看 Backlog** | `Alt + Down` | 通过 `PostMessage` 向目标窗客户区中心发送下滚轮 |
| **应急全量还原** | `Ctrl + Shift + Alt + R` | 立刻解绑并按 `OriginalSnapshot` 还原目标窗口与音量 |

---

## 能力边界与安全声明

- **防录屏（`WDA_EXCLUDEFROMCAPTURE`）**：作为尽力而为的系统 API 选项提供并展示调用状态，但不能保证对所有驱动、硬件采集卡或第三方会议/录屏工具完全隐身；开启 `KeepInPlace` 策略时老板键不会隐藏原游戏窗口。
- **反作弊与权限边界**：零注入是降低误报风险的工程策略，不等同于任何第三方反作弊软件的免检承诺；请勿将本工具用于受内核反作弊保护的进程。高权限（管理员）运行的游戏会因 Windows UIPI 被拒绝附着。
- **不支持独占全屏**：需在游戏设置中切换为“窗口化”或“无边框全屏”。

---

## 致谢与开源协议

- 致谢：悬浮窗体验与零注入理念参考自 [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv)。
- 开源协议：本项目基于 **GNU General Public License v3.0 (GPL-3.0)** 开源，完整条款见 [LICENSE](LICENSE)。
