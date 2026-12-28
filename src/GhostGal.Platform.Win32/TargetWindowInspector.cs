using System.Diagnostics;
using System.Runtime.InteropServices;
using GhostGal.Core.Geometry;
using GhostGal.Core.Overlay;
using GhostGal.Core.Recovery;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.Platform.Win32;

public sealed record CandidateWindowInfo(
    long Hwnd,
    int Pid,
    string ProcessName,
    string Title,
    string ClassName,
    string ExePath,
    uint WindowDpi,
    bool IsElevatedOrInaccessible);

public readonly record struct CursorProbeState(
    PixelPoint Position,
    bool IsVisible,
    PixelRect? ClipCursorRect);

public static class TargetWindowInspector
{
    public static IReadOnlyList<CandidateWindowInfo> EnumerateCandidateWindows(long selfHwnd = 0)
    {
        var results = new List<CandidateWindowInfo>();
        int selfPid = Environment.ProcessId;

        unsafe
        {
            PInvoke.EnumWindows((hwnd, _) =>
            {
                long rawHwnd = (long)(nint)hwnd.Value;
                if (rawHwnd == 0 || rawHwnd == selfHwnd || !PInvoke.IsWindowVisible(hwnd))
                {
                    return true;
                }

                uint pid = 0;
                PInvoke.GetWindowThreadProcessId(hwnd, &pid);
                if (pid == 0 || pid == (uint)selfPid)
                {
                    return true;
                }

                string title = GetWindowTitle(hwnd);
                if (string.IsNullOrWhiteSpace(title))
                {
                    return true;
                }

                string className = GetWindowClassName(hwnd);
                if (TopmostGuard.IsIgnoredTransientClass(className))
                {
                    return true;
                }

                var (exists, unreadable, _, exePath) = QueryProcessMetadata((int)pid);
                if (!exists)
                {
                    return true;
                }

                string procName = !string.IsNullOrWhiteSpace(exePath)
                    ? Path.GetFileName(exePath)
                    : $"PID {pid}";

                results.Add(new CandidateWindowInfo(
                    Hwnd: rawHwnd,
                    Pid: (int)pid,
                    ProcessName: procName,
                    Title: title,
                    ClassName: className,
                    ExePath: exePath ?? string.Empty,
                    WindowDpi: GetWindowDpi(rawHwnd),
                    IsElevatedOrInaccessible: unreadable));

                return true;
            }, 0);
        }

        return results;
    }

    public static TargetIdentityFingerprint? TryCaptureIdentity(long hwndValue)
    {
        var hwnd = new HWND((nint)hwndValue);
        if (!PInvoke.IsWindow(hwnd)) return null;

        uint pid;
        unsafe { PInvoke.GetWindowThreadProcessId(hwnd, &pid); }
        if (pid == 0) return null;

        var (exists, unreadable, startTimeUtc, exePath) = QueryProcessMetadata((int)pid);
        if (!exists || unreadable || startTimeUtc is null || string.IsNullOrWhiteSpace(exePath))
        {
            return null;
        }

        return new TargetIdentityFingerprint(
            Pid: (int)pid,
            ProcessStartTimeUtc: startTimeUtc.Value,
            NormalizedExePath: RecoveryStateMachine.NormalizePath(exePath),
            Hwnd: hwndValue,
            WindowClassName: GetWindowClassName(hwnd));
    }

    public static IdentityVerificationStatus EvaluateLiveIdentity(TargetIdentityFingerprint expected)
    {
        var (exists, unreadable, liveStartUtc, liveExePath) = QueryProcessMetadata(expected.Pid);
        var hwnd = new HWND((nint)expected.Hwnd);

        bool hwndValidForPid = false;
        string? liveClassName = null;
        if (PInvoke.IsWindow(hwnd))
        {
            uint hwndPid;
            unsafe { PInvoke.GetWindowThreadProcessId(hwnd, &hwndPid); }
            if (hwndPid == (uint)expected.Pid)
            {
                hwndValidForPid = true;
                liveClassName = GetWindowClassName(hwnd);
            }
        }

        return RecoveryStateMachine.EvaluateIdentity(
            expected, exists, unreadable, liveStartUtc, liveExePath, hwndValidForPid, liveClassName);
    }

    public static OriginalWindowSnapshot? TryCaptureSnapshot(long hwndValue, IProcessAudioController audio)
    {
        var hwnd = new HWND((nint)hwndValue);
        if (!PInvoke.IsWindow(hwnd)) return null;

        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!PInvoke.GetWindowPlacement(hwnd, ref placement)) return null;

        bool isVisible = PInvoke.IsWindowVisible(hwnd);
        bool isMinimized = PInvoke.IsIconic(hwnd);
        long exStyle = GetWindowExStyle(hwnd);
        bool isTopmost = (exStyle & (long)WINDOW_EX_STYLE.WS_EX_TOPMOST) != 0;

        HWND owner = PInvoke.GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER);
        bool isToolWindow = (exStyle & (long)WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) != 0;
        bool isAppWindow = (exStyle & (long)WINDOW_EX_STYLE.WS_EX_APPWINDOW) != 0;
        bool hadTaskbarTab = isVisible && (isAppWindow || (owner.IsNull && !isToolWindow));

        uint pid;
        unsafe { PInvoke.GetWindowThreadProcessId(hwnd, &pid); }
        var audioState = pid != 0 ? audio.TryGetProcessAudioState((int)pid) : default;

        var rect = new PixelRect(
            placement.rcNormalPosition.left,
            placement.rcNormalPosition.top,
            placement.rcNormalPosition.right,
            placement.rcNormalPosition.bottom);

        if (isVisible && !isMinimized && PInvoke.GetWindowRect(hwnd, out RECT liveRect))
        {
            rect = new PixelRect(liveRect.left, liveRect.top, liveRect.right, liveRect.bottom);
        }

        return new OriginalWindowSnapshot(
            NormalRect: rect,
            ShowCmd: (int)placement.showCmd,
            WasVisible: isVisible,
            WasMinimized: isMinimized,
            OriginalExStyle: exStyle,
            WasTopmost: isTopmost,
            HadTaskbarTab: hadTaskbarTab,
            WasAudioMuted: audioState.SessionFound && audioState.IsMuted,
            OriginalAudioVolume: audioState.SessionFound ? audioState.Volume : 1.0f);
    }

    public static CursorProbeState GetCursorProbeState()
    {
        PInvoke.GetCursorPos(out var pt);

        var info = new CURSORINFO { cbSize = (uint)Marshal.SizeOf<CURSORINFO>() };
        bool visible = !PInvoke.GetCursorInfo(ref info)
            || (info.flags & CURSORINFO_FLAGS.CURSOR_SHOWING) != 0;

        PixelRect? clipRect = null;
        if (PInvoke.GetClipCursor(out RECT clip))
        {
            clipRect = new PixelRect(clip.left, clip.top, clip.right, clip.bottom);
        }

        return new CursorProbeState(new PixelPoint(pt.X, pt.Y), visible, clipRect);
    }

    public static PixelRect? TryGetMonitorWorkArea(long hwndValue)
    {
        var hMon = PInvoke.MonitorFromWindow(new HWND((nint)hwndValue), MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        if (hMon.IsNull) return null;

        var mi = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        if (!PInvoke.GetMonitorInfo(hMon, ref mi)) return null;

        return new PixelRect(mi.rcWork.left, mi.rcWork.top, mi.rcWork.right, mi.rcWork.bottom);
    }

    public static bool IsWindowValid(long hwndValue) => PInvoke.IsWindow(new HWND((nint)hwndValue));
    public static bool IsWindowVisibleNative(long hwndValue) => PInvoke.IsWindowVisible(new HWND((nint)hwndValue));
    public static bool IsWindowMinimizedNative(long hwndValue) => PInvoke.IsIconic(new HWND((nint)hwndValue));
    public static long GetWindowExStyle(long hwndValue) => GetWindowExStyle(new HWND((nint)hwndValue));
    internal static long GetWindowExStyle(HWND hwnd) => PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);

    public static PixelSize? TryGetClientSize(long hwndValue) =>
        PInvoke.GetClientRect(new HWND((nint)hwndValue), out RECT rc)
            ? new PixelSize(rc.right - rc.left, rc.bottom - rc.top)
            : null;

    public static PixelRect? TryGetWindowRect(long hwndValue) =>
        PInvoke.GetWindowRect(new HWND((nint)hwndValue), out RECT rc)
            ? new PixelRect(rc.left, rc.top, rc.right, rc.bottom)
            : null;

    public static uint GetWindowDpi(long hwndValue)
    {
        uint dpi = PInvoke.GetDpiForWindow(new HWND((nint)hwndValue));
        return dpi == 0 ? 96u : dpi;
    }

    public static long GetForegroundWindowHandle()
    {
        unsafe { return (long)(nint)PInvoke.GetForegroundWindow().Value; }
    }

    public static string GetWindowClassNamePublic(long hwndValue) => GetWindowClassName(new HWND((nint)hwndValue));

    public static bool TrySetForeground(long hwndValue) =>
        PInvoke.SetForegroundWindow(new HWND((nint)hwndValue));

    public static (bool ProcessExists, bool Unreadable, DateTimeOffset? StartTimeUtc, string? ExePath) QueryProcessMetadata(int pid)
    {
        if (pid <= 0) return (false, false, null, null);

        try
        {
            using var proc = Process.GetProcessById(pid);
            if (proc.HasExited) return (false, false, null, null);
        }
        catch (ArgumentException)
        {
            return (false, false, null, null);
        }
        catch
        {
            // Process may exist under restricted access; check via OpenProcess.
        }

        using var hProcess = PInvoke.OpenProcess_SafeHandle(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (hProcess.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            return err == 87 ? (false, false, null, null) : (true, true, null, null);
        }

        DateTimeOffset? startUtc = null;
        if (PInvoke.GetProcessTimes(hProcess, out var creation, out _, out _, out _))
        {
            long fileTime = ((long)creation.dwHighDateTime << 32) | (uint)creation.dwLowDateTime;
            startUtc = DateTimeOffset.FromFileTime(fileTime).ToUniversalTime();
        }

        string? exePath = null;
        Span<char> buf = stackalloc char[1024];
        uint len = (uint)buf.Length;
        if (PInvoke.QueryFullProcessImageName(hProcess, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buf, ref len) && len > 0)
        {
            exePath = new string(buf[..(int)len]);
        }

        if (startUtc is null || string.IsNullOrWhiteSpace(exePath))
        {
            return (true, true, startUtc, exePath);
        }

        return (true, false, startUtc, exePath);
    }

    internal static string GetWindowTitle(HWND hwnd)
    {
        int len = PInvoke.GetWindowTextLength(hwnd);
        if (len <= 0) return string.Empty;

        unsafe
        {
            char[] buf = new char[len + 1];
            fixed (char* ptr = buf)
            {
                int copied = PInvoke.GetWindowText(hwnd, ptr, buf.Length);
                return copied > 0 ? new string(buf, 0, copied) : string.Empty;
            }
        }
    }

    internal static string GetWindowClassName(HWND hwnd)
    {
        unsafe
        {
            char* buf = stackalloc char[256];
            int copied = PInvoke.GetClassName(hwnd, buf, 256);
            return copied > 0 ? new string(buf, 0, copied) : string.Empty;
        }
    }
}
