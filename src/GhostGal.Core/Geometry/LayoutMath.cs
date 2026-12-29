namespace GhostGal.Core.Geometry;

public enum OverlayCorner
{
    TopLeft = 0,
    TopRight = 1,
    BottomRight = 2,
    BottomLeft = 3,
}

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

    public static PixelRect ComputeCornerRect(OverlayCorner corner, PixelSize size, PixelRect workArea, int marginPx = 12)
    {
        int margin = Math.Max(0, marginPx);
        int w = Math.Min(Math.Max(1, size.Width), Math.Max(1, workArea.Width));
        int h = Math.Min(Math.Max(1, size.Height), Math.Max(1, workArea.Height));

        int left = corner is OverlayCorner.TopLeft or OverlayCorner.BottomLeft
            ? workArea.Left + margin
            : workArea.Right - margin - w;
        int top = corner is OverlayCorner.TopLeft or OverlayCorner.TopRight
            ? workArea.Top + margin
            : workArea.Bottom - margin - h;

        return ClampToWorkArea(new PixelRect(left, top, left + w, top + h), workArea);
    }

    public static PixelRect ComputeNextCornerRect(PixelRect current, PixelRect workArea, int marginPx = 12)
    {
        double centerX = current.Left + (current.Width * 0.5);
        double centerY = current.Top + (current.Height * 0.5);
        double workMidX = workArea.Left + (workArea.Width * 0.5);
        double workMidY = workArea.Top + (workArea.Height * 0.5);

        OverlayCorner currentCorner = (centerX <= workMidX, centerY <= workMidY) switch
        {
            (true, true) => OverlayCorner.TopLeft,
            (false, true) => OverlayCorner.TopRight,
            (false, false) => OverlayCorner.BottomRight,
            (true, false) => OverlayCorner.BottomLeft,
        };

        OverlayCorner nextCorner = (OverlayCorner)(((int)currentCorner + 1) % 4);
        return ComputeCornerRect(nextCorner, new PixelSize(current.Width, current.Height), workArea, marginPx);
    }

    public static PixelRect MoveBetweenWorkAreas(PixelRect current, PixelRect sourceWorkArea, PixelRect targetWorkArea)
    {
        int w = Math.Min(Math.Max(1, current.Width), Math.Max(1, targetWorkArea.Width));
        int h = Math.Min(Math.Max(1, current.Height), Math.Max(1, targetWorkArea.Height));

        double srcSlackX = Math.Max(0, sourceWorkArea.Width - current.Width);
        double srcSlackY = Math.Max(0, sourceWorkArea.Height - current.Height);

        double ratioX = srcSlackX > 0
            ? Math.Clamp((current.Left - sourceWorkArea.Left) / srcSlackX, 0.0, 1.0)
            : 0.5;
        double ratioY = srcSlackY > 0
            ? Math.Clamp((current.Top - sourceWorkArea.Top) / srcSlackY, 0.0, 1.0)
            : 0.5;

        int dstSlackX = Math.Max(0, targetWorkArea.Width - w);
        int dstSlackY = Math.Max(0, targetWorkArea.Height - h);

        int left = targetWorkArea.Left + (int)Math.Round(ratioX * dstSlackX);
        int top = targetWorkArea.Top + (int)Math.Round(ratioY * dstSlackY);
        return ClampToWorkArea(new PixelRect(left, top, left + w, top + h), targetWorkArea);
    }

    public static byte StepAlpha(byte currentAlpha, int deltaPercent, byte minAlpha = 38, byte maxAlpha = 255)
    {
        byte low = Math.Min(minAlpha, maxAlpha);
        byte high = Math.Max(minAlpha, maxAlpha);
        int delta = (int)Math.Round((deltaPercent / 100.0) * 255.0, MidpointRounding.AwayFromZero);
        return (byte)Math.Clamp(currentAlpha + delta, low, high);
    }

    /// <summary>
    /// Computes the first-time CroppedStrip bounds anchored at the bottom of the current overlay
    /// and clamped to the current monitor's work area (preserving negative-Y / negative-X multi-monitor coordinates).
    /// </summary>
    public static PixelRect ComputeInitialCroppedStripRect(PixelRect currentBounds, int chromeHeightPx, PixelRect workArea)
    {
        int stripH = Math.Clamp((int)Math.Round(currentBounds.Width * 0.28) + Math.Max(0, chromeHeightPx), 150, 260);
        int top = currentBounds.Bottom - stripH;
        var proposed = new PixelRect(currentBounds.Left, top, currentBounds.Right, top + stripH);
        return ClampToWorkArea(proposed, workArea);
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
