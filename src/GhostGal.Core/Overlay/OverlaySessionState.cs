using GhostGal.Core.Profiles;
using GhostGal.Core.Recovery;

namespace GhostGal.Core.Overlay;

public enum OverlayRunState
{
    Detached,
    AttachedActive,
    BossHidden,
}

/// <summary>
/// Thread-safe overlay session state coordinator with idempotent Boss Key transitions
/// and monotonic FocusSeq anti-reordering guard.
/// </summary>
public sealed class OverlaySessionState
{
    private readonly object _lock = new();
    private OverlayRunState _runState = OverlayRunState.Detached;
    private OverlayViewMode _viewMode = OverlayViewMode.FullVisual;
    private long _attachedTargetHwnd;
    private StowStrategy _stowStrategy = RecoveryDefaults.DefaultStowStrategy;
    private bool _clickThroughEnabled;
    private long _focusSeq;

    public OverlayRunState RunState { get { lock (_lock) return _runState; } }
    public OverlayViewMode CurrentViewMode { get { lock (_lock) return _viewMode; } }
    public long AttachedTargetHwnd { get { lock (_lock) return _attachedTargetHwnd; } }
    public StowStrategy CurrentStowStrategy { get { lock (_lock) return _stowStrategy; } }
    public bool ClickThroughEnabled
    {
        get { lock (_lock) return _clickThroughEnabled; }
        set { lock (_lock) _clickThroughEnabled = value; }
    }

    public void SetViewMode(OverlayViewMode mode)
    {
        lock (_lock)
        {
            _viewMode = mode;
        }
    }

    public void MarkAttached(long targetHwnd, StowStrategy strategy)
    {
        lock (_lock)
        {
            _attachedTargetHwnd = targetHwnd;
            _stowStrategy = strategy;
            _runState = OverlayRunState.AttachedActive;
        }
    }

    public void MarkDetached()
    {
        lock (_lock)
        {
            _attachedTargetHwnd = 0;
            _clickThroughEnabled = false;
            _viewMode = OverlayViewMode.FullVisual;
            _runState = OverlayRunState.Detached;
        }
    }

    /// <summary>
    /// Idempotent transition into BossHidden. Returns true only when transitioning from AttachedActive -> BossHidden.
    /// </summary>
    public bool TryEnterBossHidden()
    {
        lock (_lock)
        {
            if (_runState != OverlayRunState.AttachedActive)
            {
                return false;
            }
            _runState = OverlayRunState.BossHidden;
            return true;
        }
    }

    /// <summary>
    /// Idempotent transition out of BossHidden. Returns true only when transitioning from BossHidden -> AttachedActive.
    /// </summary>
    public bool TryExitBossHidden()
    {
        lock (_lock)
        {
            if (_runState != OverlayRunState.BossHidden)
            {
                return false;
            }
            _runState = OverlayRunState.AttachedActive;
            return true;
        }
    }

    public long BeginFocusOperation() => Interlocked.Increment(ref _focusSeq);

    public bool IsLatestFocusSeq(long seq) => Volatile.Read(ref _focusSeq) == seq;
}
