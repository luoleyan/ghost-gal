using System.Text.RegularExpressions;

namespace GhostGal.SpikeCommon.Telemetry;

public enum SpikeVerdict
{
    Pass,
    Degraded,
    Blocked,
    NotExecuted,
}

public sealed record FrameTimelineStats(
    int TotalFrames,
    long? FirstFrameLatencyMs,
    long MaxFrameGapMs,
    long LastFrameToEndGapMs,
    long LongestNoFrameStreakMs,
    long ElapsedMs,
    double AverageFps);

public sealed record FrameContentDiagnosticStats(
    int SampledFrames,
    int NonBlackFrames,
    int DistinctContentFrames,
    int DuplicateFrames,
    int BlackFrames,
    string? DiagnosticError);

public sealed record WgcBorderlessProbeResult(
    bool ApiAvailable,
    string AccessStatus,
    bool PropertySetSucceeded,
    bool? ReadbackIsBorderRequired,
    string VisualBorderObservedAbsent,
    string Notes);

public sealed record GpuReadbackEvidence(
    SpikeVerdict CodeBoundaryVerdict,
    string CodeBoundaryDetail,
    SpikeVerdict RuntimeCounterVerdict,
    long RuntimeStagingReadbackCount,
    bool TrackerSelfTestVerified,
    SpikeVerdict GraphicsSingleFrameVerdict,
    string GraphicsSingleFrameDetail);

public sealed record MonitorSnapshot(
    string DeviceLabel,
    bool IsPrimary,
    int Width,
    int Height,
    uint DpiX,
    uint DpiY);

public sealed record EnvironmentSnapshot(
    string OsVersion,
    string OsBuild,
    string DotNetRuntime,
    string CompileTargetFramework,
    string SupportedOsPlatformVersion,
    string CpuDescription,
    string GpuDescription,
    int MonitorCount,
    IReadOnlyList<MonitorSnapshot> Monitors,
    string ProcessDpiAwareness,
    uint PrimaryWindowDpi);

public sealed record Spike1StrategyRun(
    string StrategyName,
    string RunKind,
    FrameTimelineStats Timeline,
    bool AltTabDegraded,
    string? StowWarning,
    FrameContentDiagnosticStats? ContentDiagnostics);

public sealed record BossKeyWgcCycleResult(
    string HideMode,
    bool WgcPausedBeforeHide,
    int CallbacksObservedAfterPause,
    long? ResumeFirstFrameMs,
    bool ResumeTimedOut,
    FrameTimelineStats? PostResumeTimeline,
    bool TargetManuallySurfaced,
    bool AudioRestored);

public sealed record Spike1BatchReport(
    string RunId,
    DateTimeOffset TimestampUtc,
    string TargetKind,
    string TargetProcessName,
    string SanitizedTargetPath,
    EnvironmentSnapshot Environment,
    WgcBorderlessProbeResult BorderlessProbe,
    IReadOnlyList<Spike1StrategyRun> StrategyRuns,
    IReadOnlyList<BossKeyWgcCycleResult> BossKeyCycles,
    bool FinalRestoreSucceeded,
    bool JournalDeletedAfterRestore,
    string FinalRestoreSummary,
    SpikeVerdict OverallVerdict,
    IReadOnlyList<string> Notes);

public sealed record PerformanceSegmentSnapshot(
    double StartupPeakWorkingSetMb,
    double RampPeakWorkingSetMb,
    double SteadyMeanWorkingSetMb,
    double SteadyMultiCoreCpuPercent,
    double RampSingleCorePeakCpuPercent);

public sealed record Spike2BatchReport(
    string RunId,
    DateTimeOffset TimestampUtc,
    string TargetKind,
    string TargetProcessName,
    string RenderMode,
    EnvironmentSnapshot Environment,
    int AlphaRampCyclesCompleted,
    long PresentCount,
    long PresentErrorCount,
    GpuReadbackEvidence GpuReadback,
    SpikeVerdict ClickThroughVerdict,
    int ClickThroughSent,
    int ClickThroughUnderlyingReceived,
    bool FocusChangedDuringClickThrough,
    SpikeVerdict DiagnosticVisualCompositionVerdict,
    int DiagnosticFramesSampled,
    int DiagnosticBlackOrBlankFrames,
    string DiagnosticVisualDetail,
    SpikeVerdict ExcludeFromCaptureApiVerdict,
    bool ExcludeFromCaptureApiSucceeded,
    string ExcludeFromCaptureActualCaptureObservation,
    PerformanceSegmentSnapshot Performance,
    SpikeVerdict OverallVerdict,
    IReadOnlyList<string> Notes);

public sealed record Spike3Tier1Result(
    int KeysSentApiTrue,
    int KeysReceivedByTarget,
    int ClicksSentApiTrue,
    int ClicksReceivedByTarget,
    double MaxClickPixelError,
    int WheelSentApiTrue,
    int WheelReceivedByTarget,
    bool FocusChangedDuringTier1,
    string RealGameObservationStatus);

public sealed record Spike3Tier2Result(
    bool Executed,
    int Attempts,
    int ActivationVerifiedCount,
    int FocusRestoredCount,
    int KeysSentOnFailedActivation,
    double? P50ElapsedMs,
    double? P95ElapsedMs,
    string Notes);

public sealed record Spike3BatchReport(
    string RunId,
    DateTimeOffset TimestampUtc,
    string TargetKind,
    string TargetProcessName,
    uint OverlayWindowDpi,
    uint TargetWindowDpi,
    bool MultiMonitorTested,
    EnvironmentSnapshot Environment,
    Spike3Tier1Result Tier1,
    Spike3Tier2Result Tier2,
    SpikeVerdict OverallVerdict,
    IReadOnlyList<string> Notes);

public static class SpikeMetricsCalculator
{
    public static FrameTimelineStats ComputeFrameTimeline(
        IReadOnlyList<long> timestampsMs,
        long windowStartMs,
        long windowEndMs)
    {
        long elapsed = Math.Max(0, windowEndMs - windowStartMs);
        if (timestampsMs.Count == 0)
        {
            return new FrameTimelineStats(
                TotalFrames: 0,
                FirstFrameLatencyMs: null,
                MaxFrameGapMs: 0,
                LastFrameToEndGapMs: elapsed,
                LongestNoFrameStreakMs: elapsed,
                ElapsedMs: elapsed,
                AverageFps: 0.0);
        }

        long firstLatency = Math.Max(0, timestampsMs[0] - windowStartMs);
        long maxInterFrameGap = 0;
        for (int i = 1; i < timestampsMs.Count; i++)
        {
            long gap = Math.Max(0, timestampsMs[i] - timestampsMs[i - 1]);
            if (gap > maxInterFrameGap)
            {
                maxInterFrameGap = gap;
            }
        }

        long lastToEnd = Math.Max(0, windowEndMs - timestampsMs[^1]);
        long longestStreak = Math.Max(firstLatency, Math.Max(maxInterFrameGap, lastToEnd));
        double avgFps = elapsed > 0 ? timestampsMs.Count / (elapsed / 1000.0) : 0.0;

        return new FrameTimelineStats(
            TotalFrames: timestampsMs.Count,
            FirstFrameLatencyMs: firstLatency,
            MaxFrameGapMs: maxInterFrameGap,
            LastFrameToEndGapMs: lastToEnd,
            LongestNoFrameStreakMs: longestStreak,
            ElapsedMs: elapsed,
            AverageFps: Math.Round(avgFps, 2));
    }

    public static double Percentile(IReadOnlyList<double> sortedValues, double p)
    {
        if (sortedValues.Count == 0)
        {
            return 0.0;
        }

        double idx = Math.Clamp(p, 0.0, 1.0) * (sortedValues.Count - 1);
        int lo = (int)Math.Floor(idx);
        int hi = (int)Math.Ceiling(idx);
        if (lo == hi)
        {
            return sortedValues[lo];
        }

        double frac = idx - lo;
        return sortedValues[lo] + (sortedValues[hi] - sortedValues[lo]) * frac;
    }
}

public static partial class PathSanitizer
{
    [GeneratedRegex(@"[A-Za-z]:\\(?:[^\\/:*?""<>|\r\n]+\\)+", RegexOptions.Compiled)]
    private static partial Regex WindowsDirRegex();

    public static string SanitizeExecutablePath(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return "<UNKNOWN>";
        }

        string fileName = Path.GetFileName(fullPath.Trim());
        return string.IsNullOrWhiteSpace(fileName) ? "<REDACTED>" : $@"<REDACTED>\{fileName}";
    }

    public static string SanitizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        return WindowsDirRegex().Replace(text, @"<REDACTED>\");
    }
}

public static class BatchRunPaths
{
    public static string ResolveBatchDirectory(string? explicitRunDir, string repoRoot, string tag)
    {
        if (!string.IsNullOrWhiteSpace(explicitRunDir))
        {
            Directory.CreateDirectory(explicitRunDir);
            return Path.GetFullPath(explicitRunDir);
        }

        string runId = $"{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}-{tag}";
        string dir = Path.Combine(repoRoot, "docs", "superpowers", "spikes", "runs", runId);
        Directory.CreateDirectory(dir);
        return dir;
    }
}
