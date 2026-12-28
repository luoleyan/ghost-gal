namespace GhostGal.Core.Geometry;

public static class CoordinateMapper
{
    public static (float ScaleX, float ScaleY, float OffsetX, float OffsetY) ComputeAspectFitNormalized(
        PixelSize stageSize,
        PixelSize sourceSize,
        NormalizedRect? cropRect)
    {
        if (stageSize.Width <= 0 || stageSize.Height <= 0 || sourceSize.Width <= 0 || sourceSize.Height <= 0)
        {
            return (1f, 1f, 0f, 0f);
        }

        var crop = cropRect ?? NormalizedRect.Full;
        double effectiveW = sourceSize.Width * crop.Width;
        double effectiveH = sourceSize.Height * crop.Height;
        if (effectiveW <= 0 || effectiveH <= 0)
        {
            return (1f, 1f, 0f, 0f);
        }

        double stageAspect = (double)stageSize.Width / stageSize.Height;
        double contentAspect = effectiveW / effectiveH;

        double scaleX, scaleY;
        if (contentAspect > stageAspect)
        {
            scaleX = 1.0;
            scaleY = stageAspect / contentAspect;
        }
        else
        {
            scaleY = 1.0;
            scaleX = contentAspect / stageAspect;
        }

        double offsetX = (1.0 - scaleX) * 0.5;
        double offsetY = (1.0 - scaleY) * 0.5;
        return ((float)scaleX, (float)scaleY, (float)offsetX, (float)offsetY);
    }

    /// <summary>
    /// Maps an overlay stage click coordinate (physical pixels) back to the target game's client coordinate space.
    /// Returns null if the click falls inside Aspect-Fit letterbox/pillarbox bars (never clamps to edges).
    /// </summary>
    public static PixelPoint? MapOverlayToTargetClient(
        double overlayX,
        double overlayY,
        PixelSize stageSize,
        PixelSize targetClientSize,
        NormalizedRect? cropRect)
    {
        if (stageSize.Width <= 0 || stageSize.Height <= 0 || targetClientSize.Width <= 0 || targetClientSize.Height <= 0)
        {
            return null;
        }

        var crop = cropRect ?? NormalizedRect.Full;
        var (scaleX, scaleY, offsetX, offsetY) = ComputeAspectFitNormalized(stageSize, targetClientSize, crop);

        double normStageX = overlayX / stageSize.Width;
        double normStageY = overlayY / stageSize.Height;

        if (normStageX < offsetX || normStageX > offsetX + scaleX ||
            normStageY < offsetY || normStageY > offsetY + scaleY)
        {
            return null;
        }

        double localU = (normStageX - offsetX) / scaleX;
        double localV = (normStageY - offsetY) / scaleY;

        double targetNormX = crop.X + (localU * crop.Width);
        double targetNormY = crop.Y + (localV * crop.Height);

        int px = Math.Clamp((int)Math.Round(targetNormX * targetClientSize.Width), 0, targetClientSize.Width - 1);
        int py = Math.Clamp((int)Math.Round(targetNormY * targetClientSize.Height), 0, targetClientSize.Height - 1);
        return new PixelPoint(px, py);
    }
}
