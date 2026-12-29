using System.Diagnostics;
using System.IO;
using System.Windows.Threading;
using GhostGal.App.Hosting;
using GhostGal.Capture;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Geometry;
using GhostGal.Core.Hotkeys;
using GhostGal.Core.Overlay;
using GhostGal.Core.Recovery;
using GhostGal.Platform.Win32;

namespace GhostGal.App.Services;

public sealed record AttachResult(bool Succeeded, string? Warning, string? ErrorMessage);

/// <summary>
/// Coordinates GhostGal M1 runtime lifecycle:
/// - Startup unresolved-journal guard
/// - Target attach/stow + WGC capture + D3D11 zero-readback projection
/// - 30Hz DodgeAnimator + CursorDodgePolicy + TopmostGuard
/// - Strict Boss Key ordering (Pause WGC -> Hide Overlay -> Hide/Mute Target; Un-boss restores PreBossState -> Resume WGC)
/// - Detach / TargetClosed / ProcessExit safe restoration against OriginalSnapshot.
/// </summary>
public sealed class AppLifecycleCoordinator : IDisposable
{
    private static readonly PixelPoint DefaultOffscreenOrigin = new(-24000, -24000);

    private readonly string _journalPath;
    private readonly IProcessAudioController _audio;
    private readonly ITaskbarTabController _taskbar;
    private readonly GlobalHotkeyService _hotkeys = new();
    private readonly WgcCaptureSession _wgc = new();
    private readonly DodgeAnimator _dodge = new(normalAlpha: 235, dodgedAlpha: 26, lerpFactor: 0.25);
    private readonly TopmostGuard _topmostGuard = new();
    private readonly WarningAggregator _warnings = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dispatcher _dispatcher;

    private NativeOverlayWindowHost? _host;
    private DispatcherTimer? _runtimeTimer;
    private CandidateWindowInfo? _attachedTarget;
    private PreBossState? _preBossState;
    private long _lifecycleEpoch;
    private long _lastFgHwnd;
    private long _nextTopmostTickMs;
    private bool _isMutedUi;
    private bool _disposed;

    public OverlaySessionState SessionState { get; } = new();
    public DiagnosticLogRing Log { get; } = new(200);
    public string JournalPath => _journalPath;
    public int CallbacksObservedAfterLastPause => _wgc.CallbacksExecutedAfterPause;
    public string? ActiveWarning => _warnings.FormatCombined();

    public event Action<string?>? WarningChanged;
    public event Action<OverlayRunState>? RunStateChanged;

    public AppLifecycleCoordinator(
        string? journalPath = null,
        IProcessAudioController? audio = null,
        ITaskbarTabController? taskbar = null)
    {
        _journalPath = string.IsNullOrWhiteSpace(journalPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GhostGal", "active-session.json")
            : journalPath;
        _audio = audio ?? new WasapiProcessAudioController();
        _taskbar = taskbar ?? ShellTaskbarTabController.Instance;
        _dispatcher = Dispatcher.CurrentDispatcher;

        _wgc.TargetClosed += OnCapturedTargetClosed;
    }

    public bool HasUnresolvedJournal() => RecoveryJournalStore.HasJournalFile(_journalPath);

    public RestoreReport RecoverFromJournal()
    {
        var report = TargetWindowStower.RestoreFromJournal(_journalPath, _audio, taskbarController: _taskbar);
        Log.Add(report.JournalDeleted ? "Info" : "Warn", $"Journal recovery: {report.IdentityStatus} | {report.Summary}");
        return report;
    }

    public void SetWarning(string key, string? message)
    {
        _warnings.Set(key, message);
        PublishWarnings();
    }

    public void ClearWarning(string key)
    {
        _warnings.Clear(key);
        PublishWarnings();
    }

    private void PublishWarnings()
    {
        string? combined = _warnings.FormatCombined();
        _host?.Chrome.UpdateWarning(combined);
        WarningChanged?.Invoke(combined);
    }

    public AttachResult Attach(CandidateWindowInfo target, StowStrategy strategy, NativeOverlayWindowHost host)
    {
        if (target.IsElevatedOrInaccessible)
        {
            string msg = $"目标进程 ({target.ProcessName}) 处于更高权限 (UIPI)，无法附着或转发输入。请取消游戏管理员运行或同步提权。";
            Log.Add("Warn", msg);
            return new AttachResult(false, msg, msg);
        }

        if (HasUnresolvedJournal())
        {
            string msg = "检测到上次未完成恢复的 active-session.json，已阻止新附着；请先执行安全恢复。";
            Log.Add("Warn", msg);
            return new AttachResult(false, msg, msg);
        }

        try
        {
            DetachAndRestore();
            Interlocked.Increment(ref _lifecycleEpoch);
            _warnings.ClearAll();
            _host = host;
            WireHostEvents(host);

            var stow = TargetWindowStower.Stow(
                target.Hwnd, strategy, DefaultOffscreenOrigin, _journalPath, _audio, taskbarController: _taskbar);

            var borderless = _wgc.Start(target.Hwnd, host.Renderer.Device, (tex, _, _) => host.Renderer.RenderTexture(tex));

            if (!string.IsNullOrWhiteSpace(stow.Warning)) _warnings.Set("stow", stow.Warning);
            if (!borderless.PropertySetSucceeded) _warnings.Set("borderless", $"去黄框已降级: {borderless.AccessStatus}");

            var hkResults = _hotkeys.RegisterAll(host.TopHwnd, HotkeyPresets.DefaultM1());
            var hkFailed = hkResults.Where(r => !r.Succeeded).Select(r => r.Binding.Action.ToString()).ToList();
            if (hkFailed.Count > 0)
            {
                _warnings.Set("hotkey", $"热键冲突: {string.Join(",", hkFailed)}");
            }

            _attachedTarget = target;
            _preBossState = null;
            _isMutedUi = _audio.TryGetProcessAudioState(target.Pid).IsMuted;
            SessionState.MarkAttached(target.Hwnd, strategy);
            _topmostGuard.ResetBackoff();
            _dodge.Reset(235);
            host.SetAlpha(235);
            host.SetClickThrough(false);
            host.SetVisible(true);
            host.Chrome.UpdateTargetLabel($"{target.ProcessName} [{strategy}]");
            host.Chrome.UpdateMuteVisual(_isMutedUi);

            PublishWarnings();
            string? combinedWarn = _warnings.FormatCombined();
            RunStateChanged?.Invoke(SessionState.RunState);

            StartRuntimeTimer();
            Log.Add("Info", $"Attached {target.ProcessName} via {strategy} (backend={host.Renderer.ActiveBackend}).");
            return new AttachResult(true, combinedWarn, null);
        }
        catch (Exception ex)
        {
            try { _wgc.Pause(); } catch { }
            try { TargetWindowStower.RestoreFromJournal(_journalPath, _audio, taskbarController: _taskbar); } catch { }
            string err = $"附着失败并已尝试安全回滚: {ex.Message}";
            Log.Add("Error", err);
            return new AttachResult(false, err, err);
        }
    }

    public void SetClickThrough(bool enabled)
    {
        SessionState.ClickThroughEnabled = enabled;
        if (!enabled)
        {
            _dodge.Reset(235);
            _host?.SetAlpha(235);
        }
        _host?.SetClickThrough(enabled);
    }

    public void ToggleClickThrough() => SetClickThrough(!SessionState.ClickThroughEnabled);

    public void ToggleTargetMute()
    {
        if (_attachedTarget is null) return;
        bool next = !_isMutedUi;
        if (TargetWindowStower.SetManualAudioMute(_attachedTarget.Pid, next, _journalPath, _audio))
        {
            _isMutedUi = next;
            _host?.Chrome.UpdateMuteVisual(next);
        }
    }

    public bool EnterBossHidden()
    {
        if (_attachedTarget is null || !SessionState.TryEnterBossHidden()) return false;
        Interlocked.Increment(ref _lifecycleEpoch);

        // Strict ordering: Pause & drain WGC callbacks BEFORE hiding overlay or target window.
        _wgc.Pause();
        _runtimeTimer?.Stop();
        _host?.SetVisible(false);

        bool hideTarget = SessionState.CurrentStowStrategy != StowStrategy.KeepInPlace;
        _preBossState = TargetWindowStower.EnterBossHidden(
            _attachedTarget.Hwnd,
            SessionState.CurrentStowStrategy,
            hideTargetWindow: hideTarget,
            useMinimizeFallback: false,
            _journalPath,
            _audio);

        RunStateChanged?.Invoke(SessionState.RunState);
        Log.Add("Info", "Entered BossHidden (WGC paused, overlay hidden, target hidden/muted per matrix).");
        return true;
    }

    public async Task<bool> ExitBossHiddenAsync()
    {
        var target = _attachedTarget;
        var preBoss = _preBossState;
        if (target is null || preBoss is null || !SessionState.TryExitBossHidden()) return false;
        long myEpoch = Interlocked.Increment(ref _lifecycleEpoch);

        if (!TargetWindowInspector.IsWindowValid(target.Hwnd))
        {
            Log.Add("Info", "Target window exited while BossHidden; auto-detaching and cleaning journal.");
            DetachAndRestore();
            return false;
        }

        // Strict ordering: Restore target (PreBossState) -> Resume WGC -> Show overlay.
        var unboss = TargetWindowStower.ExitBossHidden(
            target.Hwnd,
            SessionState.CurrentStowStrategy,
            DefaultOffscreenOrigin,
            preBoss,
            _journalPath,
            _audio);
        _preBossState = null;

        _isMutedUi = _audio.TryGetProcessAudioState(target.Pid).IsMuted;
        _host?.Chrome.UpdateMuteVisual(_isMutedUi);

        if (unboss.TargetManuallySurfaced)
        {
            SetWarning("unboss", "检测到老板键期间目标窗口已被手动唤出，已保持前台可见");
        }
        else
        {
            ClearWarning("unboss");
        }

        (long? FirstFrameMs, bool TimedOut, WgcBorderlessStatus? Status) resume;
        try
        {
            resume = await _wgc.ResumeAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            Log.Add("Warn", $"WGC resume failed after BossHidden (target may have closed): {ex.Message}");
            if (!_disposed && Volatile.Read(ref _lifecycleEpoch) == myEpoch)
            {
                DetachAndRestore();
            }
            return false;
        }

        // Re-check lifecycle epoch after await so concurrent EnterBossHidden / DetachAndRestore / TargetClosed never resurrects overlay.
        if (_disposed || Volatile.Read(ref _lifecycleEpoch) != myEpoch || SessionState.RunState != OverlayRunState.AttachedActive)
        {
            return false;
        }

        if (resume.TimedOut)
        {
            SetWarning("unboss", "老板键恢复后 WGC 首帧超时（目标窗口可能处于不可捕获态）");
        }

        _topmostGuard.ResetBackoff();
        _host?.SetVisible(true);
        _runtimeTimer?.Start();
        RunStateChanged?.Invoke(SessionState.RunState);
        Log.Add("Info", $"Exited BossHidden (WGC resumeFirstFrameMs={resume.FirstFrameMs}, timedOut={resume.TimedOut}).");
        return true;
    }

    public async Task ToggleBossHiddenAsync()
    {
        if (SessionState.RunState == OverlayRunState.BossHidden)
        {
            await ExitBossHiddenAsync();
        }
        else if (SessionState.RunState == OverlayRunState.AttachedActive)
        {
            EnterBossHidden();
        }
    }

    public async Task ExitBossHiddenSafeAsync()
    {
        try
        {
            await ExitBossHiddenAsync();
        }
        catch (Exception ex)
        {
            Log.Add("Error", $"Unhandled exception in ExitBossHiddenAsync: {ex.Message}");
        }
    }

    private async Task RunGuardedAsync(Func<Task> action, string opName)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Log.Add("Error", $"Unhandled exception in {opName}: {ex.Message}");
        }
    }

    public RestoreReport DetachAndRestore()
    {
        Interlocked.Increment(ref _lifecycleEpoch);
        RestoreReport report;
        try
        {
            try { _runtimeTimer?.Stop(); } catch { }
            try { _hotkeys.UnregisterAll(); } catch { }
            try { _wgc.Pause(); } catch { }

            if (_host is not null)
            {
                try { UnwireHostEvents(_host); } catch { }
                try { _host.SetClickThrough(false); } catch { }
                try { _host.SetVisible(false); } catch { }
            }

            _attachedTarget = null;
            _preBossState = null;
            _warnings.ClearAll();
            SessionState.MarkDetached();
            try { RunStateChanged?.Invoke(OverlayRunState.Detached); } catch { }
        }
        finally
        {
            report = RecoverFromJournal();
        }

        return report;
    }

    private void OnCapturedTargetClosed()
    {
        if (_disposed) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_disposed || SessionState.RunState == OverlayRunState.Detached) return;
            Log.Add("Info", "Captured target window closed; auto-detaching and cleaning journal.");
            DetachAndRestore();
        });
    }

    private void StartRuntimeTimer()
    {
        _runtimeTimer?.Stop();
        _lastFgHwnd = TargetWindowInspector.GetForegroundWindowHandle();
        _nextTopmostTickMs = _clock.ElapsedMilliseconds + 750;

        _runtimeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => OnRuntimeTick(), _dispatcher);
        _runtimeTimer.Start();
    }

    private void OnRuntimeTick()
    {
        if (_disposed || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        // 1. 30Hz Cursor Dodge with FPS ClipCursor suppression.
        if (SessionState.ClickThroughEnabled)
        {
            var ovRect = TargetWindowInspector.TryGetWindowRect(_host.TopHwnd);
            if (ovRect is { } rc)
            {
                var cursor = TargetWindowInspector.GetCursorProbeState();
                bool dodge = CursorDodgePolicy.ShouldDodgeCursor(
                    cursor.Position, rc, marginPx: 16, clickThroughEnabled: true, cursor.IsVisible, cursor.ClipCursorRect);
                byte? nextAlpha = _dodge.Step(dodge);
                if (nextAlpha.HasValue)
                {
                    _host.SetAlpha(nextAlpha.Value);
                }
            }
        }

        // 2. TopmostGuard foreground detection & periodic backoff heartbeat.
        long nowMs = _clock.ElapsedMilliseconds;
        long fgHwnd = TargetWindowInspector.GetForegroundWindowHandle();
        if (fgHwnd != _lastFgHwnd)
        {
            _lastFgHwnd = fgHwnd;
            string fgClass = TargetWindowInspector.GetWindowClassNamePublic(fgHwnd);
            var decision = _topmostGuard.OnForegroundChanged(fgHwnd, fgClass, _host.TopHwnd, nowMs);
            if (decision.ShouldAssertTopmost)
            {
                long seq = SessionState.BeginFocusOperation();
                if (SessionState.IsLatestFocusSeq(seq))
                {
                    OverlayHostInterop.AssertTopmostNoActivate(_host.TopHwnd);
                }
            }
            _nextTopmostTickMs = nowMs + decision.NextCheckDelayMs;
        }
        else if (nowMs >= _nextTopmostTickMs)
        {
            bool occluded = OverlayHostInterop.IsWindowOccludedByNonTransient(_host.TopHwnd);
            var decision = _topmostGuard.OnTick(occluded, nowMs);
            if (decision.ShouldAssertTopmost)
            {
                OverlayHostInterop.AssertTopmostNoActivate(_host.TopHwnd);
            }
            if (!string.IsNullOrWhiteSpace(decision.Warning))
            {
                SetWarning("topmost", decision.Warning);
            }
            else if (!occluded && !decision.IsBackedOff)
            {
                ClearWarning("topmost");
            }
            _nextTopmostTickMs = nowMs + decision.NextCheckDelayMs;
        }
    }

    private void OnHotkeyPressed(int hotkeyId)
    {
        if (!_hotkeys.TryResolveWmHotkey(hotkeyId, out var action)) return;

        switch (action)
        {
            case HotkeyAction.BossKey:
                _ = RunGuardedAsync(ToggleBossHiddenAsync, nameof(ToggleBossHiddenAsync));
                break;
            case HotkeyAction.ToggleClickThrough:
                ToggleClickThrough();
                break;
            case HotkeyAction.AdvanceNext:
                if (_attachedTarget is not null && SessionState.RunState == OverlayRunState.AttachedActive)
                {
                    InputForwarder.SendPostMessageKey(_attachedTarget.Hwnd, 0x0D /* VK_RETURN */);
                }
                break;
            case HotkeyAction.BacklogUp:
                ForwardWheelCenter(120);
                break;
            case HotkeyAction.BacklogDown:
                ForwardWheelCenter(-120);
                break;
            case HotkeyAction.EmergencyRestore:
                DetachAndRestore();
                break;
        }
    }

    private PixelPoint? MapStagePointToTargetClient(PixelPoint stagePt)
    {
        if (_attachedTarget is null || _host is null) return null;

        var capturedSize = _host.Renderer.LastSourceSize;
        var rects = TargetWindowInspector.TryGetDwmFrameAndClientScreenRects(_attachedTarget.Hwnd);
        var nativeClientSize = TargetWindowInspector.TryGetTargetNativeClientSize(_attachedTarget.Hwnd);
        if (rects is { } r && capturedSize.Width > 1 && capturedSize.Height > 1)
        {
            return CoordinateMapper.MapStageToWindowClient(
                stagePt.X, stagePt.Y, _host.StageSize, capturedSize,
                r.FrameScreenRect, r.ClientScreenRect, null, nativeClientSize);
        }

        var clientSize = nativeClientSize ?? TargetWindowInspector.TryGetClientSize(_attachedTarget.Hwnd);
        return clientSize is { } cs
            ? CoordinateMapper.MapOverlayToTargetClient(stagePt.X, stagePt.Y, _host.StageSize, cs, null)
            : null;
    }

    private void OnStageLeftClicked(PixelPoint stagePt)
    {
        if (_attachedTarget is null || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        var mapped = MapStagePointToTargetClient(stagePt);
        if (mapped is { } targetPt)
        {
            InputForwarder.SendPostMessageClick(_attachedTarget.Hwnd, targetPt);
        }
    }

    private void OnStageMouseWheeled(PixelPoint stagePt, int delta)
    {
        if (_attachedTarget is null || _host is null || SessionState.RunState != OverlayRunState.AttachedActive) return;

        var mapped = MapStagePointToTargetClient(stagePt);
        if (mapped is { } targetPt)
        {
            InputForwarder.SendPostMessageWheel(_attachedTarget.Hwnd, targetPt, delta);
        }
    }

    private void ForwardWheelCenter(int delta)
    {
        if (_attachedTarget is null || SessionState.RunState != OverlayRunState.AttachedActive) return;
        var clientSize = TargetWindowInspector.TryGetClientSize(_attachedTarget.Hwnd);
        if (clientSize is { } cs)
        {
            InputForwarder.SendPostMessageWheel(_attachedTarget.Hwnd, new PixelPoint(cs.Width / 2, cs.Height / 2), delta);
        }
    }

    private void OnChromeBossKeyRequested() => EnterBossHidden();
    private void OnChromeDetachRequested() => DetachAndRestore();

    private void WireHostEvents(NativeOverlayWindowHost host)
    {
        host.HotkeyPressed += OnHotkeyPressed;
        host.StageLeftClicked += OnStageLeftClicked;
        host.StageMouseWheeled += OnStageMouseWheeled;
        host.Chrome.LockToggled += ToggleClickThrough;
        host.Chrome.MuteToggled += ToggleTargetMute;
        host.Chrome.BossKeyRequested += OnChromeBossKeyRequested;
        host.Chrome.DetachRequested += OnChromeDetachRequested;
    }

    private void UnwireHostEvents(NativeOverlayWindowHost host)
    {
        host.HotkeyPressed -= OnHotkeyPressed;
        host.StageLeftClicked -= OnStageLeftClicked;
        host.StageMouseWheeled -= OnStageMouseWheeled;
        host.Chrome.LockToggled -= ToggleClickThrough;
        host.Chrome.MuteToggled -= ToggleTargetMute;
        host.Chrome.BossKeyRequested -= OnChromeBossKeyRequested;
        host.Chrome.DetachRequested -= OnChromeDetachRequested;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wgc.TargetClosed -= OnCapturedTargetClosed;
        try { DetachAndRestore(); } catch { }
        _hotkeys.Dispose();
        _wgc.Dispose();
    }
}
