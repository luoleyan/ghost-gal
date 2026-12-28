using GhostGal.Core.Geometry;

namespace GhostGal.Core.Overlay;

/// <summary>
/// Decides whether the overlay should fade away from the cursor (ghost-tv dodge policy).
/// Suppresses dodge when unlocked, when cursor is hidden, or when an FPS game confines the cursor
/// inside a <= 8x8 ClipCursor box so mouselook never causes constant blinking.
/// </summary>
public static class CursorDodgePolicy
{
    public const int FpsClipMaxExtentPx = 8;

    public static bool ShouldDodgeCursor(
        PixelPoint cursor,
        PixelRect overlayBounds,
        int marginPx,
        bool clickThroughEnabled,
        bool cursorVisible,
        PixelRect? clipCursorRect)
    {
        if (!clickThroughEnabled || !cursorVisible)
        {
            return false;
        }

        if (clipCursorRect is { } clip &&
            clip.Width <= FpsClipMaxExtentPx &&
            clip.Height <= FpsClipMaxExtentPx)
        {
            return false;
        }

        int m = Math.Max(0, marginPx);
        var inflated = new PixelRect(
            overlayBounds.Left - m,
            overlayBounds.Top - m,
            overlayBounds.Right + m,
            overlayBounds.Bottom + m);
        return inflated.Contains(cursor);
    }
}
