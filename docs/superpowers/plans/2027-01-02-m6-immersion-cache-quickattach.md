# M6 (`v0.6.0`): Immersion Audio/Shader Controls, Persistent Translation Cache & Smart Quick-Attach Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver M6 (`v0.6.0`) combining per-game WASAPI volume control with write-ahead crash recovery, zero-readback GPU dimming & 9-tap privacy blur, persistent per-game LRU translation cache, smart profile-first target picker with read-only engine heuristics (including real-verified `CatSystem2` / `CoreSystem2`) & one-click reconnect, a 4th `SpreadsheetLog` office disguise skin with speaker semantic coloring & Markdown export, and static-scene WGC refresh + `ForceOcrRescan` + OCR noise filtering.

**Architecture:** All pure logic (volume/filter/noise profile models, read-only engine heuristics, candidate priority sorting, `PersistentTranslationCacheStore`, `SpeakerColorPalette`, Markdown transcript formatting, and new hotkey actions) lives strictly in zero-Win32 `GhostGal.Core`. `GhostGal.Platform.Win32` adds `ISimpleAudioVolume.SetMasterVolume` and write-ahead `MutationKey.AudioVolume` recovery; `GhostGal.Capture` extends `CropBlit.hlsl` `FilterParams.yzw` strictly in the pixel shader (zero Layer 1 readbacks) and adds static-scene `WgcCaptureSession.RequestFreshFrame()` + `RoiDiffSampler.RequestForceSample()`; `GhostGal.App` integrates coordinator lifecycle, tray quick actions, `StealthTextView`, `TargetPickerWindow`, and `ControlCenterWindow`.

**Tech Stack:** C# `.NET 10 LTS` (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`), `CsWin32`, `Vortice.Direct3D11`/`DXGI`/`D3DCompiler`, WinRT WGC/OCR, WPF Fluent UI, `xUnit`.

**Spec:** `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` + baseline real-game probe findings (`Nekopara Vol.3` `CoreSystem2` + `GINKA` static-frame WGC behavior, 2027-01-02).

## Global Constraints

- Target framework: `net10.0-windows10.0.26100.0` with `SupportedOSPlatformVersion=10.0.19041.0`; `GhostGal.Core` stays pure `net10.0` with zero Win32/WPF dependencies.
- Zero-Injection red line: `src/` contains zero DLL injection, DX/Vulkan hooks, `ReadProcessMemory`/`WriteProcessMemory`, `SetWindowsHookEx`, `GetAsyncKeyState`, `SendInput`, or `GWLP_HWNDPARENT`; engine heuristics read ONLY `ClassName` and `ProcessName`.
- Layer 1 zero-readback red line: `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` contains zero `ResourceUsage.Staging`, `CopyResource`, `CopySubresourceRegion`, or `Map`; all GPU dimming and privacy blur execute purely in `CropBlit.hlsl`.
- Fail-closed write-ahead crash recovery: `MutationKey.AudioVolume` writes `Intent` atomically before `SetMasterVolume`, marks `Applied` / `Restored` / `DegradedNoEffect` via read-back, restores `OriginalAudioVolume` on detach/crash recovery, and never deletes `active-session.json` while `RestoreUncertain`.
- Zero idle CPU & zero secret/path leaks: no background polling timers; persistent cache files sanitize `profileKey` against path traversal and store zero API keys or local paths; `LastAttachedExeName` stores sanitized filename only; `spikes/` remains read-only.
- License metadata: `GhostGal.App.csproj` `<Version>0.6.0</Version>` and `<Copyright>Copyright (c) 2026 GhostGal Contributors (MITNC-1.1)</Copyright>`; Debug, Release, and single-file publish must compile with **0 warnings, 0 errors**.

## Review Focus

1. **Static-scene `TextDisguise` & `ForceOcrRescan` race/freeze:** On a completely static ADV window (like `#32770` or non-animated Galgame CG), WGC emits 0 frames after session start; verify `RequestFreshFrame()` safely handles paused/disposed/resized sessions without deadlocking `_stateLock` or firing callbacks after `Pause()`.
2. **Volume vs Boss Key Mute interaction:** User sets target game volume to `25%`, triggers Boss Key (mutes), un-bosses (must unmute AND keep `25%`), then detaches or crashes (must restore `OriginalAudioVolume` e.g. `100%` and original mute state).
3. **Persistent cache path traversal & corrupt JSON resilience:** Malicious or corrupted `profileKey` (e.g. `..\secrets.bin`) or truncated cache JSON must never escape `%LOCALAPPDATA%\GhostGal\cache\` or crash attach/translation; corrupted files are backed up as `.corrupt.*` and treated as empty cache.
4. **Quick Reconnect vs Unresolved Recovery Journal:** Clicking or showing Quick Reconnect must remain strictly blocked whenever `active-session.json` is unresolved or target is UIPI-elevated; must never auto-attach silently.
5. **OCR Noise Filter safety:** Stripping control symbols or user custom noise terms must never throw on regex metacharacters (`[`, `(`, `*`, `\`), must remain bounded (max 50 terms), and must not erase legitimate dialogue when noise terms are empty or whitespace.

---

### Task 1: Core M6 Domain Models, Engine Heuristics, Candidate Sorting, Persistent Cache & OCR Noise Filter (`GhostGal.Core`)

**Files:**
- Modify: `src/GhostGal.Core/Recovery/RecoveryModels.cs`
- Modify: `src/GhostGal.Core/Profiles/ProfileModels.cs`
- Create: `src/GhostGal.Core/Profiles/EngineHeuristicDetector.cs`
- Create: `src/GhostGal.Core/Profiles/CandidateSortOrder.cs`
- Modify: `src/GhostGal.Core/Ocr/OcrModels.cs`
- Modify: `src/GhostGal.Core/Ocr/DialogueStabilizer.cs`
- Modify: `src/GhostGal.Core/Ocr/DialogueHistorySearchFilter.cs`
- Modify: `src/GhostGal.Core/Hotkeys/HotkeyModels.cs`
- Modify: `src/GhostGal.Core/Theming/ThemeModels.cs`
- Modify: `src/GhostGal.Core/Translation/TranslationModels.cs`
- Create: `src/GhostGal.Core/Translation/PersistentTranslationCacheStore.cs`
- Modify: `src/GhostGal.Core/Translation/TranslationCoordinator.cs`
- Modify: `src/GhostGal.Core/Diagnostics/DiagnosticBundleBuilder.cs`
- Test: `tests/GhostGal.Core.Tests/M6CoreFeaturesTests.cs`

**Interfaces:**
- Produces:
  - `MutationKey.AudioVolume`
  - `GameEnginePreset.CatSystem2`, `GameProfile.{TargetVolume, DimmingAmount, PrivacyBlurAmount, StripOcrControlSymbols, OcrNoiseTerms}`, `AppSettings.{LastAttachedProfileKey, LastAttachedExeName}`
  - `EngineHeuristicDetector.Detect(string? className, string? exeFileName) -> EngineDetectionHint`
  - `CandidateSortOrder.OrderCandidates<T>(...)`
  - `DisguiseSkinKind.SpreadsheetLog`, `DialogueStabilizer.ApplyNoiseFilter(...)`, `DialogueHistorySearchFilter.FormatMarkdownTranscript(...)`
  - `HotkeyAction.CycleDisguiseSkin`, `HotkeyAction.ForceOcrRescan`
  - `SpeakerColorPalette.Resolve(string? speaker, ResolvedTheme theme) -> RgbColor`
  - `PersistentTranslationCacheStore(string cacheDir, int maxEntries = 2000)` (`Load`, `Save`, `Delete`)
  - `TranslationCoordinator.{CacheEntryCount, CacheHitCount, ExportCacheSnapshot, LoadCacheSnapshot, CacheMutated}`

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Core.Tests/M6CoreFeaturesTests.cs`** covering all new models, Review Focus #3 (path traversal + corrupt cache backup) and #5 (noise filter literal matching + bounds), CatSystem2/Kirikiri/`#32770` heuristics, candidate sorting, speaker WCAG contrast, Markdown export, and hotkey preset zero-conflict checks.
- [ ] **Step 2: Run `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --disable-build-servers --no-restore -m:1`** — Expected: FAIL (compile error: missing M6 types/members).
- [ ] **Step 3: Implement all Task 1 Core types and extensions cleanly** (zero Win32/WPF deps, full backward compatibility with M1–M5 JSON files).
- [ ] **Step 4: Run `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --disable-build-servers --no-restore -m:1`** — Expected: ALL PASS, 0 warnings, 0 errors.
- [ ] **Step 5: Commit `feat(core): add M6 volume/filter models, engine heuristics, persistent cache, and OCR noise filter`**.

---

### Task 2: Win32 Per-Process Volume Control & Fail-Closed Write-Ahead Recovery (`GhostGal.Platform.Win32`)

**Files:**
- Modify: `src/GhostGal.Platform.Win32/ProcessAudioController.cs`
- Modify: `src/GhostGal.Platform.Win32/TargetWindowStower.cs`
- Test: `tests/GhostGal.Platform.Win32.Tests/M6AudioVolumeRecoveryTests.cs`

**Interfaces:**
- Consumes: `MutationKey.AudioVolume`, `OriginalWindowSnapshot.OriginalAudioVolume`
- Produces:
  - `IProcessAudioController.TrySetProcessVolume(int targetPid, float volume01)`
  - `TargetWindowStower.SetManualAudioVolume(int pid, float? targetVolume01, string journalPath, IProcessAudioController audio) -> bool`
  - `TargetWindowStower.RestoreFromJournal` handling `MutationKey.AudioVolume`

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Platform.Win32.Tests/M6AudioVolumeRecoveryTests.cs`** covering Review Focus #2 (custom volume + Boss Key mute/unmute + crash recovery restoring `OriginalAudioVolume`, unrelated PID untouched, failed volume restore keeping journal fail-closed).
- [ ] **Step 2: Run filtered test** — Expected: FAIL (missing `TrySetProcessVolume` / `SetManualAudioVolume`).
- [ ] **Step 3: Implement `TrySetProcessVolume` in `WasapiProcessAudioController` and `SetManualAudioVolume` + `AudioVolume` recovery in `TargetWindowStower`**.
- [ ] **Step 4: Run `M6AudioVolumeRecoveryTests`** — Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit `feat(win32): add WASAPI per-process volume control and write-ahead AudioVolume recovery`**.

---

### Task 3: GPU Dimming + 9-Tap Privacy Blur Shader & Static-Scene WGC Refresh / `ForceOcrRescan` (`GhostGal.Capture`)

**Files:**
- Modify: `src/GhostGal.Capture/Shaders/CropBlit.hlsl`
- Modify: `src/GhostGal.Capture/D3D11ProjectionRenderer.cs`
- Modify: `src/GhostGal.Capture/WgcCaptureSession.cs`
- Modify: `src/GhostGal.Capture/RoiDiffSampler.cs`
- Test: `tests/GhostGal.Platform.Win32.Tests/M6CaptureFilterAndRescanTests.cs`

**Interfaces:**
- Produces:
  - `D3D11ProjectionRenderer.{DimmingAmount, PrivacyBlurAmount, SetDimming(float), SetPrivacyBlur(float)}`
  - `WgcCaptureSession.RequestFreshFrame() -> bool`
  - `RoiDiffSampler.RequestForceSample()`

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Platform.Win32.Tests/M6CaptureFilterAndRescanTests.cs`** covering GPU shader compilation & rendering with `Dimming`/`PrivacyBlur`, Review Focus #1 (static Dummy frame triggers immediate OCR callback via `RequestFreshFrame` + `RequestForceSample`, and `RequestFreshFrame` is a safe no-op when paused/disposed), and zero-readback static guard on `D3D11ProjectionRenderer.cs`.
- [ ] **Step 2: Run filtered test** — Expected: FAIL.
- [ ] **Step 3: Implement `CropBlit.hlsl` dimming + 9-tap blur, `D3D11ProjectionRenderer` setters, `WgcCaptureSession.RequestFreshFrame()`, and `RoiDiffSampler.RequestForceSample()`**.
- [ ] **Step 4: Run `M6CaptureFilterAndRescanTests`** — Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit `feat(capture): add zero-readback GPU dimming/blur and static-scene WGC refresh rescan`**.

---

### Task 4: Coordinator Lifecycle, Persistent Cache Wiring, Tray Quick Actions & `0.6.0` Version Bump (`GhostGal.App` Services)

**Files:**
- Modify: `src/GhostGal.App/GhostGal.App.csproj` (`<Version>0.6.0</Version>`, `AssemblyVersion`/`FileVersion` `0.6.0.0`)
- Modify: `src/GhostGal.App/Services/AppLifecycleCoordinator.cs`
- Modify: `src/GhostGal.App/Services/TrayIconService.cs`
- Modify: `src/GhostGal.App/App.xaml.cs`
- Test: `tests/GhostGal.Platform.Win32.Tests/M6CoordinatorLifecycleTests.cs`

**Interfaces:**
- Consumes: Task 1–3 APIs
- Produces:
  - `AppLifecycleCoordinator.{CurrentTargetVolume, SetTargetVolume, SetDimming, SetPrivacyBlur, CycleDisguiseSkin, ForceOcrRescan, UpdateOcrNoiseFilter, ClearActiveGameTranslationCache, CacheEntryCount, CacheHitCount, FindReconnectableLastCandidate, QuickReconnectLastGame}`
  - `TrayIconService` quick reconnect, target volume presets submenu, skin cycle, and force rescan events.

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Platform.Win32.Tests/M6CoordinatorLifecycleTests.cs`** covering persistent cache persistence across coordinator instances, static-scene `TextDisguise` entry & `ForceOcrRescan`, `CycleDisguiseSkin`, `SetTargetVolume` + detach restore, noise filter wiring, and Review Focus #4 (quick reconnect blocked by unresolved journal or UIPI).
- [ ] **Step 2: Run filtered test** — Expected: FAIL.
- [ ] **Step 3: Implement coordinator, tray, and `App.xaml.cs` wiring + bump `GhostGal.App.csproj` to `0.6.0`**.
- [ ] **Step 4: Run `M6CoordinatorLifecycleTests`** — Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit `feat(app): wire M6 volume, GPU filters, persistent cache, quick reconnect, and rescan lifecycle`**.

---

### Task 5: Fluent UI Upgrades — `StealthTextView`, `TargetPickerWindow`, and `ControlCenterWindow` (`GhostGal.App` Views)

**Files:**
- Modify: `src/GhostGal.App/Views/StealthTextView.xaml` & `.xaml.cs`
- Modify: `src/GhostGal.App/Views/TargetPickerWindow.xaml` & `.xaml.cs`
- Modify: `src/GhostGal.App/Views/ControlCenterWindow.xaml` & `.xaml.cs`
- Test: `tests/GhostGal.Platform.Win32.Tests/M6UiIntegrationTests.cs`

**Interfaces:**
- Consumes: Task 1–4 APIs (`SpreadsheetLog`, `SpeakerColorPalette`, `FormatMarkdownTranscript`, `EngineHeuristicDetector`, `CandidateSortOrder`, `CycleDisguiseSkin`, `ForceOcrRescan`, `SetTargetVolume`, `SetDimming`, `SetPrivacyBlur`, `UpdateOcrNoiseFilter`, `ClearActiveGameTranslationCache`, `FindReconnectableLastCandidate`).

- [ ] **Step 1: Write failing STA UI tests in `tests/GhostGal.Platform.Win32.Tests/M6UiIntegrationTests.cs`** verifying `SpreadsheetLog` rendering, Dark/Light speaker contrast, `.md` export, `TargetPickerWindow` saved-profile pinning + engine badge + quick-reconnect journal block, and `ControlCenterWindow` M6 controls.
- [ ] **Step 2: Run filtered test** — Expected: FAIL.
- [ ] **Step 3: Implement XAML & code-behind upgrades across `StealthTextView`, `TargetPickerWindow`, and `ControlCenterWindow`** (strictly using `SetResourceReference` for dynamic theme brushes and zero idle timers).
- [ ] **Step 4: Run `M6UiIntegrationTests`** — Expected: PASS, 0 warnings.
- [ ] **Step 5: Commit `feat(ui): add SpreadsheetLog skin, smart profile picker, volume/filter sliders, and OCR noise/cache UI`**.

---

### Task 6: Full Verification, Release Calibration, Non-Destructive Real-Game Retest, Independent Pro Review & M6 Report

**Files:**
- Create: `docs/superpowers/m6/m6-verification-report.md`

- [ ] **Step 1:** Run full Debug/Release/Single-File publish builds (`0` warnings, `0` errors) and all 3 automated test suites (`Core.Tests`, `OcrAndTranslate.Tests`, `Platform.Win32.Tests`).
- [ ] **Step 2:** Run Release Layer 1 PWS/CPU benchmark against `GhostGal.TestDummy`.
- [ ] **Step 3:** Run non-destructive real-game verification on `Nekopara Vol.3` (`CoreSystem2`) & `GINKA` (`#32770` static capture verification) confirming M6 volume set/restore, GPU dim/blur 0-error present, static-scene `TextDisguise` immediate capture + `ForceOcrRescan`, and `SnapshotRestoredIdentically = true`.
- [ ] **Step 4:** Dispatch independent `research` reviewer (`Model: "pro"`) over `git merge-base main HEAD..HEAD` with Review Focus & ledger rulings; fix all Critical/Important findings via RED→GREEN TDD and re-run full suite.
- [ ] **Step 5:** Write sanitized `docs/superpowers/m6/m6-verification-report.md`, commit cleanly, clean up `.superpowers/sdd/2027-01-02-m6-immersion-cache-quickattach/`, and present finish-branch options.
