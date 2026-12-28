namespace GhostGal.Core.Recovery;

public static class RecoveryStateMachine
{
    private static readonly TimeSpan StartTimeTolerance = TimeSpan.FromMilliseconds(50);

    public static IdentityVerificationStatus EvaluateIdentity(
        TargetIdentityFingerprint expected,
        bool processExists,
        bool processUnreadable,
        DateTimeOffset? liveProcessStartTimeUtc,
        string? liveNormalizedExePath,
        bool hwndValidForPid,
        string? liveClassName)
    {
        if (!processExists)
        {
            return IdentityVerificationStatus.TargetProcessConfirmedExited;
        }

        if (processUnreadable || liveProcessStartTimeUtc is null || string.IsNullOrWhiteSpace(liveNormalizedExePath))
        {
            return IdentityVerificationStatus.IdentityUnverifiable;
        }

        bool startTimeMatches = Math.Abs((liveProcessStartTimeUtc.Value - expected.ProcessStartTimeUtc).TotalMilliseconds)
            <= StartTimeTolerance.TotalMilliseconds;
        bool exePathMatches = string.Equals(
            NormalizePath(liveNormalizedExePath),
            NormalizePath(expected.NormalizedExePath),
            StringComparison.OrdinalIgnoreCase);

        if (!startTimeMatches || !exePathMatches)
        {
            return IdentityVerificationStatus.TargetProcessConfirmedExited;
        }

        if (!hwndValidForPid || !string.Equals(liveClassName, expected.WindowClassName, StringComparison.Ordinal))
        {
            return IdentityVerificationStatus.ProcessAliveHwndMismatch;
        }

        return IdentityVerificationStatus.IdentityMatched;
    }

    public static IReadOnlyList<MutationKey> GetKeysRequiringRestore(RecoveryJournal journal)
    {
        var result = new List<MutationKey>();
        foreach (var (key, stage) in journal.Stages)
        {
            if (stage is MutationStage.Intent or MutationStage.Applied or MutationStage.RestoreUncertain)
            {
                result.Add(key);
            }
        }
        return result;
    }

    public static bool CanDeleteJournal(RecoveryJournal journal, IdentityVerificationStatus identityStatus)
    {
        if (identityStatus == IdentityVerificationStatus.TargetProcessConfirmedExited)
        {
            return true;
        }

        if (identityStatus != IdentityVerificationStatus.IdentityMatched)
        {
            return false;
        }

        if (journal.Stages is null)
        {
            return false;
        }

        foreach (var stage in journal.Stages.Values)
        {
            bool safeTerminal = stage is MutationStage.None
                or MutationStage.Restored
                or MutationStage.NotApplicable
                or MutationStage.DegradedNoEffect;

            if (!safeTerminal)
            {
                return false;
            }
        }

        return true;
    }

    public static bool ComputeUnbossAudioRestore(PreBossState preBoss, bool currentlyMuted) =>
        preBoss.MutedByBossKey && currentlyMuted;

    public static bool ComputeUnbossWindowRestore(PreBossState preBoss, bool currentlyHiddenOrMinimized) =>
        preBoss.HidTargetWindowByBossKey && preBoss.TargetWasVisible && currentlyHiddenOrMinimized;

    public static string NormalizePath(string path)
    {
        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }
}
