# GhostGal M3 Verification Report (Text Disguise OCR, Async Translation & Peek Visual)

- **Date (UTC)**: `2026-12-29`
- **Branch**: `feat/m3-ocr-translate-disguise` (cut from `main` @ `46727b5`)
- **Environment (Sanitized)**: Windows 11 Build `26300` | `.NET 10.0.16` | X64 | Single-monitor `3840×2160` @ `144 DPI` (150% scale) | WinRT OCR packs installed: `en-US`, `ja`, `zh-Hans-CN`
- **Plan**: `docs/superpowers/plans/2026-12-29-m3-ocr-translate-disguise.md`
- **Spec**: `docs/superpowers/specs/2026-12-28-ghost-gal-design.md`

---

## 1. Delivered Scope Summary

1. **Pure-Core OCR, Translation & Peek State Machines (`GhostGal.Core`)**:
   - `RoiDiffDebounceMachine` (8Hz ROI grayscale L1 diff, 200ms debounce, `AdvanceNext` fast-probe override, zero steady triggers on static frames).
   - `DialogueStabilizer` & `DialogueHistoryRing` (typewriter-effect prefix-extension in-place update vs new-sentence append, `Trim`/space normalization, 200-entry ring, recent source context extraction excluding current line).
   - `OnnxPostProcessMath` (pure-C# DBNet connected-component horizontal line extraction and greedy CTC decoding; `OnnxOcrEngine` handles tensor resizing and normalization with zero OpenCV / SkiaSharp / ImageSharp dependencies).
   - `TranslationCacheKey` (7-part deterministic SHA-256 over `ProviderId`, `ModelId`, `PromptVersion`, `SourceLang`, `TargetLang`, `NormalizedText`, `ContextHash`), `LruTranslationCache` (512 entries), and `TranslationCoordinator` (`BoundedCapacity = 1, DropOldest` latest-wins cancellation, graceful degradation preserving original text).
   - `PeekVisualController` (pure state machine capturing pre-Peek click-through state, 150ms auto-return epoch guard, Boss Key / Detach / TargetClosed abort safety).
   - Backward-compatible `GameProfile` & `AppSettings` JSON schema extension (M2 JSON files deserialize cleanly with M3 defaults, zero `.corrupt` fallback), `HotkeyAction.ToggleTextDisguise` (`Ctrl+Alt+T`) & `HotkeyAction.PeekVisual` (`Ctrl+Alt+P`) across all 3 presets (0 conflicts), and `PathSanitizer.ScrubSecret` + UNC whitespace redaction.
2. **DPAPI Secret Store & Isolated Text-Mode-Only ROI Sampler (`GhostGal.Platform.Win32`, `GhostGal.Capture`)**:
   - `DpapiSecretStore`: Zero-NuGet native Win32 `CryptProtectData` / `CryptUnprotectData` (`CurrentUser` scope) with application entropy and atomic `.tmp` write-and-replace; API keys never touch plaintext JSON or logs.
   - `RoiDiffSampler`: Physically isolated outside `D3D11ProjectionRenderer.cs`; allocates a tiny ROI-only `ResourceUsage.Staging` texture strictly when `TextDisguise` is active and immediately releases it on disable/switch/Boss Key/Detach.
   - Folded M2 minor cleanups: `PerMonitorV2` wrapping in `TargetWindowInspector.TryGetMonitorWorkArea`, removal of unused `MONITORINFOEXW` from `NativeMethods.txt`, `0xA0..0xA5` modifier VK formatting in `HotkeyFormatter`.
3. **Dual Horizontal-ADV OCR & Pluggable Async Translation (`GhostGal.OcrAndTranslate`)**:
   - `WinRtOcrEngine`: Built-in zero-footprint Windows WinRT OCR supporting `zh-Hans`, `ja`, `en`, and `Auto`, with explicit non-fatal missing-language-pack guidance.
   - `OnnxModelManager` & `OnnxOcrEngine`: CPU-only `Microsoft.ML.OnnxRuntime 1.22.0` with ModelScope primary mirror, GitHub fallback, offline folder import, SHA-256 verification, lazy load on first ONNX OCR call, and 60-second idle auto-unload (`UnloadNow()` manual trigger supported).
   - `OriginalOnlyProvider`, `OpenAiCompatibleProvider`, `DeepLProvider` (auto `:fx` Free/Pro endpoint routing + `context`), `OllamaProvider` (local zero-key), and `TranslationProviderFactory` with strict secret scrubbing on all HTTP/network errors.
4. **3 Office Disguise Skins, Child 3 Host Mounting, `Peek Visual` & Control Center Tab (`GhostGal.App`)**:
   - `StealthTextView`: Lazy Child 3 WPF `HwndSource` inside `NativeOverlayWindowHost` (strictly NO `AllowsTransparency` or `CS_OWNDC` on `_topHwnd`), offering **Terminal** (build/log stream), **IdeComment** (code documentation comments + line gutter), and **MinimalReader** (frosted text strip rendering the latest 40 rows backed by a 200-entry `DialogueHistoryRing`).
   - `AppLifecycleCoordinator`: Full M3 pipeline (`WGC` → `RoiDiffSampler` → `IOcrEngine` → `DialogueStabilizer` → `TranslationCoordinator` → `StealthTextView`), `ToggleTextDisguiseViewMode()`, `TogglePeekVisual()` (pure `RegisterHotKey` toggle, temporary click-through unlock, 150ms auto-return on click, Boss Key abort safety), and Boss Key / Detach cancellation of in-flight OCR & translation tasks.
   - `ControlCenterWindow`: Added **OCR 与翻译** tab (3-skin live switch, `PeekAutoReturnOnClick`, WinRT language probe, ONNX offline import / mirror download / unload, translation provider & DPAPI `PasswordBox`), dynamic hotkey button labels, and M2 minor cleanups (`_hasUnsavedDuplicateDraft` guard, `TargetPickerWindow` badge/reset, `DetachAndRestore` `PublishWarnings()`).

---

## 2. Automated Build, Test & Static Red-Line Verification

| Verification Gate | Command / Scope | Result |
|---|---|---|
| **Debug Solution Build** | `dotnet build GhostGal.sln -c Debug --no-restore` (9 projects) | **Pass** (`0 warnings`, `0 errors`) |
| **Release Solution Build** | `dotnet build GhostGal.sln -c Release --no-restore` (9 projects) | **Pass** (`0 warnings`, `0 errors`) |
| **Core Unit Tests** | `GhostGal.Core.Tests` (includes Pro-review fixes: `TranslationCoordinator` lock-guarded generation race & M2→M3 `CustomHotkeys` migration) | **Pass** (**62 / 62** passed, `0` failed, `0` skipped) |
| **OCR & Translation Tests** | `GhostGal.OcrAndTranslate.Tests` (includes live WinRT `zh-Hans` & `ja` OCR, unpinned vs SHA-256-verified ONNX import, HTML mirror rejection, HTTP mock providers + secret scrubbing) | **Pass** (**9 / 9** passed, `0` failed, `0` skipped) |
| **Win32 / WGC / E2E Integration Tests** | `GhostGal.Platform.Win32.Tests` (includes `M3PlatformAndSamplerTests` 2/2 & `M3TextDisguiseE2ETests` 4/4: Layer 1 zero-readback, live WinRT OCR pipeline, 2.5s static zero-trigger, PeekVisual 150ms auto-return, Boss Key mid-Peek bounds/lock restore & 150ms abort, post-cancel OCR race guard, ControlCenter draft/clear-key safety, 50-sample WinRT OCR benchmark) | **Pass** (**33 / 33** passed, `0` failed, `0` skipped) |
| **Total Automated Test Suite** | All 3 test projects | **Pass** (**104 / 104** passed, `0` failed, `0` skipped) |
| **Zero-Injection & Zero-`SendInput` Static Audit** | Regex scan over `src/` (`*.cs`, `*.txt`, `*.hlsl`) | **Pass** (`0` code hits; invariant comments only) |
| **Layer 1 Zero-Readback Renderer Audit** | Regex scan over `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` (`Staging`, `CopyResource`, `CopySubresourceRegion`, `.Map(`, `MapSubresource`) | **Pass** (`0` code hits; 1 invariant doc comment only) |
| **Archived `spikes/` Integrity** | `git diff --name-only main..HEAD -- spikes` | **Pass** (`EMPTY`) |
| **Orphan Process Hygiene** | Post-test & post-benchmark `GhostGal.App` / `GhostGal.TestDummy` count | **Pass** (`OrphanGhostGalProcesses=0`) |

---

## 3. Release Performance Calibration & 50-Sample WinRT OCR Telemetry

### 3.1 Release Layer 1 Calibration (`GhostGal.App.exe --benchmark-hwnd`)

Measured on Windows 11 Build `26300` (`.NET 10.0.16`, Release, `GhostGal.TestDummy`), verifying that lazy ONNX runtime packaging and lazy Child 3 `StealthTextView` introduce **zero** memory or CPU overhead in Layer 1 visual projection:

| Metric | Measured Value | Spec Target Budget | Verdict |
|---|---|---|---|
| **Render Backend** | `DirectComposition` | `DirectComposition` primary | **Pass** |
| **Mean Private Working Set** | **`61.15 MB`** | `45–75 MB` | **Within Budget** |
| **Mean Managed GC Heap** | **`4.31 MB`** | — | **Healthy** |
| **Steady Multi-Core CPU%** | **`1.05%`** | `< 2%` | **Within Budget** |
| **D3D11 Presents / Errors** | `93` presents / **`0` errors** | `0` errors | **Pass** |
| **Layer 1 Staging Readbacks** | **`0`** (`M3TextDisguiseE2ETests`) | `0` | **Pass** |
| **Journal Cleanup on Detach** | `JournalDeletedOnDetach = true` | `true` | **Pass** |

### 3.2 50-Sample Live WinRT OCR Latency Telemetry

Measured via `M3TextDisguiseE2ETests.WinRtOcrEngine_FiftySampleLatencyBenchmark_P95Under150ms` (2 warmup frames + 50 horizontal Chinese ADV dialogue bitmaps `720×128` BGRA, live Windows 11 `zh-Hans-CN` WinRT OCR engine):

| Metric | Measured Value | Spec Target Budget | Verdict |
|---|---|---|---|
| **Average Latency** | **`4.9 ms`** | — | **Pass** |
| **P50 Latency** | **`4 ms`** | — | **Pass** |
| **P95 Latency** | **`8 ms`** | `< 150 ms` | **Well Within Budget** |
| **Max Latency** | **`13 ms`** | — | **Pass** |
| **Static Dialogue 2.5s Hold Extra OCR Triggers** | **`0`** (while upper scene animates at 30 FPS) | `0` | **Pass** |

---

## 4. Honesty Boundaries & Interactive Gates (`NotExecuted`)

The following real-world interactive validations are **not** claimed as automated passes and remain `NotExecuted` pending user interactive testing:

1. **Real Commercial Galgame Stylized-Font OCR Accuracy**: Automated WinRT OCR verification used clean rendered Chinese/Japanese horizontal ADV bitmaps (`Microsoft YaHei UI` / `Yu Gothic UI`) and `GhostGal.TestDummy`; accuracy on real commercial Galgames with ornate fonts, translucent dialogue boxes, drop shadows, or ruby furigana remains `NotExecuted`.
2. **Downloaded ONNX PP-OCRv5 Real Model Inference & Memory Curve**: `OnnxModelManager` offline SHA-256 import/corruption handling and `OnnxPostProcessMath` pure-C# preprocessing/CTC decoding are fully unit-tested; downloading the external ~15–20 MB RapidOCR ONNX weights from ModelScope/GitHub and benchmarking live ONNX inference memory before/after 60-second idle unload remains `NotExecuted`.
3. **Live Cloud Translation API Calls (OpenAI / DeepL / Ollama)**: Request serialization, header/URL routing, error handling, DPAPI secret loading, and secret scrubbing were verified against deterministic mock `HttpMessageHandler` servers; live paid cloud API calls with user credentials remain `NotExecuted`.
4. **Interactive Visual & Long-Duration Soak Gates**: Human visual inspection of WGC yellow-border status, `WDA_EXCLUDEFROMCAPTURE` under Snipping Tool / OBS / meeting share, physical multi-monitor switching, and 10-minute continuous real-game soak remain `NotExecuted`.
