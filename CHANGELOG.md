# Changelog

All notable changes to `GhostGal` will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added
- 仓库开源治理文档与开发规范：`LICENSE` (GPL-3.0)、中英双语 `README.md` / `README.en.md`（含明暗主题自适应动效 SVG Hero 与 Mermaid 架构图）、`CONTRIBUTING.md`、`SECURITY.md`、`CHANGELOG.md`、`.gitattributes`、`.editorconfig` 及 `.github/` PR/Issue 模板。
- 客户端 Fluent UI 与系统主题升级：`ThemeResolver`/`ThemeAccentMath`/`CandidateSearchFilter` 纯核心逻辑（+11 项单测）、原生 DWM 深浅标题栏/圆角/Windows 11 Mica 材质支持（`SystemThemeInterop`）、卡片化带实时搜索的 `TargetPickerWindow`、毛玻璃悬浮顶栏 `OverlayChromeControl` 与零常驻开销事件驱动微动效（Release 复测 Private Working Set `57.14 MB`、稳态多核 CPU `0.53%`）。

## [0.1.0-m1] - 2026-12-28

### Added
- **Phase 0 Spikes 归档与 M1 基线冻结** (`13d8db6`)：完成 WGC 收纳、Win32/WPF/D3D11 合成、跨进程崩溃恢复、WASAPI 与多 DPI 输入原型验证并归档于 `spikes/`。
- **M1 Core Visual Projection MVP** (`GhostGal.sln`, PR #1 / `9765ea9`)：
  - `GhostGal.Core`：几何与 DPI 坐标逆映射（含标题栏/边框感知）、四重身份校验与预写式恢复状态机、原子恢复日志存储、30Hz 躲避动画、FPS `ClipCursor` 抑制、置顶守护、进程完整性级别策略、按键告警聚合器、并发暂停屏障与日志脱敏。
  - `GhostGal.Platform.Win32`：严格零注入 CsWin32 / Shell COM (`ITaskbarList` 预探针) / WASAPI 按进程独立静音、`RegisterHotKey` 全局热键、Tier 1 `PerMonitorV2` `PostMessage` 输入转发与 UAC High-IL UIPI 检测。
  - `GhostGal.Capture`：线程安全 `WgcCaptureSession`（锁外缓存 MTA 去黄框授权探测、200ms 存活监测、执行/丢弃回调分离计数）与零回读 `D3D11ProjectionRenderer`（`DirectComposition` 优先、`FlipDiscard` 回退）。
  - `GhostGal.App`：无 `CS_OWNDC` 原生 Win32 分层容器 + DPI 缩放子 WPF 顶栏 + 子 D3D11 舞台、目标选择器（未恢复日志拦截横幅 + UIPI 标注）、系统托盘与 Release Private Working Set 校准工具。
  - 自动化测试与验证报告：`GhostGal.Core.Tests` (29/29)、`GhostGal.Platform.Win32.Tests` (18/18)、Release 实机校准报告 (`55.70 MB` Private Working Set / `1.07%` 稳态多核 CPU)。
