using GhostGal.SpikeCommon.Geometry;
using Xunit;

namespace GhostGal.SpikeWin32.Tests;

[Collection("Win32Interactive")]
public sealed class SpikeInputForwarderTests : IDisposable
{
    private readonly string _tempDir;

    public SpikeInputForwarderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_InputTests_" + Guid.NewGuid().ToString("N"));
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
    public void PostMessage_DeliversExactClientClickKeyAndWheel_WithoutStealingForeground()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        using var foregroundDummy = DummyProcessHandle.Start(_tempDir, null, "FgHolder");

        // Ensure foregroundDummy is foreground (if desktop allows) and record actual foreground.
        TargetWindowInspector.TrySetForeground(foregroundDummy.Hwnd);
        Thread.Sleep(100);
        long fgBefore = TargetWindowInspector.GetForegroundWindowHandle();

        var clickPt = new PixelPoint(145, 92);
        Assert.True(SpikeInputForwarder.SendPostMessageClick(dummy.Hwnd, clickPt));
        Assert.True(SpikeInputForwarder.SendPostMessageKey(dummy.Hwnd, 0x0D)); // VK_RETURN
        Assert.True(SpikeInputForwarder.SendPostMessageWheel(dummy.Hwnd, clickPt, 120));

        Thread.Sleep(250);
        long fgAfter = TargetWindowInspector.GetForegroundWindowHandle();
        Assert.Equal(fgBefore, fgAfter);

        var log = dummy.ReadInputLog();
        Assert.Contains(log.Clicks, c => c.X == 145 && c.Y == 92);
        Assert.Contains(0x0D, log.KeysDown);
        Assert.Contains(120, log.WheelDeltas);
    }

    [Fact]
    public void ExperimentalTier2Key_WhenActivationFails_SendsZeroKeys()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);

        var result = SpikeInputForwarder.SendExperimentalTier2Key(
            dummy.Hwnd,
            0x0D,
            activateOverride: _ => false);

        Assert.False(result.Succeeded);
        Assert.False(result.ActivationVerified);
        Assert.Equal(0, result.KeysSent);

        Thread.Sleep(150);
        var log = dummy.ReadInputLog();
        Assert.Empty(log.KeysDown);
    }

    [Fact]
    public void ExperimentalTier2Key_WhenActivateReturnsTrueButWindowIsNotForeground_SendsZeroKeys()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir, null, "Tier2Target");
        using var fgHolder = DummyProcessHandle.Start(_tempDir, null, "Tier2FgHolder");

        TargetWindowInspector.TrySetForeground(fgHolder.Hwnd);
        Thread.Sleep(120);
        Assert.NotEqual(dummy.Hwnd, TargetWindowInspector.GetForegroundWindowHandle());

        // Even if activateOverride returns true, live GetForegroundWindow() != dummy.Hwnd MUST abort with 0 keys!
        var result = SpikeInputForwarder.SendExperimentalTier2Key(
            dummy.Hwnd,
            0x87, // VK_F24 (harmless unassigned key if bug reproduces during RED)
            activateOverride: _ => true);

        Assert.False(result.Succeeded);
        Assert.False(result.ActivationVerified);
        Assert.Equal(0, result.KeysSent);

        Thread.Sleep(150);
        var log = dummy.ReadInputLog();
        Assert.Empty(log.KeysDown);
    }
}
