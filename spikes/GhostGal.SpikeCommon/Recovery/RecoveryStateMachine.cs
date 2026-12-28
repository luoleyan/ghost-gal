namespace GhostGal.SpikeCommon.Recovery;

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
            // Another process reused the PID -> original target process definitely exited.
            return IdentityVerificationStatus.TargetProcessConfirmedExited;
        }

        if (!hwndValidForPid || !string.Equals(liveClassName, expected.WindowClassName, StringComparison.Ordinal))
        {
            // Original process is still alive, but its HWND was recreated or class name differs.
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
            // ProcessAliveHwndMismatch or IdentityUnverifiable MUST retain the journal.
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

    /// <summary>
    /// Returns true ONLY when normal un-boss should unmute the target audio session:
    /// Boss Key itself muted it AND the session is still muted (never overriding mid-boss user edits
    /// or unmuting a game that was originally muted).
    /// </summary>
    public static bool ComputeUnbossAudioRestore(PreBossState preBoss, bool currentlyMuted)
    {
        return preBoss.MutedByBossKey && currentlyMuted;
    }

    /// <summary>
    /// Returns true ONLY when normal un-boss should restore target window visibility back to stowed state:
    /// Boss Key itself hid/minimized a previously visible window AND the window is still hidden/minimized
    /// (never re-stowing a window the user manually surfaced during BossHidden, nor showing a pre-hidden window).
    /// </summary>
    public static bool ComputeUnbossWindowRestore(PreBossState preBoss, bool currentlyHiddenOrMinimized)
    {
        return preBoss.HidTargetWindowByBossKey && preBoss.TargetWasVisible && currentlyHiddenOrMinimized;
    }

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
