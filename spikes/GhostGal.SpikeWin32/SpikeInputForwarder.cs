using System.Diagnostics;
using System.Runtime.InteropServices;
using GhostGal.SpikeCommon.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace GhostGal.SpikeWin32;

public sealed record Tier2SendResult(
    bool Succeeded,
    bool ActivationVerified,
    bool FocusRestored,
    int KeysSent,
    double ElapsedMs,
    string? FailureReason);

public static class SpikeInputForwarder
{
    public static bool SendPostMessageClick(long targetHwnd, PixelPoint clientPoint)
    {
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd))
        {
            return false;
        }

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
            if (!prevDpiCtx.IsNull)
            {
                PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
            }
        }
    }

    public static bool SendPostMessageKey(long targetHwnd, ushort virtualKey)
    {
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd))
        {
            return false;
        }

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
        if (!PInvoke.IsWindow(hwnd))
        {
            return false;
        }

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
            if (!prevDpiCtx.IsNull)
            {
                PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
            }
        }
    }

    /// <summary>
    /// Experimental Tier 2 keyboard-only SendInput fallback.
    /// NEVER moves offscreen targets onto visible monitors, NEVER moves the mouse cursor,
    /// and strictly verifies GetForegroundWindow() == targetHwnd before emitting ANY keystroke.
    /// Note: even with activation verification, a microsecond-scale OS foreground race window
    /// remains a known technical boundary on multitasking desktops.
    /// </summary>
    public static Tier2SendResult SendExperimentalTier2Key(
        long targetHwnd,
        ushort virtualKey,
        Func<long, bool>? activateOverride = null,
        Func<long>? getForegroundOverride = null)
    {
        var sw = Stopwatch.StartNew();
        var hwnd = new HWND((nint)targetHwnd);
        if (!PInvoke.IsWindow(hwnd))
        {
            return new Tier2SendResult(false, false, false, 0, sw.Elapsed.TotalMilliseconds, "Target HWND is invalid.");
        }

        HWND prevFg = PInvoke.GetForegroundWindow();
        bool activated = activateOverride is not null
            ? activateOverride(targetHwnd)
            : PInvoke.SetForegroundWindow(hwnd);

        // Strictly verify foreground HWND matches target before sending ANY keystroke (never bypassed by activateOverride).
        long liveFg = getForegroundOverride is not null
            ? getForegroundOverride()
            : TargetWindowInspector.GetForegroundWindowHandle();
        bool verified = activated && liveFg == targetHwnd;
        if (!verified)
        {
            sw.Stop();
            return new Tier2SendResult(
                Succeeded: false,
                ActivationVerified: false,
                FocusRestored: prevFg == PInvoke.GetForegroundWindow(),
                KeysSent: 0,
                ElapsedMs: sw.Elapsed.TotalMilliseconds,
                FailureReason: "Target window activation failed or foreground verification mismatch; aborted with 0 keys sent.");
        }

        uint scanCode = PInvoke.MapVirtualKey(virtualKey, MAP_VIRTUAL_KEY_TYPE.MAPVK_VK_TO_VSC);
        Span<INPUT> inputs = stackalloc INPUT[2];
        inputs[0] = new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = (VIRTUAL_KEY)virtualKey,
                    wScan = (ushort)scanCode,
                    dwFlags = 0,
                },
            },
        };
        inputs[1] = new INPUT
        {
            type = INPUT_TYPE.INPUT_KEYBOARD,
            Anonymous = new INPUT._Anonymous_e__Union
            {
                ki = new KEYBDINPUT
                {
                    wVk = (VIRTUAL_KEY)virtualKey,
                    wScan = (ushort)scanCode,
                    dwFlags = KEYBD_EVENT_FLAGS.KEYEVENTF_KEYUP,
                },
            },
        };

        uint sent;
        unsafe
        {
            fixed (INPUT* pInputs = inputs)
            {
                sent = PInvoke.SendInput((uint)inputs.Length, pInputs, Marshal.SizeOf<INPUT>());
            }
        }

        bool focusRestored = true;
        if (!prevFg.IsNull && prevFg != hwnd && PInvoke.IsWindow(prevFg))
        {
            focusRestored = PInvoke.SetForegroundWindow(prevFg) && PInvoke.GetForegroundWindow() == prevFg;
        }

        sw.Stop();
        int keysSent = sent == 2 ? 1 : 0;
        return new Tier2SendResult(
            Succeeded: keysSent == 1,
            ActivationVerified: true,
            FocusRestored: focusRestored,
            KeysSent: keysSent,
            ElapsedMs: sw.Elapsed.TotalMilliseconds,
            FailureReason: keysSent == 1 ? null : $"SendInput returned {sent}/2 events.");
    }

    private static nint MakeLParam(int x, int y) =>
        (nint)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
}
