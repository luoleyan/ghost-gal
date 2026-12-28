using System.Diagnostics;
using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeWin32;

namespace GhostGal.SpikeCrashController;

/// <summary>
/// Dedicated test-only controller process for genuine cross-process crash-recovery verification.
/// ONLY terminates itself (Process.GetCurrentProcess().Kill()) when invoked with --mode stow-crash,
/// ensuring zero managed finally/ProcessExit cleanup runs so recovery is genuinely proven from disk.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        string mode = GetArg(args, "--mode") ?? string.Empty;
        string journalPath = GetArg(args, "--journal") ?? string.Empty;
        var audio = new WasapiSessionAudio();

        if (string.Equals(mode, "recover", StringComparison.OrdinalIgnoreCase))
        {
            var report = TargetWindowStower.RestoreFromJournal(journalPath, audio);
            string stagesText = string.Join(", ", report.FinalStages.Select(kv => $"{kv.Key}={kv.Value}"));
            Console.WriteLine($"IdentityStatus={report.IdentityStatus}");
            Console.WriteLine($"JournalDeleted={report.JournalDeleted}");
            Console.WriteLine($"Stages={stagesText}");
            Console.WriteLine($"Summary={report.Summary}");
            return report.JournalDeleted ? 0 : 2;
        }

        if (string.Equals(mode, "stow-crash", StringComparison.OrdinalIgnoreCase))
        {
            long hwnd = long.Parse(GetArg(args, "--hwnd") ?? "0");
            string faultPoint = GetArg(args, "--fault-point") ?? "AfterApplied";

            Action<string> faultHook = point =>
            {
                if (string.Equals(point, faultPoint, StringComparison.OrdinalIgnoreCase))
                {
                    // Hard-terminate THIS test controller process immediately (no finally/ProcessExit).
                    Process.GetCurrentProcess().Kill();
                }
            };

            TargetWindowStower.Stow(
                hwnd,
                StowStrategy.OffscreenAndHideTaskbar,
                new PixelPoint(-24000, -24000),
                journalPath,
                audio,
                faultHook);

            if (string.Equals(faultPoint, "DuringBossHidden", StringComparison.OrdinalIgnoreCase))
            {
                TargetWindowStower.EnterBossHidden(
                    hwnd,
                    StowStrategy.OffscreenAndHideTaskbar,
                    hideTargetWindow: true,
                    useMinimizeFallback: false,
                    journalPath,
                    audio,
                    faultHook);
            }
            else if (string.Equals(faultPoint, "MidRecovery", StringComparison.OrdinalIgnoreCase))
            {
                TargetWindowStower.RestoreFromJournal(journalPath, audio, faultHook);
            }

            // Should not reach here if faultPoint matched.
            return 0;
        }

        Console.Error.WriteLine("Usage: --mode stow-crash --hwnd <h> --journal <p> --fault-point <fp> | --mode recover --journal <p>");
        return 1;
    }

    private static string? GetArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
            if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(name.Length + 1)..];
            }
        }
        return null;
    }
}
