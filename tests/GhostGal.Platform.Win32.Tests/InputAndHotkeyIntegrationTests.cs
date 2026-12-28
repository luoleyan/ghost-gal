using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class InputAndHotkeyIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public InputAndHotkeyIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M1Input_" + Guid.NewGuid().ToString("N"));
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
    public void Tier1PostMessage_DeliversExactClickKeyWheel_WithoutStealingForeground()
    {
        using var target = TestDummyHandle.Start(_tempDir, null, "InputTarget");
        using var fgHolder = TestDummyHandle.Start(_tempDir, null, "FgHolder");

        TargetWindowInspector.TrySetForeground(fgHolder.Hwnd);
        Thread.Sleep(100);
        long fgBefore = TargetWindowInspector.GetForegroundWindowHandle();

        var pt = new PixelPoint(145, 92);
        Assert.True(InputForwarder.SendPostMessageClick(target.Hwnd, pt));
        Assert.True(InputForwarder.SendPostMessageKey(target.Hwnd, 0x0D));
        Assert.True(InputForwarder.SendPostMessageWheel(target.Hwnd, pt, 120));

        Thread.Sleep(250);
        Assert.Equal(fgBefore, TargetWindowInspector.GetForegroundWindowHandle());

        var log = target.ReadInputLog();
        Assert.Contains(log.Clicks, c => c.X == 145 && c.Y == 92);
        Assert.Contains(0x0D, log.KeysDown);
        Assert.Contains(120, log.WheelDeltas);
    }

    [Fact]
    public void GlobalHotkeyService_RegistersDispatchesAndReportsConflictNonFatally()
    {
        // Use obscure Ctrl+Alt+Shift+F22 (0x85) so we never clash with desktop hotkeys.
        var binding = new HotkeyBinding(HotkeyAction.BossKey, HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.NoRepeat, 0x85);

        using var svc1 = new GlobalHotkeyService();
        var res1 = svc1.RegisterAll(nint.Zero, [binding]);
        Assert.Single(res1);
        Assert.True(res1[0].Succeeded);
        Assert.True(svc1.TryResolveWmHotkey(res1[0].HotkeyId, out var resolvedAction));
        Assert.Equal(HotkeyAction.BossKey, resolvedAction);

        // Registering the exact same chord in a second service must report conflict cleanly without throwing.
        using var svc2 = new GlobalHotkeyService();
        var res2 = svc2.RegisterAll(nint.Zero, [binding]);
        Assert.Single(res2);
        Assert.False(res2[0].Succeeded);
        Assert.NotNull(res2[0].ErrorMessage);
    }
}
