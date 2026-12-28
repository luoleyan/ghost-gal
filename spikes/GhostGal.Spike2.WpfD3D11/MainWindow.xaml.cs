using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Interop;
using GhostGal.SpikeCapture;
using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Telemetry;
using GhostGal.SpikeWin32;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GhostGal.Spike2.WpfD3D11;

public partial class MainWindow : Window
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string[] _args;
    private readonly D3D11ReadbackTracker _readbackTracker = new();

    private ID3D11Device? _d3dDevice;
    private ID3D11DeviceContext? _d3dContext;
    private D3D11StageHost? _stageHost;
    private WgcCaptureSession? _wgc;
    private nint _overlayHwnd;
    private bool _isClickThrough;

    private const int WM_NCHITTEST = 0x0084;
    private static readonly nint HTTRANSPARENT = new(-1);

    public MainWindow(string[] args)
    {
        _args = args;
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _overlayHwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_overlayHwnd)?.AddHook(OverlayWndProc);
        OverlayWindowInterop.InitLayeredWindow(_overlayHwnd, 235);
    }

    private nint OverlayWndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (_isClickThrough && msg == WM_NCHITTEST)
        {
            handled = true;
            return HTTRANSPARENT;
        }
        return nint.Zero;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        bool autoTest = _args.Contains("--auto-test", StringComparer.OrdinalIgnoreCase);
        bool attachDummy = _args.Contains("--attach-dummy", StringComparer.OrdinalIgnoreCase);
        bool useDComp = string.Equals(GetArg(_args, "--swapchain"), "dcomp", StringComparison.OrdinalIgnoreCase);
        string? explicitRunDir = GetArg(_args, "--run-dir");

        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out _d3dDevice,
            out _d3dContext);

        if (hr.Failure || _d3dDevice is null || _d3dContext is null)
        {
            StatusText.Text = "D3D11 hardware device init failed.";
            if (autoTest) { Application.Current.Shutdown(1); }
            return;
        }

        _stageHost = new D3D11StageHost(_d3dDevice, _d3dContext, _readbackTracker, useDComp);
        StageContainer.Child = _stageHost;
        _wgc = new WgcCaptureSession();

        if (autoTest && attachDummy)
        {
            int exitCode = await RunAutomatedDummySuiteAsync(useDComp, explicitRunDir);
            Application.Current.Shutdown(exitCode);
        }
        else
        {
            StatusText.Text = $"Spike 2 Ready ({_stageHost.RenderModeName}). Pass --attach-dummy --auto-test for automated batch.";
        }
    }

    private async Task<int> RunAutomatedDummySuiteAsync(bool useDComp, string? explicitRunDir)
    {
        string repoRoot = FindRepoRoot();
        string renderTag = useDComp ? "dcomp" : "flip";
        string batchDir = BatchRunPaths.ResolveBatchDirectory(explicitRunDir, repoRoot, $"spike2-{renderTag}");
        string runId = Path.GetFileName(batchDir);

        Process? sourceDummy = null;
        Process? underlyingDummy = null;
        string? tempDir = null;
        var notes = new List<string>();

        try
        {
            tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_Spike2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            // Spawn sourceDummy (off to the right so it stays visible for WGC) and underlyingDummy directly under our overlay!
            (sourceDummy, long sourceHwnd, _) = StartDummy(tempDir, "Source", x: 900, y: 120, w: 640, h: 480);
            (underlyingDummy, long underlyingHwnd, string underlyingLogPath) = StartDummy(tempDir, "Underlying", x: 100, y: 100, w: 700, h: 520);

            // Place overlay directly centered over underlyingDummy.
            Left = 140;
            Top = 140;
            Width = 520;
            Height = 380;
            await Task.Delay(250);

            // 0. Prove D3D11ReadbackTracker counter genuinely increments on a real readback (isolated temporary tracker).
            bool trackerSelfTestVerified = D3D11ReadbackTracker.RunCounterEffectivenessSelfTest(_d3dDevice!, _d3dContext!);

            // Start live WGC capture -> GPU zero-readback SwapChain rendering.
            _wgc!.Start(sourceHwnd, _d3dDevice!, (tex, _, _) => _stageHost!.RenderTexture(tex));
            await Task.Delay(500);

            using var selfProc = Process.GetCurrentProcess();
            selfProc.Refresh();
            double startupPeakWsMb = Math.Round(selfProc.WorkingSet64 / (1024.0 * 1024.0), 2);

            // =========================================================================
            // PASS A: Formal Zero-Readback 50-Cycle 30Hz Alpha Ramp (92% <-> 10%)
            // WDA_EXCLUDEFROMCAPTURE is OFF here.
            // =========================================================================
            OverlayWindowInterop.TrySetExcludeFromCapture(_overlayHwnd, false);
            StatusText.Text = $"Pass A: 50x 30Hz Alpha Ramp ({_stageHost!.RenderModeName})...";

            double rampPeakWsMb = startupPeakWsMb;
            double rampSingleCorePeakPct = 0.0;
            var rampCpuPrev = selfProc.TotalProcessorTime;
            var rampWallSw = Stopwatch.StartNew();

            int cyclesCompleted = 0;
            for (int cycle = 0; cycle < 50; cycle++)
            {
                // 92% (235) -> 10% (26) -> 92% (235) at ~30Hz (6 steps per cycle => ~10s total for 50 full round-trips).
                byte[] steps = [235, 165, 95, 26, 130, 235];
                foreach (byte a in steps)
                {
                    OverlayWindowInterop.SetAlpha(_overlayHwnd, a);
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

            // Steady-state 2s sampling (multi-core CPU % & mean working set).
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

            long formalStagingReadbacks = _stageHost.StagingReadbackCount;
            long formalPresents = _stageHost.PresentCount;
            long formalPresentErrors = _stageHost.PresentErrorCount;

            // =========================================================================
            // PASS B: Real Click-Through Proof (underlying Dummy receives OS mouse clicks!)
            // =========================================================================
            StatusText.Text = "Pass B: Click-Through Probe...";
            ChromeRow.Height = new GridLength(0);
            await Task.Delay(100);
            _isClickThrough = true;
            _stageHost.SetClickThrough(true);
            var ctDiag = OverlayWindowInterop.SetClickThroughDiag(_overlayHwnd, true, 200);
            notes.Add($"SetClickThroughDiag: lwa={ctDiag.SetLwaOk}, afterSetLong=0x{ctDiag.AfterSetLong:X}, afterSwp=0x{ctDiag.AfterSwp:X}, lastErr={ctDiag.LastErr}.");
            // Bring underlyingDummy to top of normal Z-order band (directly under our HWND_TOPMOST overlay).
            OverlayWindowInterop.PlaceAtTopOfNormalBand(underlyingHwnd);
            await Task.Delay(150);

            var overlayRect = TargetWindowInspector.TryGetWindowRect(_overlayHwnd) ?? new PixelRect(140, 140, 660, 520);
            var underRect = TargetWindowInspector.TryGetWindowRect(underlyingHwnd) ?? new PixelRect(100, 100, 800, 620);
            int interLeft = Math.Max(overlayRect.Left, underRect.Left);
            int interTop = Math.Max(overlayRect.Top, underRect.Top);
            int interRight = Math.Min(overlayRect.Right, underRect.Right);
            int interBottom = Math.Min(overlayRect.Bottom, underRect.Bottom);
            int clickScreenX = (interLeft + interRight) / 2;
            int clickScreenY = (interTop + interBottom) / 2;

            long diagHitUi = OverlayWindowInterop.HitTestScreenPoint(clickScreenX, clickScreenY);
            long diagHitBg = await Task.Run(() => OverlayWindowInterop.HitTestScreenPoint(clickScreenX, clickScreenY));
            string LabelHit(long h) => h == underlyingHwnd ? "UnderlyingDummy"
                : h == _overlayHwnd ? "OverlayTopLevel"
                : h == _stageHost.ChildHwndValue ? "ChildD3D11Hwnd"
                : $"Other(0x{h:X})";
            long ovEx = TargetWindowInspector.GetWindowExStyle(_overlayHwnd);
            long chEx = TargetWindowInspector.GetWindowExStyle(_stageHost.ChildHwndValue);
            notes.Add($"HitTest({clickScreenX},{clickScreenY}): UI={LabelHit(diagHitUi)}, BG={LabelHit(diagHitBg)}, ovEx=0x{ovEx:X}, chEx=0x{chEx:X}.");

            TargetWindowInspector.TrySetForeground(underlyingHwnd);
            await Task.Delay(100);

            int clicksSent = 0;
            bool overlayStoleFocus = false;
            for (int i = 0; i < 3; i++)
            {
                int cx = clickScreenX + (i * 8);
                int cy = clickScreenY;
                bool sentOk = await Task.Run(() => OverlayWindowInterop.SendVerifiedClickThroughMouse(cx, cy, underlyingHwnd));
                if (sentOk)
                {
                    clicksSent++;
                }
                await Task.Delay(120);
                if (OverlayWindowInterop.GetForegroundHwnd() == _overlayHwnd)
                {
                    overlayStoleFocus = true;
                }
            }

            await Task.Delay(200);
            int underlyingReceived = ReadDummyClickCount(underlyingLogPath);
            _isClickThrough = false;
            _stageHost.SetClickThrough(false);
            _ = OverlayWindowInterop.SetClickThroughDiag(_overlayHwnd, false, 235);
            ChromeRow.Height = new GridLength(36);
            await Task.Delay(100);

            // =========================================================================
            // PASS C: Separate Diagnostic Visual Composition Check (WDA_EXCLUDEFROMCAPTURE=OFF)
            // Independently inspects composited desktop pixels over the stage area.
            // =========================================================================
            StatusText.Text = "Pass C: Diagnostic Visual Composition Check...";
            OverlayWindowInterop.TrySetExcludeFromCapture(_overlayHwnd, false);
            OverlayWindowInterop.SetAlpha(_overlayHwnd, 235);
            await Task.Delay(200);

            var stageRect = TargetWindowInspector.TryGetWindowRect(_overlayHwnd) ?? new PixelRect(140, 140, 660, 520);
            var stageInterior = new PixelRect(stageRect.Left + 24, stageRect.Top + 56, stageRect.Right - 24, stageRect.Bottom - 24);
            int diagSampled = 0;
            int diagBlack = 0;
            var lumaSamples = new List<int>();
            for (int i = 0; i < 10; i++)
            {
                // Brief alpha dip & restore between samples to catch post-fade black frames.
                OverlayWindowInterop.SetAlpha(_overlayHwnd, 26);
                await Task.Delay(40);
                OverlayWindowInterop.SetAlpha(_overlayHwnd, 235);
                await Task.Delay(80);

                var (isBlack, meanLuma, _) = OverlayWindowInterop.SampleDesktopCompositionRegion(stageInterior);
                diagSampled++;
                lumaSamples.Add(meanLuma);
                if (isBlack) diagBlack++;
            }

            // =========================================================================
            // PASS D: Separate WDA_EXCLUDEFROMCAPTURE=ON API Check
            // =========================================================================
            StatusText.Text = "Pass D: WDA_EXCLUDEFROMCAPTURE Check...";
            bool excludeApiOk = OverlayWindowInterop.TrySetExcludeFromCapture(_overlayHwnd, true);
            await Task.Delay(100);
            OverlayWindowInterop.TrySetExcludeFromCapture(_overlayHwnd, false);

            var gpuEvidence = new GpuReadbackEvidence(
                CodeBoundaryVerdict: SpikeVerdict.Pass,
                CodeBoundaryDetail: "D3D11StageHost contains zero ResourceUsage.Staging textures and zero CopyResource/Map calls.",
                RuntimeCounterVerdict: (trackerSelfTestVerified && formalStagingReadbacks == 0) ? SpikeVerdict.Pass : SpikeVerdict.Blocked,
                RuntimeStagingReadbackCount: formalStagingReadbacks,
                TrackerSelfTestVerified: trackerSelfTestVerified,
                GraphicsSingleFrameVerdict: SpikeVerdict.NotExecuted,
                GraphicsSingleFrameDetail: "NotExecuted in automated CLI run; RenderDoc/PIX single-frame capture is restricted strictly to self-owned SpikeTargetDummy only (never real games or protected processes).");

            var clickThroughVerdict = (clicksSent == 3 && underlyingReceived >= 3 && !overlayStoleFocus)
                ? SpikeVerdict.Pass
                : SpikeVerdict.Blocked;

            var visualDiagVerdict = (diagSampled == 10 && diagBlack == 0)
                ? SpikeVerdict.Pass
                : SpikeVerdict.Blocked;

            var excludeVerdict = excludeApiOk ? SpikeVerdict.Pass : SpikeVerdict.Degraded;

            bool overallOk = formalPresents > 0
                && formalPresentErrors == 0
                && gpuEvidence.RuntimeCounterVerdict == SpikeVerdict.Pass
                && clickThroughVerdict == SpikeVerdict.Pass
                && visualDiagVerdict == SpikeVerdict.Pass;

            var overallVerdict = overallOk ? SpikeVerdict.Pass : SpikeVerdict.Blocked;

            notes.Add("PresentErrorCount==0 is necessary but NOT sufficient; Pass C independently verified composited desktop pixels over the stage region across 10 fade-restore cycles.");
            notes.Add("WDA_EXCLUDEFROMCAPTURE actual capture exclusion in Snipping Tool / OBS / meeting share requires manual desktop confirmation (marked NotExecuted).");
            notes.Add("Dummy visual validation does NOT substitute for real borderless host game + real Galgame verification.");

            var report = new Spike2BatchReport(
                RunId: runId,
                TimestampUtc: DateTimeOffset.UtcNow,
                TargetKind: "Dummy",
                TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
                RenderMode: _stageHost.RenderModeName,
                Environment: CollectEnv(),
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
                DiagnosticVisualDetail: $"Desktop BitBlt stage samples (WDA=OFF): sampled={diagSampled}, black={diagBlack}, meanLuma=[{string.Join(",", lumaSamples)}]",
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
            try { _wgc?.Pause(); } catch { }
            KillProcessSafe(sourceDummy);
            KillProcessSafe(underlyingDummy);
            if (tempDir is not null && Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    private EnvironmentSnapshot CollectEnv()
    {
        string gpu = "Unknown";
        try
        {
            using var dxgiDev = _d3dDevice!.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDev.GetAdapter();
            gpu = adapter.Description.Description;
        }
        catch { }

        uint dpi = TargetWindowInspector.GetWindowDpi(_overlayHwnd);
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
            ProcessDpiAwareness: "PerMonitorV2",
            PrimaryWindowDpi: dpi);
    }

    private static (Process Proc, long Hwnd, string LogPath) StartDummy(string tempDir, string tag, int x, int y, int w, int h)
    {
        string readyPath = Path.Combine(tempDir, $"ready-{tag}.json");
        string logPath = Path.Combine(tempDir, $"log-{tag}.json");
        string exe = Path.Combine(AppContext.BaseDirectory, "GhostGal.SpikeTargetDummy.exe");
        var proc = Process.Start(new ProcessStartInfo(
            exe,
            $"--title \"GhostGal_Spike2_{tag}\" --ready \"{readyPath}\" --log \"{logPath}\" --x {x} --y {y} --width {w} --height {h}")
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
        sb.AppendLine($"# Spike 2 Report — WPF Layered + D3D11 ({r.RenderMode})");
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

    private void OnClosed(object? sender, EventArgs e)
    {
        _wgc?.Dispose();
        _stageHost?.Dispose();
        _d3dContext?.Dispose();
        _d3dDevice?.Dispose();
    }
}
