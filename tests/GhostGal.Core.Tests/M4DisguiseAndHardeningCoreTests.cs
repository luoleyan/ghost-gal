using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class M4DisguiseAndHardeningCoreTests
{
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
        Assert.DoesNotContain('\t', norm.CustomDisguiseHeaderTitle);
        Assert.Null(norm.CustomDisguiseStatusText);

        var lowNorm = (p with
        {
            DisguiseFontSize = 3.0,
            DisguiseLineHeight = 9.0,
            CustomDisguiseStatusText = "ok\u0007 " + new string('s', 80),
        }).Normalize();
        Assert.Equal(10.0, lowNorm.DisguiseFontSize);
        Assert.Equal(2.0, lowNorm.DisguiseLineHeight);
        Assert.Equal(60, lowNorm.CustomDisguiseStatusText!.Length);
        Assert.DoesNotContain('\u0007', lowNorm.CustomDisguiseStatusText);

        var nanNorm = (p with { DisguiseFontSize = double.NaN, DisguiseLineHeight = double.PositiveInfinity }).Normalize();
        Assert.Equal(12.5, nanNorm.DisguiseFontSize);
        Assert.Equal(1.35, nanNorm.DisguiseLineHeight);
    }

    [Fact]
    public void GameProfile_DeserializesLegacyM3JsonWithoutM4DisguiseFields()
    {
        const string legacyJson = """
        {
          "ProfileKey": "abcd1234",
          "ExeFileName": "legacy.exe",
          "DialogueRoi": null,
          "SpeakerRoi": null,
          "ModeBounds": {},
          "StowStrategy": "ZBottomAndHideTaskbar",
          "BossKeyHideTargetWindow": true,
          "ExcludeFromCapture": false,
          "NormalAlpha": 235,
          "DodgedAlpha": 26,
          "DesaturationAmount": 0.0,
          "ActionBindings": {},
          "InputStrategy": "PostMessageOnly",
          "OcrEnginePreference": "WinRtBuiltIn",
          "OcrLanguage": "Auto",
          "TranslationMode": "OriginalOnly",
          "ActiveSkin": "Terminal",
          "PeekAutoReturnOnClick": true
        }
        """;

        var opts = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
        var loaded = JsonSerializer.Deserialize<GameProfile>(legacyJson, opts)!.Normalize();
        Assert.Equal(12.5, loaded.DisguiseFontSize);
        Assert.Equal(1.35, loaded.DisguiseLineHeight);
        Assert.Null(loaded.CustomDisguiseHeaderTitle);
        Assert.Null(loaded.CustomDisguiseStatusText);
    }

    [Fact]
    public void TranslationProviderConfig_Normalize_RespectsProviderSpecificDefaults()
    {
        var deepl = (TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.DeepL,
            EndpointUrl = "   ",
            ModelId = "",
        }).Normalize();
        Assert.Equal(string.Empty, deepl.EndpointUrl);
        Assert.Equal("deepl-v2", deepl.ModelId);

        var ollama = (TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.Ollama,
            EndpointUrl = "",
            ModelId = "  ",
        }).Normalize();
        Assert.Equal("http://127.0.0.1:11434/api/chat", ollama.EndpointUrl);
        Assert.Equal("qwen2.5:7b", ollama.ModelId);

        var openAi = (TranslationProviderConfig.CreateDefault() with
        {
            Provider = TranslationProviderId.OpenAiCompatible,
            EndpointUrl = "",
            ModelId = "",
        }).Normalize();
        Assert.Equal("https://api.openai.com/v1/chat/completions", openAi.EndpointUrl);
        Assert.Equal("gpt-4o-mini", openAi.ModelId);
    }

    [Fact]
    public void OcrRecognitionResult_PreservesOptionalResolvedLanguageTag()
    {
        var withTag = new OcrRecognitionResult(true, "测试", 4, "WinRT-OCR", null, "zh-Hans-CN");
        Assert.Equal("zh-Hans-CN", withTag.ResolvedLanguageTag);

        var legacyCtor = new OcrRecognitionResult(true, "测试", 4, "WinRT-OCR");
        Assert.Null(legacyCtor.ResolvedLanguageTag);
    }

    [Fact]
    public void RoiDiffDebounceMachine_FastProbeWindowStaysArmedAcrossEarlyUnchangedFrames_AndExpiresAfter600ms()
    {
        var m = new RoiDiffDebounceMachine(changeThreshold: 0.04, debounceMs: 200, fastProbeWindowMs: 600);
        byte[] baseFrame = Enumerable.Repeat((byte)100, 64).ToArray();
        byte[] subtleFrame = Enumerable.Repeat((byte)107, 64).ToArray(); // ~0.027 diff: > half (0.02), < full (0.04)

        Assert.Equal(RoiDiffAction.DirtyWaiting, m.Step(baseFrame, 0));
        Assert.Equal(RoiDiffAction.TriggerOcr, m.Step(baseFrame, 250));

        // Arm fast probe, then feed early unchanged frames BEFORE subtle change arrives 400ms later.
        m.NotifyAdvanceTriggered(1000);
        Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 1050));
        Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 1200));
        Assert.Equal(RoiDiffAction.DirtyWaiting, m.Step(subtleFrame, 1400));
        Assert.Equal(RoiDiffAction.TriggerOcr, m.Step(subtleFrame, 1650));

        // Parameterless NotifyAdvanceTriggered anchors on the next Step and also survives early unchanged frames.
        m.NotifyAdvanceTriggered();
        Assert.Equal(RoiDiffAction.None, m.Step(subtleFrame, 2000));
        Assert.Equal(RoiDiffAction.None, m.Step(subtleFrame, 2200));
        Assert.Equal(RoiDiffAction.DirtyWaiting, m.Step(baseFrame, 2450));
        Assert.Equal(RoiDiffAction.TriggerOcr, m.Step(baseFrame, 2700));

        // After 600ms window expires with no change, subtle diff (< 0.04) must NOT trigger.
        m.NotifyAdvanceTriggered(3000);
        Assert.Equal(RoiDiffAction.None, m.Step(baseFrame, 3700));
        Assert.Equal(RoiDiffAction.None, m.Step(subtleFrame, 3800));
    }

    [Fact]
    public void DialogueHistorySearchFilter_FiltersMultiTokenAcrossSpeakerOriginalAndTranslation_AndFormatsTranscript()
    {
        var entries = new[]
        {
            new DialogueHistoryEntry(1, new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero), "银花", "海辺へ行こう", "去海边吧", false, 5, 20, null),
            new DialogueHistoryEntry(2, new DateTimeOffset(2026, 12, 30, 10, 0, 5, TimeSpan.Zero), "主角", "今日は暑いね", "今天好热啊", false, 5, 20, null),
            new DialogueHistoryEntry(3, new DateTimeOffset(2026, 12, 30, 10, 0, 10, TimeSpan.Zero), null, "Hello World", null, false, 3, 0, null),
        };

        Assert.Equal(3, DialogueHistorySearchFilter.Filter(entries, "  ").Count);

        var matchSpeakerAndTrans = DialogueHistorySearchFilter.Filter(entries, "银花 海边");
        Assert.Single(matchSpeakerAndTrans);
        Assert.Equal(1, matchSpeakerAndTrans[0].SequenceId);

        var matchCaseInsensitive = DialogueHistorySearchFilter.Filter(entries, "hello world");
        Assert.Single(matchCaseInsensitive);
        Assert.Equal(3, matchCaseInsensitive[0].SequenceId);

        Assert.Empty(DialogueHistorySearchFilter.Filter(entries, "银花 好热"));

        string bilingual = DialogueHistorySearchFilter.FormatTranscript(entries, TranslationMode.Bilingual, includeTimestamps: false);
        Assert.Contains("[银花] 去海边吧", bilingual);
        Assert.Contains("海辺へ行こう", bilingual);

        string translatedOnly = DialogueHistorySearchFilter.FormatTranscript(entries, TranslationMode.TranslatedOnly, includeTimestamps: false);
        Assert.Contains("[银花] 去海边吧", translatedOnly);
        Assert.DoesNotContain("海辺へ行こう", translatedOnly);
        Assert.Contains("Hello World", translatedOnly);

        string origOnly = DialogueHistorySearchFilter.FormatTranscript(entries, TranslationMode.OriginalOnly, includeTimestamps: false);
        Assert.Contains("[银花] 海辺へ行こう", origOnly);
        Assert.DoesNotContain("去海边吧", origOnly);
    }
}
