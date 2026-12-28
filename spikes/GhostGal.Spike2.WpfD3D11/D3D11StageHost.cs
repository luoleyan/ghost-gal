using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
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
/// WPF HwndHost rendering WGC ID3D11Texture2D frames strictly on the GPU via IDXGISwapChain1
/// (FlipDiscard or DirectComposition mode) and CropBlit.hlsl.
/// Architectural zero-readback invariant: ZERO staging textures, ZERO CopyResource, ZERO Map calls.
/// </summary>
public sealed class D3D11StageHost : HwndHost
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CropParamsCBuffer
    {
        public Vector4 CropRect;
        public Vector4 QuadRect;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly D3D11ReadbackTracker _readbackTracker;
    private readonly bool _useDirectComposition;
    private readonly object _renderLock = new();

    private HWND _childHwnd;
    private IDXGISwapChain1? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11SamplerState? _sampler;
    private ID3D11Buffer? _cbuffer;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;

    private int _width = 640;
    private int _height = 360;
    private NormalizedRect? _activeCrop;
    private long _presentCount;
    private long _presentErrorCount;
    private bool _disposed;

    public long StagingReadbackCount => _readbackTracker.StagingReadbackCount;
    public long PresentCount => Volatile.Read(ref _presentCount);
    public long PresentErrorCount => Volatile.Read(ref _presentErrorCount);
    public string RenderModeName => _useDirectComposition ? "DirectComposition" : "FlipDiscard";
    public long ChildHwndValue
    {
        get { unsafe { return (long)(nint)_childHwnd.Value; } }
    }

    public D3D11StageHost(
        ID3D11Device device,
        ID3D11DeviceContext context,
        D3D11ReadbackTracker readbackTracker,
        bool useDirectComposition)
    {
        _device = device;
        _context = context;
        _readbackTracker = readbackTracker;
        _useDirectComposition = useDirectComposition;
    }

    public void SetCropRect(NormalizedRect? crop)
    {
        lock (_renderLock)
        {
            _activeCrop = crop;
        }
    }

    public void SetClickThrough(bool enabled)
    {
        if (_childHwnd.IsNull)
        {
            return;
        }

        long cur = PInvoke.GetWindowLongPtr(_childHwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        long next = enabled
            ? (cur | (long)WINDOW_EX_STYLE.WS_EX_TRANSPARENT)
            : (cur & ~(long)WINDOW_EX_STYLE.WS_EX_TRANSPARENT);
        if (next != cur)
        {
            PInvoke.SetWindowLongPtr(_childHwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, (nint)next);
            PInvoke.SetWindowPos(
                _childHwnd,
                default,
                0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE |
                SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE |
                SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
        }
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        unsafe
        {
            _childHwnd = PInvoke.CreateWindowEx(
                0,
                "STATIC",
                string.Empty,
                WINDOW_STYLE.WS_CHILD | WINDOW_STYLE.WS_VISIBLE,
                0, 0,
                Math.Max(1, _width),
                Math.Max(1, _height),
                new HWND(hwndParent.Handle),
                default,
                default,
                null);
        }

        InitializeSwapChainAndPipeline();
        unsafe
        {
            return new HandleRef(this, (nint)_childHwnd.Value);
        }
    }

    protected override void OnWindowPositionChanged(System.Windows.Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        int newW = Math.Max(1, (int)Math.Round(rcBoundingBox.Width));
        int newH = Math.Max(1, (int)Math.Round(rcBoundingBox.Height));
        lock (_renderLock)
        {
            if (_disposed || _swapChain is null || (newW == _width && newH == _height))
            {
                return;
            }

            _width = newW;
            _height = newH;
            ResizeSwapChainLocked(_width, _height);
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
                    new PixelSize(_width, _height),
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
                _context.RSSetViewport(0, 0, _width, _height);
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
            Width = (uint)Math.Max(1, _width),
            Height = (uint)Math.Max(1, _height),
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = _useDirectComposition ? Scaling.Stretch : Scaling.Stretch,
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
                _swapChain = factory.CreateSwapChainForHwnd(_device, (nint)_childHwnd.Value, scDesc);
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
                _dcompDevice.CreateTargetForHwnd(_childHwnd, true, out _dcompTarget);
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

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        lock (_renderLock)
        {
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

        if (!_childHwnd.IsNull)
        {
            PInvoke.DestroyWindow(_childHwnd);
            _childHwnd = default;
        }
    }
}
