using GhostGal.Core.Diagnostics;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class M5WorkflowAndQualityCoreTests
{
    [Fact]
    public void OcrImagePreprocessor_HighContrast_AutoInvert_Binarize_WorkWithoutMutatingInput()
    {
        // Build a 4x2 BGRA image: dark background (40) with bright text pixels (200).
        byte[] pixels = new byte[4 * 2 * 4];
        for (int i = 0; i < 8; i++)
        {
            byte v = i % 2 == 0 ? (byte)40 : (byte)200;
            pixels[i * 4] = v;
            pixels[i * 4 + 1] = v;
            pixels[i * 4 + 2] = v;
            pixels[i * 4 + 3] = 255;
        }
        // Make majority dark so AutoInvert flips bright text to dark ink on white background.
        pixels[1 * 4] = pixels[1 * 4 + 1] = pixels[1 * 4 + 2] = 40;
        pixels[3 * 4] = pixels[3 * 4 + 1] = pixels[3 * 4 + 2] = 40;
        pixels[5 * 4] = pixels[5 * 4 + 1] = pixels[5 * 4 + 2] = 40;
        // Now only pixel index 7 is bright (200), mean luma is 60 (< 128).

        byte[] snapshot = (byte[])pixels.Clone();
        var input = new RoiFrameBitmap(pixels, 4, 2, 16);

        var none = OcrImagePreprocessor.Apply(input, OcrPreprocessMode.None);
        Assert.Same(input, none);

        var contrast = OcrImagePreprocessor.Apply(input, OcrPreprocessMode.HighContrast);
        Assert.NotSame(input, contrast);
        Assert.True(contrast.BgraPixels[0] < 40);      // dark pushed darker
        Assert.True(contrast.BgraPixels[7 * 4] > 200); // bright pushed brighter

        var inverted = OcrImagePreprocessor.Apply(input, OcrPreprocessMode.AutoInvert);
        Assert.Equal(215, inverted.BgraPixels[0]);     // 255 - 40
        Assert.Equal(55, inverted.BgraPixels[7 * 4]);  // 255 - 200

        var bin = OcrImagePreprocessor.Apply(input, OcrPreprocessMode.Binarize, binarizeThreshold: 120);
        Assert.Equal(0, bin.BgraPixels[0]);
        Assert.Equal(255, bin.BgraPixels[7 * 4]);

        // Input buffer must never be mutated.
        Assert.Equal(snapshot, input.BgraPixels);
    }

    [Fact]
    public void GameProfile_Normalize_SanitizesGlossaryAndOcrThreshold()
    {
        var glossary = new Dictionary<string, string>
        {
            ["  銀花\r\n "] = " 银花 ",
            ["   "] = "ignored",
            ["先輩"] = "   ",
            ["魔法少女"] = "魔法少女" + new string('a', 100),
        };
        var p = GameProfile.CreateDefault("k1", "game.exe") with
        {
            Glossary = glossary,
            OcrPreprocessMode = OcrPreprocessMode.Binarize,
            OcrBinarizeThreshold = 5,
            StealthAutoHideButtons = true,
        };

        var norm = p.Normalize();
        Assert.True(norm.StealthAutoHideButtons);
        Assert.Equal(OcrPreprocessMode.Binarize, norm.OcrPreprocessMode);
        Assert.Equal((byte)40, norm.OcrBinarizeThreshold);
        Assert.NotNull(norm.Glossary);
        Assert.Equal(2, norm.Glossary!.Count);
        Assert.Equal("银花", norm.Glossary["銀花"]);
        Assert.Equal(64, norm.Glossary["魔法少女"].Length);
    }

    [Fact]
    public void ProfileTransferHelper_ExportImport_RoundTripsWithoutSecretsAndRejectsBadSchema()
    {
        var p1 = GameProfile.CreateDefault("abc123", "ginka.exe", GameEnginePreset.Unity) with
        {
            DialogueRoi = new NormalizedRect(0.1, 0.7, 0.8, 0.25),
            Glossary = new Dictionary<string, string> { ["銀花"] = "银花" },
            OcrPreprocessMode = OcrPreprocessMode.HighContrast,
            StealthAutoHideButtons = true,
        };

        string json = ProfileTransferHelper.ExportProfiles([p1]);
        Assert.DoesNotContain("apikey", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secrets.bin", json, StringComparison.OrdinalIgnoreCase);

        var imported = ProfileTransferHelper.ImportProfiles(json);
        Assert.Single(imported);
        Assert.Equal("ginka.exe", imported[0].ExeFileName);
        Assert.Equal("银花", imported[0].Glossary!["銀花"]);
        Assert.Equal(OcrPreprocessMode.HighContrast, imported[0].OcrPreprocessMode);
        Assert.True(imported[0].StealthAutoHideButtons);

        Assert.Throws<InvalidDataException>(() => ProfileTransferHelper.ImportProfiles("""{"SchemaVersion":99,"Profiles":[]}"""));
    }

    [Fact]
    public void TranslationCacheKey_ChangesWhenCustomPromptOrGlossaryChanges()
    {
        string baseKey = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false);
        string promptKey = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false, customSystemPrompt: "Translate politely.");
        string glossA = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false, glossary: new Dictionary<string, string> { ["銀花"] = "银花" });
        string glossB = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false, glossary: new Dictionary<string, string> { ["銀花"] = "金花" });
        string glossOrder = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false, glossary: new Dictionary<string, string> { ["A"] = "1", ["B"] = "2" });
        string glossOrder2 = TranslationCacheKey.Compute("openai", "gpt-4o-mini", "adv-v1", "ja", "zh-CN", "こんにちは", [], false, glossary: new Dictionary<string, string> { ["B"] = "2", ["A"] = "1" });

        Assert.NotEqual(baseKey, promptKey);
        Assert.NotEqual(baseKey, glossA);
        Assert.NotEqual(glossA, glossB);
        Assert.Equal(glossOrder, glossOrder2);
    }

    [Fact]
    public void TranslationProviderConfig_Normalize_SanitizesFallbackAndCustomPrompt()
    {
        var sameFallback = (TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.Ollama,
            FallbackProvider = TranslationProviderId.Ollama,
            CustomSystemPrompt = "line1\r\nline2",
        }).Normalize();

        Assert.Equal(TranslationProviderId.None, sameFallback.FallbackProvider);
        Assert.Equal("line1\nline2", sameFallback.CustomSystemPrompt);

        var distinctFallback = (TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            FallbackProvider = TranslationProviderId.Ollama,
            FallbackEndpointUrl = " ",
            FallbackModelId = "",
        }).Normalize();

        Assert.Equal(TranslationProviderId.Ollama, distinctFallback.FallbackProvider);
        Assert.Equal("http://127.0.0.1:11434/api/chat", distinctFallback.FallbackEndpointUrl);
        Assert.Equal("qwen2.5:7b", distinctFallback.FallbackModelId);
    }

    [Fact]
    public async Task TranslationCoordinator_FailsOverToFallbackBackend_AndForceRetranslateBypassesCache()
    {
        int primaryCalls = 0;
        int fallbackCalls = 0;
        var primary = new DelegateBackend((_, _) =>
        {
            primaryCalls++;
            if (primaryCalls == 1) throw new InvalidOperationException("HTTP 429 rate limited");
            return Task.FromResult("fresh-primary");
        });
        var fallback = new DelegateBackend((_, _) =>
        {
            fallbackCalls++;
            return Task.FromResult("fallback-text");
        });

        using var coord = new TranslationCoordinator(primary);
        coord.UpdateFallbackBackend(fallback);

        var tcs = new TaskCompletionSource<TranslationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        coord.Completed += o => tcs.TrySetResult(o);

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            FallbackProvider = TranslationProviderId.Ollama,
        };
        var req = new TranslationRequest(1, "おはよう", null, [], cfg);
        coord.Enqueue(req);

        var first = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(first.Succeeded);
        Assert.True(first.UsedFallback);
        Assert.Equal("fallback-text", first.TranslatedText);
        Assert.Equal(1, primaryCalls);
        Assert.Equal(1, fallbackCalls);

        // ForceRetranslate bypasses cache and hits primary fresh.
        var tcs2 = new TaskCompletionSource<TranslationOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        coord.Completed += o => { if (o.SequenceId == 2) tcs2.TrySetResult(o); };
        coord.Enqueue(req with { SequenceId = 2 }, bypassCache: true);
        var second = await tcs2.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(second.Succeeded);
        Assert.False(second.UsedFallback);
        Assert.False(second.FromCache);
        Assert.Equal("fresh-primary", second.TranslatedText);
    }

    [Fact]
    public void DiagnosticBundleBuilder_BuildsSanitizedReportWithoutPathsOrSecrets()
    {
        var log = new DiagnosticLogRing(20);
        log.Add("Warn", @"Failed to open C:\Users\Alice\AppData\Local\GhostGal\secret.json with key sk-123456");

        string bundle = DiagnosticBundleBuilder.Build(
            appVersion: "0.5.0",
            osDescription: "Windows 11 Build 26300",
            dotnetDescription: ".NET 10.0.16",
            renderBackend: "DirectComposition",
            borderlessStatus: "ApiAvailable",
            stowStrategy: "ZBottomAndHideTaskbar",
            viewMode: "TextDisguise",
            activeWarnings: @"Warn at D:\SteamLibrary\game.exe",
            hotkeysSummary: ["BossKey: Ctrl+Alt+B -> OK"],
            entries: log.Snapshot(),
            secretsToScrub: ["sk-123456"]);

        Assert.Contains("GhostGal Diagnostic Bundle", bundle);
        Assert.Contains("v0.5.0", bundle);
        Assert.DoesNotContain(@"C:\Users\Alice", bundle);
        Assert.DoesNotContain(@"D:\SteamLibrary", bundle);
        Assert.DoesNotContain("sk-123456", bundle);
    }

    [Fact]
    public async Task TranslationCoordinator_FallbackDoesNotPoisonPrimaryCache_AndManualRetranslateDoesNotCancelLiveLine()
    {
        var liveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLive = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int primaryFailOnce = 0;
        int primaryLiveCalls = 0;
        int fallbackCalls = 0;

        var primary = new DelegateBackend((req, ct) =>
        {
            if (req.SequenceId == 1)
            {
                if (Interlocked.Increment(ref primaryFailOnce) == 1)
                {
                    throw new InvalidOperationException("HTTP 429");
                }
                return Task.FromResult("primary-recovered");
            }
            if (req.SequenceId == 10)
            {
                Interlocked.Increment(ref primaryLiveCalls);
                liveStarted.TrySetResult();
                return releaseLive.Task.WaitAsync(ct);
            }
            return Task.FromResult($"manual-{req.SequenceId}");
        });
        var fallback = new DelegateBackend((_, _) =>
        {
            Interlocked.Increment(ref fallbackCalls);
            return Task.FromResult("fallback-only");
        });

        using var coord = new TranslationCoordinator(primary, providerId: TranslationProviderId.OpenAiCompatible);
        coord.UpdateFallbackBackend(fallback, providerId: TranslationProviderId.Ollama);

        var outcomes = new List<TranslationOutcome>();
        var outcomeLock = new object();
        coord.Completed += o => { lock (outcomeLock) outcomes.Add(o); };

        var cfg = TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            FallbackProvider = TranslationProviderId.Ollama,
        };

        // 1. Primary fails -> fallback succeeds, then CancelInFlight() after disposed fbCts must be clean.
        coord.Enqueue(new TranslationRequest(1, "おはよう", null, [], cfg));
        await WaitUntilAsync(() => { lock (outcomeLock) return outcomes.Any(o => o.SequenceId == 1); });
        coord.CancelInFlight();

        // 2. Same line enqueued again without bypassCache must hit primary (NOT fallback poisoned cache).
        coord.Enqueue(new TranslationRequest(1, "おはよう", null, [], cfg));
        await WaitUntilAsync(() => { lock (outcomeLock) return outcomes.Count(o => o.SequenceId == 1) >= 2; });
        lock (outcomeLock)
        {
            Assert.Equal("fallback-only", outcomes[0].TranslatedText);
            Assert.True(outcomes[0].UsedFallback);
            Assert.Equal("primary-recovered", outcomes[1].TranslatedText);
            Assert.False(outcomes[1].UsedFallback);
            Assert.False(outcomes[1].FromCache);
        }

        // 3. Manual retranslate of older line #5 while live line #10 is in flight must NOT cancel #10.
        coord.Enqueue(new TranslationRequest(10, "今の一文", null, [], cfg));
        await liveStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        coord.EnqueueManualRetranslate(new TranslationRequest(5, "古い一文", null, [], cfg));
        await WaitUntilAsync(() => { lock (outcomeLock) return outcomes.Any(o => o.SequenceId == 5); });
        releaseLive.SetResult("live-10-ok");
        await WaitUntilAsync(() => { lock (outcomeLock) return outcomes.Any(o => o.SequenceId == 10); });

        Assert.Equal(1, primaryLiveCalls);
        Assert.Equal(1, fallbackCalls);
        lock (outcomeLock)
        {
            Assert.Equal("manual-5", outcomes.First(o => o.SequenceId == 5).TranslatedText);
            Assert.Equal("live-10-ok", outcomes.First(o => o.SequenceId == 10).TranslatedText);
        }
    }

    [Fact]
    public void ReviewRegressions_GlossaryCollision_ExeSanitization_AndPreprocessorBounds()
    {
        // Delimiter collision regression: ("A=B","C") vs ("A","B=C") must produce distinct keys.
        string k1 = TranslationCacheKey.Compute("openai", "m", "v1", "ja", "zh-CN", "hi", [], false, glossary: new Dictionary<string, string> { ["A=B"] = "C" });
        string k2 = TranslationCacheKey.Compute("openai", "m", "v1", "ja", "zh-CN", "hi", [], false, glossary: new Dictionary<string, string> { ["A"] = "B=C" });
        Assert.NotEqual(k1, k2);

        // ExeFileName path/CRLF sanitization on imported profiles.
        var bad = GameProfile.CreateDefault("k", @"C:\Users\Victim\Secret\mygame.exe") with
        {
            ExeFileName = "C:\\Users\\Victim\\Games\\secret.exe\r\nInjected",
        };
        var norm = bad.Normalize();
        Assert.DoesNotContain(@"C:\Users\", norm.ExeFileName);
        Assert.DoesNotContain('\r', norm.ExeFileName);
        Assert.DoesNotContain('\n', norm.ExeFileName);

        // Malformed stride safely returns source without throwing; translucent alpha preserves RGB <= A.
        var badStride = new RoiFrameBitmap(new byte[16], Width: 4, Height: 2, Stride: 8);
        Assert.Same(badStride, OcrImagePreprocessor.Apply(badStride, OcrPreprocessMode.HighContrast));

        byte[] translucent = [200, 200, 200, 100]; // A = 100
        var alphaOut = OcrImagePreprocessor.Apply(new RoiFrameBitmap(translucent, 1, 1, 4), OcrPreprocessMode.Binarize, binarizeThreshold: 50);
        Assert.True(alphaOut.BgraPixels[0] <= alphaOut.BgraPixels[3]);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            if (Environment.TickCount64 - start > timeoutMs) throw new TimeoutException("Condition not met in time.");
            await Task.Delay(15);
        }
    }

    private sealed class DelegateBackend(Func<TranslationRequest, CancellationToken, Task<string>> fn) : ITranslationBackend
    {
        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct) => fn(request, ct);
    }
}
