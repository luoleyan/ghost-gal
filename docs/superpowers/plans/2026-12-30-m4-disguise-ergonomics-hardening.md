# M4 Disguise Ergonomics & Hardening Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Deliver GhostGal M4 (`v0.4.0`): simultaneous Dialogue + Speaker dual-ROI visual editor, collapsible virtualized 200-entry searchable history drawer with copy/`.txt` export, customizable office disguise typography & fake header/status titles, self-hosted DeepLX / custom reverse-proxy translation support, all remaining M3 deferred minors (#8–#13), and 0-warning single-file publish.

**Architecture:** Preserve the strict 5-project layered architecture (`GhostGal.Core` pure logic → `GhostGal.Platform.Win32` / `GhostGal.Capture` / `GhostGal.OcrAndTranslate` → `GhostGal.App`) and Layer 1 / Layer 2 isolation. Extend `GameProfile` and `OcrRecognitionResult` strictly with backward-compatible optional fields so existing `profiles.json` and `settings.json` files migrate losslessly; keep all WPF disguise rendering virtualized and event-driven so idle CPU stays at 0% and Layer 1 GPU readbacks stay strictly 0.

**Tech Stack:** C# / .NET 10 LTS (`net10.0-windows10.0.26100.0`, `SupportedOSPlatformVersion=10.0.19041.0`), WPF + Win32 `HwndSource`, CsWin32 `0.3.382`, Vortice.Direct3D11 / DXGI `3.8.2`, Windows WinRT OCR, `Microsoft.ML.OnnxRuntime` `1.22.0`, Windows DPAPI, xUnit `2.9.3`.

**Spec:** `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` (Sections 2, 3.2, 4, 5, 6.1–6.4, 7) and M3 deferred minor backlog (`docs/superpowers/m3/m3-verification-report.md`, M3 Review Deferred Minors #8–#13).

## Global Constraints

- **Target framework & OS floor:** `net10.0-windows10.0.26100.0` with `<SupportedOSPlatformVersion>10.0.19041.0</SupportedOSPlatformVersion>` (`GhostGal.Core` remains pure `net10.0`).
- **Zero injection & zero SendInput:** `src/` must contain ZERO `SendInput`, DLL injection, `SetWindowsHookEx`, or target memory read/write calls.
- **Layer 1 zero GPU→CPU readbacks:** `src/GhostGal.Capture/D3D11ProjectionRenderer.cs` must contain ZERO `Staging`, `CopyResource`, or `Map` calls; `RoiDiffSampler` runs exclusively in `OverlayViewMode.TextDisguise` (non-Peek).
- **No plaintext secrets or local path leaks:** API keys are stored solely via Windows DPAPI (`secrets.bin`), scrubbed from all errors/logs, and never written to `settings.json`; committed docs/reports must not contain local drive/user paths (`E:\`, `D:\`, `C:\Users\`, user handles).
- **Zero-idle-CPU UI & host invariants:** `NativeOverlayWindowHost` must keep zero `AllowsTransparency` and zero `CS_OWNDC`; WPF UI must never add continuous idle animations or polling timers; Layer 1 Release Private Working Set target remains `45–75 MB` and steady multi-core CPU `< 2%`.
- **No edits to `spikes/`:** Phase 0 prototype projects remain untouched.
- **Branch & verification hygiene:** All work lands on `feat/m4-disguise-ergonomics-hardening` via strict RED→GREEN TDD; both Debug and Release builds (`dotnet build`) and single-file publish (`dotnet publish`) must reach **0 warnings, 0 errors**; all 3 test projects must pass 100%.

## Review Focus

1. **Corrupt `secrets.bin` write-after-corruption data loss:** When `secrets.bin` is corrupted or has an unsupported schema, `DpapiSecretStore` must move it aside once to `{filePath}.corrupt.<timestamp>`, populate `LastWarning`, and surface it via `AppLifecycleCoordinator` startup health check without silently losing forensic evidence or spawning duplicate backups on repeated reads. *(Pinned in Task 2 & Task 6)*
2. **Provider-aware `Normalize()` + DeepLX / custom reverse-proxy routing & key trimming:** `TranslationProviderConfig.Normalize()` must default empty `EndpointUrl` / `ModelId` per provider (never overwriting `DeepL` or `Ollama` with OpenAI's URL); `DeepLProvider` must honor any custom HTTP(S) endpoint even without `"deepl"` in its URL, support both official `translations[0].text` and DeepLX `{"data":"..."}` responses, allow keyless requests only on custom endpoints, reject non-HTTP(S) schemes cleanly, and append `"..."` on truncated scrubbed error snippets; `OpenAiCompatibleProvider` must `.Trim()` stored API keys before constructing `Bearer` headers. *(Pinned in Task 1 & Task 3)*
3. **Time-bounded `AdvanceNext` fast-probe window, DXGI format guard & idle ONNX timer guard:** `RoiDiffDebounceMachine` must hold its half-threshold fast-probe window for `600 ms` across multiple unchanged early frames until either pixels change or the window expires; `RoiDiffSampler.TrySampleFrame` must safely skip unsupported/non-4bpp DXGI formats (e.g. `R16G16B16A16_Float`) and swap R/B channels for `R8G8B8A8` textures; `OnnxOcrEngine.ScheduleIdleUnload()` must allocate zero timers when `!IsLoaded`. *(Pinned in Task 1, Task 2 & Task 3)*
4. **Dual-ROI simultaneous edit, partial clear, cancel & `TextDisguise` resume:** `RoiCropEditorWindow` must display and cut out both `DialogueRoi` and `SpeakerRoi` simultaneously; clearing `SpeakerRoi` alone while retaining `DialogueRoi` must be saveable and persist `SpeakerRoi = null`; resuming `TextDisguise` after edit must apply updated ROIs before re-enabling `_roiSampler` (no stale-ROI frame, no corrupted `ModeBounds[TextDisguise]`); cancelling via `Esc` must leave both ROIs unchanged. *(Pinned in Task 4 & Task 6)*
5. **200-entry searchable history drawer, custom fake-title sanitization & draft protection:** `StealthTextView`'s collapsible drawer must filter all 200 ring entries with case-insensitive multi-token AND matching across `Speaker`, `OriginalText`, and `TranslatedText`, preserve scroll/search results when new OCR lines arrive during an active search, format sanitized `.txt` exports respecting `TranslationMode`, sanitize/clamp custom disguise titles (stripping newlines/control chars, falling back to skin defaults when blank), and preserve unsaved custom-title edits in `ControlCenterWindow` across unrelated `RefreshAll()` callbacks. *(Pinned in Task 1, Task 5 & Task 6)*

---

### Task 1: Core M4 Models, Search/Export Logic & Fast-Probe Debounce (`GhostGal.Core`)

**Files:**
- Create: `src/GhostGal.Core/Ocr/DialogueHistorySearchFilter.cs`
- Modify: `src/GhostGal.Core/Profiles/ProfileModels.cs:122-198`
- Modify: `src/GhostGal.Core/Ocr/OcrModels.cs:40-50`
- Modify: `src/GhostGal.Core/Ocr/RoiDiffDebounceMachine.cs:1-98`
- Modify: `src/GhostGal.Core/Translation/TranslationModels.cs:15-50`
- Test: `tests/GhostGal.Core.Tests/M4DisguiseAndHardeningCoreTests.cs`

**Interfaces:**
- Consumes: Existing `DialogueHistoryEntry`, `TranslationMode`, `GameProfile`, `TranslationProviderId`, `OcrRecognitionResult` in `GhostGal.Core`.
- Produces:
  - `GameProfile` optional fields with defaults: `double DisguiseFontSize = 12.5`, `double DisguiseLineHeight = 1.35`, `string? CustomDisguiseHeaderTitle = null`, `string? CustomDisguiseStatusText = null`, normalized in `GameProfile.Normalize()` (`DisguiseFontSize` clamped `[10.0, 22.0]`, `DisguiseLineHeight` clamped `[1.0, 2.0]`, header sanitized/clamped `<= 80` chars, status `<= 60` chars, control chars stripped, whitespace-only -> `null`).
  - `OcrRecognitionResult(..., string? Warning = null, string? ResolvedLanguageTag = null)`.
  - `TranslationProviderConfig.Normalize()` provider-aware defaults (`DeepL`: `""` / `"deepl-v2"`; `Ollama`: `"http://127.0.0.1:11434/api/chat"` / `"qwen2.5:7b"`; `OpenAiCompatible`/`None`: `"https://api.openai.com/v1/chat/completions"` / `"gpt-4o-mini"`).
  - `RoiDiffDebounceMachine(double changeThreshold = 0.018, int debounceMs = 200, int fastProbeWindowMs = 600)` + `NotifyAdvanceTriggered()` (anchors window on next `Step`) + `NotifyAdvanceTriggered(long nowMs)`.
  - `DialogueHistorySearchFilter.Filter(IReadOnlyList<DialogueHistoryEntry> entries, string? query) -> IReadOnlyList<DialogueHistoryEntry>` and `DialogueHistorySearchFilter.FormatTranscript(IReadOnlyList<DialogueHistoryEntry> entries, TranslationMode mode, bool includeTimestamps = true) -> string`.

- [ ] **Step 1: Write failing unit tests in `tests/GhostGal.Core.Tests/M4DisguiseAndHardeningCoreTests.cs`**

```csharp
[Fact]
public void GameProfile_Normalize_ClampsDisguiseTypographyAndSanitizesFakeTitles()
{
    var p = GameProfile.CreateDefault("k1", "game.exe") with
    {
        DisguiseFontSize = 99.0,
        DisguiseLineHeight = 0.2,
        CustomDisguiseHeaderTitle = "  build\r\nlog\t" + new string('x', 100),
        CustomDisguiseStatusText = "   \t\n  ",
    };
    var norm = p.Normalize();
    Assert.Equal(22.0, norm.DisguiseFontSize);
    Assert.Equal(1.0, norm.DisguiseLineHeight);
    Assert.NotNull(norm.CustomDisguiseHeaderTitle);
    Assert.Equal(80, norm.CustomDisguiseHeaderTitle!.Length);
    Assert.DoesNotContain('\r', norm.CustomDisguiseHeaderTitle);
    Assert.DoesNotContain('\n', norm.CustomDisguiseHeaderTitle);
    Assert.Null(norm.CustomDisguiseStatusText);

    // Non-finite fallback & legacy JSON without M4 fields.
    var nanNorm = (p with { DisguiseFontSize = double.NaN, DisguiseLineHeight = double.PositiveInfinity }).Normalize();
    Assert.Equal(12.5, nanNorm.DisguiseFontSize);
    Assert.Equal(1.35, nanNorm.DisguiseLineHeight);
}

[Fact]
public void TranslationProviderConfig_Normalize_RespectsProviderSpecificDefaults()
{
    var deepl = (TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.DeepL, EndpointUrl = " ", ModelId = "" }).Normalize();
    Assert.Equal(string.Empty, deepl.EndpointUrl);
    Assert.Equal("deepl-v2", deepl.ModelId);

    var ollama = (TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.Ollama, EndpointUrl = "", ModelId = " " }).Normalize();
    Assert.Equal("http://127.0.0.1:11434/api/chat", ollama.EndpointUrl);
    Assert.Equal("qwen2.5:7b", ollama.ModelId);

    var openAi = (TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible, EndpointUrl = "", ModelId = "" }).Normalize();
    Assert.Equal("https://api.openai.com/v1/chat/completions", openAi.EndpointUrl);
    Assert.Equal("gpt-4o-mini", openAi.ModelId);
}

[Fact]
public void RoiDiffDebounceMachine_FastProbeWindowStaysArmedAcrossEarlyUnchangedFrames_AndExpiresAfter600ms()
{
    var m = new RoiDiffDebounceMachine(changeThreshold: 0.04, debounceMs: 200, fastProbeWindowMs: 600);
    byte[] baseFrame = Enumerable.Repeat((byte)100, 64).ToArray();
    byte[] subtleFrame = Enumerable.Repeat((byte)107, 64).ToArray(); // ~0.027 diff: > half (0.02), < full (0.04)

    Assert.Equal(RoiDiffAction.DirtyWaiting, m.Step(baseFrame, 0));
    Assert.Equal(RoiDiffAction.TriggerOcr, m.Step(baseFrame, 250));

    // Arm fast probe, then feed 3 unchanged frames over 300ms BEFORE subtle change arrives at 400ms.
    m.NotifyAdvanceTriggered(1000);
    Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 1050));
    Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 1200));
    Assert.Equal(RoiDiffAction.DirtyWaiting, m.Step(subtleFrame, 1400));
    Assert.Equal(RoiDiffAction.TriggerOcr, m.Step(subtleFrame, 1650));

    // After 600ms window expires with no change, subtle diff (< 0.04) must NOT trigger.
    m.NotifyAdvanceTriggered(2000);
    Assert.Equal(RoiDiffAction.None, m.Step(subtleFrame, 2700));
    Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 2800));
}

[Fact]
public void DialogueHistorySearchFilter_FiltersMultiTokenAcrossSpeakerOriginalAndTranslation_AndFormatsTranscript()
{
    var entries = new[]
    {
        new DialogueHistoryEntry(1, new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), "银花", "海辺へ行こう", "去海边吧", false, 5, 20, null),
        new DialogueHistoryEntry(2, new DateTimeOffset(2026, 12, 30, 10, 0, 5, TimeSpan.Zero), "主角", "今日は暑いね", "今天好热啊", false, 5, 20, null),
    };

    Assert.Equal(2, DialogueHistorySearchFilter.Filter(entries, "  ").Count);
    var match = DialogueHistorySearchFilter.Filter(entries, "银花 海边");
    Assert.Single(match);
    Assert.Equal(1, match[0].SequenceId);
    Assert.Empty(DialogueHistorySearchFilter.Filter(entries, "银花 好热"));

    string bilingual = DialogueHistorySearchFilter.FormatTranscript(entries, TranslationMode.Bilingual, includeTimestamps: false);
    Assert.Contains("[银花] 去海边吧", bilingual);
    Assert.Contains("海辺へ行こう", bilingual);

    string origOnly = DialogueHistorySearchFilter.FormatTranscript(entries, TranslationMode.OriginalOnly, includeTimestamps: false);
    Assert.Contains("[银花] 海辺へ行こう", origOnly);
    Assert.DoesNotContain("去海边吧", origOnly);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test ghost-gal/tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj --filter M4DisguiseAndHardeningCoreTests`
Expected: FAIL with compile errors (`DisguiseFontSize`, `DialogueHistorySearchFilter`, `fastProbeWindowMs` not defined).

- [ ] **Step 3: Implement Core M4 extensions**

  - Add `DisguiseFontSize`, `DisguiseLineHeight`, `CustomDisguiseHeaderTitle`, `CustomDisguiseStatusText` with defaults to `GameProfile` and sanitize/clamp in `GameProfile.Normalize()` in `src/GhostGal.Core/Profiles/ProfileModels.cs`.
  - Add `string? ResolvedLanguageTag = null` trailing optional parameter to `OcrRecognitionResult` in `src/GhostGal.Core/Ocr/OcrModels.cs`.
  - Update `TranslationProviderConfig.Normalize()` in `src/GhostGal.Core/Translation/TranslationModels.cs` to apply provider-specific default `EndpointUrl` and `ModelId`.
  - Update `RoiDiffDebounceMachine` in `src/GhostGal.Core/Ocr/RoiDiffDebounceMachine.cs` to replace single-shot `_fastProbeArmed` with a time-bounded window (`_fastProbeWindowMs`, default `600 ms`, cleared on first change or expiry) supporting both `NotifyAdvanceTriggered()` (anchors on next `Step`) and `NotifyAdvanceTriggered(long nowMs)`.
  - Create `src/GhostGal.Core/Ocr/DialogueHistorySearchFilter.cs` with `Filter(...)` (whitespace-split multi-token case-insensitive AND match over `Speaker`, `OriginalText`, `TranslatedText`) and `FormatTranscript(...)`.

- [ ] **Step 4: Run Core tests to verify all pass**

Run: `dotnet test ghost-gal/tests/GhostGal.Core.Tests/GhostGal.Core.Tests.csproj`
Expected: PASS (all existing 69 + new M4 Core tests pass, 0 warnings).

- [ ] **Step 5: Commit Task 1**

```bash
git add src/GhostGal.Core tests/GhostGal.Core.Tests
git commit -m "feat(core): add M4 disguise profile settings, history filter, and 600ms fast-probe window"
```

---

### Task 2: DPAPI Corrupt-File Forensic Recovery & DXGI Format Guard (`GhostGal.Platform.Win32` & `GhostGal.Capture`)

**Files:**
- Modify: `src/GhostGal.Platform.Win32/DpapiSecretStore.cs:1-145`
- Modify: `src/GhostGal.Capture/RoiDiffSampler.cs:1-283`
- Test: `tests/GhostGal.Platform.Win32.Tests/M3PlatformAndSamplerTests.cs`

**Interfaces:**
- Consumes: Task 1's `RoiDiffDebounceMachine` (600ms fast-probe window), `PathSanitizer`.
- Produces:
  - `DpapiSecretStore.LastWarning` (`string?`) and `DpapiSecretStore.ValidateStoreHealth() -> string?` (loads once under lock, creates single `.corrupt.<yyyyMMddHHmmssfff>` forensic backup if JSON or schema is invalid, returns warning or `null`).
  - `RoiDiffSampler.IsSupported4BppFormat(Format format) -> bool` (accepts `B8G8R8A8_UNorm`, `B8G8R8A8_UNorm_SRgb`, `R8G8B8A8_UNorm`, `R8G8B8A8_UNorm_SRgb`), safe skip on unsupported formats (e.g., `R16G16B16A16_Float`), staging recreation on format change, and R/B channel swap into BGRA when source is `R8G8B8A8*`.

- [ ] **Step 1: Write failing tests in `tests/GhostGal.Platform.Win32.Tests/M3PlatformAndSamplerTests.cs`**

```csharp
[Fact]
public void DpapiSecretStore_CorruptFile_CreatesSingleForensicBackup_SetsWarning_AndAllowsCleanRewrite()
{
    string path = Path.Combine(_tempDir, "secrets.bin");
    File.WriteAllText(path, "{ broken json !!!");

    var store = new DpapiSecretStore(path);
    string? warn = store.ValidateStoreHealth();
    Assert.False(string.IsNullOrWhiteSpace(warn));
    Assert.Equal(warn, store.LastWarning);

    var backups = Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*");
    Assert.Single(backups);
    Assert.Equal("{ broken json !!!", File.ReadAllText(backups[0]));

    // Repeated reads must NOT create duplicate backups.
    Assert.False(store.HasSecret("openai"));
    Assert.Single(Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*"));

    // Subsequent write succeeds cleanly and round-trips.
    store.SetSecret("deepl", "key-after-recovery");
    Assert.Equal("key-after-recovery", new DpapiSecretStore(path).GetSecret("deepl"));
}

[Fact]
public void RoiDiffSampler_UnsupportedFormatSkipsSafely_AndRgbaSwapsChannelsToBgra()
{
    Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.B8G8R8A8_UNorm));
    Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.B8G8R8A8_UNorm_SRgb));
    Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.R8G8B8A8_UNorm));
    Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.R8G8B8A8_UNorm_SRgb));
    Assert.False(RoiDiffSampler.IsSupported4BppFormat(Format.R16G16B16A16_Float));
    Assert.False(RoiDiffSampler.IsSupported4BppFormat(Format.NV12));

    var hr = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
        [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0], out var device, out var context);
    Assert.True(hr.Success && device is not null && context is not null);
    using (device) using (context)
    {
        using var hdrTex = device!.CreateTexture2D(new Texture2DDescription
        {
            Width = 64, Height = 64, MipLevels = 1, ArraySize = 1,
            Format = Format.R16G16B16A16_Float, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource,
        });
        byte[] rgba = new byte[64 * 64 * 4];
        for (int i = 0; i < rgba.Length; i += 4) { rgba[i] = 200; rgba[i + 1] = 50; rgba[i + 2] = 10; rgba[i + 3] = 255; }
        using var rgbaTex = CreateTexture(device!, 64, 64, rgba, Format.R8G8B8A8_UNorm);

        var captured = new List<RoiFrameBitmap>();
        using var sampler = new RoiDiffSampler(sampleIntervalMs: 50, debounceMs: 100);
        sampler.Enable(device!, new NormalizedRect(0.1, 0.1, 0.8, 0.8), null, (dlg, _) => captured.Add(dlg));

        sampler.TrySampleFrame(context!, hdrTex, 1000);
        Assert.Equal(0, sampler.StagingReadbackCount);

        for (int i = 0; i < 6; i++) sampler.TrySampleFrame(context!, rgbaTex, 2000 + (i * 60));
        Assert.Single(captured);
        Assert.Equal(10, captured[0].BgraPixels[0]);  // B
        Assert.Equal(50, captured[0].BgraPixels[1]);  // G
        Assert.Equal(200, captured[0].BgraPixels[2]); // R
        Assert.Equal(255, captured[0].BgraPixels[3]); // A
    }
}
```

- [ ] **Step 2: Run targeted tests to verify they fail**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter "DpapiSecretStore_CorruptFile|RoiDiffSampler_UnsupportedFormat"`
Expected: FAIL with compile errors (`ValidateStoreHealth`, `LastWarning`, `IsSupported4BppFormat` not defined).

- [ ] **Step 3: Implement forensic backup in `DpapiSecretStore` and format guard in `RoiDiffSampler`**

  - In `src/GhostGal.Platform.Win32/DpapiSecretStore.cs`: add `_lastWarning`, `LastWarning`, `ValidateStoreHealth()`, and move corrupt/invalid-schema file aside to `{_filePath}.corrupt.{yyyyMMddHHmmssfff}` inside `LoadMapLocked()`, setting sanitized `_lastWarning` (clearing `_lastWarning` when valid store loads or clean rewrite succeeds — or keeping startup warning readable until next clean load).
  - In `src/GhostGal.Capture/RoiDiffSampler.cs`: add `IsSupported4BppFormat(Format)`, guard `TrySampleFrame` before `EnsureStagingLocked`, track `_dlgStagingFormat` / `_spkStagingFormat` so staging reallocates if format changes, and handle `R8G8B8A8*` R/B channel order in both `DownsampleToGrayPatch` and `CopyMappedToBgraBitmap`.

- [ ] **Step 4: Run Platform.Win32 tests to verify pass**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter M3PlatformAndSamplerTests`
Expected: PASS (all 4 tests in `M3PlatformAndSamplerTests` pass).

- [ ] **Step 5: Commit Task 2**

```bash
git add src/GhostGal.Platform.Win32/DpapiSecretStore.cs src/GhostGal.Capture/RoiDiffSampler.cs tests/GhostGal.Platform.Win32.Tests/M3PlatformAndSamplerTests.cs
git commit -m "fix(platform,capture): add DPAPI corrupt-file forensic backup and RoiDiffSampler DXGI format guard"
```

---

### Task 3: DeepLX / Custom Reverse-Proxy Support & OCR Engine Hardening (`GhostGal.OcrAndTranslate`)

**Files:**
- Modify: `src/GhostGal.OcrAndTranslate/Providers/DeepLProvider.cs:1-100`
- Modify: `src/GhostGal.OcrAndTranslate/Providers/OllamaProvider.cs:1-73`
- Modify: `src/GhostGal.OcrAndTranslate/Providers/OpenAiCompatibleProvider.cs:1-89`
- Modify: `src/GhostGal.OcrAndTranslate/WinRtOcrEngine.cs:40-125`
- Modify: `src/GhostGal.OcrAndTranslate/OnnxOcrEngine.cs:20-60`
- Test: `tests/GhostGal.OcrAndTranslate.Tests/TranslationProviderTests.cs`
- Test: `tests/GhostGal.OcrAndTranslate.Tests/OcrEngineTests.cs`

**Interfaces:**
- Consumes: Task 1's provider-aware `TranslationProviderConfig.Normalize()` and `OcrRecognitionResult.ResolvedLanguageTag`.
- Produces:
  - `DeepLProvider`: calls `request.Config.Normalize()`, honors any custom HTTP(S) `EndpointUrl` (excluding empty and legacy OpenAI placeholder `https://api.openai.com/v1/chat/completions`), auto-selects official `api-free.deepl.com` (`:fx` key) / `api.deepl.com` when default, requires key only on official hosts, sends DeepLX payload (`{"text":"...","source_lang":...,"target_lang":...}`) when custom path ends with `/translate` (and not `/v2/translate`), accepts both `translations[0].text` and `data` JSON shapes, trims optional key, appends `"..."` on truncated scrubbed error snippets.
  - `DeepLProvider.IsCustomEndpoint(string? endpointUrl) -> bool` (reused by `ControlCenterWindow` to show optional-key hint for custom DeepLX endpoints!).
  - `OllamaProvider`: calls `request.Config.Normalize()`.
  - `OpenAiCompatibleProvider`: `.Trim()` API key before `AuthenticationHeaderValue("Bearer", trimmedKey)` and `PathSanitizer.ScrubSecret`.
  - `WinRtOcrEngine`: returns actual `ResolvedLanguageTag` (e.g. `"zh-Hans-CN"` or `"ja"`) on `OcrRecognitionResult`.
  - `OnnxOcrEngine`: `IsIdleUnloadScheduled` property; `ScheduleIdleUnload()` returns immediately without creating a `Timer` when `!IsLoaded`.

- [ ] **Step 1: Write failing tests in `TranslationProviderTests.cs` and `OcrEngineTests.cs`**

```csharp
// TranslationProviderTests.cs
[Fact]
public async Task DeepLProvider_HonorsCustomDeepLxEndpointWithoutApiKey_AndParsesDataField()
{
    Uri? capturedUri = null;
    string? capturedBody = null;
    bool hadAuthHeader = false;
    using var http = new HttpClient(new StubHttpHandler(async (req, ct) =>
    {
        capturedUri = req.RequestUri;
        hadAuthHeader = req.Headers.Contains("Authorization");
        capturedBody = await req.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"code":200,"data":"早上好，前辈。"}""", Encoding.UTF8, "application/json"),
        };
    }));

    var cfg = TranslationProviderConfig.CreateDefault() with
    {
        Provider = TranslationProviderId.DeepL,
        EndpointUrl = "http://127.0.0.1:1188/translate",
        SourceLang = "ja",
        TargetLang = "zh-CN",
    };

    var provider = new TranslationProviderFactory(new InMemorySecretStore(), http).Create(cfg);
    string res = await provider.TranslateAsync(new TranslationRequest(1, "おはよう、先輩。", null, [], cfg), CancellationToken.None);
    Assert.Equal("早上好，前辈。", res);
    Assert.Equal("http://127.0.0.1:1188/translate", capturedUri?.ToString());
    Assert.False(hadAuthHeader);
    Assert.Contains("\"text\":\"おはよう、先輩。\"", capturedBody!);
}

[Fact]
public async Task DeepLProvider_HonorsCustomReverseProxyV2WithoutDeepLInHostname_AndTruncatesLongErrorsWithEllipsis()
{
    const string key = "proxy-secret-98765";
    var secrets = new InMemorySecretStore();
    secrets.SetSecret(TranslationSecretKeys.DeepLApiKey, key);
    Uri? capturedUri = null;
    string? capturedBody = null;
    using var okHttp = new HttpClient(new StubHttpHandler(async (req, ct) =>
    {
        capturedUri = req.RequestUri;
        capturedBody = await req.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"translations":[{"text":"反代译文"}]}""", Encoding.UTF8, "application/json"),
        };
    }));
    var cfg = TranslationProviderConfig.CreateDefault() with
    {
        Provider = TranslationProviderId.DeepL,
        EndpointUrl = "https://proxy.example.test/v2/translate",
    };
    Assert.True(DeepLProvider.IsCustomEndpoint(cfg.EndpointUrl));
    Assert.False(DeepLProvider.IsCustomEndpoint("https://api-free.deepl.com/v2/translate"));

    var provider = new TranslationProviderFactory(secrets, okHttp).Create(cfg);
    string res = await provider.TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
    Assert.Equal("反代译文", res);
    Assert.Equal("https://proxy.example.test/v2/translate", capturedUri?.ToString());
    Assert.Contains("\"text\":[\"テスト\"]", capturedBody!);

    string longErr = $"Upstream failure for {key}: " + new string('E', 220);
    using var errHttp = new HttpClient(new StubHttpHandler((_, _) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent(longErr) })));
    var ex = await Assert.ThrowsAsync<TranslationProviderException>(() =>
        new TranslationProviderFactory(secrets, errHttp).Create(cfg)
            .TranslateAsync(new TranslationRequest(2, "テスト", null, [], cfg), CancellationToken.None));
    Assert.DoesNotContain(key, ex.Message, StringComparison.Ordinal);
    Assert.EndsWith("...", ex.Message, StringComparison.Ordinal);
}

[Fact]
public async Task OpenAiCompatibleProvider_TrimsWhitespaceInStoredApiKey()
{
    var secrets = new InMemorySecretStore();
    secrets.SetSecret(TranslationSecretKeys.OpenAiApiKey, "  sk-trimmed-123 \r\n");
    string? capturedAuth = null;
    using var http = new HttpClient(new StubHttpHandler((req, _) =>
    {
        capturedAuth = req.Headers.Authorization?.ToString();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"choices":[{"message":{"content":"已修剪密钥"}}]}""", Encoding.UTF8, "application/json"),
        });
    }));
    var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };
    string res = await new TranslationProviderFactory(secrets, http).Create(cfg)
        .TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
    Assert.Equal("已修剪密钥", res);
    Assert.Equal("Bearer sk-trimmed-123", capturedAuth);
}

[Fact]
public async Task OllamaProvider_NormalizesBlankEndpointAndModelToLocalDefaults()
{
    Uri? capturedUri = null;
    string? capturedBody = null;
    using var http = new HttpClient(new StubHttpHandler(async (req, ct) =>
    {
        capturedUri = req.RequestUri;
        capturedBody = await req.Content!.ReadAsStringAsync(ct);
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"message":{"role":"assistant","content":"默认本地译文"}}""", Encoding.UTF8, "application/json"),
        };
    }));
    var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.Ollama, EndpointUrl = "  ", ModelId = "" };
    string res = await new TranslationProviderFactory(new InMemorySecretStore(), http).Create(cfg)
        .TranslateAsync(new TranslationRequest(1, "テスト", null, [], cfg), CancellationToken.None);
    Assert.Equal("默认本地译文", res);
    Assert.Equal("http://127.0.0.1:11434/api/chat", capturedUri?.ToString());
    Assert.Contains("\"model\":\"qwen2.5:7b\"", capturedBody!);
}

// OcrEngineTests.cs
[Fact]
public void OnnxOcrEngine_ScheduleIdleUnload_WhenNotLoaded_DoesNotCreateTimer()
{
    var mgr = new OnnxModelManager(Path.Combine(_tempDir, "empty-models"));
    using var engine = new OnnxOcrEngine(mgr, TimeSpan.FromMilliseconds(50));
    Assert.False(engine.IsLoaded);
    engine.ScheduleIdleUnload();
    Assert.False(engine.IsIdleUnloadScheduled);
}

[Fact]
public async Task WinRtOcrEngine_PopulatesResolvedLanguageTag_OnSuccessfulRecognition()
{
    var installed = WinRtOcrEngine.GetInstalledLanguageTags();
    if (installed.Count == 0) return;

    var engine = new WinRtOcrEngine();
    var bmp = RenderSimpleTestBitmap(320, 80, "Hello World 123");
    var res = await engine.RecognizeAsync(bmp, OcrLanguage.Auto, CancellationToken.None);
    Assert.True(res.Succeeded);
    Assert.False(string.IsNullOrWhiteSpace(res.ResolvedLanguageTag));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test ghost-gal/tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj`
Expected: FAIL on the new M4 tests (`DeepLProvider` rejects missing key / rewrites URL, `OpenAiCompatibleProvider` throws `FormatException` on newline in key, `IsIdleUnloadScheduled` not defined, `ResolvedLanguageTag` null).

- [ ] **Step 3: Implement provider and OCR hardening**

  - Update `src/GhostGal.OcrAndTranslate/Providers/DeepLProvider.cs` with `IsCustomEndpoint(string? endpointUrl)`, normalized config, HTTP(S) URI validation, DeepLX `/translate` vs official `/v2/translate` payload & dual response parser (`translations[0].text` + `data`), trimmed optional key, and `...` error truncation with secret scrubbing.
  - Update `src/GhostGal.OcrAndTranslate/Providers/OllamaProvider.cs` to call `request.Config.Normalize()`.
  - Update `src/GhostGal.OcrAndTranslate/Providers/OpenAiCompatibleProvider.cs` to `.Trim()` `apiKey` before building `AuthenticationHeaderValue` and scrubbing errors.
  - Update `src/GhostGal.OcrAndTranslate/WinRtOcrEngine.cs` to return `resolvedTag = engine.RecognizerLanguage?.LanguageTag ?? chosenTag` in `OcrRecognitionResult`.
  - Update `src/GhostGal.OcrAndTranslate/OnnxOcrEngine.cs` to expose `public bool IsIdleUnloadScheduled` and early-return in `ScheduleIdleUnload()` when `_detSession is null && _recSession is null`.

- [ ] **Step 4: Run `GhostGal.OcrAndTranslate.Tests` to verify all pass**

Run: `dotnet test ghost-gal/tests/GhostGal.OcrAndTranslate.Tests/GhostGal.OcrAndTranslate.Tests.csproj`
Expected: PASS (all existing + new M4 tests pass, 0 warnings).

- [ ] **Step 5: Commit Task 3**

```bash
git add src/GhostGal.OcrAndTranslate tests/GhostGal.OcrAndTranslate.Tests
git commit -m "feat(ocr,translate): support DeepLX/custom proxies, WinRT resolved language tag, and ONNX timer guard"
```

---

### Task 4: Dual-ROI Visual Editor & Atomic Coordinator Integration (`GhostGal.App`)

**Files:**
- Modify: `src/GhostGal.App/Views/RoiCropEditorWindow.xaml:1-116`
- Modify: `src/GhostGal.App/Views/RoiCropEditorWindow.xaml.cs:1-297`
- Modify: `src/GhostGal.App/Services/AppLifecycleCoordinator.cs` (startup secret health check, `ApplyDualRoi`, `WinRT-OCR [tag] Xms` banner)
- Modify: `src/GhostGal.App/App.xaml.cs:145-205`
- Test: `tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs` (Dual-ROI + startup warning tests)

**Interfaces:**
- Consumes: Task 2's `DpapiSecretStore.ValidateStoreHealth()`, Task 3's `OcrRecognitionResult.ResolvedLanguageTag`.
- Produces:
  - `public enum RoiEditTarget { Dialogue = 0, Speaker = 1 }`
  - `public sealed record DualRoiCropResult(NormalizedRect? DialogueRoi, NormalizedRect? SpeakerRoi)`
  - `RoiCropEditorWindow(PixelRect stageScreenRect, PixelSize stageSize, PixelSize capturedFrameSize, NormalizedRect? existingDialogueRoi = null, NormalizedRect? existingSpeakerRoi = null)` with `DualRoiCropResult? Result`, `event Action<DualRoiCropResult?>? Completed`, and programmatic helpers `SetActiveEditTarget(RoiEditTarget target)`, `ApplyPresetForActiveTarget(NormalizedRect roi)`, `ClearSpeakerRoi()`, `TryCommit()` for deterministic WPF STA testing.
  - `AppLifecycleCoordinator.ApplyDualRoi(NormalizedRect? dialogueRoi, NormalizedRect? speakerRoi, bool switchToCroppedStrip = true)` (atomic profile persist + single crop/sampler update).

- [ ] **Step 1: Write failing STA integration tests in `tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs`**

```csharp
[Fact]
public void DualRoiEditor_SimultaneouslyEditsDialogueAndSpeaker_SupportsClearSpeakerAndCancel()
{
    RunOnSta(() =>
    {
        var initDlg = new NormalizedRect(0.05, 0.72, 0.90, 0.24);
        var initSpk = new NormalizedRect(0.05, 0.63, 0.25, 0.08);
        var win = new RoiCropEditorWindow(new PixelRect(100, 100, 740, 460), new PixelSize(640, 360), new PixelSize(1280, 720), initDlg, initSpk);
        win.Show();
        PumpDispatcher(80);
        win.SetActiveEditTarget(RoiEditTarget.Speaker);
        win.ClearSpeakerRoi();
        Assert.True(win.TryCommit());
        Assert.NotNull(win.Result);
        Assert.Equal(initDlg, win.Result!.DialogueRoi);
        Assert.Null(win.Result!.SpeakerRoi);

        var win2 = new RoiCropEditorWindow(new PixelRect(100, 100, 740, 460), new PixelSize(640, 360), new PixelSize(1280, 720), initDlg, null);
        win2.Show();
        PumpDispatcher(80);
        win2.SetActiveEditTarget(RoiEditTarget.Speaker);
        win2.ApplyPresetForActiveTarget(initSpk);
        Assert.True(win2.TryCommit());
        Assert.Equal(initDlg, win2.Result!.DialogueRoi);
        Assert.Equal(initSpk, win2.Result!.SpeakerRoi);
    });
}

[Fact]
public void AppLifecycleCoordinator_ApplyDualRoi_PersistsAtomically_AndSurfacesCorruptSecretWarningOnStartup()
{
    RunOnSta(() =>
    {
        string secretsPath = Path.Combine(_tempDir, "secrets.bin");
        File.WriteAllText(secretsPath, "{ corrupt secrets");
        using var coordinator = new AppLifecycleCoordinator(
            journalPath: Path.Combine(_tempDir, "j.json"),
            profileStorePath: Path.Combine(_tempDir, "p.json"),
            settingsStorePath: Path.Combine(_tempDir, "s.json"),
            secretStore: new DpapiSecretStore(secretsPath));
        Assert.False(string.IsNullOrWhiteSpace(coordinator.ActiveWarning));
        Assert.Single(Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*"));

        // Attach dummy, ApplyDualRoi(dlg, spk), verify persisted profiles.json has both, then clear speaker via ApplyDualRoi(dlg, null).
        var dlg = new NormalizedRect(0.06, 0.74, 0.88, 0.20);
        var spk = new NormalizedRect(0.06, 0.65, 0.24, 0.08);
        coordinator.ApplyDualRoi(dlg, spk, switchToCroppedStrip: false);
        Assert.Equal(dlg, coordinator.ActiveProfile!.DialogueRoi);
        Assert.Equal(spk, coordinator.ActiveProfile!.SpeakerRoi);
        coordinator.ApplyDualRoi(dlg, null, switchToCroppedStrip: false);
        Assert.Equal(dlg, coordinator.ActiveProfile!.DialogueRoi);
        Assert.Null(coordinator.ActiveProfile!.SpeakerRoi);
    });
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter M4DisguiseErgonomicsE2ETests`
Expected: FAIL (`DualRoiCropResult`, `ApplyDualRoi`, `SetActiveEditTarget` not defined).

- [ ] **Step 3: Implement Dual-ROI visual editor and coordinator wiring**

  - Update `src/GhostGal.App/Views/RoiCropEditorWindow.xaml` & `.xaml.cs`:
    - Render two independent boxes (`DialogueBorder` + `DialogueBadge` in cyan/accent, `SpeakerBorder` + `SpeakerBadge` in emerald `#10B981`) and exclude both from `ScrimPath` simultaneously.
    - Toolbar provides mode toggle (`① 对话区 ROI` / `② 角色名 ROI`, hotkeys `1` / `2`), context-sensitive quick presets (`底框 25%` / `底框 30%` / `居中 80%×25%` for Dialogue; `左上角色框` relative to Dialogue top / `居中角色框` / `清除角色名` for Speaker), `应用并保存 (Enter)` (enabled whenever `DialogueRoi` is valid), and `取消 (Esc)`.
  - Update `src/GhostGal.App/Services/AppLifecycleCoordinator.cs`:
    - In constructor: if `_secretStore is DpapiSecretStore dpapi`, call `dpapi.ValidateStoreHealth()` and log/set `"secrets"` warning when non-null.
    - Add `ApplyDualRoi(NormalizedRect? dialogueRoi, NormalizedRect? speakerRoi, bool switchToCroppedStrip = true)`.
    - In `RunOcrAndTranslateAsync`: format status banner using `dlgRes.ResolvedLanguageTag` (`"{dlgRes.EngineName} [{dlgRes.ResolvedLanguageTag}] {dlgRes.ElapsedMs}ms"` when non-null).
  - Update `src/GhostGal.App/App.xaml.cs` `ShowRoiCropEditor()`:
    - Pass both `DialogueRoi` and `SpeakerRoi` to `RoiCropEditorWindow`.
    - On `Completed(result)`: if `result is null`, `EndRoiEditOverlay(editSnap, restorePriorBoundsAndCrop: true)`; otherwise apply `ApplyDualRoi(result.DialogueRoi, result.SpeakerRoi, switchToCroppedStrip: false)` BEFORE `EndRoiEditOverlay(editSnap, restorePriorBoundsAndCrop: false)` (so `TextDisguise` resumes `_roiSampler` with the already-updated ROIs!), and if `_pendingModeAfterRoiCrop` was set or `editSnap.PriorMode == FullVisual && result.DialogueRoi.HasValue`, transition smoothly to the pending mode or `CroppedStrip`.

- [ ] **Step 4: Run Platform.Win32 tests to verify Dual-ROI & existing M1–M3 tests pass**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter "M4DisguiseErgonomicsE2ETests|AppHostIntegrationTests"`
Expected: PASS.

- [ ] **Step 5: Commit Task 4**

```bash
git add src/GhostGal.App/Views/RoiCropEditorWindow.xaml src/GhostGal.App/Views/RoiCropEditorWindow.xaml.cs src/GhostGal.App/Services/AppLifecycleCoordinator.cs src/GhostGal.App/App.xaml.cs tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs
git commit -m "feat(app): upgrade RoiCropEditorWindow to simultaneous Dual-ROI editor and surface DPAPI/OCR status"
```

---

### Task 5: 200-Entry Searchable History Drawer, Disguise Typography & Custom Fake Titles (`GhostGal.App`)

**Files:**
- Modify: `src/GhostGal.App/Views/StealthTextView.xaml:1-142`
- Modify: `src/GhostGal.App/Views/StealthTextView.xaml.cs:1-275`
- Modify: `src/GhostGal.App/Services/AppLifecycleCoordinator.cs` (`PreviewDisguiseTypography`, passing full disguise appearance to `StealthTextView` on `TextDisguise` enter & `UpdateActiveProfile`)
- Modify: `src/GhostGal.App/Views/ControlCenterWindow.xaml` (Tab 4 Card 1 typography sliders + custom fake header/status inputs + Card 3 DeepLX helper note)
- Modify: `src/GhostGal.App/Views/ControlCenterWindow.xaml.cs` (debounced typography slider save, `_hasUnsavedDisguiseTitleDraft` guard, reset-to-default button, DeepLX custom-endpoint optional-key status)
- Test: `tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs` (History drawer + typography + custom title + ControlCenter draft tests)

**Interfaces:**
- Consumes: Task 1's `GameProfile` M4 fields (`DisguiseFontSize`, `DisguiseLineHeight`, `CustomDisguiseHeaderTitle`, `CustomDisguiseStatusText`), `DialogueHistorySearchFilter`, and Task 3's `DeepLProvider.IsCustomEndpoint`.
- Produces:
  - `StealthTextView.ApplyDisguiseAppearance(DisguiseSkinKind skin, double fontSize, double lineHeightMultiplier, string? customHeaderTitle, string? customStatusText)`
  - `StealthTextView` drawer API: `IsHistoryDrawerOpen`, `SearchQuery`, `RenderedRowCount`, `EffectiveHeaderTitle`, `EffectiveStatusRightText`, `EffectiveFontSize`, `EffectiveLineHeightMultiplier`, `SetHistoryDrawerOpen(bool open)`, `SetSearchQuery(string? query)`, `BuildFormattedTranscript()`, `ExportTranscriptToFile(string filePath)`.
  - `AppLifecycleCoordinator.PreviewDisguiseTypography(double? fontSize = null, double? lineHeight = null)` (live slider preview without disk write; title edits/resets persist explicitly via `UpdateActiveProfile`).

- [ ] **Step 1: Write failing STA tests in `tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs`**

```csharp
[Fact]
public void StealthTextView_HistoryDrawer_FiltersAll200Entries_ExportsTranscript_AndAppliesCustomTypographyAndTitles()
{
    RunOnSta(() =>
    {
        var view = new StealthTextView();
        var entries = Enumerable.Range(1, 200)
            .Select(i => new DialogueHistoryEntry(
                i, DateTimeOffset.UtcNow.AddSeconds(i),
                i == 1 ? "银花" : "旁白",
                i == 1 ? "海辺の約束" : $"普通台词 #{i}",
                i == 1 ? "海边的约定" : $"Line #{i}",
                false, 4, 10, null))
            .ToArray();

        view.SetTranslationMode(TranslationMode.Bilingual);
        view.UpdateDialogue(entries);
        Assert.False(view.IsHistoryDrawerOpen);
        Assert.Equal(40, view.RenderedRowCount);

        view.SetHistoryDrawerOpen(true);
        Assert.Equal(200, view.RenderedRowCount);

        view.SetSearchQuery("银花 约定");
        Assert.Equal(1, view.RenderedRowCount);

        string exportPath = Path.Combine(_tempDir, "history.txt");
        view.ExportTranscriptToFile(exportPath);
        string exported = File.ReadAllText(exportPath, Encoding.UTF8);
        Assert.Contains("[银花] 海边的约定", exported);
        Assert.DoesNotContain("普通台词 #200", exported);

        view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 16.5, 1.6, "nginx — access.log", "200 OK · 0 errors");
        Assert.Equal("nginx — access.log", view.EffectiveHeaderTitle);
        Assert.Equal("200 OK · 0 errors", view.EffectiveStatusRightText);
        Assert.Equal(16.5, view.EffectiveFontSize);
        Assert.Equal(1.6, view.EffectiveLineHeightMultiplier);

        view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 12.5, 1.35, null, null);
        Assert.Contains("dotnet watch", view.EffectiveHeaderTitle);
    });
}

[Fact]
public void ControlCenter_PersistsDisguiseTypographyAndCustomTitles_AndPreservesUnsavedTitleDraftAcrossRefresh()
{
    RunOnSta(() =>
    {
        // Attach dummy, update DisguiseFontSize=15.5, DisguiseLineHeight=1.5, CustomDisguiseHeaderTitle="tsc --watch",
        // verify profiles.json round-trip and ControlCenterWindow opens & refreshes cleanly without losing unsaved title draft.
        Assert.Equal(15.5, reloadedProfile.DisguiseFontSize);
        Assert.Equal(1.5, reloadedProfile.DisguiseLineHeight);
        Assert.Equal("tsc --watch", reloadedProfile.CustomDisguiseHeaderTitle);
    });
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter "StealthTextView_HistoryDrawer|ControlCenter_PersistsDisguise"`
Expected: FAIL (`ApplyDisguiseAppearance`, `SetHistoryDrawerOpen`, `ExportTranscriptToFile` not defined).

- [ ] **Step 3: Implement `StealthTextView` drawer & typography + `ControlCenterWindow` Tab 4 controls**

  - Update `src/GhostGal.App/Views/StealthTextView.xaml` & `.xaml.cs`:
    - Add `历史 (N)` toggle button in header bar + collapsible `HistoryDrawerBar` (search `TextBox`, match count, `清除`, `复制全部`, `导出 .txt`).
    - Switch dialogue stream container to a virtualized `ListBox` (transparent chrome, `VirtualizingPanel.IsVirtualizing="True"`, `VirtualizingPanel.VirtualizationMode="Recycling"`, `ScrollViewer.CanContentScroll="True"`) so all 200 entries render instantaneously with zero idle CPU.
    - Preserve search view (skip auto-scroll to bottom) when `IsHistoryDrawerOpen && !string.IsNullOrWhiteSpace(_searchQuery)`.
    - Apply `PrimaryLineHeight` / `SecondaryLineHeight` (`LineStackingStrategy="BlockLineHeight"`) and custom header/status title with fallback to skin defaults.
  - Update `src/GhostGal.App/Services/AppLifecycleCoordinator.cs`:
    - Call `ApplyDisguiseAppearance(...)` whenever entering `TextDisguise` or mutating active profile; add `PreviewDisguiseTypography(double? fontSize = null, double? lineHeight = null)` for live slider preview without disk thrash.
  - Update `src/GhostGal.App/Views/ControlCenterWindow.xaml` & `.xaml.cs`:
    - Add Disguise Font Size (`10–22 px`), Line Height (`1.0–2.0×`) sliders with live preview + debounced save (`FlushPendingSliderSave`), plus Custom Fake Header Title & Status Bar inputs with `_hasUnsavedDisguiseTitleDraft` guard, `应用假标题` & `恢复皮肤默认` buttons.
    - Add DeepLX helper hint in Card 3 and update `UpdateSecretStatusDisplay` using `DeepLProvider.IsCustomEndpoint(TxtEndpointUrl.Text)` so custom DeepLX URLs show `"可选密钥（自定义 DeepLX/反代可留空）"`.

- [ ] **Step 4: Run Platform.Win32 tests to verify pass**

Run: `dotnet test ghost-gal/tests/GhostGal.Platform.Win32.Tests/GhostGal.Platform.Win32.Tests.csproj --filter "M4DisguiseErgonomicsE2ETests|M3TextDisguiseE2ETests"`
Expected: PASS.

- [ ] **Step 5: Commit Task 5**

```bash
git add src/GhostGal.App/Views/StealthTextView.xaml src/GhostGal.App/Views/StealthTextView.xaml.cs src/GhostGal.App/Views/ControlCenterWindow.xaml src/GhostGal.App/Views/ControlCenterWindow.xaml.cs src/GhostGal.App/Services/AppLifecycleCoordinator.cs tests/GhostGal.Platform.Win32.Tests/M4DisguiseErgonomicsE2ETests.cs
git commit -m "feat(app): add 200-entry searchable history drawer, disguise typography, and custom fake titles"
```

---

### Task 6: Single-File 0-Warning Publish, Full M4 Verification, Benchmark & Docs Sync

**Files:**
- Modify: `src/GhostGal.App/GhostGal.App.csproj` (fix `ExcludeStaticLibsFromPublish` target ordering for 0-warning `dotnet publish`, bump version to `0.4.0`)
- Create: `docs/superpowers/m4/m4-verification-report.md`
- Modify: `README.md` (add M4 feature highlights: Dual-ROI editor, 200-entry searchable history drawer, custom typography/fake titles, DeepLX reverse proxy)
- Modify: `CHANGELOG.md` (add `[0.4.0]` / M4 entry)
- Modify: `docs/superpowers/specs/2026-12-28-ghost-gal-design.md` (append brief M4 status revision note)

**Interfaces:**
- Consumes: Tasks 1–5 complete and green.
- Produces: 0-warning Debug/Release build, 0-warning single-file publish, fresh Release PWS/CPU benchmark JSON, sanitized `docs/superpowers/m4/m4-verification-report.md`, updated `README.md` & `CHANGELOG.md`.

- [ ] **Step 1: Fix `NETSDK1236` single-file publish warning and bump version to `0.4.0` in `src/GhostGal.App/GhostGal.App.csproj`**

  - Change `ExcludeStaticLibsFromPublish` target to `BeforeTargets="_ComputeFilesToBundle;GenerateSingleFileBundle"` (after `ComputeFilesToPublish`) so `onnxruntime.lib` is stripped before the single-file bundler validates inputs.
  - Bump `<Version>0.4.0</Version>`, `<AssemblyVersion>0.4.0.0</AssemblyVersion>`, `<FileVersion>0.4.0.0</FileVersion>`.

- [ ] **Step 2: Run full Debug + Release builds, full 3 test suites, static red-line audit, and single-file publish verification**

Run:
- `dotnet build ghost-gal/GhostGal.sln -c Debug` (Expected: 0 warnings, 0 errors)
- `dotnet build ghost-gal/GhostGal.sln -c Release` (Expected: 0 warnings, 0 errors)
- `dotnet test ghost-gal/GhostGal.sln -c Debug --no-build` (Expected: 100% PASS across all 3 test projects)
- `dotnet publish ghost-gal/src/GhostGal.App/GhostGal.App.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o <temp-verify-dir>` (Expected: **0 warnings**, 0 errors, no `NETSDK1236`)
- Static audit via PowerShell `Select-String`:
  - ZERO `SendInput` / injection in `src/`
  - ZERO `Staging` / `CopyResource` / `Map` in `src/GhostGal.Capture/D3D11ProjectionRenderer.cs`
  - ZERO `AllowsTransparency` / `CS_OWNDC` in `src/GhostGal.App/Hosting/NativeOverlayWindowHost.cs`
  - ZERO edits under `spikes/`
  - ZERO leaked local paths or handles in `docs/superpowers/m4/m4-verification-report.md`, `README.md`, `CHANGELOG.md`.

- [ ] **Step 3: Run Release Layer 1 benchmark (`--benchmark-hwnd`) against `GhostGal.TestDummy` and write `docs/superpowers/m4/m4-verification-report.md`**

  - Record fresh Release Private Working Set, Total WS, Managed GC Heap, Multi-Core CPU %, Present/Error counts, test pass matrix, static audit results, and honest `NotExecuted` boundary for manual live-game visual / OBS capture tests.
  - Update `README.md`, `CHANGELOG.md`, and revision note in `docs/superpowers/specs/2026-12-28-ghost-gal-design.md`.

- [ ] **Step 4: Commit Task 6**

```bash
git add src/GhostGal.App/GhostGal.App.csproj docs/superpowers/m4/m4-verification-report.md README.md CHANGELOG.md docs/superpowers/specs/2026-12-28-ghost-gal-design.md
git commit -m "chore(m4): fix single-file publish warning, add M4 verification report, and sync docs for v0.4.0"
```
