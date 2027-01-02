using System.IO;
using System.Windows;
using System.Windows.Controls;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Views;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Translation;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M6ReviewFixesTests : IDisposable
{
    private readonly string _tempDir;

    public M6ReviewFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M6RevFix_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ControllableAudio(float initialVol = 0.85f) : IProcessAudioController
    {
        public float Volume { get; set; } = initialVol;
        public int MatchedSessionCount { get; set; } = 1;
        public bool Muted { get; set; }
        public bool SessionFound { get; set; } = true;
        public bool FailNextVolumeSet { get; set; }
        public int SetVolumeCallCount { get; private set; }

        public ProcessAudioState TryGetProcessAudioState(int targetPid) =>
            SessionFound
                ? new ProcessAudioState(true, MatchedSessionCount, Muted, Volume, null)
                : new ProcessAudioState(false, 0, false, 1.0f, null);

        public bool TrySetProcessMute(int targetPid, bool muted)
        {
            if (!SessionFound) return false;
            Muted = muted;
            return true;
        }

        public bool TrySetProcessVolume(int targetPid, float volume01)
        {
            SetVolumeCallCount++;
            if (!SessionFound || FailNextVolumeSet) return false;
            Volume = Math.Clamp(volume01, 0.0f, 1.0f);
            return true;
        }
    }

    private sealed class StubOcr(Func<string> textFn) : IOcrEngine
    {
        public string Name => "StubOcr";
        public Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct) =>
            Task.FromResult(new OcrRecognitionResult(true, textFn(), 2, Name, null, "ja"));
    }

    private sealed class StubTranslator : ITranslationBackend
    {
        public Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct) =>
            Task.FromResult($"T:{request.SourceText}");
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

    private static void DoWpfEvents()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void Coordinator_Dispose_CompletesFullDetachAndFlushesCacheWithoutObjectDisposedException()
    {
        // Repro C1: previously Dispose() disposed _cacheFlushTimer BEFORE DetachAndRestore(), causing
        // FlushActiveTranslationCache() to throw ObjectDisposedException and skip MarkDetached/events!
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "C1Dispose");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            bool sawDetachedEvent = false;
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp,
                ocrEngineOverride: new StubOcr(() => "テスト"), translationBackendOverride: new StubTranslator(), translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            coord.RunStateChanged += s => { if (s == OverlayRunState.Detached) sawDetachedEvent = true; };

            coord.Dispose();

            Assert.Equal(OverlayRunState.Detached, coord.SessionState.RunState);
            Assert.Null(coord.ActiveProfile);
            Assert.True(sawDetachedEvent, "Dispose() must finish DetachAndRestore() and publish Detached state cleanly.");
        });
    }

    [Fact]
    public void SetManualAudioVolume_CorruptJournalOnDisk_FailsClosedWithoutMutatingAudio()
    {
        // Repro I6: if active-session.json exists on disk but is corrupt/unreadable, must NOT mutate volume unjournaled!
        var audio = new ControllableAudio(0.85f);
        string jp = Path.Combine(_tempDir, "corrupt-session.json");
        File.WriteAllText(jp, "{corrupt json");

        bool ok = TargetWindowStower.SetManualAudioVolume(1234, 0.25f, jp, audio);
        Assert.False(ok);
        Assert.Equal(0, audio.SetVolumeCallCount);
        Assert.Equal(0.85f, audio.Volume, 2);
    }

    [Fact]
    public void SetManualAudioVolume_MultiSessionPartialFailure_RetainsIntentInsteadOfDegradedNoEffect()
    {
        // Repro I6: when a process has >1 audio sessions and TrySetProcessVolume fails partially,
        // the last session might still report original volume while an earlier session was already mutated.
        // Journal must retain Intent (fail-closed) rather than prematurely marking DegradedNoEffect!
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "I6Multi");
        var audio = new ControllableAudio(0.85f) { MatchedSessionCount = 2 };
        string jp = Path.Combine(_tempDir, "multi-session.json");
        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.KeepInPlace, new PixelPoint(-24000, -24000), jp, audio);
        Assert.True(stow.Succeeded);

        audio.FailNextVolumeSet = true;
        bool ok = TargetWindowStower.SetManualAudioVolume(dummy.Process.Id, 0.30f, jp, audio);
        Assert.False(ok);

        var journal = RecoveryJournalStore.TryLoad(jp);
        Assert.NotNull(journal);
        Assert.Equal(MutationStage.Intent, journal!.Stages[MutationKey.AudioVolume]);

        audio.FailNextVolumeSet = false;
        Assert.True(TargetWindowStower.RestoreFromJournal(jp, audio).JournalDeleted);
    }

    [Fact]
    public void Coordinator_ClearCache_InvalidatesPendingTimerFlushAndRetainsDirtyOnSaveFailure()
    {
        // Repro I1: if disk cache file is locked when first flush runs, dirty flag must NOT be lost,
        // so a subsequent flush after unlock still persists the cached translation!
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "I1CacheIo");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp,
                ocrEngineOverride: new StubOcr(() => "キャッシュ保存テスト"), translationBackendOverride: new StubTranslator(), translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            coord.UpdateActiveProfile(p => p with { TranslationMode = TranslationMode.Bilingual });
            coord.ApplyDualRoi(new NormalizedRect(0.1, 0.7, 0.8, 0.2), null, switchToCroppedStrip: false);
            Assert.True(coord.TrySwitchViewMode(OverlayViewMode.TextDisguise));

            var dl = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < dl && coord.CacheEntryCount == 0)
            {
                DoWpfEvents();
                Thread.Sleep(40);
            }
            Assert.True(coord.CacheEntryCount >= 1);

            string profileKey = coord.ActiveProfile!.ProfileKey;
            var store = new PersistentTranslationCacheStore(cd, maxEntries: 2000);
            Directory.CreateDirectory(cd);
            string cachePath = store.ResolveSafeCacheFilePath(profileKey);

            // Lock the cache destination while the 2s debounce timer attempts to flush -> Save throws IOException.
            File.WriteAllText(cachePath, """{"SchemaVersion":1,"Entries":[]}""");
            using (var lockStream = new FileStream(cachePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Thread.Sleep(2400);
                DoWpfEvents();
            }

            // Now unlock and Dispose() -> DetachAndRestore() must still see _translationCacheDirty==true and save!
            coord.Dispose();

            var reloaded = store.Load(profileKey, out string? warn);
            Assert.Null(warn);
            Assert.NotEmpty(reloaded);
        });
    }

    [Fact]
    public void Coordinator_Attach_LogsWarningWhenSavedTargetVolumeCannotBeApplied()
    {
        // Repro I7: when a profile has saved TargetVolume but WASAPI session isn't ready on Attach(),
        // Attach() must record a diagnostic log entry instead of silently ignoring the failure.
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "I7Attach");
        var audio = new ControllableAudio(0.90f) { SessionFound = false };
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        string exePath = TestDummyHandle.ResolveDummyExecutable();
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, exePath, 96, false);

        var pStore = new ProfileStore(pp);
        string key = ProfileKeyHelper.ComputeExeHash(exePath);
        pStore.UpsertAndSave(GameProfile.CreateDefault(key, "GhostGal.TestDummy.exe") with { TargetVolume = 0.25f });

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp, translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            Assert.Contains(coord.Log.Snapshot(), e => e.Level == "Warn" && e.Message.Contains("音量", StringComparison.Ordinal));
            Assert.True(coord.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void SetTargetVolumeNull_WhenRestoreFails_DoesNotClearProfileTargetVolume()
    {
        // Repro I7: SetTargetVolume(null) must NOT falsely clear profile.TargetVolume when WASAPI fails!
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "I7Fail");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp, translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            Assert.True(coord.SetTargetVolume(0.30f));
            Assert.Equal(0.30f, coord.CurrentTargetVolume);

            audio.FailNextVolumeSet = true;
            Assert.False(coord.SetTargetVolume(null));
            Assert.Equal(0.30f, coord.CurrentTargetVolume);

            audio.FailNextVolumeSet = false;
            Assert.True(coord.SetTargetVolume(null));
            Assert.Null(coord.CurrentTargetVolume);
            Assert.True(coord.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void ForceOcrRescan_EmptyOcrResult_ShowsNoTextBannerInsteadOfUnchanged()
    {
        // Repro I4: empty OCR during manual rescan should say "未识别到文字", not misleading "台词未变化".
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "I4Empty");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp,
                ocrEngineOverride: new StubOcr(() => "   "), translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            coord.ApplyDualRoi(new NormalizedRect(0.1, 0.7, 0.8, 0.2), null, switchToCroppedStrip: false);
            Assert.True(coord.TrySwitchViewMode(OverlayViewMode.TextDisguise));
            Assert.True(coord.ForceOcrRescan());

            var dl = DateTime.UtcNow.AddSeconds(4);
            string status = string.Empty;
            while (DateTime.UtcNow < dl)
            {
                DoWpfEvents();
                status = (host.DisguiseView.FindName("TxtStatusLeft") as TextBlock)?.Text ?? string.Empty;
                if (status.Contains("未识别到文字", StringComparison.Ordinal)) break;
                Thread.Sleep(40);
            }

            Assert.Contains("未识别到文字", status);
            Assert.True(coord.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void ControlCenter_ResetVolume_UpdatesLabelImmediatelyEvenDuringPendingSliderDebounce()
    {
        // Repro I5: clicking Reset Volume while a visual slider debounce is pending must still reset TxtTargetVolumeValue!
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "I5Slider");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp, translationCacheDir: cd);
            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);

            var cc = new ControlCenterWindow(coord);
            try
            {
                var sliderVol = Assert.IsType<Slider>(cc.FindName("SliderTargetVolume"));
                var txtVol = Assert.IsType<TextBlock>(cc.FindName("TxtTargetVolumeValue"));
                var btnReset = Assert.IsType<System.Windows.Controls.Button>(cc.FindName("BtnResetTargetVolume"));

                // Simulate slider drag -> arms _pendingSliderSave + _pendingVolumeCommit
                sliderVol.Value = 35;
                Assert.Equal("35%", txtVol.Text);

                // Click Reset Volume BEFORE debounce expires -> label must immediately reset to "原音量"
                btnReset.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("原音量", txtVol.Text);

                // Also verify that detaching while a volume slider drag is pending clears _pendingVolumeCommit
                // so reattaching another game and closing ControlCenter does NOT bleed Game A's volume to Game B!
                sliderVol.Value = 20;
                coord.DetachAndRestore();
                Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
                cc.Close();
                Assert.Null(coord.CurrentTargetVolume);
            }
            finally
            {
                if (cc.IsLoaded) cc.Close();
                coord.DetachAndRestore();
            }
        });
    }

    [Fact]
    public void WgcRequestFreshFrame_RefreshesLastBorderlessStatusAndHandlesClosedWindowGracefully()
    {
        // Repro I3: RequestFreshFrame() previously discarded ApplyBorderlessPropertyLocked return value
        // (leaving LastBorderlessStatus stale) and left disposed _framePool non-null on failure.
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "I3Fresh");
        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 320, 220);
            using var wgc = new GhostGal.Capture.WgcCaptureSession();

            var firstStatus = wgc.Start(dummy.Hwnd, host.Renderer.Device, (_, _, _) => { });
            Assert.Same(firstStatus, wgc.LastBorderlessStatus);

            Assert.True(wgc.RequestFreshFrame());
            Assert.NotNull(wgc.LastBorderlessStatus);
            Assert.NotSame(firstStatus, wgc.LastBorderlessStatus);
        });
    }

    [Fact]
    public void Coordinator_Dispose_FlushesDirtyCacheOnDetachWithoutTimerRace()
    {
        // Repro C1: Dispose() must run DetachAndRestore() (and flush dirty cache) BEFORE disposing _cacheFlushTimer,
        // and must NOT leave a dead timer racing with background cache mutations.
        using var dummy = TestDummyHandle.Start(_tempDir, "--adv-mode", "C1Flush");
        var audio = new ControllableAudio(0.90f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp,
                ocrEngineOverride: new StubOcr(() => "破棄フラッシュ"), translationBackendOverride: new StubTranslator(), translationCacheDir: cd);

            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            coord.UpdateActiveProfile(p => p with { TranslationMode = TranslationMode.Bilingual });
            coord.ApplyDualRoi(new NormalizedRect(0.1, 0.7, 0.8, 0.2), null, switchToCroppedStrip: false);
            Assert.True(coord.TrySwitchViewMode(OverlayViewMode.TextDisguise));

            var dl = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < dl && coord.CacheEntryCount == 0)
            {
                DoWpfEvents();
                Thread.Sleep(40);
            }
            Assert.True(coord.CacheEntryCount >= 1);
            string profileKey = coord.ActiveProfile!.ProfileKey;

            // Dispose immediately while 2s timer is armed -> must cleanly flush & detach with zero exceptions.
            coord.Dispose();

            Assert.Equal(OverlayRunState.Detached, coord.SessionState.RunState);
            Assert.False(File.Exists(jp));
            var store = new PersistentTranslationCacheStore(cd, maxEntries: 2000);
            Assert.NotEmpty(store.Load(profileKey, out _));
        });
    }

    [Fact]
    public void ControlCenter_SwitchingGames_ClearsUnsavedOcrNoiseDraftAndUsesLiveVolumeWhenUnset()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "WalkthroughCC");
        var audio = new ControllableAudio(0.45f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp, translationCacheDir: cd);
            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);

            var cc = new ControlCenterWindow(coord);
            try
            {
                // When TargetVolume is null ("原音量"), slider should reflect live 45% volume instead of jumping to 100%!
                var sliderVol = Assert.IsType<Slider>(cc.FindName("SliderTargetVolume"));
                Assert.InRange(sliderVol.Value, 43, 47);

                // Dirty OCR noise draft must reset when detaching/switching games so it never bleeds into the next game!
                var txtNoise = Assert.IsType<System.Windows.Controls.TextBox>(cc.FindName("TxtOcrNoiseTerms"));
                txtNoise.Text = "UNSAVED_GAME_A_NOISE";
                coord.DetachAndRestore();
                Assert.Equal(string.Empty, txtNoise.Text);
            }
            finally
            {
                cc.Close();
                coord.DetachAndRestore();
            }
        });
    }

    [Fact]
    public void StealthTextView_HotkeyTooltips_ReflectActivePresetAfterAttach()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "WalkthroughTip");
        var audio = new ControllableAudio(0.80f);
        string jp = Path.Combine(_tempDir, "active-session.json");
        string pp = Path.Combine(_tempDir, "profiles.json");
        string sp = Path.Combine(_tempDir, "settings.json");
        string cd = Path.Combine(_tempDir, "cache");
        var cand = new CandidateWindowInfo(dummy.Hwnd, dummy.Process.Id, "GhostGal.TestDummy.exe", "Dummy", dummy.ClassName, TestDummyHandle.ResolveDummyExecutable(), 96, false);

        RunOnSta(() =>
        {
            using var host = new NativeOverlayWindowHost(80, 80, 420, 280);
            using var coord = new AppLifecycleCoordinator(jp, audio, profileStorePath: pp, settingsStorePath: sp, translationCacheDir: cd);
            coord.ApplyHotkeySettings(GhostGal.Core.Hotkeys.HotkeyPresetKind.Numpad, GhostGal.Core.Hotkeys.HotkeyPresets.GetPreset(GhostGal.Core.Hotkeys.HotkeyPresetKind.Numpad));
            Assert.True(coord.Attach(cand, StowStrategy.KeepInPlace, host).Succeeded);
            coord.ApplyDualRoi(new NormalizedRect(0.1, 0.7, 0.8, 0.2), null, switchToCroppedStrip: false);
            Assert.True(coord.TrySwitchViewMode(OverlayViewMode.TextDisguise));

            var btnRescan = Assert.IsType<System.Windows.Controls.Button>(host.DisguiseView.FindName("BtnRescan"));
            var btnCycle = Assert.IsType<System.Windows.Controls.Button>(host.DisguiseView.FindName("BtnCycleSkin"));
            string rescanTip = btnRescan.ToolTip?.ToString() ?? string.Empty;
            string cycleTip = btnCycle.ToolTip?.ToString() ?? string.Empty;

            Assert.DoesNotContain("Ctrl+Alt+O", rescanTip);
            Assert.DoesNotContain("Ctrl+Alt+K", cycleTip);
            Assert.Contains("Num", rescanTip);
            Assert.Contains("Num", cycleTip);
            Assert.True(coord.DetachAndRestore().JournalDeleted);
        });
    }
}
