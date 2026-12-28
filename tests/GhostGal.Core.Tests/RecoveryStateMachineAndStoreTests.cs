using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class RecoveryStateMachineAndStoreTests : IDisposable
{
    private readonly string _tempDir;

    public RecoveryStateMachineAndStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_CoreRecTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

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
        var stages = pairs.ToDictionary(p => p.Key, p => p.Stage);
        return new RecoveryJournal(1, SampleIdentity(), SampleSnapshot(), stages, DateTimeOffset.UtcNow);
    }

    [Fact]
    public void DefaultStowStrategy_IsZBottomAndHideTaskbar()
    {
        Assert.Equal(StowStrategy.ZBottomAndHideTaskbar, RecoveryDefaults.DefaultStowStrategy);
    }

    [Fact]
    public void EvaluateIdentity_DistinguishesAllFourStatuses()
    {
        var expected = SampleIdentity();

        Assert.Equal(IdentityVerificationStatus.IdentityMatched,
            RecoveryStateMachine.EvaluateIdentity(expected, true, false, expected.ProcessStartTimeUtc, @"c:\games\samplegal\GAME.EXE", true, expected.WindowClassName));

        Assert.Equal(IdentityVerificationStatus.TargetProcessConfirmedExited,
            RecoveryStateMachine.EvaluateIdentity(expected, false, false, null, null, false, null));

        Assert.Equal(IdentityVerificationStatus.TargetProcessConfirmedExited,
            RecoveryStateMachine.EvaluateIdentity(expected, true, false, expected.ProcessStartTimeUtc.AddMinutes(3), @"C:\Windows\notepad.exe", false, "Notepad"));

        Assert.Equal(IdentityVerificationStatus.ProcessAliveHwndMismatch,
            RecoveryStateMachine.EvaluateIdentity(expected, true, false, expected.ProcessStartTimeUtc, expected.NormalizedExePath, false, null));

        Assert.Equal(IdentityVerificationStatus.IdentityUnverifiable,
            RecoveryStateMachine.EvaluateIdentity(expected, true, true, null, null, true, expected.WindowClassName));
    }

    [Theory]
    [InlineData(MutationStage.Intent)]
    [InlineData(MutationStage.Applied)]
    [InlineData(MutationStage.RestoreUncertain)]
    public void CanDeleteJournal_ReturnsFalse_WhenAnyKeyIsUnresolved(MutationStage stage)
    {
        var journal = CreateJournal((MutationKey.TaskbarTab, MutationStage.Restored), (MutationKey.WindowBounds, stage));
        Assert.False(RecoveryStateMachine.CanDeleteJournal(journal, IdentityVerificationStatus.IdentityMatched));
    }

    [Theory]
    [InlineData(IdentityVerificationStatus.ProcessAliveHwndMismatch)]
    [InlineData(IdentityVerificationStatus.IdentityUnverifiable)]
    public void CanDeleteJournal_ReturnsFalse_WhenIdentityNotConfirmed(IdentityVerificationStatus status)
    {
        var journal = CreateJournal((MutationKey.WindowBounds, MutationStage.Applied));
        Assert.False(RecoveryStateMachine.CanDeleteJournal(journal, status));
    }

    [Fact]
    public void EnsureNoUnresolvedJournal_WhenJsonCorruptOrIncomplete_ThrowsInvalidOperationExceptionFailClosed()
    {
        string path = Path.Combine(_tempDir, "active-session.json");
        File.WriteAllText(path, "{ corrupt-json");
        Assert.Throws<InvalidOperationException>(() => RecoveryJournalStore.EnsureNoUnresolvedJournal(path));

        // Valid JSON object missing required fields (Identity / OriginalSnapshot / Stages) must also fail closed, never NRE!
        File.WriteAllText(path, "{}");
        Assert.Throws<InvalidOperationException>(() => RecoveryJournalStore.EnsureNoUnresolvedJournal(path));
    }

    [Fact]
    public void WriteAtomic_AndTryDeleteIfSafe_RespectUnresolvedAndSafeTerminals()
    {
        string path = Path.Combine(_tempDir, "active-session.json");
        var active = CreateJournal((MutationKey.WindowBounds, MutationStage.Applied));
        RecoveryJournalStore.WriteAtomic(path, active);

        Assert.True(File.Exists(path));
        Assert.False(File.Exists(path + ".tmp"));
        Assert.Throws<InvalidOperationException>(() => RecoveryJournalStore.EnsureNoUnresolvedJournal(path));
        Assert.False(RecoveryJournalStore.TryDeleteIfSafe(path, active, IdentityVerificationStatus.ProcessAliveHwndMismatch));

        var done = CreateJournal((MutationKey.WindowBounds, MutationStage.Restored), (MutationKey.AltTabExStyle, MutationStage.DegradedNoEffect));
        Assert.True(RecoveryJournalStore.TryDeleteIfSafe(path, done, IdentityVerificationStatus.IdentityMatched));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void UnbossRules_RespectPreMutedPreHiddenAndManualMidBossSurface()
    {
        var mutedByBoss = new PreBossState(true, true, false, false, true, true);
        Assert.True(RecoveryStateMachine.ComputeUnbossAudioRestore(mutedByBoss, currentlyMuted: true));
        Assert.False(RecoveryStateMachine.ComputeUnbossAudioRestore(mutedByBoss, currentlyMuted: false));
        Assert.True(RecoveryStateMachine.ComputeUnbossWindowRestore(mutedByBoss, currentlyHiddenOrMinimized: true));
        Assert.False(RecoveryStateMachine.ComputeUnbossWindowRestore(mutedByBoss, currentlyHiddenOrMinimized: false));

        var originallyMutedHidden = new PreBossState(true, false, true, true, false, false);
        Assert.False(RecoveryStateMachine.ComputeUnbossAudioRestore(originallyMutedHidden, currentlyMuted: true));
        Assert.False(RecoveryStateMachine.ComputeUnbossWindowRestore(originallyMutedHidden, currentlyHiddenOrMinimized: true));
    }
}
