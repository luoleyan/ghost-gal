using System.Text.Json;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class M3OcrAndTranslationCoreTests
{
    [Fact]
    public void RoiDiffDebounceMachine_TriggersZeroTimesOnStaticFrames_AndTriggersOnceAfter200msSettle()
    {
        var machine = new RoiDiffDebounceMachine(changeThreshold: 0.018, debounceMs: 200);

        byte[] frameA = Enumerable.Repeat((byte)30, 64 * 24).ToArray();
        byte[] frameB = Enumerable.Repeat((byte)30, 64 * 24).ToArray();
        for (int i = 0; i < 400; i++) frameB[i] = 220; // > 15% grayscale L1 change

        // Initial frame enters DirtyWaiting and settles after 200ms -> 1 trigger.
        Assert.Equal(RoiDiffAction.DirtyWaiting, machine.Step(frameA, nowMs: 0));
        Assert.Equal(RoiDiffAction.DirtyWaiting, machine.Step(frameA, nowMs: 120));
        Assert.Equal(RoiDiffAction.TriggerOcr, machine.Step(frameA, nowMs: 210));

        // 50 identical stationary frames -> strictly 0 OCR triggers!
        int triggersDuringStatic = 0;
        for (int i = 1; i <= 50; i++)
        {
            if (machine.Step(frameA, nowMs: 210 + (i * 125)) == RoiDiffAction.TriggerOcr)
            {
                triggersDuringStatic++;
            }
        }
        Assert.Equal(0, triggersDuringStatic);

        // New dialogue arrives -> waits 200ms for typewriter settle -> triggers once!
        long changeStart = 7000;
        Assert.Equal(RoiDiffAction.DirtyWaiting, machine.Step(frameB, changeStart));
        Assert.Equal(RoiDiffAction.DirtyWaiting, machine.Step(frameB, changeStart + 100));
        Assert.Equal(RoiDiffAction.TriggerOcr, machine.Step(frameB, changeStart + 210));
        Assert.Equal(RoiDiffAction.None, machine.Step(frameB, changeStart + 350));

        // Advance fast-probe forces a re-arm when text changes immediately after hotkey.
        machine.NotifyAdvanceTriggered();
        byte[] frameC = Enumerable.Repeat((byte)90, 64 * 24).ToArray();
        Assert.Equal(RoiDiffAction.DirtyWaiting, machine.Step(frameC, changeStart + 400));
        Assert.Equal(RoiDiffAction.TriggerOcr, machine.Step(frameC, changeStart + 620));
    }

    [Fact]
    public void DialogueStabilizer_SuppressesTypewriterGrowthAndDeduplicatesAdjacentFrames()
    {
        var stabilizer = new DialogueStabilizer();

        // Normalize whitespace / control chars and collapse WinRT CJK intra-token spaces.
        var first = stabilizer.Process("  今日 は   いい天気だね。 \r\n", "花子", nowMs: 1000);
        Assert.NotNull(first);
        Assert.Equal("今日はいい天気だね。", first!.NormalizedText);
        Assert.Equal("花子", first.Speaker);

        // Exact adjacent duplicate suppressed.
        Assert.Null(stabilizer.Process("今日はいい天気だね。", "花子", nowMs: 1200));

        // Typewriter prefix growth inside 1500ms replaces/updates rather than pushing duplicate history entries.
        var grow1 = stabilizer.Process("おはよう", "Ginka", nowMs: 3000);
        Assert.NotNull(grow1);
        Assert.False(grow1!.IsTypewriterUpdate);

        var grow2 = stabilizer.Process("おはようございます！", "Ginka", nowMs: 3400);
        Assert.NotNull(grow2);
        Assert.True(grow2!.IsTypewriterUpdate);

        var ring = new DialogueHistoryRing(capacity: 3);
        var e1 = ring.UpsertLatest(grow1, translatedText: null, fromCache: false, ocrMs: 25, translateMs: 0, errorNote: null);
        var e2 = ring.UpsertLatest(grow2, translatedText: "早上好！", fromCache: false, ocrMs: 22, translateMs: 80, errorNote: null);
        Assert.Equal(e1.SequenceId, e2.SequenceId); // Updated in-place instead of spamming history!
        Assert.Single(ring.Snapshot());
        Assert.Equal("おはようございます！", ring.Snapshot()[0].OriginalText);
        Assert.Equal("早上好！", ring.Snapshot()[0].TranslatedText);
    }

    [Fact]
    public void TranslationCacheKey_DistinguishesModelPromptLanguageAndSlidingContextWindow()
    {
        string[] ctxA = ["前のセリフ1", "前のセリフ2", "前のセリフ3"];
        string[] ctxB = ["別のセリフ1", "前のセリフ2", "前のセリフ3"];

        string kBase = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v1", "ja", "zh-CN", "おはよう", ctxA, useContext: true);
        string kModel = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4.1-mini", "v1", "ja", "zh-CN", "おはよう", ctxA, useContext: true);
        string kPrompt = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v2", "ja", "zh-CN", "おはよう", ctxA, useContext: true);
        string kLang = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v1", "ja", "en-US", "おはよう", ctxA, useContext: true);
        string kCtxDiff = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v1", "ja", "zh-CN", "おはよう", ctxB, useContext: true);
        string kNoCtxA = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v1", "ja", "zh-CN", "おはよう", ctxA, useContext: false);
        string kNoCtxB = TranslationCacheKey.Compute("OpenAiCompatible", "gpt-4o-mini", "v1", "ja", "zh-CN", "おはよう", ctxB, useContext: false);

        Assert.NotEqual(kBase, kModel);
        Assert.NotEqual(kBase, kPrompt);
        Assert.NotEqual(kBase, kLang);
        Assert.NotEqual(kBase, kCtxDiff);
        Assert.NotEqual(kBase, kNoCtxA);
        Assert.Equal(kNoCtxA, kNoCtxB); // useContext=false pins context hash to "none"
    }

    [Fact]
    public async Task TranslationCoordinator_FastFlipCancelsInFlightRequest_NeverEmitsStaleOverLatest()
    {
        int cancelledCount = 0;
        var backend = new DelayedStubBackend(async (req, ct) =>
        {
            try
            {
                // Make earlier lines slow and final line fast to try to provoke stale overwrite.
                int delay = req.SourceText == "line-5" ? 30 : 600;
                await Task.Delay(delay, ct);
                return $"ZH:{req.SourceText}";
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref cancelledCount);
                throw;
            }
        });

        using var coordinator = new TranslationCoordinator(backend, cacheCapacity: 64);
        var outcomes = new List<TranslationOutcome>();
        var latestDone = new TaskCompletionSource<TranslationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Completed += o =>
        {
            lock (outcomes) outcomes.Add(o);
            if (o.SequenceId == 5) latestDone.TrySetResult(o);
        };

        var config = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };
        for (int i = 1; i <= 5; i++)
        {
            coordinator.Enqueue(new TranslationRequest(
                SequenceId: i,
                SourceText: $"line-{i}",
                Speaker: null,
                RecentContext: [],
                Config: config));
            await Task.Delay(15);
        }

        var completed = await Task.WhenAny(latestDone.Task, Task.Delay(3000));
        Assert.Same(latestDone.Task, completed);
        var finalOutcome = await latestDone.Task;
        Assert.True(finalOutcome.Succeeded);
        Assert.Equal("ZH:line-5", finalOutcome.TranslatedText);
        Assert.False(finalOutcome.FromCache);

        // Wait briefly to confirm no stale slow response arrives after line-5!
        await Task.Delay(200);
        lock (outcomes)
        {
            Assert.Equal(5, outcomes[^1].SequenceId);
            Assert.DoesNotContain(outcomes, o => o.SequenceId < 5 && o.Succeeded && outcomes.IndexOf(o) > outcomes.IndexOf(finalOutcome));
        }

        // Second identical request hits cache immediately!
        var cacheTcs = new TaskCompletionSource<TranslationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.Completed += o => { if (o.SequenceId == 6) cacheTcs.TrySetResult(o); };
        coordinator.Enqueue(new TranslationRequest(6, "line-5", null, [], config));
        var cachedOutcome = await cacheTcs.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(cachedOutcome.FromCache);
        Assert.Equal("ZH:line-5", cachedOutcome.TranslatedText);
        Assert.True(cancelledCount >= 1 || outcomes.Count <= 2);
    }

    [Fact]
    public void OnnxPostProcessMath_ExtractsSortedHorizontalBoxes_AndDecodesCtcGreedy()
    {
        // Construct a synthetic 32x16 DBNet probability map with two horizontal text lines (bottom & top).
        int w = 32, h = 16;
        float[] map = new float[w * h];
        for (int y = 2; y <= 4; y++)
            for (int x = 3; x <= 26; x++)
                map[y * w + x] = 0.9f;
        for (int y = 10; y <= 12; y++)
            for (int x = 4; x <= 24; x++)
                map[y * w + x] = 0.85f;

        var boxes = OnnxPostProcessMath.ExtractHorizontalLineBoxes(map, w, h, thresh: 0.3f, unclipRatio: 1.2f);
        Assert.Equal(2, boxes.Count);
        Assert.True(boxes[0].Top < boxes[1].Top); // Sorted top-to-bottom!
        Assert.True(boxes[0].Width >= 20);
        Assert.True(boxes[1].Width >= 18);

        // CTC greedy decode: blank=0, dict=["", "你", "好", "！"], sequence [0, 1, 1, 0, 2, 3, 3, 0] -> "你好！"
        string[] dict = ["", "你", "好", "！"];
        int classes = 4;
        int[] seq = [0, 1, 1, 0, 2, 3, 3, 0];
        float[] logits = new float[seq.Length * classes];
        for (int t = 0; t < seq.Length; t++)
        {
            logits[t * classes + seq[t]] = 10.0f;
        }

        string decoded = OnnxPostProcessMath.DecodeCtcGreedy(logits, seq.Length, classes, dict);
        Assert.Equal("你好！", decoded);
    }

    [Fact]
    public void PeekVisualController_HandlesAutoReturnToggle_AndLifecycleInterruptAbort()
    {
        var peek = new PeekVisualController();
        Assert.False(peek.IsPeeking);

        // Enter peek from locked TextDisguise with auto-return enabled.
        Assert.True(peek.TryEnterPeek(wasClickThrough: true, autoReturnOnClick: true));
        Assert.True(peek.IsPeeking);
        Assert.True(peek.WasClickThroughBeforePeek);

        // Stage click signals auto-return.
        Assert.True(peek.OnStageClickWhilePeeking(out bool autoReturn));
        Assert.True(autoReturn);

        var exit = peek.ExitPeek();
        Assert.True(exit.WasPeeking);
        Assert.True(exit.RestoreClickThrough);
        Assert.False(peek.IsPeeking);

        // Multi-click save menu mode (autoReturnOnClick = false): click does NOT trigger auto-return.
        Assert.True(peek.TryEnterPeek(wasClickThrough: true, autoReturnOnClick: false));
        Assert.True(peek.OnStageClickWhilePeeking(out bool autoReturnOff));
        Assert.False(autoReturnOff);
        Assert.True(peek.IsPeeking);

        // Boss Key / Detach interrupt bumps token & aborts cleanly so pending 150ms timer never resurrects overlay.
        long tokenBefore = peek.PeekEpoch;
        peek.AbortOnLifecycleInterrupt();
        Assert.False(peek.IsPeeking);
        Assert.NotEqual(tokenBefore, peek.PeekEpoch);
        Assert.False(peek.IsCurrentEpoch(tokenBefore));
    }

    [Fact]
    public void ExtendedHotkeyPresets_UncWhitespaceSanitizer_AndBackwardCompatibleM2ProfileJson_WorkCleanly()
    {
        foreach (var kind in new[] { HotkeyPresetKind.DefaultSafe, HotkeyPresetKind.Numpad, HotkeyPresetKind.FunctionKeys })
        {
            var preset = HotkeyPresets.GetPreset(kind);
            Assert.Equal(Enum.GetValues<HotkeyAction>().Length, preset.Count);
            Assert.Empty(HotkeyConflictDetector.FindDuplicates(preset));
            Assert.Contains(preset, b => b.Action == HotkeyAction.ToggleTextDisguise);
            Assert.Contains(preset, b => b.Action == HotkeyAction.PeekVisual);
        }

        // M2 minor #7: UNC paths containing spaces redact cleanly.
        string uncSpaced = PathSanitizer.SanitizeText(@"Load failed: \\corp-nas\share\My Games\gal.exe done");
        Assert.DoesNotContain("corp-nas", uncSpaced, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("My Games", uncSpaced, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<REDACTED_UNC>", uncSpaced);

        // Backward compatibility: M2 profiles.json (missing M3 fields) deserializes cleanly with defaults!
        string tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M2Compat_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string m2Json = """
            {
              "SchemaVersion": 1,
              "Profiles": [
                {
                  "ProfileKey": "abcdef0123456789",
                  "ExeFileName": "ginka.exe",
                  "DialogueRoi": { "X": 0.1, "Y": 0.72, "Width": 0.8, "Height": 0.25 },
                  "SpeakerRoi": null,
                  "ModeBounds": {},
                  "StowStrategy": "ZBottomAndHideTaskbar",
                  "BossKeyHideTargetWindow": true,
                  "ExcludeFromCapture": false,
                  "NormalAlpha": 235,
                  "DodgedAlpha": 26,
                  "DesaturationAmount": 0.2,
                  "ActionBindings": {},
                  "InputStrategy": "PostMessageOnly"
                }
              ]
            }
            """;
            string pPath = Path.Combine(tempDir, "profiles.json");
            File.WriteAllText(pPath, m2Json);
            var store = new ProfileStore(pPath);
            var loaded = store.LoadAll(out string? warn);
            Assert.Null(warn);
            var p = Assert.Single(loaded);
            Assert.Equal(OcrEnginePreference.WinRtBuiltIn, p.OcrEnginePreference);
            Assert.Equal(OcrLanguage.Auto, p.OcrLanguage);
            Assert.Equal(TranslationMode.OriginalOnly, p.TranslationMode);
            Assert.Equal(DisguiseSkinKind.Terminal, p.ActiveSkin);
            Assert.True(p.PeekAutoReturnOnClick);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task TranslationCoordinator_CancelInFlightDuringCacheKeyWindow_NeverStartsUncancelledBackendCall()
    {
        // Important #4 RED repro:
        // Enqueue a request whose cache-key hashing takes a few ms, then call CancelInFlight()
        // while the worker is between the initial _latestSequenceId check and _inFlightCts assignment.
        // Without re-checking generation inside _ctsLock, backend.TranslateAsync runs uncancelled!
        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            UseContext = true,
            ContextWindowSize = 8,
            TimeoutMs = 5000,
        };
        string bigContext = new string('あ', 1_500_000);
        IReadOnlyList<string> ctxList = [bigContext, bigContext];

        int uncancelledStaleCalls = 0;
        var backend = new DelayedStubBackend(async (req, ct) =>
        {
            // Give any racing CancelInFlight a moment; if ct was never cancelled, this stale request escaped!
            try
            {
                await Task.Delay(80, ct);
                Interlocked.Increment(ref uncancelledStaleCalls);
            }
            catch (OperationCanceledException)
            {
            }
            return "STALE";
        });

        using var coord = new TranslationCoordinator(backend);
        for (int i = 1; i <= 5; i++)
        {
            coord.Enqueue(new TranslationRequest(i, $"line-{i}", null, ctxList, cfg));
            Thread.Sleep(5); // lands mid-SHA256 between initial check & _inFlightCts assignment
            coord.CancelInFlight();
            await Task.Delay(160); // quiet window: stale uncancelled backend call runs to completion!
        }

        Assert.Equal(0, Volatile.Read(ref uncancelledStaleCalls));
    }

    [Fact]
    public void M2CustomHotkeysMigration_AppendsMissingM3ActionsAsUnboundWithoutOverwritingExisting()
    {
        // M2 CustomHotkeys (14 entries up to OpacityDown) must preserve all 14 custom bindings
        // and append newer M3/M6 actions as unbound (VK=0).
        var m2Custom = HotkeyPresets.GetPreset(HotkeyPresetKind.DefaultSafe)
            .Where(b => (int)b.Action <= (int)HotkeyAction.OpacityDown)
            .ToList();
        Assert.Equal(14, m2Custom.Count);

        var migrated = HotkeyPresets.EnsureAllActionsPresent(m2Custom);
        Assert.Equal(Enum.GetValues<HotkeyAction>().Length, migrated.Count);
        Assert.Contains(migrated, b => b.Action == HotkeyAction.ToggleTextDisguise && b.VirtualKey == 0);
        Assert.Contains(migrated, b => b.Action == HotkeyAction.PeekVisual && b.VirtualKey == 0);
        Assert.Contains(migrated, b => b.Action == HotkeyAction.CycleDisguiseSkin && b.VirtualKey == 0);
        Assert.Contains(migrated, b => b.Action == HotkeyAction.ForceOcrRescan && b.VirtualKey == 0);
        Assert.Equal(m2Custom[0], migrated[0]);
    }

    private sealed class DelayedStubBackend(Func<TranslationRequest, CancellationToken, Task<string>> handler) : ITranslationBackend
    {
        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct) => handler(request, ct);
    }
}
