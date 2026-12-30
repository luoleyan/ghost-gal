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
}
