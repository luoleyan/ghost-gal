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
