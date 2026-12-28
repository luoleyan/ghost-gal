using System.Runtime.InteropServices;
using GhostGal.Core.Theming;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;

namespace GhostGal.Platform.Win32;

/// <summary>
/// Read-only Windows theme detection and hardware-composited DWM window appearance helper
/// (Immersive Dark Mode, Windows 11 rounded corners, and Mica Alt / Mica system backdrop).
/// </summary>
public static class SystemThemeInterop
{
    private const string PersonalizeSubKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeSubKey, writable: false);
            if (key?.GetValue("AppsUseLightTheme") is int value)
            {
                return value != 0;
            }
        }
        catch
        {
            // Fall back safely to Dark mode if registry read is restricted.
        }

        return false;
    }

    public static RgbColor GetReadableSystemAccent(ResolvedTheme resolvedTheme)
    {
        try
        {
            HRESULT hr = PInvoke.DwmGetColorizationColor(out uint argb, out _);
            if (hr.Succeeded)
            {
                byte r = (byte)((argb >> 16) & 0xFF);
                byte g = (byte)((argb >> 8) & 0xFF);
                byte b = (byte)(argb & 0xFF);
                return ThemeAccentMath.AdjustAccentForSurface(r, g, b, resolvedTheme);
            }
        }
        catch
        {
            // Fall through to curated Fluent accent defaults.
        }

        return resolvedTheme == ResolvedTheme.Dark
            ? new RgbColor(56, 189, 248)   // Sky 400
            : new RgbColor(2, 132, 199);   // Sky 600
    }

    /// <summary>
    /// Applies Windows 10/11 native immersive dark mode, Windows 11 rounded corners, and optional
    /// Windows 11 22H2+ Mica Alt / Mica backdrop directly via DWM (zero extra CPU cost).
    /// Returns true if a native translucent DWM system backdrop was successfully enabled.
    /// </summary>
    public static bool TryApplyDwmWindowAppearance(
        long hwndValue,
        bool isDark,
        bool enableMicaBackdrop,
        bool smallRoundedCorners = false)
    {
        if (hwndValue == 0) return false;
        var hwnd = new HWND((nint)hwndValue);
        if (!PInvoke.IsWindow(hwnd)) return false;

        unsafe
        {
            // 1. Immersive dark mode (titlebar & DWM frame tint).
            int darkFlag = isDark ? 1 : 0;
            PInvoke.DwmSetWindowAttribute(
                hwnd,
                DWMWINDOWATTRIBUTE.DWMWA_USE_IMMERSIVE_DARK_MODE,
                &darkFlag,
                sizeof(int));

            // 2. Native Windows 11 rounded corners (Build 22000+).
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                int cornerPref = (int)(smallRoundedCorners
                    ? DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUNDSMALL
                    : DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_ROUND);
                PInvoke.DwmSetWindowAttribute(
                    hwnd,
                    DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE,
                    &cornerPref,
                    sizeof(int));
            }

            // 3. Native Windows 11 22H2+ Mica Alt / Mica backdrop (Build 22621+).
            if (enableMicaBackdrop && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            {
                int micaAlt = (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_TABBEDWINDOW;
                if (PInvoke.DwmSetWindowAttribute(
                        hwnd,
                        DWMWINDOWATTRIBUTE.DWMWA_SYSTEMBACKDROP_TYPE,
                        &micaAlt,
                        sizeof(int)).Succeeded)
                {
                    return true;
                }

                int micaMain = (int)DWM_SYSTEMBACKDROP_TYPE.DWMSBT_MAINWINDOW;
                if (PInvoke.DwmSetWindowAttribute(
                        hwnd,
                        DWMWINDOWATTRIBUTE.DWMWA_SYSTEMBACKDROP_TYPE,
                        &micaMain,
                        sizeof(int)).Succeeded)
                {
                    return true;
                }
            }
        }

        return false;
    }
}
