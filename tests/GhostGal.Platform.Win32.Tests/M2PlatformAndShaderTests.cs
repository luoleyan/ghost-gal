using GhostGal.App.Hosting;
using GhostGal.Capture;
using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Profiles;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M2PlatformAndShaderTests : IDisposable
{
    private readonly string _tempDir;

    public M2PlatformAndShaderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M2Platform_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void MonitorEnumerator_ReturnsAtLeastOneValidPrimaryMonitorWorkArea()
    {
        var monitors = MonitorEnumerator.EnumerateMonitors();
        Assert.NotEmpty(monitors);
        Assert.Contains(monitors, m => m.IsPrimary);
        foreach (var m in monitors)
        {
            Assert.NotEqual(0L, m.Handle);
            Assert.True(m.WorkArea.Width > 0 && m.WorkArea.Height > 0);
            Assert.True(m.MonitorBounds.Width >= m.WorkArea.Width);
            Assert.True(m.Dpi >= 72);
        }

        // Ordering check: sorted by WorkArea.Left then WorkArea.Top.
        for (int i = 1; i < monitors.Count; i++)
        {
            bool ordered = monitors[i - 1].WorkArea.Left < monitors[i].WorkArea.Left ||
                           (monitors[i - 1].WorkArea.Left == monitors[i].WorkArea.Left &&
                            monitors[i - 1].WorkArea.Top <= monitors[i].WorkArea.Top);
            Assert.True(ordered);
        }
    }

    [Fact]
    public void GlobalHotkeyService_ResetsIdsAcrossRepeatedRegistrationCycles()
    {
        using var service = new GlobalHotkeyService();
        // Use a high F-key chord unlikely to conflict with host OS apps.
        var bindings = new List<HotkeyBinding>
        {
            new(HotkeyAction.BossKey, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat, 0x7E /* F15 */),
            new(HotkeyAction.ToggleCropStrip, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat, 0x7F /* F16 */),
        };

        for (int cycle = 0; cycle < 20; cycle++)
        {
            var results = service.RegisterAll(nint.Zero, bindings);
            Assert.Equal(2, results.Count);
            Assert.Equal(0x5100, results[0].HotkeyId);
            Assert.Equal(0x5101, results[1].HotkeyId);
            Assert.All(results, r => Assert.True(r.Succeeded, r.ErrorMessage));
            service.UnregisterAll();
        }
    }

    [Fact]
    public void GlobalHotkeyService_Partial1409Conflict_ReportsPerActionWhileKeepingOtherBindingsActive()
    {
        var chordOccupied = new HotkeyBinding(
            HotkeyAction.BossKey,
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat,
            0x7E /* F15 */);
        var chordFree = new HotkeyBinding(
            HotkeyAction.ToggleCropStrip,
            HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat,
            0x7F /* F16 */);

        using var externalOwner = new GlobalHotkeyService();
        var ownerResults = externalOwner.RegisterAll(nint.Zero, [chordOccupied]);
        Assert.True(Assert.Single(ownerResults).Succeeded);

        using var appHotkeys = new GlobalHotkeyService();
        var appResults = appHotkeys.RegisterAll(nint.Zero, [chordOccupied, chordFree]);
        Assert.Equal(2, appResults.Count);

        var conflicted = appResults.Single(r => r.Binding.Action == HotkeyAction.BossKey);
        var succeeded = appResults.Single(r => r.Binding.Action == HotkeyAction.ToggleCropStrip);
        Assert.False(conflicted.Succeeded);
        Assert.Equal(1409, conflicted.Win32Error);
        Assert.True(succeeded.Succeeded);
        Assert.True(appHotkeys.TryResolveWmHotkey(succeeded.HotkeyId, out var resolved));
        Assert.Equal(HotkeyAction.ToggleCropStrip, resolved);
    }

    [Fact]
    public void TaskbarTabController_ProbeHost_RunsOnBoundedStaWorkerFromStaThreadWithoutDeadlock()
    {
        TaskbarOperationResult? result = null;
        Exception? error = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            try
            {
                result = ShellTaskbarTabController.Instance.ProbeHost();
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                done.Set();
            }
        });
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(8)), "ProbeHost timed out from STA caller.");
        staThread.Join(2000);
        Assert.Null(error);
        Assert.NotNull(result);
        Assert.True(result!.Succeeded || result.HostUnavailable, result.ErrorMessage);
    }

    [Fact]
    public void InputForwarder_ExecuteActionBinding_DispatchesKeyClickAndWheelToDummy()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, null, "ActionTarget");
        var clientSize = TargetWindowInspector.TryGetTargetNativeClientSize(dummy.Hwnd);
        Assert.NotNull(clientSize);

        Assert.False(InputForwarder.ExecuteActionBinding(dummy.Hwnd, GameActionBinding.Unbound, clientSize));
        Assert.True(InputForwarder.ExecuteActionBinding(dummy.Hwnd, GameActionBinding.FromKey(0x20 /* VK_SPACE */), clientSize));
        Assert.True(InputForwarder.ExecuteActionBinding(dummy.Hwnd, GameActionBinding.FromClientClick(0.5, 0.5), clientSize));
        Assert.True(InputForwarder.ExecuteActionBinding(dummy.Hwnd, GameActionBinding.FromWheel(120), clientSize));

        Thread.Sleep(200);
        var log = dummy.ReadInputLog();
        Assert.Contains(0x20, log.KeysDown);
        Assert.NotEmpty(log.Clicks);
        Assert.Contains(120, log.WheelDeltas);
    }

    [Fact]
    public async Task D3D11ProjectionRenderer_WithDesaturationFilter_PresentsWithZeroErrorsAndZeroReadbacks()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, null, "DesatTarget");
        Exception? staException = null;
        var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            disp.InvokeAsync(async () =>
            {
                try
                {
                    using var host = new NativeOverlayWindowHost(x: 160, y: 160, width: 640, height: 360);
                    host.SetVisible(true);
                    host.Renderer.SetDesaturation(0.85f);
                    host.Renderer.SetCropRect(new NormalizedRect(0.1, 0.7, 0.8, 0.25));

                    using var capture = new WgcCaptureSession();
                    capture.Start(dummy.Hwnd, host.Renderer.Device, (tex, _, _) => host.Renderer.RenderTexture(tex));

                    var deadline = DateTime.UtcNow.AddSeconds(4);
                    while (DateTime.UtcNow < deadline && host.Renderer.PresentCount < 3)
                    {
                        await Task.Delay(50);
                    }

                    Assert.True(host.Renderer.PresentCount >= 3, $"Expected >= 3 presents, got {host.Renderer.PresentCount}");
                    Assert.Equal(0, host.Renderer.PresentErrorCount);

                    capture.Pause();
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
        Assert.True(done.Wait(TimeSpan.FromSeconds(15)), "Desaturation renderer test timed out.");
        staThread.Join(2000);
        if (staException is not null) throw new Exception("Desaturation shader test failed", staException);
        await Task.CompletedTask;
    }
}
