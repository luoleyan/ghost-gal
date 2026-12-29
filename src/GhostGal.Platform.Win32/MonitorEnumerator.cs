using System.Runtime.InteropServices;
using GhostGal.Core.Geometry;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace GhostGal.Platform.Win32;

public sealed record MonitorWorkAreaInfo(
    long Handle,
    PixelRect WorkArea,
    PixelRect MonitorBounds,
    bool IsPrimary,
    uint Dpi);

/// <summary>
/// Read-only PerMonitorV2 physical display enumerator for corner teleport, multi-monitor switching,
/// and stale ModeBounds clamping.
/// </summary>
public static class MonitorEnumerator
{
    private const uint MonitorInfoPrimaryFlag = 0x00000001;

    public static IReadOnlyList<MonitorWorkAreaInfo> EnumerateMonitors()
    {
        var results = new List<MonitorWorkAreaInfo>();
        var prevDpiCtx = PInvoke.SetThreadDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4))); // PER_MONITOR_AWARE_V2
        try
        {
            unsafe
            {
                PInvoke.EnumDisplayMonitors(
                    HDC.Null,
                    (RECT*)null,
                    (hMonitor, _, _, _) =>
                    {
                        var info = ReadMonitorInfo(hMonitor);
                        if (info is not null)
                        {
                            results.Add(info);
                        }
                        return true;
                    },
                    0);
            }
        }
        finally
        {
            if (!prevDpiCtx.IsNull) PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
        }

        results.Sort((a, b) =>
        {
            int cmpLeft = a.WorkArea.Left.CompareTo(b.WorkArea.Left);
            if (cmpLeft != 0) return cmpLeft;
            int cmpTop = a.WorkArea.Top.CompareTo(b.WorkArea.Top);
            if (cmpTop != 0) return cmpTop;
            return a.Handle.CompareTo(b.Handle);
        });

        return results;
    }

    public static MonitorWorkAreaInfo? TryGetMonitorForWindow(long hwndValue)
    {
        var hwnd = new HWND((nint)hwndValue);
        if (!PInvoke.IsWindow(hwnd)) return null;

        var prevDpiCtx = PInvoke.SetThreadDpiAwarenessContext(new DPI_AWARENESS_CONTEXT((nint)(-4))); // PER_MONITOR_AWARE_V2
        try
        {
            HMONITOR hMonitor = PInvoke.MonitorFromWindow(hwnd, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
            if (hMonitor.IsNull) return null;
            return ReadMonitorInfo(hMonitor);
        }
        finally
        {
            if (!prevDpiCtx.IsNull) PInvoke.SetThreadDpiAwarenessContext(prevDpiCtx);
        }
    }

    private static MonitorWorkAreaInfo? ReadMonitorInfo(HMONITOR hMonitor)
    {
        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!PInvoke.GetMonitorInfo(hMonitor, ref mi))
        {
            return null;
        }

        uint dpi = 96u;
        try
        {
            HRESULT hr = PInvoke.GetDpiForMonitor(hMonitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out uint dpiX, out _);
            if (hr.Succeeded && dpiX > 0)
            {
                dpi = dpiX;
            }
        }
        catch
        {
            dpi = 96u;
        }

        var work = new PixelRect(mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom);
        var bounds = new PixelRect(mi.rcMonitor.left, mi.rcMonitor.top, mi.rcMonitor.right, mi.rcMonitor.bottom);
        bool isPrimary = (mi.dwFlags & MonitorInfoPrimaryFlag) != 0;

        unsafe
        {
            return new MonitorWorkAreaInfo((long)(nint)hMonitor.Value, work, bounds, isPrimary, dpi);
        }
    }
}
