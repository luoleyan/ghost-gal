using System.Diagnostics;
using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class TargetWindowStowerIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public TargetWindowStowerIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M1Stower_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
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

    [Theory]
    [InlineData("AfterIntent")]
    [InlineData("AfterMutateBeforeApplied")]
    [InlineData("AfterApplied")]
    [InlineData("DuringBossHidden")]
    [InlineData("MidRecovery")]
    public void RealCrashRecovery_FreshProcessRecoversOriginalSnapshotAndIsIdempotent(string faultPoint)
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent");
        string journalPath = Path.Combine(_tempDir, $"active-session-{faultPoint}.json");
        var audio = new WasapiProcessAudioController();

        var original = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(original);

        string helperExe = TestDummyHandle.ResolveDummyExecutable();

        using (var crashProc = Process.Start(new ProcessStartInfo(
            helperExe,
            $"--crash-mode stow-crash --hwnd {dummy.Hwnd} --journal \"{journalPath}\" --fault-point {faultPoint}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            Assert.True(crashProc.WaitForExit(15000));
            Assert.NotEqual(0, crashProc.ExitCode);
        }

        Assert.True(File.Exists(journalPath));

        string stdout, stderr;
        using (var recoverProc = Process.Start(new ProcessStartInfo(
            helperExe,
            $"--crash-mode recover --journal \"{journalPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            stdout = recoverProc.StandardOutput.ReadToEnd();
            stderr = recoverProc.StandardError.ReadToEnd();
            Assert.True(recoverProc.WaitForExit(15000));
            Assert.True(recoverProc.ExitCode == 0, $"Recovery failed at {faultPoint} (exit={recoverProc.ExitCode}):\n{stdout}\n{stderr}");
        }

        Assert.Contains("JournalDeleted=True", stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(journalPath));

        var restored = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(restored);
        Assert.Equal(original!.NormalRect, restored!.NormalRect);
        Assert.Equal(original.WasVisible, restored.WasVisible);
        Assert.Equal(original.WasMinimized, restored.WasMinimized);
        Assert.Equal(original.OriginalExStyle, restored.OriginalExStyle);
        Assert.Equal(original.WasTopmost, restored.WasTopmost);
        Assert.Equal(original.WasAudioMuted, restored.WasAudioMuted);

        // Idempotent repeat.
        using (var repeatProc = Process.Start(new ProcessStartInfo(
            helperExe,
            $"--crash-mode recover --journal \"{journalPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })!)
        {
            Assert.True(repeatProc.WaitForExit(10000));
            Assert.Equal(0, repeatProc.ExitCode);
        }
    }

    [Fact]
    public void Stow_RefusesUnresolvedJournalOverwrite_AndDegradesCleanlyWhenToolWindowRejected()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--reject-toolwindow");
        string journalPath = Path.Combine(_tempDir, "active-session.json");
        var audio = new WasapiProcessAudioController();
        long exBefore = TargetWindowInspector.GetWindowExStyle(dummy.Hwnd);

        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
        Assert.True(stow.Succeeded);
        Assert.True(stow.AltTabDegraded);
        Assert.Equal(MutationStage.DegradedNoEffect, stow.Journal.Stages[MutationKey.AltTabExStyle]);
        Assert.Equal(exBefore, TargetWindowInspector.GetWindowExStyle(dummy.Hwnd));

        Assert.Throws<InvalidOperationException>(() =>
            TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.OffscreenAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio));

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.True(restore.JournalDeleted);
    }

    [Fact]
    public void RestoreFromJournal_FourWayIdentityAndUncertainChecks_FailClosedProperly()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--reject-appwindow --reject-minimize");
        var audio = new WasapiProcessAudioController();
        var identity = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd)!;
        var snap = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio)!;

        // 1. ProcessAliveHwndMismatch retains journal.
        string p1 = Path.Combine(_tempDir, "j-mismatch.json");
        RecoveryJournalStore.WriteAtomic(p1, new RecoveryJournal(1, identity with { Hwnd = 0x7FFF0001 }, snap,
            new() { [MutationKey.WindowBounds] = MutationStage.Applied }, DateTimeOffset.UtcNow));
        var r1 = TargetWindowStower.RestoreFromJournal(p1, audio);
        Assert.Equal(IdentityVerificationStatus.ProcessAliveHwndMismatch, r1.IdentityStatus);
        Assert.False(r1.JournalDeleted);

        // 2. IdentityUnverifiable (PID 4 System kernel process) retains journal.
        string p2 = Path.Combine(_tempDir, "j-unverif.json");
        RecoveryJournalStore.WriteAtomic(p2, new RecoveryJournal(1, new TargetIdentityFingerprint(4, DateTimeOffset.UtcNow.AddHours(-1), @"C:\Windows\System32\ntoskrnl.exe", dummy.Hwnd, dummy.ClassName), snap,
            new() { [MutationKey.WindowBounds] = MutationStage.Applied }, DateTimeOffset.UtcNow));
        var r2 = TargetWindowStower.RestoreFromJournal(p2, audio);
        Assert.Equal(IdentityVerificationStatus.IdentityUnverifiable, r2.IdentityStatus);
        Assert.False(r2.JournalDeleted);

        // 3. Rejected WS_EX_APPWINDOW + rejected minimize -> RestoreUncertain & retains journal.
        string p3 = Path.Combine(_tempDir, "j-uncertain.json");
        const long WsExAppWindow = 0x00040000L;
        const long WsExToolWindow = 0x00000080L;
        RecoveryJournalStore.WriteAtomic(p3, new RecoveryJournal(1, identity,
            snap with { OriginalExStyle = (snap.OriginalExStyle | WsExAppWindow) & ~WsExToolWindow, WasVisible = true, WasMinimized = true },
            new() { [MutationKey.AltTabExStyle] = MutationStage.Applied, [MutationKey.BossKeyVisibility] = MutationStage.Applied },
            DateTimeOffset.UtcNow));
        var r3 = TargetWindowStower.RestoreFromJournal(p3, audio);
        Assert.Equal(MutationStage.RestoreUncertain, r3.FinalStages[MutationKey.AltTabExStyle]);
        Assert.Equal(MutationStage.RestoreUncertain, r3.FinalStages[MutationKey.BossKeyVisibility]);
        Assert.False(r3.JournalDeleted);

        // 4. TaskbarTab restore failure surfaces HRESULT & retains journal.
        string p4 = Path.Combine(_tempDir, "j-tb-fail.json");
        RecoveryJournalStore.WriteAtomic(p4, new RecoveryJournal(1, identity, snap with { HadTaskbarTab = true },
            new() { [MutationKey.TaskbarTab] = MutationStage.Applied }, DateTimeOffset.UtcNow));
        var failingTb = new FakeTaskbarTabController(TaskbarOperationResult.Ok,
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (NotImplementedException, 0x80004001)"));
        var r4 = TargetWindowStower.RestoreFromJournal(p4, audio, taskbarController: failingTb);
        Assert.Equal(MutationStage.RestoreUncertain, r4.FinalStages[MutationKey.TaskbarTab]);
        Assert.False(r4.JournalDeleted);
        Assert.Contains("0x80004001", r4.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Stow_WhenTaskbarHostUnavailable_DegradesWithHResultAndZeroModifyCalls()
    {
        using var dummy = TestDummyHandle.Start(_tempDir);
        string journalPath = Path.Combine(_tempDir, "j-tb-unavail.json");
        var audio = new WasapiProcessAudioController();

        var unavail = new FakeTaskbarTabController(
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (0x80004001)"),
            new TaskbarOperationResult(false, true, unchecked((int)0x80004001), "ITaskbarList::HrInit failed (0x80004001)"));

        var hooks = new List<string>();
        var stow = TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio, hooks.Add, unavail);
        Assert.True(stow.Succeeded);
        Assert.Equal(0, unavail.ModifyCalls);
        Assert.Equal(MutationStage.DegradedNoEffect, stow.Journal.Stages[MutationKey.TaskbarTab]);
        Assert.Contains("0x80004001", stow.Warning ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("AfterIntent", hooks);
        Assert.Contains("AfterMutateBeforeApplied", hooks);

        var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio, taskbarController: unavail);
        Assert.True(restore.JournalDeleted);
    }

    [Fact]
    public void BossKey_RespectsManualMidBossSurface_AndExitedTargetDeletesJournal()
    {
        string journalPath = Path.Combine(_tempDir, "j-boss.json");
        var audio = new WasapiProcessAudioController();
        TargetIdentityFingerprint id;
        OriginalWindowSnapshot snap;

        using (var dummy = TestDummyHandle.Start(_tempDir))
        {
            id = TargetWindowInspector.TryCaptureIdentity(dummy.Hwnd)!;
            snap = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio)!;

            TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
            var preBoss = TargetWindowStower.EnterBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, true, false, journalPath, audio);
            Assert.True(preBoss.HidTargetWindowByBossKey);
            Assert.False(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

            TestWin32Helpers.ManuallySurfaceWindow(dummy.Hwnd);
            Thread.Sleep(100);
            var unboss = TargetWindowStower.ExitBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss, journalPath, audio);
            Assert.True(unboss.TargetManuallySurfaced);
            Assert.True(TargetWindowInspector.IsWindowVisibleNative(dummy.Hwnd));

            Assert.True(TargetWindowStower.RestoreFromJournal(journalPath, audio).JournalDeleted);
        }

        // Exited target journal deletes cleanly.
        RecoveryJournalStore.WriteAtomic(journalPath, new RecoveryJournal(1, id, snap,
            new() { [MutationKey.WindowBounds] = MutationStage.Applied }, DateTimeOffset.UtcNow));
        var exitedRestore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
        Assert.Equal(IdentityVerificationStatus.TargetProcessConfirmedExited, exitedRestore.IdentityStatus);
        Assert.True(exitedRestore.JournalDeleted);
    }

    [Fact]
    public void RestoreFromJournal_WhenJournalCorruptOrIncomplete_FailsClosedWithoutThrowingAndRetainsFile()
    {
        var audio = new WasapiProcessAudioController();

        string pCorrupt = Path.Combine(_tempDir, "j-corrupt.json");
        File.WriteAllText(pCorrupt, "{ bad-json");
        var r1 = TargetWindowStower.RestoreFromJournal(pCorrupt, audio);
        Assert.Equal(IdentityVerificationStatus.IdentityUnverifiable, r1.IdentityStatus);
        Assert.False(r1.JournalDeleted);
        Assert.True(File.Exists(pCorrupt));

        string pEmpty = Path.Combine(_tempDir, "j-empty.json");
        File.WriteAllText(pEmpty, "{}");
        var r2 = TargetWindowStower.RestoreFromJournal(pEmpty, audio);
        Assert.Equal(IdentityVerificationStatus.IdentityUnverifiable, r2.IdentityStatus);
        Assert.False(r2.JournalDeleted);
        Assert.True(File.Exists(pEmpty));
    }
}
