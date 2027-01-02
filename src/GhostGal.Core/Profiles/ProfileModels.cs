using System.Security.Cryptography;
using System.Text;
using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Ocr;
using GhostGal.Core.Recovery;
using GhostGal.Core.Theming;
using GhostGal.Core.Translation;

namespace GhostGal.Core.Profiles;

public enum OverlayViewMode
{
    FullVisual = 0,
    CroppedStrip = 1,
    TextDisguise = 2,
}

public enum GameActionType
{
    Next = 0,
    Auto = 1,
    Skip = 2,
    BacklogUp = 3,
    BacklogDown = 4,
    HideGameUi = 5,
    BossPauseKey = 6,
}

public enum GameActionInputKind
{
    Unbound = 0,
    Key = 1,
    ClientClick = 2,
    Wheel = 3,
}

public sealed record GameActionBinding(
    GameActionInputKind Kind,
    ushort VirtualKey = 0,
    double NormalizedX = 0.5,
    double NormalizedY = 0.5,
    int WheelDelta = 0)
{
    public static GameActionBinding Unbound { get; } = new(GameActionInputKind.Unbound);

    public static GameActionBinding FromKey(ushort virtualKey) =>
        new(GameActionInputKind.Key, VirtualKey: virtualKey);

    public static GameActionBinding FromWheel(int wheelDelta) =>
        new(GameActionInputKind.Wheel, WheelDelta: wheelDelta);

    public static GameActionBinding FromClientClick(double normalizedX, double normalizedY) =>
        new(GameActionInputKind.ClientClick,
            NormalizedX: Math.Clamp(normalizedX, 0.0, 1.0),
            NormalizedY: Math.Clamp(normalizedY, 0.0, 1.0));
}

public enum GameEnginePreset
{
    UniversalAdv = 0,
    KirikiriArtemis = 1,
    RenPy = 2,
    Unity = 3,
    CatSystem2 = 4,
}

public static class GameEnginePresets
{
    public static Dictionary<GameActionType, GameActionBinding> BuildBindings(GameEnginePreset preset) =>
        preset switch
        {
            GameEnginePreset.KirikiriArtemis => new Dictionary<GameActionType, GameActionBinding>
            {
                [GameActionType.Next] = GameActionBinding.FromKey(0x0D /* VK_RETURN */),
                [GameActionType.Auto] = GameActionBinding.FromKey(0x41 /* A */),
                [GameActionType.Skip] = GameActionBinding.FromKey(0x46 /* F */),
                [GameActionType.BacklogUp] = GameActionBinding.FromWheel(120),
                [GameActionType.BacklogDown] = GameActionBinding.FromWheel(-120),
                [GameActionType.HideGameUi] = GameActionBinding.FromKey(0x20 /* VK_SPACE */),
                [GameActionType.BossPauseKey] = GameActionBinding.Unbound,
            },
            GameEnginePreset.RenPy => new Dictionary<GameActionType, GameActionBinding>
            {
                [GameActionType.Next] = GameActionBinding.FromKey(0x20 /* VK_SPACE */),
                [GameActionType.Auto] = GameActionBinding.FromKey(0x41 /* A */),
                [GameActionType.Skip] = GameActionBinding.FromKey(0x09 /* VK_TAB */),
                [GameActionType.BacklogUp] = GameActionBinding.FromWheel(120),
                [GameActionType.BacklogDown] = GameActionBinding.FromWheel(-120),
                [GameActionType.HideGameUi] = GameActionBinding.FromKey(0x48 /* H */),
                [GameActionType.BossPauseKey] = GameActionBinding.Unbound,
            },
            GameEnginePreset.Unity => new Dictionary<GameActionType, GameActionBinding>
            {
                [GameActionType.Next] = GameActionBinding.FromKey(0x0D /* VK_RETURN */),
                [GameActionType.Auto] = GameActionBinding.FromKey(0x41 /* A */),
                [GameActionType.Skip] = GameActionBinding.FromKey(0x11 /* VK_CONTROL */),
                [GameActionType.BacklogUp] = GameActionBinding.FromKey(0x21 /* VK_PRIOR / PageUp */),
                [GameActionType.BacklogDown] = GameActionBinding.FromKey(0x22 /* VK_NEXT / PageDown */),
                [GameActionType.HideGameUi] = GameActionBinding.FromKey(0x48 /* H */),
                [GameActionType.BossPauseKey] = GameActionBinding.Unbound,
            },
            GameEnginePreset.CatSystem2 => new Dictionary<GameActionType, GameActionBinding>
            {
                [GameActionType.Next] = GameActionBinding.FromKey(0x0D /* VK_RETURN */),
                [GameActionType.Auto] = GameActionBinding.FromKey(0x41 /* A */),
                [GameActionType.Skip] = GameActionBinding.FromKey(0x11 /* VK_CONTROL */),
                [GameActionType.BacklogUp] = GameActionBinding.FromWheel(120),
                [GameActionType.BacklogDown] = GameActionBinding.FromWheel(-120),
                [GameActionType.HideGameUi] = GameActionBinding.FromKey(0x20 /* VK_SPACE */),
                [GameActionType.BossPauseKey] = GameActionBinding.Unbound,
            },
            _ => new Dictionary<GameActionType, GameActionBinding>
            {
                [GameActionType.Next] = GameActionBinding.FromKey(0x0D /* VK_RETURN */),
                [GameActionType.Auto] = GameActionBinding.FromKey(0x41 /* A */),
                [GameActionType.Skip] = GameActionBinding.FromKey(0x11 /* VK_CONTROL */),
                [GameActionType.BacklogUp] = GameActionBinding.FromWheel(120),
                [GameActionType.BacklogDown] = GameActionBinding.FromWheel(-120),
                [GameActionType.HideGameUi] = GameActionBinding.FromKey(0x20 /* VK_SPACE */),
                [GameActionType.BossPauseKey] = GameActionBinding.Unbound,
            },
        };
}

public enum InputForwardStrategy
{
    PostMessageOnly = 0,
}

public sealed record GameProfile(
    string ProfileKey,
    string ExeFileName,
    NormalizedRect? DialogueRoi,
    NormalizedRect? SpeakerRoi,
    Dictionary<OverlayViewMode, PixelRect> ModeBounds,
    StowStrategy StowStrategy,
    bool BossKeyHideTargetWindow,
    bool ExcludeFromCapture,
    byte NormalAlpha,
    byte DodgedAlpha,
    float DesaturationAmount,
    Dictionary<GameActionType, GameActionBinding> ActionBindings,
    InputForwardStrategy InputStrategy = InputForwardStrategy.PostMessageOnly,
    OcrEnginePreference OcrEnginePreference = OcrEnginePreference.WinRtBuiltIn,
    OcrLanguage OcrLanguage = OcrLanguage.Auto,
    TranslationMode TranslationMode = TranslationMode.OriginalOnly,
    DisguiseSkinKind ActiveSkin = DisguiseSkinKind.Terminal,
    bool PeekAutoReturnOnClick = true,
    double DisguiseFontSize = 12.5,
    double DisguiseLineHeight = 1.35,
    string? CustomDisguiseHeaderTitle = null,
    string? CustomDisguiseStatusText = null,
    Dictionary<string, string>? Glossary = null,
    bool StealthAutoHideButtons = false,
    OcrPreprocessMode OcrPreprocessMode = OcrPreprocessMode.None,
    byte OcrBinarizeThreshold = 160,
    float? TargetVolume = null,
    float DimmingAmount = 0.0f,
    float PrivacyBlurAmount = 0.0f,
    bool StripOcrControlSymbols = true,
    List<string>? OcrNoiseTerms = null)
{
    public const double DefaultDisguiseFontSize = 12.5;
    public const double DefaultDisguiseLineHeight = 1.35;
    public const byte DefaultOcrBinarizeThreshold = 160;
    public const int MaxGlossaryEntries = 200;
    public const int MaxOcrNoiseTerms = 50;
    public const float MaxDimmingAmount = 0.75f;

    public static GameProfile CreateDefault(
        string profileKey,
        string exeFileName,
        GameEnginePreset preset = GameEnginePreset.UniversalAdv) =>
        new(
            ProfileKey: string.IsNullOrWhiteSpace(profileKey) ? ProfileKeyHelper.ComputeExeHash(exeFileName) : profileKey,
            ExeFileName: string.IsNullOrWhiteSpace(exeFileName) ? "unknown.exe" : exeFileName.Trim(),
            DialogueRoi: null,
            SpeakerRoi: null,
            ModeBounds: new Dictionary<OverlayViewMode, PixelRect>(),
            StowStrategy: RecoveryDefaults.DefaultStowStrategy,
            BossKeyHideTargetWindow: true,
            ExcludeFromCapture: false,
            NormalAlpha: 235,
            DodgedAlpha: 26,
            DesaturationAmount: 0.0f,
            ActionBindings: GameEnginePresets.BuildBindings(preset),
            InputStrategy: InputForwardStrategy.PostMessageOnly,
            OcrEnginePreference: OcrEnginePreference.WinRtBuiltIn,
            OcrLanguage: OcrLanguage.Auto,
            TranslationMode: TranslationMode.OriginalOnly,
            ActiveSkin: DisguiseSkinKind.Terminal,
            PeekAutoReturnOnClick: true,
            DisguiseFontSize: DefaultDisguiseFontSize,
            DisguiseLineHeight: DefaultDisguiseLineHeight,
            CustomDisguiseHeaderTitle: null,
            CustomDisguiseStatusText: null,
            Glossary: new Dictionary<string, string>(),
            StealthAutoHideButtons: false,
            OcrPreprocessMode: OcrPreprocessMode.None,
            OcrBinarizeThreshold: DefaultOcrBinarizeThreshold,
            TargetVolume: null,
            DimmingAmount: 0.0f,
            PrivacyBlurAmount: 0.0f,
            StripOcrControlSymbols: true,
            OcrNoiseTerms: new List<string>());

    public GameProfile Normalize()
    {
        float desat = float.IsFinite(DesaturationAmount) ? Math.Clamp(DesaturationAmount, 0.0f, 1.0f) : 0.0f;
        byte normal = Math.Clamp(NormalAlpha, (byte)38, (byte)255);
        byte dodged = Math.Clamp(DodgedAlpha, (byte)13, (byte)255);
        double fontSize = double.IsFinite(DisguiseFontSize)
            ? Math.Clamp(DisguiseFontSize, 10.0, 22.0)
            : DefaultDisguiseFontSize;
        double lineHeight = double.IsFinite(DisguiseLineHeight)
            ? Math.Clamp(DisguiseLineHeight, 1.0, 2.0)
            : DefaultDisguiseLineHeight;

        var bounds = ModeBounds is null
            ? new Dictionary<OverlayViewMode, PixelRect>()
            : new Dictionary<OverlayViewMode, PixelRect>(ModeBounds);

        var actions = GameEnginePresets.BuildBindings(GameEnginePreset.UniversalAdv);
        if (ActionBindings is not null)
        {
            foreach (var kvp in ActionBindings)
            {
                if (kvp.Value is not null)
                {
                    actions[kvp.Key] = kvp.Value;
                }
            }
        }

        var cleanGlossary = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Glossary is not null)
        {
            foreach (var kvp in Glossary)
            {
                if (cleanGlossary.Count >= MaxGlossaryEntries) break;
                string? key = SanitizeSingleLine(kvp.Key, maxLength: 64);
                string? val = SanitizeSingleLine(kvp.Value, maxLength: 64);
                if (key is not null && val is not null)
                {
                    cleanGlossary[key] = val;
                }
            }
        }

        byte threshold = Math.Clamp(OcrBinarizeThreshold, (byte)40, (byte)235);
        float? targetVol = TargetVolume.HasValue && float.IsFinite(TargetVolume.Value)
            ? Math.Clamp(TargetVolume.Value, 0.0f, 1.0f)
            : null;
        float dimming = float.IsFinite(DimmingAmount) ? Math.Clamp(DimmingAmount, 0.0f, MaxDimmingAmount) : 0.0f;
        float blur = float.IsFinite(PrivacyBlurAmount) ? Math.Clamp(PrivacyBlurAmount, 0.0f, 1.0f) : 0.0f;

        var cleanNoiseTerms = new List<string>();
        if (OcrNoiseTerms is not null)
        {
            var seenNoise = new HashSet<string>(StringComparer.Ordinal);
            foreach (string rawTerm in OcrNoiseTerms)
            {
                if (cleanNoiseTerms.Count >= MaxOcrNoiseTerms) break;
                string? clean = SanitizeSingleLine(rawTerm, maxLength: 48);
                if (clean is not null && seenNoise.Add(clean))
                {
                    cleanNoiseTerms.Add(clean);
                }
            }
        }

        string rawExeName = string.IsNullOrWhiteSpace(ExeFileName) ? "unknown.exe" : Path.GetFileName(ExeFileName.Trim());
        string safeExeName = SanitizeSingleLine(rawExeName, maxLength: 128) ?? "unknown.exe";

        return this with
        {
            ProfileKey = string.IsNullOrWhiteSpace(ProfileKey) ? ProfileKeyHelper.ComputeExeHash(safeExeName) : ProfileKey.Trim().ToLowerInvariant(),
            ExeFileName = safeExeName,
            ModeBounds = bounds,
            NormalAlpha = normal,
            DodgedAlpha = dodged,
            DesaturationAmount = desat,
            ActionBindings = actions,
            // Enforce PostMessageOnly (Tier 2 SendInput deferred).
            InputStrategy = InputForwardStrategy.PostMessageOnly,
            DisguiseFontSize = fontSize,
            DisguiseLineHeight = lineHeight,
            CustomDisguiseHeaderTitle = SanitizeSingleLine(CustomDisguiseHeaderTitle, maxLength: 80),
            CustomDisguiseStatusText = SanitizeSingleLine(CustomDisguiseStatusText, maxLength: 60),
            Glossary = cleanGlossary,
            OcrBinarizeThreshold = threshold,
            TargetVolume = targetVol,
            DimmingAmount = dimming,
            PrivacyBlurAmount = blur,
            OcrNoiseTerms = cleanNoiseTerms,
        };
    }

    public static string? SanitizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength));
        bool prevSpace = false;
        foreach (char ch in value)
        {
            if (ch is '\r' or '\n' or '\t' or ' ')
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else if (!char.IsControl(ch))
            {
                sb.Append(ch);
                prevSpace = false;
            }

            if (sb.Length >= maxLength)
            {
                break;
            }
        }

        string cleaned = sb.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}

public sealed record AppSettings(
    int SchemaVersion,
    AppThemeMode ThemeMode,
    HotkeyPresetKind ActiveHotkeyPreset,
    List<HotkeyBinding> CustomHotkeys,
    TranslationProviderConfig? TranslationConfig = null,
    string? LastAttachedProfileKey = null,
    string? LastAttachedExeName = null)
{
    public const int CurrentSchemaVersion = 1;

    public TranslationProviderConfig EffectiveTranslationConfig =>
        (TranslationConfig ?? TranslationProviderConfig.CreateDefault()).Normalize();

    public string? SanitizedLastAttachedExeName =>
        string.IsNullOrWhiteSpace(LastAttachedExeName)
            ? null
            : GameProfile.SanitizeSingleLine(Path.GetFileName(LastAttachedExeName.Trim()), maxLength: 128);

    public static AppSettings CreateDefault() =>
        new(
            SchemaVersion: CurrentSchemaVersion,
            ThemeMode: AppThemeMode.System,
            ActiveHotkeyPreset: HotkeyPresetKind.DefaultSafe,
            CustomHotkeys: new List<HotkeyBinding>(),
            TranslationConfig: TranslationProviderConfig.CreateDefault(),
            LastAttachedProfileKey: null,
            LastAttachedExeName: null);
}

public static class ProfileKeyHelper
{
    public static string ComputeExeHash(string? normalizedExePath)
    {
        if (string.IsNullOrWhiteSpace(normalizedExePath))
        {
            return "unknown";
        }

        string canonical = normalizedExePath.Trim().Replace('/', '\\').ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
