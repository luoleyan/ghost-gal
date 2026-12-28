using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GhostGal.SpikeWin32.Tests;

internal static class DummyTestWin32Helpers
{
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_APP_STOP_AUDIO = 0x8001;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    public static void ManuallySurfaceWindow(long hwnd) => ShowWindow((nint)hwnd, SW_SHOWNOACTIVATE);

    public static void StopDummyAudioSession(long hwnd) => PostMessageW((nint)hwnd, WM_APP_STOP_AUDIO, 0, 0);
}

public sealed record DummyInputLog(
    List<DummyClickEvent> Clicks,
    List<int> KeysDown,
    List<int> WheelDeltas,
    long Hwnd,
    int Pid,
    string ClassName,
    int ClientWidth,
    int ClientHeight,
    bool AudioSessionCreated,
    string? AudioError);

public sealed record DummyClickEvent(int X, int Y, uint Message);

public sealed class DummyProcessHandle : IDisposable
{
    public Process Process { get; }
    public string LogPath { get; }
    public string ReadyPath { get; }
    public long Hwnd { get; }
    public string ClassName { get; }

    private DummyProcessHandle(Process process, string logPath, string readyPath, long hwnd, string className)
    {
        Process = process;
        LogPath = logPath;
        ReadyPath = readyPath;
        Hwnd = hwnd;
        ClassName = className;
    }

    public static DummyProcessHandle Start(
        string tempDir,
        string? extraArgs = null,
        string? titleSuffix = null)
    {
        string exePath = ResolveSiblingExecutable("GhostGal.SpikeTargetDummy.exe");
        string id = Guid.NewGuid().ToString("N")[..8];
        string logPath = Path.Combine(tempDir, $"dummy-log-{id}.json");
        string readyPath = Path.Combine(tempDir, $"dummy-ready-{id}.json");
        string title = $"GhostGal_Dummy_{titleSuffix ?? id}";

        string args = $"--title \"{title}\" --log \"{logPath}\" --ready \"{readyPath}\" {extraArgs ?? string.Empty}".Trim();
        var psi = new ProcessStartInfo(exePath, args)
        {
            UseShellExecute = false,
            CreateNoWindow = false,
        };

        var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start SpikeTargetDummy.");
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (proc.HasExited)
            {
                throw new InvalidOperationException($"SpikeTargetDummy exited early with code {proc.ExitCode}.");
            }

            if (File.Exists(readyPath))
            {
                try
                {
                    var doc = JsonSerializer.Deserialize<DummyInputLog>(File.ReadAllText(readyPath));
                    if (doc is not null && doc.Hwnd != 0)
                    {
                        return new DummyProcessHandle(proc, logPath, readyPath, doc.Hwnd, doc.ClassName);
                    }
                }
                catch
                {
                    // File may still be flushing.
                }
            }

            Thread.Sleep(50);
        }

        try { proc.Kill(entireProcessTree: true); } catch { }
        throw new TimeoutException("Timed out waiting for SpikeTargetDummy to become ready.");
    }

    public DummyInputLog ReadInputLog()
    {
        for (int i = 0; i < 20; i++)
        {
            if (File.Exists(LogPath))
            {
                try
                {
                    var log = JsonSerializer.Deserialize<DummyInputLog>(File.ReadAllText(LogPath));
                    if (log is not null)
                    {
                        return log;
                    }
                }
                catch
                {
                }
            }
            Thread.Sleep(40);
        }

        throw new FileNotFoundException($"Dummy input log not readable at {LogPath}");
    }

    public static string ResolveSiblingExecutable(string exeName)
    {
        string baseDir = AppContext.BaseDirectory;
        string candidate = Path.Combine(baseDir, exeName);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new FileNotFoundException($"Could not find test helper executable '{exeName}' in '{baseDir}'.");
    }

    public void Dispose()
    {
        try
        {
            if (!Process.HasExited)
            {
                Process.Kill(entireProcessTree: true);
                Process.WaitForExit(3000);
            }
        }
        catch
        {
        }
        finally
        {
            Process.Dispose();
        }
    }
}
