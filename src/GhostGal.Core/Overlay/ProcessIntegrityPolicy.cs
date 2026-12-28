namespace GhostGal.Core.Overlay;

/// <summary>
/// Pure-logic Windows process integrity level policy used to flag UAC-elevated (UIPI-blocked) target windows.
/// </summary>
public static class ProcessIntegrityPolicy
{
    public const uint LowIntegrityRid = 0x1000;
    public const uint MediumIntegrityRid = 0x2000;
    public const uint HighIntegrityRid = 0x3000;
    public const uint SystemIntegrityRid = 0x4000;

    /// <summary>
    /// Returns true when the target process runs at a strictly higher mandatory integrity level than GhostGal,
    /// which causes Windows UIPI to silently block SetWindowLongPtr/SetWindowPos/PostMessage.
    /// </summary>
    public static bool IsHigherIntegrity(uint targetIntegrityRid, uint selfIntegrityRid) =>
        targetIntegrityRid > selfIntegrityRid;
}
