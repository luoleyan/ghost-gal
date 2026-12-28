namespace GhostGal.Core.Geometry;

public static class LayoutMath
{
    public static PixelRect ClampToWorkArea(PixelRect window, PixelRect workArea)
    {
        int w = Math.Min(window.Width, workArea.Width);
        int h = Math.Min(window.Height, workArea.Height);

        int left = Math.Clamp(window.Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - w));
        int top = Math.Clamp(window.Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - h));
        return new PixelRect(left, top, left + w, top + h);
    }

    public static PixelRect SnapToEdges(PixelRect window, PixelRect workArea, int snapDistancePx = 16)
    {
        int w = window.Width;
        int h = window.Height;
        int left = window.Left;
        int top = window.Top;

        if (Math.Abs(left - workArea.Left) <= snapDistancePx)
        {
            left = workArea.Left;
        }
        else if (Math.Abs((left + w) - workArea.Right) <= snapDistancePx)
        {
            left = workArea.Right - w;
        }

        if (Math.Abs(top - workArea.Top) <= snapDistancePx)
        {
            top = workArea.Top;
        }
        else if (Math.Abs((top + h) - workArea.Bottom) <= snapDistancePx)
        {
            top = workArea.Bottom - h;
        }

        return ClampToWorkArea(new PixelRect(left, top, left + w, top + h), workArea);
    }

    /// <summary>
    /// Converts a WPF DIP dimension into physical pixels for a PerMonitorV2 Win32 container HWND.
    /// </summary>
    public static int ScaleDipToPhysicalPx(int dip, uint dpi)
    {
        if (dip <= 0) return 0;
        uint effectiveDpi = dpi == 0 ? 96u : dpi;
        return Math.Max(1, (int)Math.Round(dip * (effectiveDpi / 96.0), MidpointRounding.AwayFromZero));
    }
}
