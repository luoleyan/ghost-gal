using System.Text.Json.Serialization;

namespace GhostGal.Core.Geometry;

public readonly record struct PixelPoint(int X, int Y);

public readonly record struct PixelSize(int Width, int Height);

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Math.Max(0, Right - Left);
    public int Height => Math.Max(0, Bottom - Top);
    public bool Contains(PixelPoint pt) => pt.X >= Left && pt.X < Right && pt.Y >= Top && pt.Y < Bottom;
}

public readonly record struct NormalizedRect
{
    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    [JsonConstructor]
    public NormalizedRect(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height))
        {
            throw new ArgumentOutOfRangeException(nameof(x), "NormalizedRect coordinates and dimensions must be finite numbers.");
        }

        if (x < 0.0 || y < 0.0 || x >= 1.0 || y >= 1.0 || width <= 0.0 || height <= 0.0 || x + width > 1.000001 || y + height > 1.000001)
        {
            throw new ArgumentOutOfRangeException(nameof(x), $"NormalizedRect ({x}, {y}, {width}, {height}) must lie within [0, 1].");
        }

        double clampedW = Math.Min(width, 1.0 - x);
        double clampedH = Math.Min(height, 1.0 - y);
        if (clampedW <= 0.0 || clampedH <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), $"NormalizedRect ({x}, {y}, {width}, {height}) collapses to zero area.");
        }

        X = x;
        Y = y;
        Width = clampedW;
        Height = clampedH;
    }

    public static NormalizedRect Full => new(0.0, 0.0, 1.0, 1.0);
}
