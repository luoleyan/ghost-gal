using System.Runtime.InteropServices;
using GhostGal.App.Hosting;
using GhostGal.App.Services;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Core.Overlay;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class AppHostIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public AppHostIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M1AppHost_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public nuint dwExtraInfo;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint nInputs, ref INPUT pInputs, int cbSize);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int cx, int cy, uint flags);

    private static void SendRealDesktopMouseClick(int screenX, int screenY)
    {
        int smX = Math.Max(1, GetSystemMetrics(0) - 1);
        int smY = Math.Max(1, GetSystemMetrics(1) - 1);
        int absX = (int)Math.Round(screenX * 65535.0 / smX);
        int absY = (int)Math.Round(screenY * 65535.0 / smY);
        int sz = Marshal.SizeOf<INPUT>();

        var move = new INPUT { type = 0, mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = 0x0001 | 0x8000 } };
        var down = new INPUT { type = 0, mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = 0x0002 | 0x8000 } };
        var up = new INPUT { type = 0, mi = new MOUSEINPUT { dx = absX, dy = absY, dwFlags = 0x0004 | 0x8000 } };

        SendInput(1, ref move, sz);
        Thread.Sleep(20);
        SendInput(1, ref down, sz);
        Thread.Sleep(20);
        SendInput(1, ref up, sz);
    }

    [Fact]
    public async Task NativeOverlayHostAndLifecycleCoordinator_AttachBossKeyClickThroughAndTargetClosedWorkEndToEnd()
    {
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        using var target = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "AppTarget");
        using var underlying = TestDummyHandle.Start(_tempDir, "--x 100 --y 100 --width 800 --height 580", "Underlying");

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 180, y: 180, width: 640, height: 420);
                    using var coordinator = new AppLifecycleCoordinator(journalPath, new WasapiProcessAudioController());

                    var candidate = new CandidateWindowInfo(
                        target.Hwnd, target.Process.Id, "GhostGal.TestDummy.exe", "Target", target.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target.Hwnd), false);

                    var attach = coordinator.Attach(candidate, StowStrategy.ZBottomAndHideTaskbar, host);
                    Assert.True(attach.Succeeded, attach.ErrorMessage);
                    Assert.Equal(OverlayRunState.AttachedActive, coordinator.SessionState.RunState);
                    Assert.True(File.Exists(journalPath));

                    await Task.Delay(500);
                    Assert.True(host.Renderer.PresentCount >= 5);
                    Assert.Equal(0, host.Renderer.PresentErrorCount);

                    // Real OS Click-Through proof into underlying dummy without focus steal.
                    coordinator.SetClickThrough(true);
                    SetWindowPos((nint)underlying.Hwnd, nint.Zero /* HWND_TOP */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
                    await Task.Delay(150);

                    var ovRc = TargetWindowInspector.TryGetWindowRect(host.TopHwnd)!.Value;
                    int cx = (ovRc.Left + ovRc.Right) / 2;
                    int cy = (ovRc.Top + ovRc.Bottom) / 2;
                    await Task.Run(() => SendRealDesktopMouseClick(cx, cy));
                    await Task.Delay(200);

                    Assert.NotEqual(host.TopHwnd, TargetWindowInspector.GetForegroundWindowHandle());
                    Assert.True(underlying.ReadInputLog().Clicks.Count >= 1, "Underlying dummy did not receive real OS click-through.");
                    coordinator.SetClickThrough(false);

                    // Boss Key Enter -> WGC paused & target hidden -> Exit -> WGC resumed.
                    Assert.True(coordinator.EnterBossHidden());
                    Assert.Equal(OverlayRunState.BossHidden, coordinator.SessionState.RunState);
                    Assert.False(TargetWindowInspector.IsWindowVisibleNative(target.Hwnd));
                    Assert.Equal(0, coordinator.CallbacksObservedAfterLastPause);

                    Assert.True(await coordinator.ExitBossHiddenAsync());
                    Assert.Equal(OverlayRunState.AttachedActive, coordinator.SessionState.RunState);
                    Assert.True(TargetWindowInspector.IsWindowVisibleNative(target.Hwnd));

                    // Unexpected target close triggers automatic clean detach & journal deletion!
                    target.Dispose();
                    var dl = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < dl && coordinator.SessionState.RunState != OverlayRunState.Detached)
                    {
                        await Task.Delay(50);
                    }

                    Assert.Equal(OverlayRunState.Detached, coordinator.SessionState.RunState);
                    Assert.False(File.Exists(journalPath));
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
        Assert.True(done.Wait(TimeSpan.FromSeconds(25)), "STA test thread timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("STA AppHost test failed", staException);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ExitBossHidden_WhenTargetDiedMidBoss_AndManualMuteJournalAndDpiChromeScaling_AllBehaveCorrectly()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-boss-dead.json");
        using var target1 = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "MuteJournalTarget");
        using var target2 = TestDummyHandle.Start(_tempDir, null, "DieMidBossTarget");

        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 180, y: 180, width: 640, height: 420);
                    var audio = new WasapiProcessAudioController();
                    using var coordinator = new AppLifecycleCoordinator(journalPath, audio);

                    // 1. Chrome bar physical height must scale with window DPI (e.g. 54px at 144 DPI / 150%).
                    uint hostDpi = TargetWindowInspector.GetWindowDpi(host.TopHwnd);
                    int expectedChromePx = GhostGal.Core.Geometry.LayoutMath.ScaleDipToPhysicalPx(36, hostDpi);
                    Assert.Equal(expectedChromePx, host.ChromeHeightPx);

                    // 2. Manual Chrome mute must be journaled & restored on Detach!
                    var cand1 = new CandidateWindowInfo(
                        target1.Hwnd, target1.Process.Id, "GhostGal.TestDummy.exe", "MuteTarget", target1.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target1.Hwnd), false);
                    Assert.True(coordinator.Attach(cand1, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);

                    // Wait briefly for Dummy audio session if audio endpoint exists.
                    var dlAudio = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < dlAudio && !audio.TryGetProcessAudioState(target1.Process.Id).SessionFound)
                    {
                        await Task.Delay(80);
                    }

                    if (audio.TryGetProcessAudioState(target1.Process.Id).SessionFound)
                    {
                        coordinator.ToggleTargetMute();
                        Assert.True(audio.TryGetProcessAudioState(target1.Process.Id).IsMuted);
                        var j = RecoveryJournalStore.TryLoad(journalPath);
                        Assert.NotNull(j);
                        Assert.Equal(MutationStage.Applied, j!.Stages[MutationKey.AudioMute]);

                        var detach1 = coordinator.DetachAndRestore();
                        Assert.True(detach1.JournalDeleted);
                        Assert.False(audio.TryGetProcessAudioState(target1.Process.Id).IsMuted);
                    }
                    else
                    {
                        Assert.True(coordinator.DetachAndRestore().JournalDeleted);
                    }

                    // 3. Target dies during BossHidden -> ExitBossHiddenAsync MUST NOT throw, must detach cleanly & delete journal!
                    var cand2 = new CandidateWindowInfo(
                        target2.Hwnd, target2.Process.Id, "GhostGal.TestDummy.exe", "DieMidBoss", target2.ClassName,
                        TestDummyHandle.ResolveDummyExecutable(), TargetWindowInspector.GetWindowDpi(target2.Hwnd), false);
                    Assert.True(coordinator.Attach(cand2, StowStrategy.ZBottomAndHideTaskbar, host).Succeeded);
                    Assert.True(coordinator.EnterBossHidden());

                    target2.Dispose();
                    await Task.Delay(150);

                    bool exited = await coordinator.ExitBossHiddenAsync();
                    Assert.False(exited);
                    Assert.Equal(OverlayRunState.Detached, coordinator.SessionState.RunState);
                    Assert.False(File.Exists(journalPath));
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
        Assert.True(done.Wait(TimeSpan.FromSeconds(25)), "STA test thread timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("STA BossDead/Mute/DPI test failed", staException);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task TargetPickerWindow_AppliesDarkLightThemesAndMicaBackdropWithoutErrors()
    {
        string journalPath = Path.Combine(_tempDir, "active-session-picker.json");
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 180, y: 180, width: 640, height: 420);
                    host.SetVisible(false);
                    using var coordinator = new AppLifecycleCoordinator(journalPath, new WasapiProcessAudioController());

                    var picker = new TargetPickerWindow(coordinator, host);
                    picker.Show();
                    await Task.Delay(120);

                    ThemeManager.Instance.SetMode(AppThemeMode.Dark);
                    await Task.Delay(80);
                    ThemeManager.Instance.SetMode(AppThemeMode.Light);
                    await Task.Delay(80);
                    ThemeManager.Instance.SetMode(AppThemeMode.System);
                    await Task.Delay(80);

                    picker.RefreshAll();
                    picker.Close();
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
        Assert.True(done.Wait(TimeSpan.FromSeconds(15)), "STA TargetPickerWindow smoke test timed out.");
        staThread.Join(3000);
        if (staException is not null) throw new Exception("TargetPickerWindow UI smoke test failed", staException);
        await Task.CompletedTask;
    }
}
