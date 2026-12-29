namespace GhostGal.Core.Overlay;

public readonly record struct PeekExitResult(bool WasPeeking, bool RestoreClickThrough);

/// <summary>
/// Thread-safe Peek Visual state machine: tracks temporary TextDisguise -> FullVisual flash-and-click
/// sessions with monotonic epoch cancellation on Boss Key / Detach / TargetClosed interrupts.
/// </summary>
public sealed class PeekVisualController
{
    private readonly object _lock = new();
    private bool _isPeeking;
    private bool _wasClickThroughBeforePeek;
    private bool _autoReturnOnClick = true;
    private long _peekEpoch;

    public bool IsPeeking { get { lock (_lock) return _isPeeking; } }
    public bool WasClickThroughBeforePeek { get { lock (_lock) return _wasClickThroughBeforePeek; } }
    public long PeekEpoch { get { lock (_lock) return _peekEpoch; } }

    public bool TryEnterPeek(bool wasClickThrough, bool autoReturnOnClick)
    {
        lock (_lock)
        {
            if (_isPeeking) return false;
            _isPeeking = true;
            _wasClickThroughBeforePeek = wasClickThrough;
            _autoReturnOnClick = autoReturnOnClick;
            _peekEpoch++;
            return true;
        }
    }

    public bool OnStageClickWhilePeeking(out bool shouldAutoReturn)
    {
        lock (_lock)
        {
            if (!_isPeeking)
            {
                shouldAutoReturn = false;
                return false;
            }
            shouldAutoReturn = _autoReturnOnClick;
            return true;
        }
    }

    public PeekExitResult ExitPeek()
    {
        lock (_lock)
        {
            if (!_isPeeking)
            {
                return new PeekExitResult(false, false);
            }
            bool restore = _wasClickThroughBeforePeek;
            _isPeeking = false;
            _wasClickThroughBeforePeek = false;
            _peekEpoch++;
            return new PeekExitResult(true, restore);
        }
    }

    public void AbortOnLifecycleInterrupt()
    {
        lock (_lock)
        {
            _isPeeking = false;
            _wasClickThroughBeforePeek = false;
            _peekEpoch++;
        }
    }

    public bool IsCurrentEpoch(long epoch)
    {
        lock (_lock)
        {
            return _peekEpoch == epoch;
        }
    }
}
