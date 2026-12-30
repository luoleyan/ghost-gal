using System.Text;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M4DisguiseErgonomicsE2ETests : IDisposable
{
    private readonly string _tempDir;

    public M4DisguiseErgonomicsE2ETests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M4E2E_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static void RunOnSta(Action<System.Windows.Threading.Dispatcher> action)
    {
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(() =>
            {
                try
                {
                    ThemeManager.Instance.Initialize();
                    action(disp);
                }
                catch (Exception ex)
                {
                    staException = ex;
                }
                finally
                {
                    done.Set();
                    disp.BeginInvokeShutdown(System.Windows.Threading.DispatcherPriority.Background);
                }
            });
            System.Windows.Threading.Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(30)), "STA test timed out.");
        thread.Join(3000);
        if (staException is not null)
        {
            throw new AggregateException("STA test failed", staException);
        }
    }

    private static void PumpDispatcher(System.Windows.Threading.Dispatcher disp, int ms = 60)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        var timer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(ms),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => frame.Continue = false,
            disp);
        timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    [Fact]
    public void DualRoiEditor_SimultaneouslyEditsDialogueAndSpeaker_SupportsClearSpeakerAndCancel()
    {
        RunOnSta(disp =>
        {
            var stageScreen = new PixelRect(100, 100, 740, 460);
            var stageSize = new PixelSize(640, 360);
            var srcSize = new PixelSize(1280, 720);
            var initDlg = new NormalizedRect(0.05, 0.72, 0.90, 0.24);
            var initSpk = new NormalizedRect(0.05, 0.63, 0.25, 0.08);

            // 1. Open with both Dialogue + Speaker ROI, clear Speaker ROI alone, commit -> Dialogue preserved, Speaker null.
            DualRoiCropResult? firstCompleted = null;
            var win1 = new RoiCropEditorWindow(stageScreen, stageSize, srcSize, initDlg, initSpk);
            win1.Completed += r => firstCompleted = r;
            win1.Show();
            PumpDispatcher(disp, 80);

            Assert.Equal(initDlg, win1.CurrentDialogueRoi);
            Assert.Equal(initSpk, win1.CurrentSpeakerRoi);

            win1.SetActiveEditTarget(RoiEditTarget.Speaker);
            win1.ClearSpeakerRoi();
            Assert.True(win1.TryCommit());
            PumpDispatcher(disp, 40);

            Assert.NotNull(firstCompleted);
            Assert.Equal(initDlg, firstCompleted!.DialogueRoi);
            Assert.Null(firstCompleted.SpeakerRoi);

            // 2. Open with only Dialogue ROI, add Speaker ROI in same session, commit -> both returned.
            DualRoiCropResult? secondCompleted = null;
            var win2 = new RoiCropEditorWindow(stageScreen, stageSize, srcSize, initDlg, null);
            win2.Completed += r => secondCompleted = r;
            win2.Show();
            PumpDispatcher(disp, 80);

            win2.SetActiveEditTarget(RoiEditTarget.Speaker);
            win2.ApplyPresetForActiveTarget(initSpk);
            Assert.True(win2.TryCommit());
            PumpDispatcher(disp, 40);

            Assert.NotNull(secondCompleted);
            Assert.Equal(initDlg, secondCompleted!.DialogueRoi);
            Assert.Equal(initSpk, secondCompleted.SpeakerRoi);

            // 3. Cancel without commit -> Completed receives null.
            bool cancelRaised = false;
            DualRoiCropResult? cancelResult = new(initDlg, initSpk);
            var win3 = new RoiCropEditorWindow(stageScreen, stageSize, srcSize, initDlg, initSpk);
            win3.Completed += r => { cancelRaised = true; cancelResult = r; };
            win3.Show();
            PumpDispatcher(disp, 60);
            win3.Close();
            PumpDispatcher(disp, 40);

            Assert.True(cancelRaised);
            Assert.Null(cancelResult);
        });
    }

    [Fact]
    public void AppLifecycleCoordinator_ApplyDualRoi_PersistsAtomically_ResumesTextDisguise_AndSurfacesCorruptSecretWarningOnStartup()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-m4.json");
        string profilePath = Path.Combine(_tempDir, "profiles-m4.json");
        string settingsPath = Path.Combine(_tempDir, "settings-m4.json");
        string secretsPath = Path.Combine(_tempDir, "secrets.bin");
        File.WriteAllText(secretsPath, "{ broken secrets file");

        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M4DualRoi");

        RunOnSta(disp =>
        {
            using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
            using var coordinator = new AppLifecycleCoordinator(
                journalPath,
                new WasapiProcessAudioController(),
                ShellTaskbarTabController.Instance,
                profilePath,
                settingsPath,
                secretStore: new DpapiSecretStore(secretsPath));

            // Startup corrupt-secret health check surfaced warning & single .corrupt.* backup.
            Assert.False(string.IsNullOrWhiteSpace(coordinator.ActiveWarning));
            Assert.Single(Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*"));

            var cand = new CandidateWindowInfo(
                target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M4DualRoi", target.ClassName,
                TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

            Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

            var dlg1 = new NormalizedRect(0.06, 0.74, 0.88, 0.20);
            var spk1 = new NormalizedRect(0.06, 0.65, 0.24, 0.08);
            coordinator.ApplyDualRoi(dlg1, spk1, switchToCroppedStrip: false);
            Assert.Equal(dlg1, coordinator.ActiveProfile!.DialogueRoi);
            Assert.Equal(spk1, coordinator.ActiveProfile.SpeakerRoi);

            // Switch to TextDisguise, capture its bounds, simulate Dual-ROI edit session clearing SpeakerRoi.
            Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));
            var disguiseBounds = new PixelRect(220, 220, 680, 460);
            host.SetBounds(disguiseBounds);
            PumpDispatcher(disp, 40);

            var snap = coordinator.BeginRoiEditOverlayExpansion();
            Assert.NotNull(snap);
            Assert.False(coordinator.IsRoiSamplerActive);

            var dlg2 = new NormalizedRect(0.07, 0.75, 0.86, 0.19);
            coordinator.ApplyDualRoi(dlg2, null, switchToCroppedStrip: false);
            coordinator.EndRoiEditOverlay(snap!, restorePriorBoundsAndCrop: false);

            Assert.Equal(OverlayViewMode.TextDisguise, coordinator.CurrentViewMode);
            Assert.True(coordinator.IsRoiSamplerActive);
            Assert.Equal(dlg2, coordinator.ActiveProfile.DialogueRoi);
            Assert.Null(coordinator.ActiveProfile.SpeakerRoi);

            // Reload from disk and verify atomic persistence.
            var reloaded = new ProfileStore(profilePath).FindMatch(cand.ExePath, cand.ProcessName);
            Assert.NotNull(reloaded);
            Assert.Equal(dlg2, reloaded!.DialogueRoi);
            Assert.Null(reloaded.SpeakerRoi);

            Assert.True(coordinator.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void StealthTextView_HistoryDrawer_FiltersAll200Entries_ExportsTranscript_AndAppliesCustomTypographyAndTitles()
    {
        RunOnSta(_ =>
        {
            var view = new StealthTextView();
            var entries = Enumerable.Range(1, 200)
                .Select(i => new DialogueHistoryEntry(
                    SequenceId: i,
                    TimestampUtc: DateTimeOffset.UtcNow.AddSeconds(i),
                    Speaker: i == 1 ? "银花" : "旁白",
                    OriginalText: i == 1 ? "海辺の約束" : $"普通台词 #{i}",
                    TranslatedText: i == 1 ? "海边的约定" : $"Translated line #{i}",
                    FromCache: false,
                    OcrMs: 4,
                    TranslateMs: 12,
                    ErrorNote: null))
                .ToArray();

            view.SetTranslationMode(TranslationMode.Bilingual);
            view.UpdateDialogue(entries);

            // Collapsed drawer stays lightweight at latest 40 lines.
            Assert.False(view.IsHistoryDrawerOpen);
            Assert.Equal(40, view.RenderedRowCount);

            // Expanded drawer surfaces all 200 entries.
            view.SetHistoryDrawerOpen(true);
            Assert.True(view.IsHistoryDrawerOpen);
            Assert.Equal(200, view.RenderedRowCount);

            // Multi-token search locates entry #1 beyond the latest 40.
            view.SetSearchQuery("银花 约定");
            Assert.Equal("银花 约定", view.SearchQuery);
            Assert.Equal(1, view.RenderedRowCount);

            // Export writes clean UTF-8 filtered transcript.
            string exportPath = Path.Combine(_tempDir, "history-export.txt");
            view.ExportTranscriptToFile(exportPath);
            string exported = File.ReadAllText(exportPath, Encoding.UTF8);
            Assert.Contains("[银花] 海边的约定", exported);
            Assert.Contains("海辺の約束", exported);
            Assert.DoesNotContain("普通台词 #200", exported);

            // Clearing search restores all 200 rows.
            view.SetSearchQuery("");
            Assert.Equal(200, view.RenderedRowCount);

            // Custom disguise typography & fake titles apply cleanly and fall back when cleared.
            view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 16.5, 1.6, "nginx — access.log", "200 OK · 0 errors");
            Assert.Equal("nginx — access.log", view.EffectiveHeaderTitle);
            Assert.Equal("200 OK · 0 errors", view.EffectiveStatusRightText);
            Assert.Equal(16.5, view.EffectiveFontSize);
            Assert.Equal(1.6, view.EffectiveLineHeightMultiplier);

            view.ApplyDisguiseAppearance(DisguiseSkinKind.Terminal, 12.5, 1.35, null, null);
            Assert.Contains("dotnet watch", view.EffectiveHeaderTitle);
            Assert.Contains("0 warnings", view.EffectiveStatusRightText);
        });
    }

    [Fact]
    public void ControlCenter_PersistsDisguiseTypographyAndCustomTitles_AndPreservesUnsavedTitleDraftAcrossRefresh()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-cc.json");
        string profilePath = Path.Combine(_tempDir, "profiles-cc.json");
        string settingsPath = Path.Combine(_tempDir, "settings-cc.json");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M4DisguiseCfg");

        RunOnSta(disp =>
        {
            using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
            using var coordinator = new AppLifecycleCoordinator(
                journalPath,
                new WasapiProcessAudioController(),
                ShellTaskbarTabController.Instance,
                profilePath,
                settingsPath);

            var cand = new CandidateWindowInfo(
                target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M4DisguiseCfg", target.ClassName,
                TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

            Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);
            coordinator.ApplyDualRoi(new NormalizedRect(0.06, 0.74, 0.88, 0.20), null, switchToCroppedStrip: false);
            Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));

            // Live typography preview updates StealthTextView immediately.
            coordinator.PreviewDisguiseTypography(fontSize: 15.5, lineHeight: 1.5);
            Assert.Equal(15.5, host.DisguiseView.EffectiveFontSize);
            Assert.Equal(1.5, host.DisguiseView.EffectiveLineHeightMultiplier);

            // Persisting typography & custom titles updates both disk profile and StealthTextView.
            coordinator.UpdateActiveProfile(p => p with
            {
                DisguiseFontSize = 15.5,
                DisguiseLineHeight = 1.5,
                CustomDisguiseHeaderTitle = "tsc --watch (0 errors)",
                CustomDisguiseStatusText = "TypeScript 5.8 · UTF-8",
            });

            Assert.Equal("tsc --watch (0 errors)", host.DisguiseView.EffectiveHeaderTitle);
            Assert.Equal("TypeScript 5.8 · UTF-8", host.DisguiseView.EffectiveStatusRightText);

            var reloaded = new ProfileStore(profilePath).FindMatch(cand.ExePath, cand.ProcessName);
            Assert.NotNull(reloaded);
            Assert.Equal(15.5, reloaded!.DisguiseFontSize);
            Assert.Equal(1.5, reloaded.DisguiseLineHeight);
            Assert.Equal("tsc --watch (0 errors)", reloaded.CustomDisguiseHeaderTitle);
            Assert.Equal("TypeScript 5.8 · UTF-8", reloaded.CustomDisguiseStatusText);

            // ControlCenterWindow preserves unsaved fake-title draft across unrelated RefreshAll().
            var cc = new ControlCenterWindow(coordinator);
            cc.Show();
            PumpDispatcher(disp, 80);

            var txtHeader = Assert.IsType<System.Windows.Controls.TextBox>(cc.FindName("TxtCustomHeaderTitle"));
            var txtStatus = Assert.IsType<System.Windows.Controls.TextBox>(cc.FindName("TxtCustomStatusText"));
            txtHeader.Text = "draft-header-unsaved";
            txtStatus.Text = "draft-status-unsaved";
            cc.RefreshAll();
            PumpDispatcher(disp, 40);
            Assert.Equal("draft-header-unsaved", txtHeader.Text);
            Assert.Equal("draft-status-unsaved", txtStatus.Text);

            cc.Close();
            PumpDispatcher(disp, 40);
            Assert.True(coordinator.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void CorruptSecretsWarning_VisibleInTargetPicker_SurvivesAttach_AndClearsAfterCleanSecretWrite()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-warn.json");
        string profilePath = Path.Combine(_tempDir, "profiles-warn.json");
        string settingsPath = Path.Combine(_tempDir, "settings-warn.json");
        string secretsPath = Path.Combine(_tempDir, "secrets-warn.bin");
        File.WriteAllText(secretsPath, "{ broken secrets for picker");

        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M4WarnPersist");

        RunOnSta(disp =>
        {
            using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
            using var coordinator = new AppLifecycleCoordinator(
                journalPath,
                new WasapiProcessAudioController(),
                ShellTaskbarTabController.Instance,
                profilePath,
                settingsPath,
                secretStore: new DpapiSecretStore(secretsPath));

            Assert.False(string.IsNullOrWhiteSpace(coordinator.ActiveWarning));

            var picker = new TargetPickerWindow(coordinator, host);
            picker.Show();
            PumpDispatcher(disp, 60);
            var banner = Assert.IsType<System.Windows.Controls.Border>(picker.FindName("StartupWarningBanner"));
            Assert.Equal(System.Windows.Visibility.Visible, banner.Visibility);
            picker.Close();
            PumpDispatcher(disp, 40);

            var cand = new CandidateWindowInfo(
                target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M4WarnPersist", target.ClassName,
                TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

            Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

            // Startup corrupt-secret warning must survive Attach()!
            Assert.False(string.IsNullOrWhiteSpace(coordinator.ActiveWarning));
            Assert.Contains("密钥加密文件损坏", coordinator.ActiveWarning!);

            // Saving a clean secret rewrites secrets.bin cleanly and clears the "secrets" warning.
            var cfg = coordinator.CurrentSettings.EffectiveTranslationConfig with { Provider = TranslationProviderId.DeepL };
            coordinator.UpdateTranslationConfig(cfg, newApiKey: "clean-recovered-key:fx");
            Assert.True(string.IsNullOrWhiteSpace(coordinator.ActiveWarning) || !coordinator.ActiveWarning!.Contains("密钥加密文件损坏"));

            Assert.True(coordinator.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void BeginRoiEditOverlayExpansion_DuringPeekVisual_ExitsPeekSoTextDisguiseResumesSampling()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-peekroi.json");
        string profilePath = Path.Combine(_tempDir, "profiles-peekroi.json");
        string settingsPath = Path.Combine(_tempDir, "settings-peekroi.json");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M4PeekRoi");

        RunOnSta(disp =>
        {
            using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
            using var coordinator = new AppLifecycleCoordinator(
                journalPath,
                new WasapiProcessAudioController(),
                ShellTaskbarTabController.Instance,
                profilePath,
                settingsPath);

            var cand = new CandidateWindowInfo(
                target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M4PeekRoi", target.ClassName,
                TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

            Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);
            coordinator.ApplyDualRoi(new NormalizedRect(0.06, 0.74, 0.88, 0.20), null, switchToCroppedStrip: false);
            Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));
            Assert.True(coordinator.TogglePeekVisual());
            Assert.True(coordinator.IsPeekingVisual);

            var snap = coordinator.BeginRoiEditOverlayExpansion();
            Assert.NotNull(snap);
            Assert.False(coordinator.IsPeekingVisual);

            coordinator.EndRoiEditOverlay(snap!, restorePriorBoundsAndCrop: true);
            PumpDispatcher(disp, 40);

            Assert.False(coordinator.IsPeekingVisual);
            Assert.True(host.IsShowingDisguise);
            Assert.True(coordinator.IsRoiSamplerActive);

            Assert.True(coordinator.DetachAndRestore().JournalDeleted);
        });
    }

    [Fact]
    public void StealthTextView_ActiveSearch_PreservesItemsSourceOnNonMatchingUpdate_AndSanitizesDirectAppearanceCalls()
    {
        RunOnSta(_ =>
        {
            var view = new StealthTextView();
            var listBox = Assert.IsType<System.Windows.Controls.ListBox>(view.FindName("DialogueLinesList"));

            var entries = Enumerable.Range(1, 200)
                .Select(i => new DialogueHistoryEntry(
                    i, DateTimeOffset.UtcNow.AddSeconds(i),
                    i == 1 ? "银花" : "旁白",
                    i == 1 ? "海辺の約束" : $"普通台词 #{i}",
                    i == 1 ? "海边的约定" : $"Line #{i}",
                    false, 4, 10, null))
                .ToList();

            view.SetTranslationMode(TranslationMode.Bilingual);
            view.UpdateDialogue(entries);
            view.SetHistoryDrawerOpen(true);
            view.SetSearchQuery("银花 约定");
            Assert.Equal(1, view.RenderedRowCount);

            object? itemsSourceBefore = listBox.ItemsSource;
            Assert.NotNull(itemsSourceBefore);

            // Incoming non-matching OCR line during active search must NOT churn ItemsSource / reset scroll!
            entries.Add(new DialogueHistoryEntry(201, DateTimeOffset.UtcNow.AddSeconds(201), "路人", "全然違う台詞", "完全无关的新台词", false, 4, 10, null));
            view.UpdateDialogue(entries);
            Assert.Equal(1, view.RenderedRowCount);
            Assert.Same(itemsSourceBefore, listBox.ItemsSource);

            // Direct ApplyDisguiseAppearance call must sanitize newlines/control chars and enforce 80/60 char caps.
            view.ApplyDisguiseAppearance(
                DisguiseSkinKind.Terminal,
                12.5,
                1.35,
                "hdr\r\nline2\t" + new string('a', 100),
                "st\u0007\n" + new string('b', 80));

            Assert.Equal(80, view.EffectiveHeaderTitle.Length);
            Assert.DoesNotContain('\r', view.EffectiveHeaderTitle);
            Assert.DoesNotContain('\n', view.EffectiveHeaderTitle);
            Assert.DoesNotContain('\t', view.EffectiveHeaderTitle);
            Assert.Equal(60, view.EffectiveStatusRightText.Length);
            Assert.DoesNotContain('\u0007', view.EffectiveStatusRightText);
            Assert.DoesNotContain('\n', view.EffectiveStatusRightText);
        });
    }

    [Fact]
    public void OverlayChrome_CompactResponsiveWidth_AndExitPeek_SyncsDisguiseChanges()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-peekstyle.json");
        string profilePath = Path.Combine(_tempDir, "profiles-peekstyle.json");
        string settingsPath = Path.Combine(_tempDir, "settings-peekstyle.json");
        using var target = TestDummyHandle.Start(_tempDir, "--dialogue-script --width 800 --height 520", "M4PeekStyle");

        RunOnSta(disp =>
        {
            // 1. OverlayChromeControl compacts BtnPicker and TxtWarning cleanly at 460px width.
            var chrome = new OverlayChromeControl();
            chrome.UpdateWarning("去黄框已降级: DeniedByUser");
            var hostWin = new System.Windows.Window
            {
                Width = 460,
                Height = 48,
                WindowStyle = System.Windows.WindowStyle.None,
                ShowInTaskbar = false,
                Content = chrome,
            };
            hostWin.Show();
            PumpDispatcher(disp, 60);
            var btnPicker = Assert.IsType<System.Windows.Controls.Button>(chrome.FindName("BtnPicker"));
            var txtWarning = Assert.IsType<System.Windows.Controls.TextBlock>(chrome.FindName("TxtWarning"));
            Assert.Equal(System.Windows.Visibility.Collapsed, btnPicker.Visibility);
            Assert.Equal("⚠", txtWarning.Text);
            hostWin.Close();

            // 2. Updating disguise typography/title while Peeking is reflected immediately upon ExitPeek.
            using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 420);
            using var coordinator = new AppLifecycleCoordinator(
                journalPath,
                new WasapiProcessAudioController(),
                ShellTaskbarTabController.Instance,
                profilePath,
                settingsPath);
            var cand = new CandidateWindowInfo(
                target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "M4PeekStyle", target.ClassName,
                TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

            Assert.True(coordinator.Attach(cand, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);
            coordinator.ApplyDualRoi(new NormalizedRect(0.06, 0.74, 0.88, 0.20), null, switchToCroppedStrip: false);
            Assert.True(coordinator.TrySwitchViewMode(OverlayViewMode.TextDisguise));
            Assert.True(coordinator.TogglePeekVisual());
            Assert.True(coordinator.IsPeekingVisual);

            coordinator.UpdateActiveProfile(p => p with
            {
                DisguiseFontSize = 17.0,
                CustomDisguiseHeaderTitle = "cargo watch -x test",
            });

            // Exit Peek -> StealthTextView immediately reflects updated appearance!
            Assert.True(coordinator.TogglePeekVisual());
            Assert.False(coordinator.IsPeekingVisual);
            Assert.Equal(17.0, host.DisguiseView.EffectiveFontSize);
            Assert.Equal("cargo watch -x test", host.DisguiseView.EffectiveHeaderTitle);

            Assert.True(coordinator.DetachAndRestore().JournalDeleted);
        });
    }
}
