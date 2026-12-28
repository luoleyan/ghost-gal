# GhostGal M1 Core Visual Projection MVP — Verification & Release Calibration Report

- **Date (UTC)**: `2026-12-28`
- **Branch**: `feat/m1-core-mvp` (`GhostGal.sln`, decoupled from archived `spikes/`)
- **Environment (Sanitized)**: Windows 11 Build `26300` | `.NET 10.0.16` | `net10.0-windows10.0.26100.0` (`SupportedOSPlatformVersion=10.0.19041.0`) | 16 logical cores (X64) | `AMD Radeon RX 9070 XT` | 144 DPI (150% scale, `3840x2160`)
- **Scope Honesty Notice**: All metrics below were measured against self-owned `GhostGal.TestDummy`. Real Galgame compatibility, human visual yellow-border/WDA capture checks, and multi-monitor tests remain explicitly `NotExecuted` until interactive real-game testing.

---

## 1. Automated Build & Test Verification

| Check | Command Scope | Result |
|---|---|---|
| Debug Build (`GhostGal.sln`, 7 projects) | `GhostGal.Core`, `GhostGal.Platform.Win32`, `GhostGal.Capture`, `GhostGal.App`, `GhostGal.Core.Tests`, `GhostGal.TestDummy`, `GhostGal.Platform.Win32.Tests` | **Pass** (`0 warnings`, `0 errors`) |
| Release Build (`GhostGal.sln`, 7 projects) | Same 7 projects (`-c Release`) | **Pass** (`0 warnings`, `0 errors`) |
| Pure Core Unit Tests (`GhostGal.Core.Tests`) | Geometry/Layout, Recovery State Machine & Corrupt-JSON Store, Hotkey Conflicts, Sanitizer, `CallbackPauseBarrier` (8-thread × 3000-pause), `DodgeAnimator`, `CursorDodgePolicy`, `TopmostGuard`, `OverlaySessionState` | **26 / 26 Pass** |
| Cross-Process Win32 / WASAPI / Capture / AppHost Tests (`GhostGal.Platform.Win32.Tests`) | 5 real `Process.Kill()` crash-recovery fault points + idempotent rerun, 4-way identity & fail-closed `TaskbarTab`/`WS_EX_APPWINDOW`/`IsIconic` checks, WASAPI dual-process isolation & disappeared session, `PerMonitorV2` Tier 1 `PostMessage`, `RegisterHotKey` conflict handling, WGC + D3D11 (`DirectComposition` & `FlipDiscard`) resize/pause/resume/`TargetClosed`, end-to-end `NativeOverlayWindowHost` real OS click-through + Boss Key + `TargetClosed` | **16 / 16 Pass** (`OrphanGhostGalProcesses=0`) |

---

## 2. Release-Build Private Working Set & Steady CPU Calibration (`GhostGal.App.exe`, Release)

Measured live on `GhostGal.App.exe` (Release) attached to `GhostGal.TestDummy` via `ZBottomAndHideTaskbar` + `DirectComposition` (1s warm-up + 3s steady-state 15-sample window, zero staging readbacks):

| Metric | Measured Value (Release) | Spec Budget Target | Calibration Status |
|---|---|---|---|
| **Private Working Set** (`PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`) | **`64.65 MB`** | `45–75 MB` | **Within Budget** |
| **Managed GC Heap** (`GC.GetTotalMemory(false)`) | **`3.32 MB`** | — | Healthy |
| **Total Working Set** (`Process.WorkingSet64`, includes shared OS/WPF/D3D11 DLLs) | `174.38 MB` | — | Informational |
| **Private Bytes** (`Process.PrivateMemorySize64`) | `105.68 MB` | — | Informational |
| **Steady Multi-Core CPU%** | **`0.48%`** | `< 2%` | **Within Budget** |
| **D3D11 Present / Errors** | `92` presents / `0` errors (`DirectComposition`) | `0` errors | **Pass** |
| **GPU→CPU Staging Readbacks (Code Boundary)** | `0` (`D3D11ProjectionRenderer` has 0 `Staging` textures / `CopyResource` / `Map`) | `0` | **Pass** |
| **Clean Detach & Journal Cleanup** | `JournalDeletedOnDetach = true` | `true` | **Pass** |

---

## 3. Remaining Interactive / Real-Game Acceptance Gates (`NotExecuted`)

1. **Real Galgame Baseline (1–3 engines, 10-minute continuous M1 run)**: `NotExecuted` — requires user-selected real Galgame windows & safe dialogue scenes.
2. **WGC Visual Yellow-Border Disappearance**: `NotExecuted` — requires human desktop visual inspection.
3. **`WDA_EXCLUDEFROMCAPTURE` Capture Exclusion**: `NotExecuted` — API status exposed in UI; actual exclusion under Snipping Tool / OBS / meeting share requires interactive desktop testing.
4. **Multi-Monitor Cross-DPI Layout**: `NotExecuted` — single-monitor workstation (`3840x2160` @ 144 DPI).
