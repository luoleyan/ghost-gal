using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Recovery;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class RecoveryStateMachineTests
{
    private static TargetIdentityFingerprint SampleIdentity() => new(
        Pid: 4242,
        ProcessStartTimeUtc: new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero),
        NormalizedExePath: @"C:\Games\SampleGal\game.exe",
        Hwnd: 0x00123456,
        WindowClassName: "SampleGalWnd");

    private static OriginalWindowSnapshot SampleSnapshot() => new(
        NormalRect: new PixelRect(100, 100, 1380, 820),
        ShowCmd: 1,
        WasVisible: true,
        WasMinimized: false,
        OriginalExStyle: 0x00040100,
        WasTopmost: false,
        HadTaskbarTab: true,
        WasAudioMuted: false,
        OriginalAudioVolume: 0.8f);

    private static RecoveryJournal CreateJournal(params (MutationKey Key, MutationStage Stage)[] pairs)
    {
        var stages = new Dictionary<MutationKey, MutationStage>();
        foreach (var (k, v) in pairs)
        {
            stages[k] = v;
        }

        return new RecoveryJournal(
            SchemaVersion: 1,
            Identity: SampleIdentity(),
            OriginalSnapshot: SampleSnapshot(),
            Stages: stages,
            UpdatedAtUtc: DateTimeOffset.UtcNow);
    }

    [Fact]
    public void IntentAndRestoreUncertainStages_AreIncludedInKeysRequiringRestore()
    {
        var journal = CreateJournal(
            (MutationKey.TaskbarTab, MutationStage.Applied),
            (MutationKey.AltTabExStyle, MutationStage.DegradedNoEffect),
            (MutationKey.WindowBounds, MutationStage.Intent),
            (MutationKey.BossKeyVisibility, MutationStage.RestoreUncertain),
            (MutationKey.AudioMute, MutationStage.Restored));

        var keys = RecoveryStateMachine.GetKeysRequiringRestore(journal);

        Assert.Contains(MutationKey.TaskbarTab, keys);
        Assert.Contains(MutationKey.WindowBounds, keys);
        Assert.Contains(MutationKey.BossKeyVisibility, keys);
        Assert.DoesNotContain(MutationKey.AltTabExStyle, keys);
        Assert.DoesNotContain(MutationKey.AudioMute, keys);
    }

    [Theory]
    [InlineData(MutationStage.Intent)]
    [InlineData(MutationStage.Applied)]
    [InlineData(MutationStage.RestoreUncertain)]
    public void CanDeleteJournal_ReturnsFalse_WhenAnyKeyIsUnresolved(MutationStage blockingStage)
    {
        var journal = CreateJournal(
            (MutationKey.TaskbarTab, MutationStage.Restored),
            (MutationKey.WindowBounds, blockingStage));

        Assert.False(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.IdentityMatched));
    }

    [Fact]
    public void CanDeleteJournal_ReturnsTrue_WhenAllKeysAreSafeTerminals()
    {
        var journal = CreateJournal(
            (MutationKey.TaskbarTab, MutationStage.Restored),
            (MutationKey.AltTabExStyle, MutationStage.DegradedNoEffect),
            (MutationKey.WindowBounds, MutationStage.Restored),
            (MutationKey.BossKeyVisibility, MutationStage.NotApplicable),
            (MutationKey.AudioMute, MutationStage.None));

        Assert.True(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.IdentityMatched));
    }

    [Fact]
    public void CanDeleteJournal_ReturnsTrue_WhenTargetProcessConfirmedExited()
    {
        var journal = CreateJournal((MutationKey.WindowBounds, MutationStage.Applied));

        Assert.True(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.TargetProcessConfirmedExited));
    }

    [Theory]
    [InlineData(IdentityVerificationStatus.ProcessAliveHwndMismatch)]
    [InlineData(IdentityVerificationStatus.IdentityUnverifiable)]
    public void CanDeleteJournal_ReturnsFalse_WhenProcessAliveMismatchOrIdentityUnverifiable(IdentityVerificationStatus status)
    {
        var journal = CreateJournal((MutationKey.WindowBounds, MutationStage.Applied));

        Assert.False(RecoveryStateMachine.CanDeleteJournal(journal, status));
    }

    [Fact]
    public void EvaluateIdentity_DistinguishesAllFourStatuses()
    {
        var expected = SampleIdentity();

        // Exact match (case-insensitive Windows exe path).
        var liveSame = expected with { NormalizedExePath = @"c:\games\samplegal\GAME.EXE" };
        Assert.Equal(
            IdentityVerificationStatus.IdentityMatched,
            RecoveryStateMachine.EvaluateIdentity(expected, processExists: true, processUnreadable: false, liveProcessStartTimeUtc: liveSame.ProcessStartTimeUtc, liveNormalizedExePath: liveSame.NormalizedExePath, hwndValidForPid: true, liveClassName: liveSame.WindowClassName));

        // Process exited.
        Assert.Equal(
            IdentityVerificationStatus.TargetProcessConfirmedExited,
            RecoveryStateMachine.EvaluateIdentity(expected, processExists: false, processUnreadable: false, liveProcessStartTimeUtc: null, liveNormalizedExePath: null, hwndValidForPid: false, liveClassName: null));

        // PID reused by a different process (different start time / exe path) => original target confirmed exited.
        Assert.Equal(
            IdentityVerificationStatus.TargetProcessConfirmedExited,
            RecoveryStateMachine.EvaluateIdentity(expected, processExists: true, processUnreadable: false, liveProcessStartTimeUtc: expected.ProcessStartTimeUtc.AddMinutes(5), liveNormalizedExePath: @"C:\Windows\notepad.exe", hwndValidForPid: false, liveClassName: "Notepad"));

        // Same process still alive, but HWND was recreated or class changed => ProcessAliveHwndMismatch.
        Assert.Equal(
            IdentityVerificationStatus.ProcessAliveHwndMismatch,
            RecoveryStateMachine.EvaluateIdentity(expected, processExists: true, processUnreadable: false, liveProcessStartTimeUtc: expected.ProcessStartTimeUtc, liveNormalizedExePath: expected.NormalizedExePath, hwndValidForPid: false, liveClassName: null));

        // Process exists but cannot read start time / path due to elevation or ACL => IdentityUnverifiable.
        Assert.Equal(
            IdentityVerificationStatus.IdentityUnverifiable,
            RecoveryStateMachine.EvaluateIdentity(expected, processExists: true, processUnreadable: true, liveProcessStartTimeUtc: null, liveNormalizedExePath: null, hwndValidForPid: true, liveClassName: expected.WindowClassName));
    }

    [Fact]
    public void UnbossAudioRestore_OnlyUnmutesWhenMutedByBossKeyAndStillMuted()
    {
        var mutedByBoss = new PreBossState(true, true, false, TargetWasMuted: false, HidTargetWindowByBossKey: true, MutedByBossKey: true);
        Assert.True(RecoveryStateMachine.ComputeUnbossAudioRestore(mutedByBoss, currentlyMuted: true));
        Assert.False(RecoveryStateMachine.ComputeUnbossAudioRestore(mutedByBoss, currentlyMuted: false));

        var originallyMuted = new PreBossState(true, true, false, TargetWasMuted: true, HidTargetWindowByBossKey: true, MutedByBossKey: false);
        Assert.False(RecoveryStateMachine.ComputeUnbossAudioRestore(originallyMuted, currentlyMuted: true));
    }

    [Fact]
    public void UnbossWindowRestore_RespectsOriginalVisibilityAndManualMidBossSurface()
    {
        var hidByBoss = new PreBossState(true, TargetWasVisible: true, TargetWasMinimized: false, TargetWasMuted: false, HidTargetWindowByBossKey: true, MutedByBossKey: true);
        Assert.True(RecoveryStateMachine.ComputeUnbossWindowRestore(hidByBoss, currentlyHiddenOrMinimized: true));
        Assert.False(RecoveryStateMachine.ComputeUnbossWindowRestore(hidByBoss, currentlyHiddenOrMinimized: false));

        var originallyHidden = new PreBossState(true, TargetWasVisible: false, TargetWasMinimized: true, TargetWasMuted: false, HidTargetWindowByBossKey: false, MutedByBossKey: true);
        Assert.False(RecoveryStateMachine.ComputeUnbossWindowRestore(originallyHidden, currentlyHiddenOrMinimized: true));
    }
}
