using System.Runtime.InteropServices;
using System.Text.Json;
using GhostGal.Core.Geometry;
using GhostGal.Core.Recovery;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.Platform.Win32;

public sealed record StowResult(
    bool Succeeded,
    bool AltTabDegraded,
    string? Warning,
    RecoveryJournal Journal);

public sealed record UnbossResult(
    bool TargetManuallySurfaced,
    bool AudioRestored);

public sealed record RestoreReport(
    IdentityVerificationStatus IdentityStatus,
    IReadOnlyDictionary<MutationKey, MutationStage> FinalStages,
    bool JournalDeleted,
    string Summary);

public static class TargetWindowStower
{
    public static StowResult Stow(
        long hwndValue,
        StowStrategy strategy,
        PixelPoint offscreenOrigin,
        string journalPath,
        IProcessAudioController audio,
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
            [MutationKey.AudioVolume] = MutationStage.None,
        };

        var journal = new RecoveryJournal(1, identity, snapshot, stages, DateTimeOffset.UtcNow);
        var hwnd = new HWND((nint)hwndValue);
        bool altTabDegraded = false;
        var warnings = new List<string>();
        bool firedAfterIntent = false;
        bool firedAfterMutateBeforeApplied = false;

        if (strategy != StowStrategy.KeepInPlace)
        {
            // 1. Taskbar tab removal (read-only HrInit probe before entering Intent).
            if (snapshot.HadTaskbarTab)
            {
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
                        warnings.Add($"TaskbarTab DeleteTab failed (retained Intent): {tbRes.ErrorMessage}");
                    }

                    journal = WriteJournal(journalPath, journal, stages);
                }
            }
            else
            {
                stages[MutationKey.TaskbarTab] = MutationStage.NotApplicable;
            }

            // 2. Alt+Tab hiding via WS_EX_TOOLWINDOW (read-back verified; never uses GWLP_HWNDPARENT).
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
                    hwnd, default, 0, 0, 0, 0,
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
                    if (readBack != snapshot.OriginalExStyle)
                    {
                        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)snapshot.OriginalExStyle);
                        PInvoke.SetWindowPos(
                            hwnd, default, 0, 0, 0, 0,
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

            // 3. Reposition offscreen OR push to HWND_BOTTOM.
            stages[MutationKey.WindowBounds] = MutationStage.Intent;
            journal = WriteJournal(journalPath, journal, stages);
            if (!firedAfterIntent)
            {
                firedAfterIntent = true;
                faultHook?.Invoke("AfterIntent");
            }

            bool movedOk = strategy == StowStrategy.OffscreenAndHideTaskbar
                ? PInvoke.SetWindowPos(hwnd, new HWND((nint)1) /* HWND_BOTTOM */, offscreenOrigin.X, offscreenOrigin.Y, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE)
                : PInvoke.SetWindowPos(hwnd, new HWND((nint)1) /* HWND_BOTTOM */, 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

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

        return new StowResult(true, altTabDegraded, warnings.Count > 0 ? string.Join(" | ", warnings) : null, journal);
    }

    public static PreBossState EnterBossHidden(
        long hwndValue,
        StowStrategy strategy,
        bool hideTargetWindow,
        bool useMinimizeFallback,
        string journalPath,
        IProcessAudioController audio,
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

            PInvoke.ShowWindow(hwnd, useMinimizeFallback ? SHOW_WINDOW_CMD.SW_MINIMIZE : SHOW_WINDOW_CMD.SW_HIDE);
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

    public static UnbossResult ExitBossHidden(
        long hwndValue,
        StowStrategy strategy,
        PixelPoint offscreenOrigin,
        PreBossState preBoss,
        string journalPath,
        IProcessAudioController audio)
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
                PInvoke.SetWindowPos(hwnd, new HWND((nint)1), offscreenOrigin.X, offscreenOrigin.Y, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            }
            else if (strategy == StowStrategy.ZBottomAndHideTaskbar)
            {
                PInvoke.SetWindowPos(hwnd, new HWND((nint)1), 0, 0, 0, 0,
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
                stages[MutationKey.AudioMute] = MutationStage.Restored;
                WriteJournal(journalPath, journal, stages);
            }
        }

        return new UnbossResult(manuallySurfaced, audioRestored);
    }

    /// <summary>
    /// Write-ahead journaled manual audio mute toggle (Chrome bar mute button) so detach, exit, or crash recovery
    /// always restores the target process's original audio mute state.
    /// </summary>
    public static bool SetManualAudioMute(
        int pid,
        bool muted,
        string journalPath,
        IProcessAudioController audio)
    {
        RecoveryJournal? journal = null;
        try
        {
            journal = RecoveryJournalStore.TryLoad(journalPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            // Fail closed: never mutate target audio unjournaled if active-session.json exists but cannot be read.
            return false;
        }

        if (journal is null)
        {
            return audio.TrySetProcessMute(pid, muted);
        }

        var stages = new Dictionary<MutationKey, MutationStage>(journal.Stages)
        {
            [MutationKey.AudioMute] = MutationStage.Intent,
        };
        journal = WriteJournal(journalPath, journal, stages);

        bool ok = audio.TrySetProcessMute(pid, muted);
        if (ok)
        {
            stages[MutationKey.AudioMute] = muted == journal.OriginalSnapshot.WasAudioMuted
                ? MutationStage.Restored
                : MutationStage.Applied;
        }
        else
        {
            var verify = audio.TryGetProcessAudioState(pid);
            bool confirmedOriginal = !verify.SessionFound ||
                                     (verify.Error is null && verify.MatchedSessionCount <= 1 && verify.IsMuted == journal.OriginalSnapshot.WasAudioMuted);
            stages[MutationKey.AudioMute] = confirmedOriginal ? MutationStage.DegradedNoEffect : MutationStage.Intent;
        }

        WriteJournal(journalPath, journal, stages);
        return ok;
    }

    /// <summary>
    /// Write-ahead journaled per-process master volume control so detach, exit, or crash recovery
    /// always restores the target process's OriginalAudioVolume. Passing null restores original volume.
    /// </summary>
    public static bool SetManualAudioVolume(
        int pid,
        float? targetVolume01,
        string journalPath,
        IProcessAudioController audio)
    {
        RecoveryJournal? journal = null;
        try
        {
            journal = RecoveryJournalStore.TryLoad(journalPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            // Fail closed: never mutate target audio unjournaled if active-session.json exists but cannot be read.
            return false;
        }

        if (journal is null)
        {
            return targetVolume01.HasValue && float.IsFinite(targetVolume01.Value) &&
                   audio.TrySetProcessVolume(pid, Math.Clamp(targetVolume01.Value, 0.0f, 1.0f));
        }

        float originalVol = float.IsFinite(journal.OriginalSnapshot.OriginalAudioVolume)
            ? Math.Clamp(journal.OriginalSnapshot.OriginalAudioVolume, 0.0f, 1.0f)
            : 1.0f;
        float desiredVol = targetVolume01.HasValue && float.IsFinite(targetVolume01.Value)
            ? Math.Clamp(targetVolume01.Value, 0.0f, 1.0f)
            : originalVol;

        var stages = new Dictionary<MutationKey, MutationStage>(journal.Stages)
        {
            [MutationKey.AudioVolume] = MutationStage.Intent,
        };
        journal = WriteJournal(journalPath, journal, stages);

        bool ok = audio.TrySetProcessVolume(pid, desiredVol);
        if (ok)
        {
            stages[MutationKey.AudioVolume] = Math.Abs(desiredVol - originalVol) <= 0.01f
                ? MutationStage.Restored
                : MutationStage.Applied;
        }
        else
        {
            var verify = audio.TryGetProcessAudioState(pid);
            // Only downgrade to DegradedNoEffect when single-session (or absent) state is verified unchanged;
            // multi-session partial failures must retain Intent so detach/crash recovery restores every session.
            bool confirmedOriginal = !verify.SessionFound ||
                                     (verify.Error is null && verify.MatchedSessionCount <= 1 && Math.Abs(verify.Volume - originalVol) <= 0.02f);
            stages[MutationKey.AudioVolume] = confirmedOriginal ? MutationStage.DegradedNoEffect : MutationStage.Intent;
        }

        WriteJournal(journalPath, journal, stages);
        return ok;
    }

    public static RestoreReport RestoreFromJournal(
        string journalPath,
        IProcessAudioController audio,
        Action<string>? faultHook = null,
        ITaskbarTabController? taskbarController = null)
    {
        RecoveryJournal? journal;
        try
        {
            journal = RecoveryJournalStore.TryLoad(journalPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            return new RestoreReport(
                IdentityVerificationStatus.IdentityUnverifiable,
                new Dictionary<MutationKey, MutationStage>(),
                JournalDeleted: false,
                Summary: $"Corrupt or incomplete recovery journal retained on disk ({ex.GetType().Name}): {ex.Message}");
        }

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
                identityStatus, journal.Stages, deleted,
                "Original target process confirmed exited; stale journal safely removed without mutating any window.");
        }

        if (identityStatus is IdentityVerificationStatus.ProcessAliveHwndMismatch or IdentityVerificationStatus.IdentityUnverifiable)
        {
            return new RestoreReport(
                identityStatus, journal.Stages, JournalDeleted: false,
                Summary: $"Refused blind writeback ({identityStatus}); recovery journal retained on disk.");
        }

        ITaskbarTabController taskbar = taskbarController ?? ShellTaskbarTabController.Instance;
        var hwnd = new HWND((nint)journal.Identity.Hwnd);
        var snap = journal.OriginalSnapshot;
        var stages = new Dictionary<MutationKey, MutationStage>(journal.Stages);
        var toRestore = RecoveryStateMachine.GetKeysRequiringRestore(journal);
        var diagnostics = new List<string>();

        const int SwShowMaximized = 3;

        if (toRestore.Contains(MutationKey.BossKeyVisibility))
        {
            if (snap.WasVisible)
            {
                var showCmd = snap.WasMinimized
                    ? SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE
                    : (snap.ShowCmd == SwShowMaximized ? SHOW_WINDOW_CMD.SW_SHOWMAXIMIZED : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
                PInvoke.ShowWindow(hwnd, showCmd);
                bool liveVis = PInvoke.IsWindowVisible(hwnd);
                bool liveMin = PInvoke.IsIconic(hwnd);
                bool ok = liveVis == snap.WasVisible && liveMin == snap.WasMinimized;
                stages[MutationKey.BossKeyVisibility] = ok ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!ok) diagnostics.Add($"BossKeyVisibility mismatch (expected Vis={snap.WasVisible}/Min={snap.WasMinimized}, got Vis={liveVis}/Min={liveMin})");
            }
            else
            {
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_HIDE);
                bool ok = !PInvoke.IsWindowVisible(hwnd);
                stages[MutationKey.BossKeyVisibility] = ok ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!ok) diagnostics.Add("BossKeyVisibility failed to re-hide originally invisible window");
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        if (toRestore.Contains(MutationKey.WindowBounds))
        {
            var prevDpiCtx = PInvoke.SetThreadDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4))); // PER_MONITOR_AWARE_V2
            try
            {
                var zOrder = snap.WasTopmost ? new HWND((nint)(-1)) : new HWND((nint)(-2));
                bool boundsOk;
                if (snap.WasMinimized)
                {
                    // Avoid corrupting iconic bounds with SetWindowPos; ensure window stays minimized.
                    if (!PInvoke.IsIconic(hwnd))
                    {
                        PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWMINNOACTIVE);
                    }
                    boundsOk = PInvoke.IsIconic(hwnd);
                    if (!boundsOk) diagnostics.Add("WindowBounds restore failed to keep originally minimized window iconic");
                }
                else if (snap.ShowCmd == SwShowMaximized)
                {
                    // Use SetWindowPlacement under PER_MONITOR_AWARE_V2 so rcNormalPosition stays in exact
                    // workspace coordinates without DPI-scaling drift on maximized games (Kirikiri NEKOPARA/GINKA).
                    var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
                    PInvoke.GetWindowPlacement(hwnd, ref placement);
                    placement.length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>();
                    placement.rcNormalPosition = new RECT
                    {
                        left = snap.NormalRect.Left,
                        top = snap.NormalRect.Top,
                        right = snap.NormalRect.Right,
                        bottom = snap.NormalRect.Bottom,
                    };
                    placement.showCmd = SHOW_WINDOW_CMD.SW_SHOWMAXIMIZED;
                    PInvoke.SetWindowPlacement(hwnd, in placement);

                    // Restore only topmost Z-band without mutating maximized/normal bounds.
                    PInvoke.SetWindowPos(
                        hwnd,
                        zOrder,
                        0, 0, 0, 0,
                        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

                    var verifyPlacement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
                    boundsOk = PInvoke.GetWindowPlacement(hwnd, ref verifyPlacement)
                        && (int)verifyPlacement.showCmd == SwShowMaximized
                        && Math.Abs(verifyPlacement.rcNormalPosition.left - snap.NormalRect.Left) <= 2
                        && Math.Abs(verifyPlacement.rcNormalPosition.top - snap.NormalRect.Top) <= 2;
                    if (!boundsOk)
                    {
                        diagnostics.Add($"WindowBounds failed to re-maximize window cleanly (got showCmd={verifyPlacement.showCmd}, normal=({verifyPlacement.rcNormalPosition.left},{verifyPlacement.rcNormalPosition.top}))");
                    }
                }
                else
                {
                    PInvoke.SetWindowPos(hwnd, zOrder, snap.NormalRect.Left, snap.NormalRect.Top, snap.NormalRect.Width, snap.NormalRect.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
                    var liveRect = TargetWindowInspector.TryGetWindowRect(journal.Identity.Hwnd);
                    boundsOk = liveRect is not null
                        && Math.Abs(liveRect.Value.Left - snap.NormalRect.Left) <= 2
                        && Math.Abs(liveRect.Value.Top - snap.NormalRect.Top) <= 2;
                    if (!boundsOk) diagnostics.Add($"WindowBounds mismatch (expected {snap.NormalRect}, got {liveRect})");
                }

                stages[MutationKey.WindowBounds] = boundsOk ? MutationStage.Restored : MutationStage.RestoreUncertain;
            }
            finally
            {
                if (!prevDpiCtx.IsNull) PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
            }

            journal = WriteJournal(journalPath, journal, stages);
            faultHook?.Invoke("MidRecovery");
        }

        if (toRestore.Contains(MutationKey.AltTabExStyle))
        {
            long liveEx = TargetWindowInspector.GetWindowExStyle(hwnd);
            if (liveEx != snap.OriginalExStyle)
            {
                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)snap.OriginalExStyle);
                PInvoke.SetWindowPos(hwnd, default, 0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                    SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
                liveEx = TargetWindowInspector.GetWindowExStyle(hwnd);
            }

            const long ManagedAltTabBits = (long)(WINDOW_EX_STYLE.WS_EX_TOOLWINDOW | WINDOW_EX_STYLE.WS_EX_APPWINDOW);
            bool altTabMatches = (liveEx & ManagedAltTabBits) == (snap.OriginalExStyle & ManagedAltTabBits);
            stages[MutationKey.AltTabExStyle] = altTabMatches ? MutationStage.Restored : MutationStage.RestoreUncertain;
            if (!altTabMatches) diagnostics.Add($"AltTabExStyle mismatch (expected 0x{(snap.OriginalExStyle & ManagedAltTabBits):X}, got 0x{(liveEx & ManagedAltTabBits):X})");
            journal = WriteJournal(journalPath, journal, stages);
        }

        if (toRestore.Contains(MutationKey.TaskbarTab))
        {
            if (snap.HadTaskbarTab)
            {
                var tbRes = taskbar.ModifyTab(journal.Identity.Hwnd, deleteTab: false);
                stages[MutationKey.TaskbarTab] = tbRes.Succeeded ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!tbRes.Succeeded) diagnostics.Add($"TaskbarTab restore failed: {tbRes.ErrorMessage}");
            }
            else
            {
                stages[MutationKey.TaskbarTab] = MutationStage.NotApplicable;
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        if (toRestore.Contains(MutationKey.AudioMute))
        {
            var audioNow = audio.TryGetProcessAudioState(journal.Identity.Pid);
            if (!audioNow.SessionFound)
            {
                stages[MutationKey.AudioMute] = MutationStage.Restored;
            }
            else if (audioNow.IsMuted != snap.WasAudioMuted)
            {
                bool ok = audio.TrySetProcessMute(journal.Identity.Pid, snap.WasAudioMuted);
                var verify = audio.TryGetProcessAudioState(journal.Identity.Pid);
                bool audioOk = ok && (!verify.SessionFound || verify.IsMuted == snap.WasAudioMuted);
                stages[MutationKey.AudioMute] = audioOk ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!audioOk) diagnostics.Add($"AudioMute restore failed (expected Muted={snap.WasAudioMuted}, error={verify.Error})");
            }
            else
            {
                stages[MutationKey.AudioMute] = MutationStage.Restored;
            }
            journal = WriteJournal(journalPath, journal, stages);
        }

        if (toRestore.Contains(MutationKey.AudioVolume))
        {
            float targetOriginalVol = Math.Clamp(snap.OriginalAudioVolume, 0.0f, 1.0f);
            var audioNow = audio.TryGetProcessAudioState(journal.Identity.Pid);
            if (!audioNow.SessionFound)
            {
                stages[MutationKey.AudioVolume] = MutationStage.Restored;
            }
            else if (Math.Abs(audioNow.Volume - targetOriginalVol) > 0.02f)
            {
                bool ok = audio.TrySetProcessVolume(journal.Identity.Pid, targetOriginalVol);
                var verify = audio.TryGetProcessAudioState(journal.Identity.Pid);
                bool volOk = ok && (!verify.SessionFound || Math.Abs(verify.Volume - targetOriginalVol) <= 0.02f);
                stages[MutationKey.AudioVolume] = volOk ? MutationStage.Restored : MutationStage.RestoreUncertain;
                if (!volOk) diagnostics.Add($"AudioVolume restore failed (expected Vol={targetOriginalVol:0.00}, got={verify.Volume:0.00}, error={verify.Error})");
            }
            else
            {
                stages[MutationKey.AudioVolume] = MutationStage.Restored;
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
