using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Recovery;
using Xunit;

namespace GhostGal.SpikeWin32.Tests;

[Collection("Win32Interactive")]
public sealed class TargetWindowStowerTests : IDisposable
{
    private readonly string _tempDir;

    public TargetWindowStowerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_StowerTests_" + Guid.NewGuid().ToString("N"));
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
    public void StowOffscreen_ThenRestoreFromJournal_RestoresOriginalRectAndDeletesJournal()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();
        var before = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(before);

        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.OffscreenAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
        Assert.True(stow.Succeeded);
        Assert.True(File.Exists(journalPath));

        var afterStow = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(afterStow);
        Assert.True(afterStow!.NormalRect.Left < -10000);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.Equal(IdentityVerificationStatus.IdentityMatched, restore.IdentityStatus);
        Assert.True(restore.JournalDeleted);
        Assert.False(File.Exists(journalPath));

        var afterRestore = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(afterRestore);
        Assert.Equal(before!.NormalRect, afterRestore!.NormalRect);
        Assert.Equal(before.WasVisible, afterRestore.WasVisible);
    }

    [Fact]
    public void Stow_WhenUnresolvedJournalAlreadyExists_RefusesToOverwrite()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var first = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.OffscreenAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
        Assert.True(first.Succeeded);

        Assert.Throws<InvalidOperationException>(() =>
            TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio));

        // Clean up.
        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.True(restore.JournalDeleted);
    }

    [Fact]
    public void Stow_WhenTargetRejectsToolWindow_MarksDegradedNoEffect_AndStillRestoresCleanly()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir, "--reject-toolwindow");
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();
        long exBefore = TargetWindowInspector.GetWindowExStyle(dummy.Hwnd);

        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.OffscreenAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
        Assert.True(stow.Succeeded);
        Assert.True(stow.AltTabDegraded);
        Assert.Equal(MutationStage.DegradedNoEffect, stow.Journal.Stages[MutationKey.AltTabExStyle]);
        long exAfterStow = TargetWindowInspector.GetWindowExStyle(dummy.Hwnd);
        Assert.Equal(exBefore, exAfterStow);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.True(restore.JournalDeleted);
    }

    [Fact]
    public void RestoreFromJournal_WhenAppWindowBitCannotBeRestored_MarksRestoreUncertainAndRetainsJournal()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir, "--reject-appwindow");
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd);
        var snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(identity);
        Assert.NotNull(snapshot);

        // Simulate original snapshot having WS_EX_APPWINDOW set (0x00040000) & WS_EX_TOOLWINDOW clear (0x80),
        // while live target rejects restoring WS_EX_APPWINDOW.
        const long WsExAppWindow = 0x00040000L;
        const long WsExToolWindow = 0x00000080L;
        long snapshotExWithAppWindow = (snapshot!.OriginalExStyle | WsExAppWindow) & ~WsExToolWindow;
        var journal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: identity!,
            OriginalSnapshot: snapshot with { OriginalExStyle = snapshotExWithAppWindow },
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.AltTabExStyle] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, journal);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);

        Assert.Equal(IdentityVerificationStatus.IdentityMatched, restore.IdentityStatus);
        Assert.Equal(MutationStage.RestoreUncertain, restore.FinalStages[MutationKey.AltTabExStyle]);
        Assert.False(restore.JournalDeleted);
        Assert.True(File.Exists(journalPath));
    }

    [Fact]
    public void RestoreFromJournal_WhenMinimizedStateCannotBeRestored_MarksRestoreUncertainAndRetainsJournal()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir, "--reject-minimize");
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd);
        var snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(identity);
        Assert.NotNull(snapshot);

        // Original snapshot was visible & minimized, but target rejects minimization (remains visible & normal).
        var journal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: identity!,
            OriginalSnapshot: snapshot! with { WasVisible = true, WasMinimized = true },
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.BossKeyVisibility] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, journal);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);

        Assert.Equal(IdentityVerificationStatus.IdentityMatched, restore.IdentityStatus);
        Assert.Equal(MutationStage.RestoreUncertain, restore.FinalStages[MutationKey.BossKeyVisibility]);
        Assert.False(restore.JournalDeleted);
        Assert.True(File.Exists(journalPath));
    }

    [Fact]
    public void RestoreFromJournal_WhenIdentityUnverifiable_RefusesMutationAndRetainsJournal()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(snapshot);

        // PID 4 (Windows System kernel process) exists but cannot be opened for full process metadata by standard users -> IdentityUnverifiable.
        var unverifiableIdentity = new TargetIdentityFingerprint(
            Pid: 4,
            ProcessStartTimeUtc: DateTimeOffset.UtcNow.AddHours(-1),
            NormalizedExePath: @"C:\Windows\System32\ntoskrnl.exe",
            Hwnd: dummy.Hwnd,
            WindowClassName: dummy.ClassName);
        var journal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: unverifiableIdentity,
            OriginalSnapshot: snapshot! with { NormalRect = new PixelRect(12, 12, 300, 300) },
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.WindowBounds] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, journal);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);

        Assert.Equal(IdentityVerificationStatus.IdentityUnverifiable, restore.IdentityStatus);
        Assert.False(restore.JournalDeleted);
        Assert.True(File.Exists(journalPath));

        // Verify Dummy window was untouched.
        var liveAfter = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.Equal(snapshot.NormalRect, liveAfter!.NormalRect);
    }

    [Fact]
    public void RestoreFromJournal_WhenSameProcessAliveButHwndMismatch_RefusesMutationAndRetainsJournal()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd);
        var snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(identity);
        Assert.NotNull(snapshot);

        // Same live PID + StartTime + ExePath, but bogus HWND (simulating recreated window).
        var mismatchedJournal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: identity! with { Hwnd = 0x7FFF0001 },
            OriginalSnapshot: snapshot! with { NormalRect = new PixelRect(5, 5, 200, 200) },
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.WindowBounds] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, mismatchedJournal);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);

        Assert.Equal(IdentityVerificationStatus.ProcessAliveHwndMismatch, restore.IdentityStatus);
        Assert.False(restore.JournalDeleted);
        Assert.True(File.Exists(journalPath));

        var liveAfter = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.Equal(snapshot.NormalRect, liveAfter!.NormalRect);
    }

    [Fact]
    public void RestoreFromJournal_WhenTargetProcessExited_RefusesMutationAndDeletesJournal()
    {
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        TargetIdentityFingerprint identity;
        OriginalWindowSnapshot snapshot;
        using (var dummy = DummyProcessHandle.Start(_tempDir))
        {
            identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd)!;
            snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio)!;
        }

        var journal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: identity,
            OriginalSnapshot: snapshot,
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.WindowBounds] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, journal);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);

        Assert.Equal(IdentityVerificationStatus.TargetProcessConfirmedExited, restore.IdentityStatus);
        Assert.True(restore.JournalDeleted);
        Assert.False(File.Exists(journalPath));
    }

    [Fact]
    public void BossKey_EnterAndExit_RespectsPreBossStateAndManualMidBossSurface()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiSessionAudio();

        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
        Assert.True(stow.Succeeded);

        var preBoss = TargetWindowStower.EnterBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, hideTargetWindow: true, useMinimizeFallback: false, journalPath, audio);
        Assert.True(preBoss.HidTargetWindowByBossKey);
        Assert.False(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

        // Normal Un-Boss restores window visibility back to stowed state.
        var (manuallySurfaced, _) = TargetWindowStower.ExitBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss, journalPath, audio);
        Assert.False(manuallySurfaced);
        Assert.True(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

        // Second cycle: user manually surfaces the window mid-BossHidden -> ExitBossHidden MUST report manuallySurfaced=true and leave it visible.
        var preBoss2 = TargetWindowStower.EnterBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, hideTargetWindow: true, useMinimizeFallback: false, journalPath, audio);
        Assert.True(preBoss2.HidTargetWindowByBossKey);
        Assert.False(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

        DummyTestWin32Helpers.ManuallySurfaceWindow(dummy.Hwnd);
        Thread.Sleep(100);
        Assert.True(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

        var (manuallySurfaced2, _) = TargetWindowStower.ExitBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss2, journalPath, audio);
        Assert.True(manuallySurfaced2);
        Assert.True(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.True(restore.JournalDeleted);
    }

    private sealed class FakeTaskbarTabController(
        TaskbarOperationResult probeResult,
        TaskbarOperationResult modifyResult) : ITaskbarTabController
    {
        public int ModifyCalls { get; private set; }
        public TaskbarOperationResult ProbeHost() => probeResult;
        public TaskbarOperationResult ModifyTab(long hwndValue, bool deleteTab)
        {
            ModifyCalls++;
            return modifyResult;
        }
    }

    [Fact]
    public void RestoreFromJournal_WhenTaskbarTabRestoreFails_MarksRestoreUncertainRetainsJournalAndSurfacesHResult()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session-tb-fail.json");
        var audio = new WasapiSessionAudio();

        var identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd);
        var snapshot = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(identity);
        Assert.NotNull(snapshot);

        var journal = new RecoveryJournal(
            SchemaVersion: 1,
            Identity: identity!,
            OriginalSnapshot: snapshot! with { HadTaskbarTab = true },
            Stages: new Dictionary<MutationKey, MutationStage> { [MutationKey.TaskbarTab] = MutationStage.Applied },
            UpdatedAtUtc: DateTimeOffset.UtcNow);
        RecoveryJournalStore.WriteAtomic(journalPath, journal);

        var failingTaskbar = new FakeTaskbarTabController(
            TaskbarOperationResult.Ok,
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (NotImplementedException, 0x80004001): E_NOTIMPL"));

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio, taskbarController: failingTaskbar);

        Assert.Equal(IdentityVerificationStatus.IdentityMatched, restore.IdentityStatus);
        Assert.Equal(MutationStage.RestoreUncertain, restore.FinalStages[MutationKey.TaskbarTab]);
        Assert.False(restore.JournalDeleted);
        Assert.True(File.Exists(journalPath));
        Assert.Contains("0x80004001", restore.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Stow_WhenTaskbarHostUnavailable_DegradesWithoutMutatingTaskbar_AndCrashHooksStillFireOnRealWin32Mutation()
    {
        using var dummy = DummyProcessHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "active-session-tb-unavail.json");
        var audio = new WasapiSessionAudio();

        var unavailableTaskbar = new FakeTaskbarTabController(
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (NotImplementedException, 0x80004001): E_NOTIMPL"),
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (NotImplementedException, 0x80004001): E_NOTIMPL"));

        var observedHooks = new List<string>();
        var stow = TargetWindowStower.Stow(
            dummy.Hwnd,
            StowStrategy.OffscreenAndHideTaskbar,
            new PixelPoint(-24000, -24000),
            journalPath,
            audio,
            faultHook: point => observedHooks.Add(point),
            taskbarController: unavailableTaskbar);

        Assert.True(stow.Succeeded);
        Assert.Equal(0, unavailableTaskbar.ModifyCalls);
        Assert.Equal(MutationStage.DegradedNoEffect, stow.Journal.Stages[MutationKey.TaskbarTab]);
        Assert.NotNull(stow.Warning);
        Assert.Contains("0x80004001", stow.Warning!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AfterIntent", observedHooks);
        Assert.Contains("AfterMutateBeforeApplied", observedHooks);
        Assert.Contains("AfterApplied", observedHooks);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio, taskbarController: unavailableTaskbar);
        Assert.True(restore.JournalDeleted);
        Assert.Equal(0, unavailableTaskbar.ModifyCalls);
    }
}
