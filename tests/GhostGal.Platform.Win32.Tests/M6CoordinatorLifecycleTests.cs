using System.IO;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M6CoordinatorLifecycleTests : IDisposable
{
    private readonly string _tempDir;

    public M6CoordinatorLifecycleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M6Coord_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FakeAudio(float initialVol = 0.90f) : IProcessAudioController
    {
        public float Volume { get; set; } = initialVol;
        public bool Muted { get; set; }

        public ProcessAudioState TryGetProcessAudioState(int targetPid) =>
            new(true, 1, Muted, Volume, null);

        public bool TrySetProcessMute(int targetPid, bool muted)
        {
            Muted = muted;
            return true;
        }

        public bool TrySetProcessVolume(int targetPid, float volume01)
        {
            Volume = Math.Clamp(volume01, 0.0f, 1.0f);
            return true;
        }
    }

    private sealed class StubOcr(Func<RoiFrameBitmap, string> textProvider) : IOcrEngine
    {
        public string Name => "StubOcr";
        public int CallCount => Volatile.Read(ref _calls);
        private int _calls;

        public Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new OcrRecognitionResult(true, textProvider(bitmap), 2, Name, null, "ja"));
        }
    }

    private sealed class CountingTranslator : ITranslationBackend
    {
        public int CallCount => Volatile.Read(ref _calls);
        private int _calls;

        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult($"译:{request.SourceText}");
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var t = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { captured = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(20000), "STA test thread timed out.");
        if (captured is not null) throw captured;
    }

    [Fact]
    public void Coordinator_PersistsVolumeGpuFiltersSkinCycleAndTranslationCacheAcrossSessions()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "M6Persist");
        var audio = new FakeAudio(0.88f);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        string profilesPath = Path.Combine(_tempDir, "profiles.json");
        string settingsPath = Path.Combine(_tempDir, "settings.json");
        string cacheDir = Path.Combine(_tempDir, "cache");
        var translator = new CountingTranslator();

        var candidate = new CandidateWindowInfo(
            dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName,
            TestDummyHandle.ResolveDummyExecutable(), 96, IsElevatedOrInaccessible: false);

        RunOnSta(() =>
        {
            // Session 1: Attach, set custom volume/dim/blur, cycle skin, trigger OCR+Translate with noise filter, detach.
            var ocr1 = new StubOcr(_ => "♪こんにちは▼ [AUTO]");
            using (var host = new NativeOverlayWindowHost(100, 100, 480, 320))
            using (var coord = new AppLifecycleCoordinator(
                journalPath: journalPath,
                audio: audio,
                profileStorePath: profilesPath,
                settingsStorePath: settingsPath,
                ocrEngineOverride: ocr1,
                translationBackendOverride: translator,
                translationCacheDir: cacheDir))
            {
                var attach = coord.Attach(candidate, StowStrategy.KeepInPlace, host);
                Assert.True(attach.Succeeded, attach.ErrorMessage);

                Assert.True(coord.SetTargetVolume(0.30f));
                Assert.Equal(0.30f, audio.Volume, 2);
                Assert.Equal(0.30f, coord.CurrentTargetVolume);

                coord.SetDimming(0.40f);
                coord.SetPrivacyBlur(0.55f);
                Assert.Equal(0.40f, host.Renderer.DimmingAmount, 2);
                Assert.Equal(0.55f, host.Renderer.PrivacyBlurAmount, 2);

                coord.UpdateOcrNoiseFilter(stripControlSymbols: true, ["[AUTO]"]);
                coord.UpdateActiveProfile(p => p with { TranslationMode = TranslationMode.Bilingual });
                coord.ApplyDualRoi(new NormalizedRect(0.05, 0.70, 0.90, 0.25), null, switchToCroppedStrip: false);
                Assert.True(coord.TrySwitchViewMode(OverlayViewMode.TextDisguise));

                // Wait for static-scene WGC refresh + OCR + translation (noise stripped -> "こんにちは")
                var dl = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < dl)
                {
                    DoWpfEvents();
                    var entries = coord.DialogueHistory.Snapshot();
                    if (entries.Count > 0 && entries[^1].TranslatedText == "译:こんにちは") break;
                    Thread.Sleep(40);
                }

                var snap1 = coord.DialogueHistory.Snapshot();
                Assert.NotEmpty(snap1);
                Assert.Equal("こんにちは", snap1[^1].OriginalText);
                Assert.Equal("译:こんにちは", snap1[^1].TranslatedText);
                Assert.Equal(1, translator.CallCount);
                Assert.True(coord.CacheEntryCount >= 1);

                // ForceOcrRescan triggers an immediate second OCR scan even on static scene!
                int beforeRescan = ocr1.CallCount;
                Assert.True(coord.ForceOcrRescan());
                var dlRescan = DateTime.UtcNow.AddSeconds(4);
                while (DateTime.UtcNow < dlRescan && ocr1.CallCount <= beforeRescan)
                {
                    DoWpfEvents();
                    Thread.Sleep(40);
                }
                Assert.True(ocr1.CallCount > beforeRescan);

                // Cycle skin reaches SpreadsheetLog cleanly
                Assert.Equal(DisguiseSkinKind.IdeComment, coord.CycleDisguiseSkin());
                Assert.Equal(DisguiseSkinKind.MinimalReader, coord.CycleDisguiseSkin());
                Assert.Equal(DisguiseSkinKind.SpreadsheetLog, coord.CycleDisguiseSkin());
                Assert.Equal(DisguiseSkinKind.Terminal, coord.CycleDisguiseSkin());

                var restore = coord.DetachAndRestore();
                Assert.True(restore.JournalDeleted);
                Assert.Equal(0.88f, audio.Volume, 2); // OriginalAudioVolume restored!
            }

            // Session 2: Brand-new coordinator loads persistent cache from disk -> 0 new backend calls,
            // restores TargetVolume/Dimming/PrivacyBlur from profile, and finds Quick Reconnect candidate!
            var ocr2 = new StubOcr(_ => "♪こんにちは▼ [AUTO]");
            using (var host2 = new NativeOverlayWindowHost(100, 100, 480, 320))
            using (var coord2 = new AppLifecycleCoordinator(
                journalPath: journalPath,
                audio: audio,
                profileStorePath: profilesPath,
                settingsStorePath: settingsPath,
                ocrEngineOverride: ocr2,
                translationBackendOverride: translator,
                translationCacheDir: cacheDir))
            {
                // Review Focus #4: Quick Reconnect finds candidate when clean, blocked when journal exists or UIPI!
                var quick = coord2.FindReconnectableLastCandidate([candidate]);
                Assert.NotNull(quick);
                Assert.Equal(candidate.Hwnd, quick!.Hwnd);

                var elevatedCand = candidate with { IsElevatedOrInaccessible = true };
                Assert.Null(coord2.FindReconnectableLastCandidate([elevatedCand]));

                File.WriteAllText(journalPath, "{}");
                Assert.Null(coord2.FindReconnectableLastCandidate([candidate]));
                File.Delete(journalPath);

                var attach2 = coord2.Attach(candidate, StowStrategy.KeepInPlace, host2);
                Assert.True(attach2.Succeeded);
                Assert.Equal(0.30f, audio.Volume, 2);
                Assert.Equal(0.40f, host2.Renderer.DimmingAmount, 2);
                Assert.Equal(0.55f, host2.Renderer.PrivacyBlurAmount, 2);
                Assert.True(coord2.CacheEntryCount >= 1);

                Assert.True(coord2.TrySwitchViewMode(OverlayViewMode.TextDisguise));
                var dl2 = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < dl2)
                {
                    DoWpfEvents();
                    var entries = coord2.DialogueHistory.Snapshot();
                    if (entries.Count > 0 && entries[^1].TranslatedText == "译:こんにちは") break;
                    Thread.Sleep(40);
                }

                var snap2 = coord2.DialogueHistory.Snapshot();
                Assert.NotEmpty(snap2);
                Assert.True(snap2[^1].FromCache);
                Assert.Equal(1, translator.CallCount); // ZERO extra API calls!
                Assert.True(coord2.CacheHitCount >= 1);

                coord2.ClearActiveGameTranslationCache();
                Assert.Equal(0, coord2.CacheEntryCount);

                Assert.True(coord2.DetachAndRestore().JournalDeleted);
                Assert.Equal(0.88f, audio.Volume, 2);
            }
        });
    }

    private static void DoWpfEvents()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
}
