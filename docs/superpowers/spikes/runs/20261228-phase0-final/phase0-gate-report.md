# GhostGal Phase 0 Gate Report — Batch `20261228-phase0-final`

> **Generated (UTC)**: `2026-12-28T10:05:08.8568703+00:00`
> **Batch Isolation**: Strictly aggregated ONLY from JSON artifacts inside `docs/superpowers/spikes/runs/20261228-phase0-final/`.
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
| Spike 1 (WGC + Stow + Boss Key) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | Borderless API=`True`, Access=`Allowed`, Prop=`True` | **Degraded** | Baseline_InPlace(FormalZeroReadback): 87f / 21.17fps / maxNoFrame=100ms; OffscreenFar(-24000,-24000)(FormalZeroReadback): 1f / 0.25fps / maxNoFrame=4000ms; Offscreen1PxEdge(2559,1439)(FormalZeroReadback): 1f / 0.25fps / maxNoFrame=4004ms; ZBottomAndHideTaskbar(FormalZeroReadback): 86f / 21.37fps / maxNoFrame=58ms; ZBottomAndHideTaskbar(DiagnosticContentSampling): 65f / 21.54fps / maxNoFrame=57ms |
| Spike 2 (WPF Layered + D3D11) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | `NativeWin32+WpfChild+DirectComposition` | **Pass** | 50x ramp (`Presents=242`, `Err=0`), Readback=`0` (selfTest=`True`), ClickThrough=`3/3`, DiagBlack=`0/10`, WS=`140.18MB`, CPU=`0.49%` |
| Spike 2 (WPF Layered + D3D11) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | `NativeWin32+WpfChild+FlipDiscard` | **Pass** | 50x ramp (`Presents=242`, `Err=0`), Readback=`0` (selfTest=`True`), ClickThrough=`3/3`, DiagBlack=`0/10`, WS=`141.16MB`, CPU=`0.72%` |
| Spike 3 (Multi-DPI Input + Tier 2) | `Dummy` (`GhostGal.SpikeTargetDummy.exe`) | OverlayDPI=`144` / TargetDPI=`144` | **Pass** | Tier1 Keys=`20/20`, Clicks=`10/10` (maxErr=`0px`, <=1.5px Euclidean), Wheel=`5/5`, FgChanged=`False`, Tier2FailedLeak=`0` |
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

## 3b. Empirical Architecture Findings & Budget Calibration (Computed Strictly From This Batch)
1. **Top-Level Host Pivot (Spike 2)**: Standard WPF `<Window AllowsTransparency="False">` rejects `WS_EX_LAYERED` on `SetWindowLongPtr` (Win32 error 87), breaking alpha dodge and click-through. This batch verified the native `WS_EX_LAYERED` top-level + child WPF `HwndSource` + child D3D11 SwapChain architecture: `NativeWin32+WpfChild+DirectComposition`=Pass (CPU `0.49%`, Debug Total Working Set `140.18 MB`, ClickThrough `3/3`, DiagBlack `0/10`); `NativeWin32+WpfChild+FlipDiscard`=Pass (CPU `0.72%`, Debug Total Working Set `141.16 MB`, ClickThrough `3/3`, DiagBlack `0/10`).
2. **Stowing Frame Continuity (Spike 1, `Dummy`)**: `Baseline_InPlace`=87f / 21.17 FPS / maxNoFrame=100ms; `OffscreenFar(-24000,-24000)`=1f / 0.25 FPS / maxNoFrame=4000ms; `Offscreen1PxEdge(2559,1439)`=1f / 0.25 FPS / maxNoFrame=4004ms; `ZBottomAndHideTaskbar`=86f / 21.37 FPS / maxNoFrame=58ms; diagnostic content check: `18/18` distinct non-black diagnostic frames (`0` black, `0` dup); Boss Key resume: SW_HIDE=17ms (afterPause=0), SW_MINIMIZE=18ms (afterPause=0). Real Direct3D/OpenGL Galgames must still be measured individually.
3. **High-DPI `PostMessage` Scaling (Spike 3, `Dummy`)**: At OverlayDPI=`144` / TargetDPI=`144`, `PerMonitorV2`-wrapped `PostMessage` achieved Keys=`20/20`, Clicks=`10/10` (maxErr=`0px`, `<= 1.5px` Euclidean tolerance), Wheel=`5/5`, FocusChanged=`False`.
4. **Memory Budget Calibration**: Debug-build Total Working Set (`Process.WorkingSet64`) in this batch measured `140.18–141.16 MB`; M1 memory budget should be calibrated against Release-build Private Working Set measurements before M1 freeze.
5. **WASAPI & Shell COM Boundaries**: `ITaskbarList` requires STA COM dispatch; Windows Volume Mixer persists mute policy per executable path for default `Guid.Empty` sessions (multi-session/non-default output devices remain outside Phase 0 scope).

## 4. Phase 0 Gate Thresholds (Pending Real-Game Empirical Review)
| Gate Item | Current Empirical Evidence (This Batch Only) | Final Pass / Degrade / Block Threshold | Status |
|---|---|---|---|
| Spike 1: Max Single Frame Stall (5-min real game) | Baseline_InPlace: 87f / 21.17fps / maxNoFrame=100ms; OffscreenFar(-24000,-24000): 1f / 0.25fps / maxNoFrame=4000ms; Offscreen1PxEdge(2559,1439): 1f / 0.25fps / maxNoFrame=4004ms; ZBottomAndHideTaskbar: 86f / 21.37fps / maxNoFrame=58ms | **Pending Phase 0 real-game review (set before M1 freeze)** | Dummy `Degraded` / RealGame `NotExecuted` |
| Spike 2: 50x 30Hz Alpha Ramp + Click-Through + 0 Readback | NativeWin32+WpfChild+DirectComposition: Pass (readback=0, clicks=3/3, black=0/10); NativeWin32+WpfChild+FlipDiscard: Pass (readback=0, clicks=3/3, black=0/10) | 0 black/blank frames, 100% underlying click receipt, 0 staging readbacks | Dummy `Pass` / RealGame `NotExecuted` |
| Spike 3: Tier 1 Real-Game Advance & Branch Click Hit Rate | Dummy `20/20` keys, `10/10` clicks (maxErr=`0px`, <=1.5px Euclidean), `5/5` wheel, FgChanged=`False` | **Pending Phase 0 real-game review (set before M1 freeze)** | Dummy `Pass` / RealGame `NotExecuted` |
| Spike 3: Experimental Tier 2 Keyboard SendInput | Forced activation failure: `0` leaked keys (LiveExecuted=`False`) | Live real-game test requires explicit user approval | `NotExecuted` (Live) |

## 5. Items Requiring Explicit User Confirmation Next
1. **Real Galgame Targets (2–3 engines preferred; 1 exploratory acceptable with noted coverage gap)**: Please confirm process/window and safe repeatable dialogue scene before running Spike 1 (5 min) and Spike 3 (safe single-step).
2. **Human Visual Checks**: Confirm whether WGC yellow border is visually absent and whether `WDA_EXCLUDEFROMCAPTURE` hides the Spike 2 overlay in Snipping Tool / OBS / meeting share.
3. **Experimental Tier 2 Live Test**: Remains OFF unless you explicitly opt in on a specific non-anti-cheat target.
4. **M1 Freeze & Git Authorization**: M1 baseline freeze, M1 plan authoring, and any `git init`/`commit` remain paused until you sign off Phase 0 real-game results.
