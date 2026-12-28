using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Telemetry;
using GhostGal.SpikeWin32;

namespace GhostGal.Spike3.InputDpi;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static int Main(string[] args)
    {
        string repoRoot = FindRepoRoot();
        string? explicitRunDir = GetArg(args, "--run-dir");

        if (args.Contains("--aggregate-report", StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(explicitRunDir))
            {
                Console.Error.WriteLine("--aggregate-report requires --run-dir <batchDir> so stale runs are never mixed.");
                return 2;
            }

            string reportPath = GateReportAggregator.AggregateBatchDirectory(explicitRunDir);
            Console.WriteLine($"Aggregated Phase 0 Gate Report written to: {reportPath}");
            return 0;
        }

        bool dummySmoke = args.Contains("--dummy-smoke", StringComparer.OrdinalIgnoreCase);
        bool enableTier2Live = args.Contains("--enable-tier2-experimental", StringComparer.OrdinalIgnoreCase);

        if (!dummySmoke)
        {
            Console.WriteLine("Real-game Spike 3 mode requires explicit user confirmation of target window and safe repeatable scene (no blind bulk clicks).");
            Console.WriteLine("Use --dummy-smoke --run-dir <dir> for automated Dummy verification, or --aggregate-report --run-dir <dir>.");
            return 2;
        }

        string batchDir = BatchRunPaths.ResolveBatchDirectory(explicitRunDir, repoRoot, "spike3-dummy");
        string runId = Path.GetFileName(batchDir);
        string tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_Spike3_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);

        Process? targetDummy = null;
        Process? fgDummy = null;
        var notes = new List<string>();

        try
        {
            (targetDummy, long targetHwnd, string targetLogPath, int clientW, int clientH) = StartDummy(tempDir, "InputTarget", 140, 140, 640, 480);
            (fgDummy, long fgHwnd, _, _, _) = StartDummy(tempDir, "FgHolder", 860, 140, 400, 300);

            TargetWindowInspector.TrySetForeground(fgHwnd);
            Thread.Sleep(150);
            long fgBefore = TargetWindowInspector.GetForegroundWindowHandle();

            uint targetDpi = TargetWindowInspector.GetWindowDpi(targetHwnd);
            uint overlayDpi = TargetWindowInspector.GetWindowDpi(fgHwnd);
            var env = DpiContextProbe.Capture(targetHwnd);

            // 1. Tier 1: 20 PostMessage VK_RETURN advances
            int keysSentApi = 0;
            bool fgChanged = false;
            for (int i = 0; i < 20; i++)
            {
                if (SpikeInputForwarder.SendPostMessageKey(targetHwnd, 0x0D))
                {
                    keysSentApi++;
                }
                Thread.Sleep(15);
                if (TargetWindowInspector.GetForegroundWindowHandle() != fgBefore)
                {
                    fgChanged = true;
                }
            }

            // 2. Tier 1: 10 CoordinateMapper -> SendPostMessageClick (5 full-frame + 5 cropped dialogue strip)
            var expectedClicks = new List<PixelPoint>();
            int clicksSentApi = 0;
            var stageSize = new PixelSize(960, 540);
            var targetClientSize = new PixelSize(clientW, clientH);

            // 5 full-frame clicks inside aspect-fit active region
            double[] fracs = [0.20, 0.35, 0.50, 0.65, 0.80];
            foreach (double f in fracs)
            {
                // Stage 960x540 (16:9) vs target 640x480 (4:3) -> pillarboxed: renderW=720, offsetX=120
                double ox = 120.0 + (720.0 * f);
                double oy = 540.0 * f;
                var mapped = CoordinateMapper.MapOverlayToTargetClient(ox, oy, stageSize, targetClientSize, null);
                if (mapped is not null && SpikeInputForwarder.SendPostMessageClick(targetHwnd, mapped.Value))
                {
                    clicksSentApi++;
                    expectedClicks.Add(mapped.Value);
                }
                Thread.Sleep(20);
            }

            // 5 cropped-strip clicks (bottom dialogue box NormalizedRect(0.1, 0.72, 0.8, 0.25))
            var crop = new NormalizedRect(0.1, 0.72, 0.8, 0.25);
            var cropStage = new PixelSize(512, 120);
            foreach (double f in fracs)
            {
                double ox = cropStage.Width * f;
                double oy = cropStage.Height * 0.5;
                var mapped = CoordinateMapper.MapOverlayToTargetClient(ox, oy, cropStage, targetClientSize, crop);
                if (mapped is not null && SpikeInputForwarder.SendPostMessageClick(targetHwnd, mapped.Value))
                {
                    clicksSentApi++;
                    expectedClicks.Add(mapped.Value);
                }
                Thread.Sleep(20);
            }

            // 3. Tier 1: 5 PostMessage wheel events
            int wheelSentApi = 0;
            var centerPt = new PixelPoint(clientW / 2, clientH / 2);
            for (int i = 0; i < 5; i++)
            {
                int delta = (i % 2 == 0) ? 120 : -120;
                if (SpikeInputForwarder.SendPostMessageWheel(targetHwnd, centerPt, delta))
                {
                    wheelSentApi++;
                }
                Thread.Sleep(20);
            }

            Thread.Sleep(250);
            if (TargetWindowInspector.GetForegroundWindowHandle() != fgBefore)
            {
                fgChanged = true;
            }

            // Read actual Dummy delivery log and compute exact click pixel error!
            var (recvKeys, recvClicks, recvWheels) = ReadDummyLog(targetLogPath);
            double maxPixelErr = 0.0;
            int matchedClicks = 0;
            foreach (var exp in expectedClicks)
            {
                if (recvClicks.Count == 0)
                {
                    maxPixelErr = double.PositiveInfinity;
                    break;
                }

                double best = recvClicks.Min(c => Math.Sqrt(Math.Pow(c.X - exp.X, 2) + Math.Pow(c.Y - exp.Y, 2)));
                if (best <= 1.5) matchedClicks++;
                if (best > maxPixelErr) maxPixelErr = best;
            }

            // 4. Tier 2 safety check: forced activation failure MUST send 0 keys.
            int failedLeakKeys = 0;
            for (int i = 0; i < 5; i++)
            {
                var r = SpikeInputForwarder.SendExperimentalTier2Key(targetHwnd, 0x0D, activateOverride: _ => false);
                failedLeakKeys += r.KeysSent;
            }

            Spike3Tier2Result tier2Result;
            if (enableTier2Live)
            {
                // Opt-in live Tier 2 test ONLY against SpikeTargetDummy (never real user/office/game apps).
                int actOk = 0, fgRestored = 0;
                var times = new List<double>();
                for (int i = 0; i < 20; i++)
                {
                    var r = SpikeInputForwarder.SendExperimentalTier2Key(targetHwnd, 0x20); // VK_SPACE
                    if (r.ActivationVerified) actOk++;
                    if (r.FocusRestored) fgRestored++;
                    if (!r.ActivationVerified) failedLeakKeys += r.KeysSent;
                    times.Add(r.ElapsedMs);
                    Thread.Sleep(25);
                }
                times.Sort();
                tier2Result = new Spike3Tier2Result(
                    Executed: true,
                    Attempts: 20,
                    ActivationVerifiedCount: actOk,
                    FocusRestoredCount: fgRestored,
                    KeysSentOnFailedActivation: failedLeakKeys,
                    P50ElapsedMs: Math.Round(SpikeMetricsCalculator.Percentile(times, 0.50), 2),
                    P95ElapsedMs: Math.Round(SpikeMetricsCalculator.Percentile(times, 0.95), 2),
                    Notes: "Live opt-in Tier 2 tested strictly on SpikeTargetDummy; microsecond OS foreground race window remains a documented boundary.");
            }
            else
            {
                tier2Result = new Spike3Tier2Result(
                    Executed: false,
                    Attempts: 5,
                    ActivationVerifiedCount: 0,
                    FocusRestoredCount: 0,
                    KeysSentOnFailedActivation: failedLeakKeys,
                    P50ElapsedMs: null,
                    P95ElapsedMs: null,
                    Notes: "Live Tier 2 SendInput default OFF (NotExecuted); verified 5/5 forced-activation-failure calls emitted 0 keys.");
            }

            var tier1 = new Spike3Tier1Result(
                KeysSentApiTrue: keysSentApi,
                KeysReceivedByTarget: recvKeys,
                ClicksSentApiTrue: clicksSentApi,
                ClicksReceivedByTarget: matchedClicks,
                MaxClickPixelError: double.IsInfinity(maxPixelErr) ? -1 : Math.Round(maxPixelErr, 2),
                WheelSentApiTrue: wheelSentApi,
                WheelReceivedByTarget: recvWheels,
                FocusChangedDuringTier1: fgChanged,
                RealGameObservationStatus: "NotExecuted (Dummy run only; real Galgame requires user-confirmed target and safe repeatable scene)");

            bool tier1Ok = recvKeys >= 20 && matchedClicks == 10 && maxPixelErr <= 1.5 && recvWheels >= 5 && !fgChanged && failedLeakKeys == 0;
            var verdict = tier1Ok ? SpikeVerdict.Pass : SpikeVerdict.Blocked;

            notes.Add($"Window DPI measured via GetDpiForWindow: Overlay={overlayDpi}, Target={targetDpi} ({Math.Round(targetDpi / 96.0 * 100)}% scale).");
            if (env.MonitorCount < 2)
            {
                notes.Add("Multi-monitor cross-DPI layout: NotExecuted (single-monitor machine).");
            }
            notes.Add("Dummy PostMessage pass validates coordinate math & Win32 message delivery only; real Galgame engine response requires interactive confirmation.");

            var report = new Spike3BatchReport(
                RunId: runId,
                TimestampUtc: DateTimeOffset.UtcNow,
                TargetKind: "Dummy",
                TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
                OverlayWindowDpi: overlayDpi,
                TargetWindowDpi: targetDpi,
                MultiMonitorTested: env.MonitorCount >= 2,
                Environment: env,
                Tier1: tier1,
                Tier2: tier2Result,
                OverallVerdict: verdict,
                Notes: notes);

            string jsonPath = Path.Combine(batchDir, "spike3-Dummy-GhostGal_SpikeTargetDummy.json");
            string mdPath = Path.Combine(batchDir, "spike3-Dummy-GhostGal_SpikeTargetDummy.md");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions));
            File.WriteAllText(mdPath, RenderMarkdown(report));

            Console.WriteLine($"Spike 3 complete. Verdict={verdict}, Keys={recvKeys}/20, Clicks={matchedClicks}/10 (maxErr={tier1.MaxClickPixelError}px), Wheel={recvWheels}/5, Report={mdPath}");
            return verdict == SpikeVerdict.Pass ? 0 : 1;
        }
        finally
        {
            KillSafe(targetDummy);
            KillSafe(fgDummy);
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private static (Process Proc, long Hwnd, string LogPath, int ClientW, int ClientH) StartDummy(string tempDir, string tag, int x, int y, int w, int h)
    {
        string readyPath = Path.Combine(tempDir, $"ready-{tag}.json");
        string logPath = Path.Combine(tempDir, $"log-{tag}.json");
        string exe = Path.Combine(AppContext.BaseDirectory, "GhostGal.SpikeTargetDummy.exe");
        var proc = Process.Start(new ProcessStartInfo(
            exe,
            $"--title \"GhostGal_Spike3_{tag}\" --ready \"{readyPath}\" --log \"{logPath}\" --x {x} --y {y} --width {w} --height {h}")
        {
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException($"Failed to start dummy {tag}.");

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(readyPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(readyPath));
                    long hwnd = doc.RootElement.GetProperty("Hwnd").GetInt64();
                    int cw = doc.RootElement.GetProperty("ClientWidth").GetInt32();
                    int ch = doc.RootElement.GetProperty("ClientHeight").GetInt32();
                    if (hwnd != 0)
                    {
                        return (proc, hwnd, logPath, cw, ch);
                    }
                }
                catch { }
            }
            Thread.Sleep(40);
        }

        KillSafe(proc);
        throw new TimeoutException($"Timed out waiting for dummy {tag}.");
    }

    private static (int Keys, List<PixelPoint> Clicks, int Wheels) ReadDummyLog(string logPath)
    {
        var clicks = new List<PixelPoint>();
        if (!File.Exists(logPath)) return (0, clicks, 0);

        using var doc = JsonDocument.Parse(File.ReadAllText(logPath));
        int keys = doc.RootElement.GetProperty("KeysDown").GetArrayLength();
        int wheels = doc.RootElement.GetProperty("WheelDeltas").GetArrayLength();
        foreach (var el in doc.RootElement.GetProperty("Clicks").EnumerateArray())
        {
            clicks.Add(new PixelPoint(el.GetProperty("X").GetInt32(), el.GetProperty("Y").GetInt32()));
        }
        return (keys, clicks, wheels);
    }

    private static string RenderMarkdown(Spike3BatchReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Spike 3 Report — Multi-DPI Input & Tier 2 Guard ({r.TargetKind})");
        sb.AppendLine();
        sb.AppendLine($"- **RunId**: `{r.RunId}` | **Target**: `{r.TargetKind}` ({r.TargetProcessName})");
        sb.AppendLine($"- **DPI**: Overlay=`{r.OverlayWindowDpi}` / Target=`{r.TargetWindowDpi}` | **MultiMonitorTested**: `{r.MultiMonitorTested}`");
        sb.AppendLine($"- **Overall Verdict**: **{r.OverallVerdict}**");
        sb.AppendLine();
        sb.AppendLine("## 1. Tier 1 PostMessage Delivery (API vs Target Receipt)");
        sb.AppendLine($"- Keys (`VK_RETURN`): API returned true=`{r.Tier1.KeysSentApiTrue}` | Target received=`{r.Tier1.KeysReceivedByTarget}`");
        sb.AppendLine($"- Mapped Clicks (5 Full + 5 Cropped): API returned true=`{r.Tier1.ClicksSentApiTrue}` | Target matched (`<=1.5px`)=`{r.Tier1.ClicksReceivedByTarget}` | Max Pixel Error=`{r.Tier1.MaxClickPixelError}px`");
        sb.AppendLine($"- Wheel (`WM_MOUSEWHEEL`): API returned true=`{r.Tier1.WheelSentApiTrue}` | Target received=`{r.Tier1.WheelReceivedByTarget}`");
        sb.AppendLine($"- Foreground Changed During Tier 1: `{r.Tier1.FocusChangedDuringTier1}`");
        sb.AppendLine($"- Real Game Observation: `{r.Tier1.RealGameObservationStatus}`");
        sb.AppendLine();
        sb.AppendLine("## 2. Experimental Tier 2 Keyboard SendInput");
        sb.AppendLine($"- Live Executed: `{r.Tier2.Executed}` | Keys Sent On Failed Activation: `{r.Tier2.KeysSentOnFailedActivation}`");
        sb.AppendLine($"- Notes: {r.Tier2.Notes}");
        sb.AppendLine();
        sb.AppendLine("## 3. Notes");
        foreach (var n in r.Notes)
        {
            sb.AppendLine($"- {n}");
        }
        return sb.ToString();
    }

    private static void KillSafe(Process? p)
    {
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
        }
        catch { }
        p.Dispose();
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "spikes")) &&
                Directory.Exists(Path.Combine(dir.FullName, "docs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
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
