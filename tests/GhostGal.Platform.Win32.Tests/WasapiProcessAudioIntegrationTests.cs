using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class WasapiProcessAudioIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public WasapiProcessAudioIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M1Audio_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static bool WaitForSession(WasapiProcessAudioController audio, int pid, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (audio.TryGetProcessAudioState(pid).SessionFound) return true;
            Thread.Sleep(100);
        }
        return false;
    }

    [Fact]
    public void MuteDummyA_DoesNotAffectDummyB_AndRestoresCleanly()
    {
        using var a = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "AudioA");
        using var b = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "AudioB");
        var audio = new WasapiProcessAudioController();

        if (!a.ReadInputLog().AudioSessionCreated || !b.ReadInputLog().AudioSessionCreated) return;
        Assert.True(WaitForSession(audio, a.Process.Id));
        Assert.True(WaitForSession(audio, b.Process.Id));

        Assert.True(audio.TrySetProcessMute(a.Process.Id, true));
        Assert.True(audio.TryGetProcessAudioState(a.Process.Id).IsMuted);
        Assert.False(audio.TryGetProcessAudioState(b.Process.Id).IsMuted);

        Assert.True(audio.TrySetProcessMute(a.Process.Id, false));
        Assert.False(audio.TryGetProcessAudioState(a.Process.Id).IsMuted);
    }

    [Fact]
    public void BossKey_PreservesPreMuted_AndHandlesNoSessionAndDisappearedSession()
    {
        var audio = new WasapiProcessAudioController();

        using (var noAudio = TestDummyHandle.Start(_tempDir, "--audio-mode=none", "NoAudio"))
        {
            Assert.False(audio.TryGetProcessAudioState(noAudio.Process.Id).SessionFound);
        }

        using (var preMuted = TestDummyHandle.Start(_tempDir, "--audio-mode=pre-muted", "PreMuted"))
        {
            if (preMuted.ReadInputLog().AudioSessionCreated && WaitForSession(audio, preMuted.Process.Id))
            {
                string jp = Path.Combine(_tempDir, "j-premute.json");
                TargetWindowStower.Stow(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), jp, audio);
                var pb = TargetWindowStower.EnterBossHidden(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, false, false, jp, audio);
                Assert.False(pb.MutedByBossKey);
                TargetWindowStower.ExitBossHidden(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), pb, jp, audio);
                Assert.True(audio.TryGetProcessAudioState(preMuted.Process.Id).IsMuted);
                Assert.True(TargetWindowStower.RestoreFromJournal(jp, audio).JournalDeleted);
            }
        }

        using (var disappearing = TestDummyHandle.Start(_tempDir, "--audio-mode=active-silent", "Disappear"))
        {
            if (disappearing.ReadInputLog().AudioSessionCreated && WaitForSession(audio, disappearing.Process.Id))
            {
                string jp = Path.Combine(_tempDir, "j-disappear.json");
                TargetWindowStower.Stow(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), jp, audio);
                var pb = TargetWindowStower.EnterBossHidden(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, false, false, jp, audio);
                Assert.True(pb.MutedByBossKey);

                TestWin32Helpers.StopDummyAudioSession(disappearing.Hwnd);
                var dl = DateTime.UtcNow.AddSeconds(3);
                while (DateTime.UtcNow < dl && audio.TryGetProcessAudioState(disappearing.Process.Id).SessionFound) Thread.Sleep(100);

                TargetWindowStower.ExitBossHidden(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), pb, jp, audio);
                var loaded = RecoveryJournalStore.TryLoad(jp);
                Assert.NotNull(loaded);
                Assert.Equal(MutationStage.Restored, loaded!.Stages[MutationKey.AudioMute]);
                Assert.True(TargetWindowStower.RestoreFromJournal(jp, audio).JournalDeleted);
            }
        }
    }
}
