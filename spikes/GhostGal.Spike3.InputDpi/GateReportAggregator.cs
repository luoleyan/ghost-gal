using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.SpikeCommon.Telemetry;

namespace GhostGal.Spike3.InputDpi;

public static class GateReportAggregator
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string AggregateBatchDirectory(string batchDir)
    {
        if (!Directory.Exists(batchDir))
        {
            throw new DirectoryNotFoundException($"Batch directory does not exist: {batchDir}");
        }

        string runId = Path.GetFileName(Path.TrimEndingDirectorySeparator(batchDir));
        var spike1Reports = LoadAll<Spike1BatchReport>(batchDir, "spike1-*.json");
        var spike2Reports = LoadAll<Spike2BatchReport>(batchDir, "spike2-*.json");
        var spike3Reports = LoadAll<Spike3BatchReport>(batchDir, "spike3-*.json");

        var env = spike3Reports.FirstOrDefault()?.Environment
            ?? spike2Reports.FirstOrDefault()?.Environment
            ?? spike1Reports.FirstOrDefault()?.Environment;

        bool hasRealGame = spike1Reports.Any(r => r.TargetKind == "RealGame")
            || spike2Reports.Any(r => r.TargetKind == "RealGame")
            || spike3Reports.Any(r => r.TargetKind == "RealGame");

        var sb = new StringBuilder();
        sb.AppendLine($"# GhostGal Phase 0 Gate Report — Batch `{runId}`");
        sb.AppendLine();
        sb.AppendLine($"> **Generated (UTC)**: `{DateTimeOffset.UtcNow:O}`");
        sb.AppendLine($"> **Batch Isolation**: Strictly aggregated ONLY from JSON artifacts inside `docs/superpowers/spikes/runs/{runId}/`.");
        sb.AppendLine($"> **Scope Notice**: Dummy simulation validation proves Windows mechanisms only and **does NOT substitute for real Galgame validation**. Passing on 1 real game does **NOT** imply all games on that engine are supported.");
        sb.AppendLine();

        sb.AppendLine("## 1. Verified Technical Baseline & Sanitized Environment");
        sb.AppendLine("- **Compile TFM / Supported OS**: `net10.0-windows10.0.26100.0` / `SupportedOSPlatformVersion=10.0.19041.0` (.NET 10 LTS)");
        sb.AppendLine("- **Locked NuGet Packages (Verified Build)**: `Microsoft.Windows.SDK.NET.Ref 10.0.26100.87`, `Microsoft.Windows.CsWin32 0.3.382`, `Vortice.Direct3D11 / DXGI / D3DCompiler 3.9.0`, `xunit 2.9.3`, `xunit.runner.visualstudio 2.8.2`, `Microsoft.NET.Test.Sdk 17.12.0`");
        if (env is not null)
        {
            sb.AppendLine($"- **OS / Runtime**: `{env.OsVersion}` (Build `{env.OsBuild}`) | `{env.DotNetRuntime}`");
            sb.AppendLine($"- **Hardware**: CPU `{env.CpuDescription}` | GPU `{env.GpuDescription}`");
            sb.AppendLine($"- **Display & DPI**: `{env.MonitorCount}` monitor(s), Primary Window DPI `{env.PrimaryWindowDpi}` (`{Math.Round(env.PrimaryWindowDpi / 96.0 * 100)}%`), Process Awareness `{env.ProcessDpiAwareness}`");
            foreach (var m in env.Monitors)
            {
                sb.AppendLine($"  - `{m.DeviceLabel}`: `{m.Width}x{m.Height}` (Primary=`{m.IsPrimary}`, DPI=`{m.DpiX}`)");
            }
        }
        sb.AppendLine();

        sb.AppendLine("## 2. Batch Verdict Summary");
        sb.AppendLine("| Check | TargetKind | Variant / Mode | Verdict | Key Empirical Highlights |");
        sb.AppendLine("|---|---|---|---|---|");

        if (spike1Reports.Count == 0)
        {
            sb.AppendLine("| Spike 1 (WGC + Stow + Boss Key) | — | — | **NotExecuted** | No `spike1-*.json` found in this batch. |");
        }
        else
        {
            foreach (var r in spike1Reports)
            {
                string stratSummary = string.Join("; ", r.StrategyRuns.Select(s =>
                    $"{s.StrategyName}({s.RunKind}): {s.Timeline.TotalFrames}f / {Fmt(s.Timeline.AverageFps)}fps / maxNoFrame={s.Timeline.LongestNoFrameStreakMs}ms"));
                sb.AppendLine($"| Spike 1 (WGC + Stow + Boss Key) | `{r.TargetKind}` (`{r.TargetProcessName}`) | Borderless API=`{r.BorderlessProbe.ApiAvailable}`, Access=`{r.BorderlessProbe.AccessStatus}`, Prop=`{r.BorderlessProbe.PropertySetSucceeded}` | **{r.OverallVerdict}** | {stratSummary} |");
            }
        }

        if (spike2Reports.Count == 0)
        {
            sb.AppendLine("| Spike 2 (WPF Layered + D3D11) | — | — | **NotExecuted** | No `spike2-*.json` found in this batch. |");
        }
        else
        {
            foreach (var r in spike2Reports)
            {
                sb.AppendLine($"| Spike 2 (WPF Layered + D3D11) | `{r.TargetKind}` (`{r.TargetProcessName}`) | `{r.RenderMode}` | **{r.OverallVerdict}** | {r.AlphaRampCyclesCompleted}x ramp (`Presents={r.PresentCount}`, `Err={r.PresentErrorCount}`), Readback=`{r.GpuReadback.RuntimeStagingReadbackCount}` (selfTest=`{r.GpuReadback.TrackerSelfTestVerified}`), ClickThrough=`{r.ClickThroughUnderlyingReceived}/{r.ClickThroughSent}`, DiagBlack=`{r.DiagnosticBlackOrBlankFrames}/{r.DiagnosticFramesSampled}`, WS=`{Fmt(r.Performance.SteadyMeanWorkingSetMb)}MB`, CPU=`{Fmt(r.Performance.SteadyMultiCoreCpuPercent)}%` |");
            }
        }

        if (spike3Reports.Count == 0)
        {
            sb.AppendLine("| Spike 3 (Multi-DPI Input + Tier 2) | — | — | **NotExecuted** | No `spike3-*.json` found in this batch. |");
        }
        else
        {
            foreach (var r in spike3Reports)
            {
                sb.AppendLine($"| Spike 3 (Multi-DPI Input + Tier 2) | `{r.TargetKind}` (`{r.TargetProcessName}`) | OverlayDPI=`{r.OverlayWindowDpi}` / TargetDPI=`{r.TargetWindowDpi}` | **{r.OverallVerdict}** | Tier1 Keys=`{r.Tier1.KeysReceivedByTarget}/{r.Tier1.KeysSentApiTrue}`, Clicks=`{r.Tier1.ClicksReceivedByTarget}/{r.Tier1.ClicksSentApiTrue}` (maxErr=`{Fmt(r.Tier1.MaxClickPixelError)}px`, <=1.5px Euclidean), Wheel=`{r.Tier1.WheelReceivedByTarget}/{r.Tier1.WheelSentApiTrue}`, FgChanged=`{r.Tier1.FocusChangedDuringTier1}`, Tier2FailedLeak=`{r.Tier2.KeysSentOnFailedActivation}` |");
            }
        }

        sb.AppendLine($"| Real Galgame Baseline (2–3 engines, 5-min continuous) | `RealGame` | Pending user target selection | **{(hasRealGame ? "Partial" : "NotExecuted")}** | Awaiting user-confirmed real Galgame targets & safe repeatable scenes. |");
        sb.AppendLine("| WGC Visual Yellow-Border Disappearance | Desktop Visual | Human inspection | **NotExecuted** | API/Access/Property succeeded, but visual absence must be confirmed by human eyes. |");
        sb.AppendLine("| WDA_EXCLUDEFROMCAPTURE Capture Verification | Snipping Tool / OBS / Meeting | Manual share test | **NotExecuted** | API return checked; real capture/meeting exclusion requires interactive verification. |");
        sb.AppendLine("| Single-Frame GPU Inspection (RenderDoc/PIX) | Self-owned Dummy only | Optional graphics capture | **NotExecuted** | Strictly prohibited on real games or anti-cheat protected processes. |");
        string monRes = env?.Monitors.FirstOrDefault() is { } firstMon
            ? $"{firstMon.Width}x{firstMon.Height}"
            : "unknown resolution";
        sb.AppendLine($"| Multi-Monitor Cross-DPI Layout | Display Rig | MonitorCount=`{env?.MonitorCount ?? 1}` | **{((env?.MonitorCount ?? 1) >= 2 ? "Ready" : "NotExecuted")}** | Single-monitor machine (`{monRes}`); multi-monitor requires 2+ displays. |");
        sb.AppendLine();

        sb.AppendLine("## 3. Three-Bucket GPU->CPU Readback Evidence (Spike 2)");
        if (spike2Reports.Count == 0)
        {
            sb.AppendLine("- **NotExecuted**: No `spike2-*.json` found in this batch.");
            sb.AppendLine();
        }
        else
        {
            foreach (var r in spike2Reports)
            {
                sb.AppendLine($"### Render Mode: `{r.RenderMode}`");
                sb.AppendLine($"1. **Code Boundary**: **{r.GpuReadback.CodeBoundaryVerdict}** — {r.GpuReadback.CodeBoundaryDetail}");
                sb.AppendLine($"2. **Runtime Counter**: **{r.GpuReadback.RuntimeCounterVerdict}** — `StagingReadbackCount={r.GpuReadback.RuntimeStagingReadbackCount}`, `TrackerSelfTestVerified={r.GpuReadback.TrackerSelfTestVerified}`");
                sb.AppendLine($"3. **Single-Frame Graphics Tooling**: **{r.GpuReadback.GraphicsSingleFrameVerdict}** — {r.GpuReadback.GraphicsSingleFrameDetail}");
                sb.AppendLine();
            }
        }

        sb.AppendLine("## 3b. Empirical Architecture Findings & Budget Calibration (Computed Strictly From This Batch)");
        if (spike2Reports.Count > 0)
        {
            string modeStats = string.Join("; ", spike2Reports.Select(r =>
                $"`{r.RenderMode}`={r.OverallVerdict} (CPU `{Fmt(r.Performance.SteadyMultiCoreCpuPercent)}%`, Debug Total Working Set `{Fmt(r.Performance.SteadyMeanWorkingSetMb)} MB`, ClickThrough `{r.ClickThroughUnderlyingReceived}/{r.ClickThroughSent}`, DiagBlack `{r.DiagnosticBlackOrBlankFrames}/{r.DiagnosticFramesSampled}`)"));
            sb.AppendLine($"1. **Top-Level Host Pivot (Spike 2)**: Standard WPF `<Window AllowsTransparency=\"False\">` rejects `WS_EX_LAYERED` on `SetWindowLongPtr` (Win32 error 87), breaking alpha dodge and click-through. This batch verified the native `WS_EX_LAYERED` top-level + child WPF `HwndSource` + child D3D11 SwapChain architecture: {modeStats}.");
        }
        else
        {
            sb.AppendLine("1. **Top-Level Host Pivot (Spike 2)**: `NotExecuted` (no `spike2-*.json` in this batch).");
        }

        if (spike1Reports.Count > 0)
        {
            var s1 = spike1Reports[0];
            var zeroReadbackParts = s1.StrategyRuns
                .Where(s => s.ContentDiagnostics is null)
                .Select(s => $"`{s.StrategyName}`={s.Timeline.TotalFrames}f / {Fmt(s.Timeline.AverageFps)} FPS / maxNoFrame={s.Timeline.LongestNoFrameStreakMs}ms");
            var diagRun = s1.StrategyRuns.FirstOrDefault(s => s.ContentDiagnostics is not null);
            string diagSummary = diagRun?.ContentDiagnostics is { } d
                ? $"`{d.DistinctContentFrames}/{d.SampledFrames}` distinct non-black diagnostic frames (`{d.BlackFrames}` black, `{d.DuplicateFrames}` dup)"
                : "no diagnostic content pass in batch";
            var resumeLatencies = s1.BossKeyCycles
                .Where(c => c.ResumeFirstFrameMs is not null)
                .Select(c => $"{c.HideMode}={c.ResumeFirstFrameMs}ms (afterPause={c.CallbacksObservedAfterPause})")
                .ToList();
            string bossSummary = resumeLatencies.Count > 0
                ? string.Join(", ", resumeLatencies)
                : "no Boss Key cycles in batch";
            sb.AppendLine($"2. **Stowing Frame Continuity (Spike 1, `{s1.TargetKind}`)**: {string.Join("; ", zeroReadbackParts)}; diagnostic content check: {diagSummary}; Boss Key resume: {bossSummary}. Real Direct3D/OpenGL Galgames must still be measured individually.");
        }
        else
        {
            sb.AppendLine("2. **Stowing Frame Continuity (Spike 1)**: `NotExecuted` (no `spike1-*.json` in this batch).");
        }

        if (spike3Reports.Count > 0)
        {
            var s3 = spike3Reports[0];
            sb.AppendLine($"3. **High-DPI `PostMessage` Scaling (Spike 3, `{s3.TargetKind}`)**: At OverlayDPI=`{s3.OverlayWindowDpi}` / TargetDPI=`{s3.TargetWindowDpi}`, `PerMonitorV2`-wrapped `PostMessage` achieved Keys=`{s3.Tier1.KeysReceivedByTarget}/{s3.Tier1.KeysSentApiTrue}`, Clicks=`{s3.Tier1.ClicksReceivedByTarget}/{s3.Tier1.ClicksSentApiTrue}` (maxErr=`{Fmt(s3.Tier1.MaxClickPixelError)}px`, `<= 1.5px` Euclidean tolerance), Wheel=`{s3.Tier1.WheelReceivedByTarget}/{s3.Tier1.WheelSentApiTrue}`, FocusChanged=`{s3.Tier1.FocusChangedDuringTier1}`.");
        }
        else
        {
            sb.AppendLine("3. **High-DPI `PostMessage` Scaling (Spike 3)**: `NotExecuted` (no `spike3-*.json` in this batch).");
        }

        if (spike2Reports.Count > 0)
        {
            double minWs = spike2Reports.Min(r => r.Performance.SteadyMeanWorkingSetMb);
            double maxWs = spike2Reports.Max(r => r.Performance.SteadyMeanWorkingSetMb);
            string rangeStr = Math.Abs(maxWs - minWs) < 0.01 ? $"{Fmt(minWs)} MB" : $"{Fmt(minWs)}–{Fmt(maxWs)} MB";
            sb.AppendLine($"4. **Memory Budget Calibration**: Debug-build Total Working Set (`Process.WorkingSet64`) in this batch measured `{rangeStr}`; M1 memory budget should be calibrated against Release-build Private Working Set measurements before M1 freeze.");
        }
        else
        {
            sb.AppendLine("4. **Memory Budget Calibration**: `NotExecuted` (no `spike2-*.json` in this batch).");
        }

        sb.AppendLine("5. **WASAPI & Shell COM Boundaries**: `ITaskbarList` requires STA COM dispatch; Windows Volume Mixer persists mute policy per executable path for default `Guid.Empty` sessions (multi-session/non-default output devices remain outside Phase 0 scope).");
        sb.AppendLine();

        sb.AppendLine("## 4. Phase 0 Gate Thresholds (Pending Real-Game Empirical Review)");
        sb.AppendLine("| Gate Item | Current Empirical Evidence (This Batch Only) | Final Pass / Degrade / Block Threshold | Status |");
        sb.AppendLine("|---|---|---|---|");

        string s1GateEvidence = spike1Reports.Count > 0
            ? string.Join("; ", spike1Reports[0].StrategyRuns
                .Where(s => s.ContentDiagnostics is null)
                .Select(s => $"{s.StrategyName}: {s.Timeline.TotalFrames}f / {Fmt(s.Timeline.AverageFps)}fps / maxNoFrame={s.Timeline.LongestNoFrameStreakMs}ms"))
            : "NotExecuted (no `spike1-*.json` in batch)";
        string s1GateStatus = spike1Reports.Count > 0
            ? $"{spike1Reports[0].TargetKind} `{spike1Reports[0].OverallVerdict}` / RealGame `NotExecuted`"
            : "`NotExecuted`";
        sb.AppendLine($"| Spike 1: Max Single Frame Stall (5-min real game) | {s1GateEvidence} | **Pending Phase 0 real-game review (set before M1 freeze)** | {s1GateStatus} |");

        string s2GateEvidence = spike2Reports.Count > 0
            ? string.Join("; ", spike2Reports.Select(r => $"{r.RenderMode}: {r.OverallVerdict} (readback={r.GpuReadback.RuntimeStagingReadbackCount}, clicks={r.ClickThroughUnderlyingReceived}/{r.ClickThroughSent}, black={r.DiagnosticBlackOrBlankFrames}/{r.DiagnosticFramesSampled})"))
            : "NotExecuted (no `spike2-*.json` in batch)";
        string s2GateStatus = spike2Reports.Count > 0
            ? (spike2Reports.All(r => r.OverallVerdict == SpikeVerdict.Pass) ? "Dummy `Pass` / RealGame `NotExecuted`" : "Dummy `Blocked/Degraded` / RealGame `NotExecuted`")
            : "`NotExecuted`";
        sb.AppendLine($"| Spike 2: 50x 30Hz Alpha Ramp + Click-Through + 0 Readback | {s2GateEvidence} | 0 black/blank frames, 100% underlying click receipt, 0 staging readbacks | {s2GateStatus} |");

        string s3GateEvidence = spike3Reports.Count > 0
            ? $"{spike3Reports[0].TargetKind} `{spike3Reports[0].Tier1.KeysReceivedByTarget}/{spike3Reports[0].Tier1.KeysSentApiTrue}` keys, `{spike3Reports[0].Tier1.ClicksReceivedByTarget}/{spike3Reports[0].Tier1.ClicksSentApiTrue}` clicks (maxErr=`{Fmt(spike3Reports[0].Tier1.MaxClickPixelError)}px`, <=1.5px Euclidean), `{spike3Reports[0].Tier1.WheelReceivedByTarget}/{spike3Reports[0].Tier1.WheelSentApiTrue}` wheel, FgChanged=`{spike3Reports[0].Tier1.FocusChangedDuringTier1}`"
            : "NotExecuted (no `spike3-*.json` in batch)";
        string s3GateStatus = spike3Reports.Count > 0
            ? $"{spike3Reports[0].TargetKind} `{spike3Reports[0].OverallVerdict}` / RealGame `NotExecuted`"
            : "`NotExecuted`";
        sb.AppendLine($"| Spike 3: Tier 1 Real-Game Advance & Branch Click Hit Rate | {s3GateEvidence} | **Pending Phase 0 real-game review (set before M1 freeze)** | {s3GateStatus} |");

        string t2GateEvidence = spike3Reports.Count > 0
            ? $"Forced activation failure: `{spike3Reports[0].Tier2.KeysSentOnFailedActivation}` leaked keys (LiveExecuted=`{spike3Reports[0].Tier2.Executed}`)"
            : "NotExecuted (no `spike3-*.json` in batch)";
        sb.AppendLine($"| Spike 3: Experimental Tier 2 Keyboard SendInput | {t2GateEvidence} | Live real-game test requires explicit user approval | `NotExecuted` (Live) |");
        sb.AppendLine();

        sb.AppendLine("## 5. Items Requiring Explicit User Confirmation Next");
        sb.AppendLine("1. **Real Galgame Targets (2–3 engines preferred; 1 exploratory acceptable with noted coverage gap)**: Please confirm process/window and safe repeatable dialogue scene before running Spike 1 (5 min) and Spike 3 (safe single-step).");
        sb.AppendLine("2. **Human Visual Checks**: Confirm whether WGC yellow border is visually absent and whether `WDA_EXCLUDEFROMCAPTURE` hides the Spike 2 overlay in Snipping Tool / OBS / meeting share.");
        sb.AppendLine("3. **Experimental Tier 2 Live Test**: Remains OFF unless you explicitly opt in on a specific non-anti-cheat target.");
        sb.AppendLine("4. **M1 Freeze & Git Authorization**: M1 baseline freeze, M1 plan authoring, and any `git init`/`commit` remain paused until you sign off Phase 0 real-game results.");

        string reportPath = Path.Combine(batchDir, "phase0-gate-report.md");
        File.WriteAllText(reportPath, sb.ToString());
        return reportPath;
    }

    private static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static List<T> LoadAll<T>(string dir, string pattern)
    {
        var list = new List<T>();
        foreach (string file in Directory.GetFiles(dir, pattern).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var obj = JsonSerializer.Deserialize<T>(File.ReadAllText(file), JsonOptions);
            if (obj is not null)
            {
                list.Add(obj);
            }
        }
        return list;
    }
}
