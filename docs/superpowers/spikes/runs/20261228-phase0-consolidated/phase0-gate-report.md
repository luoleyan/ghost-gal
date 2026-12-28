# GhostGal Phase 0 Gate Report — Batch `20261228-phase0-consolidated`

> **Generated (UTC)**: `2026-12-28T09:45:24.0392265+00:00`
> **Batch Isolation**: Strictly aggregated ONLY from JSON artifacts inside `docs/superpowers/spikes/runs/20261228-phase0-consolidated/`.
> **Scope Notice**: Dummy simulation validation proves Windows mechanisms only and **does NOT substitute for real Galgame validation**. Passing on 1 real game does **NOT** imply all games on that engine are supported.

## 1. Verified Technical Baseline & Sanitized Environment
- **Compile TFM / Supported OS**: `net10.0-windows10.0.26100.0` / `SupportedOSPlatformVersion=10.0.19041.0` (.NET 10 LTS)
- **Locked NuGet Packages (Verified Build)**: `Microsoft.Windows.SDK.NET.Ref 10.0.26100.87`, `Microsoft.Windows.CsWin32 0.3.382`, `Vortice.Direct3D11 / DXGI / D3DCompiler 3.9.0`, `xunit 2.9.3`, `xunit.runner.visualstudio 2.8.2`, `Microsoft.NET.Test.Sdk 17.12.0`
- **OS / Runtime**: `Microsoft Windows NT 10.0.26300.0` (Build `26300`) | `.NET 10.0.16`
- **Hardware**: CPU `16 logical cores (X64)` | GPU `AMD Radeon RX 9070 XT`
- **Display & DPI**: `1` monitor(s), Primary Window DPI `144` (`150%`), Process Awareness `PerMonitorV2`
  - `DISPLAY1`: `3840x2160` (Primary=`True`, DPI=`144`)

## 2. Batch Verdict Summary
| Check | TargetKind | Variant / Mode | Verdict | Key Empirical Highlights |
|---|---|---|---|---|
| Spike 1 (WGC + Stow + Boss Key) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | Borderless API=`True`, Access=`Allowed`, Prop=`True` | **Degraded** | Baseline_InPlace(FormalZeroReadback): 86f / maxNoFrame=119ms; OffscreenFar(-24000,-24000)(FormalZeroReadback): 1f / maxNoFrame=4001ms; Offscreen1PxEdge(2559,1439)(FormalZeroReadback): 1f / maxNoFrame=4006ms; ZBottomAndHideTaskbar(FormalZeroReadback): 87f / maxNoFrame=57ms; ZBottomAndHideTaskbar(DiagnosticContentSampling): 66f / maxNoFrame=57ms |
| Spike 2 (WPF Layered + D3D11) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | `NativeWin32+WpfChild+DirectComposition` | **Pass** | 50x ramp (`Presents=241`, `Err=0`), Readback=`0` (selfTest=`True`), ClickThrough=`3/3`, DiagBlack=`0/10`, WS=`141.48MB`, CPU=`0.09%` |
| Spike 2 (WPF Layered + D3D11) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | `NativeWin32+WpfChild+FlipDiscard` | **Pass** | 50x ramp (`Presents=247`, `Err=0`), Readback=`0` (selfTest=`True`), ClickThrough=`3/3`, DiagBlack=`0/10`, WS=`151.93MB`, CPU=`0.49%` |
| Spike 3 (Multi-DPI Input + Tier 2) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | OverlayDPI=`144` / TargetDPI=`144` | **Pass** | Tier1 Keys=`20/20`, Clicks=`10/10` (maxErr=`0px`), Wheel=`5/5`, FgChanged=`False`, Tier2FailedLeak=`0` |
| Real Galgame Baseline (2–3 engines, 5-min continuous) | `RealGame` | Pending user target selection | **NotExecuted** | Awaiting user-confirmed real Galgame targets & safe repeatable scenes. |
| WGC Visual Yellow-Border Disappearance | Desktop Visual | Human inspection | **NotExecuted** | API/Access/Property succeeded, but visual absence must be confirmed by human eyes. |
| WDA_EXCLUDEFROMCAPTURE Capture Verification | Snipping Tool / OBS / Meeting | Manual share test | **NotExecuted** | API return checked; real capture/meeting exclusion requires interactive verification. |
| Single-Frame GPU Inspection (RenderDoc/PIX) | Self-owned Dummy only | Optional graphics capture | **NotExecuted** | Strictly prohibited on real games or anti-cheat protected processes. |
| Multi-Monitor Cross-DPI Layout | Display Rig | MonitorCount=`1` | **NotExecuted** | Single-monitor machine (`3840x2160`); multi-monitor requires 2+ displays. |

## 3. Three-Bucket GPU->CPU Readback Evidence (Spike 2)
### Render Mode: `NativeWin32+WpfChild+DirectComposition`
1. **Code Boundary**: **Pass** — NativeLayeredOverlayHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.
2. **Runtime Counter**: **Pass** — `StagingReadbackCount=0`, `TrackerSelfTestVerified=True`
3. **Single-Frame Graphics Tooling**: **NotExecuted** — NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).

### Render Mode: `NativeWin32+WpfChild+FlipDiscard`
1. **Code Boundary**: **Pass** — NativeLayeredOverlayHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.
2. **Runtime Counter**: **Pass** — `StagingReadbackCount=0`, `TrackerSelfTestVerified=True`
3. **Single-Frame Graphics Tooling**: **NotExecuted** — NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).

## 3b. Empirical Architecture Findings & Budget Calibration
1. **Top-Level Host Pivot (Spike 2)**: Standard WPF `<Window AllowsTransparency="False">` rejects `WS_EX_LAYERED` on `SetWindowLongPtr` (`SetLayeredWindowAttributes` fails with Win32 error 87), breaking both opacity dodge and OS click-through. Using a **plain Win32 `WS_EX_LAYERED` top-level HWND hosting a child WPF `HwndSource` (chrome/text skins) + child D3D11 SwapChain (`DirectComposition` preferred, `0.09%` CPU / `141.5 MB` Debug WS; `FlipDiscard` also passed)** resolves both cleanly while preserving full WPF UI productivity.
2. **Stowing Frame Continuity (Spike 1)**: On Win11 Build 26300 DWM, moving a GDI/WinForms window to `OffscreenFar(-24000,-24000)` or `Offscreen1PxEdge(2559,1439)` freezes capture to 1 frame; `ZBottomAndHideTaskbar` maintained continuous ~21.4 FPS with 17/17 distinct non-black diagnostic frames and 14–15ms Boss Key resume (`SW_HIDE` & `SW_MINIMIZE`). Real Direct3D/OpenGL Galgames must still be measured individually in real-game Spike 1.
3. **High-DPI `PostMessage` Scaling (Task 2 / Spike 3)**: On 150% DPI (144 DPI), non-`PerMonitorV2` callers had `WM_LBUTTONDOWN` coordinates scaled 1.5x by Windows; wrapping `PostMessage` with `SetThreadDpiAwarenessContext(PER_MONITOR_AWARE_V2)` eliminated coordinate drift to `0px`.
4. **Memory Budget Calibration**: Debug-build Working Set for `.NET 10 + WPF + D3D11 + WinRT WGC` measured `~141–152 MB` (exceeding the initial `45–75 MB` pre-test estimate); M1 memory budget should be calibrated against Release-build measurements before M1 freeze.
5. **WASAPI & Shell COM Boundaries**: `ITaskbarList` requires STA COM dispatch; Windows Volume Mixer persists mute policy per executable path for default `Guid.Empty` sessions (different games have distinct `.exe` paths; multi-session/non-default output devices remain outside Phase 0 scope).

## 4. Phase 0 Gate Thresholds (Pending Real-Game Empirical Review)
| Gate Item | Current Empirical Evidence (Dummy Batch) | Final Pass / Degrade / Block Threshold | Status |
|---|---|---|---|
| Spike 1: Max Single Frame Stall (5-min real game) | Recorded on Dummy; `OffscreenFar(-24000,-24000)` froze GDI/WinForms while `ZBottom` & `1Px` results logged above | **Pending Phase 0 real-game review (set before M1 freeze)** | `NotExecuted` (RealGame) |
| Spike 2: 50x 30Hz Alpha Ramp + Click-Through + 0 Readback | Automated Dummy pass recorded (`FlipDiscard` / `DirectComposition`) | 0 black/blank frames, 100% underlying click receipt, 0 staging readbacks | Dummy `Pass` / RealGame `NotExecuted` |
| Spike 3: Tier 1 Real-Game Advance & Branch Click Hit Rate | Dummy `20/20` keys, `10/10` clicks (`<=1px`), `5/5` wheel, `0` focus steal | **Pending Phase 0 real-game review (set before M1 freeze)** | `NotExecuted` (RealGame) |
| Spike 3: Experimental Tier 2 Keyboard SendInput | Forced activation failure: `0` leaked keys | Live real-game test requires explicit user approval | `NotExecuted` (Live) |

## 5. Items Requiring Explicit User Confirmation Next
1. **Real Galgame Targets (2–3 engines preferred; 1 exploratory acceptable with noted coverage gap)**: Please confirm process/window and safe repeatable dialogue scene before running Spike 1 (5 min) and Spike 3 (safe single-step).
2. **Human Visual Checks**: Confirm whether WGC yellow border is visually absent and whether `WDA_EXCLUDEFROMCAPTURE` hides the Spike 2 overlay in Snipping Tool / OBS / meeting share.
3. **Experimental Tier 2 Live Test**: Remains OFF unless you explicitly opt in on a specific non-anti-cheat target.
4. **M1 Freeze & Git Authorization**: M1 baseline freeze, M1 plan authoring, and any `git init`/`commit` remain paused until you sign off Phase 0 real-game results.
