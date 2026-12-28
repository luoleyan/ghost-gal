namespace GhostGal.SpikeCommon.Geometry;

public readonly record struct PixelSize(int Width, int Height)
{
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}

public readonly record struct NormalizedRect
{
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    public NormalizedRect(double x, double y, double width, double height)
    {
        if (x < 0.0 || y < 0.0 || width <= 0.0 || height <= 0.0 || x + width > 1.000001 || y + height > 1.000001)
        {
            throw new ArgumentOutOfRangeException(
                nameof(x),
                $"NormalizedRect must lie within [0,1] with positive size; got ({x}, {y}, {width}, {height}).");
        }

        X = x;
        Y = y;
        Width = Math.Min(width, 1.0 - x);
        Height = Math.Min(height, 1.0 - y);
    }

    public static NormalizedRect Full => new(0.0, 0.0, 1.0, 1.0);
}
