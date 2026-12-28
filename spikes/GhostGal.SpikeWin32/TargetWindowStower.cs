using GhostGal.SpikeCommon.Geometry;
using GhostGal.SpikeCommon.Recovery;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.SpikeWin32;

public enum StowStrategy
{
    OffscreenAndHideTaskbar,
    ZBottomAndHideTaskbar,
    KeepInPlace,
}

public sealed record StowResult(
    bool Succeeded,
    bool AltTabDegraded,
    string? Warning,
    RecoveryJournal Journal);

public sealed record RestoreReport(
    IdentityVerificationStatus IdentityStatus,
    IReadOnlyDictionary<MutationKey, MutationStage> FinalStages,
    bool JournalDeleted,
    string Summary);

public static class TargetWindowStower
{
    /// <summary>
    /// Stows the target window using write-ahead Intent -> Applied persistence.
    /// Refuses to start if an unresolved recovery journal already exists at <paramref name="journalPath"/>.
    /// </summary>
    public static StowResult Stow(
        long hwndValue,
        StowStrategy strategy,
        PixelPoint offscreenOrigin,
        string journalPath,
        WasapiSessionAudio audio,
        Action<string>? faultHook = null,
        ITaskbarTabController? taskbarController = null)
    {
        RecoveryJournalStore.EnsureNoUnresolvedJournal(journalPath);
        ITaskbarTabController taskbar = taskbarController ?? ShellTaskbarTabController.Instance;

        var identity = TargetWindowInspector.TryCaptureIdentity(hwndValue)
            ?? throw new InvalidOperationException($"Unable to read target identity for HWND 0x{hwndValue:X}.");
        var snapshot = TargetWindowInspector.TryCaptureSnapshot(hwndValue, audio)
            ?? throw new InvalidOperationException($"Unable to read original snapshot for HWND 0x{hwndValue:X}.");

        var stages = new Dictionary<MutationKey, MutationStage>
        {
            [MutationKey.TaskbarTab] = MutationStage.None,
            [MutationKey.AltTabExStyle] = MutationStage.None,
            [MutationKey.WindowBounds] = MutationStage.None,
            [MutationKey.BossKeyVisibility] = MutationStage.None,
            [MutationKey.AudioMute] = MutationStage.None,
        };

        var journal = new RecoveryJournal(1, identity, snapshot, stages, DateTimeOffset.UtcNow);
        var hwnd = new HWND((nint)hwndValue);
        bool altTabDegraded = false;
        var warnings = new List<string>();
        bool firedAfterIntent = false;
        bool firedAfterMutateBeforeApplied = false;

        if (strategy != StowStrategy.KeepInPlace)
        {
            // 1. Taskbar tab removal (ITaskbarList::DeleteTab)
            if (snapshot.HadTaskbarTab)
            {
                // Read-only HrInit() probe BEFORE entering Intent: when no Explorer taskbar host is reachable
                // (e.g. isolated/sandboxed desktop returning 0x80004001 E_NOTIMPL), degrade cleanly without
                // attempting DeleteTab or leaving an unrecoverable Intent on disk.
                var probe = taskbar.ProbeHost();
                if (!probe.Succeeded)
                {
                    stages[MutationKey.TaskbarTab] = MutationStage.DegradedNoEffect;
                    warnings.Add($"TaskbarTab degraded (no taskbar mutation attempted): {probe.ErrorMessage}");
                    journal = WriteJournal(journalPath, journal, stages);
                }
                else
                {
                    stages[MutationKey.TaskbarTab] = MutationStage.Intent;
                    journal = WriteJournal(journalPath, journal, stages);
                    if (!firedAfterIntent)
                    {
                        firedAfterIntent = true;
                        faultHook?.Invoke("AfterIntent");
                    }

                    var tbRes = taskbar.ModifyTab(hwndValue, deleteTab: true);
                    if (!firedAfterMutateBeforeApplied)
                    {
                        firedAfterMutateBeforeApplied = true;
                        faultHook?.Invoke("AfterMutateBeforeApplied");
                    }

                    if (tbRes.Succeeded)
                    {
                        stages[MutationKey.TaskbarTab] = MutationStage.Applied;
                    }
                    else if (tbRes.HostUnavailable)
                    {
                        stages[MutationKey.TaskbarTab] = MutationStage.DegradedNoEffect;
                        warnings.Add($"TaskbarTab degraded: {tbRes.ErrorMessage}");
                    }
                    else
                    {
                        // DeleteTab failed after HrInit succeeded: retain Intent so crash recovery attempts AddTab idempotently.
                        warnings.Add($"TaskbarTab DeleteTab failed (retained Intent): {tbRes.ErrorMessage}");
                    }

                    journal = WriteJournal(journalPath, journal, stages);
                }
            }
            else
            {
                stages[MutationKey.TaskbarTab] = MutationStage.NotApplicable;
            }

            // 2. Alt+Tab hiding via WS_EX_TOOLWINDOW (read-back verified; never uses GWLP_HWNDPARENT)
            long desiredEx = (snapshot.OriginalExStyle | (long)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW)
                & ~(long)WINDOW_EX_STYLE.WS_EX_APPWINDOW;
            if (desiredEx != snapshot.OriginalExStyle)
            {
                stages[MutationKey.AltTabExStyle] = MutationStage.Intent;
                journal = WriteJournal(journalPath, journal, stages);
                if (!firedAfterIntent)
                {
                    firedAfterIntent = true;
                    faultHook?.Invoke("AfterIntent");
                }

                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)desiredEx);
                PInvoke.SetWindowPos(
                    hwnd,
                    default,
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);

                if (!firedAfterMutateBeforeApplied)
                {
                    firedAfterMutateBeforeApplied = true;
                    faultHook?.Invoke("AfterMutateBeforeApplied");
                }

                long readBack = TargetWindowInspector.GetWindowExStyle(hwnd);
                bool toolBitStuck = (readBack & (long)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) != 0;
                if (toolBitStuck)
                {
                    stages[MutationKey.AltTabExStyle] = MutationStage.Applied;
                }
                else
                {
                    // Target rejected WS_EX_TOOLWINDOW. Roll back any partial bit change (e.g. WS_EX_APPWINDOW)
                    // and verify exact restoration to OriginalExStyle before declaring DegradedNoEffect.
                    if (readBack != snapshot.OriginalExStyle)
                    {
                        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)snapshot.OriginalExStyle);
                        PInvoke.SetWindowPos(
                            hwnd,
                            default,
                            0, 0, 0, 0,
                            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                            SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
                        readBack = TargetWindowInspector.GetWindowExStyle(hwnd);
                    }

                    altTabDegraded = true;
                    if (readBack == snapshot.OriginalExStyle)
                    {
                        warnings.Add("Target window rejected WS_EX_TOOLWINDOW; rolled back style and degraded to taskbar-only hiding.");
                        stages[MutationKey.AltTabExStyle] = MutationStage.DegradedNoEffect;
                    }
                    else
                    {
                        warnings.Add("Target window partially modified WS_EX_STYLE; retained Intent for safe recovery.");
                    }
                }

                journal = WriteJournal(journalPath, journal, stages);
            }
            else
            {
                stages[MutationKey.AltTabExStyle] = MutationStage.NotApplicable;
            }

            // 3. Reposition offscreen OR push to HWND_BOTTOM
            stages[MutationKey.WindowBounds] = MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);
            if (!firedAfterIntent)
            {
                firedAfterIntent = true;
                faultHook?.Invoke("AfterIntent");
            }

            bool movedOk;
            if (strategy == StowStrategy.OffscreenAndHideTaskbar)
            {
                movedOk = PInvoke.SetWindowPos(
                    hwnd,
                    new HWND((nint)1) /* HWND_BOTTOM */,
                    offscreenOrigin.X,
                    offscreenOrigin.Y,
                    0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }
            else
            {
                movedOk = PInvoke.SetWindowPos(
                    hwnd,
                    new HWND((nint)1) /* HWND_BOTTOM */,
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }

            if (!firedAfterMutateBeforeApplied)
            {
                firedAfterMutateBeforeApplied = true;
                faultHook?.Invoke("AfterMutateBeforeApplied");
            }

            stages[MutationKey.WindowBounds] = movedOk ? MutationStage.Applied : MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);
            faultHook?.Invoke("AfterApplied");
        }
        else
        {
            stages[MutationKey.TaskbarTab] = MutationStage.NotApplicable;
            stages[MutationKey.AltTabExStyle] = MutationStage.NotApplicable;
            stages[MutationKey.WindowBounds] = MutationStage.NotApplicable;
            journal = WriteJournal(journalPath, journal, stages);
            faultHook?.Invoke("AfterApplied");
        }

        string? warning = warnings.Count > 0 ? string.Join(" | ", warnings) : null;
        return new StowResult(true, altTabDegraded, warning, journal);
    }

    public static PreBossState EnterBossHidden(
        long hwndValue,
        StowStrategy strategy,
        bool hideTargetWindow,
        bool useMinimizeFallback,
        string journalPath,
        WasapiSessionAudio audio,
        Action<string>? faultHook = null)
    {
        var hwnd = new HWND((nint)hwndValue);
        var journal = RecoveryJournalStore.TryLoad(journalPath)
            ?? throw new InvalidOperationException("Cannot enter BossHidden without an active recovery journal.");
        var stages = new Dictionary<MutationKey, MutationStage>(journal.Stages);

        bool targetVisibleBefore = PInvoke.IsWindowVisible(hwnd);
        bool targetMinimizedBefore = PInvoke.IsIconic(hwnd);
        var audioBefore = audio.TryGetProcessAudioState(journal.Identity.Pid);
        bool targetMutedBefore = audioBefore.SessionFound && audioBefore.IsMuted;

        bool hidByBoss = false;
        if (hideTargetWindow && targetVisibleBefore && !targetMinimizedBefore)
        {
            stages[MutationKey.BossKeyVisibility] = MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);

            var cmd = useMinimizeFallback ? SHOW_WINDOW_CMD.SW_MINIMIZE : SHOW_WINDOW_CMD.SW_HIDE;
            PInvoke.ShowWindow(hwnd, cmd);
            bool nowHiddenOrMin = !PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd);
            hidByBoss = nowHiddenOrMin;
            stages[MutationKey.BossKeyVisibility] = nowHiddenOrMin ? MutationStage.Applied : MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);
        }

        bool mutedByBoss = false;
        if (audioBefore.SessionFound && !targetMutedBefore)
        {
            stages[MutationKey.AudioMute] = MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);

            bool mutedOk = audio.TrySetProcessMute(journal.Identity.Pid, true);
            mutedByBoss = mutedOk;
            if (mutedOk)
            {
                stages[MutationKey.AudioMute] = MutationStage.Applied;
            }
            else
            {
                // Verify live mute state before declaring DegradedNoEffect; if partially muted or unreadable,
                // retain Intent so crash recovery will still inspect and restore audio cleanly.
                var verify = audio.TryGetProcessAudioState(journal.Identity.Pid);
                bool confirmedNoEffect = !verify.SessionFound || (verify.Error is null && !verify.IsMuted);
                stages[MutationKey.AudioMute] = confirmedNoEffect ? MutationStage.DegradedNoEffect : MutationStage.Intent;
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        faultHook?.Invoke("DuringBossHidden");

        return new PreBossState(
            OverlayWasVisible: true,
            TargetWasVisible: targetVisibleBefore,
            TargetWasMinimized: targetMinimizedBefore,
            TargetWasMuted: targetMutedBefore,
            HidTargetWindowByBossKey: hidByBoss,
            MutedByBossKey: mutedByBoss);
    }

    public static (bool TargetManuallySurfaced, bool AudioRestored) ExitBossHidden(
        long hwndValue,
        StowStrategy strategy,
        PixelPoint offscreenOrigin,
        PreBossState preBoss,
        string journalPath,
        WasapiSessionAudio audio)
    {
        var hwnd = new HWND((nint)hwndValue);
        var journal = RecoveryJournalStore.TryLoad(journalPath);
        var stages = journal is not null
            ? new Dictionary<MutationKey, MutationStage>(journal.Stages)
            : new Dictionary<MutationKey, MutationStage>();

        bool currentlyHiddenOrMin = !PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd);
        bool manuallySurfaced = preBoss.HidTargetWindowByBossKey && !currentlyHiddenOrMin;

        if (RecoveryStateMachine.ComputeUnbossWindowRestore(preBoss, currentlyHiddenOrMin))
        {
            PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            if (strategy == StowStrategy.OffscreenAndHideTaskbar)
            {
                PInvoke.SetWindowPos(
                    hwnd,
                    new HWND((nint)1) /* HWND_BOTTOM */,
                    offscreenOrigin.X, offscreenOrigin.Y, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }
            else if (strategy == StowStrategy.ZBottomAndHideTaskbar)
            {
                PInvoke.SetWindowPos(
                    hwnd,
                    new HWND((nint)1) /* HWND_BOTTOM */,
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }

            if (journal is not null)
            {
                stages[MutationKey.BossKeyVisibility] = MutationStage.Restored;
                journal = WriteJournal(journalPath, journal, stages);
            }
        }

        bool audioRestored = false;
        if (journal is not null)
        {
            var audioNow = audio.TryGetProcessAudioState(journal.Identity.Pid);
            if (audioNow.SessionFound && RecoveryStateMachine.ComputeUnbossAudioRestore(preBoss, audioNow.IsMuted))
            {
                audioRestored = audio.TrySetProcessMute(journal.Identity.Pid, false);
                stages[MutationKey.AudioMute] = audioRestored ? MutationStage.Restored : MutationStage.RestoreUncertain;
                WriteJournal(journalPath, journal, stages);
            }
            else if (!audioNow.SessionFound && stages.TryGetValue(MutationKey.AudioMute, out var audioStage) &&
                     audioStage is MutationStage.Intent or MutationStage.Applied)
            {
                // Audio session disappeared cleanly.
                stages[MutationKey.AudioMute] = MutationStage.Restored;
                WriteJournal(journalPath, journal, stages);
            }
        }

        return (manuallySurfaced, audioRestored);
    }

    public static RestoreReport RestoreFromJournal(
        string journalPath,
        WasapiSessionAudio audio,
        Action<string>? faultHook = null,
        ITaskbarTabController? taskbarController = null)
    {
        var journal = RecoveryJournalStore.TryLoad(journalPath);
        if (journal is null)
        {
            return new RestoreReport(
                IdentityVerificationStatus.TargetProcessConfirmedExited,
                new Dictionary<MutationKey, MutationStage>(),
                JournalDeleted: true,
                Summary: "No active recovery journal on disk (idempotent no-op).");
        }

        var identityStatus = TargetWindowInspector.EvaluateLiveIdentity(journal.Identity);
        if (identityStatus == IdentityVerificationStatus.TargetProcessConfirmedExited)
        {
            bool deleted = RecoveryJournalStore.TryDeleteIfSafe(journalPath, journal, identityStatus);
            return new RestoreReport(
                identityStatus,
                journal.Stages,
                deleted,
                "Original target process confirmed exited; stale journal safely removed without mutating any window.");
        }

        if (identityStatus is IdentityVerificationStatus.ProcessAliveHwndMismatch or IdentityVerificationStatus.IdentityUnverifiable)
        {
            return new RestoreReport(
                identityStatus,
                journal.Stages,
                JournalDeleted: false,
                Summary: $"Refused blind writeback ({identityStatus}); recovery journal retained on disk.");
        }

        // IdentityMatched: idempotently diff & restore every attribute in Intent / Applied / RestoreUncertain against OriginalSnapshot.
        ITaskbarTabController taskbar = taskbarController ?? ShellTaskbarTabController.Instance;
        var hwnd = new HWND((nint)journal.Identity.Hwnd);
        var snap = journal.OriginalSnapshot;
        var stages = new Dictionary<MutationKey, MutationStage>(journal.Stages);
        var toRestore = RecoveryStateMachine.GetKeysRequiringRestore(journal);
        var diagnostics = new List<string>();

        // 1. Restore BossKeyVisibility first so ShowWindow / bounds apply reliably.
        if (toRestore.Contains(MutationKey.BossKeyVisibility))
        {
            if (snap.WasVisible)
            {
                var showCmd = snap.WasMinimized ? SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE;
                PInvoke.ShowWindow(hwnd, showCmd);
                bool liveVis = PInvoke.IsWindowVisible(hwnd);
                bool liveMin = PInvoke.IsIconic(hwnd);
                bool ok = liveVis == snap.WasVisible && liveMin == snap.WasMinimized;
                stages[MutationKey.BossKeyVisibility] = ok ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!ok)
                {
                    diagnostics.Add($"BossKeyVisibility mismatch (expected Visible={snap.WasVisible}/Minimized={snap.WasMinimized}, got Visible={liveVis}/Minimized={liveMin})");
                }
            }
            else
            {
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                bool ok = !PInvoke.IsWindowVisible(hwnd);
                stages[MutationKey.BossKeyVisibility] = ok ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!ok)
                {
                    diagnostics.Add("BossKeyVisibility failed to re-hide originally invisible window");
                }
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        // 2. Restore WindowBounds & Topmost band.
        if (toRestore.Contains(MutationKey.WindowBounds))
        {
            var zOrder = snap.WasTopmost ? new HWND((nint)(-1)) /* HWND_TOPMOST */ : new HWND((nint)(-2)) /* HWND_NOTOPMOST */;
            PInvoke.SetWindowPos(
                hwnd,
                zOrder,
                snap.NormalRect.Left,
                snap.NormalRect.Top,
                snap.NormalRect.Width,
                snap.NormalRect.Height,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

            var liveRect = TargetWindowInspector.TryGetWindowRect(journal.Identity.Hwnd);
            bool boundsOk = liveRect is not null
                && Math.Abs(liveRect.Value.Left - snap.NormalRect.Left) <= 2
                && Math.Abs(liveRect.Value.Top - snap.NormalRect.Top) <= 2;

            stages[MutationKey.WindowBounds] = boundsOk ? MutationStage.Restored : MutationStage.RestoreUncertain;
            if (!boundsOk)
            {
                diagnostics.Add($"WindowBounds mismatch (expected {snap.NormalRect}, got {liveRect})");
            }
            journal = WriteJournal(journalPath, journal, stages);
            faultHook?.Invoke("MidRecovery");
        }

        // 3. Restore AltTabExStyle.
        if (toRestore.Contains(MutationKey.AltTabExStyle))
        {
            long liveEx = TargetWindowInspector.GetWindowExStyle(hwnd);
            if (liveEx != snap.OriginalExStyle)
            {
                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)snap.OriginalExStyle);
                PInvoke.SetWindowPos(
                    hwnd,
                    default,
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
                liveEx = TargetWindowInspector.GetWindowExStyle(hwnd);
            }

            const long ManagedAltTabBits = (long)(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_APPWINDOW);
            bool altTabMatches = (liveEx & ManagedAltTabBits) == (snap.OriginalExStyle & ManagedAltTabBits);
            stages[MutationKey.AltTabExStyle] = altTabMatches ? MutationStage.Restored : MutationStage.RestoreUncertain;
            if (!altTabMatches)
            {
                diagnostics.Add($"AltTabExStyle mismatch (expected bits 0x{(snap.OriginalExStyle & ManagedAltTabBits):X}, got 0x{(liveEx & ManagedAltTabBits):X})");
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        // 4. Restore TaskbarTab (strictly fail-closed if AddTab or HrInit fails!).
        if (toRestore.Contains(MutationKey.TaskbarTab))
        {
            if (snap.HadTaskbarTab)
            {
                var tbRes = taskbar.ModifyTab(journal.Identity.Hwnd, deleteTab: false);
                stages[MutationKey.TaskbarTab] = tbRes.Succeeded ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!tbRes.Succeeded)
                {
                    diagnostics.Add($"TaskbarTab restore failed: {tbRes.ErrorMessage}");
                }
            }
            else
            {
                stages[MutationKey.TaskbarTab] = MutationStage.NotApplicable;
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        // 5. Restore AudioMute (always diffed against OriginalSnapshot.WasAudioMuted).
        if (toRestore.Contains(MutationKey.AudioMute))
        {
            var audioNow = audio.TryGetProcessAudioState(journal.Identity.Pid);
            if (!audioNow.SessionFound)
            {
                // Session gone => safe terminal.
                stages[MutationKey.AudioMute] = MutationStage.Restored;
            }
            else if (audioNow.IsMuted != snap.WasAudioMuted)
            {
                bool ok = audio.TrySetProcessMute(journal.Identity.Pid, snap.WasAudioMuted);
                var verify = audio.TryGetProcessAudioState(journal.Identity.Pid);
                bool audioOk = ok && (!verify.SessionFound || verify.IsMuted == snap.WasAudioMuted);
                stages[MutationKey.AudioMute] = audioOk ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!audioOk)
                {
                    diagnostics.Add($"AudioMute restore failed (expected Muted={snap.WasAudioMuted}, error={verify.Error})");
                }
            }
            else
            {
                stages[MutationKey.AudioMute] = MutationStage.Restored;
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        bool deletedFinal = RecoveryJournalStore.TryDeleteIfSafe(journalPath, journal, identityStatus);
        string summary = deletedFinal
            ? "Identity matched; all mutated attributes restored and journal safely deleted."
            : "Identity matched; one or more attributes remain RestoreUncertain and journal was retained."
              + (diagnostics.Count > 0 ? " Details: " + string.Join("; ", diagnostics) : string.Empty);

        return new RestoreReport(identityStatus, stages, deletedFinal, summary);
    }

    private static RecoveryJournal WriteJournal(
        string journalPath,
        RecoveryJournal current,
        Dictionary<MutationKey, MutationStage> stages)
    {
        var next = current with
        {
            Stages = new Dictionary<MutationKey, MutationStage>(stages),
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
        RecoveryJournalStore.WriteAtomic(journalPath, next);
        return next;
    }
}
