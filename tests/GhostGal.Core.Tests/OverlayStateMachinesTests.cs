using GhostGal.Core.Geometry;
using GhostGal.Core.Overlay;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class OverlayStateMachinesTests
{
    [Fact]
    public void DodgeAnimator_LerpsSmoothlyAndDeduplicatesUnchangedBytes()
    {
        var animator = new DodgeAnimator(normalAlpha: 235, dodgedAlpha: 26, lerpFactor: 0.35);
        Assert.Equal(235, animator.CurrentAlpha);

        var seen = new List<byte>();
        for (int i = 0; i < 40; i++)
        {
            byte? next = animator.Step(shouldDodge: true);
            if (next.HasValue) seen.Add(next.Value);
        }

        Assert.NotEmpty(seen);
        Assert.Equal(26, animator.CurrentAlpha);
        // Once settled at target alpha, Step must return null (byte-level dedup).
        Assert.Null(animator.Step(shouldDodge: true));

        // Returning to normal alpha.
        for (int i = 0; i < 40; i++)
        {
            animator.Step(shouldDodge: false);
        }

        Assert.Equal(235, animator.CurrentAlpha);
        Assert.Null(animator.Step(shouldDodge: false));
    }

    [Fact]
    public void CursorDodgePolicy_SuppressesDodge_WhenUnlockedHiddenOrFpsClipRectAtMost8Px()
    {
        var overlay = new PixelRect(200, 200, 840, 560);
        var inside = new PixelPoint(400, 350);
        var farAway = new PixelPoint(1500, 900);

        // Unlocked => never dodges so user can interact/drag.
        Assert.False(CursorDodgePolicy.ShouldDodgeCursor(inside, overlay, marginPx: 16, clickThroughEnabled: false, cursorVisible: true, clipCursorRect: null));

        // Locked + visible + inside => dodges.
        Assert.True(CursorDodgePolicy.ShouldDodgeCursor(inside, overlay, marginPx: 16, clickThroughEnabled: true, cursorVisible: true, clipCursorRect: new PixelRect(0, 0, 1920, 1080)));
        Assert.False(CursorDodgePolicy.ShouldDodgeCursor(farAway, overlay, marginPx: 16, clickThroughEnabled: true, cursorVisible: true, clipCursorRect: null));

        // Hidden cursor => suppressed.
        Assert.False(CursorDodgePolicy.ShouldDodgeCursor(inside, overlay, marginPx: 16, clickThroughEnabled: true, cursorVisible: false, clipCursorRect: null));

        // FPS mouselook ClipCursor <= 8x8 => suppressed!
        Assert.False(CursorDodgePolicy.ShouldDodgeCursor(inside, overlay, marginPx: 16, clickThroughEnabled: true, cursorVisible: true, clipCursorRect: new PixelRect(960, 540, 961, 541)));
        Assert.False(CursorDodgePolicy.ShouldDodgeCursor(inside, overlay, marginPx: 16, clickThroughEnabled: true, cursorVisible: true, clipCursorRect: new PixelRect(960, 540, 968, 548)));
    }

    [Fact]
    public void TopmostGuard_IgnoresTransientClasses_Schedules450msRecheck_AndBacksOffAfterThreeOcclusions()
    {
        var guard = new TopmostGuard();
        Assert.True(TopmostGuard.IsIgnoredTransientClass("#32768"));
        Assert.True(TopmostGuard.IsIgnoredTransientClass("Shell_TrayWnd"));
        Assert.True(TopmostGuard.IsIgnoredTransientClass("IME"));
        Assert.False(TopmostGuard.IsIgnoredTransientClass("UnityWndClass"));

        // Transient foreground change -> DoNothing.
        var dTransient = guard.OnForegroundChanged(fgHwnd: 0x100, fgClass: "Shell_TrayWnd", selfHwnd: 0x999, nowMs: 1000);
        Assert.False(dTransient.ShouldAssertTopmost);

        // Real foreground change -> immediate AssertTopmost + scheduled 450ms recheck.
        var dReal = guard.OnForegroundChanged(fgHwnd: 0x200, fgClass: "RiotWindowClass", selfHwnd: 0x999, nowMs: 1000);
        Assert.True(dReal.ShouldAssertTopmost);
        Assert.Equal(450, dReal.NextCheckDelayMs);

        // 450ms recheck fires once.
        var dRecheck = guard.OnTick(isOccluded: false, nowMs: 1450);
        Assert.True(dRecheck.ShouldAssertTopmost);
        Assert.Equal(750, dRecheck.NextCheckDelayMs);

        // 3 consecutive occluded heartbeats -> backs off to 2500ms + surfaces warning.
        var o1 = guard.OnTick(isOccluded: true, nowMs: 2200);
        Assert.True(o1.ShouldAssertTopmost);
        Assert.False(o1.IsBackedOff);

        var o2 = guard.OnTick(isOccluded: true, nowMs: 2950);
        Assert.True(o2.ShouldAssertTopmost);
        Assert.False(o2.IsBackedOff);

        var o3 = guard.OnTick(isOccluded: true, nowMs: 3700);
        Assert.True(o3.IsBackedOff);
        Assert.Equal(2500, o3.NextCheckDelayMs);
    }

    [Fact]
    public void OverlaySessionState_SupportsIdempotentBossActionsAndFocusSeqOrdering()
    {
        var state = new OverlaySessionState();
        Assert.Equal(OverlayRunState.Detached, state.RunState);
        Assert.Equal(StowStrategy.ZBottomAndHideTaskbar, state.CurrentStowStrategy);

        state.MarkAttached(0x1234, StowStrategy.ZBottomAndHideTaskbar);
        Assert.Equal(OverlayRunState.AttachedActive, state.RunState);

        // Idempotent EnterBossHidden.
        Assert.True(state.TryEnterBossHidden());
        Assert.False(state.TryEnterBossHidden());
        Assert.Equal(OverlayRunState.BossHidden, state.RunState);

        // Idempotent ExitBossHidden.
        Assert.True(state.TryExitBossHidden());
        Assert.False(state.TryExitBossHidden());
        Assert.Equal(OverlayRunState.AttachedActive, state.RunState);

        // FocusSeq rejects stale out-of-order focus callbacks.
        long seq1 = state.BeginFocusOperation();
        long seq2 = state.BeginFocusOperation();
        Assert.False(state.IsLatestFocusSeq(seq1));
        Assert.True(state.IsLatestFocusSeq(seq2));
    }

    [Fact]
    public void ProcessIntegrityPolicy_DetectsHighIntegrityUipiElevation()
    {
        const uint MediumIl = 0x2000;
        const uint HighIl = 0x3000;
        const uint SystemIl = 0x4000;

        Assert.True(ProcessIntegrityPolicy.IsHigherIntegrity(HighIl, MediumIl));
        Assert.True(ProcessIntegrityPolicy.IsHigherIntegrity(SystemIl, HighIl));
        Assert.False(ProcessIntegrityPolicy.IsHigherIntegrity(MediumIl, MediumIl));
        Assert.False(ProcessIntegrityPolicy.IsHigherIntegrity(HighIl, HighIl));
        Assert.False(ProcessIntegrityPolicy.IsHigherIntegrity(MediumIl, HighIl));
    }

    [Fact]
    public void WarningAggregator_PreservesMultipleActiveWarningsAndClearsIndividualKeys()
    {
        var agg = new WarningAggregator();
        Assert.Null(agg.FormatCombined());

        agg.Set("hotkey", "热键冲突: BossKey");
        agg.Set("wda", "防录屏失败");
        string? combined = agg.FormatCombined();
        Assert.NotNull(combined);
        Assert.Contains("热键冲突", combined!);
        Assert.Contains("防录屏失败", combined!);

        agg.Set("topmost", "置顶遮挡");
        agg.Clear("topmost");
        string? afterClear = agg.FormatCombined();
        Assert.NotNull(afterClear);
        Assert.Contains("热键冲突", afterClear!);
        Assert.DoesNotContain("置顶遮挡", afterClear!);
    }
}
