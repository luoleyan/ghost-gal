namespace GhostGal.SpikeCommon.Geometry;

public static class CoordinateMapper
{
    /// <summary>
    /// Maps an overlay stage point (in the same physical-pixel coordinate space as <paramref name="stageSize"/>)
    /// back into the target window's client-area pixel coordinates, accounting for aspect-fit letterboxing
    /// and an optional normalized crop rectangle. Returns <c>null</c> when the click lands inside letterbox padding.
    /// </summary>
    public static PixelPoint? MapOverlayToTargetClient(
        double overlayX,
        double overlayY,
        PixelSize stageSize,
        PixelSize targetClientSize,
        NormalizedRect? activeCrop)
    {
        if (stageSize.IsEmpty || targetClientSize.IsEmpty)
        {
            return null;
        }

        NormalizedRect crop = activeCrop ?? NormalizedRect.Full;
        double cropPixelW = crop.Width * targetClientSize.Width;
        double cropPixelH = crop.Height * targetClientSize.Height;
        if (cropPixelW <= 0.0 || cropPixelH <= 0.0)
        {
            return null;
        }

        double scale = Math.Min(stageSize.Width / cropPixelW, stageSize.Height / cropPixelH);
        double renderW = cropPixelW * scale;
        double renderH = cropPixelH * scale;
        double offsetX = (stageSize.Width - renderW) * 0.5;
        double offsetY = (stageSize.Height - renderH) * 0.5;

        double relX = overlayX - offsetX;
        double relY = overlayY - offsetY;

        if (relX < 0.0 || relX >= renderW || relY < 0.0 || relY >= renderH)
        {
            return null;
        }

        double u = relX / renderW;
        double v = relY / renderH;

        double targetNormX = crop.X + (u * crop.Width);
        double targetNormY = crop.Y + (v * crop.Height);

        int clientX = (int)Math.Floor(targetNormX * targetClientSize.Width);
        int clientY = (int)Math.Floor(targetNormY * targetClientSize.Height);

        clientX = Math.Clamp(clientX, 0, targetClientSize.Width - 1);
        clientY = Math.Clamp(clientY, 0, targetClientSize.Height - 1);

        return new PixelPoint(clientX, clientY);
    }

    /// <summary>
    /// Computes the aspect-fit quad inside <paramref name="stageSize"/> for shaders or visual tests:
    /// (offsetX, offsetY, renderW, renderH) in normalized [0..1] stage coordinates.
    /// </summary>
    public static (float ScaleX, float ScaleY, float OffsetX, float OffsetY) ComputeAspectFitNormalized(
        PixelSize stageSize,
        PixelSize targetClientSize,
        NormalizedRect? activeCrop)
    {
        if (stageSize.IsEmpty || targetClientSize.IsEmpty)
        {
            return (1f, 1f, 0f, 0f);
        }

        NormalizedRect crop = activeCrop ?? NormalizedRect.Full;
        double cropPixelW = crop.Width * targetClientSize.Width;
        double cropPixelH = crop.Height * targetClientSize.Height;
        if (cropPixelW <= 0.0 || cropPixelH <= 0.0)
        {
            return (1f, 1f, 0f, 0f);
        }

        double scale = Math.Min(stageSize.Width / cropPixelW, stageSize.Height / cropPixelH);
        double normW = (cropPixelW * scale) / stageSize.Width;
        double normH = (cropPixelH * scale) / stageSize.Height;
        double normX = (1.0 - normW) * 0.5;
        double normY = (1.0 - normH) * 0.5;

        return ((float)normW, (float)normH, (float)normX, (float)normY);
    }
}
