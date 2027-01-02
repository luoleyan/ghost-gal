using System.Numerics;
using System.Runtime.InteropServices;
using GhostGal.Core.Geometry;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.DirectComposition;

namespace GhostGal.Capture;

public enum D3D11RenderBackend
{
    DirectComposition,
    FlipDiscard,
}

/// <summary>
/// GPU-only zero-readback Direct3D 11 projection renderer for GhostGal M1.
/// Architectural invariant: ZERO ResourceUsage.Staging textures, ZERO CopyResource, ZERO Map calls.
/// </summary>
public sealed class D3D11ProjectionRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CropParamsCBuffer
    {
        public Vector4 CropRect;
        public Vector4 QuadRect;
        public Vector4 FilterParams;
        public Vector4 SourceMetrics;
    }

    private readonly object _renderLock = new();
    private readonly nint _stageHwnd;

    private ID3D11Device _device;
    private ID3D11DeviceContext _context;
    private IDXGISwapChain1 _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11VertexShader _vs;
    private ID3D11PixelShader _ps;
    private ID3D11SamplerState _sampler;
    private ID3D11Buffer _cbuffer;
    private IDCompositionDevice? _dcompDevice;
    private IDCompositionTarget? _dcompTarget;
    private IDCompositionVisual? _dcompVisual;

    private int _width;
    private int _height;
    private PixelSize _lastSourceSize = new(1, 1);
    private NormalizedRect? _activeCrop;
    private float _desaturationAmount;
    private float _dimmingAmount;
    private float _privacyBlurAmount;
    private long _presentCount;
    private long _presentErrorCount;
    private bool _disposed;

    public D3D11RenderBackend ActiveBackend { get; private set; }
    public ID3D11Device Device => _device;
    public long PresentCount => Volatile.Read(ref _presentCount);
    public long PresentErrorCount => Volatile.Read(ref _presentErrorCount);
    public PixelSize LastSourceSize { get { lock (_renderLock) return _lastSourceSize; } }
    public float DesaturationAmount { get { lock (_renderLock) return _desaturationAmount; } }
    public float DimmingAmount { get { lock (_renderLock) return _dimmingAmount; } }
    public float PrivacyBlurAmount { get { lock (_renderLock) return _privacyBlurAmount; } }

    private D3D11ProjectionRenderer(
        nint stageHwnd,
        int width,
        int height,
        D3D11RenderBackend preferredBackend)
    {
        _stageHwnd = stageHwnd;
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);

        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? device,
            out ID3D11DeviceContext? context);

        if (hr.Failure || device is null || context is null)
        {
            throw new InvalidOperationException($"D3D11CreateDevice failed: 0x{hr.Code:X8}");
        }

        _device = device;
        _context = context;

        try
        {
            _swapChain = CreateSwapChain(preferredBackend);
            RecreateRtvLocked();

            const string shaderName = "CropBlit.hlsl";
            string hlsl = LoadCropBlitShaderSource();

            var vsHr = Compiler.Compile(hlsl, "VSMain", shaderName, "vs_5_0", out var vsBlob, out var vsErr);
            using (vsErr)
            using (vsBlob)
            {
                if (vsHr.Failure || vsBlob is null)
                {
                    throw new InvalidOperationException($"Vertex shader compile failed: {vsErr?.AsString() ?? vsHr.Code.ToString("X8")}");
                }
                _vs = _device.CreateVertexShader(vsBlob.AsBytes());
            }

            var psHr = Compiler.Compile(hlsl, "PSMain", shaderName, "ps_5_0", out var psBlob, out var psErr);
            using (psErr)
            using (psBlob)
            {
                if (psHr.Failure || psBlob is null)
                {
                    throw new InvalidOperationException($"Pixel shader compile failed: {psErr?.AsString() ?? psHr.Code.ToString("X8")}");
                }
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
        catch
        {
            Dispose();
            throw;
        }
    }

    public static D3D11ProjectionRenderer Create(
        nint stageHwnd,
        int width,
        int height,
        D3D11RenderBackend preferredBackend = D3D11RenderBackend.DirectComposition) =>
        new(stageHwnd, width, height, preferredBackend);

    public void SetCropRect(NormalizedRect? crop)
    {
        lock (_renderLock)
        {
            _activeCrop = crop;
        }
    }

    public void SetDesaturation(float amount)
    {
        lock (_renderLock)
        {
            _desaturationAmount = float.IsFinite(amount) ? Math.Clamp(amount, 0.0f, 1.0f) : 0.0f;
        }
    }

    public void SetDimming(float amount)
    {
        lock (_renderLock)
        {
            _dimmingAmount = float.IsFinite(amount) ? Math.Clamp(amount, 0.0f, 0.75f) : 0.0f;
        }
    }

    public void SetPrivacyBlur(float amount)
    {
        lock (_renderLock)
        {
            _privacyBlurAmount = float.IsFinite(amount) ? Math.Clamp(amount, 0.0f, 1.0f) : 0.0f;
        }
    }

    public void ExecuteUnderDeviceLock(Action<ID3D11DeviceContext> action)
    {
        lock (_renderLock)
        {
            if (_disposed) return;
            action(_context);
        }
    }

    public void Resize(int width, int height)
    {
        int w = Math.Max(1, width);
        int h = Math.Max(1, height);
        lock (_renderLock)
        {
            if (_disposed || (w == _width && h == _height)) return;
            _width = w;
            _height = h;
            _context.OMSetRenderTargets((ID3D11RenderTargetView)null!);
            _rtv?.Dispose();
            _rtv = null;
            _swapChain.ResizeBuffers(2, (uint)_width, (uint)_height, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
            RecreateRtvLocked();
        }
    }

    public void RenderTexture(ID3D11Texture2D sourceTexture)
    {
        lock (_renderLock)
        {
            if (_disposed || _rtv is null) return;
            try
            {
                var texDesc = sourceTexture.Description;
                _lastSourceSize = new PixelSize((int)texDesc.Width, (int)texDesc.Height);
                var crop = _activeCrop ?? NormalizedRect.Full;
                var (scaleX, scaleY, offsetX, offsetY) = CoordinateMapper.ComputeAspectFitNormalized(
                    new PixelSize(_width, _height), _lastSourceSize, crop);

                float invW = 1.0f / Math.Max(1, _lastSourceSize.Width);
                float invH = 1.0f / Math.Max(1, _lastSourceSize.Height);
                float texelScale = Math.Max(invW, invH);
                var cb = new CropParamsCBuffer
                {
                    CropRect = new Vector4((float)crop.X, (float)crop.Y, (float)crop.Width, (float)crop.Height),
                    QuadRect = new Vector4(offsetX, offsetY, scaleX, scaleY),
                    FilterParams = new Vector4(_desaturationAmount, _dimmingAmount, _privacyBlurAmount, texelScale),
                    SourceMetrics = new Vector4(invW, invH, 0.0f, 0.0f),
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
                if (hr.Failure) Interlocked.Increment(ref _presentErrorCount);
                else Interlocked.Increment(ref _presentCount);
            }
            catch
            {
                Interlocked.Increment(ref _presentErrorCount);
            }
        }
    }

    private IDXGISwapChain1 CreateSwapChain(D3D11RenderBackend preferredBackend)
    {
        using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var factory = adapter.GetParent<IDXGIFactory2>();

        if (preferredBackend == D3D11RenderBackend.DirectComposition)
        {
            try
            {
                var dcompDesc = BuildSwapChainDesc(AlphaMode.Premultiplied);
                var sc = factory.CreateSwapChainForComposition(_device, dcompDesc);
                try
                {
                    BindDirectComposition(dxgiDevice.NativePointer, sc.NativePointer);
                    ActiveBackend = D3D11RenderBackend.DirectComposition;
                    return sc;
                }
                catch
                {
                    sc.Dispose();
                    ReleaseDCompResourcesLocked();
                    throw;
                }
            }
            catch
            {
                // Graceful fallback to FlipDiscard when DirectComposition is unavailable.
            }
        }

        ActiveBackend = D3D11RenderBackend.FlipDiscard;
        return factory.CreateSwapChainForHwnd(_device, _stageHwnd, BuildSwapChainDesc(AlphaMode.Ignore));
    }

    private SwapChainDescription1 BuildSwapChainDesc(AlphaMode alphaMode) => new()
    {
        Width = (uint)_width,
        Height = (uint)_height,
        Format = Format.B8G8R8A8_UNorm,
        Stereo = false,
        SampleDescription = new SampleDescription(1, 0),
        BufferUsage = Usage.RenderTargetOutput,
        BufferCount = 2,
        Scaling = Scaling.Stretch,
        SwapEffect = SwapEffect.FlipDiscard,
        AlphaMode = alphaMode,
    };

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
                _dcompDevice.CreateTargetForHwnd(new HWND(_stageHwnd), true, out _dcompTarget);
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

    private void RecreateRtvLocked()
    {
        using var backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(backBuffer);
    }

    private void ReleaseDCompResourcesLocked()
    {
        if (_dcompVisual is not null && Marshal.IsComObject(_dcompVisual)) Marshal.ReleaseComObject(_dcompVisual);
        if (_dcompTarget is not null && Marshal.IsComObject(_dcompTarget)) Marshal.ReleaseComObject(_dcompTarget);
        if (_dcompDevice is not null && Marshal.IsComObject(_dcompDevice)) Marshal.ReleaseComObject(_dcompDevice);
        _dcompVisual = null;
        _dcompTarget = null;
        _dcompDevice = null;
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
            ReleaseDCompResourcesLocked();
            _context?.Dispose();
            _device?.Dispose();
        }
    }

    private static string LoadCropBlitShaderSource()
    {
        const string resourceName = "GhostGal.Capture.Shaders.CropBlit.hlsl";
        using var stream = typeof(D3D11ProjectionRenderer).Assembly.GetManifestResourceStream(resourceName);
        if (stream is not null)
        {
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }

        string fallbackPath = Path.Combine(AppContext.BaseDirectory, "Shaders", "CropBlit.hlsl");
        if (File.Exists(fallbackPath))
        {
            return File.ReadAllText(fallbackPath);
        }

        throw new FileNotFoundException($"Embedded shader '{resourceName}' was not found.", fallbackPath);
    }
}
