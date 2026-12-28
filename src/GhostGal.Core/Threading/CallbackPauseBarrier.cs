using System.Diagnostics;

namespace GhostGal.Core.Threading;

/// <summary>
/// Thread-safe callback idle barrier using Monitor.Wait/PulseAll under a single lock.
/// Guarantees Pause/Dispose never falsely report idle while a callback is active and
/// never throws ObjectDisposedException if a timed-out callback exits late.
/// </summary>
public sealed class CallbackPauseBarrier : IDisposable
{
    private readonly object _lock = new();
    private int _active;
    private bool _paused;
    private bool _disposed;

    public int ActiveCount
    {
        get { lock (_lock) { return _active; } }
    }

    public bool TryEnter()
    {
        lock (_lock)
        {
            if (_disposed || _paused)
            {
                return false;
            }
            _active++;
            return true;
        }
    }

    public void Exit()
    {
        lock (_lock)
        {
            if (_active > 0)
            {
                _active--;
            }
            if (_active == 0)
            {
                Monitor.PulseAll(_lock);
            }
        }
    }

    public void MarkPaused()
    {
        lock (_lock)
        {
            _paused = true;
        }
    }

    public void MarkDisposed()
    {
        lock (_lock)
        {
            _disposed = true;
            _paused = true;
        }
    }

    public bool WaitUntilIdle(TimeSpan timeout)
    {
        long deadlineTicks = Stopwatch.GetTimestamp() + (long)(timeout.TotalSeconds * Stopwatch.Frequency);
        lock (_lock)
        {
            while (_active > 0)
            {
                long remainingTicks = deadlineTicks - Stopwatch.GetTimestamp();
                if (remainingTicks <= 0)
                {
                    return false;
                }

                int waitMs = Math.Max(1, (int)(remainingTicks * 1000.0 / Stopwatch.Frequency));
                Monitor.Wait(_lock, waitMs);
            }
            return true;
        }
    }

    public bool PauseAndWait(TimeSpan timeout)
    {
        MarkPaused();
        return WaitUntilIdle(timeout);
    }

    public void Resume()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _paused = false;
        }
    }

    public bool DisposeAndWait(TimeSpan timeout)
    {
        MarkDisposed();
        return WaitUntilIdle(timeout);
    }

    public void Dispose() => DisposeAndWait(TimeSpan.FromSeconds(5));
}
