namespace GhostGal.Core.Ocr;

public enum RoiDiffAction
{
    None = 0,
    DirtyWaiting = 1,
    TriggerOcr = 2,
}

/// <summary>
/// Pure Span-based grayscale L1 diff and steady-state debounce machine for 8Hz horizontal ADV ROI sampling.
/// Guarantees zero OCR triggers while dialogue pixels remain stationary.
/// </summary>
public sealed class RoiDiffDebounceMachine
{
    private readonly double _changeThreshold;
    private readonly int _debounceMs;
    private readonly int _fastProbeWindowMs;

    private byte[]? _lastSnapshot;
    private long _lastChangeMs;
    private bool _dirty;
    private bool _fastProbePendingAnchor;
    private long _fastProbeUntilMs = long.MinValue;

    public RoiDiffDebounceMachine(double changeThreshold = 0.018, int debounceMs = 200, int fastProbeWindowMs = 600)
    {
        _changeThreshold = Math.Clamp(changeThreshold, 0.001, 0.5);
        _debounceMs = Math.Max(0, debounceMs);
        _fastProbeWindowMs = Math.Clamp(fastProbeWindowMs, 0, 5000);
    }

    public static double ComputeGrayscaleL1Diff(ReadOnlySpan<byte> prevGray, ReadOnlySpan<byte> currGray)
    {
        if (prevGray.Length == 0 || currGray.Length == 0 || prevGray.Length != currGray.Length)
        {
            return 1.0;
        }

        long sumAbs = 0;
        for (int i = 0; i < currGray.Length; i++)
        {
            int d = currGray[i] - prevGray[i];
            sumAbs += d >= 0 ? d : -d;
        }

        return sumAbs / (currGray.Length * 255.0);
    }

    public RoiDiffAction Step(ReadOnlySpan<byte> currGray, long nowMs)
    {
        if (currGray.Length == 0)
        {
            return RoiDiffAction.None;
        }

        if (_fastProbePendingAnchor)
        {
            _fastProbePendingAnchor = false;
            _fastProbeUntilMs = nowMs + _fastProbeWindowMs;
        }

        if (_lastSnapshot is null || _lastSnapshot.Length != currGray.Length)
        {
            _lastSnapshot = currGray.ToArray();
            _dirty = true;
            _lastChangeMs = nowMs;
            _fastProbeUntilMs = long.MinValue;
            return RoiDiffAction.DirtyWaiting;
        }

        bool inFastProbeWindow = _fastProbeUntilMs != long.MinValue && nowMs <= _fastProbeUntilMs;
        if (_fastProbeUntilMs != long.MinValue && nowMs > _fastProbeUntilMs)
        {
            _fastProbeUntilMs = long.MinValue;
        }

        double diff = ComputeGrayscaleL1Diff(_lastSnapshot, currGray);
        double effectiveThreshold = inFastProbeWindow ? _changeThreshold * 0.5 : _changeThreshold;

        if (diff >= effectiveThreshold)
        {
            currGray.CopyTo(_lastSnapshot);
            _dirty = true;
            _lastChangeMs = nowMs;
            _fastProbeUntilMs = long.MinValue;
            return RoiDiffAction.DirtyWaiting;
        }

        if (_dirty)
        {
            if (nowMs - _lastChangeMs >= _debounceMs)
            {
                _dirty = false;
                return RoiDiffAction.TriggerOcr;
            }

            return RoiDiffAction.DirtyWaiting;
        }

        return RoiDiffAction.None;
    }

    public void NotifyAdvanceTriggered()
    {
        _fastProbePendingAnchor = true;
        _fastProbeUntilMs = long.MinValue;
    }

    public void NotifyAdvanceTriggered(long nowMs)
    {
        _fastProbePendingAnchor = false;
        _fastProbeUntilMs = nowMs + _fastProbeWindowMs;
    }

    public void Reset()
    {
        _lastSnapshot = null;
        _dirty = false;
        _lastChangeMs = 0;
        _fastProbePendingAnchor = false;
        _fastProbeUntilMs = long.MinValue;
    }
}
