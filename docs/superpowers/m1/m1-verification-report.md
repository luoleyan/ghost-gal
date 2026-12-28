# GhostGal M1 Core Visual Projection MVP — Verification & Release Calibration Report

- **Date (UTC)**: `2026-12-28`
- **Branch**: `feat/m1-core-mvp` (`GhostGal.sln`, decoupled from archived `spikes/`)
- **Environment (Sanitized)**: Windows 11 Build `26300` | `.NET 10.0.16` | `net10.0-windows10.0.26100.0` (`SupportedOSPlatformVersion=10.0.19041.0`) | 16 logical cores (X64) | `AMD Radeon RX 9070 XT` | 144 DPI (150% scale, `3840x2160`)
- **Scope Honesty Notice**: All metrics below were measured against self-owned `GhostGal.TestDummy`. Real Galgame compatibility, human visual yellow-border/WDA capture checks, and multi-monitor tests remain explicitly `NotExecuted` until interactive real-game testing.

---

## 1. Automated Build & Test Verification (Post-Review Fix Pass)

| Check | Command Scope | Result |
|---|---|---|
| Debug Build (`GhostGal.sln`, 7 projects) | `GhostGal.Core`, `GhostGal.Platform.Win32`, `GhostGal.Capture`, `GhostGal.App`, `GhostGal.Core.Tests`, `GhostGal.TestDummy`, `GhostGal.Platform.Win32.Tests` | **Pass** (`0 warnings`, `0 errors`) |
| Release Build (`GhostGal.sln`, 7 projects) | Same 7 projects (`-c Release`) | **Pass** (`0 warnings`, `0 errors`) |
| Pure Core Unit Tests (`GhostGal.Core.Tests`) | Geometry/Layout (incl. DIP→physical px & titlebar-aware `MapStageToWindowClient`), Recovery State Machine & Corrupt/Incomplete-JSON Fail-Closed Store, Hotkey Conflicts, Sanitizer, `CallbackPauseBarrier` (8-thread × 3000-pause), `DodgeAnimator`, `CursorDodgePolicy`, `TopmostGuard`, `OverlaySessionState`, `ProcessIntegrityPolicy`, `WarningAggregator` | **29 / 29 Pass** |
| Cross-Process Win32 / WASAPI / Capture / AppHost Tests (`GhostGal.Platform.Win32.Tests`) | 5 real `Process.Kill()` crash-recovery fault points + idempotent rerun, 4-way identity & fail-closed corrupt/incomplete JSON/`TaskbarTab`/`WS_EX_APPWINDOW`/`IsIconic` checks, WASAPI dual-process isolation & disappeared session, `PerMonitorV2` Tier 1 `PostMessage`, `RegisterHotKey` conflict handling, WGC + D3D11 (`DirectComposition` & `FlipDiscard`) resize/pause/resume/`TargetClosed`, end-to-end `NativeOverlayWindowHost` real OS click-through + Boss Key + dead-target mid-boss un-boss + journaled manual mute + 144 DPI chrome scaling + `TargetClosed` | **18 / 18 Pass** (`OrphanGhostGalProcesses=0`) |
| Static Red-Line Audit (`src/`) | Zero-injection (`SendInput`, `CreateRemoteThread`, `WriteProcessMemory`, `ReadProcessMemory`, `VirtualAllocEx`, `SetWindowsHookEx`, `GetAsyncKeyState`, `GWLP_HWNDPARENT`), Zero-readback (`ResourceUsage.Staging`, `CopyResource`, `Map`), Archived `spikes/` untouched | **Pass** (`0` violations, `SpikesTouched=0`) |

---

## 2. Release-Build Private Working Set & Steady CPU Calibration (`GhostGal.App.exe`, Release)

Measured live on `GhostGal.App.exe` (Release, post-review fix pass) attached to `GhostGal.TestDummy` via `ZBottomAndHideTaskbar` + `DirectComposition` (1s warm-up + 3s steady-state 15-sample window, zero staging readbacks):

| Metric | Measured Value (Release) | Spec Budget Target | Calibration Status |
|---|---|---|---|
| **Private Working Set** (`PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize`) | **`55.70 MB`** | `45–75 MB` | **Within Budget** |
| **Managed GC Heap** (`GC.GetTotalMemory(false)`) | **`3.39 MB`** | — | Healthy |
| **Total Working Set** (`Process.WorkingSet64`, includes shared OS/WPF/D3D11 DLLs) | `151.53 MB` | — | Informational |
| **Private Bytes** (`Process.PrivateMemorySize64`) | `96.77 MB` | — | Informational |
| **Steady Multi-Core CPU%** | **`1.07%`** | `< 2%` | **Within Budget** |
| **D3D11 Present / Errors** | `93` presents / `0` errors (`DirectComposition`) | `0` errors | **Pass** |
| **GPU→CPU Staging Readbacks (Code Boundary)** | `0` (`D3D11ProjectionRenderer` has 0 `Staging` textures / `CopyResource` / `Map`) | `0` | **Pass** |
| **Clean Detach & Journal Cleanup** | `JournalDeletedOnDetach = true` | `true` | **Pass** |

---

## 3. Independent Code Review & TDD Fix Pass Summary

- Whole-branch independent Pro review (`main..HEAD`, 64 files) confirmed zero-injection PASS, zero-readback PASS, sanitization/honesty PASS, and archived `spikes/` untouched.
- Resolved all **2 Critical** and **10 Important** findings in ONE RED→GREEN TDD fix pass:
  1. `AppLifecycleCoordinator.ExitBossHiddenAsync`: monotonic `_lifecycleEpoch` stale-await guard, `IsWindowValid` + `try/catch` dead-target clean detach, and guarded fire-and-forget callers.
  2. `TargetWindowInspector` + `ProcessIntegrityPolicy`: `OpenProcessToken(TOKEN_QUERY)` + `GetTokenInformation(TokenIntegrityLevel)` target-vs-self integrity RID check so UAC High-IL targets are flagged `IsElevatedOrInaccessible = true`.
  3. `NativeOverlayWindowHost` + `LayoutMath.ScaleDipToPhysicalPx`: DPI-scaled physical chrome bar height (`36 DIP -> 54px @ 144 DPI`), rescaled on `WM_DPICHANGED` and `SetClickThrough(false)`.
  4. `CoordinateMapper.MapStageToWindowClient` + `TargetWindowInspector.TryGetDwmFrameAndClientScreenRects`: maps unlocked stage clicks/wheels through WGC `LastSourceSize` and `DWMWA_EXTENDED_FRAME_BOUNDS` vs client screen rect (returns `null` on titlebar/borders).
  5. `TargetWindowStower.SetManualAudioMute`: journals Chrome manual mute toggles (`Intent -> Applied / Restored`) and refreshes mute UI after exiting `BossHidden`.
  6. `RecoveryJournalStore` + `TargetWindowStower.RestoreFromJournal`: validates required schema fields (`Identity`, `OriginalSnapshot`, `Stages`) and fails closed (`IdentityUnverifiable`, `JournalDeleted = false`) without throwing on corrupt or incomplete `{}` JSON.
  7. `AppLifecycleCoordinator.DetachAndRestore` + `App.xaml.cs`: `try/finally` recovery guarantee inside `DetachAndRestore` and off-dispatcher-thread journal-only recovery in `AppDomain.UnhandledException` / `ProcessExit`.
  8. `WgcCaptureSession`: process-cached MTA `RequestAccessAsync` with 1500ms bounded timeout off `_stateLock` (eliminating synchronous STA lock-held blocking).
  9. `TargetWindowInspector.TryCaptureSnapshot` + `TargetWindowStower.RestoreFromJournal`: preserves `rcNormalPosition` for `SW_SHOWMAXIMIZED` windows, skips `SetWindowPos` on `WasMinimized` iconic targets, and re-maximizes `SW_SHOWMAXIMIZED` targets on restore.
  10. `WarningAggregator` + `AppLifecycleCoordinator` + `TargetPickerWindow`: keyed warning aggregation (`stow`, `borderless`, `hotkey`, `wda`, `topmost`, `unboss`) so concurrent warnings never overwrite each other and `"topmost"` clears when resolved.
  11. `NativeOverlayWindowHost` constructor: `try/catch { Dispose(); throw; }` cleanup guard around HWND/WPF/renderer initialization.
  12. `WgcCaptureSession`: split `CallbacksExecutedAfterPause` (verified `0`) and diagnostic `CallbacksDroppedWhilePaused` counters.

---

## 4. Remaining Interactive / Real-Game Acceptance Gates (`NotExecuted`)

1. **Real Galgame Baseline (1–3 engines, 10-minute continuous M1 run)**: `NotExecuted` — requires user-selected real Galgame windows & safe dialogue scenes (also extend Release steady-state telemetry to 60s window with P95 CPU & single-core peak%).
2. **WGC Visual Yellow-Border Disappearance**: `NotExecuted` — requires human desktop visual inspection.
3. **`WDA_EXCLUDEFROMCAPTURE` Capture Exclusion**: `NotExecuted` — API status exposed in UI; actual exclusion under Snipping Tool / OBS / meeting share requires interactive desktop testing.
4. **Multi-Monitor Cross-DPI Layout**: `NotExecuted` — single-monitor workstation (`3840x2160` @ 144 DPI).
