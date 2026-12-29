using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using GhostGal.Core.Translation;
using GhostGal.OcrAndTranslate;
using Xunit;
using Xunit.Abstractions;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M3TextDisguiseE2ETests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private readonly string _tempDir;

    public M3TextDisguiseE2ETests(ITestOutputHelper output)
    {
        _output = output;
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M3E2E_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class ControlledTranslationBackend : ITranslationBackend
    {
        public int DelayMs { get; set; } = 30;
        public int CallCount => Volatile.Read(ref _calls);
        public int CancelledCount => Volatile.Read(ref _cancelled);
        private int _calls;
        private int _cancelled;

        public async Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            try
            {
                await Task.Delay(DelayMs, ct).ConfigureAwait(false);
                return $"[EN-TR] {request.SourceText}";
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelled);
                throw;
            }
        }
    }

    [Fact]
    public async Task Layer1VisualModes_RecordStrictlyZeroStagingReadbacks()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-l1.json");
        string profilePath = Path.Combine(_tempDir, "profiles-l1.json");
        string settingsPath = Path.Combine(_tempDir, "settings-l1.json");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M3L1");

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
                    using var coordinator = new AppLifecycleCoordinator(
                        journalPath, new WasapiProcessAudioController(), ShellTaskbarTabController.Instance,
                        profilePath, settingsPath);

                    var cand = new CandidateWindowInfo(
                        target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M3L1", target.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

                    Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

                    // Hold FullVisual for 1 second.
                    await Task.Delay(1000);
                    Assert.True(host.Renderer.PresentCount >= 5);
                    Assert.False(coordinator.IsRoiSamplerActive);
                    var telFull = coordinator.GetOcrTelemetry();
                    Assert.Equal(0, telFull.StagingReadbackCount);
                    Assert.Equal(0, telFull.OcrInvocationCount);
                    Assert.False(telFull.OnnxLoadedInMemory);

                    // Switch to CroppedStrip and hold for 1 second.
                    coordinator.ApplyDialogueRoi(new NormalizedRect(0.05, 0.72, 0.90, 0.25), switchToCroppedStrip: true);
                    Assert.Equal(OverlayViewMode.CroppedStrip, coordinator.CurrentViewMode);
                    await Task.Delay(1000);

                    Assert.False(coordinator.IsRoiSamplerActive);
                    var telCrop = coordinator.GetOcrTelemetry();
                    Assert.Equal(0, telCrop.StagingReadbackCount);
                    Assert.Equal(0, telCrop.OcrInvocationCount);
                    Assert.False(telCrop.OnnxLoadedInMemory);

                    Assert.True(coordinator.DetachAndRestore().JournalDeleted);
                }
                catch (Exception ex)
                {
                    staException = ex;
                }
                finally
                {
                    disp.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                    done.Set();
                }
            });

            System.Windows.Threading.Dispatcher.Run();
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(25)), "Layer1 zero-readback STA test timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("Layer1 zero-readback E2E test failed", staException);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task TextDisguiseMode_LiveWinRtOcr_ZeroStaticTriggers_PeekVisualAutoReturn_AndBossCancel()
    {
        if (!WinRtOcrEngine.IsLanguageSupported(OcrLanguage.ZhHans))
        {
            _output.WriteLine("SKIP: zh-Hans WinRT OCR language pack not installed on this machine.");
            return;
        }

        string journalPath = Path.Combine(_tempDir, "active-session-m3.json");
        string profilePath = Path.Combine(_tempDir, "profiles-m3.json");
        string settingsPath = Path.Combine(_tempDir, "settings-m3.json");
        string secretsPath = Path.Combine(_tempDir, "secrets-m3.bin");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M3Disguise");
        var mockTranslator = new ControlledTranslationBackend { DelayMs = 30 };

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
                    using var coordinator = new AppLifecycleCoordinator(
                        journalPath,
                        new WasapiProcessAudioController(),
                        ShellTaskbarTabController.Instance,
                        profilePath,
                        settingsPath,
                        new DpapiSecretStore(secretsPath),
                        ocrEngineOverride: null, // LIVE WinRT OCR!
                        translationBackendOverride: mockTranslator);

                    var cand = new CandidateWindowInfo(
                        target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M3Disguise", target.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

                    Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

                    // Wait for WGC to deliver initial frames.
                    var dlInit = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < dlInit && host.Renderer.PresentCount < 2)
                    {
                        await Task.Delay(40);
                    }

                    // Configure ROI strictly inside the static bottom ADV dialogue card (accounting for DPI titlebar/borders)!
                    coordinator.UpdateActiveProfile(p => p with
                    {
                        DialogueRoi = new NormalizedRect(0.07, 0.75, 0.86, 0.19),
                        OcrLanguage = OcrLanguage.ZhHans,
                        OcrEnginePreference = OcrEnginePreference.WinRtBuiltIn,
                        TranslationMode = TranslationMode.Bilingual,
                        ActiveSkin = DisguiseSkinKind.Terminal,
                        PeekAutoReturnOnClick = true,
                    });

                    Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));
                    Assert.Equal(OverlayViewMode.TextDisguise, coordinator.CurrentViewMode);
                    Assert.True(host.IsShowingDisguise);
                    Assert.True(coordinator.IsRoiSamplerActive);

                    // 1. Wait for live WinRT OCR to extract Line 0 ("今天的晚风真温柔，我们一起去海边吧。") and translate it!
                    var dlLine0 = DateTime.UtcNow.AddSeconds(6);
                    while (DateTime.UtcNow < dlLine0)
                    {
                        var latest = coordinator.DialogueHistory.Snapshot().LastOrDefault();
                        if (latest is not null &&
                            (latest.OriginalText.Contains("晚风") || latest.OriginalText.Contains("海边") || latest.OriginalText.Contains("温柔")) &&
                            !string.IsNullOrWhiteSpace(latest.TranslatedText))
                        {
                            break;
                        }
                        await Task.Delay(50);
                    }

                    var firstEntry = coordinator.DialogueHistory.Snapshot().LastOrDefault();
                    Assert.NotNull(firstEntry);
                    Assert.True(
                        firstEntry!.OriginalText.Contains("晚风") || firstEntry.OriginalText.Contains("海边") || firstEntry.OriginalText.Contains("温柔"),
                        $"Unexpected live WinRT OCR output for line 0: '{firstEntry.OriginalText}'");
                    Assert.Contains("[EN-TR]", firstEntry.TranslatedText ?? string.Empty);

                    // 2. Static hold for 2.5 seconds (upper scene keeps animating at 30 FPS!):
                    //    ZERO extra OCR invocations allowed!
                    await Task.Delay(400); // settle debounce
                    long countBeforeHold = coordinator.GetOcrTelemetry().OcrInvocationCount;
                    await Task.Delay(2500);
                    long countAfterHold = coordinator.GetOcrTelemetry().OcrInvocationCount;
                    Assert.Equal(countBeforeHold, countAfterHold);

                    // 3. Send AdvanceNext (Tier 1 PostMessage) -> Dummy advances to Line 1 ("星光下的约定，我永远都不会忘记。")
                    Assert.True(coordinator.ExecuteGameAction(GameActionType.Next));
                    var dlLine1 = DateTime.UtcNow.AddSeconds(6);
                    while (DateTime.UtcNow < dlLine1)
                    {
                        var latest = coordinator.DialogueHistory.Snapshot().LastOrDefault();
                        if (latest is not null &&
                            (latest.OriginalText.Contains("星光") || latest.OriginalText.Contains("约定") || latest.OriginalText.Contains("忘记")) &&
                            !string.IsNullOrWhiteSpace(latest.TranslatedText))
                        {
                            break;
                        }
                        await Task.Delay(50);
                    }

                    var secondEntry = coordinator.DialogueHistory.Snapshot().LastOrDefault();
                    Assert.NotNull(secondEntry);
                    Assert.True(
                        secondEntry!.OriginalText.Contains("星光") || secondEntry.OriginalText.Contains("约定") || secondEntry.OriginalText.Contains("忘记"),
                        $"Unexpected live WinRT OCR output for line 1: '{secondEntry.OriginalText}'");
                    Assert.True(coordinator.GetOcrTelemetry().OcrInvocationCount > countAfterHold);

                    // 4. Switch across all 3 office disguise skins + Dark/Light themes + ControlCenterWindow Tab 4 smoke!
                    foreach (var skin in Enum.GetValues<DisguiseSkinKind>())
                    {
                        coordinator.UpdateActiveProfile(p => p with { ActiveSkin = skin });
                        await Task.Delay(40);
                    }
                    var cc = new ControlCenterWindow(coordinator);
                    cc.Show();
                    if (cc.FindName("MainTabs") is System.Windows.Controls.TabControl tabs)
                    {
                        tabs.SelectedIndex = 3; // OCR 与翻译 tab
                    }
                    await Task.Delay(80);
                    ThemeManager.Instance.SetMode(AppThemeMode.Dark);
                    await Task.Delay(50);
                    ThemeManager.Instance.SetMode(AppThemeMode.Light);
                    await Task.Delay(50);
                    ThemeManager.Instance.SetMode(AppThemeMode.System);
                    cc.Close();

                    // 5. PeekVisual from locked TextDisguise -> temporarily unlocks click-through, forwards click to Dummy,
                    //    and auto-returns back to locked TextDisguise after 150ms!
                    coordinator.SetClickThrough(true);
                    Assert.True(coordinator.SessionState.ClickThroughEnabled);

                    Assert.True(coordinator.TogglePeekVisual());
                    Assert.True(coordinator.IsPeekingVisual);
                    Assert.False(host.IsShowingDisguise);
                    Assert.False(coordinator.IsRoiSamplerActive);
                    Assert.False(coordinator.SessionState.ClickThroughEnabled);

                    int clicksBefore = target.ReadInputLog().Clicks.Count;
                    coordinator.ForwardStageLeftClick(new PixelPoint(host.StageSize.Width / 2, host.StageSize.Height / 2));

                    var dlAutoRet = DateTime.UtcNow.AddSeconds(2);
                    while (DateTime.UtcNow < dlAutoRet && coordinator.IsPeekingVisual)
                    {
                        await Task.Delay(30);
                    }

                    Assert.False(coordinator.IsPeekingVisual);
                    Assert.True(host.IsShowingDisguise);
                    Assert.True(coordinator.IsRoiSamplerActive);
                    Assert.True(coordinator.SessionState.ClickThroughEnabled);
                    Assert.True(target.ReadInputLog().Clicks.Count > clicksBefore, "Peek click was not forwarded to Dummy.");

                    // 6. Boss Key mid-Peek + mid slow translation -> aborts Peek, disables sampler, cancels in-flight translation!
                    mockTranslator.DelayMs = 4000;
                    Assert.True(coordinator.TogglePeekVisual());
                    Assert.True(coordinator.IsPeekingVisual);
                    Assert.True(coordinator.EnterBossHidden());

                    Assert.False(coordinator.IsPeekingVisual);
                    Assert.False(coordinator.IsRoiSamplerActive);
                    Assert.Equal(OverlayRunState.BossHidden, coordinator.SessionState.RunState);

                    Assert.True(await coordinator.ExitBossHiddenAsync());
                    Assert.Equal(OverlayRunState.AttachedActive, coordinator.SessionState.RunState);
                    Assert.True(host.IsShowingDisguise);
                    Assert.True(coordinator.IsRoiSamplerActive);

                    Assert.True(coordinator.DetachAndRestore().JournalDeleted);
                    Assert.False(coordinator.IsRoiSamplerActive);
                }
                catch (Exception ex)
                {
                    staException = ex;
                }
                finally
                {
                    disp.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                    done.Set();
                }
            });

            System.Windows.Threading.Dispatcher.Run();
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(35)), "M3 E2E STA test timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("M3 E2E integration test failed", staException);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task WinRtOcrEngine_FiftySampleLatencyBenchmark_P95Under150ms()
    {
        if (!WinRtOcrEngine.IsLanguageSupported(OcrLanguage.ZhHans))
        {
            _output.WriteLine("SKIP: zh-Hans WinRT OCR language pack not installed.");
            return;
        }

        var engine = new WinRtOcrEngine();
        string[] lines =
        [
            "今天的晚风真温柔，我们一起去海边吧。",
            "星光下的约定，我永远都不会忘记。",
            "夏日的蝉鸣在午后的教室里缓缓回荡。",
            "无论经过多少年，我都想再见到你。",
            "谢谢你一直陪在我的身边，直到今天。",
        ];

        var bitmaps = lines.Select(RenderAdvDialogueBitmap).ToArray();
        // Warm up 2 iterations before measuring 50 samples.
        for (int w = 0; w < 2; w++)
        {
            await engine.RecognizeAsync(bitmaps[w % bitmaps.Length], OcrLanguage.ZhHans, CancellationToken.None);
        }

        var latencies = new List<long>(50);
        for (int i = 0; i < 50; i++)
        {
            var res = await engine.RecognizeAsync(bitmaps[i % bitmaps.Length], OcrLanguage.ZhHans, CancellationToken.None);
            Assert.True(res.Succeeded, res.Warning);
            Assert.False(string.IsNullOrWhiteSpace(res.Text));
            latencies.Add(res.ElapsedMs);
        }

        latencies.Sort();
        long p50 = latencies[24];
        long p95 = latencies[47];
        long max = latencies[^1];
        double avg = latencies.Average();

        _output.WriteLine($"WINRT_OCR_50_SAMPLES: Avg={avg:F1}ms, P50={p50}ms, P95={p95}ms, Max={max}ms");
        Console.WriteLine($"WINRT_OCR_50_SAMPLES: Avg={avg:F1}ms, P50={p50}ms, P95={p95}ms, Max={max}ms");

        Assert.True(p95 < 150, $"Expected WinRT OCR 50-sample P95 < 150ms, got {p95}ms (P50={p50}ms, Max={max}ms).");
    }

    private sealed class GatedTestOcrEngine : IOcrEngine
    {
        public string Name => "GatedTestOcr";
        public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<string> ReleaseWithText { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool BlockOnNextCall { get; set; }
        public string InstantText { get; set; } = "初始句子";

        public void ResetGate()
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseWithText = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public async Task<OcrRecognitionResult> RecognizeAsync(RoiFrameBitmap bitmap, OcrLanguage language, CancellationToken ct)
        {
            if (BlockOnNextCall)
            {
                BlockOnNextCall = false;
                Entered.TrySetResult();
                // Intentionally ignore ct to simulate WinRT OCR returning just as Boss Key cancels _ocrCts!
                string text = await ReleaseWithText.Task.ConfigureAwait(false);
                return new OcrRecognitionResult(true, text, 10, Name);
            }
            return new OcrRecognitionResult(true, InstantText, 5, Name);
        }
    }

    [Fact]
    public async Task ProReviewFixes_PostCancelOcrRace_PeekBossBoundsLock_ControlCenterDraftAndClearKey_AndMultiClickPeek()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-m3fix.json");
        string profilePath = Path.Combine(_tempDir, "profiles-m3fix.json");
        string settingsPath = Path.Combine(_tempDir, "settings-m3fix.json");
        string secretsPath = Path.Combine(_tempDir, "secrets-m3fix.bin");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M3Fix");
        var gatedOcr = new GatedTestOcrEngine { BlockOnNextCall = true };
        var mockTranslator = new ControlledTranslationBackend { DelayMs = 4000 };

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    var secretStore = new DpapiSecretStore(secretsPath);
                    secretStore.SetSecret(TranslationSecretKeys.OpenAiApiKey, "sk-openai-keep");
                    secretStore.SetSecret(TranslationSecretKeys.DeepLApiKey, "dl-deepl-clear:fx");

                    using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
                    using var coordinator = new AppLifecycleCoordinator(
                        journalPath,
                        new WasapiProcessAudioController(),
                        ShellTaskbarTabController.Instance,
                        profilePath,
                        settingsPath,
                        secretStore,
                        ocrEngineOverride: gatedOcr,
                        translationBackendOverride: mockTranslator);

                    // Save OpenAiCompatible as persisted provider.
                    coordinator.UpdateTranslationConfig(
                        TranslationProviderConfig.CreateDefault() with
                        {
                            Provider = TranslationProviderId.OpenAiCompatible,
                            EndpointUrl = "https://api.openai.com/v1/chat/completions",
                            ModelId = "gpt-4o-mini",
                        });

                    var cand = new CandidateWindowInfo(
                        target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M3Fix", target.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);
                    Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

                    var dlInit = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < dlInit && host.Renderer.PresentCount < 2)
                    {
                        await Task.Delay(40);
                    }

                    // Set distinct FullVisual (640x420) vs TextDisguise (480x180) bounds!
                    var fullBounds = new PixelRect(160, 160, 800, 580);
                    var disguiseBounds = new PixelRect(200, 220, 680, 400); // 480x180
                    coordinator.UpdateActiveProfile(p => p with
                    {
                        DialogueRoi = new NormalizedRect(0.07, 0.75, 0.86, 0.19),
                        TranslationMode = TranslationMode.Bilingual,
                        PeekAutoReturnOnClick = true,
                        ModeBounds = new Dictionary<OverlayViewMode, PixelRect>
                        {
                            [OverlayViewMode.FullVisual] = fullBounds,
                            [OverlayViewMode.TextDisguise] = disguiseBounds,
                        },
                    });

                    // --- Important #2: Post-cancellation OCR completion MUST NOT mutate history or enqueue HTTP translation! ---
                    Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));
                    await gatedOcr.Entered.Task.WaitAsync(TimeSpan.FromSeconds(4));

                    Assert.True(coordinator.EnterBossHidden());
                    gatedOcr.ReleaseWithText.TrySetResult("幽灵泄露句子");
                    await Task.Delay(200);

                    Assert.Empty(coordinator.DialogueHistory.Snapshot());
                    Assert.Equal(0, mockTranslator.CallCount);

                    Assert.True(await coordinator.ExitBossHiddenAsync());

                    // --- Important #7 (RF#5): Active slow translation is actually cancelled by Boss Key! ---
                    gatedOcr.InstantText = "触发慢速翻译的句子";
                    coordinator.ExecuteGameAction(GameActionType.Next);
                    var dlStartTrans = DateTime.UtcNow.AddSeconds(4);
                    while (DateTime.UtcNow < dlStartTrans && mockTranslator.CallCount == 0)
                    {
                        await Task.Delay(40);
                    }
                    Assert.True(mockTranslator.CallCount >= 1, "Expected slow translation to start before Boss Key.");

                    // --- Important #3 + #7: Enter PeekVisual from locked TextDisguise, click -> Boss Key INSIDE 150ms auto-return window! ---
                    coordinator.SetClickThrough(true);
                    Assert.True(coordinator.TogglePeekVisual());
                    Assert.True(coordinator.IsPeekingVisual);
                    Assert.False(coordinator.SessionState.ClickThroughEnabled);
                    Assert.True(host.GetWindowBounds()!.Value.Height >= 350);

                    coordinator.ForwardStageLeftClick(new PixelPoint(host.StageSize.Width / 2, host.StageSize.Height / 2));
                    Assert.True(coordinator.EnterBossHidden()); // Fires INSIDE 150ms auto-return window!
                    await Task.Delay(320); // Wait past 150ms timer!

                    Assert.Equal(OverlayRunState.BossHidden, coordinator.SessionState.RunState);
                    Assert.False(coordinator.IsPeekingVisual);
                    Assert.False(coordinator.IsRoiSamplerActive);
                    Assert.False(TargetWindowInspector.IsWindowVisibleNative(host.TopHwnd));
                    Assert.True(mockTranslator.CancelledCount >= 1, "In-flight slow translation was not cancelled by Boss Key.");

                    // Resuming from BossHidden after mid-Peek abort MUST restore TextDisguise bounds (180px) AND ClickThrough=true!
                    Assert.True(await coordinator.ExitBossHiddenAsync());
                    Assert.Equal(OverlayViewMode.TextDisguise, coordinator.CurrentViewMode);
                    Assert.True(host.IsShowingDisguise);
                    Assert.True(coordinator.SessionState.ClickThroughEnabled, "Pre-Peek ClickThrough lock was lost after Boss Key.");
                    Assert.True(host.GetWindowBounds()!.Value.Height <= 220,
                        $"Expected TextDisguise height (~180px) after Boss Key mid-Peek, got {host.GetWindowBounds()!.Value.Height}px.");
                    Assert.True(coordinator.ActiveProfile!.ModeBounds[OverlayViewMode.TextDisguise].Height <= 220);

                    // --- Important #7 (RF#5): PeekAutoReturnOnClick == false allows multiple clicks without auto-returning! ---
                    coordinator.SetClickThrough(false);
                    coordinator.UpdateActiveProfile(p => p with { PeekAutoReturnOnClick = false });
                    Assert.True(coordinator.TogglePeekVisual());
                    int clicksBefore = target.ReadInputLog().Clicks.Count;
                    coordinator.ForwardStageLeftClick(new PixelPoint(host.StageSize.Width / 2, host.StageSize.Height / 2));
                    await Task.Delay(260);
                    Assert.True(coordinator.IsPeekingVisual, "PeekAutoReturnOnClick=false should NOT auto-return after click 1.");
                    coordinator.ForwardStageLeftClick(new PixelPoint(host.StageSize.Width / 2, host.StageSize.Height / 2));
                    await Task.Delay(200);
                    Assert.True(coordinator.IsPeekingVisual, "PeekAutoReturnOnClick=false should stay open across click 2.");
                    Assert.True(target.ReadInputLog().Clicks.Count >= clicksBefore + 2);

                    // Switching directly to FullVisual while peeking MUST NOT overwrite ModeBounds[TextDisguise] with FullVisual bounds!
                    Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.FullVisual));
                    Assert.True(coordinator.ActiveProfile!.ModeBounds[OverlayViewMode.TextDisguise].Height <= 220,
                        $"Switching mode while peeking corrupted ModeBounds[TextDisguise] height to {coordinator.ActiveProfile!.ModeBounds[OverlayViewMode.TextDisguise].Height}.");

                    // --- Important #6: ControlCenter unsaved translation draft survives unrelated RefreshAll & ClearApiKey doesn't mutate saved provider! ---
                    var cc = new ControlCenterWindow(coordinator);
                    cc.Show();
                    if (cc.FindName("MainTabs") is System.Windows.Controls.TabControl tabs) tabs.SelectedIndex = 3;
                    var radDeepL = (System.Windows.Controls.RadioButton)cc.FindName("RadProvDeepL")!;
                    var txtUrl = (System.Windows.Controls.TextBox)cc.FindName("TxtEndpointUrl")!;
                    var btnClear = (System.Windows.Controls.Button)cc.FindName("BtnClearApiKey")!;

                    radDeepL.IsChecked = true;
                    txtUrl.Text = "https://custom-unsaved.example/v2/translate";
                    // Trigger unrelated RefreshAll via WarningChanged!
                    coordinator.SetWarning("probe", "unrelated warning");
                    await Task.Delay(80);
                    Assert.Equal("https://custom-unsaved.example/v2/translate", txtUrl.Text);

                    // Clicking ClearApiKey for DeepL must clear DeepL secret ONLY and keep persisted Provider == OpenAiCompatible!
                    btnClear.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Task.Delay(80);
                    Assert.Equal(TranslationProviderId.OpenAiCompatible, coordinator.CurrentSettings.EffectiveTranslationConfig.Provider);
                    Assert.False(secretStore.HasSecret(TranslationSecretKeys.DeepLApiKey));
                    Assert.True(secretStore.HasSecret(TranslationSecretKeys.OpenAiApiKey));
                    cc.Close();

                    Assert.True(coordinator.DetachAndRestore().JournalDeleted);
                }
                catch (Exception ex)
                {
                    staException = ex;
                }
                finally
                {
                    disp.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                    done.Set();
                }
            });

            System.Windows.Threading.Dispatcher.Run();
        });

        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(35)), "Pro review fixes STA E2E test timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("Pro review fixes E2E test failed", staException);
        await Task.CompletedTask;
    }

    private static RoiFrameBitmap RenderAdvDialogueBitmap(string text)
    {
        const int w = 720;
        const int h = 128;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.White);
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Microsoft YaHei UI", 26f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.Black);
            g.DrawString(text, font, brush, new RectangleF(18, 28, w - 36, h - 36));
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int bytes = data.Stride * h;
            byte[] pixels = new byte[bytes];
            Marshal.Copy(data.Scan0, pixels, 0, bytes);
            return new RoiFrameBitmap(pixels, w, h, data.Stride);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
