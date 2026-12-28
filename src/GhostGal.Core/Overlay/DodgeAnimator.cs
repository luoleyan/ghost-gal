namespace GhostGal.Core.Overlay;

/// <summary>
/// 30Hz smooth opacity dodge animator with byte-level deduplication so unchanged alpha values
/// never emit redundant SetLayeredWindowAttributes syscalls.
/// </summary>
public sealed class DodgeAnimator
{
    private double _current;
    private byte _lastEmitted;

    public byte NormalAlpha { get; set; }
    public byte DodgedAlpha { get; set; }
    public double LerpFactor { get; }
    public byte CurrentAlpha => _lastEmitted;

    public DodgeAnimator(byte normalAlpha = 235, byte dodgedAlpha = 26, double lerpFactor = 0.25)
    {
        NormalAlpha = normalAlpha;
        DodgedAlpha = dodgedAlpha;
        LerpFactor = Math.Clamp(lerpFactor, 0.05, 1.0);
        _current = normalAlpha;
        _lastEmitted = normalAlpha;
    }

    public void Reset(byte alpha)
    {
        _current = alpha;
        _lastEmitted = alpha;
    }

    public byte? Step(bool shouldDodge)
    {
        double target = shouldDodge ? DodgedAlpha : NormalAlpha;
        if (Math.Abs(target - _current) < 0.75)
        {
            _current = target;
        }
        else
        {
            _current += (target - _current) * LerpFactor;
        }

        byte rounded = (byte)Math.Clamp((int)Math.Round(_current), 0, 255);
        if (rounded == _lastEmitted)
        {
            return null;
        }

        _lastEmitted = rounded;
        return rounded;
    }
}
