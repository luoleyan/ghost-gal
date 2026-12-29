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
    bool PeekAutoReturnOnClick = true)
{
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
            PeekAutoReturnOnClick: true);

    public GameProfile Normalize()
    {
        float desat = float.IsFinite(DesaturationAmount) ? Math.Clamp(DesaturationAmount, 0.0f, 1.0f) : 0.0f;
        byte normal = Math.Clamp(NormalAlpha, (byte)38, (byte)255);
        byte dodged = Math.Clamp(DodgedAlpha, (byte)13, (byte)255);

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

        return this with
        {
            ProfileKey = string.IsNullOrWhiteSpace(ProfileKey) ? ProfileKeyHelper.ComputeExeHash(ExeFileName) : ProfileKey.Trim().ToLowerInvariant(),
            ExeFileName = string.IsNullOrWhiteSpace(ExeFileName) ? "unknown.exe" : ExeFileName.Trim(),
            ModeBounds = bounds,
            NormalAlpha = normal,
            DodgedAlpha = dodged,
            DesaturationAmount = desat,
            ActionBindings = actions,
            // M2 global constraint: enforce PostMessageOnly (Tier 2 SendInput deferred).
            InputStrategy = InputForwardStrategy.PostMessageOnly,
        };
    }
}

public sealed record AppSettings(
    int SchemaVersion,
    AppThemeMode ThemeMode,
    HotkeyPresetKind ActiveHotkeyPreset,
    List<HotkeyBinding> CustomHotkeys,
    TranslationProviderConfig? TranslationConfig = null)
{
    public const int CurrentSchemaVersion = 1;

    public TranslationProviderConfig EffectiveTranslationConfig =>
        (TranslationConfig ?? TranslationProviderConfig.CreateDefault()).Normalize();

    public static AppSettings CreateDefault() =>
        new(
            SchemaVersion: CurrentSchemaVersion,
            ThemeMode: AppThemeMode.System,
            ActiveHotkeyPreset: HotkeyPresetKind.DefaultSafe,
            CustomHotkeys: new List<HotkeyBinding>(),
            TranslationConfig: TranslationProviderConfig.CreateDefault());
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
