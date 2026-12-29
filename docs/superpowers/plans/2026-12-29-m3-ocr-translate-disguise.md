# GhostGal M3 Text Disguise, Event-Driven OCR & Async Translation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use `superpowers:executing-plans` (inline native execution) or `superpowers:subagent-driven-development` to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver the **GhostGal M3** milestone (Layer 2) on top of the merged M2 baseline (`main` @ `46727b5`): an isolated text-mode-only 8Hz ROI grayscale L1 diff sampler with 200ms steady-state debounce, dual horizontal-ADV OCR (`WinRtOcrEngine` built-in + lazy-loaded / 60s-idle-unloaded `OnnxOcrEngine` with RapidOCR `PP-OCRv5`/`PP-OCRv4` support and ModelScope/GitHub/offline SHA-256 model manager), DPAPI-encrypted pluggable async translation (`OriginalOnly`, OpenAI-compatible, DeepL, Ollama) with latest-wins cancellation and 7-part context-aware caching, 3 WPF office disguise skins (`Terminal`, `IdeComment`, `MinimalReader`) hosted inside the existing Win32 `WS_EX_LAYERED` container, local dialogue history, and `Peek Visual` flash-and-click toggle.

**Architecture:** All pure domain state machines, 7-part translation cache & latest-wins coordinator, horizontal ADV `DialogueStabilizer`, grayscale L1 diff/debounce math, pure-C# PP-OCR pre/post processing helpers, and `PeekVisualController` live in `GhostGal.Core` (`net10.0`, zero Win32/WPF/ONNX dependencies). `GhostGal.Platform.Win32` adds zero-NuGet native Win32 DPAPI (`CryptProtectData` / `CryptUnprotectData`, `CurrentUser`) secret storage. `GhostGal.Capture` keeps `D3D11ProjectionRenderer.cs` strictly zero-readback and adds a separate opt-in `RoiDiffSampler` active *only* during `OverlayViewMode.TextDisguise`. A new `GhostGal.OcrAndTranslate` project encapsulates WinRT OCR, lazy ONNX PP-OCR (`Microsoft.ML.OnnxRuntime` CPU-only), model management, and HTTP translation providers. `GhostGal.App` mounts `StealthTextView` as Child 3 WPF `HwndSource` inside `NativeOverlayWindowHost` (preserving zero `AllowsTransparency` / zero `CS_OWNDC` on the overlay container), wires `PeekVisual` and Boss Key cancellation into `AppLifecycleCoordinator`, and adds an **OCR & 翻译** tab in `ControlCenterWindow`.

**Tech Stack:** C# / `.NET 10 LTS` (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`), `Microsoft.Windows.CsWin32`, `Vortice.Direct3D11` / `DXGI` / `D3DCompiler`, WinRT `Windows.Media.Ocr`, `Microsoft.ML.OnnxRuntime` (CPU-only, lazy-loaded), `System.Net.Http`, WPF + native Win32 `WS_EX_LAYERED` host, `xUnit`.

**Spec:** `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` (Sections 2, 3.1, 3.2, 3.3, 3.4, 4, 6.1, 6.2, 7).

---

## Global Constraints

1. **Strict Zero-Injection & Zero-`SendInput` in `src/`:** `src/` MUST contain ZERO `SendInput`, DLL injection, DX/Vulkan hooks, `ReadProcessMemory`, `WriteProcessMemory`, `CreateRemoteThread`, `SetWindowsHookEx`, `GetAsyncKeyState`, or `GWLP_HWNDPARENT`.
2. **Strict Layer 1 Zero GPU→CPU Readback:** `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` MUST remain 100% free of `ResourceUsage.Staging`, `CopyResource`, `CopySubresourceRegion`, and `Map`/`MapSubresource`. ROI staging readbacks exist *exclusively* inside `GhostGal.Capture/RoiDiffSampler.cs`, active *only* while `CurrentViewMode == OverlayViewMode.TextDisguise && RunState == AttachedActive`, with `StagingReadbackCount == 0` guaranteed in `FullVisual` and `CroppedStrip`.
3. **Horizontal ADV Scope Only (User Confirmed):** v1 OCR & `DialogueStabilizer` target horizontal ADV dialogue boxes only (no vertical Japanese RTL or full-screen NVL accumulation).
4. **Zero Plaintext Secrets:** OpenAI / DeepL API keys MUST be encrypted with Windows DPAPI (`CurrentUser` via Win32 `CryptProtectData`) in a separate secret store and MUST NEVER be written to `settings.json`, `profiles.json`, `DiagnosticLogRing`, or reports.
5. **Memory & Idle CPU Budget Guardrails:**
   - Layer 1 (`FullVisual`/`CroppedStrip`) Release Private Working Set MUST remain within `45–75 MB` and steady multi-core CPU `< 2%` (ONNX runtime strictly lazy-loaded; 0 extra MB when unused).
   - Layer 2 (`TextDisguise`) stationary dialogue MUST record `OcrInvocationCount == 0` after settle and steady CPU `< 1%`; leaving `TextDisguise` or entering `BossHidden` for `60 s` MUST dispose ONNX `InferenceSession`s and release memory.
   - Single-page OCR latency budget target: `< 150 ms` CPU (report 50-sample P50 & P95 honestly).
6. **No `AllowsTransparency` / No `CS_OWNDC` on `NativeOverlayWindowHost`:** `StealthTextView` runs as a child WPF `HwndSource` inside the plain Win32 `WS_EX_LAYERED` container so click-through, 30Hz dodge, and `WDA_EXCLUDEFROMCAPTURE` work identically across all 3 skins.
7. **Archived `spikes/` Untouched & Feature Branch Discipline:** Never modify `spikes/`; develop M3 on `feat/m3-ocr-translate-disguise` cut from `main` with per-task local commits and `0 warnings, 0 errors` in both Debug and Release.

---

## Review Focus

1. **Layer 1 zero-readback regression & ONNX session leak across mode switches:** Leaving `TextDisguise` (to `FullVisual`, `CroppedStrip`, `BossHidden`, or `Detached`) must immediately disable/dispose `RoiDiffSampler`'s staging texture so Layer 1 `StagingReadbackCount` stays `0`, and schedule the 60s ONNX idle-unload without leaking sessions across repeated mode toggles. → *Pinned in Tasks 2, 3 & 7.*
2. **Stale translation overwrite & wrong-context cache poisoning on rapid dialogue clicking:** Rapidly advancing 5+ lines must cancel prior in-flight HTTP translation requests so a slower older response never overwrites the latest displayed line; changing `ModelId`, `PromptVersion`, `TargetLang`, or the sliding `N=3` context window must miss the cache rather than returning stale text. → *Pinned in Tasks 1 & 4.*
3. **Plaintext API key leakage in config, logs, or HTTP error messages:** API keys must live exclusively in DPAPI-encrypted `secrets.bin` (`CurrentUser`), never appear in `settings.json`, and be scrubbed before logging or surfacing HTTP 401/403/network failures in the disguise status bar. → *Pinned in Tasks 2 & 4.*
4. **Missing WinRT OCR language pack or un-downloaded / corrupt ONNX models:** Selecting `Japanese` when the WinRT `ja` pack is absent, or selecting `OnnxPpOcr` when models are missing or fail SHA-256 verification, must degrade cleanly with an actionable user banner instead of throwing or spin-looping. → *Pinned in Task 3.*
5. **`PeekVisual` interrupted by Boss Key, Target Close, or multi-click save menus:** Pressing Boss Key or closing the game during `PeekVisual` (or during its 150ms post-click auto-return window) must cancel the pending return timer and never resurrect the overlay after `BossHidden`/`Detached`; disabling `PeekAutoReturnOnClick` must allow repeated clicks in save/load menus until toggled off manually. → *Pinned in Tasks 1, 6 & 7.*

---

## File Map

| Project | Create | Modify |
|---|---|---|
| `GhostGal.Core` | `Ocr/OcrModels.cs`, `Ocr/RoiDiffDebounceMachine.cs`, `Ocr/DialogueStabilizer.cs`, `Ocr/OnnxPostProcessMath.cs`, `Translation/TranslationModels.cs`, `Translation/TranslationCoordinator.cs`, `Overlay/PeekVisualController.cs` | `Profiles/ProfileModels.cs`, `Hotkeys/HotkeyModels.cs`, `Diagnostics/PathSanitizer.cs` |
| `GhostGal.Platform.Win32` | `DpapiSecretStore.cs` | `NativeMethods.txt`, `TargetWindowInspector.cs` |
| `GhostGal.Capture` | `RoiDiffSampler.cs` | — (`D3D11ProjectionRenderer.cs` strictly untouched!) |
| `GhostGal.OcrAndTranslate` *(New)* | `GhostGal.OcrAndTranslate.csproj`, `WinRtOcrEngine.cs`, `OnnxModelManager.cs`, `OnnxOcrEngine.cs`, `Providers/OriginalOnlyProvider.cs`, `Providers/OpenAiCompatibleProvider.cs`, `Providers/DeepLProvider.cs`, `Providers/OllamaProvider.cs`, `TranslationProviderFactory.cs` | `GhostGal.sln` |
| `GhostGal.App` | `Views/StealthTextView.xaml`, `Views/StealthTextView.xaml.cs` | `GhostGal.App.csproj`, `Hosting/NativeOverlayWindowHost.cs`, `Services/AppLifecycleCoordinator.cs`, `Views/ControlCenterWindow.xaml`, `Views/ControlCenterWindow.xaml.cs`, `Views/OverlayChromeControl.xaml`, `Views/OverlayChromeControl.xaml.cs`, `Views/TargetPickerWindow.xaml`, `Views/TargetPickerWindow.xaml.cs`, `Services/TrayIconService.cs`, `App.xaml.cs` |
| `tests/` | `GhostGal.Core.Tests/M3OcrAndTranslationCoreTests.cs`, `GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj`, `GhostGal.OcrAndTranslate.Tests/OcrAndTranslationIntegrationTests.cs`, `GhostGal.Platform.Win32.Tests/M3TextDisguiseE2ETests.cs` | `GhostGal.sln`, `GhostGal.TestDummy/Program.cs` |
| `docs/` | `docs/superpowers/m3/m3-verification-report.md` | `README.md`, `README.en.md`, `CHANGELOG.md` |

---

### Task 1: Layer 2 Core State Machines, 7-Part Translation Cache & Profile Extensions (`GhostGal.Core`)

**Files:**
- Create: `src/GhostGal.Core/Ocr/OcrModels.cs`
- Create: `src/GhostGal.Core/Ocr/RoiDiffDebounceMachine.cs`
- Create: `src/GhostGal.Core/Ocr/DialogueStabilizer.cs`
- Create: `src/GhostGal.Core/Ocr/OnnxPostProcessMath.cs`
- Create: `src/GhostGal.Core/Translation/TranslationModels.cs`
- Create: `src/GhostGal.Core/Translation/TranslationCoordinator.cs`
- Create: `src/GhostGal.Core/Overlay/PeekVisualController.cs`
- Modify: `src/GhostGal.Core/Profiles/ProfileModels.cs:115-218`
- Modify: `src/GhostGal.Core/Hotkeys/HotkeyModels.cs:22-115`
- Modify: `src/GhostGal.Core/Diagnostics/PathSanitizer.cs:5-30` (fold M2 minor #7 UNC whitespace fix + secret redaction helper)
- Test: `tests/GhostGal.Core.Tests/M3OcrAndTranslationCoreTests.cs`

**Interfaces:**
- Consumes: `NormalizedRect`, `PixelRect`, `HotkeyAction`, `HotkeyBinding`, `GameProfile`, `AppSettings`
- Produces:
  - `OcrEnginePreference` (`WinRtBuiltIn`, `OnnxPpOcr`), `OcrLanguage` (`Auto`, `ZhHans`, `Japanese`, `English`), `TranslationMode` (`OriginalOnly`, `TranslatedOnly`, `Bilingual`), `TranslationProviderId` (`None`, `OpenAiCompatible`, `DeepL`, `Ollama`), `DisguiseSkinKind` (`Terminal`, `IdeComment`, `MinimalReader`)
  - `RoiFrameBitmap(byte[] BgraPixels, int Width, int Height, int Stride)`
  - `RoiDiffDebounceMachine(double changeThreshold = 0.018, int debounceMs = 200)` with `ComputeGrayscaleL1Diff(ReadOnlySpan<byte> prevGray, ReadOnlySpan<byte> currGray)`, `Step(ReadOnlySpan<byte> currGray, long nowMs)`, `NotifyAdvanceTriggered()`, `Reset()` returning `RoiDiffAction` (`None`, `DirtyWaiting`, `TriggerOcr`)
  - `DialogueStabilizer` + `DialogueHistoryEntry(long SequenceId, DateTimeOffset TimestampUtc, string? Speaker, string OriginalText, string? TranslatedText, bool FromCache, long OcrMs, long TranslateMs, string? ErrorNote)` + `DialogueHistoryRing(int capacity = 200)`
  - `OnnxPostProcessMath`: `ExtractHorizontalLineBoxes(ReadOnlySpan<float> probMap, int mapW, int mapH, float thresh = 0.3f, float unclipRatio = 1.5f)` and `DecodeCtcGreedy(ReadOnlySpan<float> logits, int timeSteps, int numClasses, IReadOnlyList<string> dictionary)`
  - `TranslationCacheKey.Compute(string providerId, string modelId, string promptVersion, string sourceLang, string targetLang, string normalizedText, IReadOnlyList<string> recentContext, bool useContext)`
  - `LruTranslationCache(int capacity = 512)`
  - `ITranslationBackend` (`Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)`)
  - `TranslationCoordinator` (`BoundedCapacity = 1, DropOldest`, cancels prior in-flight `CancellationTokenSource` on new request or `CancelInFlight()`, updates `LruTranslationCache`, raises `event Action<TranslationOutcome>? Completed`)
  - `PeekVisualController` (`TryEnterPeek(bool wasClickThrough, bool autoReturnOnClick)`, `OnStageClickWhilePeeking(out bool shouldAutoReturn)`, `ExitPeek()`, `AbortOnLifecycleInterrupt()`)
  - Extended `HotkeyAction`: `ToggleTextDisguise = 15`, `PeekVisual = 16` across all 3 presets (0 conflicts)
  - Backward-compatible default fields on `GameProfile` (`OcrEnginePreference`, `OcrLanguage`, `TranslationMode`, `ActiveSkin`, `PeekAutoReturnOnClick = true`) and `AppSettings` (`TranslationConfig` — zero API keys!)

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Core.Tests/M3OcrAndTranslationCoreTests.cs`**
  - `RoiDiffDebounceMachine_TriggersZeroTimesOnStaticFrames_AndTriggersOnceAfter200msSettle`
  - `DialogueStabilizer_SuppressesTypewriterGrowthAndDeduplicatesAdjacentFrames`
  - `TranslationCacheKey_DistinguishesModelPromptLanguageAndSlidingContextWindow` (Review Focus #2)
  - `TranslationCoordinator_FastFlipCancelsInFlightRequest_NeverEmitsStaleOverLatest` (Review Focus #2)
  - `OnnxPostProcessMath_ExtractsSortedHorizontalBoxes_AndDecodesCtcGreedy`
  - `PeekVisualController_HandlesAutoReturnToggle_AndLifecycleInterruptAbort` (Review Focus #5)
  - `ExtendedHotkeyPresets_AndBackwardCompatibleM2ProfileJson_LoadCleanlyWithZeroConflicts`

- [ ] **Step 2: Run `GhostGal.Core.Tests` to verify RED failure**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: FAIL with compile errors for missing M3 core types.

- [ ] **Step 3: Implement all M3 Core models, state machines, cache/coordinator, ONNX post-process math, and profile/hotkey extensions**
  - Implement exact signatures above; keep `GameProfile` / `AppSettings` JSON backward-compatible with M2 files (new properties have defaults so deserializing M2 JSON produces valid defaults without `.corrupt` fallback).

- [ ] **Step 4: Run `GhostGal.Core.Tests` to verify GREEN**
  - Run: `dotnet test tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit Task 1 locally on `feat/m3-ocr-translate-disguise`**
  - `git add src/GhostGal.Core tests/GhostGal.Core.Tests && git commit -m "feat(core): add M3 OCR debounce, stabilizer, 7-part translation coordinator, PeekVisual, and profile extensions"`

---

### Task 2: DPAPI Secret Store (`GhostGal.Platform.Win32`) & Text-Mode-Only `RoiDiffSampler` (`GhostGal.Capture`)

**Files:**
- Create: `src/GhostGal.Platform.Win32/DpapiSecretStore.cs`
- Modify: `src/GhostGal.Platform.Win32/NativeMethods.txt` (add `CryptProtectData`, `CryptUnprotectData`, `CRYPT_INTEGER_BLOB`, `LocalFree`; remove unused `MONITORINFOEXW` from M2 minor #7)
- Modify: `src/GhostGal.Platform.Win32/TargetWindowInspector.cs:207-216` (wrap `TryGetMonitorWorkArea` in `PER_MONITOR_AWARE_V2`, M2 minor #5)
- Create: `src/GhostGal.Capture/RoiDiffSampler.cs`
- Test: `tests/GhostGal.Platform.Win32.Tests/M3PlatformAndSamplerTests.cs`

**Interfaces:**
- Consumes: `NormalizedRect`, `RoiFrameBitmap`, `RoiDiffDebounceMachine`, `ID3D11Device`, `ID3D11Texture2D`
- Produces:
  - `ISecretStore` (`void SetSecret(string key, string? plaintext)`, `string? GetSecret(string key)`, `bool HasSecret(string key)`)
  - `DpapiSecretStore(string filePath)` using Win32 `CryptProtectData`/`CryptUnprotectData` (`CurrentUser` scope, atomic `.tmp` write, `LocalFree` cleanup, zero plaintext on disk!)
  - `RoiDiffSampler` (strictly separate from `D3D11ProjectionRenderer.cs`):
    - `long StagingReadbackCount { get; }`, `long OcrTriggerCount { get; }`, `bool IsActive { get; }`
    - `Enable(ID3D11Device device, NormalizedRect dialogueRoi, NormalizedRect? speakerRoi, Action<RoiFrameBitmap, RoiFrameBitmap?> onStableRoiChanged)`
    - `Disable()` (immediately releases staging textures & resets debounce!)
    - `NotifyAdvanceTriggered()` (fast-probe hook)
    - `TrySampleFrame(ID3D11DeviceContext context, ID3D11Texture2D sourceTexture, long nowMs)` (rate-limited to 8Hz / 125ms; no-op with `0` readbacks when `!IsActive`!)

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Platform.Win32.Tests/M3PlatformAndSamplerTests.cs`**
  - `DpapiSecretStore_EncryptsAtRestWithZeroPlaintextLeak_AndRoundTripsPerCurrentUser` (Review Focus #3: asserts raw file bytes on disk do NOT contain `"sk-test-secret-12345"`, round-trip returns exact plaintext, setting `null`/empty removes key).
  - `RoiDiffSampler_ZeroReadbacksWhileDisabled_AndZeroTriggersOnStaticTexture` (Review Focus #1: feeds 10 GPU textures while disabled → `StagingReadbackCount == 0`; enables over static GPU texture for 10 ticks → settles once, subsequent 10 identical ticks fire `0` additional `OcrTriggerCount`; calling `Disable()` drops `IsActive == false` and subsequent frames add `0` readbacks!).

- [ ] **Step 2: Run Win32 test build to verify RED failure**
  - Run: `dotnet build tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: FAIL on missing `DpapiSecretStore` and `RoiDiffSampler`.

- [ ] **Step 3: Implement `DpapiSecretStore.cs` and `RoiDiffSampler.cs`**
  - Verify `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` has **ZERO edits**!
  - In `RoiDiffSampler`: use `CopySubresourceRegion` of ONLY the cropped ROI pixel bounds into a small `ResourceUsage.Staging` texture, downsample directly to a 64×24 grayscale buffer in stack/pooled `byte[]`, and allocate `RoiFrameBitmap` ONLY when `RoiDiffDebounceMachine.Step(...) == RoiDiffAction.TriggerOcr`.

- [ ] **Step 4: Build & run `M3PlatformAndSamplerTests` to verify GREEN**
  - Run: `dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1` then `dotnet test tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj -c Debug --no-build --filter FullyQualifiedName~M3PlatformAndSamplerTests`
  - Expected: 0 warnings, 0 errors, 2/2 PASS.

- [ ] **Step 5: Commit Task 2**
  - `git add src/GhostGal.Platform.Win32 src/GhostGal.Capture tests/GhostGal.Platform.Win32.Tests && git commit -m "feat(platform,capture): add Win32 DPAPI secret store and text-mode-only 8Hz ROI diff sampler"`

---

### Task 3: New Project `GhostGal.OcrAndTranslate` — Dual OCR (`WinRtOcrEngine` + Lazy/60s-Unload `OnnxOcrEngine` & Model Manager)

**Files:**
- Create: `src/GhostGal.OcrAndTranslate/GhostGal.OcrAndTranslate.csproj` (references `GhostGal.Core`, `GhostGal.Platform.Win32`, and CPU-only `Microsoft.ML.OnnxRuntime`)
- Create: `src/GhostGal.OcrAndTranslate/IOcrEngine.cs`
- Create: `src/GhostGal.OcrAndTranslate/WinRtOcrEngine.cs`
- Create: `src/GhostGal.OcrAndTranslate/OnnxModelManager.cs`
- Create: `src/GhostGal.OcrAndTranslate/OnnxOcrEngine.cs`
- Modify: `GhostGal.sln` (register `GhostGal.OcrAndTranslate` and `GhostGal.OcrAndTranslate.Tests`)
- Create: `tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj`
- Create: `tests/GhostGal.OcrAndTranslate.Tests/OcrEngineTests.cs`

**Interfaces:**
- Consumes: `RoiFrameBitmap`, `OcrLanguage`, `OcrEnginePreference`, `OnnxPostProcessMath`, `PathSanitizer`
- Produces:
  - `OcrRecognitionResult(bool Succeeded, string Text, long ElapsedMs, string EngineName, string? Warning)`
  - `IOcrEngine` (`string Name`, `Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct)`)
  - `WinRtOcrEngine` (`GetInstalledLanguageTags()`, `IsLanguageSupported(OcrLanguage)`, `RecognizeAsync(...)` returning clear language-pack install guidance when unsupported)
  - `OnnxModelManifest` & `OnnxModelManager(string modelsRootDir)`:
    - `GetStatus()` (`Installed`, `Missing`, `Corrupt`, `LoadedInMemory`, `ModelVariant`, `Sha256Verified`)
    - `ImportOfflineDirectory(string sourceDir, OnnxModelExpectedHashes? expectedHashes)` (copies + verifies SHA-256 atomically; rejects corrupt/tampered files!)
    - `DownloadFromMirrorsAsync(IProgress<double>? progress, CancellationToken ct)` (ModelScope primary URL → GitHub fallback URL + mandatory SHA-256 verification before activation)
  - `OnnxOcrEngine(OnnxModelManager modelManager, TimeSpan? idleUnloadDelay = null)`:
    - Strictly lazy (`IsLoaded == false` until first `RecognizeAsync` call when models are installed).
    - `ScheduleIdleUnload()` / `CancelIdleUnload()` / `UnloadNow()` (default `60 s` timer disposing `InferenceSession`s cleanly when leaving `TextDisguise` or entering `BossHidden`).

- [ ] **Step 1: Add projects to `GhostGal.sln`, restore `Microsoft.ML.OnnxRuntime` (CPU-only), and write failing tests in `tests/GhostGal.OcrAndTranslate.Tests/OcrEngineTests.cs`**
  - `WinRtOcrEngine_RecognizesRenderedChineseAndJapaneseHorizontalDialogue` (renders crisp System.Drawing BGRA bitmaps with Chinese `"你好，今天天气真不错。"` and Japanese `"おはようございます。今日もよろしく。"` and asserts non-empty accurate recognition + reports elapsed ms!).
  - `WinRtOcrEngine_MissingLanguageOrEmptyBitmap_DegradesWithoutThrowing` (Review Focus #4).
  - `OnnxModelManager_RejectsSha256Mismatch_AndAcceptsValidOfflineImport` (Review Focus #4).
  - `OnnxOcrEngine_StaysUnloadedUntilNeeded_DegradesWhenMissing_AndIdleUnloadFiresCleanly` (Review Focus #1 & #4).

- [ ] **Step 2: Run `GhostGal.OcrAndTranslate.Tests` to verify RED failure**
  - Run: `dotnet build tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug`
  - Expected: FAIL on missing OCR classes.

- [ ] **Step 3: Implement `WinRtOcrEngine`, `OnnxModelManager`, and lazy/60s-unload `OnnxOcrEngine`**
  - Use pure-C# `Span<byte>` resize/normalization + `OnnxPostProcessMath` (ZERO OpenCvSharp).

- [ ] **Step 4: Run `GhostGal.OcrAndTranslate.Tests` to verify GREEN**
  - Run: `dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors, 100% PASS (live Chinese + Japanese WinRT OCR verified!).

- [ ] **Step 5: Commit Task 3**
  - `git add GhostGal.sln src/GhostGal.OcrAndTranslate tests/GhostGal.OcrAndTranslate.Tests && git commit -m "feat(ocr): add GhostGal.OcrAndTranslate with WinRT CJK OCR and lazy/60s-unload ONNX PP-OCR"`

---

### Task 4: Pluggable Async Translation Providers & Key-Safe HTTP Client (`GhostGal.OcrAndTranslate`)

**Files:**
- Create: `src/GhostGal.OcrAndTranslate/Providers/OriginalOnlyProvider.cs`
- Create: `src/GhostGal.OcrAndTranslate/Providers/OpenAiCompatibleProvider.cs`
- Create: `src/GhostGal.OcrAndTranslate/Providers/DeepLProvider.cs`
- Create: `src/GhostGal.OcrAndTranslate/Providers/OllamaProvider.cs`
- Create: `src/GhostGal.OcrAndTranslate/TranslationProviderFactory.cs`
- Test: `tests/GhostGal.OcrAndTranslate.Tests/TranslationProviderTests.cs`

**Interfaces:**
- Consumes: `ITranslationBackend`, `TranslationRequest`, `TranslationProviderConfig`, `TranslationProviderId`, `ISecretStore`, `PathSanitizer`
- Produces:
  - `TranslationProviderFactory(ISecretStore secretStore, HttpClient? sharedHttpClient = null)` with `Create(TranslationProviderConfig config)` returning `ITranslationBackend`
  - Secret-scrubbing helper ensuring API keys are NEVER present in thrown error messages or logged diagnostics!

- [ ] **Step 1: Write failing tests in `tests/GhostGal.OcrAndTranslate.Tests/TranslationProviderTests.cs`**
  - `OriginalOnlyProvider_ReturnsSourceTextWithZeroNetworkCalls`
  - `OpenAiCompatibleProvider_SendsBearerAuthContextWindow_AndScrubsSecretOnHttp401` (Review Focus #3)
  - `DeepLProvider_AutoSelectsFreeEndpointForFxKey_AndSendsContextField`
  - `OllamaProvider_PostsLocalApiChat_AndRespectsCancellationToken` (Review Focus #2)

- [ ] **Step 2: Run `GhostGal.OcrAndTranslate.Tests` to verify RED failure**
  - Expected: FAIL on missing provider classes.

- [ ] **Step 3: Implement all 4 providers & `TranslationProviderFactory`**
  - Ensure all network calls honor `CancellationToken` + configured `TimeoutMs`, parse JSON responses safely, and scrub API keys before bubbling concise Chinese user error strings.

- [ ] **Step 4: Run `GhostGal.OcrAndTranslate.Tests` to verify GREEN**
  - Run: `dotnet test tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj -c Debug --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors, 100% PASS.

- [ ] **Step 5: Commit Task 4**
  - `git add src/GhostGal.OcrAndTranslate tests/GhostGal.OcrAndTranslate.Tests && git commit -m "feat(translate): add OriginalOnly, OpenAI-compatible, DeepL, and Ollama providers with secret scrubbing"`

---

### Task 5: Three Office Disguise Skins (`StealthTextView`), Dialogue History & Child 3 Host Mounting (`GhostGal.App`)

**Files:**
- Create: `src/GhostGal.App/Views/StealthTextView.xaml`
- Create: `src/GhostGal.App/Views/StealthTextView.xaml.cs`
- Modify: `src/GhostGal.App/GhostGal.App.csproj` (add ProjectReference to `GhostGal.OcrAndTranslate`)
- Modify: `src/GhostGal.App/Hosting/NativeOverlayWindowHost.cs`

**Interfaces:**
- Consumes: `DisguiseSkinKind`, `TranslationMode`, `DialogueHistoryEntry`, `ThemeManager`
- Produces:
  - `StealthTextView` WPF `UserControl`:
    - `ApplySkin(DisguiseSkinKind skin)`, `ApplyTheme()`, `SetTranslationMode(TranslationMode mode)`
    - `UpdateDialogue(DialogueHistoryEntry latest, IReadOnlyList<DialogueHistoryEntry> history)`
    - `SetStatusBanner(string? status, bool isError = false)` (shows live `Translating...` / `WinRT 22ms` / gentle network error preserving original text)
    - `event Action? PeekRequested`, `event Action? AdvanceRequested`, `event Action? ControlCenterRequested`
    - 3 visually authentic zero-idle-CPU office disguise skins:
      1. `Terminal`: monospace build/log stream (`[HH:mm:ss INFO] [Speaker] ...`, `// ...`), dark/light terminal palette, subtle fake build status footer.
      2. `IdeComment`: IDE source-comment view (`/// <summary>`, `/* Speaker: ... */`, muted line-number gutter).
      3. `MinimalReader`: ultra-clean minimal frosted text strip with speaker pill and toggleable history drawer.
  - `NativeOverlayWindowHost`:
    - `StealthTextView DisguiseView { get; }` (lazy-created Child 3 WPF `HwndSource`, strictly NO `AllowsTransparency` or `CS_OWNDC` on `_topHwnd`!)
    - `SetDisplaySurfaceMode(bool showDisguise)` (`SW_HIDE` on `_stageHwnd` + `SW_SHOWNOACTIVATE` on `_disguiseSource` in `TextDisguise`; reverse in `FullVisual`/`CroppedStrip`/`PeekVisual`; updates `RelayoutChildren()` accordingly!).

- [ ] **Step 1: Implement `StealthTextView.xaml/.cs` and mount Child 3 `HwndSource` in `NativeOverlayWindowHost.cs`**
  - Verify `_disguiseSource` is resized cleanly in `RelayoutChildren()` and hidden when visual modes are active, and `Dispose()` cleanly disposes `_disguiseSource`.

- [ ] **Step 2: Build `GhostGal.sln` Debug & Release to verify 0 warnings, 0 errors**
  - Run: `dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1 && dotnet build GhostGal.sln -c Release --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors across all 9 projects.

- [ ] **Step 3: Commit Task 5**
  - `git add src/GhostGal.App && git commit -m "feat(app): add 3 office disguise skins (StealthTextView) and mount Child 3 HwndSource in overlay host"`

---

### Task 6: Full M3 Lifecycle Wiring, `Peek Visual`, Control Center OCR/Translate Tab & M2 Minor Cleanups (`GhostGal.App`)

**Files:**
- Modify: `src/GhostGal.App/Services/AppLifecycleCoordinator.cs`
- Modify: `src/GhostGal.App/Views/ControlCenterWindow.xaml`
- Modify: `src/GhostGal.App/Views/ControlCenterWindow.xaml.cs`
- Modify: `src/GhostGal.App/Views/OverlayChromeControl.xaml`
- Modify: `src/GhostGal.App/Views/OverlayChromeControl.xaml.cs`
- Modify: `src/GhostGal.App/Views/TargetPickerWindow.xaml` & `.xaml.cs` (fold M2 minor #2 & #3: remove stale `M1` badge, reset strategy on unprofiled window)
- Modify: `src/GhostGal.App/Services/TrayIconService.cs`
- Modify: `src/GhostGal.App/App.xaml.cs`

**Interfaces:**
- Consumes: `RoiDiffSampler`, `WinRtOcrEngine`, `OnnxOcrEngine`, `OnnxModelManager`, `TranslationProviderFactory`, `TranslationCoordinator`, `DialogueStabilizer`, `DialogueHistoryRing`, `PeekVisualController`, `DpapiSecretStore`, `StealthTextView`
- Produces:
  - `AppLifecycleCoordinator` M3 APIs:
    - `ToggleTextDisguiseViewMode()` (switches to `OverlayViewMode.TextDisguise` — opens ROI crop editor if `DialogueRoi == null` — enables `RoiDiffSampler`, hides D3D11 stage, shows `StealthTextView`, saves/clamps `ModeBounds[TextDisguise]`)
    - `TogglePeekVisual()` (pure `RegisterHotKey` Toggle: `TextDisguise` → expands to `ModeBounds[FullVisual]`, shows live D3D11 stage, temporarily unlocks click-through/dodge; single click forwards via Tier 1 `PostMessage` + schedules 150ms auto-return when `PeekAutoReturnOnClick == true`; Boss Key / Detach / TargetClosed aborts timer cleanly!)
    - `UpdateTranslationConfig(TranslationProviderConfig config, string? newApiKey = null)` (persists non-secret config in `AppSettingsStore`, encrypts `newApiKey` via `DpapiSecretStore`, rebuilds provider)
    - `OcrTelemetrySnapshot` (`StagingReadbackCount`, `OcrInvocationCount`, `RecentOcrLatenciesMs`, `OnnxLoadedInMemory`)
    - `EnterBossHidden()` cancels in-flight translations, disables `RoiDiffSampler`, aborts `PeekVisual`, schedules 60s ONNX idle unload!
    - `DetachAndRestore()` explicitly calls `PublishWarnings()` (M2 minor #6), disables `RoiDiffSampler`, cancels translations, schedules ONNX unload!
  - `ControlCenterWindow` **OCR 与翻译** tab (engine selector, WinRT language-pack check, ONNX offline import / mirror download / unload button, translation mode & provider config, DPAPI `PasswordBox`, 3-skin live switcher, `PeekAutoReturnOnClick` toggle) + fold M2 minor #1 (preserve dirty duplicate `_draftHotkeys` on unrelated refreshes) and dynamic hotkey tooltips!
  - `OverlayChromeControl` adds compact `伪装` (`ToggleTextDisguise`) and `闪看` (`PeekVisual`, visible in `TextDisguise` / `Peek`) buttons.

- [ ] **Step 1: Wire `RoiDiffSampler` → `IOcrEngine` → `DialogueStabilizer` → `TranslationCoordinator` → `StealthTextView` and `PeekVisual` into `AppLifecycleCoordinator.cs`**
  - Accept optional `ISecretStore?`, `IOcrEngine?`, and `ITranslationBackend?` overrides in constructor for isolated E2E testing.
  - Ensure WGC frame callback skips `Renderer.RenderTexture(tex)` when in `TextDisguise` (and not peeking) and instead feeds `RoiDiffSampler.TrySampleFrame(...)` — cutting steady CPU in `TextDisguise` even lower!

- [ ] **Step 2: Add **OCR 与翻译** tab to `ControlCenterWindow`, add Chrome/Tray entries, and fold M2 minors #1, #2, #3, #6**

- [ ] **Step 3: Build `GhostGal.sln` Debug & Release to verify 0 warnings, 0 errors**
  - Run: `dotnet build GhostGal.sln -c Debug --no-restore --disable-build-servers -m:1 && dotnet build GhostGal.sln -c Release --no-restore --disable-build-servers -m:1`
  - Expected: 0 warnings, 0 errors across all 9 projects.

- [ ] **Step 4: Commit Task 6**
  - `git add src/GhostGal.App && git commit -m "feat(app): wire M3 OCR/translation/disguise pipeline, PeekVisual, ControlCenter OCR tab, and M2 minor cleanups"`

---

### Task 7: End-to-End M3 Integration Tests, 50-Sample OCR Latency Benchmark, Release Calibration, Red-Line Audit & Verification Report

**Files:**
- Modify: `tests/GhostGal.TestDummy/Program.cs` (add `--dialogue-text` and key-driven `--dialogue-script` cycling clear horizontal Chinese & Japanese ADV lines inside the bottom dialogue box!)
- Create: `tests/GhostGal.Platform.Win32.Tests/M3TextDisguiseE2ETests.cs`
- Create: `docs/superpowers/m3/m3-verification-report.md`
- Modify: `README.md`, `README.en.md`, `CHANGELOG.md`

- [ ] **Step 1: Extend `GhostGal.TestDummy` with deterministic horizontal Chinese/Japanese ADV dialogue lines & write `tests/GhostGal.Platform.Win32.Tests/M3TextDisguiseE2ETests.cs`**
  - `Layer1VisualModes_RecordStrictlyZeroStagingReadbacks` (Review Focus #1: attaches Dummy in `FullVisual` and `CroppedStrip` for 1s each → asserts `StagingReadbackCount == 0` and `OcrInvocationCount == 0`).
  - `TextDisguiseMode_LiveWinRtOcr_ZeroStaticTriggers_PeekVisualAutoReturn_AndBossCancel` (Review Focus #1, #2, #5):
    1. Attaches Dummy displaying horizontal Chinese/Japanese ADV dialogue in bottom ROI, switches to `OverlayViewMode.TextDisguise` → verifies live `WinRtOcrEngine` extracts the rendered dialogue text into `StealthTextView` & `DialogueHistoryRing`!
    2. Holds static dialogue for 2.5s → verifies `0` additional OCR invocations during static hold!
    3. Sends `AdvanceNext` → Dummy advances to next line → verifies OCR triggers once, updates display, and `50`-sample `WinRtOcrEngine` latency P50/P95 is recorded!
    4. Toggles `PeekVisual` from locked `TextDisguise` → verifies `ClickThroughEnabled` temporarily unlocks, expands to `FullVisual`, sends click to Dummy, and auto-returns to `TextDisguise` restoring lock after 150ms!
    5. Triggers `EnterBossHidden` mid-Peek / mid-translation → verifies `RoiDiffSampler.IsActive == false`, in-flight translation cancelled, and overlay stays hidden!
    6. Switches across all 3 disguise skins (`Terminal`, `IdeComment`, `MinimalReader`) + Dark/Light themes with zero exceptions!

- [ ] **Step 2: Run full verification suite (Debug & Release builds + all 3 test projects) & static red-line audit**
  - Verify `GhostGal.Core.Tests`, `GhostGal.OcrAndTranslate.Tests`, and `GhostGal.Platform.Win32.Tests` all 100% PASS with `OrphanGhostGalProcesses=0`.
  - Verify ZERO `SendInput`/injection in `src/`, ZERO staging/readback in `src/GhostGal.Capture/D3D11ProjectionRenderer.cs`, ZERO plaintext API keys on disk, and `git diff --name-only main..HEAD -- spikes` is EMPTY.

- [ ] **Step 3: Run Release `GhostGal.App.exe --benchmark-hwnd` calibration + 50-sample WinRT OCR P50/P95 telemetry & write `docs/superpowers/m3/m3-verification-report.md`**
  - Verify Layer 1 Release Private Working Set stays within `45–75 MB` and steady CPU `< 2%` (proving lazy ONNX adds 0 overhead to Layer 1!).
  - Report measured 50-sample WinRT OCR P50 & P95 latencies honestly alongside explicit `NotExecuted` gates (real commercial Galgame Japanese raw OCR accuracy with stylized fonts/outlines, live cloud OpenAI/DeepL API calls with real paid credentials, downloaded ONNX PP-OCRv5 real model inference memory curve if offline, and 10-minute real-game soak).
  - Sync `README.md`, `README.en.md`, and `CHANGELOG.md`.

- [ ] **Step 4: Independent Whole-Branch Pro Code Review & ONE TDD Fix Pass**
  - Dispatch fresh independent `pro` reviewer across `main..HEAD` against all 5 Review Focus items and Global Constraints; fix any Critical/Important finding via TDD RED→GREEN, re-verify full suite green, commit locally on `feat/m3-ocr-translate-disguise`, and present the M3 branch integration menu!
