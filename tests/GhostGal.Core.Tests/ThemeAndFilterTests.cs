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
}
