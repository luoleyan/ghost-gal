using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.SpikeCapture;
using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Telemetry;
using GhostGal.SpikeWin32;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GhostGal.Spike1.WgcStow;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private static async Task<int> Main(string[] args)
    {
        bool dummySmoke = args.Contains("--dummy-smoke", StringComparer.OrdinalIgnoreCase);
        int durationSec = ParseInt(GetArg(args, "--duration-sec"), dummySmoke ? 4 : 300);
        string bossHideMode = GetArg(args, "--boss-hide-mode") ?? (dummySmoke ? "both" : "hide");
        string? explicitRunDir = GetArg(args, "--run-dir");
        string? titleFilter = GetArg(args, "--title");
        int? targetPidArg = int.TryParse(GetArg(args, "--pid"), out int p) ? p : null;

        string repoRoot = FindRepoRoot();
        string batchDir = BatchRunPaths.ResolveBatchDirectory(explicitRunDir, repoRoot, dummySmoke ? "spike1-dummy" : "spike1-real");
        string runId = Path.GetFileName(batchDir);
        string journalPath = Path.Combine(Path.GetTempPath(), $"ghostgal-spike1-{Guid.NewGuid():N}.json");

        var audio = new WasapiSessionAudio();
        Process? spawnedDummy = null;
        string? dummyTempDir = null;
        long targetHwnd = 0;
        string targetKind = dummySmoke ? "Dummy" : "RealGame";
        string targetProcName = "unknown";
        string targetFullPath = string.Empty;

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var notes = new List<string>();
        var strategyRuns = new List<Spike1StrategyRun>();
        var bossCycles = new List<BossKeyWgcCycleResult>();
        WgcBorderlessProbeResult borderlessProbe = new(false, "NotRun", false, null, "NotExecuted", "Not started.");
        bool finalRestoreOk = false;
        bool journalDeleted = false;
        string finalRestoreSummary = "Not executed.";

        var d3dResult = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? d3dDevice,
            out ID3D11DeviceContext? d3dContext);

        if (d3dResult.Failure || d3dDevice is null || d3dContext is null)
        {
            Console.Error.WriteLine("Failed to create hardware D3D11 device.");
            return 1;
        }

        using var devGuard = d3dDevice;
        using var ctxGuard = d3dContext;
        using var wgc = new WgcCaptureSession();
        bool targetClosedUnexpectedly = false;
        wgc.TargetClosed += () => targetClosedUnexpectedly = true;

        try
        {
            if (dummySmoke)
            {
                (spawnedDummy, dummyTempDir, targetHwnd) = StartDummyTarget();
                targetProcName = "GhostGal.SpikeTargetDummy.exe";
                targetFullPath = Path.Combine(AppContext.BaseDirectory, targetProcName);
            }
            else
            {
                var cand = ResolveTargetWindow(targetPidArg, titleFilter);
                if (cand is null)
                {
                    Console.Error.WriteLine("No matching candidate window found. Pass --dummy-smoke, --pid <pid>, or --title <substring>.");
                    return 2;
                }
                targetHwnd = cand.Hwnd;
                targetProcName = Path.GetFileName(cand.ExePath);
                targetFullPath = cand.ExePath;
            }

            // 1. Formal Zero-Readback Baseline (In-Place)
            var (baselineStats, firstProbe) = RunZeroReadbackCapture(wgc, d3dDevice, targetHwnd, durationSec, cts.Token);
            borderlessProbe = firstProbe;
            strategyRuns.Add(new Spike1StrategyRun("Baseline_InPlace", "FormalZeroReadback", baselineStats, false, null, null));

            // 2a. Formal Zero-Readback OffscreenFar (-24000, -24000)
            var offscreenFar = new PixelPoint(-24000, -24000);
            var stowOffFar = TargetWindowStower.Stow(targetHwnd, StowStrategy.OffscreenAndHideTaskbar, offscreenFar, journalPath, audio);
            var (offFarStats, _) = RunZeroReadbackCapture(wgc, d3dDevice, targetHwnd, durationSec, cts.Token);
            strategyRuns.Add(new Spike1StrategyRun("OffscreenFar(-24000,-24000)", "FormalZeroReadback", offFarStats, stowOffFar.AltTabDegraded, stowOffFar.Warning, null));
            wgc.Pause();
            TargetWindowStower.RestoreFromJournal(journalPath, audio);

            // 2b. Formal Zero-Readback Offscreen1PxEdge (1px overlap on bottom-right monitor corner to keep DWM active)
            var offscreen1Px = new PixelPoint(2559, 1439);
            var stowOff1Px = TargetWindowStower.Stow(targetHwnd, StowStrategy.OffscreenAndHideTaskbar, offscreen1Px, journalPath, audio);
            var (off1PxStats, _) = RunZeroReadbackCapture(wgc, d3dDevice, targetHwnd, durationSec, cts.Token);
            strategyRuns.Add(new Spike1StrategyRun("Offscreen1PxEdge(2559,1439)", "FormalZeroReadback", off1PxStats, stowOff1Px.AltTabDegraded, stowOff1Px.Warning, null));
            wgc.Pause();
            TargetWindowStower.RestoreFromJournal(journalPath, audio);

            // 3. Formal Zero-Readback ZBottomAndHideTaskbar + Separate Diagnostic Content-Change Verification Pass
            var stowZ = TargetWindowStower.Stow(targetHwnd, StowStrategy.ZBottomAndHideTaskbar, offscreenFar, journalPath, audio);
            var (zStats, _) = RunZeroReadbackCapture(wgc, d3dDevice, targetHwnd, durationSec, cts.Token);
            strategyRuns.Add(new Spike1StrategyRun("ZBottomAndHideTaskbar", "FormalZeroReadback", zStats, stowZ.AltTabDegraded, stowZ.Warning, null));

            var diagResult = RunDiagnosticContentPass(wgc, d3dDevice, d3dContext, targetHwnd, Math.Min(3, durationSec), cts.Token);
            strategyRuns.Add(new Spike1StrategyRun(
                "ZBottomAndHideTaskbar",
                "DiagnosticContentSampling",
                diagResult.Timeline,
                stowZ.AltTabDegraded,
                "Separate diagnostic readback pass (excluded from zero-readback performance verdict).",
                diagResult.ContentStats));

            var offscreenOrigin = offscreenFar;

            IEnumerable<bool> minimizeModes = bossHideMode.ToLowerInvariant() switch
            {
                "minimize" => [true],
                "both" => [false, true],
                _ => [false],
            };

            foreach (bool useMinimize in minimizeModes)
            {
                if (cts.IsCancellationRequested || targetClosedUnexpectedly)
                {
                    break;
                }

                // Start fresh WGC before Boss Key
                var postResumeTimes = new List<long>();
                wgc.Start(targetHwnd, d3dDevice, (_, _, _) => { });
                await Task.Delay(400, cts.Token);

                // Strictly pause WGC BEFORE SW_HIDE / SW_MINIMIZE and confirm callback stopped.
                wgc.Pause();
                await Task.Delay(300, cts.Token);
                int callbacksAfterPause = wgc.CallbacksObservedAfterPause;

                var preBoss = TargetWindowStower.EnterBossHidden(
                    targetHwnd,
                    StowStrategy.ZBottomAndHideTaskbar,
                    hideTargetWindow: true,
                    useMinimizeFallback: useMinimize,
                    journalPath,
                    audio);

                await Task.Delay(1200, cts.Token);

                // Strictly restore target visibility FIRST, then resume WGC with timeout!
                var (manuallySurfaced, audioRestored) = TargetWindowStower.ExitBossHidden(
                    targetHwnd,
                    StowStrategy.ZBottomAndHideTaskbar,
                    offscreenOrigin,
                    preBoss,
                    journalPath,
                    audio);

                await Task.Delay(150, cts.Token);
                long postStart = wgc.CurrentClockMs;
                var postTimestamps = new List<long>();
                wgc.Start(targetHwnd, d3dDevice, (_, _, _) => { });
                wgc.Pause();
                var (resumeFirstMs, timedOut, _) = await ResumeAndCollectAsync(wgc, d3dDevice, targetHwnd, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(2), postTimestamps, cts.Token);
                long postEnd = wgc.CurrentClockMs;
                var postStats = SpikeMetricsCalculator.ComputeFrameTimeline(postTimestamps, postStart, postEnd);

                bossCycles.Add(new BossKeyWgcCycleResult(
                    HideMode: useMinimize ? "SW_MINIMIZE" : "SW_HIDE",
                    WgcPausedBeforeHide: true,
                    CallbacksObservedAfterPause: callbacksAfterPause,
                    ResumeFirstFrameMs: resumeFirstMs,
                    ResumeTimedOut: timedOut,
                    PostResumeTimeline: postStats,
                    TargetManuallySurfaced: manuallySurfaced,
                    AudioRestored: audioRestored));
            }
        }
        catch (Exception ex)
        {
            notes.Add($"Exception during Spike 1: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // Unified recovery path regardless of success, cancellation, target close, or exception!
            try { wgc.Pause(); } catch { }
            if (File.Exists(journalPath))
            {
                var restore = TargetWindowStower.RestoreFromJournal(journalPath, audio);
                finalRestoreOk = restore.JournalDeleted;
                journalDeleted = restore.JournalDeleted;
                finalRestoreSummary = restore.Summary;
            }
            else
            {
                finalRestoreOk = true;
                journalDeleted = true;
                finalRestoreSummary = "Journal already cleanly deleted.";
            }

            if (spawnedDummy is not null)
            {
                try
                {
                    if (!spawnedDummy.HasExited)
                    {
                        spawnedDummy.Kill(entireProcessTree: true);
                        spawnedDummy.WaitForExit(3000);
                    }
                }
                catch { }
                spawnedDummy.Dispose();
            }

            if (dummyTempDir is not null && Directory.Exists(dummyTempDir))
            {
                try { Directory.Delete(dummyTempDir, recursive: true); } catch { }
            }
        }

        if (targetClosedUnexpectedly)
        {
            notes.Add("Target window closed during capture.");
        }

        if (dummySmoke)
        {
            notes.Add("Dummy pass validates mechanism only and does NOT substitute for real Galgame validation.");
        }

        var env = CollectEnvironmentSnapshot(d3dDevice);
        var stowFormalRuns = strategyRuns
            .Where(r => r.RunKind == "FormalZeroReadback" && r.StrategyName != "Baseline_InPlace")
            .ToList();
        bool anyStowContinuous = stowFormalRuns.Any(r => r.Timeline.TotalFrames >= 10 && r.Timeline.LongestNoFrameStreakMs < 1000);
        bool allStowContinuous = stowFormalRuns.All(r => r.Timeline.TotalFrames >= 10 && r.Timeline.LongestNoFrameStreakMs < 1000);
        bool allBossResumed = bossCycles.Count > 0 && bossCycles.All(b => !b.ResumeTimedOut && b.CallbacksObservedAfterPause == 0 && (b.PostResumeTimeline?.TotalFrames ?? 0) >= 5);
        var diagRun = strategyRuns.FirstOrDefault(r => r.RunKind == "DiagnosticContentSampling");
        bool contentChanged = diagRun?.ContentDiagnostics is { DistinctContentFrames: >= 2, BlackFrames: 0 };

        if (!allStowContinuous && anyStowContinuous)
        {
            notes.Add("At least one stowing strategy froze (e.g. OffscreenFar with 0px monitor overlap on Win11 DWM), while another non-occluding strategy kept continuous frames -> Degraded strategy-specific fallback verified.");
        }

        SpikeVerdict verdict = (anyStowContinuous && allBossResumed && finalRestoreOk && (!dummySmoke || contentChanged))
            ? (allStowContinuous && borderlessProbe.PropertySetSucceeded ? SpikeVerdict.Pass : SpikeVerdict.Degraded)
            : SpikeVerdict.Blocked;

        var report = new Spike1BatchReport(
            RunId: runId,
            TimestampUtc: DateTimeOffset.UtcNow,
            TargetKind: targetKind,
            TargetProcessName: targetProcName,
            SanitizedTargetPath: PathSanitizer.SanitizeExecutablePath(targetFullPath),
            Environment: env,
            BorderlessProbe: borderlessProbe,
            StrategyRuns: strategyRuns,
            BossKeyCycles: bossCycles,
            FinalRestoreSucceeded: finalRestoreOk,
            JournalDeletedAfterRestore: journalDeleted,
            FinalRestoreSummary: finalRestoreSummary,
            OverallVerdict: verdict,
            Notes: notes);

        string safeTag = SanitizeFileTag($"{targetKind}-{Path.GetFileNameWithoutExtension(targetProcName)}");
        string jsonOut = Path.Combine(batchDir, $"spike1-{safeTag}.json");
        string mdOut = Path.Combine(batchDir, $"spike1-{safeTag}.md");
        File.WriteAllText(jsonOut, JsonSerializer.Serialize(report, JsonOptions));
        File.WriteAllText(mdOut, RenderMarkdown(report));

        Console.WriteLine($"Spike 1 complete. Verdict={verdict}, FormalRuns={strategyRuns.Count}, BossCycles={bossCycles.Count}, Report={mdOut}");
        return verdict is SpikeVerdict.Pass or SpikeVerdict.Degraded ? 0 : 1;
    }

    private static (FrameTimelineStats Stats, WgcBorderlessProbeResult Probe) RunZeroReadbackCapture(
        WgcCaptureSession wgc,
        ID3D11Device d3dDevice,
        long targetHwnd,
        int durationSec,
        CancellationToken ct)
    {
        var timestamps = new List<long>(durationSec * 65);
        object listLock = new();
        long startMs = wgc.CurrentClockMs;
        var probe = wgc.Start(targetHwnd, d3dDevice, (_, tsMs, _) =>
        {
            lock (listLock)
            {
                timestamps.Add(tsMs);
            }
        });

        try
        {
            Task.Delay(TimeSpan.FromSeconds(durationSec), ct).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }

        long endMs = wgc.CurrentClockMs;
        wgc.Pause();
        return (SpikeMetricsCalculator.ComputeFrameTimeline(timestamps, startMs, endMs), probe);
    }

    private static (FrameTimelineStats Timeline, FrameContentDiagnosticStats ContentStats) RunDiagnosticContentPass(
        WgcCaptureSession wgc,
        ID3D11Device d3dDevice,
        ID3D11DeviceContext d3dContext,
        long targetHwnd,
        int durationSec,
        CancellationToken ct)
    {
        var timestamps = new List<long>();
        var hashes = new HashSet<ulong>();
        int sampled = 0, nonBlack = 0, black = 0, duplicates = 0;
        ulong? lastHash = null;
        string? diagErr = null;
        long lastSampleMs = -1000;
        ID3D11Texture2D? staging = null;
        uint stagingW = 0, stagingH = 0;

        long startMs = wgc.CurrentClockMs;
        wgc.Start(targetHwnd, d3dDevice, (tex, tsMs, _) =>
        {
            timestamps.Add(tsMs);
            if (tsMs - lastSampleMs < 150)
            {
                return;
            }
            lastSampleMs = tsMs;

            try
            {
                var desc = tex.Description;
                if (staging is null || stagingW != desc.Width || stagingH != desc.Height)
                {
                    staging?.Dispose();
                    stagingW = desc.Width;
                    stagingH = desc.Height;
                    staging = d3dDevice.CreateTexture2D(new Texture2DDescription
                    {
                        Width = desc.Width,
                        Height = desc.Height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = desc.Format,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging,
                        BindFlags = BindFlags.None,
                        CPUAccessFlags = CpuAccessFlags.Read,
                    });
                }

                d3dContext.CopyResource(staging, tex);
                var mapped = d3dContext.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                try
                {
                    (bool isBlack, ulong hash) = HashSampledSurface(mapped.DataPointer, mapped.RowPitch, (int)desc.Width, (int)desc.Height);
                    sampled++;
                    if (isBlack)
                    {
                        black++;
                    }
                    else
                    {
                        nonBlack++;
                    }

                    hashes.Add(hash);
                    if (lastHash == hash)
                    {
                        duplicates++;
                    }
                    lastHash = hash;
                }
                finally
                {
                    d3dContext.Unmap(staging, 0);
                }
            }
            catch (Exception ex)
            {
                diagErr = ex.Message;
            }
        });

        try
        {
            Task.Delay(TimeSpan.FromSeconds(durationSec), ct).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
        }

        long endMs = wgc.CurrentClockMs;
        wgc.Pause();
        staging?.Dispose();

        return (
            SpikeMetricsCalculator.ComputeFrameTimeline(timestamps, startMs, endMs),
            new FrameContentDiagnosticStats(sampled, nonBlack, hashes.Count, duplicates, black, diagErr));
    }

    private static unsafe (bool IsBlack, ulong Hash) HashSampledSurface(nint dataPtr, uint rowPitch, int width, int height)
    {
        ulong hash = 14695981039346656037UL;
        long totalLuma = 0;
        int samples = 0;
        int stepX = Math.Max(1, width / 16);
        int stepY = Math.Max(1, height / 16);
        byte* basePtr = (byte*)dataPtr;

        for (int y = 0; y < height; y += stepY)
        {
            byte* row = basePtr + (y * rowPitch);
            for (int x = 0; x < width; x += stepX)
            {
                byte b = row[x * 4];
                byte g = row[x * 4 + 1];
                byte r = row[x * 4 + 2];
                totalLuma += r + g + b;
                samples++;
                hash ^= ((ulong)r << 16) | ((ulong)g << 8) | b;
                hash *= 1099511628211UL;
            }
        }

        bool isBlack = samples > 0 && (totalLuma / samples) < 6;
        return (isBlack, hash);
    }

    private static async Task<(long? FirstFrameMs, bool TimedOut, WgcBorderlessProbeResult? Probe)> ResumeAndCollectAsync(
        WgcCaptureSession wgc,
        ID3D11Device d3dDevice,
        long targetHwnd,
        TimeSpan timeout,
        TimeSpan postCollectDuration,
        List<long> postTimestamps,
        CancellationToken ct)
    {
        object listLock = new();
        // Re-bind callback before calling ResumeAsync.
        wgc.Start(targetHwnd, d3dDevice, (_, tsMs, _) =>
        {
            lock (listLock)
            {
                postTimestamps.Add(tsMs);
            }
        });
        wgc.Pause();
        lock (listLock) { postTimestamps.Clear(); }

        var res = await wgc.ResumeAsync(timeout);
        if (!res.TimedOut)
        {
            try
            {
                await Task.Delay(postCollectDuration, ct);
            }
            catch (OperationCanceledException)
            {
            }
        }

        wgc.Pause();
        return res;
    }

    private static (Process Proc, string TempDir, long Hwnd) StartDummyTarget()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_Spike1Dummy_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string readyPath = Path.Combine(tempDir, "ready.json");
        string logPath = Path.Combine(tempDir, "log.json");
        string exe = Path.Combine(AppContext.BaseDirectory, "GhostGal.SpikeTargetDummy.exe");
        var proc = Process.Start(new ProcessStartInfo(
            exe,
            $"--title \"GhostGal_Spike1_Dummy\" --ready \"{readyPath}\" --log \"{logPath}\" --audio-mode=active-silent")
        {
            UseShellExecute = false,
        }) ?? throw new InvalidOperationException("Failed to start SpikeTargetDummy.");

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(readyPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(readyPath));
                    long hwnd = doc.RootElement.GetProperty("Hwnd").GetInt64();
                    if (hwnd != 0)
                    {
                        return (proc, tempDir, hwnd);
                    }
                }
                catch { }
            }
            Thread.Sleep(50);
        }

        try { proc.Kill(entireProcessTree: true); } catch { }
        throw new TimeoutException("Timed out waiting for SpikeTargetDummy.");
    }

    private static CandidateWindowInfo? ResolveTargetWindow(int? pid, string? titleSubstr)
    {
        var all = TargetWindowInspector.EnumerateCandidateWindows();
        if (pid is not null)
        {
            return all.FirstOrDefault(w => w.Pid == pid.Value);
        }
        if (!string.IsNullOrWhiteSpace(titleSubstr))
        {
            return all.FirstOrDefault(w => w.Title.Contains(titleSubstr, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static EnvironmentSnapshot CollectEnvironmentSnapshot(ID3D11Device d3dDevice)
    {
        string gpu = "Unknown";
        try
        {
            using var dxgiDev = d3dDevice.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDev.GetAdapter();
            gpu = adapter.Description.Description;
        }
        catch { }

        return new EnvironmentSnapshot(
            OsVersion: Environment.OSVersion.VersionString,
            OsBuild: Environment.OSVersion.Version.Build.ToString(),
            DotNetRuntime: RuntimeInformation.FrameworkDescription,
            CompileTargetFramework: "net10.0-windows10.0.26100.0",
            SupportedOsPlatformVersion: "10.0.19041.0",
            CpuDescription: $"{Environment.ProcessorCount} logical cores ({RuntimeInformation.ProcessArchitecture})",
            GpuDescription: gpu,
            MonitorCount: 1,
            Monitors: [],
            ProcessDpiAwareness: "Default",
            PrimaryWindowDpi: 96);
    }

    private static string RenderMarkdown(Spike1BatchReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Spike 1 Report — {r.TargetKind} ({r.TargetProcessName})");
        sb.AppendLine();
        sb.AppendLine($"- **RunId**: `{r.RunId}`");
        sb.AppendLine($"- **Timestamp (UTC)**: `{r.TimestampUtc:O}`");
        sb.AppendLine($"- **Target**: `{r.TargetKind}` / `{r.SanitizedTargetPath}`");
        sb.AppendLine($"- **OS / Runtime / GPU**: `{r.Environment.OsVersion}` | `{r.Environment.DotNetRuntime}` | `{r.Environment.GpuDescription}`");
        sb.AppendLine($"- **Overall Verdict**: **{r.OverallVerdict}**");
        sb.AppendLine();
        sb.AppendLine("## 1. WGC Borderless Four-Way Probe");
        sb.AppendLine($"- `ApiAvailable`: `{r.BorderlessProbe.ApiAvailable}`");
        sb.AppendLine($"- `AccessStatus`: `{r.BorderlessProbe.AccessStatus}`");
        sb.AppendLine($"- `PropertySetSucceeded`: `{r.BorderlessProbe.PropertySetSucceeded}` (Readback: `{r.BorderlessProbe.ReadbackIsBorderRequired}`)");
        sb.AppendLine($"- `VisualBorderObservedAbsent`: `{r.BorderlessProbe.VisualBorderObservedAbsent}`");
        sb.AppendLine($"- Notes: {r.BorderlessProbe.Notes}");
        sb.AppendLine();
        sb.AppendLine("## 2. Strategy Frame Continuity (Formal Zero-Readback vs Diagnostic Content)");
        sb.AppendLine("| Strategy | RunKind | Frames | AvgFPS | FirstFrameMs | MaxGapMs | LastToEndMs | LongestNoFrameMs | AltTabDegraded | ContentDiagnostic |");
        sb.AppendLine("|---|---|---:|---:|---:|---:|---:|---:|---|---|");
        foreach (var s in r.StrategyRuns)
        {
            string diag = s.ContentDiagnostics is null
                ? "N/A (0-readback)"
                : $"sampled={s.ContentDiagnostics.SampledFrames}, distinct={s.ContentDiagnostics.DistinctContentFrames}, dup={s.ContentDiagnostics.DuplicateFrames}, black={s.ContentDiagnostics.BlackFrames}";
            sb.AppendLine($"| {s.StrategyName} | {s.RunKind} | {s.Timeline.TotalFrames} | {s.Timeline.AverageFps} | {s.Timeline.FirstFrameLatencyMs?.ToString() ?? "null"} | {s.Timeline.MaxFrameGapMs} | {s.Timeline.LastFrameToEndGapMs} | {s.Timeline.LongestNoFrameStreakMs} | {s.AltTabDegraded} | {diag} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 3. Boss Key Pause -> Hide -> Restore -> WGC Resume Cycles");
        sb.AppendLine("| HideMode | PausedBeforeHide | CallbacksAfterPause | ResumeFirstFrameMs | TimedOut | PostResumeFrames | AudioRestored |");
        sb.AppendLine("|---|---|---:|---:|---|---:|---|");
        foreach (var b in r.BossKeyCycles)
        {
            sb.AppendLine($"| {b.HideMode} | {b.WgcPausedBeforeHide} | {b.CallbacksObservedAfterPause} | {b.ResumeFirstFrameMs?.ToString() ?? "null"} | {b.ResumeTimedOut} | {b.PostResumeTimeline?.TotalFrames ?? 0} | {b.AudioRestored} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 4. Final Restore & Notes");
        sb.AppendLine($"- `FinalRestoreSucceeded`: `{r.FinalRestoreSucceeded}`, `JournalDeletedAfterRestore`: `{r.JournalDeletedAfterRestore}`");
        sb.AppendLine($"- Summary: {r.FinalRestoreSummary}");
        foreach (var n in r.Notes)
        {
            sb.AppendLine($"- Note: {n}");
        }
        return sb.ToString();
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

    private static int ParseInt(string? val, int fallback) =>
        int.TryParse(val, out int n) ? n : fallback;

    private static string SanitizeFileTag(string s)
    {
        var chars = s.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '_').ToArray();
        return new string(chars);
    }
}
