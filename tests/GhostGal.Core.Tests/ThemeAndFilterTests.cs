using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;
using GhostGal.Core.Theming;
using Xunit;

namespace GhostGal.Core.Tests;

public sealed class ThemeAndFilterTests
{
    [Theory]
    [InlineData(AppThemeMode.System, true, ResolvedTheme.Light)]
    [InlineData(AppThemeMode.System, false, ResolvedTheme.Dark)]
    [InlineData(AppThemeMode.Light, false, ResolvedTheme.Light)]
    [InlineData(AppThemeMode.Dark, true, ResolvedTheme.Dark)]
    public void ThemeResolver_ResolvesSystemAndExplicitModesCorrectly(
        AppThemeMode preference,
        bool systemUsesLightTheme,
        ResolvedTheme expected)
    {
        Assert.Equal(expected, ThemeResolver.Resolve(preference, systemUsesLightTheme));
    }

    [Fact]
    public void ThemeResolver_NextMode_CyclesSystemDarkLight()
    {
        Assert.Equal(AppThemeMode.Dark, ThemeResolver.CycleNext(AppThemeMode.System));
        Assert.Equal(AppThemeMode.Light, ThemeResolver.CycleNext(AppThemeMode.Dark));
        Assert.Equal(AppThemeMode.System, ThemeResolver.CycleNext(AppThemeMode.Light));
    }

    [Fact]
    public void ThemeAccentMath_ClampsExtremeLuminanceForDarkAndLightLegibility()
    {
        // Pure black accent on Dark theme must brighten enough to remain visible.
        var darkAdjusted = ThemeAccentMath.AdjustAccentForSurface(0, 0, 0, ResolvedTheme.Dark);
        Assert.True(ThemeAccentMath.RelativeLuminance(darkAdjusted.R, darkAdjusted.G, darkAdjusted.B) >= 0.18);

        // Pure white accent on Light theme must darken enough to remain legible.
        var lightAdjusted = ThemeAccentMath.AdjustAccentForSurface(255, 255, 255, ResolvedTheme.Light);
        Assert.True(ThemeAccentMath.RelativeLuminance(lightAdjusted.R, lightAdjusted.G, lightAdjusted.B) <= 0.35);
    }

    [Theory]
    [InlineData("SabbatOfTheWitch.exe", "Sabbat of the Witch - Steam", null, true)]
    [InlineData("SabbatOfTheWitch.exe", "Sabbat of the Witch - Steam", "   ", true)]
    [InlineData("SabbatOfTheWitch.exe", "Sabbat of the Witch - Steam", "sabbat steam", true)]
    [InlineData("GameEngine.exe", "千恋＊万花", "千恋 game", true)]
    [InlineData("GameEngine.exe", "千恋＊万花", "千恋 unity", false)]
    public void CandidateSearchFilter_MatchesAllWhitespaceSeparatedTokensCaseInsensitively(
        string processName,
        string title,
        string? query,
        bool expected)
    {
        Assert.Equal(expected, CandidateSearchFilter.Matches(processName, title, query));
    }

    [Fact]
    public void MotionMath_ComputesBoundedParallaxAndRespectsReducedMotion()
    {
        var center = MotionMath.ComputeParallaxOffset(400, 300, 800, 600, maxOffsetPx: 24);
        Assert.Equal(0.0, center.X, 3);
        Assert.Equal(0.0, center.Y, 3);

        var farCorner = MotionMath.ComputeParallaxOffset(2000, -500, 800, 600, maxOffsetPx: 24);
        Assert.Equal(24.0, farCorner.X, 3);
        Assert.Equal(-24.0, farCorner.Y, 3);

        var degenerate = MotionMath.ComputeParallaxOffset(double.NaN, 100, 0, 0, maxOffsetPx: 24);
        Assert.Equal(0.0, degenerate.X, 3);
        Assert.Equal(0.0, degenerate.Y, 3);

        Assert.Equal(0, MotionMath.ScaleDurationMs(220, animationsEnabled: false));
        Assert.Equal(220, MotionMath.ScaleDurationMs(220, animationsEnabled: true));
    }

    [Fact]
    public void ThemeAccentMath_DerivesHarmonizedSecondaryAuroraColor()
    {
        var sky = new RgbColor(56, 189, 248);
        var darkSec = ThemeAccentMath.DeriveSecondaryAuroraAccent(sky, ResolvedTheme.Dark);
        var lightSec = ThemeAccentMath.DeriveSecondaryAuroraAccent(sky, ResolvedTheme.Light);

        Assert.NotEqual(sky, darkSec);
        Assert.NotEqual(sky, lightSec);
        Assert.True(ThemeAccentMath.RelativeLuminance(darkSec.R, darkSec.G, darkSec.B) >= 0.14);
        Assert.True(ThemeAccentMath.RelativeLuminance(lightSec.R, lightSec.G, lightSec.B) <= 0.45);
    }

    [Theory]
    [InlineData(OverlayRunState.Detached, OverlayViewMode.FullVisual, TrayVisualState.Standby)]
    [InlineData(OverlayRunState.AttachedActive, OverlayViewMode.FullVisual, TrayVisualState.Attached)]
    [InlineData(OverlayRunState.AttachedActive, OverlayViewMode.CroppedStrip, TrayVisualState.Attached)]
    [InlineData(OverlayRunState.AttachedActive, OverlayViewMode.TextDisguise, TrayVisualState.Disguise)]
    [InlineData(OverlayRunState.BossHidden, OverlayViewMode.TextDisguise, TrayVisualState.BossHidden)]
    public void TrayVisualStateResolver_MapsLifecycleAndViewModeDeterministically(
        OverlayRunState runState,
        OverlayViewMode viewMode,
        TrayVisualState expected)
    {
        Assert.Equal(expected, TrayVisualStateResolver.Resolve(runState, viewMode));
    }
}
