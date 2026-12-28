using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Recovery;
using Xunit;

namespace GhostGal.SpikeWin32.Tests;

[Collection("Win32Interactive")]
public sealed class WasapiSessionAudioTests : IDisposable
{
    private readonly string _tempDir;

    public WasapiSessionAudioTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_AudioTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    private static bool WaitForAudioSession(WasapiSessionAudio audio, int pid, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            var state = audio.TryGetProcessAudioState(pid);
            if (state.SessionFound)
            {
                return true;
            }
            Thread.Sleep(100);
        }
        return false;
    }

    [Fact]
    public void MuteTargetDummyA_DoesNotAffectUnrelatedDummyB_AndRestoresCleanly()
    {
        using var dummyA = DummyProcessHandle.Start(_tempDir, "--audio-mode=active-silent", "AudioA");
        using var dummyB = DummyProcessHandle.Start(_tempDir, "--audio-mode=active-silent", "AudioB");
        var audio = new WasapiSessionAudio();

        var logA = dummyA.ReadInputLog();
        var logB = dummyB.ReadInputLog();
        if (!logA.AudioSessionCreated || !logB.AudioSessionCreated)
        {
            // Headless environment with no active audio endpoint: verify graceful no-session handling instead of false failure.
            var missing = audio.TryGetProcessAudioState(dummyA.Process.Id);
            Assert.False(missing.SessionFound);
            return;
        }

        var stateA = audio.TryGetProcessAudioState(dummyA.Process.Id);
        Assert.True(WaitForAudioSession(audio, dummyA.Process.Id), $"AudioA session not found for PID {dummyA.Process.Id}. LastError={stateA.Error}, AudioErr={logA.AudioError}");
        var stateB = audio.TryGetProcessAudioState(dummyB.Process.Id);
        Assert.True(WaitForAudioSession(audio, dummyB.Process.Id), $"AudioB session not found for PID {dummyB.Process.Id}. LastError={stateB.Error}, AudioErr={logB.AudioError}");

        Assert.False(audio.TryGetProcessAudioState(dummyA.Process.Id).IsMuted);
        Assert.False(audio.TryGetProcessAudioState(dummyB.Process.Id).IsMuted);

        Assert.True(audio.TrySetProcessMute(dummyA.Process.Id, true));

        Assert.True(audio.TryGetProcessAudioState(dummyA.Process.Id).IsMuted);
        Assert.False(audio.TryGetProcessAudioState(dummyB.Process.Id).IsMuted); // Unrelated process untouched!

        Assert.True(audio.TrySetProcessMute(dummyA.Process.Id, false));
        Assert.False(audio.TryGetProcessAudioState(dummyA.Process.Id).IsMuted);
    }

    [Fact]
    public void BossKey_PreservesOriginallyMutedProcess_AndHandlesMissingAndDisappearedSessions()
    {
        var audio = new WasapiSessionAudio();

        // 1. No-session dummy: TryGet returns SessionFound=false without throwing.
        using (var noAudioDummy = DummyProcessHandle.Start(_tempDir, "--audio-mode=none", "NoAudio"))
        {
            var noSess = audio.TryGetProcessAudioState(noAudioDummy.Process.Id);
            Assert.False(noSess.SessionFound);
            Assert.False(audio.TrySetProcessMute(noAudioDummy.Process.Id, true));
        }

        // 2. Pre-muted dummy: Boss Key enter/exit must NOT unmute it.
        using (var preMuted = DummyProcessHandle.Start(_tempDir, "--audio-mode=pre-muted", "PreMuted"))
        {
            string journalPath = Path.Combine(_tempDir, "active-session-premute.json");
            if (preMuted.ReadInputLog().AudioSessionCreated && WaitForAudioSession(audio, preMuted.Process.Id))
            {
                Assert.True(audio.TryGetProcessAudioState(preMuted.Process.Id).IsMuted);

                TargetWindowStower.Stow(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
                var preBoss = TargetWindowStower.EnterBossHidden(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, hideTargetWindow: false, useMinimizeFallback: false, journalPath, audio);
                Assert.False(preBoss.MutedByBossKey);

                TargetWindowStower.ExitBossHidden(preMuted.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss, journalPath, audio);
                Assert.True(audio.TryGetProcessAudioState(preMuted.Process.Id).IsMuted);

                var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
                Assert.True(restore.JournalDeleted);
                Assert.True(audio.TryGetProcessAudioState(preMuted.Process.Id).IsMuted);
            }
        }

        // 3. Disappeared audio session while target process stays alive:
        //    Mute via Boss Key -> stop audio session -> verify ExitBossHidden & RestoreFromJournal transition AudioMute -> Restored cleanly.
        using (var disappearing = DummyProcessHandle.Start(_tempDir, "--audio-mode=active-silent", "DisappearingAudio"))
        {
            string journalPath = Path.Combine(_tempDir, "active-session-disappear.json");
            if (disappearing.ReadInputLog().AudioSessionCreated && WaitForAudioSession(audio, disappearing.Process.Id))
            {
                TargetWindowStower.Stow(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), journalPath, audio);
                var preBoss = TargetWindowStower.EnterBossHidden(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, hideTargetWindow: false, useMinimizeFallback: false, journalPath, audio);
                Assert.True(preBoss.MutedByBossKey);
                Assert.True(audio.TryGetProcessAudioState(disappearing.Process.Id).IsMuted);

                // Stop Dummy's WASAPI stream so the process's audio session disappears while process/window remain alive.
                DummyTestWin32Helpers.StopDummyAudioSession(disappearing.Hwnd);
                var deadline = DateTime.UtcNow.AddSeconds(4);
                while (DateTime.UtcNow < deadline && audio.TryGetProcessAudioState(disappearing.Process.Id).SessionFound)
                {
                    Thread.Sleep(100);
                }

                // If Windows retains an inactive session entry briefly, still verify ExitBossHidden + RestoreFromJournal succeed cleanly;
                // if session disappeared, verify AudioMute transitions cleanly to Restored.
                var (_, _) = TargetWindowStower.ExitBossHidden(disappearing.Hwnd, StowStrategy.ZBottomAndHideTaskbar, new PixelPoint(-24000, -24000), preBoss, journalPath, audio);
                var loaded = RecoveryJournalStore.TryLoad(journalPath);
                Assert.NotNull(loaded);
                Assert.Equal(MutationStage.Restored, loaded!.Stages[MutationKey.AudioMute]);

                var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
                Assert.Equal(IdentityVerificationStatus.IdentityMatched, restore.IdentityStatus);
                Assert.True(restore.JournalDeleted);
            }
        }
    }
}
