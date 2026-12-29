using GhostGal.Core.Geometry;
using GhostGal.Core.Profiles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace GhostGal.Platform.Win32;

/// <summary>
/// M1 Tier 1 zero-focus-steal background input forwarder using PerMonitorV2-wrapped PostMessage.
/// </summary>
public static class InputForwarder
{
    public static bool SendPostMessageClick(long targetHwnd, PixelPoint clientPoint)
    {
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd)) return false;

        var prevDpiCtx = PInvoke.SetThreadDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4))); // PER_MONITOR_AWARE_V2
        try
        {
            nint lParam = MakeLParam(clientPoint.X, clientPoint.Y);
            bool move = PInvoke.PostMessage(hwnd, PInvoke.WM_MOUSEMOVE, 0, lParam);
            bool down = PInvoke.PostMessage(hwnd, PInvoke.WM_LBUTTONDOWN, 0x0001 /* MK_LBUTTON */, lParam);
            bool up = PInvoke.PostMessage(hwnd, PInvoke.WM_LBUTTONUP, 0, lParam);
            return move && down && up;
        }
        finally
        {
            if (!prevDpiCtx.IsNull) PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
        }
    }

    public static bool SendPostMessageKey(long targetHwnd, ushort virtualKey)
    {
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd)) return false;

        uint scanCode = PInvoke.MapVirtualKey(virtualKey, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
        nint downLParam = (nint)(1u | (scanCode << 16));
        nint upLParam = (nint)(1u | (scanCode << 16) | (1u << 30) | (1u << 31));

        bool down = PInvoke.PostMessage(hwnd, PInvoke.WM_KEYDOWN, virtualKey, downLParam);
        bool up = PInvoke.PostMessage(hwnd, PInvoke.WM_KEYUP, virtualKey, upLParam);
        return down && up;
    }

    public static bool SendPostMessageWheel(long targetHwnd, PixelPoint clientPoint, int wheelDelta)
    {
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd)) return false;

        var prevDpiCtx = PInvoke.SetThreadDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4))); // PER_MONITOR_AWARE_V2
        try
        {
            var screenPt = new System.Drawing.Point(clientPoint.X, clientPoint.Y);
            PInvoke.ClientToScreen(hwnd, ref screenPt);

            nuint wParam = (nuint)(((uint)(short)wheelDelta) << 16);
            nint lParam = MakeLParam(screenPt.X, screenPt.Y);
            return PInvoke.PostMessage(hwnd, PInvoke.WM_MOUSEWHEEL, wParam, lParam);
        }
        finally
        {
            if (!prevDpiCtx.IsNull) PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
        }
    }

    /// <summary>
    /// Executes a configured per-game Tier 1 PostMessage action binding (strictly zero SendInput).
    /// </summary>
    public static bool ExecuteActionBinding(long targetHwnd, GameActionBinding? binding, PixelSize? clientSize = null)
    {
        if (binding is null || binding.Kind == GameActionInputKind.Unbound)
        {
            return false;
        }

        if (!PInvoke.IsWindow(new HWND((nint)targetHwnd)))
        {
            return false;
        }

        switch (binding.Kind)
        {
            case GameActionInputKind.Key:
                return binding.VirtualKey != 0 && SendPostMessageKey(targetHwnd, binding.VirtualKey);

            case GameActionInputKind.ClientClick:
            {
                var size = clientSize is { Width: > 0, Height: > 0 }
                    ? clientSize.Value
                    : TargetWindowInspector.TryGetTargetNativeClientSize(targetHwnd);
                if (size is not { Width: > 0, Height: > 0 } s)
                {
                    return false;
                }

                int px = Math.Clamp((int)Math.Round(Math.Clamp(binding.NormalizedX, 0.0, 1.0) * s.Width), 0, s.Width - 1);
                int py = Math.Clamp((int)Math.Round(Math.Clamp(binding.NormalizedY, 0.0, 1.0) * s.Height), 0, s.Height - 1);
                return SendPostMessageClick(targetHwnd, new PixelPoint(px, py));
            }

            case GameActionInputKind.Wheel:
            {
                if (binding.WheelDelta == 0)
                {
                    return false;
                }

                var size = clientSize is { Width: > 0, Height: > 0 }
                    ? clientSize.Value
                    : TargetWindowInspector.TryGetTargetNativeClientSize(targetHwnd);
                var pt = size is { Width: > 0, Height: > 0 } s
                    ? new PixelPoint(s.Width / 2, s.Height / 2)
                    : new PixelPoint(100, 100);
                return SendPostMessageWheel(targetHwnd, pt, binding.WheelDelta);
            }

            default:
                return false;
        }
    }

    private static nint MakeLParam(int x, int y) =>
        (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
}
