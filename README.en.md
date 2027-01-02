<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="./docs/assets/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="./docs/assets/hero-light.svg" />
  <img alt="GhostGal — Zero-Injection Floating Visual Projection Shell" src="./docs/assets/hero-dark.svg" width="100%" />
</picture>

<br />

[简体中文](./README.md) · **English**

[![Release v0.5.0](https://img.shields.io/badge/Release-v0.5.0-0EA5E9.svg?style=flat-square)](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0)
[![License: MITNC-1.1](https://img.shields.io/badge/License-MITNC--1.1-red.svg?style=flat-square)](./LICENSE)
[![.NET 10 LTS](https://img.shields.io/badge/.NET-10%20LTS-512BD4.svg?style=flat-square)](https://dotnet.microsoft.com/)
[![Platform: Windows 10/11 x64](https://img.shields.io/badge/Windows-10%2019041%2B%20%2F%2011%20x64-0284C7.svg?style=flat-square)](#prerequisites--build)
[![Single-File PWS: 59.1 MB](https://img.shields.io/badge/Release%20PWS-59.1%20MB-059669.svg?style=flat-square)](#benchmarks--honesty-boundaries)
[![Steady CPU: 0.51%](https://img.shields.io/badge/Steady%20CPU-0.51%25-10B981.svg?style=flat-square)](#benchmarks--honesty-boundaries)
[![WinRT OCR P95: 8 ms](https://img.shields.io/badge/WinRT%20OCR%20P95-8%20ms-8B5CF6.svg?style=flat-square)](#benchmarks--honesty-boundaries)

<p>
  <a href="https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0">Download v0.5.0</a> ·
  <a href="#30-second-quick-start">Quick Start</a> ·
  <a href="#key-features">Features</a> ·
  <a href="#architecture--recovery-pipeline">Architecture</a> ·
  <a href="#default-global-hotkeys">Hotkeys</a> ·
  <a href="#roadmap">Roadmap</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="#security--capability-boundaries">Boundaries</a> ·
  <a href="./docs/AI_DEVELOPMENT.md">AI Dev Policy</a>
</p>

</div>

---

`GhostGal` is a Windows 10/11 C# (`.NET 10 LTS`) borderless floating visual projection shell inspired by [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv). Built on **Windows Graphics Capture (WGC)** and a **zero-readback Direct3D 11 / DirectComposition** GPU pipeline, it projects any native windowed Galgame (Steam or local `.exe`) into a low-overhead click-through overlay with background stowing, Boss Key control, per-process WASAPI muting, and write-ahead crash recovery.

> [!IMPORTANT]
> **Hard Engineering Red Lines**: `src/` contains **zero** DLL injection, DX/Vulkan hooks, `ReadProcessMemory`/`WriteProcessMemory`, low-level input hooks (`WH_KEYBOARD_LL`/`WH_MOUSE_LL`), `SendInput`, or `GWLP_HWNDPARENT`. The Layer 1 renderer (`D3D11ProjectionRenderer.cs`) contains **zero** `ResourceUsage.Staging`, `CopyResource`, or GPU→CPU `Map` readbacks; ROI-only 8Hz sampling lives strictly in isolated `RoiDiffSampler` and runs only while Layer 2 `TextDisguise` is active.

---

## Key Features

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🪟 Native Win32 Host + Brand Identity &amp; Zero-Idle Fluent Motion</h3>
      Plain Win32 <code>WS_EX_LAYERED</code> host (strictly no <code>CS_OWNDC</code>, no WPF <code>AllowsTransparency</code>) with custom multi-DPI Prism Ghost Frame icons, 4-state system tray icons, Windows Dark/Light &amp; accent-synced Mica backdrop, and strictly event-driven GPU-cached aurora/spotlight motion (0% idle CPU, honors OS reduced-motion setting).
    </td>
    <td width="50%" valign="top">
      <h3>⚡ WGC + D3D11 Zero-Readback Pipeline, Dual-ROI &amp; GPU Dim/Blur</h3>
      <code>DirectComposition</code> primary backend with automatic <code>FlipDiscard</code> fallback, embedded-shader live <strong>Dual-ROI Crop Editor</strong> (simultaneous cyan dialogue box + emerald speaker nameplate selection, <code>FullVisual</code> ↔ <code>CroppedStrip</code> per-mode bounds), and zero-readback GPU <strong>desaturation + dimming (0–75%) + aspect-compensated 9-tap Gaussian privacy blur</strong>. Calibrated <code>v0.5.0</code> framework-dependent single-file footprint: <code>59.12 MB</code> PWS / <code>0.51%</code> CPU; current M6 Release build: <code>69.92 MB</code> PWS / <code>1.07%</code> CPU.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🕵️ 4 Office Skins, Persistent Translation Cache &amp; Static Rescan</h3>
      Isolated <code>TextDisguise</code>-only lock-free 8Hz ROI diff, pure-C# preprocessing (<code>HighContrast</code> / <code>AutoInvert</code> / <code>Binarize</code>), and <strong>literal OCR noise filtering</strong>; built-in <strong>WinRT OCR</strong> (P95 <code>8 ms</code>), lazy <strong>ONNX PP-OCR</strong>, and <strong>static-scene WGC force rescan</strong> (<kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>O</kbd>); <strong>per-game 2,000-entry persistent LRU cache</strong> (0ms instant replay, zero secrets), Glossary + Primary→Fallback failover, <strong>4 office disguise skins</strong> (including column-aligned <code>SpreadsheetLog</code> + WCAG speaker palette + quick skin cycle), hover auto-hide header, 200-entry searchable drawer, and <code>.txt</code> / <code>.md</code> export.
    </td>
    <td width="50%" valign="top">
      <h3>👀 Peek Visual Flash-and-Click &amp; Full Boss Key Abort</h3>
      Press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>P</kbd> in Text Disguise to expand to full game visuals and unlock click-through for branching choices, auto-returning after <code>150ms</code> on click; Boss Key immediately aborts Peek, stops ROI sampling, cancels in-flight translation, and drains WGC.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🛡️ Per-Game Volume + Fail-Closed Write-Ahead Crash Recovery</h3>
      Defaults to <code>ZBottomAndHideTaskbar</code> with per-game <strong>WASAPI volume control (0–100%)</strong>. Every window, style, taskbar, mute, and volume mutation follows atomic <code>Intent → Applied → Restored</code> journaling with 4-way process identity verification to prevent stale-HWND writes.
    </td>
    <td width="50%" valign="top">
      <h3>🚀 Smart Target Picker, Engine Heuristics &amp; Quick Reconnect</h3>
      Automatically pins last-attached and profiled games with read-only class/process engine hints (including hardware-verified <code>CatSystem2</code>, <code>KirikiriZ</code>, <code>Unity</code>, and <code>Ren'Py</code>) and one-click Quick Reconnect in both picker and tray (strictly gated by unresolved journal &amp; UIPI).
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>👻 Boss Key, Click-Through &amp; FPS Dodge Suppression</h3>
      Boss Key pauses/drains WGC callbacks before hiding and muting the target via WASAPI. Locked mode enables true OS click-through and 30Hz dodge while suppressing false dodges under hidden cursors or FPS <code>ClipCursor (&lt;=8×8)</code>.
    </td>
    <td width="50%" valign="top">
      <h3>🎯 Titlebar-Aware Input Forwarding &amp; UIPI Detection</h3>
      Tier 1 <code>PerMonitorV2</code> <code>PostMessage</code> click, advance, and wheel forwarding mapped via <code>DWMWA_EXTENDED_FRAME_BOUNDS</code> and live WGC frame dimensions; <code>TokenIntegrityLevel</code> badges elevated High-IL games before attach.
    </td>
  </tr>
</table>

---

## 30-Second Quick Start

1. **Download Prebuilt Single-File Release (Recommended)**: Grab [**v0.5.0**](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0):
   - **Standalone (Zero Prerequisites)**: `GhostGal-v0.5.0-win-x64-standalone.exe` (or `.zip`) — bundles `.NET 10`, double-click anywhere (isolated empty-dir smoke PWS `127.81 MB` / CPU `0.64%`).
   - **Framework-Dependent (Lowest RAM)**: `GhostGal-v0.5.0-win-x64-framework-dependent.exe` (requires `.NET 10 Desktop Runtime x64`; isolated empty-dir smoke PWS `59.12 MB` / CPU `0.51%`).
2. **Launch your Galgame** in **Windowed** or **Borderless Windowed** mode (exclusive fullscreen bypasses Windows DWM composition).
3. **Attach & Choose View**: Search or double-click your game in the picker (`ZBottomAndHideTaskbar` default, UIPI badges). Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>C</kbd> for Cropped Strip or <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>T</kbd> for Text Disguise.
4. **Lock, Peek & Boss Key**: Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>L</kbd> for click-through + 30Hz dodge; press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd> during Text Disguise to flash full visuals for branching choices; press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> anytime to hide/mute or <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>R</kbd> for emergency full restore.

---

## Default Global Hotkeys

Registered exclusively via standard Win32 `RegisterHotKey`; conflicts degrade non-fatally and aggregate in the chrome warning badge:

| Action | Default Shortcut | Behavior |
|---|---|---|
| **Boss Key (Hide / Restore)** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> | Drain WGC → hide overlay → hide/mute target per stow matrix |
| **Toggle Click-Through** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>L</kbd> | Collapse chrome, pass clicks through, enable 30Hz dodge |
| **Advance Dialogue** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Space</kbd> | Tier 1 `PostMessage` `VK_RETURN` without focus steal |
| **Backlog Scroll Up** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>↑</kbd> | Wheel-up message at target client center |
| **Backlog Scroll Down** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>↓</kbd> | Wheel-down message at target client center |
| **Emergency Full Restore** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>R</kbd> | Detach and restore target window/audio to `OriginalSnapshot` |
| **Toggle Cropped Strip** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>C</kbd> | Switch between `FullVisual` and `CroppedStrip` (opens ROI editor if unset) |
| **Toggle Text Disguise** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>T</kbd> | Switch to `TextDisguise` (8Hz ROI diff + OCR + async translation + office skin) |
| **Peek Visual Flash** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>P</kbd> | Temporarily expand to full game visuals for branching clicks, auto-returning after 150ms |
| **Corner Teleport / Next Monitor** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>N</kbd> / <kbd>M</kbd> | Cycle screen corners clockwise or move proportionally across monitors |
| **Auto / Skip / Hide Game UI** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>A</kbd> / <kbd>S</kbd> / <kbd>H</kbd> | Dispatch per-game Tier 1 `PostMessage` engine action bindings |
| **Opacity Step (+10% / -10%)** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>+</kbd> / <kbd>-</kbd> | Adjust normal overlay opacity and persist to active game profile |
| **Cycle Disguise Skin** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>K</kbd> | Cycle across Terminal / IDE Comment / Minimal Reader / SpreadsheetLog skins |
| **Force OCR Rescan** | <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>O</kbd> | Prompt a fresh WGC static-window snapshot and rescan current dialogue ROI immediately |

> Switch between **Default Safe / Numpad (`Alt+Num`) / Function Keys (`Alt+F6~F12`)** presets or record custom chords with live conflict highlighting inside **Control Center → Hotkeys & Presets**.

---

## Architecture & Recovery Pipeline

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

---

## Benchmarks & Honesty Boundaries

| Metric | Measured (`v0.5.0` Packages / `M6 v0.6.0` Branch) | Spec Budget | Status |
|---|---|---|---|
| **Framework-Dependent Single-File PWS / CPU (`v0.5.0`)** | **`59.12 MB`** / **`0.51%`** (empty dir, shared `.NET 10`) | `45–75 MB` / `< 2%` | Within Budget |
| **Standard Release Folder Build PWS / CPU (`M6 v0.6.0`)** | **`69.92 MB`** / **`1.07%`** (`DirectComposition`, `98` frames / 0 errors, incl. dim/blur shader) | `45–75 MB` / `< 2%` | Within Budget |
| **Standalone Self-Contained Single-File PWS / CPU (`v0.5.0`)** | `127.81 MB` (empty dir, privately mapped `.NET 10`) / **`0.64%`** | Zero Prerequisites | Pass |
| **WinRT OCR Latency (50 Samples)** | Avg **`4.9 ms`** · P50 **`4 ms`** · P95 **`8 ms`** | P95 `< 150 ms` | Well Within Budget |
| **Live Commercial Engine Probe (`CatSystem2` / `CoreSystem2`, `144 DPI`)** | `ZBottom` sustained **`51.26 FPS`** (`206` frames / 0 errors); volume, dim/blur, static rescan & restore passed | Non-Destructive Real-Game Probe | Pass |
| **Layer 1 GPU Readbacks / 2.5s Static Hold Extra OCR** | `0` readbacks / `0` extra triggers | `0` / `0` | Pass |
| **Automated Build, Publish & Tests (`M6 v0.6.0`)** | Debug/Release/Single-File Publish **`0`** warnings · Core `99/99` · OCR/Trans `20/20` · Win32/E2E `69/69` | **`188/188`** | Pass |

> [!NOTE]
> **Scope Honesty**: The figures above combine self-owned `GhostGal.TestDummy` runs, isolated empty-directory single-file smoke runs, live Windows 11 WinRT OCR, and `M6` non-destructive live probes on a local `CatSystem2` (`CoreSystem2`) title plus a 100% static `#32770` dialog (see [docs/superpowers/m6/m6-verification-report.md](./docs/superpowers/m6/m6-verification-report.md), [docs/superpowers/m5/m5-verification-report.md](./docs/superpowers/m5/m5-verification-report.md), [docs/superpowers/m4/m4-verification-report.md](./docs/superpowers/m4/m4-verification-report.md), [docs/superpowers/m3/m3-verification-report.md](./docs/superpowers/m3/m3-verification-report.md), [docs/superpowers/m2/m2-verification-report.md](./docs/superpowers/m2/m2-verification-report.md), and [docs/superpowers/m1/m1-real-game-verification-report.md](./docs/superpowers/m1/m1-real-game-verification-report.md)). Steam-launched live `KirikiriZ` (`TVPMainWindow`) gameplay sessions, downloaded external ONNX model inference memory curves, live cloud/Ollama probes, 10-minute stability runs, physical Bluetooth/multi-endpoint audio reconnects, visual yellow-border inspection, and real OBS/meeting `WDA_EXCLUDEFROMCAPTURE` checks remain explicitly marked `NotExecuted`.

---

## Prerequisites & Build

- **OS**: Windows 10 Build `19041` (2004)+ / Windows 11 `x64` (WGC borderless API requires Build `20348+`; Mica backdrop requires Windows 11 `22621+` with graceful Win10 fallback).
- **End Users**: The [v0.5.0 standalone single-file `.exe`](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0) requires **no `.NET` installation**; the framework-dependent single-file `.exe` requires `.NET 10 LTS` Desktop Runtime (`x64`).
- **Source Build**: .NET SDK supporting `net10.0-windows10.0.26100.0`; Direct3D 11 (`FeatureLevel 11.0+`) GPU.

```powershell
dotnet build GhostGal.sln -c Debug
dotnet build GhostGal.sln -c Release
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug
dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug

# Package reproducible win-x64 standalone & framework-dependent single-file EXEs + SHA256SUMS.txt
powershell -ExecutionPolicy Bypass -File scripts/publish-release.ps1 -Version 0.5.0
```

---

## Roadmap

| Milestone | Status | Scope |
|---|---|---|
| **Phase 0 Spikes** | Completed & Archived (`spikes/`) | WGC stowing, Win32/WPF/D3D11 composition, cross-process crash recovery, WASAPI & multi-DPI input spikes |
| **M1: Core Visual Projection MVP** | **Merged to `main` (PR #1)** | Target discovery & attach, 3 stow strategies + crash recovery, WGC + D3D11 zero-readback projection, click-through/dodge/topmost/Boss Key/tray, system theme sync & Release calibration |
| **M2: Crop, Profiles & Ergonomics** | **Merged to `main` (PR #2)** | Zero-readback ROI crop editor, `FullVisual`/`CroppedStrip` per-mode geometry, GPU desaturation filter, Fluent Control Center, 3 hotkey presets + recorder & conflict highlighting, corner teleport / multi-monitor / edge snap, per-game profiles & 4 engine presets |
| **M3: Text Disguise OCR & Translation** | **Merged to `main` (PR #3)** | Isolated 8Hz ROI diff sampler, horizontal CJK WinRT & lazy ONNX PP-OCR, DPAPI-encrypted async translation (4 backends + 7-part context cache), Terminal/IDE/Minimal office disguise skins, Peek Visual flash-and-click with 150ms auto-return |
| **v0.3.0 Brand Identity & Single-File Release** | **Released ([v0.3.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.3.0), PR #4)** | Custom multi-DPI Prism Ghost Frame icons, 4-state tray icons, zero-idle GPU-cached Fluent aurora & micro-motion, embedded-HLSL standalone & framework-dependent single-file packages |
| **M4 (`v0.4.0`): Disguise Ergonomics & Hardening** | **Released ([v0.4.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.4.0), PR #5)** | Simultaneous Dual-ROI speaker + dialogue editor, virtualized 200-entry searchable/exportable `.txt` history drawer, custom disguise font size/line height/fake header & footer, DeepLX & custom reverse proxy support, DPAPI corrupt-file forensic backup, WinRT language tag badge, DXGI 4-bpp guard, 600ms advance fast-probe, full Fluent UI walkthrough polish, and 0-warning single-file publish |
| **M5 (`v0.5.0`): Translation Quality, Stealth & Workflow** | **Released ([v0.5.0](https://github.com/luoleyan/ghost-gal/releases/tag/v0.5.0), PR #6)** | Per-game Glossary + Custom System Prompt with collision-free cache hashing, one-click Connection Test & Primary→Fallback failover, independent manual retranslate lane, hover-only stealth header auto-hide & recycling-safe context menu, pure-C# Layer 2 OCR preprocessing, keyless profile JSON import/export, 3-state tray checkmarks, sanitized diagnostic bundle, Fluent `ComboBox`/`ContextMenu`/`ToolTip` styles, 3-layer GPU aurora & sliding tab indicator |
| **M6 (`v0.6.0`): Immersion, Persistent Cache & Quick Attach** | **Verified on branch ([M6 Report](./docs/superpowers/m6/m6-verification-report.md), ready for PR/release)** | Per-game WASAPI volume control with fail-closed `AudioVolume` crash recovery, zero-readback GPU dimming + aspect-compensated 9-tap Gaussian privacy blur, per-game 2,000-entry persistent LRU translation cache, smart picker pinning + read-only engine heuristics (incl. live-verified `CatSystem2`) + fail-closed Quick Reconnect, 4th `SpreadsheetLog` skin + WCAG speaker palette + skin cycle + `.md` export, static-scene WGC refresh + `ForceOcrRescan` + literal OCR noise filter, and 150%-DPI full visual/UX/perf walkthrough polish |

---

## FAQ

<details>
<summary><strong>Why is an Administrator game flagged as "UIPI Restricted"?</strong></summary>

Windows UIPI blocks standard-privilege processes from sending `PostMessage` or modifying window styles on elevated High-IL windows. Disable "Run as Administrator" on the game, or run GhostGal with matching privilege when trusted.

</details>

<details>
<summary><strong>What happens to my stowed game if GhostGal crashes or is killed in Task Manager?</strong></summary>

Every mutation is journaled write-ahead to `%LOCALAPPDATA%\GhostGal\active-session.json`. On next startup, GhostGal blocks new attaches and Quick Reconnect, surfacing a one-click safe recovery banner that verifies the 4-way process identity fingerprint before restoring window bounds, styles, taskbar tab, audio mute, and independent volume level.

</details>

---

## Security & Capability Boundaries

> [!WARNING]
> - **`WDA_EXCLUDEFROMCAPTURE`** is a best-effort Windows display affinity API and does not guarantee invisibility against every driver, capture card, or screen-sharing tool; under `KeepInPlace`, Boss Key does not hide the original game window.
> - **Zero-Injection is an engineering boundary, not an anti-cheat guarantee.** Do not target kernel anti-cheat protected processes.
> - See [SECURITY.md](./SECURITY.md) for disclosure policy, [CONTRIBUTING.md](./CONTRIBUTING.md) for contribution red lines, and [docs/AI_DEVELOPMENT.md](./docs/AI_DEVELOPMENT.md) for our AI-assisted development policy and vendor-risk advisory (including verified ecosystem/policy/privacy warnings regarding Anthropic / Claude lock-in).

---

## Credits & License

- Inspired by [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv).
- Licensed under the **MIT + No Capture License ([MITNC-1.1](./LICENSE), `LicenseRef-MITNC-1.1`)** ([the-shop/mitnc](https://github.com/the-shop/mitnc)). **`NC` means No Capture — not NonCommercial**: non-Excluded parties may freely use, modify, fork, redistribute, and sell the software, and independent users may send it to third-party AI services for ephemeral session inference under Section 2(d); all rights (including TDM under EU 2019/790 Art. 4(3)) are reserved against Controlled Groups imposing asymmetric research restrictions or VIP gating. Because it excludes a class of entities, `MITNC-1.1` is a **source-available license (not [OSI Open Source](https://opensource.org/osd))** and is incompatible with GPL/AGPL copyleft. Prior releases (`v0.3.0`–`v0.5.0`) remain under the `GPL-3.0` license shipped with them.
