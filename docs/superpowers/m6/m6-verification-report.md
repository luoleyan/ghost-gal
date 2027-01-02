# GhostGal M6 (`v0.6.0`) Verification & Real-Game Telemetry Report

- **Branch**: `feat/m6-immersion-cache-quickattach`
- **Base Commit**: `42f471f` (`main`)
- **Plan**: [2027-01-02-m6-immersion-cache-quickattach.md](../plans/2027-01-02-m6-immersion-cache-quickattach.md)
- **Target Framework**: `.NET 10 LTS` (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`)
- **Red-Line Scope**: Strictly zero injection, zero global hook, zero memory reading, zero Layer 1 GPU→CPU readbacks, zero API key / local path persistence.

---

## 1. Delivered Scope (M6-1 ~ M6-6)

1. **M6-1 — Per-Game WASAPI Volume Control + Crash-Safe Recovery**
   - Added `IProcessAudioController.TrySetProcessVolume` / `WasapiProcessAudioController.TrySetProcessVolume` targeting the attached game's PID only.
   - Added `MutationKey.AudioVolume` and `OriginalAudioVolume` to `RecoveryJournal` with fail-closed write-ahead `Intent → Applied → Restored` transitions (`TargetWindowStower.SetManualAudioVolume` / `RestoreFromJournal`).
   - Added per-game `TargetVolume` persistence (`0%–100%` or `null` for original level), tray volume preset submenu (`原音量 / 10% / 25% / 50% / 75% / 100%`), and Control Center slider + one-click reset.
2. **M6-2 — Zero-Readback GPU Dimming & Privacy Blur**
   - Extended `CropBlit.hlsl` `FilterParams` (`x=Desaturation`, `y=Dimming [0..0.75]`, `z=PrivacyBlur [0..1]`, `w=TexelScale`) using a 9-tap Gaussian-weighted pixel shader pass with zero staging textures or CPU readbacks.
   - Added live preview + debounced persistence sliders in Control Center.
3. **M6-3 — Persistent Per-Game LRU Translation Cache**
   - Added `PersistentTranslationCacheStore` (`%LOCALAPPDATA%\GhostGal\cache\<safeKey>.json`, capped at 2,000 entries, atomic temp-file swap, path-traversal guard, `.corrupt.*` backup, sanitized warnings, zero keys/paths).
   - Wired debounced flush (2s) with serialized I/O generation gating, clean detach/dispose flush, and one-click clear + cache stats in Control Center and sanitized diagnostic bundle.
4. **M6-4 — Smart Target Picker, Engine Heuristics & Quick Reconnect**
   - Added read-only `EngineHeuristicDetector` (window class + executable filename only; includes real-game-verified `CatSystem2` / `CoreSystem2` preset and excludes `#32770` Win32 modal dialogs).
   - Added saved-profile & last-attached pinning in `TargetPickerWindow`, plus one-click Quick Reconnect in tray and picker strictly gated by `HasUnresolvedJournal()` and UIPI (`!IsElevatedOrInaccessible`).
5. **M6-5 — 4th Disguise Skin (`SpreadsheetLog`), Speaker Colorization & Markdown Export**
   - Added `DisguiseSkinKind.SpreadsheetLog` (`ops-metrics-2027.xlsx` monospace telemetry grid), WCAG-checked deterministic `SpeakerColorPalette`, quick skin-cycle button + `CycleDisguiseSkin` hotkey, and `.md` Markdown transcript export.
6. **M6-6 — Static-Scene WGC Refresh, Manual Force OCR Rescan & OCR Noise Filter**
   - Added `WgcCaptureSession.RequestFreshFrame()` (recreates `Direct3D11CaptureFramePool` + `GraphicsCaptureSession` under `_stateLock` with `_poolGeneration` guard so Win11 DWM emits an immediate snapshot on 100% static windows).
   - Added `RoiDiffSampler.RequestForceSample()`, `ForceOcrRescan` hotkey + quick button, and per-game literal OCR noise filtering (`StripOcrControlSymbols` + up to 50 custom terms, zero regex ReDoS).

---

## 2. Build, Automated Test & Static Audit Evidence (Post-Review Final Run)

| Verification Gate | Command / Scope | Result |
|---|---|---|
| Debug Build | `dotnet build GhostGal.sln -c Debug --disable-build-servers --no-restore -m:1` | **PASS** (0 warnings, 0 errors) |
| Release Build | `dotnet build GhostGal.sln -c Release --disable-build-servers --no-restore -m:1` | **PASS** (0 warnings, 0 errors) |
| Single-File Publish | `dotnet publish src/GhostGal.App/GhostGal.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true ...` | **PASS** (0 warnings, 0 errors) |
| `GhostGal.Core.Tests` | `dotnet test tests/GhostGal.Core.Tests/... -c Debug --no-build` | **PASS (99 / 99)** |
| `GhostGal.OcrAndTranslate.Tests` | `dotnet test tests/GhostGal.OcrAndTranslate.Tests/... -c Debug --no-build` | **PASS (20 / 20)** |
| `GhostGal.Platform.Win32.Tests` | `dotnet test tests/GhostGal.Platform.Win32.Tests/... -c Debug --no-build` (live interactive desktop) | **PASS (69 / 69)** |
| **Total Automated Suite** | All 3 test assemblies | **188 / 188 PASS (0 failed, 0 skipped)** |
| Static Red-Line Audit (`src/`) | Forbidden APIs (`ReadProcessMemory`, `WriteProcessMemory`, `SetWindowsHookEx`, `GetAsyncKeyState`, `SendInput`, `GWLP_HWNDPARENT`, `VirtualAllocEx`, `CreateRemoteThread`, `LoadLibrary`) | **PASS (0 violations)** |
| Layer 1 Zero-Readback (`D3D11ProjectionRenderer.cs`) | No `ResourceUsage.Staging`, `CopyResource`, `CopySubresourceRegion`, `.Map(` | **PASS (0 matches)** |
| Phase 0 Isolation | `git diff main -- spikes/` | **PASS (0 lines changed)** |

---

## 3. Release Layer 1 Performance Benchmark (`GhostGal.TestDummy`)

- **Configuration**: Post-polish Release build (`GhostGal.App.exe --benchmark-hwnd`), `.NET 10.0.16`, OS Build `26300`, `DirectComposition` backend, interactive Windows 11 desktop.
- **Presents**: `98` frames / `0` present errors (`0` black-flash errors).
- **Private Working Set (PWS)**: **`69.92 MB`** (within `45–75 MB` target budget).
- **Steady Multi-Core CPU**: **`1.07%`** (well below `< 2%` target budget).
- **GC Heap**: `7.43 MB`.
- **Clean Detach Recovery**: `JournalDeletedOnDetach = true`.

---

## 4. Sanitized Real-Game Telemetry (Non-Destructive Probe)

All file paths and personal identifiers are redacted.

### 4.1 Standalone Visual Novel Sample (`CatSystem2` Engine)
- **Target Characteristics**: Window class `CoreSystem2`, `144 DPI` (`150%` scale), `TitlebarOffsetY=67`, `BorderOffsetX=2`.
- **Baseline Stow Findings**:
  - `ZBottomAndHideTaskbar`: Sustained **`51.26 FPS`** (`206` frames, `0` errors).
  - `OffscreenAndHideTaskbar`: Froze after `1` frame (confirms `ZBottomAndHideTaskbar` default strategy).
  - `OcrPreprocessMode.HighContrast`: Improved noisy stylized UI recognition (`DATA LO 厶 0` → `DATA LOAD`, latency `65 ms → 51 ms`).
- **Post-M6 Verification**:
  - `EngineHeuristicDetector`: Matched `CatSystem2` (`IsConfident = true`).
  - GPU Dimming (`35%`) + Privacy Blur (`45%`): `136` presents / `0` errors.
  - Per-Game WASAPI Volume: `1.00 → 0.35`, survived Boss Key mute/unmute (`0.35` preserved), restored identically to `1.00` on detach.
  - Static-Scene TextDisguise Entry + Manual `ForceOcrRescan`: Both captured immediately (`true` / `true`).
  - Recovery Snapshot: `SnapshotRestoredIdentically = true`.

### 4.2 Static Modal Window Sample (`#32770` Win32 Dialog, Steam DRM Prompt)
- **Target Characteristics**: Direct exe invocation without Steam launcher triggered `#32770` modal error dialog (`144 DPI`, 100% static surface with zero DWM dirty rects).
- **Findings**:
  - `EngineHeuristicDetector`: Correctly refused misclassification (`UniversalAdv`, `IsConfident = false`).
  - Caught real Win11 DWM limitation where `FramePool.Recreate` alone emits `0` frames on a static window; fixed in `5e52b66` by recreating `FramePool` + `GraphicsCaptureSession`.
  - Post-fix verification: `InitialStaticTextDisguiseCaptured = true`, `ForceOcrRescanCaptured = true`, `PresentsWithDimAndBlur = 1 / 0 errors`, `SnapshotRestoredIdentically = true`.
- **Full KirikiriZ Live Gameplay Window (`TVPMainWindow`)**: **NotExecuted** in automated probe because SteamStub DRM requires launching the game via Steam client (`开始游戏` / `steam://rungameid/...`) rather than spawning the `.exe` directly.

---

## 5. Independent Whole-Branch Code Review Closure

An independent Pro reviewer audited `42f471f..5e52b66` in a fresh read-only context and reported **1 Critical**, **7 Important**, **13 Minor**, and **4 Declined to judge** items. Two Minor items with direct user-facing / privacy impact (I8: raw path in cache load warning; I9: `cs2.exe` false-positive engine detection) were promoted into the single TDD fix pass. All **10** Critical + Important items were reproduced with failing tests first and verified GREEN:

| ID | Severity | Summary | Covering Test (RED → GREEN) |
|---|---|---|---|
| C1 | Critical | `AppLifecycleCoordinator.Dispose()` disposed `_cacheFlushTimer` before `DetachAndRestore()` and lacked timer disposal guard/drain | `Coordinator_Dispose_CompletesFullDetachAndFlushesCacheWithoutObjectDisposedException`, `Coordinator_Dispose_FlushesDirtyCacheOnDetachWithoutTimerRace` |
| I1 | Important | Cache flush cleared `_translationCacheDirty` before `Save()` outside an I/O lock, losing dirty entries on `IOException` and allowing stale-save resurrection after clear | `Coordinator_ClearCache_InvalidatesPendingTimerFlushAndRetainsDirtyOnSaveFailure` |
| I2 | Important | `TranslationCoordinator` wrote late/cancelled primary & manual-retranslate results into LRU cache before checking generation/cancellation | `TranslationCoordinator_CancelledInFlightResult_DoesNotPolluteCacheAfterSwitch`, `TranslationCoordinator_CancelledManualRetranslate_DoesNotPolluteCacheAfterSwitch` |
| I3 | Important | `WgcCaptureSession.RequestFreshFrame()` lacked `_poolGeneration` guard, `_item.Size` refresh, `LastBorderlessStatus` update, and safe nulling on failure | `WgcRequestFreshFrame_RefreshesLastBorderlessStatusAndHandlesClosedWindowGracefully` |
| I4 | Important | `ForceOcrRescan()` ignored `RequestFreshFrame()` failure, left `_manualRescanBannerPending` stale on errors/transitions, and misreported empty OCR as unchanged | `ForceOcrRescan_EmptyOcrResult_ShowsNoTextBannerInsteadOfUnchanged` |
| I5 | Important | `ControlCenterWindow` leaked `_pendingVolumeCommit` across game switches/detach and blocked Reset Volume label update during pending slider debounce | `ControlCenter_ResetVolume_UpdatesLabelImmediatelyEvenDuringPendingSliderDebounce` |
| I6 | Important | `TargetWindowStower.SetManualAudioVolume/Mute` mutated audio unjournaled on corrupt journal and falsely downgraded multi-session partial failures to `DegradedNoEffect` | `SetManualAudioVolume_CorruptJournalOnDisk_FailsClosedWithoutMutatingAudio`, `SetManualAudioVolume_MultiSessionPartialFailure_RetainsIntentInsteadOfDegradedNoEffect` |
| I7 | Important | `SetTargetVolume(null)` cleared `TargetVolume` even when WASAPI failed; `Attach()` silently ignored failed saved-volume apply | `SetTargetVolumeNull_WhenRestoreFails_DoesNotClearProfileTargetVolume`, `Coordinator_Attach_LogsWarningWhenSavedTargetVolumeCannotBeApplied` |
| I8 | Important (re-graded) | `PersistentTranslationCacheStore.Load()` exposed raw local file path in `ex.Message` warning | `PersistentTranslationCacheStore_LoadIoFailureWarning_SanitizesLocalPath` |
| I9 | Important (re-graded) | `EngineHeuristicDetector` matched `exe.Contains("cs2")`, misclassifying Counter-Strike 2 (`cs2.exe`) as `CatSystem2` | `EngineHeuristicDetector_DoesNotMisclassifyCounterStrike2AsCatSystem2` |

---

## 6. Full-Process Style, Layout, Interaction, Function & Performance Walkthrough Closure

Live 150%-DPI Dark & Light visual rendering across `TargetPickerWindow`, all 5 `ControlCenterWindow` tabs, and all 4 `StealthTextView` disguise skins (compact `480×250` + expanded drawer `620×310`) caught and closed 11 additional visual, layout, shader, UX, and performance issues:

1. **Long-Title Hard Clipping (`TargetPickerWindow.xaml`)**: Replaced fixed-`MaxWidth` horizontal `StackPanel` with 2-column `Grid (Auto / *)` so long titles cleanly ellipsize before right-side pills at any width/DPI.
2. **Selected Tab Pill Right-Border Clipping (`GhostGalStyles.xaml`, `ControlCenterWindow.xaml.cs`)**: Replaced legacy WPF `TabPanel` with horizontal `StackPanel` and refined `TabIndicatorPill` alignment; added `Padding="0,0,8,4"` on scrollable tabs for crisp scrollbar breathing room.
3. **SpreadsheetLog Table Alignment & Straight Dividers (`StealthTextView.xaml/.cs`)**: Enabled `Grid.IsSharedSizeScope` (`SharedSizeGroup="PrefixCol"`) for vertical column alignment across all skins, and square bottom dividers (`CornerRadius=0`) on non-latest spreadsheet rows.
4. **Aspect-Compensated 9-Tap GPU Privacy Blur (`CropBlit.hlsl`, `D3D11ProjectionRenderer.cs`)**: Added `SourceMetrics (1/srcW, 1/srcH)` to `CropParamsCBuffer` so 9-tap Gaussian blur remains isotropic on 16:9 / ultrawide windows with zero extra readbacks.
5. **Dynamic Hotkey Tooltips (`StealthTextView.xaml.cs`, `AppLifecycleCoordinator.cs`)**: `BtnRescan` and `BtnCycleSkin` tooltips now reflect the active hotkey preset instead of hardcoded chords.
6. **Zero-Stutter Cache Stats Updates (`ControlCenterWindow.xaml.cs`)**: Replaced full `RefreshAll()` on `CacheStatsChanged` with lightweight `RefreshCacheStatsOnly()`, eliminating per-translation disk reads, WinRT COM enumeration, and list rebuilds.
7. **Un-Boss WGC Deduplication (`AppLifecycleCoordinator.cs`)**: Removed redundant `RequestFreshFrame()` immediately after `ResumeAsync()` in `ExitBossHiddenAsync()`.
8. **Post-Recovery Picker Refresh (`TargetPickerWindow.xaml.cs`)**: `OnRecoverJournalClick` now calls `RefreshCandidateList()` so `QuickReconnectBanner` appears immediately after recovery.
9. **Tray Journal-Blocked & BossHidden Consistency (`App.xaml.cs`, `TrayIconService.cs`)**: Displays explicit `"一键重连已暂停（请先安全恢复）"` when blocked by `active-session.json` and disables volume menu while `BossHidden`.
10. **Markdown Escape & Export Count Consistency (`DialogueHistorySearchFilter.cs`, `StealthTextView.xaml.cs`)**: Escapes `\` before `|` in Markdown cells and reports actual exported row counts across collapsed/expanded drawer states.
11. **Live Unset-Volume Anchor & Draft Isolation (`ControlCenterWindow.xaml.cs`, `AppLifecycleCoordinator.cs`)**: Anchors unset `SliderTargetVolume` to live WASAPI volume instead of snapping to `100%`, and clears `_hasUnsavedOcrNoiseDraft` / `_hasUnsavedDisguiseTitleDraft` on game switch/detach.

---

## 7. Explicitly Unexecuted / Out-of-Scope Verification Boundaries (`NotExecuted`)

- **Live Steam-launched KirikiriZ (`TVPMainWindow`) gameplay session**: `NotExecuted` (requires user launching via Steam client).
- **Live multi-session WASAPI hardware / Bluetooth headset switch / non-default audio endpoint transitions**: `NotExecuted` on physical hardware (single-session live WASAPI verified on `CatSystem2` + multi-session partial-failure fail-closed logic verified via unit/integration tests).
- **Human visual inspection**: Perceptual aesthetics of `CropBlit.hlsl` dimming/blur, `SpreadsheetLog` at 125%/150% DPI, Dark/Light theme transitions, and physical yellow-border absence on Win10/Win11 displays require human desktop review.
- **Real OBS / Teams / Discord screen-share exclusion test**: `NotExecuted` (requires live external capture software).
