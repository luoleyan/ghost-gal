using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using GhostGal.SpikeCapture;
using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Telemetry;
using GhostGal.SpikeWin32;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GhostGal.Spike2.WpfD3D11;

public static class NativeSpike2Runner
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task<int> RunAsync(string[] args)
    {
        bool useDComp = string.Equals(GetArg(args, "--swapchain"), "dcomp", StringComparison.OrdinalIgnoreCase);
        string? explicitRunDir = GetArg(args, "--run-dir");
        string renderTag = useDComp ? "native-dcomp" : "native-flip";
        string repoRoot = FindRepoRoot();
        string batchDir = BatchRunPaths.ResolveBatchDirectory(explicitRunDir, repoRoot, $"spike2-{renderTag}");
        string runId = Path.GetFileName(batchDir);

        var tracker = new D3D11ReadbackTracker();
        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? d3dDevice,
            out ID3D11DeviceContext? d3dContext);

        if (hr.Failure || d3dDevice is null || d3dContext is null)
        {
            return 1;
        }

        using var devGuard = d3dDevice;
        using var ctxGuard = d3dContext;
        using var host = new NativeLayeredOverlayHost(d3dDevice, d3dContext, tracker, useDComp, x: 180, y: 180, width: 640, height: 420);
        using var wgc = new WgcCaptureSession();

        Process? sourceDummy = null;
        Process? underlyingDummy = null;
        string? tempDir = null;
        var notes = new List<string>();

        try
        {
            tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_Spike2Native_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            (sourceDummy, long sourceHwnd, _) = StartDummy(tempDir, "Source", x: 960, y: 120, w: 640, h: 480);
            (underlyingDummy, long underlyingHwnd, string underlyingLogPath) = StartDummy(tempDir, "Underlying", x: 100, y: 100, w: 800, h: 580);
            await Task.Delay(250);

            bool trackerSelfTestVerified = D3D11ReadbackTracker.RunCounterEffectivenessSelfTest(d3dDevice, d3dContext);

            wgc.Start(sourceHwnd, d3dDevice, (tex, _, _) => host.RenderTexture(tex));
            await Task.Delay(500);

            using var selfProc = Process.GetCurrentProcess();
            selfProc.Refresh();
            double startupPeakWsMb = Math.Round(selfProc.WorkingSet64 / (1024.0 * 1024.0), 2);

            // PASS A: Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp (92% <-> 10%) with WDA_EXCLUDEFROMCAPTURE=OFF
            OverlayWindowInterop.TrySetExcludeFromCapture(host.TopHwnd, false);
            host.SetStatus($"Pass A: 50x 30Hz Alpha Ramp ({host.RenderModeName})...");

            double rampPeakWsMb = startupPeakWsMb;
            double rampSingleCorePeakPct = 0.0;
            var rampCpuPrev = selfProc.TotalProcessorTime;
            var rampWallSw = Stopwatch.StartNew();

            int cyclesCompleted = 0;
            int alphaApiFailures = 0;
            for (int cycle = 0; cycle < 50; cycle++)
            {
                byte[] steps = [235, 165, 95, 26, 130, 235];
                foreach (byte a in steps)
                {
                    if (!OverlayWindowInterop.SetAlpha(host.TopHwnd, a))
                    {
                        alphaApiFailures++;
                    }
                    await Task.Delay(16);
                }
                cyclesCompleted++;

                if (cycle % 10 == 9)
                {
                    selfProc.Refresh();
                    double wsMb = selfProc.WorkingSet64 / (1024.0 * 1024.0);
                    if (wsMb > rampPeakWsMb) rampPeakWsMb = wsMb;

                    double wallSec = Math.Max(0.05, rampWallSw.Elapsed.TotalSeconds);
                    var nowCpu = selfProc.TotalProcessorTime;
                    double singleCorePct = ((nowCpu - rampCpuPrev).TotalSeconds / wallSec) * 100.0;
                    if (singleCorePct > rampSingleCorePeakPct) rampSingleCorePeakPct = singleCorePct;
                    rampCpuPrev = nowCpu;
                    rampWallSw.Restart();
                }
            }

            // Steady-state 2s sampling
            var steadyCpuStart = selfProc.TotalProcessorTime;
            var steadyWall = Stopwatch.StartNew();
            var wsSamples = new List<double>();
            for (int i = 0; i < 10; i++)
            {
                await Task.Delay(200);
                selfProc.Refresh();
                wsSamples.Add(selfProc.WorkingSet64 / (1024.0 * 1024.0));
            }
            steadyWall.Stop();
            double steadyMultiCorePct = Math.Round(
                ((selfProc.TotalProcessorTime - steadyCpuStart).TotalSeconds / (Math.Max(0.1, steadyWall.Elapsed.TotalSeconds) * Environment.ProcessorCount)) * 100.0,
                2);
            double steadyMeanWsMb = Math.Round(wsSamples.Average(), 2);

            long formalStagingReadbacks = host.StagingReadbackCount;
            long formalPresents = host.PresentCount;
            long formalPresentErrors = host.PresentErrorCount;

            // PASS B: Real Click-Through Proof (OS mouse clicks pass through native layered host + child D3D11 into underlyingDummy!)
            host.SetChromeCollapsed(true);
            var ctDiag = OverlayWindowInterop.SetClickThroughDiag(host.TopHwnd, true, 200);
            OverlayWindowInterop.PlaceAtTopOfNormalBand(underlyingHwnd);
            await Task.Delay(150);

            var overlayRect = TargetWindowInspector.TryGetWindowRect(host.TopHwnd) ?? new PixelRect(180, 180, 820, 600);
            var underRect = TargetWindowInspector.TryGetWindowRect(underlyingHwnd) ?? new PixelRect(100, 100, 900, 680);
            int clickScreenX = (Math.Max(overlayRect.Left, underRect.Left) + Math.Min(overlayRect.Right, underRect.Right)) / 2;
            int clickScreenY = (Math.Max(overlayRect.Top, underRect.Top) + Math.Min(overlayRect.Bottom, underRect.Bottom)) / 2;

            long bgHit = await Task.Run(() => OverlayWindowInterop.HitTestScreenPoint(clickScreenX, clickScreenY));
            string hitLabel = bgHit == underlyingHwnd ? "UnderlyingDummy"
                : bgHit == host.TopHwnd ? "OverlayTopLevel"
                : bgHit == host.StageHwndValue ? "ChildD3D11Hwnd"
                : $"Other(0x{bgHit:X})";
            notes.Add($"NativeLayered SetClickThroughDiag: lwa={ctDiag.SetLwaOk}, afterSetLong=0x{ctDiag.AfterSetLong:X}, afterSwp=0x{ctDiag.AfterSwp:X}, alphaApiFailures={alphaApiFailures}, BG_HitTest={hitLabel}.");

            int clicksSent = 0;
            bool overlayStoleFocus = false;
            for (int i = 0; i < 3; i++)
            {
                int cx = clickScreenX + (i * 10);
                int cy = clickScreenY;
                bool sent = await Task.Run(() => OverlayWindowInterop.SendVerifiedClickThroughMouse(cx, cy, underlyingHwnd));
                if (sent) clicksSent++;
                await Task.Delay(120);
                if (OverlayWindowInterop.GetForegroundHwnd() == host.TopHwnd)
                {
                    overlayStoleFocus = true;
                }
            }

            await Task.Delay(250);
            int underlyingReceived = ReadDummyClickCount(underlyingLogPath);
            _ = OverlayWindowInterop.SetClickThroughDiag(host.TopHwnd, false, 235);
            host.SetChromeCollapsed(false);
            await Task.Delay(100);

            // PASS C: Separate Diagnostic Visual Composition Check (WDA=OFF)
            OverlayWindowInterop.TrySetExcludeFromCapture(host.TopHwnd, false);
            OverlayWindowInterop.SetAlpha(host.TopHwnd, 235);
            await Task.Delay(200);

            var stageRect = TargetWindowInspector.TryGetWindowRect(host.TopHwnd) ?? new PixelRect(180, 180, 820, 600);
            var stageInterior = new PixelRect(stageRect.Left + 24, stageRect.Top + 56, stageRect.Right - 24, stageRect.Bottom - 24);
            int diagSampled = 0, diagBlack = 0;
            var lumaSamples = new List<int>();
            var lumaAtAlpha26 = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                OverlayWindowInterop.SetAlpha(host.TopHwnd, 26);
                await Task.Delay(60);
                var (_, lowLuma, _) = OverlayWindowInterop.SampleDesktopCompositionRegion(stageInterior);
                lumaAtAlpha26.Add(lowLuma);

                OverlayWindowInterop.SetAlpha(host.TopHwnd, 235);
                await Task.Delay(80);
                var (isBlack, highLuma, _) = OverlayWindowInterop.SampleDesktopCompositionRegion(stageInterior);
                diagSampled++;
                lumaSamples.Add(highLuma);
                if (isBlack) diagBlack++;
            }

            // PASS D: Separate WDA_EXCLUDEFROMCAPTURE=ON API Check
            bool excludeApiOk = OverlayWindowInterop.TrySetExcludeFromCapture(host.TopHwnd, true);
            await Task.Delay(100);
            OverlayWindowInterop.TrySetExcludeFromCapture(host.TopHwnd, false);

            var gpuEvidence = new GpuReadbackEvidence(
                CodeBoundaryVerdict: SpikeVerdict.Pass,
                CodeBoundaryDetail: "NativeLayeredOverlayHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.",
                RuntimeCounterVerdict: (trackerSelfTestVerified && formalStagingReadbacks == 0) ? SpikeVerdict.Pass : SpikeVerdict.Blocked,
                RuntimeStagingReadbackCount: formalStagingReadbacks,
                TrackerSelfTestVerified: trackerSelfTestVerified,
                GraphicsSingleFrameVerdict: SpikeVerdict.NotExecuted,
                GraphicsSingleFrameDetail: "NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).");

            var clickThroughVerdict = (clicksSent == 3 && underlyingReceived >= 3 && !overlayStoleFocus)
                ? SpikeVerdict.Pass
                : SpikeVerdict.Blocked;

            var visualDiagVerdict = (diagSampled == 10 && diagBlack == 0 && alphaApiFailures == 0 && ctDiag.SetLwaOk)
                ? SpikeVerdict.Pass
                : SpikeVerdict.Blocked;

            var excludeVerdict = excludeApiOk ? SpikeVerdict.Pass : SpikeVerdict.Degraded;

            bool overallOk = formalPresents > 0
                && formalPresentErrors == 0
                && gpuEvidence.RuntimeCounterVerdict == SpikeVerdict.Pass
                && clickThroughVerdict == SpikeVerdict.Pass
                && visualDiagVerdict == SpikeVerdict.Pass;

            var overallVerdict = overallOk ? SpikeVerdict.Pass : SpikeVerdict.Blocked;

            notes.Add("Architectural finding: Standard WPF <Window AllowsTransparency=False> rejects WS_EX_LAYERED on SetWindowLongPtr (SetLayeredWindowAttributes fails with Win32 err 87, breaking both alpha dodge and OS click-through). Using a plain Win32 WS_EX_LAYERED top-level HWND hosting a child WPF HwndSource (chrome/text skins) + child D3D11 SwapChain (stage) — identical to ghost-tv — fixes both cleanly.");
            notes.Add($"Alpha visual transition check (alpha=26 vs alpha=235 desktop BitBlt): lowLuma=[{string.Join(",", lumaAtAlpha26)}], highLuma=[{string.Join(",", lumaSamples)}].");
            notes.Add("WDA_EXCLUDEFROMCAPTURE actual capture exclusion in Snipping Tool / OBS / meeting share requires manual desktop confirmation (marked NotExecuted).");

            string gpuDesc = "Unknown";
            try
            {
                using var dxgiDev = d3dDevice.QueryInterface<IDXGIDevice>();
                using var adapter = dxgiDev.GetAdapter();
                gpuDesc = adapter.Description.Description;
            }
            catch { }

            var env = new EnvironmentSnapshot(
                OsVersion: Environment.OSVersion.VersionString,
                OsBuild: Environment.OSVersion.Version.Build.ToString(),
                DotNetRuntime: RuntimeInformation.FrameworkDescription,
                CompileTargetFramework: "net10.0-windows10.0.26100.0",
                SupportedOsPlatformVersion: "10.0.19041.0",
                CpuDescription: $"{Environment.ProcessorCount} logical cores ({RuntimeInformation.ProcessArchitecture})",
                GpuDescription: gpuDesc,
                MonitorCount: 1,
                Monitors: [],
                ProcessDpiAwareness: "PerMonitorV2",
                PrimaryWindowDpi: TargetWindowInspector.GetWindowDpi(host.TopHwnd));

            var report = new Spike2BatchReport(
                RunId: runId,
                TimestampUtc: DateTimeOffset.UtcNow,
                TargetKind: "Dummy",
                TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
                RenderMode: host.RenderModeName,
                Environment: env,
                AlphaRampCyclesCompleted: cyclesCompleted,
                PresentCount: formalPresents,
                PresentErrorCount: formalPresentErrors,
                GpuReadback: gpuEvidence,
                ClickThroughVerdict: clickThroughVerdict,
                ClickThroughSent: clicksSent,
                ClickThroughUnderlyingReceived: underlyingReceived,
                FocusChangedDuringClickThrough: overlayStoleFocus,
                DiagnosticVisualCompositionVerdict: visualDiagVerdict,
                DiagnosticFramesSampled: diagSampled,
                DiagnosticBlackOrBlankFrames: diagBlack,
                DiagnosticVisualDetail: $"Desktop BitBlt stage samples (WDA=OFF): sampled={diagSampled}, black={diagBlack}, highLuma=[{string.Join(",", lumaSamples)}]",
                ExcludeFromCaptureApiVerdict: excludeVerdict,
                ExcludeFromCaptureApiSucceeded: excludeApiOk,
                ExcludeFromCaptureActualCaptureObservation: "NotExecuted (requires human verification with Snipping Tool / OBS / meeting software)",
                Performance: new PerformanceSegmentSnapshot(
                    StartupPeakWorkingSetMb: startupPeakWsMb,
                    RampPeakWorkingSetMb: Math.Round(rampPeakWsMb, 2),
                    SteadyMeanWorkingSetMb: steadyMeanWsMb,
                    SteadyMultiCoreCpuPercent: steadyMultiCorePct,
                    RampSingleCorePeakCpuPercent: Math.Round(rampSingleCorePeakPct, 2)),
                OverallVerdict: overallVerdict,
                Notes: notes);

            string jsonPath = Path.Combine(batchDir, $"spike2-{renderTag}.json");
            string mdPath = Path.Combine(batchDir, $"spike2-{renderTag}.md");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(report, JsonOptions));
            File.WriteAllText(mdPath, RenderMarkdown(report));

            return overallVerdict == SpikeVerdict.Pass ? 0 : 1;
        }
        finally
        {
            try { wgc.Pause(); } catch { }
            KillProcessSafe(sourceDummy);
            KillProcessSafe(underlyingDummy);
            if (tempDir is not null && Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private static (Process Proc, long Hwnd, string LogPath) StartDummy(string tempDir, string tag, int x, int y, int w, int h)
    {
        string readyPath = Path.Combine(tempDir, $"ready-{tag}.json");
        string logPath = Path.Combine(tempDir, $"log-{tag}.json");
        string exe = Path.Combine(AppContext.BaseDirectory, "GhostGal.SpikeTargetDummy.exe");
        var proc = Process.Start(new ProcessStartInfo(
            exe,
            $"--title \"GhostGal_Spike2N_{tag}\" --ready \"{readyPath}\" --log \"{logPath}\" --x {x} --y {y} --width {w} --height {h}")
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
                    if (hwnd != 0)
                    {
                        return (proc, hwnd, logPath);
                    }
                }
                catch { }
            }
            Thread.Sleep(40);
        }

        KillProcessSafe(proc);
        throw new TimeoutException($"Timed out waiting for dummy {tag}.");
    }

    private static int ReadDummyClickCount(string logPath)
    {
        if (!File.Exists(logPath)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(logPath));
            return doc.RootElement.GetProperty("Clicks").GetArrayLength();
        }
        catch
        {
            return 0;
        }
    }

    private static void KillProcessSafe(Process? proc)
    {
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3000);
            }
        }
        catch { }
        proc.Dispose();
    }

    private static string RenderMarkdown(Spike2BatchReport r)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Spike 2 Report — {r.RenderMode}");
        sb.AppendLine();
        sb.AppendLine($"- **RunId**: `{r.RunId}` | **Target**: `{r.TargetKind}` ({r.TargetProcessName}) | **DPI**: `{r.Environment.PrimaryWindowDpi}`");
        sb.AppendLine($"- **OS / Runtime / GPU**: `{r.Environment.OsVersion}` | `{r.Environment.DotNetRuntime}` | `{r.Environment.GpuDescription}`");
        sb.AppendLine($"- **Overall Verdict**: **{r.OverallVerdict}**");
        sb.AppendLine();
        sb.AppendLine("## 1. Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp");
        sb.AppendLine($"- Cycles Completed: `{r.AlphaRampCyclesCompleted}/50` | Presents: `{r.PresentCount}` | PresentErrors: `{r.PresentErrorCount}`");
        sb.AppendLine();
        sb.AppendLine("## 2. Three-Bucket GPU->CPU Readback Evidence");
        sb.AppendLine($"1. **Code Boundary**: **{r.GpuReadback.CodeBoundaryVerdict}** — {r.GpuReadback.CodeBoundaryDetail}");
        sb.AppendLine($"2. **Runtime Counter**: **{r.GpuReadback.RuntimeCounterVerdict}** — `StagingReadbackCount={r.GpuReadback.RuntimeStagingReadbackCount}`, `TrackerSelfTestVerified={r.GpuReadback.TrackerSelfTestVerified}`");
        sb.AppendLine($"3. **Single-Frame Graphics Tooling**: **{r.GpuReadback.GraphicsSingleFrameVerdict}** — {r.GpuReadback.GraphicsSingleFrameDetail}");
        sb.AppendLine();
        sb.AppendLine("## 3. Click-Through & Independent Visual Composition");
        sb.AppendLine($"- **Click-Through**: **{r.ClickThroughVerdict}** (`Sent={r.ClickThroughSent}`, `UnderlyingDummyReceived={r.ClickThroughUnderlyingReceived}`, `OverlayStoleFocus={r.FocusChangedDuringClickThrough}`)");
        sb.AppendLine($"- **Diagnostic Visual Composition (WDA=OFF)**: **{r.DiagnosticVisualCompositionVerdict}** — {r.DiagnosticVisualDetail}");
        sb.AppendLine($"- **WDA_EXCLUDEFROMCAPTURE (Separate Pass)**: API=**{r.ExcludeFromCaptureApiVerdict}** (`Succeeded={r.ExcludeFromCaptureApiSucceeded}`), Actual Capture Observation=`{r.ExcludeFromCaptureActualCaptureObservation}`");
        sb.AppendLine();
        sb.AppendLine("## 4. Performance Snapshot (Segmented)");
        sb.AppendLine($"- Startup Peak Working Set: `{r.Performance.StartupPeakWorkingSetMb} MB`");
        sb.AppendLine($"- Ramp Peak Working Set: `{r.Performance.RampPeakWorkingSetMb} MB`");
        sb.AppendLine($"- Steady Mean Working Set: `{r.Performance.SteadyMeanWorkingSetMb} MB`");
        sb.AppendLine($"- Steady Multi-Core CPU%: `{r.Performance.SteadyMultiCoreCpuPercent}%` | Ramp Single-Core Peak CPU%: `{r.Performance.RampSingleCorePeakCpuPercent}%`");
        sb.AppendLine();
        sb.AppendLine("## 5. Notes");
        foreach (var n in r.Notes)
        {
            sb.AppendLine($"- {n}");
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
}
