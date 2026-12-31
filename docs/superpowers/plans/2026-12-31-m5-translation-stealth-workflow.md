# M5 Translation Quality, Stealth Hardening & Workflow Plan (`v0.5.0`)

> **Execution mode:** Native sequential execution with strict RED→GREEN TDD and independent final code review.

**Goal:** Deliver GhostGal M5 (`v0.5.0`): per-game Glossary + custom System Prompt with cache-key isolation, one-click Translation Connection Test + automatic primary→fallback provider failover, hover-only Stealth Header auto-hide + per-line context actions (copy/retranslate/add-glossary), pure-C# Layer 2 OCR image preprocessing (`HighContrast`/`AutoInvert`/`Binarize`), Profile manager with keyless JSON import/export, tray quick-switch checkmarks & mute, and one-click sanitized diagnostic bundle export.

**Architecture & Invariants:**
- Preserves 5-project split (`GhostGal.Core` pure `net10.0`, `GhostGal.Platform.Win32`, `GhostGal.Capture`, `GhostGal.OcrAndTranslate`, `GhostGal.App`).
- Zero DLL injection, zero `SetWindowsHookEx`, zero `SendInput`, zero `AllowsTransparency`/`CS_OWNDC` on `NativeOverlayWindowHost`.
- Layer 1 `D3D11ProjectionRenderer.cs` stays strictly zero GPU→CPU readback; OCR preprocessing runs strictly in Layer 2 `TextDisguise`.
- Zero vendor lock-in: standard OpenAI-compatible protocol + DeepL/DeepLX + local Ollama only (no Anthropic SDK/OAuth).
- All new `GameProfile` and `TranslationProviderConfig` fields are backward-compatible optional records with defaults and safe normalization.
- All exported profiles and diagnostic bundles strictly exclude DPAPI `secrets.bin` and sanitize local paths/tokens via `PathSanitizer`.
- `spikes/` remains untouched.

## Tasks

1. **Task 1 (`GhostGal.Core`)**:
   - `OcrPreprocessMode` & `OcrImagePreprocessor` (pure `Span<byte>`).
   - `GameProfile` extensions (`Glossary`, `StealthAutoHideButtons`, `OcrPreprocessMode`, `OcrBinarizeThreshold`) & `ProfileTransferEnvelope` keyless JSON export/import.
   - `TranslationProviderConfig` extensions (`CustomSystemPrompt`, `FallbackProvider`, `FallbackEndpointUrl`, `FallbackModelId`), `TranslationCacheKey` prompt/glossary hash isolation, `TranslationRequest.Glossary`, `TranslationOutcome.UsedFallback/FallbackNote`, `TranslationCoordinator` fallback + `ForceRetranslate`.
   - `DiagnosticBundleBuilder` (sanitized `.txt` diagnostic bundle).
   - Tests: `tests/GhostGal.Core.Tests/M5WorkflowAndQualityCoreTests.cs`.

2. **Task 2 (`GhostGal.OcrAndTranslate`)**:
   - Shared `TranslationPromptBuilder` (custom prompt + glossary injection) used by `OpenAiCompatibleProvider` and `OllamaProvider`.
   - `TranslationProviderFactory.CreateFallback(config)` + `TranslationConnectionTester` (draft config + transient secret overlay, zero disk writes, secret scrubbing, fallback probe).
   - Tests: `tests/GhostGal.OcrAndTranslate.Tests/M5TranslationQualityTests.cs`.

3. **Task 3 (`GhostGal.App` — Services & Tray)**:
   - Wire Glossary, CustomSystemPrompt, Fallback failover, ForceRetranslate, OCR preprocessing, Profile import/export, Connection Test, and Diagnostic Bundle through `AppLifecycleCoordinator`.
   - Upgrade `TrayIconService` with view-mode submenu, mute action, and live checkmarks (`穿透锁定`, `目标静音`, `文本伪装`, active view mode).

4. **Task 4 (`GhostGal.App` — `StealthTextView`)**:
   - Hover-only auto-hide action bar (`StealthAutoHideButtons`, pure event-driven `MouseEnter`/`MouseLeave`, zero timers).
   - Per-line right-click context menu (`复制原文`, `复制译文`, `复制本条`, `强制重译该句`, `加入术语表...`).

5. **Task 5 (`GhostGal.App` — `ControlCenterWindow`)**:
   - Tab 3: Saved Profiles Manager (list, copy, delete, keyless JSON export/import) + Glossary Editor (add/edit/delete).
   - Tab 4: OCR preprocessing mode + threshold slider, Stealth auto-hide toggle, Custom System Prompt, Fallback Provider selector & endpoint/model, `测试连接` button with latency/preview feedback.
   - Tab 5: `导出脱敏诊断包 (.txt)` button.
   - Tests: `tests/GhostGal.Platform.Win32.Tests/M5WorkflowE2ETests.cs` (STA UI + E2E coordinator tests).

6. **Task 6 (Verification, Independent Review & Report)**:
   - Debug + Release + Single-File publish (0 warnings, 0 errors), full 3-suite test run, Release Layer 1 benchmark, static red-line audit, independent reviewer subagent audit, fix findings RED→GREEN, write `docs/superpowers/m5/m5-verification-report.md`.
