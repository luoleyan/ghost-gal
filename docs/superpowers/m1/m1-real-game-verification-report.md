# GhostGal M1 Real-Galgame Verification Report (Non-Destructive Telemetry)

- **Date (UTC)**: `2026-12-29`
- **Branch**: `main` (post-M1 + Fluent UI + real-game DPI/placement fixes)
- **Environment (Sanitized)**: Windows 11 Build `26300` | `.NET 10.0.16` | 16 logical cores (X64) | `AMD Radeon RX 9070 XT` | `3840×2160` @ `144 DPI` (150% scale, single monitor)
- **Safety Boundary Observed**: Strictly non-destructive probes only — **zero** blind clicks/keypresses on menus or save slots, **zero** forced termination (`Process.Kill()`), full `OriginalSnapshot` restoration verified after every probe, all local paths sanitized.

---

## 1. Tested Commercial Galgame Samples & Engine Coverage

| Sample | Distribution | Executable (Sanitized) | Engine / DrawDevice | Window Class & State |
|---|---|---|---|---|
| **Sample A** | Local Standalone (硬盘版) | `<LOCAL_GAME>\nekopara_extra.exe` (`NEKOPARA Extra`) | KirikiriZ + `drawdeviceD3DZ.dll` + E-mote Live2D (`emotedriver.dll`, `wheel="message"`) | `TVPMainWindow` · Standard IL (no UIPI) · Maximized (`ShowCmd=3`), `3840×2160` |
| **Sample B** | Steam (`AppID 2536840`) | `<STEAM_LIB>\GINKA\GINKA.exe` (`GINKA`) | KirikiriZ + `SteamDrawDevice.dll` + `krkrsteam.dll` (`wheel="message"`) | `TVPMainWindow` · Standard IL (no UIPI) · Maximized (`ShowCmd=3`), `3840×2160` (`TitlebarOffsetY=30`) |

> **Engine Coverage Honesty Notice**: Both samples belong to the **KirikiriZ (`.xp3`)** family (covering two distinct draw devices: `drawdeviceD3DZ` + E-mote vs `SteamDrawDevice` + Steam Overlay). Non-Kirikiri engines (e.g., Unity, Ren'Py, Artemis, BGI/Siglus) remain untested and are not implied to be verified by these two runs.

---

## 2. Live Non-Destructive Probe & Release Calibration Results

| Metric | `NEKOPARA Extra` (`drawdeviceD3DZ` + E-mote) | `GINKA` (Steam `SteamDrawDevice`) | Gate / Verdict |
|---|---|---|---|
| **Candidate Discovery & UIPI Check** | Discovered, `IsElevated=false`, `144 DPI` | Discovered, `IsElevated=false`, `144 DPI` | **Pass** |
| **Physical Frame vs Client & Native DPI Mapping** | `DwmFrame=3840×2160`, `Client=3840×2160`, `TargetNativeClient=3840×2160` (`TitlebarOffsetY=0`) | `DwmFrame=3840×2160`, `Client=3840×2130`, `TargetNativeClient=3840×2130` (`TitlebarOffsetY=30`) | **Pass** (fixed live) |
| **`ZBottomAndHideTaskbar` Stow Stages** | `TaskbarTab=Applied`, `AltTabExStyle=Applied`, `WindowBounds=Applied` | `TaskbarTab=Applied`, `AltTabExStyle=Applied`, `WindowBounds=Applied` | **Pass** (0 degradations) |
| **`ZBottom` 5s Live Capture (`DirectComposition`)** | First frame `60 ms` · **`265` frames (`52.74 FPS`)** · `0` errors · `MaxGap=114 ms` | First frame `58 ms` · **`269` frames (`53.20 FPS`)** · `0` errors · `MaxGap=64 ms` | **Pass** |
| **Boss Key Pause / Hide / WASAPI Mute / Un-boss** | `CallbacksExecutedAfterPause=0` · Hidden=`true` · Muted `true → false` · Un-boss **`71 ms`** · `106` frames in 2s post-unboss | `CallbacksExecutedAfterPause=0` · Hidden=`true` · Muted `true → false` · Un-boss **`42 ms`** · `107` frames in 2s post-unboss | **Pass** |
| **`OffscreenAndHideTaskbar` 4s Control Probe** | **Froze at `1` frame (`0.25 FPS`)** | **Froze at `1` frame (`0.25 FPS`)** | **Empirical Proof**: `ZBottom` default validated |
| **Post-Probe Exact Snapshot Restore** | `JournalDeleted=true` · **`SnapshotRestoredIdentically=true`** (`266,213,1302×776`) | `JournalDeleted=true` · **`SnapshotRestoredIdentically=true`** (`190,190,1302×806`) | **Pass** (fixed live) |
| **Release `GhostGal.App.exe` Private Working Set** | **`56.92 MB`** (Managed GC `4.02 MB`, Total WS `154.81 MB`) | **`57.17 MB`** (Managed GC `4.04 MB`, Total WS `154.21 MB`) | **Within `45–75 MB` Budget** |
| **Release `GhostGal.App.exe` Steady Multi-Core CPU** | **`0.90%`** (`229` presents / `0` errors / `JournalDeleted=true`) | **`0.90%`** (`228` presents / `0` errors / `JournalDeleted=true`) | **Within `< 2%` Budget** |
| **Global Hotkey Conflict Observation** | Non-fatal warning: `热键冲突: ToggleClickThrough` (`Ctrl+Alt+L` already owned by another host app) | Non-fatal warning: `热键冲突: ToggleClickThrough` (`Ctrl+Alt+L` already owned by another host app) | **Pass (Graceful Degrade)** — reinforces M2 multi-preset + recorder priority |

---

## 3. Real-World Bugs Uncovered & Fixed Live During This Session

1. **Maximized Window `NormalRect` 1.5× DPI Drift on Restore (`TargetWindowInspector.TryCaptureSnapshot` & `TargetWindowStower.RestoreFromJournal`)**:
   - *Symptom*: On both 150%-scaled maximized Kirikiri games (`ShowCmd=3`), restoring via `SetWindowPos` without `PER_MONITOR_AWARE_V2` shifted `NormalRect` by exactly 1.5× (`868×517 → 1302×776` / `868×537 → 1302×806`).
   - *Fix*: Wrapped `TryCaptureSnapshot` and `WindowBounds` restore in `SetThreadDpiAwarenessContext(PER_MONITOR_AWARE_V2)` and switched `ShowCmd == SW_SHOWMAXIMIZED` restoration to `SetWindowPlacement` + Z-band-only `SetWindowPos(SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE)`.
   - *Re-verification*: Both `NEKOPARA Extra` and `GINKA` achieved **`SnapshotRestoredIdentically = true`** with exact `NormalRect` preservation.
2. **Physical `DWMWA_EXTENDED_FRAME_BOUNDS` vs Caller-DPI `ClientRect` & Target-DPI Input Mapping (`TargetWindowInspector` & `CoordinateMapper`)**:
   - *Symptom*: `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)` returned physical `3840×2160` while `GetClientRect`/`ClientToScreen` returned virtualized `2560×1440` from non-manifest callers, masking `GINKA`'s real 30px top bar and risking 1.5× click offset on DPI-unaware targets.
   - *Fix*: Wrapped `TryGetDwmFrameAndClientScreenRects` in `PER_MONITOR_AWARE_V2`, added `TryGetTargetNativeClientSize` (querying under `GetWindowDpiAwarenessContext(hwnd)`), and extended `CoordinateMapper.MapStageToWindowClient` with `targetLogicalClientSize` scaling (covered by new unit test in `CoordinateMapperAndLayoutTests`).
   - *Re-verification*: `GINKA` accurately detected `DwmFrame=3840×2160`, `ClientScreen=(0,30)-(3840,2160)` (`TitlebarOffsetY=30`), and `TargetNativeClientSize=3840×2130`.

---

## 4. Remaining User-Interactive Acceptance Checks (`NotExecuted`)

1. **Safe Dialogue Scene Input Verification**: Entering an in-game dialogue scene on `NEKOPARA Extra` / `GINKA` to verify real Tier 1 `PostMessage` advance (`Ctrl+Alt+Space`), backlog wheel (`Ctrl+Alt+Up/Down`, aided by `wheel="message"` in `.cf`), and dialogue choice clicks without stealing focus.
2. **10-Minute Continuous Stability Run + 60s P95 Telemetry** on real Galgames.
3. **Human Visual Inspection**: WGC yellow-border visibility and `WDA_EXCLUDEFROMCAPTURE` behavior under Snipping Tool / OBS / meeting share.
4. **Non-Kirikiri Engines & Multi-Monitor Cross-DPI**: Unity / Ren'Py / Artemis samples and secondary monitor testing.
