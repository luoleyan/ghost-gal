# GhostGal M2 Verification Report (Crop, Profiles & Input Ergonomics)

- **Date (UTC)**: `2026-12-29`
- **Branch**: `feat/m2-crop-profiles-ergonomics` (cut from `main` @ `60a9d53`)
- **Environment (Sanitized)**: Windows 11 Build `26300` | `.NET 10.0.16` | X64 | Single-monitor `3840×2160` @ `144 DPI` (150% scale)
- **Plan**: `docs/superpowers/plans/2026-12-29-m2-crop-profiles-ergonomics.md`
- **Spec**: `docs/superpowers/specs/2026-12-28-ghost-gal-design.md`

---

## 1. Delivered Scope Summary

1. **Per-Game Profiles & Resilient App Settings (`GhostGal.Core.Profiles`)**:
   - `GameProfile` (`ProfileKey` SHA-256 of normalized exe path with `ExeFileName` fallback, nullable `DialogueRoi`/`SpeakerRoi`, independent `ModeBounds` per `OverlayViewMode`, `StowStrategy`, `BossKeyHideTargetWindow`, `ExcludeFromCapture`, `NormalAlpha`/`DodgedAlpha`, `DesaturationAmount`, 4 engine presets × 7 `GameActionType` bindings, strict `InputForwardStrategy.PostMessageOnly`).
   - `ProfileStore` and `AppSettingsStore` with atomic `.tmp` write + flush + replace; corrupt or schema-drifted files create timestamped `*.corrupt.*` backups and fall back cleanly without crashing startup.
2. **Zero-Readback ROI Crop Editor & GPU Low-Saturation Filter (`GhostGal.Capture`, `GhostGal.App`)**:
   - `CropBlit.hlsl` & `D3D11ProjectionRenderer.SetDesaturation(float)` (2-ALU luminance blend on GPU; zero staging textures or CPU readbacks).
   - `RoiCropEditorWindow` transient cutout adorner over live D3D11 stage with quick bottom-box presets, `< 2%` / letterbox-only rejection, and `Esc` cancel guard.
   - `FullVisual` ↔ `CroppedStrip` switching with automatic ROI editor trigger when unconfigured, per-mode window geometry persistence, and active-crop coordinate inversion (`CoordinateMapper.MapStageToWindowClient`).
3. **Fluent `ControlCenterWindow`, Hotkey Presets & Ergonomics (`GhostGal.Core`, `GhostGal.Platform.Win32`, `GhostGal.App`)**:
   - 3 zero-conflict global hotkey presets (`DefaultSafe`, `Numpad`, `FunctionKeys`) + interactive single-chord recorder (suspends live `RegisterHotKey` during capture, highlights in-preset duplicates and OS `Win32 err 1409` conflicts).
   - `MonitorEnumerator` (PerMonitorV2 physical monitor work areas & DPI), clockwise corner teleport (`Ctrl+Alt+N`), multi-monitor switching (`Ctrl+Alt+M`), `WM_EXITSIZEMOVE` 16px edge snapping, ±10% opacity stepping, per-engine Tier 1 `PostMessage` action bindings, and optional `BossPauseKey` pre-boss dispatch.
4. **M1 Deferred Minor Hardenings Folded Into M2**:
   - `GlobalHotkeyService` resets hotkey IDs to `0x5100` on `UnregisterAll`.
   - `ShellTaskbarTabController` always isolates Shell COM calls on a bounded 5000ms STA worker thread.
   - `WgcCaptureSession` re-checks `_disposed || _paused || _generation` under `_stateLock` before raising `TargetClosed`.
   - `NativeOverlayWindowHost` starts hidden (no `WS_VISIBLE` flash), scales resize border by DPI, and explicitly hides/shows child WPF chrome HWND.
   - `PathSanitizer` redacts UNC paths (`<REDACTED_UNC>`) and root-drive paths; `NormalizedRect` rejects edge `x >= 1.0` / `y >= 1.0` zero-area inputs and includes `[JsonConstructor]`.
   - `KeepInPlace` with `BossKeyHideTargetWindow == false` displays a persistent warning badge via `WarningAggregator`.

---

## 2. Automated Build, Test & Static Red-Line Verification

| Verification Gate | Command / Scope | Result |
|---|---|---|
| **Debug Solution Build** | `dotnet build GhostGal.sln -c Debug --no-restore` (7 projects) | **Pass** (`0 warnings`, `0 errors`) |
| **Release Solution Build** | `dotnet build GhostGal.sln -c Release --no-restore` (7 projects) | **Pass** (`0 warnings`, `0 errors`) |
| **Core Unit Tests (Release)** | `GhostGal.Core.Tests` | **Pass** (**53 / 53** passed, `0` failed, `0` skipped) |
| **Win32 / WGC / UI E2E Integration Tests (Release)** | `GhostGal.Platform.Win32.Tests` (includes `M2PlatformAndShaderTests` 6/6, `AppHostIntegrationTests` M2 E2E & Pro-review fix regressions) | **Pass** (**27 / 27** passed, `0` failed, `0` skipped) |
| **Zero-Injection & Zero-`SendInput` Static Audit** | Regex scan over `src/` (`*.cs`, `*.txt`, `*.hlsl`) | **Pass** (`0` code hits; 3 invariant comments only) |
| **Zero GPU→CPU Readback Static Audit** | Regex scan over `src/GhostGal.Capture/` (`ResourceUsage.Staging`, `CopyResource`, `.Map(`, `MapSubresource`) | **Pass** (`0` code hits; 1 invariant doc comment only) |
| **Archived `spikes/` Integrity** | `git diff --name-only main..HEAD -- spikes` | **Pass** (`EMPTY`) |
| **Orphan Process Hygiene** | Post-test & post-benchmark `GhostGal.App` / `GhostGal.TestDummy` count | **Pass** (`OrphanGhostGalProcesses=0`) |

---

## 3. Release `GhostGal.App.exe` Performance Calibration (Dummy Target)

Measured via `GhostGal.App.exe --benchmark-hwnd <DummyHwnd>` on Windows 11 Build `26300` (`.NET 10.0.16`, Release):

| Metric | Measured Value | Spec Target Budget | Verdict |
|---|---|---|---|
| **Render Backend** | `DirectComposition` | `DirectComposition` primary | **Pass** |
| **Mean Private Working Set** | **`64.63 MB`** | `45–75 MB` | **Within Budget** |
| **Mean Managed GC Heap** | **`4.29 MB`** | — | **Healthy** |
| **Steady Multi-Core CPU%** | **`0.87%`** | `< 2%` | **Within Budget** |
| **D3D11 Presents / Errors** | `92` presents / **`0` errors** | `0` errors | **Pass** |
| **Journal Cleanup on Detach** | `JournalDeletedOnDetach = true` | `true` | **Pass** |

---

## 4. Honesty Boundaries & Interactive Gates (`NotExecuted`)

The following real-world interactive validations are **not** claimed as automated passes and remain `NotExecuted` pending user interactive desktop runs:

1. **Multi-Monitor Physical Cross-DPI Switch**: Host workstation has a single 4K monitor (`3840×2160` @ 144 DPI); `LayoutMath.MoveBetweenWorkAreas` and stale-monitor clamping are unit-tested, while physical dual-monitor drag/teleport remains `NotExecuted`.
2. **Real Commercial Galgame Interactive Cropped-Strip Input**: Safe dialogue-scene clicking/advancing in `CroppedStrip` mode on real Galgames (e.g., KirikiriZ, Unity, Ren'Py, Artemis) remains `NotExecuted`.
3. **Human Visual Inspection**: WGC yellow-border visibility and `WDA_EXCLUDEFROMCAPTURE` capture exclusion under Snipping Tool / OBS / meeting share remain `NotExecuted`.
4. **10-Minute Continuous Stability Run**: Long-duration soak telemetry on real Galgames remains `NotExecuted`.
