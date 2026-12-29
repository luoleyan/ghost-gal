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

    /// <summary>
    /// Maps an overlay stage click coordinate (physical pixels) through the actual WGC captured frame size
    /// and the target window's physical outer frame vs client screen rectangles (accounting for titlebar and window borders),
    /// then scales into the target window's native DPI-context client size (so DPI-unaware games receive exact logical client coords).
    /// Returns null if the click falls inside Aspect-Fit letterbox/pillarbox bars OR outside the target's client area.
    /// </summary>
    public static PixelPoint? MapStageToWindowClient(
        double overlayX,
        double overlayY,
        PixelSize stageSize,
        PixelSize capturedFrameSize,
        PixelRect frameScreenRect,
        PixelRect clientScreenRect,
        NormalizedRect? cropRect,
        PixelSize? targetLogicalClientSize = null)
    {
        if (stageSize.Width <= 0 || stageSize.Height <= 0 ||
            capturedFrameSize.Width <= 0 || capturedFrameSize.Height <= 0 ||
            frameScreenRect.Width <= 0 || frameScreenRect.Height <= 0 ||
            clientScreenRect.Width <= 0 || clientScreenRect.Height <= 0)
        {
            return null;
        }

        var crop = cropRect ?? NormalizedRect.Full;
        var (scaleX, scaleY, offsetX, offsetY) = ComputeAspectFitNormalized(stageSize, capturedFrameSize, crop);

        double normStageX = overlayX / stageSize.Width;
        double normStageY = overlayY / stageSize.Height;

        if (normStageX < offsetX || normStageX > offsetX + scaleX ||
            normStageY < offsetY || normStageY > offsetY + scaleY)
        {
            return null;
        }

        double localU = (normStageX - offsetX) / scaleX;
        double localV = (normStageY - offsetY) / scaleY;

        double frameNormX = crop.X + (localU * crop.Width);
        double frameNormY = crop.Y + (localV * crop.Height);

        double screenX = frameScreenRect.Left + (frameNormX * frameScreenRect.Width);
        double screenY = frameScreenRect.Top + (frameNormY * frameScreenRect.Height);

        double clientX = screenX - clientScreenRect.Left;
        double clientY = screenY - clientScreenRect.Top;

        if (clientX < 0 || clientX >= clientScreenRect.Width ||
            clientY < 0 || clientY >= clientScreenRect.Height)
        {
            return null;
        }

        var outputSize = targetLogicalClientSize is { Width: > 0, Height: > 0 } logical
            ? logical
            : new PixelSize(clientScreenRect.Width, clientScreenRect.Height);

        double clientNormX = clientX / clientScreenRect.Width;
        double clientNormY = clientY / clientScreenRect.Height;

        int px = Math.Clamp((int)Math.Round(clientNormX * outputSize.Width), 0, outputSize.Width - 1);
        int py = Math.Clamp((int)Math.Round(clientNormY * outputSize.Height), 0, outputSize.Height - 1);
        return new PixelPoint(px, py);
    }

    /// <summary>
    /// Converts a user-dragged pixel selection rectangle on a full-frame Aspect-Fit stage
    /// into a normalized crop ROI [0..1] in the captured source frame.
    /// Returns null when the selection lies strictly inside letterbox/pillarbox bars or is smaller than minRatio.
    /// </summary>
    public static NormalizedRect? MapStageSelectionToNormalizedCrop(
        PixelRect selectionInStage,
        PixelSize stageSize,
        PixelSize capturedFrameSize,
        double minRatio = 0.02)
    {
        if (stageSize.Width <= 0 || stageSize.Height <= 0 ||
            capturedFrameSize.Width <= 0 || capturedFrameSize.Height <= 0 ||
            selectionInStage.Width <= 0 || selectionInStage.Height <= 0)
        {
            return null;
        }

        var (scaleX, scaleY, offsetX, offsetY) = ComputeAspectFitNormalized(stageSize, capturedFrameSize, null);
        if (scaleX <= 0f || scaleY <= 0f)
        {
            return null;
        }

        double selLeft = (double)selectionInStage.Left / stageSize.Width;
        double selRight = (double)selectionInStage.Right / stageSize.Width;
        double selTop = (double)selectionInStage.Top / stageSize.Height;
        double selBottom = (double)selectionInStage.Bottom / stageSize.Height;

        double interLeft = Math.Max(selLeft, offsetX);
        double interRight = Math.Min(selRight, offsetX + scaleX);
        double interTop = Math.Max(selTop, offsetY);
        double interBottom = Math.Min(selBottom, offsetY + scaleY);

        if (interRight <= interLeft || interBottom <= interTop)
        {
            return null;
        }

        double normLeft = Math.Clamp((interLeft - offsetX) / scaleX, 0.0, 1.0);
        double normRight = Math.Clamp((interRight - offsetX) / scaleX, 0.0, 1.0);
        double normTop = Math.Clamp((interTop - offsetY) / scaleY, 0.0, 1.0);
        double normBottom = Math.Clamp((interBottom - offsetY) / scaleY, 0.0, 1.0);

        double normW = normRight - normLeft;
        double normH = normBottom - normTop;
        double threshold = Math.Clamp(minRatio, 0.001, 0.5);

        if (normW < threshold || normH < threshold || normLeft >= 1.0 || normTop >= 1.0)
        {
            return null;
        }

        return new NormalizedRect(normLeft, normTop, normW, normH);
    }
}
