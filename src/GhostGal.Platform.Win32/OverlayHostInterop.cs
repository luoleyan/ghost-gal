using System.Runtime.InteropServices;
using GhostGal.Core.Overlay;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.Platform.Win32;

/// <summary>
/// Serialized Win32 layered overlay control helper (preserves ghost-tv alpha_io lock discipline).
/// </summary>
public static class OverlayHostInterop
{
    private static readonly object AlphaIoLock = new();

    public static bool SetAlpha(nint hwndValue, byte alpha)
    {
        lock (AlphaIoLock)
        {
            return PInvoke.SetLayeredWindowAttributes(
                new HWND(hwndValue),
                default,
                alpha,
                LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        }
    }

    public static bool SetClickThrough(nint hwndValue, bool clickThrough, byte alpha)
    {
        lock (AlphaIoLock)
        {
            var hwnd = new HWND(hwndValue);
            long cur = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            long desired = cur | (long)WINDOW_EX_STYLE.WS_EX_LAYERED | (long)WINDOW_EX_STYLE.WS_EX_TOPMOST;
            if (clickThrough)
            {
                desired |= (long)(WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE);
            }
            else
            {
                desired &= ~(long)(WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE);
            }

            if (desired != cur)
            {
                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)desired);
                PInvoke.SetWindowPos(
                    hwnd,
                    new HWND((nint)(-1)) /* HWND_TOPMOST */,
                    0, 0, 0, 0,
                    SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                    SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
            }

            return PInvoke.SetLayeredWindowAttributes(hwnd, default, alpha, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        }
    }

    public static bool AssertTopmostNoActivate(nint hwndValue) =>
        PInvoke.SetWindowPos(
            new HWND(hwndValue),
            new HWND((nint)(-1)) /* HWND_TOPMOST */,
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

    public static (bool Succeeded, int Win32Error) TrySetExcludeFromCapture(nint hwndValue, bool exclude)
    {
        var affinity = exclude
            ? WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE
            : WINDOW_DISPLAY_AFFINITY.WDA_NONE;
        bool ok = PInvoke.SetWindowDisplayAffinity(new HWND(hwndValue), affinity);
        return ok ? (true, 0) : (false, Marshal.GetLastWin32Error());
    }

    /// <summary>
    /// Checks whether a non-transient window currently sits above the overlay in Z-order.
    /// </summary>
    public static bool IsWindowOccludedByNonTransient(nint selfHwndValue)
    {
        var selfHwnd = new HWND(selfHwndValue);
        if (!PInvoke.IsWindowVisible(selfHwnd)) return false;

        HWND above = PInvoke.GetWindow(selfHwnd, GET_WINDOW_CMD.GW_HWNDPREV);
        while (!above.IsNull)
        {
            if (PInvoke.IsWindowVisible(above))
            {
                string cls = TargetWindowInspector.GetWindowClassName(above);
                if (!TopmostGuard.IsIgnoredTransientClass(cls))
                {
                    if (PInvoke.GetWindowRect(selfHwnd, out RECT selfRc) &&
                        PInvoke.GetWindowRect(above, out RECT aboveRc) &&
                        selfRc.left < aboveRc.right && selfRc.right > aboveRc.left &&
                        selfRc.top < aboveRc.bottom && selfRc.bottom > aboveRc.top)
                    {
                        return true;
                    }
                }
            }
            above = PInvoke.GetWindow(above, GET_WINDOW_CMD.GW_HWNDPREV);
        }

        return false;
    }
}
