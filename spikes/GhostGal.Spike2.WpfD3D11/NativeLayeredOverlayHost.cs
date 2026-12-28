using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using GhostGal.SpikeCommon.Geometry;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.DirectComposition;
using Windows.Win32.UI.WindowsAndMessaging;

namespace GhostGal.Spike2.WpfD3D11;

/// <summary>
/// Plain Win32 top-level WS_EX_LAYERED container HWND (no CS_OWNDC, no WPF AllowsTransparency)
/// hosting two non-overlapping child windows:
///   1) Child WPF HwndSource (36px collapsible chrome bar / future StealthTextView)
///   2) Child D3D11 SwapChain HWND (FlipDiscard or DirectComposition, 0 GPU->CPU readbacks)
/// Mirrors ghost-tv's proven native layered top-level + dual-child architecture.
/// </summary>
public sealed class NativeLayeredOverlayHost : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CropParamsCBuffer
    {
        public Vector4 CropRect;
        public Vector4 QuadRect;
    }

    private static readonly string ClassName = "GhostGalSpike2LayeredHost_" + Guid.NewGuid().ToString("N")[..8];
    private static WNDPROC? _wndProcDelegate;
    private static bool _classRegistered;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly D3D11ReadbackTracker _readbackTracker;
    private readonly bool _useDirectComposition;
    private readonly object _renderLock = new();

    private HWND _topHwnd;
    private HWND _stageHwnd;
    private HwndSource? _chromeWpfSource;
    private TextBlock? _statusText;

    private IDXGISwapChain1? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11SamplerState? _sampler;
    private ID3D11Buffer? _cbuffer;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;

    private int _totalW;
    private int _totalH;
    private int _chromeH = 36;
    private int _stageW;
    private int _stageH;
    private NormalizedRect? _activeCrop;
    private long _presentCount;
    private long _presentErrorCount;
    private bool _disposed;

    public nint TopHwnd { get { unsafe { return (nint)_topHwnd.Value; } } }
    public long StageHwndValue { get { unsafe { return (long)(nint)_stageHwnd.Value; } } }
    public long StagingReadbackCount => _readbackTracker.StagingReadbackCount;
    public long PresentCount => Volatile.Read(ref _presentCount);
    public long PresentErrorCount => Volatile.Read(ref _presentErrorCount);
    public string RenderModeName => _useDirectComposition ? "NativeWin32+WpfChild+DirectComposition" : "NativeWin32+WpfChild+FlipDiscard";

    public NativeLayeredOverlayHost(
        ID3D11Device device,
        ID3D11DeviceContext context,
        D3D11ReadbackTracker readbackTracker,
        bool useDirectComposition,
        int x,
        int y,
        int width,
        int height)
    {
        _device = device;
        _context = context;
        _readbackTracker = readbackTracker;
        _useDirectComposition = useDirectComposition;
        _totalW = width;
        _totalH = height;
        _stageW = width;
        _stageH = Math.Max(1, height - _chromeH);

        EnsureWindowClassRegistered();

        unsafe
        {
            _topHwnd = PInvoke.CreateWindowEx(
                WINDOW_EX_STYLE.WS_EX_LAYERED | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW,
                ClassName,
                "GhostGal Spike 2 Native Layered Host",
                WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_VISIBLE | WINDOW_STYLE.WS_CLIPCHILDREN,
                x, y, width, height,
                default, default, default, null);

            if (_topHwnd.IsNull)
            {
                throw new InvalidOperationException($"CreateWindowEx top-level failed: Win32 err {Marshal.GetLastWin32Error()}");
            }

            PInvoke.SetLayeredWindowAttributes(_topHwnd, default, 235, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);

            // Child 1: WPF HwndSource for 36px chrome bar (native WPF controls, no AllowsTransparency!).
            var wpfParams = new HwndSourceParameters("GhostGalChrome")
            {
                ParentWindow = (nint)_topHwnd.Value,
                WindowStyle = (int)(WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE),
                PositionX = 0,
                PositionY = 0,
                Width = width,
                Height = _chromeH,
            };
            _chromeWpfSource = new HwndSource(wpfParams);
            _statusText = new TextBlock
            {
                Text = $"Spike 2 ({RenderModeName})",
                Foreground = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _chromeWpfSource.RootVisual = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(30, 37, 52)),
                Padding = new Thickness(8, 4, 8, 4),
                Child = _statusText,
            };

            // Child 2: D3D11 SwapChain stage window below chrome.
            _stageHwnd = PInvoke.CreateWindowEx(
                0,
                "STATIC",
                string.Empty,
                WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE,
                0, _chromeH, _stageW, _stageH,
                _topHwnd, default, default, null);
        }

        InitializeSwapChainAndPipeline();
    }

    public void SetStatus(string text)
    {
        if (_statusText is not null)
        {
            _statusText.Text = text;
        }
    }

    public void SetChromeCollapsed(bool collapsed)
    {
        _chromeH = collapsed ? 0 : 36;
        _stageW = _totalW;
        _stageH = Math.Max(1, _totalH - _chromeH);

        if (_chromeWpfSource is not null)
        {
            PInvoke.MoveWindow(new HWND(_chromeWpfSource.Handle), 0, 0, _totalW, _chromeH, true);
        }

        PInvoke.MoveWindow(_stageHwnd, 0, _chromeH, _stageW, _stageH, true);
        lock (_renderLock)
        {
            if (!_disposed && _swapChain is not null)
            {
                ResizeSwapChainLocked(_stageW, _stageH);
            }
        }
    }

    public void SetCropRect(NormalizedRect? crop)
    {
        lock (_renderLock)
        {
            _activeCrop = crop;
        }
    }

    public void RenderTexture(ID3D11Texture2D sourceTexture)
    {
        lock (_renderLock)
        {
            if (_disposed || _swapChain is null || _rtv is null || _vs is null || _ps is null || _cbuffer is null || _sampler is null)
            {
                return;
            }

            try
            {
                var texDesc = sourceTexture.Description;
                var crop = _activeCrop ?? NormalizedRect.Full;
                var (scaleX, scaleY, offsetX, offsetY) = CoordinateMapper.ComputeAspectFitNormalized(
                    new PixelSize(_stageW, _stageH),
                    new PixelSize((int)texDesc.Width, (int)texDesc.Height),
                    crop);

                var cb = new CropParamsCBuffer
                {
                    CropRect = new Vector4((float)crop.X, (float)crop.Y, (float)crop.Width, (float)crop.Height),
                    QuadRect = new Vector4(offsetX, offsetY, scaleX, scaleY),
                };
                _context.UpdateSubresource(in cb, _cbuffer);

                using var srv = _device.CreateShaderResourceView(sourceTexture);

                _context.OMSetRenderTargets(_rtv);
                _context.RSSetViewport(0, 0, _stageW, _stageH);
                _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _context.VSSetShader(_vs);
                _context.PSSetShader(_ps);
                _context.PSSetConstantBuffer(0, _cbuffer);
                _context.PSSetSampler(0, _sampler);
                _context.PSSetShaderResource(0, srv);
                _context.Draw(3, 0);
                _context.PSSetShaderResource(0, null!);

                var hr = _swapChain.Present(0, PresentFlags.None);
                if (hr.Failure)
                {
                    Interlocked.Increment(ref _presentErrorCount);
                }
                else
                {
                    Interlocked.Increment(ref _presentCount);
                }
            }
            catch
            {
                Interlocked.Increment(ref _presentErrorCount);
            }
        }
    }

    private void InitializeSwapChainAndPipeline()
    {
        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        var scDesc = new SwapChainDescription1
        {
            Width = (uint)Math.Max(1, _stageW),
            Height = (uint)Math.Max(1, _stageH),
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipDiscard,
            AlphaMode = _useDirectComposition ? AlphaMode.Premultiplied : AlphaMode.Ignore,
        };

        if (_useDirectComposition)
        {
            _swapChain = factory.CreateSwapChainForComposition(_device, scDesc);
            BindDirectComposition(dxgiDevice.NativePointer, _swapChain.NativePointer);
        }
        else
        {
            unsafe
            {
                _swapChain = factory.CreateSwapChainForHwnd(_device, (nint)_stageHwnd.Value, scDesc);
            }
        }

        RecreateRtvLocked();

        string shaderPath = Path.Combine(AppContext.BaseDirectory, "Shaders", "CropBlit.hlsl");
        string hlsl = File.ReadAllText(shaderPath);

        Compiler.Compile(hlsl, "VSMain", shaderPath, "vs_5_0", out var vsBlob, out _);
        Compiler.Compile(hlsl, "PSMain", shaderPath, "ps_5_0", out var psBlob, out _);
        using (vsBlob)
        using (psBlob)
        {
            _vs = _device.CreateVertexShader(vsBlob.AsBytes());
            _ps = _device.CreatePixelShader(psBlob.AsBytes());
        }

        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
        });

        _cbuffer = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<CropParamsCBuffer>(),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ConstantBuffer,
        });
    }

    private void BindDirectComposition(nint dxgiDevicePtr, nint swapChainPtr)
    {
        unsafe
        {
            object? dxgiRaw = null;
            object? scUnk = null;
            try
            {
                dxgiRaw = Marshal.GetObjectForIUnknown(dxgiDevicePtr);
                var dxgiObj = (Windows.Win32.Graphics.Dxgi.IDXGIDevice)dxgiRaw;
                Guid iidDComp = typeof(IDCompositionDevice).GUID;
                PInvoke.DCompositionCreateDevice(dxgiObj, &iidDComp, out object dcompObj).ThrowOnFailure();
                _dcompDevice = (IDCompositionDevice)dcompObj;
                _dcompDevice.CreateTargetForHwnd(_stageHwnd, true, out _dcompTarget);
                _dcompDevice.CreateVisual(out _dcompVisual);

                scUnk = Marshal.GetObjectForIUnknown(swapChainPtr);
                _dcompVisual.SetContent(scUnk);
                _dcompTarget.SetRoot(_dcompVisual);
                _dcompDevice.Commit();
            }
            finally
            {
                if (scUnk is not null && Marshal.IsComObject(scUnk)) Marshal.ReleaseComObject(scUnk);
                if (dxgiRaw is not null && Marshal.IsComObject(dxgiRaw)) Marshal.ReleaseComObject(dxgiRaw);
            }
        }
    }

    private void ResizeSwapChainLocked(int width, int height)
    {
        _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
        _rtv?.Dispose();
        _rtv = null;
        _swapChain!.ResizeBuffers(2, (uint)width, (uint)height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        RecreateRtvLocked();
    }

    private void RecreateRtvLocked()
    {
        using var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(backBuffer);
    }

    private static void EnsureWindowClassRegistered()
    {
        if (_classRegistered) return;
        _wndProcDelegate = static (hwnd, msg, wParam, lParam) => PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

        unsafe
        {
            fixed (char* pClass = ClassName)
            {
                var wc = new WNDCLASSEXW
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                    style = 0, // Strictly NO CS_OWNDC / CS_CLASSDC so WS_EX_LAYERED always succeeds!
                    lpfnWndProc = _wndProcDelegate,
                    hInstance = PInvoke.GetModuleHandle((PCWSTR)null),
                    lpszClassName = pClass,
                };
                ushort atom = PInvoke.RegisterClassEx(in wc);
                if (atom == 0)
                {
                    throw new InvalidOperationException($"RegisterClassEx failed: Win32 err {Marshal.GetLastWin32Error()}");
                }
            }
        }
        _classRegistered = true;
    }

    public void Dispose()
    {
        lock (_renderLock)
        {
            if (_disposed) return;
            _disposed = true;
            _rtv?.Dispose();
            _cbuffer?.Dispose();
            _sampler?.Dispose();
            _ps?.Dispose();
            _vs?.Dispose();
            _swapChain?.Dispose();
            if (_dcompVisual is not null && Marshal.IsComObject(_dcompVisual)) Marshal.ReleaseComObject(_dcompVisual);
            if (_dcompTarget is not null && Marshal.IsComObject(_dcompTarget)) Marshal.ReleaseComObject(_dcompTarget);
            if (_dcompDevice is not null && Marshal.IsComObject(_dcompDevice)) Marshal.ReleaseComObject(_dcompDevice);
        }

        _chromeWpfSource?.Dispose();
        if (!_stageHwnd.IsNull) { PInvoke.DestroyWindow(_stageHwnd); _stageHwnd = default; }
        if (!_topHwnd.IsNull) { PInvoke.DestroyWindow(_topHwnd); _topHwnd = default; }
    }
}
