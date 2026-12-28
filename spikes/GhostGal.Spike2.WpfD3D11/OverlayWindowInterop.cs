using System.Drawing;
using System.Runtime.InteropServices;
using GhostGal.SpikeCommon.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.Spike2.WpfD3D11;

public static class OverlayWindowInterop
{
    public static void InitLayeredWindow(nint hwndPtr, byte initialAlpha)
    {
        var hwnd = new HWND(hwndPtr);
        long ex = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long next = ex | (long)WINDOW_EX_STYLE.WS_EX_LAYERED;
        if (next != ex)
        {
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)next);
        }

        PInvoke.SetLayeredWindowAttributes(hwnd, default, Math.Max((byte)1, initialAlpha), LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        PInvoke.SetWindowPos(
            hwnd,
            new HWND((nint)(-1)) /* HWND_TOPMOST */,
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
    }

    public static bool SetAlpha(nint hwndPtr, byte alpha)
    {
        var hwnd = new HWND(hwndPtr);
        long ex = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        if ((ex & (long)WINDOW_EX_STYLE.WS_EX_LAYERED) == 0)
        {
            PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)(ex | (long)WINDOW_EX_STYLE.WS_EX_LAYERED));
        }

        return PInvoke.SetLayeredWindowAttributes(hwnd, default, Math.Max((byte)1, alpha), LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
    }

    public static (bool SetLwaOk, long AfterSetLong, long AfterSwp, int LastErr) SetClickThroughDiag(nint hwndPtr, bool enabled, byte alpha)
    {
        var hwnd = new HWND(hwndPtr);
        long ghostMask = (long)(WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_NOACTIVATE);
        long cur = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long baseStyle = cur | (long)WINDOW_EX_STYLE.WS_EX_LAYERED;
        long next = enabled ? (baseStyle | ghostMask) : (baseStyle & ~ghostMask);

        PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)next);
        long afterSetLong = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);

        PInvoke.SetWindowPos(
            hwnd,
            new HWND((nint)(-1)),
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
        long afterSwp = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);

        bool lwa = PInvoke.SetLayeredWindowAttributes(hwnd, default, Math.Max((byte)1, alpha), LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        int err = Marshal.GetLastWin32Error();
        return (lwa, afterSetLong, afterSwp, err);
    }

    public static bool TrySetExcludeFromCapture(nint hwndPtr, bool exclude)
    {
        uint affinity = exclude
            ? (uint)WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE
            : (uint)WINDOW_DISPLAY_AFFINITY.WDA_NONE;
        return PInvoke.SetWindowDisplayAffinity(new HWND(hwndPtr), (WINDOW_DISPLAY_AFFINITY)affinity);
    }

    public static void PlaceAtTopOfNormalBand(long targetHwnd)
    {
        // HWND_TOP (0) brings the non-topmost target to the top of the normal Z-order band
        // (directly beneath HWND_TOPMOST overlays) even when foreground lock blocks SetForegroundWindow.
        PInvoke.SetWindowPos(
            new HWND((nint)targetHwnd),
            new HWND(0),
            0, 0, 0, 0,
            SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
    }

    public static long HitTestScreenPoint(int screenX, int screenY)
    {
        unsafe
        {
            return (long)(nint)PInvoke.WindowFromPoint(new Point(screenX, screenY)).Value;
        }
    }

    public static long GetForegroundHwnd()
    {
        unsafe
        {
            return (long)(nint)PInvoke.GetForegroundWindow().Value;
        }
    }

    /// <summary>
    /// Emits a real OS mouse click at (screenX, screenY) from a non-UI thread (so the overlay's
    /// WPF message pump stays responsive to WM_NCHITTEST) ONLY after verifying WindowFromPoint
    /// hits <paramref name="expectedUnderlyingHwnd"/>.
    /// </summary>
    public static bool SendVerifiedClickThroughMouse(int screenX, int screenY, long expectedUnderlyingHwnd)
    {
        long hit = HitTestScreenPoint(screenX, screenY);
        if (hit != expectedUnderlyingHwnd)
        {
            return false;
        }

        int screenW = Math.Max(1, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CXSCREEN));
        int screenH = Math.Max(1, PInvoke.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_CYSCREEN));
        int absX = (int)Math.Round(screenX * 65535.0 / Math.Max(1, screenW - 1));
        int absY = (int)Math.Round(screenY * 65535.0 / Math.Max(1, screenH - 1));

        PInvoke.GetCursorPos(out Point savedCursor);
        try
        {
            PInvoke.SetCursorPos(screenX, screenY);
            Thread.Sleep(30);

            if (HitTestScreenPoint(screenX, screenY) != expectedUnderlyingHwnd)
            {
                return false;
            }

            var moveDown = new INPUT
            {
                type = INPUT_TYPE.INPUT_MOUSE,
                Anonymous = new INPUT._Anonymous_e__Union
                {
                    mi = new MOUSEINPUT
                    {
                        dx = absX,
                        dy = absY,
                        dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTDOWN,
                    },
                },
            };
            var up = new INPUT
            {
                type = INPUT_TYPE.INPUT_MOUSE,
                Anonymous = new INPUT._Anonymous_e__Union
                {
                    mi = new MOUSEINPUT
                    {
                        dx = absX,
                        dy = absY,
                        dwFlags = MOUSE_EVENT_FLAGS.MOUSEEVENTF_MOVE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_ABSOLUTE | MOUSE_EVENT_FLAGS.MOUSEEVENTF_LEFTUP,
                    },
                },
            };

            uint sentDown, sentUp;
            unsafe
            {
                sentDown = PInvoke.SendInput(1, &moveDown, Marshal.SizeOf<INPUT>());
                Thread.Sleep(35);
                sentUp = PInvoke.SendInput(1, &up, Marshal.SizeOf<INPUT>());
                Thread.Sleep(60);
            }
            return sentDown == 1 && sentUp == 1;
        }
        finally
        {
            PInvoke.SetCursorPos(savedCursor.X, savedCursor.Y);
        }
    }

    /// <summary>
    /// Diagnostic desktop composition sampler (used ONLY in the separate diagnostic pass with
    /// WDA_EXCLUDEFROMCAPTURE=OFF): reads a 16x16 grid from the composited screen region of the
    /// overlay to independently verify non-black live visual output (not relying solely on Present HRESULT).
    /// </summary>
    public static (bool IsBlackOrBlank, int MeanLuma, int ColorVariance) SampleDesktopCompositionRegion(PixelRect rect)
    {
        if (rect.Width <= 4 || rect.Height <= 4)
        {
            return (true, 0, 0);
        }

        var screenDc = PInvoke.GetDC(default);
        if (screenDc.IsNull)
        {
            return (true, 0, 0);
        }

        try
        {
            var memDc = PInvoke.CreateCompatibleDC(screenDc);
            if (memDc.IsNull)
            {
                return (true, 0, 0);
            }

            try
            {
                var bmp = PInvoke.CreateCompatibleBitmap(screenDc, rect.Width, rect.Height);
                if (bmp.IsNull)
                {
                    return (true, 0, 0);
                }

                try
                {
                    var old = PInvoke.SelectObject(memDc, bmp);
                    try
                    {
                        PInvoke.BitBlt(memDc, 0, 0, rect.Width, rect.Height, screenDc, rect.Left, rect.Top, ROP_CODE.SRCCOPY);

                        var bmi = new BITMAPINFO
                        {
                            bmiHeader = new BITMAPINFOHEADER
                            {
                                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                                biWidth = rect.Width,
                                biHeight = -rect.Height, // top-down
                                biPlanes = 1,
                                biBitCount = 32,
                                biCompression = 0, // BI_RGB
                            },
                        };

                        byte[] pixels = new byte[rect.Width * rect.Height * 4];
                        unsafe
                        {
                            fixed (byte* pBits = pixels)
                            {
                                PInvoke.GetDIBits(memDc, bmp, 0, (uint)rect.Height, pBits, &bmi, DIB_USAGE.DIB_RGB_COLORS);
                            }
                        }

                        long sumLuma = 0;
                        int minLuma = 255, maxLuma = 0;
                        int samples = 0;
                        int stepX = Math.Max(1, rect.Width / 16);
                        int stepY = Math.Max(1, rect.Height / 16);

                        for (int y = 0; y < rect.Height; y += stepY)
                        {
                            for (int x = 0; x < rect.Width; x += stepX)
                            {
                                int idx = (y * rect.Width + x) * 4;
                                int luma = (pixels[idx] + pixels[idx + 1] + pixels[idx + 2]) / 3;
                                sumLuma += luma;
                                if (luma < minLuma) minLuma = luma;
                                if (luma > maxLuma) maxLuma = luma;
                                samples++;
                            }
                        }

                        int mean = samples > 0 ? (int)(sumLuma / samples) : 0;
                        int variance = maxLuma - minLuma;
                        bool blackOrBlank = mean < 12 && variance < 10;
                        return (blackOrBlank, mean, variance);
                    }
                    finally
                    {
                        PInvoke.SelectObject(memDc, old);
                    }
                }
                finally
                {
                    PInvoke.DeleteObject(bmp);
                }
            }
            finally
            {
                PInvoke.DeleteDC(memDc);
            }
        }
        finally
        {
            PInvoke.ReleaseDC(default, screenDc);
        }
    }
}
