using System.IO;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class M6CoreFeaturesTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"GhostGal_M6Core_{Guid.NewGuid():N}");

    public M6CoreFeaturesTests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
    }

    [Fact]
    public void RecoveryStateMachine_AudioVolume_FailClosedUntilSafeTerminal()
    {
        var fp = new TargetIdentityFingerprint(1234, DateTimeOffset.UtcNow, @"C:\Games\Sample.exe", 0x100, "CoreSystem2");
        var snap = new OriginalWindowSnapshot(new(0, 0, 1280, 720), 1, true, false, 0, false, true, false, 0.85f);

        foreach (var unsafeStage in new[] { MutationStage.Intent, MutationStage.Applied, MutationStage.RestoreUncertain })
        {
            var journal = new RecoveryJournal(1, fp, snap, new Dictionary<MutationKey, MutationStage>
            {
                [MutationKey.AudioVolume] = unsafeStage,
            }, DateTimeOffset.UtcNow);
            Assert.False(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.IdentityMatched));
            Assert.Contains(MutationKey.AudioVolume, RecoveryStateMachine.GetKeysRequiringRestore(journal));
        }

        foreach (var safeStage in new[] { MutationStage.Restored, MutationStage.DegradedNoEffect, MutationStage.NotApplicable })
        {
            var journal = new RecoveryJournal(1, fp, snap, new Dictionary<MutationKey, MutationStage>
            {
                [MutationKey.AudioVolume] = safeStage,
            }, DateTimeOffset.UtcNow);
            Assert.True(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.IdentityMatched));
        }
    }

    [Fact]
    public void GameProfile_Normalize_ClampsM6VolumeFiltersAndNoiseTerms()
    {
        var noise = Enumerable.Range(1, 60).Select(i => $"TERM_{i}\r\n").Concat(["", "   ", "TERM_1"]).ToList();
        var raw = GameProfile.CreateDefault("k1", "NEKOPARAvol3.exe", GameEnginePreset.CatSystem2) with
        {
            TargetVolume = 1.45f,
            DimmingAmount = 0.99f,
            PrivacyBlurAmount = -0.3f,
            OcrNoiseTerms = noise,
        };

        var norm = raw.Normalize();
        Assert.Equal(1.0f, norm.TargetVolume);
        Assert.Equal(0.75f, norm.DimmingAmount);
        Assert.Equal(0.0f, norm.PrivacyBlurAmount);
        Assert.NotNull(norm.OcrNoiseTerms);
        Assert.Equal(GameProfile.MaxOcrNoiseTerms, norm.OcrNoiseTerms!.Count);
        Assert.DoesNotContain(norm.OcrNoiseTerms, t => t.Contains('\n') || string.IsNullOrWhiteSpace(t));
        Assert.Equal(GameActionInputKind.Key, norm.ActionBindings[GameActionType.Next].Kind);

        var nanVol = raw with { TargetVolume = float.NaN };
        Assert.Null(nanVol.Normalize().TargetVolume);
    }

    [Fact]
    public void EngineHeuristicDetector_RecognizesVerifiedEnginesAndRejectsWin32Dialog()
    {
        var cs2 = EngineHeuristicDetector.Detect("CoreSystem2", "NEKOPARAvol3.exe");
        Assert.True(cs2.IsConfident);
        Assert.Equal(GameEnginePreset.CatSystem2, cs2.Preset);

        var krkr = EngineHeuristicDetector.Detect("TVPMainWindow", "GINKA.exe");
        Assert.True(krkr.IsConfident);
        Assert.Equal(GameEnginePreset.KirikiriArtemis, krkr.Preset);

        var unity = EngineHeuristicDetector.Detect("UnityWndClass", "SomeVN.exe");
        Assert.True(unity.IsConfident);
        Assert.Equal(GameEnginePreset.Unity, unity.Preset);

        var renpy = EngineHeuristicDetector.Detect("SDL_app", "my_renpy.exe");
        Assert.True(renpy.IsConfident);
        Assert.Equal(GameEnginePreset.RenPy, renpy.Preset);

        // #32770 is a standard Win32 modal dialog (e.g., Steam startup prompt), never a confident game engine match.
        var dlg = EngineHeuristicDetector.Detect("#32770", "GINKA.exe");
        Assert.False(dlg.IsConfident);
        Assert.Equal(GameEnginePreset.UniversalAdv, dlg.Preset);
    }

    [Fact]
    public void CandidateSortOrder_PrioritizesLastAttachedThenSavedProfilesThenAccessible()
    {
        var items = new[]
        {
            (Id: "plain", Saved: false, Last: false, Elevated: false),
            (Id: "elevated_saved", Saved: true, Last: false, Elevated: true),
            (Id: "saved_b", Saved: true, Last: false, Elevated: false),
            (Id: "last_game", Saved: true, Last: true, Elevated: false),
            (Id: "elevated_plain", Saved: false, Last: false, Elevated: true),
        };

        var ordered = CandidateSortOrder.OrderCandidates(
            items,
            hasSavedProfile: x => x.Saved,
            isLastAttached: x => x.Last,
            isElevated: x => x.Elevated);

        Assert.Equal(
            ["last_game", "saved_b", "plain", "elevated_saved", "elevated_plain"],
            ordered.Select(x => x.Id).ToArray());
    }

    [Fact]
    public void DialogueStabilizer_NoiseFilter_HandlesSymbolsAndRegexMetacharactersSafely()
    {
        var stabilizer = new DialogueStabilizer();
        string[] customTerms = ["[AUTO]", "(SAVE)", "a*b\\c", "", "   "];

        var d1 = stabilizer.Process("♪おはよう▼ [AUTO] (SAVE) a*b\\c", "銀花★", nowMs: 1000, stripControlSymbols: true, customNoiseTerms: customTerms);
        Assert.NotNull(d1);
        Assert.Equal("おはよう", d1!.NormalizedText);
        Assert.Equal("銀花", d1.Speaker);

        stabilizer.Reset();
        var d2 = stabilizer.Process("♪おはよう▼", null, nowMs: 2000, stripControlSymbols: false, customNoiseTerms: null);
        Assert.NotNull(d2);
        Assert.Equal("♪おはよう▼", d2!.NormalizedText);
    }

    [Fact]
    public void DialogueHistorySearchFilter_FormatMarkdownTranscript_FormatsBilingualAndEscapesPipes()
    {
        var entries = new[]
        {
            new DialogueHistoryEntry(1, DateTimeOffset.Parse("2027-01-02T05:00:00Z"), "銀花", "おはよう | テスト", "早上好 | 测试", false, 5, 120, null),
        };

        string md = DialogueHistorySearchFilter.FormatMarkdownTranscript(entries, TranslationMode.Bilingual);
        Assert.Contains("# GhostGal Dialogue Transcript", md);
        Assert.Contains("银花".Length > 0 ? "銀花" : "", md);
        Assert.Contains(@"早上好 \| 测试", md);
        Assert.Contains(@"おはよう \| テスト", md);
    }

    [Fact]
    public void HotkeyPresets_IncludeM6ActionsWithZeroConflictsAcrossAllPresets()
    {
        foreach (var preset in new[] { HotkeyPresetKind.DefaultSafe, HotkeyPresetKind.Numpad, HotkeyPresetKind.FunctionKeys })
        {
            var bindings = HotkeyPresets.GetPreset(preset);
            Assert.Contains(bindings, b => b.Action == HotkeyAction.CycleDisguiseSkin && b.VirtualKey != 0);
            Assert.Contains(bindings, b => b.Action == HotkeyAction.ForceOcrRescan && b.VirtualKey != 0);
            Assert.Empty(HotkeyConflictDetector.FindDuplicates(bindings));
        }

        Assert.Equal(DisguiseSkinKind.SpreadsheetLog, Enum.Parse<DisguiseSkinKind>("SpreadsheetLog"));
    }

    [Fact]
    public void SpeakerColorPalette_ProducesDeterministicContrastSafeColors()
    {
        var c1Dark = SpeakerColorPalette.Resolve("銀花", ResolvedTheme.Dark);
        var c1DarkAgain = SpeakerColorPalette.Resolve("銀花", ResolvedTheme.Dark);
        var c1Light = SpeakerColorPalette.Resolve("銀花", ResolvedTheme.Light);

        Assert.Equal(c1Dark, c1DarkAgain);
        Assert.True(ThemeAccentMath.RelativeLuminance(c1Dark.R, c1Dark.G, c1Dark.B) >= 0.22);
        Assert.True(ThemeAccentMath.RelativeLuminance(c1Light.R, c1Light.G, c1Light.B) <= 0.30);
    }

    [Fact]
    public async Task PersistentTranslationCacheStore_RoundTripsPreventsTraversalAndBacksUpCorruptJson()
    {
        var cacheDir = Path.Combine(_tempDir, "cache");
        var store = new PersistentTranslationCacheStore(cacheDir, maxEntries: 3);

        // Path traversal attempt must remain strictly inside cacheDir.
        string safePath = store.ResolveSafeCacheFilePath(@"..\..\secrets.bin");
        Assert.StartsWith(Path.GetFullPath(cacheDir), Path.GetFullPath(safePath), StringComparison.OrdinalIgnoreCase);

        var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };
        int backendCalls = 0;
        var backend = new DelegateBackend(_ =>
        {
            Interlocked.Increment(ref backendCalls);
            return Task.FromResult("持久化译文");
        });

        using (var coord1 = new TranslationCoordinator(backend, cacheCapacity: 16))
        {
            var tcs1 = new TaskCompletionSource<TranslationOutcome>();
            coord1.Completed += o => tcs1.TrySetResult(o);
            coord1.Enqueue(new TranslationRequest(1, "テスト台詞", null, [], cfg));
            var o1 = await tcs1.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(o1.Succeeded);
            Assert.False(o1.FromCache);
            Assert.Equal(1, coord1.CacheEntryCount);

            store.Save("game_hash_01", coord1.ExportCacheSnapshot());
        }

        // Load into a brand-new coordinator: must hit cache with 0 backend calls!
        var loaded = store.Load("game_hash_01", out string? loadWarn);
        Assert.Null(loadWarn);
        Assert.Single(loaded);

        using (var coord2 = new TranslationCoordinator(backend, cacheCapacity: 16))
        {
            coord2.LoadCacheSnapshot(loaded);
            var tcs2 = new TaskCompletionSource<TranslationOutcome>();
            coord2.Completed += o => tcs2.TrySetResult(o);
            coord2.Enqueue(new TranslationRequest(2, "テスト台詞", null, [], cfg));
            var o2 = await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(o2.Succeeded);
            Assert.True(o2.FromCache);
            Assert.Equal("持久化译文", o2.TranslatedText);
            Assert.Equal(1, backendCalls);
            Assert.Equal(1, coord2.CacheHitCount);
        }

        // Corrupt file resilience: backup .corrupt.* and return empty cleanly.
        string targetPath = store.ResolveSafeCacheFilePath("corrupt_key");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllText(targetPath, "{not valid json!!!");
        var corruptLoaded = store.Load("corrupt_key", out string? corruptWarn);
        Assert.Empty(corruptLoaded);
        Assert.False(string.IsNullOrWhiteSpace(corruptWarn));
        Assert.Contains(Directory.GetFiles(cacheDir), f => f.Contains(".corrupt.", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void DiagnosticBundleBuilder_IncludesSanitizedVolumeAndCacheStats()
    {
        string text = DiagnosticBundleBuilder.Build(
            appVersion: "0.6.0",
            osDescription: "Windows 11",
            dotnetDescription: ".NET 10",
            renderBackend: "DirectComposition",
            borderlessStatus: "OK",
            stowStrategy: "ZBottomAndHideTaskbar",
            viewMode: "TextDisguise",
            activeWarnings: null,
            hotkeysSummary: [],
            entries: [],
            secretsToScrub: ["sk-secret-value-1234"],
            targetVolumeSummary: "25% (Muted=False)",
            cacheStatsSummary: "120 entries, 48 hits");

        Assert.Contains("TargetVolume: 25% (Muted=False)", text);
        Assert.Contains("TranslationCache: 120 entries, 48 hits", text);
    }

    [Fact]
    public async Task TranslationCoordinator_CancelledInFlightResult_DoesNotPolluteCacheAfterSwitch()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };

        var backend = new DelegateBackend(async _ =>
        {
            started.TrySetResult();
            return await gate.Task;
        });

        using var coord = new TranslationCoordinator(backend, cacheCapacity: 16);
        coord.Enqueue(new TranslationRequest(1, "旧游戏台词", null, [], cfg));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // Simulate switching to a new game while the HTTP call ignores CancellationToken and completes anyway.
        coord.CancelInFlight();
        coord.LoadCacheSnapshot([]);
        gate.TrySetResult("不应该进入新游戏缓存的旧译文");

        await Task.Delay(120);
        Assert.Equal(0, coord.CacheEntryCount);
    }

    [Fact]
    public async Task TranslationCoordinator_CancelledManualRetranslate_DoesNotPolluteCacheAfterSwitch()
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cfg = TranslationProviderConfig.CreateDefault() with { Provider = TranslationProviderId.OpenAiCompatible };

        var backend = new DelegateBackend(async _ =>
        {
            started.TrySetResult();
            return await gate.Task;
        });

        using var coord = new TranslationCoordinator(backend, cacheCapacity: 16);
        coord.EnqueueManualRetranslate(new TranslationRequest(1, "旧游戏手动重译台词", null, [], cfg));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(2));

        coord.CancelInFlight();
        coord.LoadCacheSnapshot([]);
        gate.TrySetResult("不应污染新游戏缓存的旧重译");

        await Task.Delay(120);
        Assert.Equal(0, coord.CacheEntryCount);
    }

    [Fact]
    public void PersistentTranslationCacheStore_LoadIoFailureWarning_SanitizesLocalPath()
    {
        var cacheDir = Path.Combine(_tempDir, "locked_cache");
        var store = new PersistentTranslationCacheStore(cacheDir, maxEntries: 16);
        Directory.CreateDirectory(cacheDir);
        string file = store.ResolveSafeCacheFilePath("locked_game");
        File.WriteAllText(file, """{"SchemaVersion":1,"Entries":[]}""");

        using var exclusive = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var loaded = store.Load("locked_game", out string? warn);
        Assert.Empty(loaded);
        Assert.False(string.IsNullOrWhiteSpace(warn));
        Assert.DoesNotContain(_tempDir, warn!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EngineHeuristicDetector_DoesNotMisclassifyCounterStrike2AsCatSystem2()
    {
        var cs2Game = EngineHeuristicDetector.Detect("SDL_Window", "cs2.exe");
        Assert.False(cs2Game.IsConfident);
        Assert.Equal(GameEnginePreset.UniversalAdv, cs2Game.Preset);
    }

    [Fact]
    public void FormatMarkdownTranscript_EscapesBackslashBeforePipeSoTableNeverBreaks()
    {
        var entries = new[]
        {
            new DialogueHistoryEntry(1, DateTimeOffset.UtcNow, @"A\|B", @"path\to|file", null, false, 10, 0, null),
        };

        string md = DialogueHistorySearchFilter.FormatMarkdownTranscript(entries, TranslationMode.OriginalOnly, includeTimestamps: false);
        Assert.Contains(@"A\\\|B", md);
        Assert.Contains(@"path\\to\|file", md);
    }

    private sealed class DelegateBackend(Func<TranslationRequest, Task<string>> fn) : ITranslationBackend
    {
        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct) => fn(request);
    }
}
