using System.Text.Json;
using System.Text.Json.Serialization;
using GhostGal.Spike3.InputDpi;
using GhostGal.SpikeCommon.Telemetry;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class GateReportAggregatorTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _batchDir;

    public GateReportAggregatorTests()
    {
        _batchDir = Path.Combine(Path.GetTempPath(), "GhostGal_GateAggTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_batchDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_batchDir))
        {
            try { Directory.Delete(_batchDir, recursive: true); } catch { }
        }
    }

    private static EnvironmentSnapshot SampleEnv() => new(
        OsVersion: "Microsoft Windows NT 10.0.26300.0",
        OsBuild: "26300",
        DotNetRuntime: ".NET 10.0.16",
        CompileTargetFramework: "net10.0-windows10.0.26100.0",
        SupportedOsPlatformVersion: "10.0.19041.0",
        CpuDescription: "16 logical cores (X64)",
        GpuDescription: "Synthetic Test GPU",
        MonitorCount: 1,
        Monitors: [new MonitorSnapshot("Display 1", true, 3840, 2160, 144, 144)],
        ProcessDpiAwareness: "PerMonitorV2",
        PrimaryWindowDpi: 144);

    [Fact]
    public void AggregateBatchDirectory_ComputesAllEmpiricalFiguresDynamically_NeverHardcodesStaleNumbers()
    {
        var env = SampleEnv();

        var spike1 = new Spike1BatchReport(
            RunId: Path.GetFileName(_batchDir),
            TimestampUtc: DateTimeOffset.UtcNow,
            TargetKind: "Dummy",
            TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
            SanitizedTargetPath: @"<REDACTED>\GhostGal.SpikeTargetDummy.exe",
            Environment: env,
            BorderlessProbe: new WgcBorderlessProbeResult(true, "Allowed", true, false, "NotExecuted", "note"),
            StrategyRuns:
            [
                new Spike1StrategyRun(
                    "ZBottomAndHideTaskbar",
                    "FormalZeroReadback",
                    new FrameTimelineStats(120, 12, 25, 16, 25, 2016, 59.5),
                    false,
                    null,
                    null),
                new Spike1StrategyRun(
                    "ZBottomAndHideTaskbar",
                    "DiagnosticContentSampling",
                    new FrameTimelineStats(42, 10, 22, 18, 22, 724, 58.0),
                    false,
                    null,
                    new FrameContentDiagnosticStats(42, 42, 42, 0, 0, null)),
            ],
            BossKeyCycles:
            [
                new BossKeyWgcCycleResult("SW_HIDE", true, 0, 7, false, new FrameTimelineStats(30, 7, 20, 15, 20, 500, 60.0), false, true),
                new BossKeyWgcCycleResult("SW_MINIMIZE", true, 0, 9, false, new FrameTimelineStats(31, 9, 20, 15, 20, 500, 62.0), false, true),
            ],
            FinalRestoreSucceeded: true,
            JournalDeletedAfterRestore: true,
            FinalRestoreSummary: "ok",
            OverallVerdict: SpikeVerdict.Pass,
            Notes: []);

        var spike2 = new Spike2BatchReport(
            RunId: Path.GetFileName(_batchDir),
            TimestampUtc: DateTimeOffset.UtcNow,
            TargetKind: "Dummy",
            TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
            RenderMode: "NativeWin32+WpfChild+DirectComposition",
            Environment: env,
            AlphaRampCyclesCompleted: 50,
            PresentCount: 300,
            PresentErrorCount: 0,
            GpuReadback: new GpuReadbackEvidence(
                SpikeVerdict.Pass, "zero readback",
                SpikeVerdict.Pass, 0, true,
                SpikeVerdict.NotExecuted, "not executed"),
            ClickThroughVerdict: SpikeVerdict.Pass,
            ClickThroughSent: 3,
            ClickThroughUnderlyingReceived: 3,
            FocusChangedDuringClickThrough: false,
            DiagnosticVisualCompositionVerdict: SpikeVerdict.Pass,
            DiagnosticFramesSampled: 10,
            DiagnosticBlackOrBlankFrames: 0,
            DiagnosticVisualDetail: "0/10 black",
            ExcludeFromCaptureApiVerdict: SpikeVerdict.Pass,
            ExcludeFromCaptureApiSucceeded: true,
            ExcludeFromCaptureActualCaptureObservation: "NotExecuted",
            Performance: new PerformanceSegmentSnapshot(90.0, 101.2, 98.4, 0.33, 2.1),
            OverallVerdict: SpikeVerdict.Pass,
            Notes: []);

        var spike3 = new Spike3BatchReport(
            RunId: Path.GetFileName(_batchDir),
            TimestampUtc: DateTimeOffset.UtcNow,
            TargetKind: "Dummy",
            TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
            OverlayWindowDpi: 144,
            TargetWindowDpi: 144,
            MultiMonitorTested: false,
            Environment: env,
            Tier1: new Spike3Tier1Result(20, 19, 10, 9, 0.75, 5, 4, false, "NotExecuted"),
            Tier2: new Spike3Tier2Result(false, 5, 0, 0, 0, null, null, "off"),
            OverallVerdict: SpikeVerdict.Blocked,
            Notes: []);

        File.WriteAllText(Path.Combine(_batchDir, "spike1-test.json"), JsonSerializer.Serialize(spike1, JsonOptions));
        File.WriteAllText(Path.Combine(_batchDir, "spike2-test.json"), JsonSerializer.Serialize(spike2, JsonOptions));
        File.WriteAllText(Path.Combine(_batchDir, "spike3-test.json"), JsonSerializer.Serialize(spike3, JsonOptions));

        string reportPath = GateReportAggregator.AggregateBatchDirectory(_batchDir);
        string md = File.ReadAllText(reportPath);

        // Must reflect live batch numbers dynamically in both Section 2 and Section 3b/4.
        Assert.Contains("59.5", md, StringComparison.Ordinal);
        Assert.Contains("`ZBottomAndHideTaskbar`=120f / 59.5 FPS", md, StringComparison.Ordinal);
        Assert.Contains("42/42", md, StringComparison.Ordinal);
        Assert.Contains("7", md, StringComparison.Ordinal);
        Assert.Contains("0.33%", md, StringComparison.Ordinal);
        Assert.Contains("98.4", md, StringComparison.Ordinal);
        Assert.Contains("19/20", md, StringComparison.Ordinal);
        Assert.Contains("9/10", md, StringComparison.Ordinal);
        Assert.Contains("0.75px", md, StringComparison.Ordinal);

        // Must NEVER emit stale hardcoded numbers from prior runs!
        Assert.DoesNotContain("21.4 FPS", md, StringComparison.Ordinal);
        Assert.DoesNotContain("17/17", md, StringComparison.Ordinal);
        Assert.DoesNotContain("14–15ms", md, StringComparison.Ordinal);
        Assert.DoesNotContain("0.09%", md, StringComparison.Ordinal);
        Assert.DoesNotContain("141.5 MB", md, StringComparison.Ordinal);
        Assert.DoesNotContain("141–152 MB", md, StringComparison.Ordinal);
        Assert.DoesNotContain("<=1px", md, StringComparison.Ordinal);
    }

    [Fact]
    public void AggregateBatchDirectory_WhenSpike1AndSpike2Absent_DoesNotLeakStaleFigures()
    {
        var spike3 = new Spike3BatchReport(
            RunId: Path.GetFileName(_batchDir),
            TimestampUtc: DateTimeOffset.UtcNow,
            TargetKind: "Dummy",
            TargetProcessName: "GhostGal.SpikeTargetDummy.exe",
            OverlayWindowDpi: 96,
            TargetWindowDpi: 96,
            MultiMonitorTested: false,
            Environment: SampleEnv(),
            Tier1: new Spike3Tier1Result(20, 20, 10, 10, 0.0, 5, 5, false, "NotExecuted"),
            Tier2: new Spike3Tier2Result(false, 5, 0, 0, 0, null, null, "off"),
            OverallVerdict: SpikeVerdict.Pass,
            Notes: []);

        File.WriteAllText(Path.Combine(_batchDir, "spike3-only.json"), JsonSerializer.Serialize(spike3, JsonOptions));

        string reportPath = GateReportAggregator.AggregateBatchDirectory(_batchDir);
        string md = File.ReadAllText(reportPath);

        Assert.DoesNotContain("21.4 FPS", md, StringComparison.Ordinal);
        Assert.DoesNotContain("17/17", md, StringComparison.Ordinal);
        Assert.DoesNotContain("14–15ms", md, StringComparison.Ordinal);
        Assert.DoesNotContain("0.09%", md, StringComparison.Ordinal);
        Assert.DoesNotContain("141.5 MB", md, StringComparison.Ordinal);
        Assert.DoesNotContain("141–152 MB", md, StringComparison.Ordinal);
    }
}
