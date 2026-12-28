using System.Diagnostics;
using GhostGal.SpikeCommon.Recovery;
using Xunit;

namespace GhostGal.SpikeWin32.Tests;

[Collection("Win32Interactive")]
public sealed class RealCrashRecoveryTests : IDisposable
{
    private readonly string _tempDir;

    public RealCrashRecoveryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_CrashTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Theory]
    [InlineData("AfterIntent")]
    [InlineData("AfterMutateBeforeApplied")]
    [InlineData("AfterApplied")]
    [InlineData("DuringBossHidden")]
    [InlineData("MidRecovery")]
    public void RealControllerProcessAbnormalTermination_FreshProcessRecoversOriginalStateAndIsIdempotent(string faultPoint)
    {
        using var dummy = DummyProcessHandle.Start(_tempDir, "--audio-mode=active-silent");
        string journalPath = Path.Combine(_tempDir, $"active-session-{faultPoint}.json");
        var audio = new WasapiSessionAudio();

        var original = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(original);

        string controllerExe = DummyProcessHandle.ResolveSiblingExecutable("GhostGal.SpikeCrashController.exe");

        // Process #1: dedicated test controller mutates target and self-terminates abnormally at exact faultPoint.
        using (var crashProc = Process.Start(new ProcessStartInfo(
            controllerExe,
            $"--mode stow-crash --hwnd {dummy.Hwnd} --journal \"{journalPath}\" --fault-point {faultPoint}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            Assert.True(crashProc.WaitForExit(15000), $"Crash controller timed out at {faultPoint}");
            Assert.NotEqual(0, crashProc.ExitCode);
        }

        // Journal MUST exist on disk after abnormal termination.
        Assert.True(File.Exists(journalPath), $"Journal missing after abnormal exit at {faultPoint}");

        // Process #2: completely fresh controller process reads ONLY disk journal and recovers.
        string recoverStdOut;
        string recoverStdErr;
        using (var recoverProc = Process.Start(new ProcessStartInfo(
            controllerExe,
            $"--mode recover --journal \"{journalPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            recoverStdOut = recoverProc.StandardOutput.ReadToEnd();
            recoverStdErr = recoverProc.StandardError.ReadToEnd();
            Assert.True(recoverProc.WaitForExit(15000), $"Recovery controller timed out for {faultPoint}");
            Assert.True(
                recoverProc.ExitCode == 0,
                $"Recovery controller exited with {recoverProc.ExitCode} at {faultPoint}.\nSTDOUT:\n{recoverStdOut}\nSTDERR:\n{recoverStdErr}");
        }

        Assert.Contains("JournalDeleted=True", recoverStdOut, StringComparison.Ordinal);
        Assert.False(File.Exists(journalPath), $"Journal should be deleted after confirmed recovery ({faultPoint}).");

        // Verify live dummy window & audio restored to OriginalSnapshot (even for DuringBossHidden!).
        var restored = TargetWindowInspector.TryCaptureSnapshot(dummy.Hwnd, audio);
        Assert.NotNull(restored);
        Assert.Equal(original!.NormalRect, restored!.NormalRect);
        Assert.Equal(original.WasVisible, restored.WasVisible);
        Assert.Equal(original.WasMinimized, restored.WasMinimized);
        Assert.Equal(original.OriginalExStyle, restored.OriginalExStyle);
        Assert.Equal(original.WasTopmost, restored.WasTopmost);
        Assert.Equal(original.WasAudioMuted, restored.WasAudioMuted);

        // Process #3: repeating recovery on an already-cleaned journal must be safely idempotent (exit 0).
        using (var repeatProc = Process.Start(new ProcessStartInfo(
            controllerExe,
            $"--mode recover --journal \"{journalPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!)
        {
            Assert.True(repeatProc.WaitForExit(10000));
            Assert.Equal(0, repeatProc.ExitCode);
        }
    }
}
