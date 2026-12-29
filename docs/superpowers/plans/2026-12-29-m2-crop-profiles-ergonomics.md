# GhostGal M2 Crop, Profiles & Input Ergonomics Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` (inline native execution) or `superpowers:subagent-driven-development` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver the **GhostGal M2** milestone on top of the merged M1 baseline (`GhostGal.sln`): per-game `GameProfile` & `AppSettings` persistence, a zero-readback live-overlay ROI Crop Editor with `FullVisual` ↔ `CroppedStrip` view-mode switching and GPU low-saturation filtering, a Fluent `ControlCenterWindow` with 3 one-handed hotkey presets + interactive single-chord recorder + live conflict highlighting, corner teleport / multi-monitor switching / drag edge snapping, per-engine Tier 1 action bindings + `BossPauseKey`, and 6 targeted M1 Deferred Minor hardenings.

**Architecture:** All pure domain models, atomic profile/settings persistence, crop inverse math, corner/multi-monitor math, hotkey presets/formatting, and sanitizer/rect hardenings live in `GhostGal.Core` (`net10.0`, zero Win32/WPF dependencies). `GhostGal.Platform.Win32` adds read-only monitor enumeration, per-action Tier 1 `PostMessage` dispatch, `GlobalHotkeyService` ID reset, and bounded STA `TaskbarTabController` timeout isolation. `GhostGal.Capture` extends `CropBlit.hlsl` with a 2-ALU GPU desaturation filter (still strictly zero readbacks) and closes the `WgcCaptureSession` liveness timer pause race. `GhostGal.App` adds `RoiCropEditorWindow` (transparent WPF adorner over the live D3D11 stage — zero CPU pixel readbacks), `ControlCenterWindow` (Windows 11 Mica/Fluent tabbed control center), `WM_EXITSIZEMOVE` edge snapping, and full `AppLifecycleCoordinator` profile wiring.

**Tech Stack:** C# / `.NET 10 LTS` (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`), `Microsoft.Windows.CsWin32`, `Vortice.Direct3D11` / `DXGI` / `D3DCompiler`, WPF + native Win32 `WS_EX_LAYERED` host, `xUnit`.

**Spec:** `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` (Sections 2, 3.1, 3.2, 3.4, 4, 6.2, 7).

---

## Global Constraints

1. **Strict Zero-Injection & Zero-`SendInput` in `src/` (User Confirmed for M2):** `src/` MUST contain ZERO `SendInput`, DLL injection, DX/Vulkan hooks, `ReadProcessMemory`, `WriteProcessMemory`, `CreateRemoteThread`, `SetWindowsHookEx` (`WH_KEYBOARD_LL`/`WH_MOUSE_LL`), `GetAsyncKeyState`, or `GWLP_HWNDPARENT`. Experimental Tier 2 `SendInput` remains deferred until real Galgame testing proves an engine requires it (`GameProfile.InputStrategy` defaults to and enforces `PostMessageOnly`).
2. **Strict Zero GPU→CPU Readback in `src/GhostGal.Capture/`:** ZERO `ResourceUsage.Staging`, `CopyResource`, or `Map`/`MapSubresource`. ROI cropping uses a live transparent adorner window over the GPU-rendered stage rather than frame readbacks.
3. **No `AllowsTransparency` / No `CS_OWNDC` on `NativeOverlayWindowHost`:** Preserve the Phase 0 / M1 plain Win32 `WS_EX_LAYERED` top-level container architecture and byte-deduplicated `DodgeAnimator`.
4. **Performance Budget Guardrail:** Release `GhostGal.App.exe` Private Working Set MUST remain within `45–75 MB` and steady multi-core CPU `< 2%` (zero background animation loops; all UI animations strictly finite event-driven).
5. **Archived `spikes/` Untouched:** Never modify files under `spikes/`.
6. **Build & Red-Line Hygiene:** All 7 projects in `GhostGal.sln` must compile in both `Debug` and `Release` with `0 warnings, 0 errors`, zero new NuGet packages required (offline restore clean), and zero leaked user paths/secrets in reports or logs.
7. **Feature Branch Discipline:** Develop M2 on a dedicated branch `feat/m2-crop-profiles-ergonomics` cut from `main`; local per-task commits only until user authorizes merge/push.

---

## Review Focus

1. **Corrupt or schema-drifted `profiles.json` / `settings.json` on startup:** Unlike `active-session.json` (which stays strictly fail-closed), a torn or manually broken profile/settings file must never crash GhostGal on startup — `ProfileStore` and `AppSettingsStore` must preserve a timestamped `.corrupt` backup, log a sanitized warning, and fall back to clean defaults. → *Pinned in Task 1 (`ProfileAndSettingsStoreTests.CorruptProfileOrSettingsJson_BacksUpAndFallsBackWithoutThrowing`).*
2. **Switching to `CroppedStrip` with `DialogueRoi == null` and cropped-mode click/wheel accuracy:** Requesting `CroppedStrip` without a configured ROI must stay in `FullVisual` and raise `RoiCropRequested` (never crop to an empty rect or throw); once cropped, stage clicks/wheels MUST pass the active `DialogueRoi` into `CoordinateMapper.MapStageToWindowClient` so clicks land inside the cropped dialogue area and bar/titlebar clicks return `null`. → *Pinned in Tasks 2 & 6 (`M2ErgonomicsAndCropMathTests`, `AppHostIntegrationTests`).*
3. **Disconnected monitor / stale `ModeBounds` restoration:** A saved `GameProfile.ModeBounds` from an unplugged secondary monitor or changed DPI must always be clamped onto an active monitor's work area via `LayoutMath.ClampToWorkArea` so the overlay never becomes invisible off-screen. → *Pinned in Task 2 (`M2ErgonomicsAndCropMathTests.MoveBetweenWorkAreas_AndStaleMonitorClamp_KeepOverlayVisible`).*
4. **Hotkey Recorder collision with live global hotkeys & OS `1409` conflicts:** Opening the hotkey recorder in `ControlCenterWindow` must suspend live `GlobalHotkeyService` registration so pressing an already-bound chord (e.g., `Ctrl+Alt+B`) records the chord instead of triggering Boss Key; duplicate in-preset chords must be highlighted before registration, and OS `Win32 err 1409` conflicts must report per-action without breaking remaining bindings. → *Pinned in Tasks 3 & 5 (`M2PlatformAndShaderTests`, `ControlCenterWindow`).*
5. **ROI Crop Editor cancellation, invalid-drag guard & `KeepInPlace` persistent warning:** Pressing `Esc` or dragging a tiny (`< 2%`) or letterbox-only region in `RoiCropEditorWindow` must reject/cancel without overwriting an existing valid `DialogueRoi` and with zero GPU readbacks; attaching with `KeepInPlace` and `BossKeyHideTargetWindow == false` must display a persistent warning via `WarningAggregator`. → *Pinned in Tasks 2, 4 & 6 (`M2ErgonomicsAndCropMathTests`, `AppHostIntegrationTests`).*

---

## File Map

| Project | Create | Modify |
|---|---|---|
| `GhostGal.Core` | `Profiles/ProfileModels.cs`, `Profiles/ProfileStore.cs` | `Geometry/NormalizedRect.cs`, `Geometry/LayoutMath.cs`, `Geometry/CoordinateMapper.cs`, `Hotkeys/HotkeyModels.cs`, `Diagnostics/PathSanitizer.cs`, `Overlay/OverlaySessionState.cs` |
| `GhostGal.Platform.Win32` | `MonitorEnumerator.cs` | `NativeMethods.txt`, `InputForwarder.cs`, `GlobalHotkeyService.cs`, `TaskbarTabController.cs` |
| `GhostGal.Capture` | — | `Shaders/CropBlit.hlsl`, `D3D11ProjectionRenderer.cs`, `WgcCaptureSession.cs` |
| `GhostGal.App` | `Views/RoiCropEditorWindow.xaml`, `Views/RoiCropEditorWindow.xaml.cs`, `Views/ControlCenterWindow.xaml`, `Views/ControlCenterWindow.xaml.cs` | `NativeMethods.txt`, `Hosting/NativeOverlayWindowHost.cs`, `Services/AppLifecycleCoordinator.cs`, `Services/TrayIconService.cs`, `Views/OverlayChromeControl.xaml`, `Views/OverlayChromeControl.xaml.cs`, `Views/TargetPickerWindow.xaml.cs`, `App.xaml.cs` |
| `tests/` | `GhostGal.Core.Tests/ProfileAndSettingsStoreTests.cs`, `GhostGal.Core.Tests/M2ErgonomicsAndCropMathTests.cs`, `GhostGal.Platform.Win32.Tests/M2PlatformAndShaderTests.cs` | `GhostGal.Core.Tests/CoordinateMapperAndLayoutTests.cs`, `GhostGal.Core.Tests/HotkeyAndSanitizerTests.cs`, `GhostGal.Platform.Win32.Tests/AppHostIntegrationTests.cs` |
| `docs/` | `docs/superpowers/m2/m2-verification-report.md` | `README.md`, `README.en.md`, `CHANGELOG.md` |

---

### Task 1: Per-Game Profiles, App Settings Store & M1 Core Hardenings (`GhostGal.Core`)

**Files:**
- Create: `src/GhostGal.Core/Profiles/ProfileModels.cs`
- Create: `src/GhostGal.Core/Profiles/ProfileStore.cs`
- Modify: `src/GhostGal.Core/Geometry/NormalizedRect.cs:20-38`
- Modify: `src/GhostGal.Core/Diagnostics/PathSanitizer.cs:5-28`
- Modify: `src/GhostGal.Core/Overlay/OverlaySessionState.cs:1-89`
- Test: `tests/GhostGal.Core.Tests/ProfileAndSettingsStoreTests.cs`
- Test: `tests/GhostGal.Core.Tests/CoordinateMapperAndLayoutTests.cs`
- Test: `tests/GhostGal.Core.Tests/HotkeyAndSanitizerTests.cs`

**Interfaces:**
- Consumes: `PixelRect`, `NormalizedRect`, `StowStrategy`, `HotkeyBinding`, `AppThemeMode`
- Produces:
  - `OverlayViewMode` (`FullVisual`, `CroppedStrip`, `TextDisguise`)
  - `GameActionType` (`Next`, `Auto`, `Skip`, `BacklogUp`, `BacklogDown`, `HideGameUi`, `BossPauseKey`)
  - `GameActionInputKind` (`Unbound`, `Key`, `ClientClick`, `Wheel`)
  - `GameActionBinding(GameActionInputKind Kind, ushort VirtualKey = 0, double NormalizedX = 0.5, double NormalizedY = 0.5, int WheelDelta = 0)`
  - `GameEnginePreset` (`UniversalAdv`, `KirikiriArtemis`, `RenPy`, `Unity`) + `GameEnginePresets.BuildBindings(GameEnginePreset)`
  - `InputForwardStrategy` (`PostMessageOnly`)
  - `GameProfile` record (`ProfileKey`, `ExeFileName`, `DialogueRoi`, `SpeakerRoi`, `ModeBounds` (`Dictionary<OverlayViewMode, PixelRect>`), `StowStrategy`, `BossKeyHideTargetWindow`, `ExcludeFromCapture`, `NormalAlpha`, `DodgedAlpha`, `DesaturationAmount`, `ActionBindings`, `InputStrategy`)
  - `AppSettings` record (`SchemaVersion`, `ThemeMode`, `ActiveHotkeyPreset`, `CustomHotkeys`)
  - `ProfileKeyHelper.ComputeExeHash(string normalizedExePath)` (lowercase SHA-256 hex)
  - `ProfileStore(string filePath)` with `LoadAll(out string? warning)`, `FindMatch(string? exePath, string exeFileName)`, `UpsertAndSave(GameProfile)`, `Delete(string profileKey)`
  - `AppSettingsStore(string filePath)` with `Load(out string? warning)`, `Save(AppSettings)`
  - `OverlaySessionState.CurrentViewMode` (`OverlayViewMode`) + `SetViewMode(OverlayViewMode)`

- [ ] **Step 1: Write failing tests**
  - Create `tests/GhostGal.Core.Tests/ProfileAndSettingsStoreTests.cs` testing:
    - `ProfileKeyHelper_MatchesNormalizedPathHashAndFallsBackToExeFileName` (same path different casing hashes identically; moved exe falls back to `ExeFileName` match).
    - `ProfileStore_RoundTripsAtomicSave_WithModeBoundsRoiAndActionBindings` (verifies atomic `.tmp` cleanup, nullable `DialogueRoi`, independent `FullVisual`/`CroppedStrip` `ModeBounds`, `DesaturationAmount` clamp `[0..1]`, and `GameEnginePresets.BuildBindings` for all 4 presets).
    - `CorruptProfileOrSettingsJson_BacksUpAndFallsBackWithoutThrowing` (Review Focus #1: corrupt `{ bad` and `{}` files create a `*.corrupt.*` backup, return non-null warning, and return clean default store/settings without throwing).
  - Add failing assertions to `tests/GhostGal.Core.Tests/CoordinateMapperAndLayoutTests.cs` for `new NormalizedRect(1.0, 0.0, 1e-7, 0.5)` throwing `ArgumentOutOfRangeException` (M1 minor #8 fix).
  - Add failing assertions to `tests/GhostGal.Core.Tests/HotkeyAndSanitizerTests.cs` for `PathSanitizer.SanitizeText(@"C:\secret.txt and \\corp-nas\share\gal.exe")` redacting both root-drive and UNC paths (M1 minor #9 fix).

- [ ] **Step 2: Run Core tests to verify RED failure**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: FAIL with compile errors for missing `GhostGal.Core.Profiles` and assertion failures on `NormalizedRect` / `PathSanitizer`.

- [ ] **Step 3: Implement `ProfileModels.cs`, `ProfileStore.cs`, and M1 Core hardenings**
  - Implement atomic `WriteAtomic` (`.tmp` + `Flush(flushToDisk: true)` + `File.Move(overwrite: true)`) in `ProfileStore` and `AppSettingsStore`; on `JsonException` / `InvalidDataException`, copy corrupt file to `<path>.corrupt.<yyyyMMddHHmmssfff>` and return defaults + warning.
  - Tighten `NormalizedRect` constructor so `x >= 1.0 || y >= 1.0` or computed `Math.Min(width, 1.0 - x) <= 0.0` throws `ArgumentOutOfRangeException`.
  - Extend `PathSanitizer` regexes to redact UNC paths (`\\server\share\...` → `<REDACTED_UNC>`) and root-drive files (`C:\file.ext` → `<REDACTED>\file.ext`) while preserving executable/file basenames where safe.
  - Add `CurrentViewMode` / `SetViewMode` to `OverlaySessionState`.

- [ ] **Step 4: Run Core tests to verify GREEN**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1 --verbosity normal`
  - Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit Task 1 locally on `feat/m2-crop-profiles-ergonomics`**
  - `git add src/GhostGal.Core tests/GhostGal.Core.Tests && git commit -m "feat(core): add per-game profiles, settings store, and sanitizer/rect hardening"`

---

### Task 2: Multi-Preset Hotkeys, Corner Teleport, Multi-Monitor Math & Crop Inversion (`GhostGal.Core`)

**Files:**
- Modify: `src/GhostGal.Core/Hotkeys/HotkeyModels.cs:1-81`
- Modify: `src/GhostGal.Core/Geometry/LayoutMath.cs:1-52`
- Modify: `src/GhostGal.Core/Geometry/CoordinateMapper.cs:1-138`
- Test: `tests/GhostGal.Core.Tests/M2ErgonomicsAndCropMathTests.cs`

**Interfaces:**
- Consumes: `PixelPoint`, `PixelSize`, `PixelRect`, `NormalizedRect`, `HotkeyAction`, `HotkeyBinding`
- Produces:
  - Extended `HotkeyAction`: `ToggleCropStrip = 7`, `NextCorner = 8`, `NextMonitor = 9`, `AutoToggle = 10`, `SkipToggle = 11`, `HideGameUi = 12`, `OpacityUp = 13`, `OpacityDown = 14`
  - `HotkeyPresetKind` (`DefaultSafe`, `Numpad`, `FunctionKeys`, `Custom`)
  - `HotkeyPresets.GetPreset(HotkeyPresetKind kind)` returning zero-conflict preset lists (`DefaultSafe` preserves all 6 M1 chords verbatim + adds `Ctrl+Alt+C/N/M/A/S/H/OemPlus/OemMinus`; `Numpad` uses `Alt+Num0..Num9`; `FunctionKeys` uses `Alt+F6..F12` + `Ctrl+Alt+Shift+R`)
  - `HotkeyFormatter.Format(HotkeyModifiers mods, uint vk)` (e.g., `"Ctrl + Alt + B"`, `"Alt + Num1"`, `"Unbound"`)
  - `OverlayCorner` (`TopLeft`, `TopRight`, `BottomRight`, `BottomLeft`)
  - `LayoutMath.ComputeCornerRect(OverlayCorner corner, PixelSize size, PixelRect workArea, int marginPx = 12)`
  - `LayoutMath.ComputeNextCornerRect(PixelRect current, PixelRect workArea, int marginPx = 12)`
  - `LayoutMath.MoveBetweenWorkAreas(PixelRect current, PixelRect sourceWorkArea, PixelRect targetWorkArea)`
  - `LayoutMath.StepAlpha(byte currentAlpha, int deltaPercent, byte minAlpha = 38, byte maxAlpha = 255)`
  - `CoordinateMapper.MapStageSelectionToNormalizedCrop(PixelRect selectionInStage, PixelSize stageSize, PixelSize capturedFrameSize, double minRatio = 0.02)` returning `NormalizedRect?`

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Core.Tests/M2ErgonomicsAndCropMathTests.cs`**
  - `AllThreeHotkeyPresets_HaveZeroInternalConflicts_AndFormatCleanly` (verifies `DefaultSafe`, `Numpad`, `FunctionKeys` each return 0 duplicates from `HotkeyConflictDetector.FindDuplicates`, and `DefaultSafe` preserves M1 `BossKey=Ctrl+Alt+B`, `ToggleClickThrough=Ctrl+Alt+L`, `EmergencyRestore=Ctrl+Alt+Shift+R`).
  - `ComputeNextCornerRect_CyclesClockwiseAroundAllFourCornersWithMargin` (TopLeft → TopRight → BottomRight → BottomLeft → TopLeft).
  - `MoveBetweenWorkAreas_AndStaleMonitorClamp_KeepOverlayVisible` (Review Focus #3: moving from `3840x2100` primary to `1920x1040` secondary preserves relative placement and clamps oversized windows cleanly; restoring stale off-monitor rect `(4200, 100, 4840, 520)` onto `(0, 0, 1920, 1040)` clamps inside visible work area).
  - `StepAlpha_ClampsBetween15PercentAnd100Percent` (`StepAlpha(235, -10)` decreases ~26, repeated decrements floor at `38`, repeated increments cap at `255`).
  - `MapStageSelectionToNormalizedCrop_InvertsLetterboxedStageAndRejectsTinyOrBarOnlyDrags` (Review Focus #2 & #5: 16:9 game in 800×600 letterboxed stage — dragging bottom 25% dialogue area yields `Y ≈ 0.75, H ≈ 0.25`; dragging strictly inside top black bar or `< 2%` size returns `null`; round-tripping through `MapStageToWindowClient(..., cropRect)` hits target dialogue center within ±1px!).

- [ ] **Step 2: Run Core tests to verify RED failure**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: FAIL with compile errors on new M2 symbols.

- [ ] **Step 3: Implement hotkey presets/formatter, corner/monitor/alpha math, and crop inversion**
  - Implement exact signatures above in `HotkeyModels.cs`, `LayoutMath.cs`, and `CoordinateMapper.cs`.

- [ ] **Step 4: Run Core tests to verify GREEN**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1 --verbosity normal`
  - Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit Task 2**
  - `git add src/GhostGal.Core tests/GhostGal.Core.Tests && git commit -m "feat(core): add M2 hotkey presets, corner/multi-monitor layout math, and ROI crop inversion"`

---

### Task 3: Monitor Enumeration, Action Dispatcher, GPU Desaturation Shader & Platform Hardening (`GhostGal.Platform.Win32` + `GhostGal.Capture`)

**Files:**
- Create: `src/GhostGal.Platform.Win32/MonitorEnumerator.cs`
- Modify: `src/GhostGal.Platform.Win32/NativeMethods.txt` (add `EnumDisplayMonitors`, `GetDpiForMonitor`, `MONITOR_DPI_TYPE`, `MONITORINFOEXW`)
- Modify: `src/GhostGal.Platform.Win32/InputForwarder.cs:1-71`
- Modify: `src/GhostGal.Platform.Win32/GlobalHotkeyService.cs:20-88`
- Modify: `src/GhostGal.Platform.Win32/TaskbarTabController.cs:30-60`
- Modify: `src/GhostGal.Capture/Shaders/CropBlit.hlsl:1-36`
- Modify: `src/GhostGal.Capture/D3D11ProjectionRenderer.cs:20-210`
- Modify: `src/GhostGal.Capture/WgcCaptureSession.cs:204-230`
- Test: `tests/GhostGal.Platform.Win32.Tests/M2PlatformAndShaderTests.cs`

**Interfaces:**
- Consumes: `GameActionBinding`, `GameActionInputKind`, `PixelRect`, `PixelSize`, `NormalizedRect`
- Produces:
  - `MonitorWorkAreaInfo(long Handle, PixelRect WorkArea, PixelRect MonitorBounds, bool IsPrimary, uint Dpi)`
  - `MonitorEnumerator.EnumerateMonitors()` (sorted by `WorkArea.Left`, then `WorkArea.Top`) and `MonitorEnumerator.TryGetMonitorForWindow(long hwnd)`
  - `InputForwarder.ExecuteActionBinding(long targetHwnd, GameActionBinding binding, PixelSize? clientSize)` (Tier 1 `PostMessage` only; returns `false` on `Unbound` or invalid window)
  - `D3D11ProjectionRenderer.SetDesaturation(float amount)` (clamped `[0f, 1f]`, passed via `CropParamsCBuffer.FilterParams.X`)

- [ ] **Step 1: Write failing integration tests in `tests/GhostGal.Platform.Win32.Tests/M2PlatformAndShaderTests.cs`**
  - `MonitorEnumerator_ReturnsAtLeastOneValidPrimaryMonitorWorkArea`
  - `GlobalHotkeyService_ResetsIdsAcrossRepeatedRegistrationCycles` (registers & unregisters 20 times in a row, asserting returned `HotkeyId` always starts at `0x5100` — M1 minor #6).
  - `TaskbarTabController_ProbeHost_RunsOnBoundedStaWorkerFromStaThreadWithoutDeadlock` (calls `ProbeHost()` from an explicit STA thread and confirms completion within timeout — M1 minor #2).
  - `InputForwarder_ExecuteActionBinding_DispatchesKeyClickAndWheelToDummy` (verifies `Key`, `ClientClick`, `Wheel`, and `Unbound` against `GhostGal.TestDummy`).
  - `D3D11ProjectionRenderer_WithDesaturationFilter_PresentsWithZeroErrorsAndZeroReadbacks` (sets `SetDesaturation(0.85f)` + `SetCropRect(...)`, verifies `PresentCount >= 3` and `PresentErrorCount == 0`).

- [ ] **Step 2: Run Win32 test build to verify RED failure**
  - Run: `dotnet build tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: FAIL with compile errors for `MonitorEnumerator`, `ExecuteActionBinding`, `SetDesaturation`.

- [ ] **Step 3: Implement platform additions, shader filter, and 3 M1 platform hardenings**
  - Add `MonitorEnumerator.cs` using `EnumDisplayMonitors` + `GetMonitorInfoW` + `GetDpiForMonitor` (fallback `96u`).
  - Add `InputForwarder.ExecuteActionBinding` strictly using existing `SendPostMessageKey` / `SendPostMessageClick` / `SendPostMessageWheel` (ZERO `SendInput`).
  - Reset `_nextId = 0x5100;` inside `GlobalHotkeyService.UnregisterAllLocked()`.
  - Remove the inline STA bypass in `ShellTaskbarTabController.RunOnStaThread` so EVERY call runs on a bounded 5000ms dedicated STA worker thread (prevents Explorer COM hang from freezing WPF UI thread).
  - In `WgcCaptureSession` liveness timer callback: after `!PInvoke.IsWindow(...)` returns true, re-acquire `_stateLock` and re-check `_disposed || _paused || _generation != expectedGen` before calling `RaiseTargetClosedOnce()` (M1 minor #3).
  - Extend `CropBlit.hlsl` `CropParams` cbuffer with `float4 FilterParams;` (`x = DesaturationAmount`) and blend `float luma = dot(color.rgb, float3(0.2126, 0.7152, 0.0722)); float3 finalRgb = lerp(color.rgb, float3(luma, luma, luma), saturate(FilterParams.x));`; update `CropParamsCBuffer` struct & `SetDesaturation(float)` in `D3D11ProjectionRenderer.cs`.

- [ ] **Step 4: Build & run `M2PlatformAndShaderTests` on interactive desktop to verify GREEN**
  - Run build in sandbox (`dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1`), then run `--filter FullyQualifiedName~M2PlatformAndShaderTests` on desktop.
  - Expected: 0 warnings, 0 errors, 5/5 PASS, `OrphanGhostGalProcesses=0`.

- [ ] **Step 5: Commit Task 3**
  - `git add src/GhostGal.Platform.Win32 src/GhostGal.Capture tests/GhostGal.Platform.Win32.Tests && git commit -m "feat(platform,capture): add monitor enum, action dispatch, GPU desaturation shader, and M1 hardening"`

---

### Task 4: Overlay Host Hardening, Drag Edge-Snap & Zero-Readback ROI Crop Editor (`GhostGal.App`)

**Files:**
- Create: `src/GhostGal.App/Views/RoiCropEditorWindow.xaml`
- Create: `src/GhostGal.App/Views/RoiCropEditorWindow.xaml.cs`
- Modify: `src/GhostGal.App/NativeMethods.txt` (add `WM_EXITSIZEMOVE`)
- Modify: `src/GhostGal.App/Hosting/NativeOverlayWindowHost.cs:1-391`

**Interfaces:**
- Consumes: `LayoutMath.SnapToEdges`, `LayoutMath.ScaleDipToPhysicalPx`, `CoordinateMapper.MapStageSelectionToNormalizedCrop`, `TargetWindowInspector.TryGetMonitorWorkArea`, `ThemeManager`
- Produces:
  - `NativeOverlayWindowHost` additions:
    - Starts hidden (NO `WS_VISIBLE` in `CreateWindowEx` — eliminates startup flash, M1 minor #4)
    - DPI-scaled `ResizeBorderPx` (`LayoutMath.ScaleDipToPhysicalPx(6, dpi)`)
    - Explicit `ShowWindow(_chromeSource.Handle, SW_HIDE / SW_SHOWNOACTIVATE)` on chrome collapse/expand
    - `GetWindowBounds()` (`PixelRect?`), `GetStageScreenRect()` (`PixelRect?`), `SetBounds(PixelRect bounds)`
    - `WM_EXITSIZEMOVE` handler auto-snapping to nearest work-area edge (`snapDistancePx: 16`) and raising `event Action<PixelRect>? BoundsCommitted`
  - `RoiCropResult(NormalizedRect Roi, bool IsSpeakerRoi)`
  - `RoiCropEditorWindow(PixelRect stageScreenRect, PixelSize stageSize, PixelSize capturedFrameSize, NormalizedRect? existingDialogueRoi)` returning `RoiCropResult? Result` on `ShowDialog()` (or non-modal `event Action<RoiCropResult?>? Completed` so the live D3D11 stage updates continuously underneath!)

- [ ] **Step 1: Upgrade `NativeOverlayWindowHost.cs` and `src/GhostGal.App/NativeMethods.txt`**
  - Add `WM_EXITSIZEMOVE` to `src/GhostGal.App/NativeMethods.txt`.
  - Remove `WINDOW_STYLE.WS_VISIBLE` from `_topHwnd` creation; keep `SetVisible(true)` explicitly showing it on `Attach()`.
  - Update `HitTestBorder` to compute `int borderPx = LayoutMath.ScaleDipToPhysicalPx(ResizeBorderPx, TargetWindowInspector.GetWindowDpi(TopHwnd));`.
  - In `RelayoutChildren()`, call `PInvoke.ShowWindow(new HWND(_chromeSource.Handle), chromeH > 0 ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);`.
  - Add `GetWindowBounds()`, `GetStageScreenRect()`, `SetBounds(PixelRect bounds)` (moving via `SetWindowPos` + `RelayoutChildren()`), and handle `WM_EXITSIZEMOVE` with `LayoutMath.SnapToEdges` + `BoundsCommitted?.Invoke(snapped)`.

- [ ] **Step 2: Build `RoiCropEditorWindow.xaml` & `.xaml.cs` (Zero-Readback Live Adorner)**
  - Borderless transparent top-level WPF window (`WindowStyle="None"`, `AllowsTransparency="True"`, `Topmost="True"`, `ShowInTaskbar="False"`, `Background="#01000000"`) positioned directly over `stageScreenRect` (note: this transient selection adorner is completely separate from `NativeOverlayWindowHost` and closes immediately after selection, never touching D3D11 or `WS_EX_LAYERED` on the projection host!).
  - Renders a translucent dark scrim with a clear cutout rectangle around the dragged ROI selection (using `CombinedGeometry` `Exclude` mode), crisp accent border, live `W × H (pct%)` badge, quick preset buttons (`底部对话框 25%`, `底部对话框 30%`, `底部居中 80%×25%`), and action buttons (`确认对话区 ROI`, `设为角色名 ROI`, `取消 (Esc)`).
  - Computes `NormalizedRect?` via `CoordinateMapper.MapStageSelectionToNormalizedCrop(...)`; if `null` (too small or pure black bar), displays an inline amber hint and disables confirm rather than saving an invalid rect (Review Focus #5).

- [ ] **Step 3: Build `GhostGal.sln` Debug & Release to verify 0 warnings, 0 errors**
  - Run: `dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1 && dotnet build GhostGal.sln -c Release --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors across all 7 projects.

- [ ] **Step 4: Commit Task 4**
  - `git add src/GhostGal.App && git commit -m "feat(app): harden overlay host with edge snap and add zero-readback ROI crop editor"`

---

### Task 5: Control Center, Hotkey Recorder, Profile Wiring & Lifecycle Ergonomics (`GhostGal.App`)

**Files:**
- Create: `src/GhostGal.App/Views/ControlCenterWindow.xaml`
- Create: `src/GhostGal.App/Views/ControlCenterWindow.xaml.cs`
- Modify: `src/GhostGal.App/Services/AppLifecycleCoordinator.cs`
- Modify: `src/GhostGal.App/Views/OverlayChromeControl.xaml`
- Modify: `src/GhostGal.App/Views/OverlayChromeControl.xaml.cs`
- Modify: `src/GhostGal.App/Views/TargetPickerWindow.xaml.cs`
- Modify: `src/GhostGal.App/Services/TrayIconService.cs`
- Modify: `src/GhostGal.App/App.xaml.cs`

**Interfaces:**
- Consumes: `ProfileStore`, `AppSettingsStore`, `GameProfile`, `AppSettings`, `HotkeyPresets`, `HotkeyConflictDetector`, `HotkeyFormatter`, `MonitorEnumerator`, `LayoutMath`, `InputForwarder.ExecuteActionBinding`, `RoiCropEditorWindow`, `D3D11ProjectionRenderer.SetCropRect` / `SetDesaturation`
- Produces:
  - `AppLifecycleCoordinator` M2 API:
    - `CurrentSettings` (`AppSettings`), `ActiveProfile` (`GameProfile?`), `CurrentViewMode` (`OverlayViewMode`), `LastHotkeyResults` (`IReadOnlyList<HotkeyRegistrationResult>`)
    - `event Action? RoiCropRequested`, `event Action? ControlCenterRequested`, `event Action<OverlayViewMode>? ViewModeChanged`
    - `TrySwitchViewMode(OverlayViewMode mode)` (returns `false` and fires `RoiCropRequested` if `mode == CroppedStrip && ActiveProfile?.DialogueRoi is null`; saves outgoing mode bounds, clamps & restores incoming mode bounds onto an active monitor work area, updates `Renderer.SetCropRect(...)`, updates `Chrome` mode label)
    - `ApplyDialogueRoi(NormalizedRect? roi, bool switchToCroppedStrip = true)` and `ApplySpeakerRoi(NormalizedRect? roi)` (persists to `ProfileStore`)
    - `UpdateActiveProfile(Func<GameProfile, GameProfile> mutate)` (persists and live-applies `NormalAlpha`, `DodgedAlpha`, `DesaturationAmount`, `ExcludeFromCapture`, `BossKeyHideTargetWindow`, `ActionBindings`, and persistent `"keep-in-place"` warning when `StowStrategy == KeepInPlace && !BossKeyHideTargetWindow`)
    - `SuspendHotkeysForRecording()` / `ApplyHotkeySettings(HotkeyPresetKind preset, IReadOnlyList<HotkeyBinding> bindings)` (saves to `AppSettingsStore`, re-registers on active host, aggregates OS `1409` conflicts under `"hotkey"`)
    - `TeleportToNextCorner()`, `MoveToNextMonitor()`, `StepNormalOpacity(int deltaPercent)`, `ExecuteGameAction(GameActionType action)`
    - Updated `MapStagePointToTargetClient`: passes active `NormalizedRect? crop = CurrentViewMode == OverlayViewMode.CroppedStrip ? ActiveProfile?.DialogueRoi : null` into `CoordinateMapper.MapStageToWindowClient`!
    - Updated `EnterBossHidden()`: if `ActiveProfile?.ActionBindings` defines a bound `BossPauseKey`, dispatches it once via `InputForwarder.ExecuteActionBinding` BEFORE muting & hiding target!
  - `ControlCenterWindow` (Windows 11 Mica/rounded Fluent window synced with `ThemeManager`, zero idle CPU) with 4 clean tabs:
    1. **视图与隐蔽**：`FullVisual` / `CroppedStrip` 切换、打开/清除 ROI 裁切、透明度 `-10% / +10%` 步进与滑块、低饱和度滤镜滑块、防录屏开关、四角瞬移、切换显示器。
    2. **快捷键与预设**：3 套预设一键切换（安全默认 / 小键盘 / F 键）、单键录键交互（点击录键暂停全局热键，按下组合键即时保存，`Esc` 取消，`Backspace` 设为未绑定）、实时重复冲突红框高亮与系统 `RegisterHotKey` 冲突状态标签。
    3. **游戏配置与按键映射**：当前游戏 Profile 状态、收纳策略与 `BossKeyHideTargetWindow` 开关、4 套引擎按键模板一键套用（通用 ADV / Kirikiri / Ren'Py / Unity）、各动作绑定查看/修改。
    4. **安全与诊断**：脱敏诊断日志视图、渲染后端与 WGC 去黄框状态、应急全量还原入口。

- [ ] **Step 1: Extend `AppLifecycleCoordinator` with Profile/Settings persistence, view-mode bounds, cropped click mapping, ergonomics actions, `BossPauseKey`, and `KeepInPlace` warning**
  - Accept optional `profileStorePath` and `settingsStorePath` in `AppLifecycleCoordinator` constructor (defaulting to `%LOCALAPPDATA%\GhostGal\profiles.json` and `settings.json`, enabling isolated temp-directory tests!).
  - Wire `host.BoundsCommitted` to persist active `ModeBounds[CurrentViewMode]`; clamp any loaded `ModeBounds` against `MonitorEnumerator.EnumerateMonitors()` active work areas (Review Focus #3).
  - Persist `ThemeMode` changes from `ThemeManager` into `AppSettingsStore`.
  - Keep `TargetPickerWindow` pre-selecting the matched `GameProfile`'s `StowStrategy` and `ExcludeFromCapture` when the user clicks a previously configured game!

- [ ] **Step 2: Build `ControlCenterWindow.xaml` & `.xaml.cs` and wire Chrome + Tray + `App.xaml.cs`**
  - Add compact `裁切` (toggles `FullVisual` ↔ `CroppedStrip`, or opens ROI editor if no ROI) and `设置` (opens `ControlCenterWindow`) buttons to `OverlayChromeControl.xaml/.cs`.
  - Add `控制中心...` and `四角瞬移` items to `TrayIconService.cs`, and update tooltip text from `GhostGal M1` to `GhostGal`.
  - Wire `RoiCropRequested` and `ControlCenterRequested` in `App.xaml.cs` so both hotkeys, chrome bar, and tray launch `RoiCropEditorWindow` and `ControlCenterWindow` cleanly (and dispose/close them cleanly on `ShutdownCleanly()`).
  - Also clean up M1 minor #5 in `App.xaml.cs`: dispose `_singleInstanceMutex` when `!createdNew` and use `long.TryParse` for `--benchmark-hwnd`.

- [ ] **Step 3: Build Debug & Release to verify 0 warnings, 0 errors**
  - Run: `dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1 && dotnet build GhostGal.sln -c Release --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors across all 7 projects.

- [ ] **Step 4: Commit Task 5**
  - `git add src/GhostGal.App && git commit -m "feat(app): add ControlCenterWindow, hotkey recorder, profile persistence, and M2 ergonomics"`

---

### Task 6: M2 End-to-End Integration Tests, Release Calibration, Red-Line Audit & Verification Report

**Files:**
- Modify: `tests/GhostGal.Platform.Win32.Tests/AppHostIntegrationTests.cs`
- Create: `docs/superpowers/m2/m2-verification-report.md`
- Modify: `README.md`, `README.en.md`, `CHANGELOG.md`

- [ ] **Step 1: Add M2 end-to-end integration tests in `tests/GhostGal.Platform.Win32.Tests/AppHostIntegrationTests.cs`**
  - `M2ProfileRoiCropSwitch_KeepInPlaceWarning_BossPauseKey_AndControlCenterSmoke`:
    1. Attaches `GhostGal.TestDummy` via `KeepInPlace` with `BossKeyHideTargetWindow = false` -> asserts `coordinator.ActiveWarning` contains persistent `KeepInPlace` reminder (Review Focus #5).
    2. Requests `TrySwitchViewMode(OverlayViewMode.CroppedStrip)` when `DialogueRoi == null` -> asserts returns `false`, stays `FullVisual`, and fires `RoiCropRequested` (Review Focus #2).
    3. Applies `DialogueRoi = (0.1, 0.72, 0.8, 0.25)` + switches to `CroppedStrip` -> verifies `CurrentViewMode == CroppedStrip`, saves custom `CroppedStrip` bounds, sets `DesaturationAmount = 0.6f`, triggers `TeleportToNextCorner()`, configures `BossPauseKey = VK_ESCAPE`, enters BossHidden -> verifies Dummy received `VK_ESCAPE` before hide/mute!
    4. Detaches and re-attaches same Dummy -> verifies persisted `DialogueRoi`, `DesaturationAmount`, and `ModeBounds` reload automatically from `profiles.json`!
    5. Opens `ControlCenterWindow` and `RoiCropEditorWindow` on STA thread, cycles Dark/Light theme, verifies zero exceptions on Show/Close.

- [ ] **Step 2: Run full automated verification suite & static red-line audit**
  - Debug & Release full solution build (`GhostGal.sln`, 7 projects): verify `0 warnings`, `0 errors`.
  - `GhostGal.Core.Tests`: verify 100% PASS.
  - `GhostGal.Platform.Win32.Tests`: run full suite on interactive desktop (`OrphanGhostGalProcesses=0`).
  - Static red-line audit: verify ZERO `SendInput` / injection symbols in `src/`, ZERO `ResourceUsage.Staging` / `CopyResource` / `Map` in `src/GhostGal.Capture/`, and `git diff --name-only main..HEAD -- spikes` is empty.

- [ ] **Step 3: Run Release `GhostGal.App.exe --benchmark-hwnd` calibration & write `docs/superpowers/m2/m2-verification-report.md`**
  - Verify Release `Private Working Set` stays within `45–75 MB`, steady multi-core CPU `< 2%`, `PresentErrorCount == 0`, `JournalDeletedOnDetach == true`, `OrphanGhostGalProcesses == 0`.
  - Write sanitized `docs/superpowers/m2/m2-verification-report.md` (explicitly preserving honest separation between Dummy-verified automated checks and `NotExecuted` interactive real-Galgame / visual yellow-border / WDA / multi-monitor gates).
  - Sync `README.md`, `README.en.md`, and `CHANGELOG.md` roadmap & test counts.

- [ ] **Step 4: Independent Whole-Branch Pro Code Review & ONE TDD Fix Pass**
  - Dispatch fresh independent `pro` reviewer across `main..HEAD` against all 5 Review Focus items and Global Constraints; fix any Critical/Important finding via TDD, re-verify full suite green, commit locally on `feat/m2-crop-profiles-ergonomics`, and present M2 handoff!
