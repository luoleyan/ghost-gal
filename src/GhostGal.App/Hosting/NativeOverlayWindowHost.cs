using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using GhostGal.App.Theming;
using GhostGal.App.Views;
using GhostGal.Capture;
using GhostGal.Core.Geometry;
using GhostGal.Core.Theming;
using GhostGal.Platform.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.App.Hosting;

/// <summary>
/// Phase 0 Ruling #1 production host:
/// Plain Win32 WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW top-level container HWND
/// (strictly NO CS_OWNDC and NO WPF AllowsTransparency) hosting:
///   1) Child WPF HwndSource (36px collapsible OverlayChromeControl)
///   2) Child Win32 stage HWND bound to D3D11ProjectionRenderer (DirectComposition primary, FlipDiscard fallback).
/// </summary>
public sealed class NativeOverlayWindowHost : IDisposable
{
    private const int DefaultChromeHeight = 36;
    private const int ResizeBorderPx = 6;
    private const int HTCLIENT = 1;
    private const int HTCAPTION = 2;
    private const int HTLEFT = 10;
    private const int HTRIGHT = 11;
    private const int HTTOP = 12;
    private const int HTTOPLEFT = 13;
    private const int HTTOPRIGHT = 14;
    private const int HTBOTTOM = 15;
    private const int HTBOTTOMLEFT = 16;
    private const int HTBOTTOMRIGHT = 17;
    private const int HTTRANSPARENT = -1;

    private static readonly object ClassRegLock = new();
    private static readonly string TopClassName = "GhostGalOverlayHostClass";
    private static readonly string StageClassName = "GhostGalStageCanvasClass";
    private static readonly ConcurrentDictionary<nint, NativeOverlayWindowHost> TopInstances = new();
    private static readonly ConcurrentDictionary<nint, NativeOverlayWindowHost> StageInstances = new();
    private static WNDPROC? _topWndProc;
    private static WNDPROC? _stageWndProc;
    private static bool _classesRegistered;

    private HWND _topHwnd;
    private HWND _stageHwnd;
    private HwndSource? _chromeSource;
    private HwndSource? _disguiseSource;
    private StealthTextView? _disguiseView;
    private int _totalWidth;
    private int _totalHeight;
    private int _chromeHeight = DefaultChromeHeight;
    private bool _clickThrough;
    private bool _showingDisguise;
    private bool _suppressDpiSuggestedResize;
    private byte _currentAlpha = 235;
    private bool _disposed;

    public nint TopHwnd { get { unsafe { return (nint)_topHwnd.Value; } } }
    public nint StageHwnd { get { unsafe { return (nint)_stageHwnd.Value; } } }
    public int ChromeHeightPx => _chromeHeight;
    public bool IsShowingDisguise => _showingDisguise;
    public PixelSize StageSize => new(Math.Max(1, _totalWidth), Math.Max(1, _totalHeight - _chromeHeight));
    public OverlayChromeControl Chrome { get; }
    public D3D11ProjectionRenderer Renderer { get; }
    public StealthTextView DisguiseView => EnsureDisguiseView();

    public event Action<int>? HotkeyPressed;
    public event Action<PixelPoint>? StageLeftClicked;
    public event Action<PixelPoint, int>? StageMouseWheeled;
    public event Action<PixelRect>? BoundsCommitted;
    public event Action? CloseRequested;

    public NativeOverlayWindowHost(
        int x = 180,
        int y = 180,
        int width = 640,
        int height = 420,
        D3D11RenderBackend preferredBackend = D3D11RenderBackend.DirectComposition)
    {
        _totalWidth = Math.Max(200, width);
        _totalHeight = Math.Max(140, height);

        EnsureWindowClassesRegistered();

        unsafe
        {
            _topHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
                TopClassName,
                "GhostGal Overlay",
                WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_CLIPCHILDREN,
                x, y, _totalWidth, _totalHeight,
                default, default, default, null);

            if (_topHwnd.IsNull)
            {
                throw new InvalidOperationException($"CreateWindowEx top-level failed: Win32 err {Marshal.GetLastWin32Error()}");
            }

            try
            {
                TopInstances[(nint)_topHwnd.Value] = this;
                OverlayHostInterop.SetAlpha((nint)_topHwnd.Value, _currentAlpha);
                ApplyDwmThemeAppearance();
                _chromeHeight = ComputeScaledChromeHeightPx();

                // Child 1: WPF HwndSource for DPI-scaled dark glass chrome bar (36 DIP -> physical px).
                Chrome = new OverlayChromeControl();
                Chrome.DragRequested += BeginDragMove;
                ThemeManager.Instance.ThemeChanged += OnThemeChanged;
                var wpfParams = new HwndSourceParameters("GhostGalChrome")
                {
                    ParentWindow = (nint)_topHwnd.Value,
                    WindowStyle = (int)(WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE),
                    PositionX = 0,
                    PositionY = 0,
                    Width = _totalWidth,
                    Height = _chromeHeight,
                };
                _chromeSource = new HwndSource(wpfParams) { RootVisual = Chrome };

                // Child 2: Win32 stage canvas for D3D11 SwapChain.
                int stageH = Math.Max(1, _totalHeight - _chromeHeight);
                _stageHwnd = PInvoke.CreateWindowEx(
                    0,
                    StageClassName,
                    string.Empty,
                    WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE,
                    0, _chromeHeight, _totalWidth, stageH,
                    _topHwnd, default, default, null);

                if (_stageHwnd.IsNull)
                {
                    throw new InvalidOperationException($"CreateWindowEx stage child failed: Win32 err {Marshal.GetLastWin32Error()}");
                }

                StageInstances[(nint)_stageHwnd.Value] = this;
                Renderer = D3D11ProjectionRenderer.Create((nint)_stageHwnd.Value, _totalWidth, stageH, preferredBackend);
            }
            catch
            {
                Dispose();
                throw;
            }
        }
    }

    public bool SetAlpha(byte alpha)
    {
        if (_disposed || _topHwnd.IsNull) return false;
        _currentAlpha = alpha;
        return OverlayHostInterop.SetAlpha(TopHwnd, alpha);
    }

    public bool SetClickThrough(bool enabled)
    {
        if (_disposed || _topHwnd.IsNull) return false;
        _clickThrough = enabled;
        _chromeHeight = ComputeScaledChromeHeightPx();
        RelayoutChildren();
        return OverlayHostInterop.SetClickThrough(TopHwnd, enabled, _currentAlpha);
    }

    private int ComputeScaledChromeHeightPx()
    {
        if (_clickThrough || _topHwnd.IsNull) return 0;
        uint dpi = TargetWindowInspector.GetWindowDpi(TopHwnd);
        return LayoutMath.ScaleDipToPhysicalPx(DefaultChromeHeight, dpi);
    }

    public void SetVisible(bool visible)
    {
        if (_disposed || _topHwnd.IsNull) return;
        PInvoke.ShowWindow(_topHwnd, visible ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);
        if (visible)
        {
            OverlayHostInterop.AssertTopmostNoActivate(TopHwnd);
        }
    }

    public (bool Succeeded, int Win32Error) SetExcludeFromCapture(bool exclude)
    {
        if (_disposed || _topHwnd.IsNull) return (false, 0);
        return OverlayHostInterop.TrySetExcludeFromCapture(TopHwnd, exclude);
    }

    public PixelRect? GetWindowBounds()
    {
        if (_disposed || _topHwnd.IsNull) return null;
        return TargetWindowInspector.TryGetWindowRect(TopHwnd);
    }

    public PixelRect? GetStageScreenRect()
    {
        if (_disposed || _stageHwnd.IsNull) return null;
        return TargetWindowInspector.TryGetWindowRect(StageHwnd);
    }

    public void SetBounds(PixelRect bounds)
    {
        if (_disposed || _topHwnd.IsNull) return;
        int w = Math.Max(160, bounds.Width);
        int h = Math.Max(90, bounds.Height);
        _suppressDpiSuggestedResize = true;
        try
        {
            PInvoke.SetWindowPos(
                _topHwnd,
                default,
                bounds.Left,
                bounds.Top,
                w,
                h,
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        }
        finally
        {
            _suppressDpiSuggestedResize = false;
        }
        _chromeHeight = ComputeScaledChromeHeightPx();
        RelayoutChildren();
    }

    public void BeginDragMove()
    {
        if (_disposed || _clickThrough || _topHwnd.IsNull) return;
        PInvoke.ReleaseCapture();
        PInvoke.SendMessage(_topHwnd, PInvoke.WM_NCLBUTTONDOWN, (nuint)HTCAPTION, 0);
    }

    private void OnExitSizeMove()
    {
        if (_disposed || _topHwnd.IsNull) return;
        var bounds = GetWindowBounds();
        if (!bounds.HasValue) return;

        var workArea = TargetWindowInspector.TryGetMonitorWorkArea(TopHwnd);
        var finalBounds = workArea.HasValue
            ? LayoutMath.SnapToEdges(bounds.Value, workArea.Value, snapDistancePx: 16)
            : bounds.Value;

        if (finalBounds != bounds.Value)
        {
            SetBounds(finalBounds);
        }

        BoundsCommitted?.Invoke(finalBounds);
    }

    public void SetDisplaySurfaceMode(bool showDisguise)
    {
        if (_disposed || _topHwnd.IsNull) return;
        if (showDisguise)
        {
            EnsureDisguiseView();
        }
        _showingDisguise = showDisguise;
        RelayoutChildren();
    }

    private StealthTextView EnsureDisguiseView()
    {
        if (_disguiseView is not null)
        {
            return _disguiseView;
        }

        _disguiseView = new StealthTextView();
        int chromeH = Math.Min(_chromeHeight, _totalHeight);
        int stageH = Math.Max(1, _totalHeight - chromeH);
        var wpfParams = new HwndSourceParameters("GhostGalDisguise")
        {
            ParentWindow = TopHwnd,
            WindowStyle = (int)WINDOW_STYLE.WS_CHILD,
            PositionX = 0,
            PositionY = chromeH,
            Width = _totalWidth,
            Height = stageH,
        };
        _disguiseSource = new HwndSource(wpfParams) { RootVisual = _disguiseView };
        PInvoke.ShowWindow(new HWND(_disguiseSource.Handle), _showingDisguise ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);
        return _disguiseView;
    }

    private void RelayoutChildren()
    {
        if (_disposed || _topHwnd.IsNull) return;
        if (PInvoke.GetClientRect(_topHwnd, out RECT rc))
        {
            _totalWidth = Math.Max(1, rc.right - rc.left);
            _totalHeight = Math.Max(1, rc.bottom - rc.top);
        }

        int chromeH = Math.Min(_chromeHeight, _totalHeight);
        int stageH = Math.Max(1, _totalHeight - chromeH);

        if (_chromeSource is not null)
        {
            var chromeHwnd = new HWND(_chromeSource.Handle);
            PInvoke.ShowWindow(chromeHwnd, chromeH > 0 ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);
            if (chromeH > 0)
            {
                PInvoke.MoveWindow(chromeHwnd, 0, 0, _totalWidth, chromeH, true);
            }
        }

        if (_disguiseSource is not null)
        {
            var disguiseHwnd = new HWND(_disguiseSource.Handle);
            PInvoke.ShowWindow(disguiseHwnd, _showingDisguise ? SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE : SHOW_WINDOW_CMD.SW_HIDE);
            if (_showingDisguise)
            {
                PInvoke.MoveWindow(disguiseHwnd, 0, chromeH, _totalWidth, stageH, true);
            }
        }

        if (!_stageHwnd.IsNull)
        {
            PInvoke.ShowWindow(_stageHwnd, _showingDisguise ? SHOW_WINDOW_CMD.SW_HIDE : SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            if (!_showingDisguise)
            {
                PInvoke.MoveWindow(_stageHwnd, 0, chromeH, _totalWidth, stageH, true);
                Renderer?.Resize(_totalWidth, stageH);
            }
        }
    }

    private static LRESULT TopWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        nint key;
        unsafe { key = (nint)hwnd.Value; }

        if (TopInstances.TryGetValue(key, out var host))
        {
            switch (msg)
            {
                case PInvoke.WM_HOTKEY:
                    host.HotkeyPressed?.Invoke((int)wParam.Value);
                    return (LRESULT)0;

                case PInvoke.WM_SIZE:
                    host.RelayoutChildren();
                    return (LRESULT)0;

                case PInvoke.WM_DPICHANGED:
                    if (!host._suppressDpiSuggestedResize)
                    {
                        PixelRect targetRect;
                        unsafe
                        {
                            var suggested = *(RECT*)lParam.Value;
                            targetRect = new PixelRect(suggested.left, suggested.top, suggested.right, suggested.bottom);
                        }

                        var monitorInfo = MonitorEnumerator.TryGetMonitorForWindow(host.TopHwnd);
                        if (monitorInfo is not null)
                        {
                            targetRect = LayoutMath.ClampToWorkArea(targetRect, monitorInfo.WorkArea);
                        }

                        PInvoke.SetWindowPos(
                            hwnd, default,
                            targetRect.Left, targetRect.Top,
                            Math.Max(160, targetRect.Width),
                            Math.Max(90, targetRect.Height),
                            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
                    }
                    host._chromeHeight = host.ComputeScaledChromeHeightPx();
                    host.RelayoutChildren();
                    return (LRESULT)0;

                case PInvoke.WM_NCHITTEST:
                    if (host._clickThrough) return (LRESULT)HTTRANSPARENT;
                    return (LRESULT)host.HitTestBorder(lParam);

                case PInvoke.WM_EXITSIZEMOVE:
                    host.OnExitSizeMove();
                    return (LRESULT)0;

                case PInvoke.WM_CLOSE:
                    host.CloseRequested?.Invoke();
                    return (LRESULT)0;
            }
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private static LRESULT StageWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        nint key;
        unsafe { key = (nint)hwnd.Value; }

        if (StageInstances.TryGetValue(key, out var host))
        {
            switch (msg)
            {
                case PInvoke.WM_NCHITTEST:
                    return host._clickThrough ? (LRESULT)HTTRANSPARENT : (LRESULT)HTCLIENT;

                case PInvoke.WM_LBUTTONDOWN:
                    if (!host._clickThrough)
                    {
                        int lp = (int)lParam.Value;
                        int x = (short)(lp & 0xFFFF);
                        int y = (short)((lp >> 16) & 0xFFFF);
                        host.StageLeftClicked?.Invoke(new PixelPoint(x, y));
                    }
                    return (LRESULT)0;

                case PInvoke.WM_MOUSEWHEEL:
                    if (!host._clickThrough)
                    {
                        int delta = (short)(((long)wParam.Value >> 16) & 0xFFFF);
                        int lp = (int)lParam.Value;
                        int sx = (short)(lp & 0xFFFF);
                        int sy = (short)((lp >> 16) & 0xFFFF);
                        if (PInvoke.GetWindowRect(hwnd, out RECT rc))
                        {
                            host.StageMouseWheeled?.Invoke(new PixelPoint(sx - rc.left, sy - rc.top), delta);
                        }
                    }
                    return (LRESULT)0;
            }
        }

        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    private int HitTestBorder(LPARAM lParam)
    {
        if (!PInvoke.GetWindowRect(_topHwnd, out RECT rc)) return HTCLIENT;
        int lp = (int)lParam.Value;
        int sx = (short)(lp & 0xFFFF);
        int sy = (short)((lp >> 16) & 0xFFFF);

        int borderPx = LayoutMath.ScaleDipToPhysicalPx(ResizeBorderPx, TargetWindowInspector.GetWindowDpi(TopHwnd));
        bool left = sx >= rc.left && sx < rc.left + borderPx;
        bool right = sx <= rc.right && sx > rc.right - borderPx;
        bool top = sy >= rc.top && sy < rc.top + borderPx;
        bool bottom = sy <= rc.bottom && sy > rc.bottom - borderPx;

        if (top && left) return HTTOPLEFT;
        if (top && right) return HTTOPRIGHT;
        if (bottom && left) return HTBOTTOMLEFT;
        if (bottom && right) return HTBOTTOMRIGHT;
        if (left) return HTLEFT;
        if (right) return HTRIGHT;
        if (top) return HTTOP;
        if (bottom) return HTBOTTOM;
        return HTCLIENT;
    }

    private static void EnsureWindowClassesRegistered()
    {
        lock (ClassRegLock)
        {
            if (_classesRegistered) return;
            _topWndProc = TopWndProc;
            _stageWndProc = StageWndProc;

            var hInst = PInvoke.GetModuleHandle((PCWSTR)null);
            unsafe
            {
                fixed (char* pTop = TopClassName)
                {
                    var wcTop = new WNDCLASSEXW
                    {
                        cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                        style = 0, // Strictly NO CS_OWNDC / CS_CLASSDC so WS_EX_LAYERED always succeeds!
                        lpfnWndProc = _topWndProc,
                        hInstance = hInst,
                        lpszClassName = pTop,
                    };
                    if (PInvoke.RegisterClassEx(in wcTop) == 0 && Marshal.GetLastWin32Error() != 1410)
                    {
                        throw new InvalidOperationException($"RegisterClassEx top failed: {Marshal.GetLastWin32Error()}");
                    }
                }

                fixed (char* pStage = StageClassName)
                {
                    var wcStage = new WNDCLASSEXW
                    {
                        cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                        style = 0,
                        lpfnWndProc = _stageWndProc,
                        hInstance = hInst,
                        lpszClassName = pStage,
                    };
                    if (PInvoke.RegisterClassEx(in wcStage) == 0 && Marshal.GetLastWin32Error() != 1410)
                    {
                        throw new InvalidOperationException($"RegisterClassEx stage failed: {Marshal.GetLastWin32Error()}");
                    }
                }
            }

            _classesRegistered = true;
        }
    }

    private void OnThemeChanged(ResolvedTheme _)
    {
        if (_disposed) return;
        ApplyDwmThemeAppearance();
        var disp = Chrome?.Dispatcher;
        if (disp is not null && !disp.HasShutdownStarted)
        {
            disp.BeginInvoke(() =>
            {
                if (!_disposed)
                {
                    Chrome?.ApplyTheme();
                    _disguiseView?.ApplyTheme();
                }
            });
        }
    }

    private void ApplyDwmThemeAppearance()
    {
        if (_disposed || _topHwnd.IsNull) return;
        bool isDark = ThemeManager.Instance.CurrentResolvedTheme == ResolvedTheme.Dark;
        SystemThemeInterop.TryApplyDwmWindowAppearance(TopHwnd, isDark, enableMicaBackdrop: false, smallRoundedCorners: true);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeManager.Instance.ThemeChanged -= OnThemeChanged;

        Renderer?.Dispose();
        _disguiseSource?.Dispose();
        _disguiseSource = null;
        _disguiseView = null;
        _chromeSource?.Dispose();
        _chromeSource = null;

        if (!_stageHwnd.IsNull)
        {
            unsafe { StageInstances.TryRemove((nint)_stageHwnd.Value, out _); }
            PInvoke.DestroyWindow(_stageHwnd);
            _stageHwnd = default;
        }

        if (!_topHwnd.IsNull)
        {
            unsafe { TopInstances.TryRemove((nint)_topHwnd.Value, out _); }
            PInvoke.DestroyWindow(_topHwnd);
            _topHwnd = default;
        }
    }
}
