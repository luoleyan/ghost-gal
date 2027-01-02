using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M6AudioVolumeRecoveryTests : IDisposable
{
    private readonly string _tempDir;

    public M6AudioVolumeRecoveryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M6AudioVol_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private sealed class FakeAudioController(float initialVolume, bool initialMuted = false) : IProcessAudioController
    {
        public float Volume { get; set; } = initialVolume;
        public bool IsMuted { get; set; } = initialMuted;
        public bool SessionFound { get; set; } = true;
        public bool FailNextVolumeSet { get; set; }

        public ProcessAudioState TryGetProcessAudioState(int targetPid) =>
            SessionFound
                ? new ProcessAudioState(true, 1, IsMuted, Volume, null)
                : new ProcessAudioState(false, 0, false, 1.0f, null);

        public bool TrySetProcessMute(int targetPid, bool muted)
        {
            if (!SessionFound) return false;
            IsMuted = muted;
            return true;
        }

        public bool TrySetProcessVolume(int targetPid, float volume01)
        {
            if (!SessionFound || FailNextVolumeSet) return false;
            Volume = Math.Clamp(volume01, 0.0f, 1.0f);
            return true;
        }
    }

    [Fact]
    public void CustomVolume_SurvivesBossKeyMuteToggle_AndRestoresOriginalVolumeOnRecovery()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "VolBoss");
        var audio = new FakeAudioController(initialVolume: 0.85f, initialMuted: false);
        string jp = Path.Combine(_tempDir, "j-vol-boss.json");

        TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), jp, audio);

        Assert.True(TargetWindowStower.SetManualAudioVolume(dummy.Process.Id, 0.25f, jp, audio));
        Assert.Equal(0.25f, audio.Volume, 2);
        var journalAfterVol = RecoveryJournalStore.TryLoad(jp);
        Assert.NotNull(journalAfterVol);
        Assert.Equal(MutationStage.Applied, journalAfterVol!.Stages[MutationKey.AudioVolume]);

        // Boss Key mutes without altering custom volume; Un-boss unmutes while preserving 25%.
        var preBoss = TargetWindowStower.EnterBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, hideTargetWindow: false, useMinimizeFallback: false, jp, audio);
        Assert.True(audio.IsMuted);
        Assert.Equal(0.25f, audio.Volume, 2);

        TargetWindowStower.ExitBossHidden(dummy.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss, jp, audio);
        Assert.False(audio.IsMuted);
        Assert.Equal(0.25f, audio.Volume, 2);

        // Detach / crash recovery restores OriginalAudioVolume (0.85f) and deletes journal.
        var report = TargetWindowStower.RestoreFromJournal(jp, audio);
        Assert.True(report.JournalDeleted);
        Assert.Equal(MutationStage.Restored, report.FinalStages[MutationKey.AudioVolume]);
        Assert.Equal(0.85f, audio.Volume, 2);
    }

    [Fact]
    public void FailedVolumeRestore_MarksRestoreUncertain_AndRetainsJournalFailClosed()
    {
        using var dummy = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "VolFail");
        var audio = new FakeAudioController(initialVolume: 0.90f);
        string jp = Path.Combine(_tempDir, "j-vol-fail.json");

        TargetWindowStower.Stow(dummy.Hwnd, StowStrategy.KeepInPlace, new PixelPoint(-24000, -24000), jp, audio);
        Assert.True(TargetWindowStower.SetManualAudioVolume(dummy.Process.Id, 0.20f, jp, audio));

        audio.FailNextVolumeSet = true;
        var report = TargetWindowStower.RestoreFromJournal(jp, audio);
        Assert.False(report.JournalDeleted);
        Assert.Equal(MutationStage.RestoreUncertain, report.FinalStages[MutationKey.AudioVolume]);
        Assert.True(File.Exists(jp));

        // Subsequent retry succeeds and cleans up journal.
        audio.FailNextVolumeSet = false;
        var retry = TargetWindowStower.RestoreFromJournal(jp, audio);
        Assert.True(retry.JournalDeleted);
        Assert.Equal(0.90f, audio.Volume, 2);
    }

    [Fact]
    public void WasapiVolume_ChangesTargetDummyOnly_AndRestoresOriginalVolume()
    {
        using var a = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "WasapiVolA");
        using var b = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "WasapiVolB");
        var audio = new WasapiProcessAudioController();

        if (!a.ReadInputLog().AudioSessionCreated || !b.ReadInputLog().AudioSessionCreated) return;

        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < deadline && (!audio.TryGetProcessAudioState(a.Process.Id).SessionFound || !audio.TryGetProcessAudioState(b.Process.Id).SessionFound))
        {
            Thread.Sleep(100);
        }

        var stateABefore = audio.TryGetProcessAudioState(a.Process.Id);
        var stateBBefore = audio.TryGetProcessAudioState(b.Process.Id);
        if (!stateABefore.SessionFound || !stateBBefore.SessionFound) return;

        try
        {
            Assert.True(audio.TrySetProcessVolume(a.Process.Id, 0.30f));
            Assert.InRange(audio.TryGetProcessAudioState(a.Process.Id).Volume, 0.28f, 0.32f);
            Assert.InRange(audio.TryGetProcessAudioState(b.Process.Id).Volume, stateBBefore.Volume - 0.02f, stateBBefore.Volume + 0.02f);
        }
        finally
        {
            audio.TrySetProcessVolume(a.Process.Id, stateABefore.Volume);
        }
    }
}
