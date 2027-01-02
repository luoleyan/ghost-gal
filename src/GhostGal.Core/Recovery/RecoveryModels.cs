using GhostGal.Core.Geometry;

namespace GhostGal.Core.Recovery;

public enum StowStrategy
{
    ZBottomAndHideTaskbar,
    OffscreenAndHideTaskbar,
    KeepInPlace,
}

public static class RecoveryDefaults
{
    /// <summary>
    /// Phase 0 empirical ruling: ZBottomAndHideTaskbar keeps continuous WGC frames on Win11 DWM
    /// while Offscreen coordinates can freeze GDI/WinForms renderers; Offscreen remains opt-in.
    /// </summary>
    public static StowStrategy DefaultStowStrategy => StowStrategy.ZBottomAndHideTaskbar;
}

public enum MutationKey
{
    TaskbarTab,
    AltTabExStyle,
    WindowBounds,
    BossKeyVisibility,
    AudioMute,
    AudioVolume,
}

public enum MutationStage
{
    None,
    Intent,
    Applied,
    Restored,
    NotApplicable,
    DegradedNoEffect,
    RestoreUncertain,
}

public enum IdentityVerificationStatus
{
    IdentityMatched,
    TargetProcessConfirmedExited,
    ProcessAliveHwndMismatch,
    IdentityUnverifiable,
}

public sealed record TargetIdentityFingerprint(
    int Pid,
    DateTimeOffset ProcessStartTimeUtc,
    string NormalizedExePath,
    long Hwnd,
    string WindowClassName);

public sealed record OriginalWindowSnapshot(
    PixelRect NormalRect,
    int ShowCmd,
    bool WasVisible,
    bool WasMinimized,
    long OriginalExStyle,
    bool WasTopmost,
    bool HadTaskbarTab,
    bool WasAudioMuted,
    float OriginalAudioVolume);

public sealed record PreBossState(
    bool OverlayWasVisible,
    bool TargetWasVisible,
    bool TargetWasMinimized,
    bool TargetWasMuted,
    bool HidTargetWindowByBossKey,
    bool MutedByBossKey);

public sealed record RecoveryJournal(
    int SchemaVersion,
    TargetIdentityFingerprint Identity,
    OriginalWindowSnapshot OriginalSnapshot,
    Dictionary<MutationKey, MutationStage> Stages,
    DateTimeOffset UpdatedAtUtc);
