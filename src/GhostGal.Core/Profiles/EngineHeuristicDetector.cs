namespace GhostGal.Core.Profiles;

public sealed record EngineDetectionHint(
    GameEnginePreset Preset,
    string EngineDisplayName,
    bool IsConfident);

/// <summary>
/// Strictly read-only window class and executable filename heuristics for suggesting default
/// engine action bindings when attaching a brand-new Galgame. Zero memory reading or injection.
/// </summary>
public static class EngineHeuristicDetector
{
    public static EngineDetectionHint Detect(string? className, string? exeFileName)
    {
        string cls = (className ?? string.Empty).Trim();
        string exe = (exeFileName ?? string.Empty).Trim();

        // Standard Win32 modal dialogs (e.g., Steam startup prompt / error dialogs) are never game engines.
        if (string.Equals(cls, "#32770", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.UniversalAdv, "通用 ADV", IsConfident: false);
        }

        if (cls.Equals("CoreSystem2", StringComparison.OrdinalIgnoreCase) ||
            cls.Contains("CatSystem", StringComparison.OrdinalIgnoreCase) ||
            exe.Contains("cs2", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.CatSystem2, "CatSystem2", IsConfident: true);
        }

        if (cls.Equals("TVPMainWindow", StringComparison.OrdinalIgnoreCase) ||
            cls.Equals("TApplication", StringComparison.OrdinalIgnoreCase) ||
            exe.Contains("krkr", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.KirikiriArtemis, "KirikiriZ / KAG", IsConfident: true);
        }

        if (cls.Contains("Artemis", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.KirikiriArtemis, "Artemis", IsConfident: true);
        }

        if (cls.Equals("UnityWndClass", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.Unity, "Unity", IsConfident: true);
        }

        if (cls.Equals("SDL_app", StringComparison.OrdinalIgnoreCase) ||
            exe.Contains("renpy", StringComparison.OrdinalIgnoreCase))
        {
            return new EngineDetectionHint(GameEnginePreset.RenPy, "Ren'Py / SDL", IsConfident: true);
        }

        return new EngineDetectionHint(GameEnginePreset.UniversalAdv, "通用 ADV", IsConfident: false);
    }
}
