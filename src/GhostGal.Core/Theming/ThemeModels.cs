using GhostGal.Core.Overlay;
using GhostGal.Core.Profiles;

namespace GhostGal.Core.Theming;

public enum AppThemeMode
{
    System = 0,
    Dark = 1,
    Light = 2,
}

public enum ResolvedTheme
{
    Dark = 0,
    Light = 1,
}

public readonly record struct RgbColor(byte R, byte G, byte B);

public readonly record struct ParallaxOffset(double X, double Y);

public enum TrayVisualState
{
    Standby = 0,
    Attached = 1,
    Disguise = 2,
    BossHidden = 3,
}

public static class TrayVisualStateResolver
{
    public static TrayVisualState Resolve(OverlayRunState runState, OverlayViewMode viewMode) =>
        runState switch
        {
            OverlayRunState.BossHidden => TrayVisualState.BossHidden,
            OverlayRunState.AttachedActive when viewMode == OverlayViewMode.TextDisguise => TrayVisualState.Disguise,
            OverlayRunState.AttachedActive => TrayVisualState.Attached,
            _ => TrayVisualState.Standby,
        };
}

/// <summary>
/// Pure motion and parallax math supporting zero-idle-CPU event-driven UI micro-interactions
/// while honoring OS reduced-motion preferences.
/// </summary>
public static class MotionMath
{
    public static ParallaxOffset ComputeParallaxOffset(
        double pointerX,
        double pointerY,
        double surfaceWidth,
        double surfaceHeight,
        double maxOffsetPx = 22.0)
    {
        if (!double.IsFinite(pointerX) || !double.IsFinite(pointerY) ||
            !double.IsFinite(surfaceWidth) || !double.IsFinite(surfaceHeight) ||
            !double.IsFinite(maxOffsetPx) ||
            surfaceWidth <= 1.0 || surfaceHeight <= 1.0 || maxOffsetPx <= 0.0)
        {
            return new ParallaxOffset(0.0, 0.0);
        }

        double nx = Math.Clamp(((pointerX / surfaceWidth) - 0.5) * 2.0, -1.0, 1.0);
        double ny = Math.Clamp(((pointerY / surfaceHeight) - 0.5) * 2.0, -1.0, 1.0);
        return new ParallaxOffset(nx * maxOffsetPx, ny * maxOffsetPx);
    }

    public static int ScaleDurationMs(int baseDurationMs, bool animationsEnabled)
    {
        if (!animationsEnabled || baseDurationMs <= 0) return 0;
        return Math.Clamp(baseDurationMs, 0, 1200);
    }
}

public static class ThemeResolver
{
    public static ResolvedTheme Resolve(AppThemeMode preference, bool systemUsesLightTheme) =>
        preference switch
        {
            AppThemeMode.Dark => ResolvedTheme.Dark,
            AppThemeMode.Light => ResolvedTheme.Light,
            _ => systemUsesLightTheme ? ResolvedTheme.Light : ResolvedTheme.Dark,
        };

    public static AppThemeMode CycleNext(AppThemeMode current) =>
        current switch
        {
            AppThemeMode.System => AppThemeMode.Dark,
            AppThemeMode.Dark => AppThemeMode.Light,
            _ => AppThemeMode.System,
        };
}

/// <summary>
/// Pure WCAG relative-luminance accent color adapter so Windows system accent colors remain legible
/// on both Dark and Light Fluent glass surfaces without washing out or becoming invisible.
/// </summary>
public static class ThemeAccentMath
{
    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linearize(r)) + (0.7152 * Linearize(g)) + (0.0722 * Linearize(b));
    }

    public static RgbColor AdjustAccentForSurface(byte r, byte g, byte b, ResolvedTheme theme)
    {
        double lum = RelativeLuminance(r, g, b);
        if (theme == ResolvedTheme.Dark)
        {
            // Keep Dark-mode accent bright enough (>= 0.22 luminance) by blending toward crisp sky-blue highlight if too dark.
            if (lum >= 0.22) return new RgbColor(r, g, b);

            const byte targetR = 96;
            const byte targetG = 185;
            const byte targetB = 255;
            for (int step = 1; step <= 10; step++)
            {
                double t = step / 10.0;
                byte nr = (byte)Math.Round(r + ((targetR - r) * t));
                byte ng = (byte)Math.Round(g + ((targetG - g) * t));
                byte nb = (byte)Math.Round(b + ((targetB - b) * t));
                if (RelativeLuminance(nr, ng, nb) >= 0.22)
                {
                    return new RgbColor(nr, ng, nb);
                }
            }

            return new RgbColor(targetR, targetG, targetB);
        }

        // Keep Light-mode accent deep enough (<= 0.26 luminance) so white button labels & borders stay crisp.
        if (lum <= 0.26) return new RgbColor(r, g, b);

        const byte lightTargetR = 14;
        const byte lightTargetG = 104;
        const byte lightTargetB = 212;
        for (int step = 1; step <= 10; step++)
        {
            double t = step / 10.0;
            byte nr = (byte)Math.Round(r + ((lightTargetR - r) * t));
            byte ng = (byte)Math.Round(g + ((lightTargetG - g) * t));
            byte nb = (byte)Math.Round(b + ((lightTargetB - b) * t));
            if (RelativeLuminance(nr, ng, nb) <= 0.26)
            {
                return new RgbColor(nr, ng, nb);
            }
        }

        return new RgbColor(lightTargetR, lightTargetG, lightTargetB);
    }

    /// <summary>
    /// Derives a harmonious analogous secondary aurora hue from the Windows system accent
    /// by rotating hue +42 degrees in HSL space and clamping luminance for Dark/Light backdrops.
    /// </summary>
    public static RgbColor DeriveSecondaryAuroraAccent(RgbColor primary, ResolvedTheme theme)
    {
        RgbToHsl(primary, out double h, out double s, out double l);
        double nextH = (h + 42.0) % 360.0;
        double nextS = Math.Clamp(Math.Max(s, 0.58), 0.45, 0.88);
        double nextL = theme == ResolvedTheme.Dark
            ? Math.Clamp(Math.Max(l, 0.68), 0.68, 0.76)
            : Math.Clamp(l, 0.38, 0.54);
        return HslToRgb(nextH, nextS, nextL);
    }

    private static void RgbToHsl(RgbColor c, out double h, out double s, out double l)
    {
        double r = c.R / 255.0;
        double g = c.G / 255.0;
        double b = c.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;
        double d = max - min;
        if (d < 1e-6)
        {
            h = 215.0;
            s = 0.0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = ((g - b) / d) + (g < b ? 6.0 : 0.0);
        else if (max == g) h = ((b - r) / d) + 2.0;
        else h = ((r - g) / d) + 4.0;
        h *= 60.0;
    }

    private static RgbColor HslToRgb(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs((2.0 * l) - 1.0)) * s;
        double x = c * (1.0 - Math.Abs(((h / 60.0) % 2.0) - 1.0));
        double m = l - (c * 0.5);
        double r1, g1, b1;
        if (h < 60) { r1 = c; g1 = x; b1 = 0; }
        else if (h < 120) { r1 = x; g1 = c; b1 = 0; }
        else if (h < 180) { r1 = 0; g1 = c; b1 = x; }
        else if (h < 240) { r1 = 0; g1 = x; b1 = c; }
        else if (h < 300) { r1 = x; g1 = 0; b1 = c; }
        else { r1 = c; g1 = 0; b1 = x; }

        return new RgbColor(
            (byte)Math.Clamp(Math.Round((r1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((g1 + m) * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round((b1 + m) * 255.0), 0, 255));
    }
}

public static class CandidateSearchFilter
{
    public static bool Matches(string processName, string title, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return true;
        }

        string[] tokens = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string token in tokens)
        {
            bool inProc = !string.IsNullOrEmpty(processName) &&
                          processName.Contains(token, StringComparison.OrdinalIgnoreCase);
            bool inTitle = !string.IsNullOrEmpty(title) &&
                           title.Contains(token, StringComparison.OrdinalIgnoreCase);
            if (!inProc && !inTitle)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// Deterministic, WCAG-checked muted office color palette for differentiating dialogue speakers
/// without breaking Terminal / IDE / Spreadsheet disguise cohesion across Dark and Light themes.
/// </summary>
public static class SpeakerColorPalette
{
    private static readonly RgbColor[] DarkSwatches =
    [
        new(110, 205, 255), // Sky Blue (lum ~0.55)
        new(112, 224, 178), // Mint Emerald
        new(244, 194, 118), // Warm Amber
        new(196, 168, 255), // Soft Lavender
        new(255, 164, 178), // Muted Coral
        new(142, 218, 224), // Teal Cyan
        new(208, 222, 126), // Sage Lime
        new(236, 180, 226), // Dusty Rose
    ];

    private static readonly RgbColor[] LightSwatches =
    [
        new(11, 102, 178),  // Deep Cerulean (lum ~0.13)
        new(13, 122, 92),   // Deep Forest Teal
        new(158, 92, 16),   // Deep Ochre
        new(104, 68, 176),  // Deep Indigo
        new(166, 48, 72),   // Deep Burgundy
        new(14, 116, 132),  // Deep Cyan
        new(86, 116, 22),   // Deep Olive
        new(138, 56, 124),  // Deep Plum
    ];

    public static RgbColor Resolve(string? speaker, ResolvedTheme theme)
    {
        var palette = theme == ResolvedTheme.Dark ? DarkSwatches : LightSwatches;
        if (string.IsNullOrWhiteSpace(speaker))
        {
            return palette[0];
        }

        string trimmed = speaker.Trim();
        uint hash = 2166136261u;
        foreach (char ch in trimmed)
        {
            hash ^= ch;
            hash *= 16777619u;
        }

        return palette[hash % (uint)palette.Length];
    }
}
