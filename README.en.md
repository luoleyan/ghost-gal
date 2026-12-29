<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="./docs/assets/hero-dark.svg" />
  <source media="(prefers-color-scheme: light)" srcset="./docs/assets/hero-light.svg" />
  <img alt="GhostGal — Zero-Injection Floating Visual Projection Shell" src="./docs/assets/hero-dark.svg" width="100%" />
</picture>

<br />

[简体中文](./README.md) · **English**

[![License: GPL v3](https://img.shields.io/badge/License-GPL--3.0-2563EB.svg?style=flat-square)](./LICENSE)
[![.NET 10 LTS](https://img.shields.io/badge/.NET-10%20LTS-512BD4.svg?style=flat-square)](https://dotnet.microsoft.com/)
[![Platform: Windows 10/11 x64](https://img.shields.io/badge/Windows-10%2019041%2B%20%2F%2011%20x64-0284C7.svg?style=flat-square)](#prerequisites--build)
[![Private Working Set: 61.2 MB](https://img.shields.io/badge/Release%20PWS-61.2%20MB-059669.svg?style=flat-square)](#benchmarks--honesty-boundaries)
[![Steady CPU: 1.05%](https://img.shields.io/badge/Steady%20CPU-1.05%25-10B981.svg?style=flat-square)](#benchmarks--honesty-boundaries)
[![WinRT OCR P95: 8 ms](https://img.shields.io/badge/WinRT%20OCR%20P95-8%20ms-0EA5E9.svg?style=flat-square)](#benchmarks--honesty-boundaries)

<p>
  <a href="#30-second-quick-start">Quick Start</a> ·
  <a href="#key-features">Features</a> ·
  <a href="#architecture--recovery-pipeline">Architecture</a> ·
  <a href="#default-global-hotkeys">Hotkeys</a> ·
  <a href="#roadmap">Roadmap</a> ·
  <a href="#faq">FAQ</a> ·
  <a href="#security--capability-boundaries">Boundaries</a>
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
      <h3>🪟 Native Win32 Layered Host + System Theme Sync</h3>
      Plain Win32 <code>WS_EX_LAYERED</code> top-level host (strictly no <code>CS_OWNDC</code>, no WPF <code>AllowsTransparency</code>) with Windows Dark/Light theme &amp; accent sync, Windows 11 native rounded corners and Mica backdrop, and PerMonitorV2 DPI scaling.
    </td>
    <td width="50%" valign="top">
      <h3>⚡ WGC + D3D11 Zero-Readback Pipeline &amp; ROI Crop</h3>
      <code>DirectComposition</code> primary backend with automatic <code>FlipDiscard</code> fallback, live zero-readback <strong>ROI Crop Editor</strong> (<code>FullVisual</code> ↔ <code>CroppedStrip</code> per-mode bounds), and 2-ALU GPU desaturation filter. Calibrated Release Layer 1 footprint: <code>61.15 MB</code> Private Working Set and <code>1.05%</code> steady multi-core CPU.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🕵️ 8Hz Diff OCR, Async Translation &amp; 3 Office Disguise Skins</h3>
      Isolated <code>TextDisguise</code>-only 8Hz ROI diff + 200ms debounce, built-in Windows <strong>WinRT OCR</strong> (50-sample P95 <code>8 ms</code>) + lazy-loaded <strong>ONNX PP-OCR</strong> (auto-unloads after 60s idle), <code>OriginalOnly</code> / OpenAI-compatible / DeepL / Ollama async translation with DPAPI-encrypted keys &amp; 7-part context cache, and Terminal / IDE Comment / Minimal Reader skins.
    </td>
    <td width="50%" valign="top">
      <h3>👀 Peek Visual Flash-and-Click &amp; Full Boss Key Abort</h3>
      Press <kbd>Ctrl</kbd>+<kbd>Alt</kbd>+<kbd>P</kbd> in Text Disguise to expand to full game visuals and unlock click-through for branching choices, auto-returning after <code>150ms</code> on click; Boss Key immediately aborts Peek, stops ROI sampling, cancels in-flight translation, and drains WGC.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🛡️ Fail-Closed Write-Ahead Crash Recovery</h3>
      Defaults to <code>ZBottomAndHideTaskbar</code>. Every window, style, taskbar, and audio mutation follows atomic <code>Intent → Applied → Restored</code> journaling with 4-way process identity verification to prevent stale-HWND writes.
    </td>
    <td width="50%" valign="top">
      <h3>👻 Boss Key, Click-Through &amp; FPS Dodge Suppression</h3>
      Boss Key pauses/drains WGC callbacks before hiding and muting the target via WASAPI. Locked mode enables true OS click-through and 30Hz dodge while suppressing false dodges under hidden cursors or FPS <code>ClipCursor (&lt;=8×8)</code>.
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🎯 Titlebar-Aware Background Input Forwarding</h3>
      Tier 1 <code>PerMonitorV2</code> <code>PostMessage</code> click, advance, and wheel forwarding mapped through <code>DWMWA_EXTENDED_FRAME_BOUNDS</code> and live WGC frame dimensions so titlebars and borders never shift clicks.
    </td>
    <td width="50%" valign="top">
      <h3>🔐 UAC Integrity-Level UIPI Detection</h3>
      <code>TargetWindowInspector</code> queries <code>OpenProcessToken</code> + <code>TokenIntegrityLevel</code> to accurately badge High-IL elevated games before attach and prevent silent UIPI input drops.
    </td>
  </tr>
</table>

---

## 30-Second Quick Start

1. **Launch your Galgame** in **Windowed** or **Borderless Windowed** mode (exclusive fullscreen bypasses Windows DWM composition).
2. **Launch GhostGal**: Open `GhostGal.App`, search or double-click your game window in the picker (`ZBottomAndHideTaskbar` default, live filter, UIPI status badges).
3. **Lock Click-Through or Resize**: Drag the glass top bar to position/resize; click **穿透 / Lock** or press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>L</kbd> to collapse chrome and enable click-through + 30Hz dodge.
4. **Boss Key & Safe Restore**: Press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>B</kbd> anytime to hide and mute; press <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Shift</kbd> + <kbd>R</kbd> (or use the system tray icon) for immediate full restoration.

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

> Switch between **Default Safe / Numpad (`Alt+Num`) / Function Keys (`Alt+F6~F12`)** presets or record custom chords with live conflict highlighting inside **Control Center → Hotkeys & Presets**.

---

## Architecture & Recovery Pipeline

```mermaid
flowchart LR
    Game["Native Galgame Window"] -->|"WGC GPU Texture (0 Readback)"| WGC["WgcCaptureSession\n(CallbackPauseBarrier)"]
    WGC -->|"ID3D11Texture2D"| D3D["D3D11ProjectionRenderer\n(DirectComposition / FlipDiscard)"]
    D3D --> Stage["Child Win32 Stage HWND"]
    Chrome["Child WPF HwndSource\n(DPI-Scaled Fluent Chrome)"] --> Host["NativeOverlayWindowHost\n(WS_EX_LAYERED, No CS_OWNDC)"]
    Stage --> Host

    Coord["AppLifecycleCoordinator"] -->|"Intent → Applied → Restored"| Journal[("active-session.json\nAtomic Journal")]
    Coord -->|"ZBottom / Taskbar / WASAPI"| Stower["TargetWindowStower"]
    Coord -->|"PerMonitorV2 PostMessage"| Input["InputForwarder (Tier 1)"]
    Stower -.->|"4-Way Identity Fail-Closed"| Game
    Input -.->|"No Focus Steal"| Game
```

---

## Benchmarks & Honesty Boundaries

| Metric | Measured Release (`GhostGal.App.exe`) | Spec Budget | Status |
|---|---|---|---|
| **Layer 1 Private Working Set** (`PROCESS_MEMORY_COUNTERS_EX2`) | **`61.15 MB`** (0 MB lazy ONNX overhead) | `45–75 MB` | Within Budget |
| **Layer 1 Managed GC Heap** | **`4.31 MB`** | — | Healthy |
| **Layer 1 Steady Multi-Core CPU%** | **`1.05%`** | `< 2%` | Within Budget |
| **WinRT OCR Latency (50 Samples)** | Avg **`4.9 ms`** · P50 **`4 ms`** · P95 **`8 ms`** | P95 `< 150 ms` | Well Within Budget |
| **Layer 1 GPU Readbacks / 2.5s Static Hold Extra OCR** | `0` readbacks / `0` extra triggers | `0` / `0` | Pass |
| **Automated Build & Tests** | Debug & Release `0` warnings · Core `62/62` · OCR/Trans `9/9` · Win32/E2E `33/33` | `104/104` | Pass |

> [!NOTE]
> **Scope Honesty**: The latest M3 calibration above was measured against self-owned `GhostGal.TestDummy` and live Windows 11 WinRT OCR (see [docs/superpowers/m3/m3-verification-report.md](./docs/superpowers/m3/m3-verification-report.md), [docs/superpowers/m2/m2-verification-report.md](./docs/superpowers/m2/m2-verification-report.md), and [docs/superpowers/m1/m1-real-game-verification-report.md](./docs/superpowers/m1/m1-real-game-verification-report.md)). Stylized commercial Galgame raw OCR accuracy, downloaded external ONNX model inference memory curves, live paid cloud translation API calls, 10-minute stability runs, visual yellow-border inspection, `WDA_EXCLUDEFROMCAPTURE` testing, and physical multi-monitor checks remain explicitly marked `NotExecuted`.

---

## Prerequisites & Build

- **OS**: Windows 10 Build `19041` (2004)+ / Windows 11 `x64` (WGC borderless API requires Build `20348+`; Mica backdrop requires Windows 11 `22621+` with graceful Win10 fallback).
- **Runtime / SDK**: `.NET 10 LTS` Desktop Runtime and SDK supporting `net10.0-windows10.0.26100.0`.
- **GPU**: Direct3D 11 (`FeatureLevel 11.0+`).

```powershell
dotnet build GhostGal.sln -c Debug
dotnet build GhostGal.sln -c Release
dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug
dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug
dotnet run --project src/GhostGal.App/GhostGal.App.csproj -c Release
```

---

## Roadmap

| Milestone | Status | Scope |
|---|---|---|
| **Phase 0 Spikes** | Completed & Archived (`spikes/`) | WGC stowing, Win32/WPF/D3D11 composition, cross-process crash recovery, WASAPI & multi-DPI input spikes |
| **M1: Core Visual Projection MVP** | **Merged to `main`** | Target discovery & attach, 3 stow strategies + crash recovery, WGC + D3D11 zero-readback projection, click-through/dodge/topmost/Boss Key/tray, system theme sync & Release calibration |
| **M2: Crop, Profiles & Ergonomics** | **Merged to `main`** | Zero-readback ROI crop editor, `FullVisual`/`CroppedStrip` per-mode geometry, GPU desaturation filter, Fluent Control Center, 3 hotkey presets + recorder & conflict highlighting, corner teleport / multi-monitor / edge snap, per-game profiles & 4 engine presets |
| **M3: Text Disguise OCR & Translation** | **Completed (`feat/m3-ocr-translate-disguise`)** | Isolated 8Hz ROI diff sampler, horizontal CJK WinRT & lazy ONNX PP-OCR, DPAPI-encrypted async translation (4 backends + 7-part context cache), Terminal/IDE/Minimal office disguise skins, Peek Visual flash-and-click with 150ms auto-return |

---

## FAQ

<details>
<summary><strong>Why is an Administrator game flagged as "UIPI Restricted"?</strong></summary>

Windows UIPI blocks standard-privilege processes from sending `PostMessage` or modifying window styles on elevated High-IL windows. Disable "Run as Administrator" on the game, or run GhostGal with matching privilege when trusted.

</details>

<details>
<summary><strong>What happens to my stowed game if GhostGal crashes or is killed in Task Manager?</strong></summary>

Every mutation is journaled write-ahead to `%LOCALAPPDATA%\GhostGal\active-session.json`. On next startup, GhostGal blocks new attaches and surfaces a one-click safe recovery banner that verifies the 4-way process identity fingerprint before restoring window bounds, styles, taskbar tab, and audio mute state.

</details>

---

## Security & Capability Boundaries

> [!WARNING]
> - **`WDA_EXCLUDEFROMCAPTURE`** is a best-effort Windows display affinity API and does not guarantee invisibility against every driver, capture card, or screen-sharing tool; under `KeepInPlace`, Boss Key does not hide the original game window.
> - **Zero-Injection is an engineering boundary, not an anti-cheat guarantee.** Do not target kernel anti-cheat protected processes.
> - See [SECURITY.md](./SECURITY.md) for disclosure policy and [CONTRIBUTING.md](./CONTRIBUTING.md) for contribution red lines.

---

## Credits & License

- Inspired by [`SeasyecN/ghost-tv`](https://github.com/SeasyecN/ghost-tv).
- Licensed under the **GNU General Public License v3.0 (GPL-3.0)** — see [LICENSE](./LICENSE).
