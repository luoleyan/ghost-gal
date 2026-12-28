using GhostGal.SpikeCommon.Telemetry;
using Xunit;

namespace GhostGal.SpikeCommon.Tests;

public sealed class SpikeMetricsTests
{
    [Fact]
    public void ComputeFrameTimeline_CalculatesFirstFrameMaxGapLastToEndAndLongestNoFrameStreak()
    {
        long[] frames = [1120, 1136, 1153, 1450, 1466];
        var stats = SpikeMetricsCalculator.ComputeFrameTimeline(frames, windowStartMs: 1000, windowEndMs: 2000);

        Assert.Equal(5, stats.TotalFrames);
        Assert.Equal(120, stats.FirstFrameLatencyMs);
        Assert.Equal(297, stats.MaxFrameGapMs);
        Assert.Equal(534, stats.LastFrameToEndGapMs);
        Assert.Equal(534, stats.LongestNoFrameStreakMs);
        Assert.Equal(1000, stats.ElapsedMs);
        Assert.Equal(5.0, stats.AverageFps, precision: 2);
    }

    [Fact]
    public void ComputeFrameTimeline_ZeroFrames_SetsLongestNoFrameStreakToElapsedAndNullFirstFrame()
    {
        var stats = SpikeMetricsCalculator.ComputeFrameTimeline([], windowStartMs: 500, windowEndMs: 3500);

        Assert.Equal(0, stats.TotalFrames);
        Assert.Null(stats.FirstFrameLatencyMs);
        Assert.Equal(0, stats.MaxFrameGapMs);
        Assert.Equal(3000, stats.LastFrameToEndGapMs);
        Assert.Equal(3000, stats.LongestNoFrameStreakMs);
    }

    [Fact]
    public void PathSanitizer_RedactsPrivateDirectoryAndPreservesFileName()
    {
        string sanitized = PathSanitizer.SanitizeExecutablePath(@"C:\Users\alice\SecretGames\MyGal\game.exe");

        Assert.DoesNotContain("alice", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SecretGames", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("<REDACTED>\\game.exe", sanitized);
    }
}
