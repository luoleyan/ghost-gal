using System.Diagnostics;
using System.Runtime.InteropServices;
using GhostGal.SpikeCommon.Telemetry;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace GhostGal.SpikeCapture;

/// <summary>
/// Thread-safe WGC capture wrapper producing Vortice ID3D11Texture2D frames on the capture callback thread.
/// Lifecycle contract:
/// - _stateLock guards _item, _framePool, _session, _generation, _paused, and _disposed.
/// - Every FrameArrived invocation increments _activeCallbacks under _stateLock and disposes its
///   Direct3D11CaptureFrame and temporary ID3D11Texture2D wrapper before leaving the callback.
/// - Pause() marks _paused=true, increments _generation, disposes session/pool, and waits until
///   _activeCallbacks drops to 0 (confirming no callback can race with target SW_HIDE/SW_MINIMIZE).
/// - Callers MUST NOT retain the ID3D11Texture2D beyond the synchronous onFrameArrived callback.
/// </summary>
public sealed class WgcCaptureSession : IDisposable
{
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IidID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [ComImport]
    [System.Runtime.InteropServices.Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        nint CreateForWindow(nint window, ref Guid iid);
        nint CreateForMonitor(nint monitor, ref Guid iid);
    }

    [ComImport]
    [System.Runtime.InteropServices.Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDirect3DDxgiInterfaceAccess
    {
        nint GetInterface(ref Guid iid);
    }

    [DllImport("d3d11.dll", EntryPoint = "CreateDirect3D11DeviceFromDXGIDevice", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true, CallingConvention = CallingConvention.StdCall)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);

    private readonly object _stateLock = new();
    private readonly CallbackPauseBarrier _callbackBarrier = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private ID3D11Device? _d3dDevice;
    private IDirect3DDevice? _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _framePool;
    private GraphicsCaptureSession? _session;
    private Action<ID3D11Texture2D, long, SizeInt32>? _onFrameArrived;
    private TaskCompletionSource<long>? _firstFrameTcs;
    private SizeInt32 _lastSize;
    private long _targetHwnd;
    private long _generation;
    private int _callbacksAfterPause;
    private bool _paused;
    private bool _disposed;

    public event Action? TargetClosed;

    public int CallbacksObservedAfterPause => Volatile.Read(ref _callbacksAfterPause);
    public bool LastPauseTimedOut { get; private set; }
    public long CurrentClockMs => _clock.ElapsedMilliseconds;
    public WgcBorderlessProbeResult? LastBorderlessProbe { get; private set; }

    public WgcBorderlessProbeResult Start(
        long targetHwnd,
        ID3D11Device d3dDevice,
        Action<ID3D11Texture2D, long, SizeInt32> onFrameArrived)
    {
        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            DisposeCaptureObjectsLocked();

            _targetHwnd = targetHwnd;
            _d3dDevice = d3dDevice;
            _onFrameArrived = onFrameArrived;
            _paused = false;
            LastPauseTimedOut = false;
            _callbackBarrier.Resume();
            Volatile.Write(ref _callbacksAfterPause, 0);
            _generation++;

            _winrtDevice ??= CreateWinRtDevice(d3dDevice);
            _item = CreateItemForWindow(targetHwnd);
            _item.Closed += OnItemClosed;
            _lastSize = _item.Size;

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                numberOfBuffers: 2,
                _lastSize);
            _framePool.FrameArrived += OnFrameArrived;

            _session = _framePool.CreateCaptureSession(_item);
            TryDisableCursor(_session);
            LastBorderlessProbe = ProbeAndApplyBorderless(_session);

            _session.StartCapture();
            return LastBorderlessProbe;
        }
    }

    public bool Pause()
    {
        lock (_stateLock)
        {
            if (_disposed || _paused)
            {
                return true;
            }

            _paused = true;
            _generation++;
            _callbackBarrier.MarkPaused();
            Volatile.Write(ref _callbacksAfterPause, 0);
            DisposeCaptureObjectsLocked();
        }

        // Wait until any in-flight FrameArrived callback completes and releases its frame/texture.
        bool drained = _callbackBarrier.WaitUntilIdle(TimeSpan.FromSeconds(5));
        LastPauseTimedOut = !drained;
        return drained;
    }

    public async Task<(long? FirstFrameMs, bool TimedOut, WgcBorderlessProbeResult? BorderlessProbe)> ResumeAsync(TimeSpan timeout)
    {
        Task<long> firstFrameTask;
        WgcBorderlessProbeResult probe;
        long resumeStartMs;

        lock (_stateLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_d3dDevice is null || _onFrameArrived is null || _targetHwnd == 0)
            {
                throw new InvalidOperationException("Cannot resume a WgcCaptureSession that has not been started.");
            }

            DisposeCaptureObjectsLocked();
            _paused = false;
            LastPauseTimedOut = false;
            _callbackBarrier.Resume();
            Volatile.Write(ref _callbacksAfterPause, 0);
            _generation++;
            resumeStartMs = _clock.ElapsedMilliseconds;
            _firstFrameTcs = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            firstFrameTask = _firstFrameTcs.Task;

            _winrtDevice ??= CreateWinRtDevice(_d3dDevice);
            _item = CreateItemForWindow(_targetHwnd);
            _item.Closed += OnItemClosed;
            _lastSize = _item.Size;

            _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                _winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                numberOfBuffers: 2,
                _lastSize);
            _framePool.FrameArrived += OnFrameArrived;

            _session = _framePool.CreateCaptureSession(_item);
            TryDisableCursor(_session);
            probe = ProbeAndApplyBorderless(_session);
            LastBorderlessProbe = probe;
            _session.StartCapture();
        }

        Task completed = await Task.WhenAny(firstFrameTask, Task.Delay(timeout));
        if (completed == firstFrameTask && firstFrameTask.IsCompletedSuccessfully)
        {
            long arrivedMs = await firstFrameTask;
            return (Math.Max(0, arrivedMs - resumeStartMs), false, probe);
        }

        lock (_stateLock)
        {
            _firstFrameTcs?.TrySetCanceled();
            _firstFrameTcs = null;
        }
        return (null, true, probe);
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args)
    {
        TargetClosed?.Invoke();
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        long capturedGen;
        Action<ID3D11Texture2D, long, SizeInt32>? callback;
        TaskCompletionSource<long>? firstTcs;
        Direct3D11CaptureFrame? frame = null;

        lock (_stateLock)
        {
            if (_disposed || _paused || !ReferenceEquals(sender, _framePool))
            {
                if (_paused)
                {
                    Interlocked.Increment(ref _callbacksAfterPause);
                }
                return;
            }

            capturedGen = _generation;
            callback = _onFrameArrived;
            firstTcs = _firstFrameTcs;
            if (!_callbackBarrier.TryEnter())
            {
                if (_paused)
                {
                    Interlocked.Increment(ref _callbacksAfterPause);
                }
                return;
            }
        }

        try
        {
            frame = sender.TryGetNextFrame();
            if (frame is null)
            {
                return;
            }

            long nowMs = _clock.ElapsedMilliseconds;
            var contentSize = frame.ContentSize;

            bool needsRecreate = false;
            lock (_stateLock)
            {
                if (!_disposed && !_paused && capturedGen == _generation &&
                    (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height) &&
                    contentSize.Width > 0 && contentSize.Height > 0)
                {
                    _lastSize = contentSize;
                    needsRecreate = true;
                }
            }

            using var texture = ExtractTexture2D(frame.Surface);
            firstTcs?.TrySetResult(nowMs);
            callback?.Invoke(texture, nowMs, contentSize);

            if (needsRecreate)
            {
                lock (_stateLock)
                {
                    if (!_disposed && !_paused && capturedGen == _generation && _framePool is not null && _winrtDevice is not null)
                    {
                        _framePool.Recreate(
                            _winrtDevice,
                            DirectXPixelFormat.B8G8R8A8UIntNormalized,
                            numberOfBuffers: 2,
                            contentSize);
                    }
                }
            }
        }
        catch
        {
            // Swallow transient disposal race exceptions during teardown.
        }
        finally
        {
            frame?.Dispose();
            _callbackBarrier.Exit();
        }
    }

    private static WgcBorderlessProbeResult ProbeAndApplyBorderless(GraphicsCaptureSession session)
    {
        bool osSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
        bool apiAvailable = osSupported && ApiInformation.IsPropertyPresent(
            "Windows.Graphics.Capture.GraphicsCaptureSession",
            "IsBorderRequired");

        if (!apiAvailable || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
        {
            return new WgcBorderlessProbeResult(
                ApiAvailable: false,
                AccessStatus: "UnavailableOnOsBuild",
                PropertySetSucceeded: false,
                ReadbackIsBorderRequired: null,
                VisualBorderObservedAbsent: "NotExecuted (API unavailable on OS)",
                Notes: "IsBorderRequired requires Windows Build 20348 / UniversalApiContract v12.0+.");
        }

        string accessStatus;
        try
        {
            var status = GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            accessStatus = status.ToString();
        }
        catch (Exception ex)
        {
            accessStatus = $"Exception({ex.GetType().Name}: 0x{ex.HResult:X8})";
        }

        bool propSetOk = false;
        bool? readback = null;
        string notes = string.Empty;
        try
        {
            session.IsBorderRequired = false;
            readback = session.IsBorderRequired;
            propSetOk = readback == false;
            notes = "Property write+readback completed; per MS Docs, unpackaged or denied consent may still render yellow border despite property setter succeeding.";
        }
        catch (Exception ex)
        {
            propSetOk = false;
            notes = $"IsBorderRequired setter threw {ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
        }

        return new WgcBorderlessProbeResult(
            ApiAvailable: true,
            AccessStatus: accessStatus,
            PropertySetSucceeded: propSetOk,
            ReadbackIsBorderRequired: readback,
            VisualBorderObservedAbsent: "NotExecuted (requires human desktop visual observation)",
            Notes: notes);
    }

    private static void TryDisableCursor(GraphicsCaptureSession session)
    {
        try
        {
            if (ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
            {
                session.IsCursorCaptureEnabled = false;
            }
        }
        catch
        {
        }
    }

    private static IDirect3DDevice CreateWinRtDevice(ID3D11Device d3dDevice)
    {
        using var dxgiDevice = d3dDevice.QueryInterface<IDXGIDevice>();
        int hr = CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice.NativePointer, out nint inspectablePtr);
        Marshal.ThrowExceptionForHR(hr);
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr);
        }
        finally
        {
            Marshal.Release(inspectablePtr);
        }
    }

    private static GraphicsCaptureItem CreateItemForWindow(long hwnd)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        var interop = factory.AsInterface<IGraphicsCaptureItemInterop>();
        Guid itemGuid = IidGraphicsCaptureItem;
        nint itemPtr = interop.CreateForWindow((nint)hwnd, ref itemGuid);
        try
        {
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr);
        }
        finally
        {
            Marshal.Release(itemPtr);
        }
    }

    private static ID3D11Texture2D ExtractTexture2D(IDirect3DSurface surface)
    {
        var access = surface.As<IDirect3DDxgiInterfaceAccess>();
        Guid iid = IidID3D11Texture2D;
        nint texPtr = access.GetInterface(ref iid);
        return new ID3D11Texture2D(texPtr);
    }

    private void DisposeCaptureObjectsLocked()
    {
        if (_session is not null)
        {
            try { _session.Dispose(); } catch { }
            _session = null;
        }

        if (_framePool is not null)
        {
            _framePool.FrameArrived -= OnFrameArrived;
            try { _framePool.Dispose(); } catch { }
            _framePool = null;
        }

        if (_item is not null)
        {
            _item.Closed -= OnItemClosed;
            _item = null;
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _paused = true;
            _generation++;
            _callbackBarrier.MarkDisposed();
            DisposeCaptureObjectsLocked();
            _winrtDevice?.Dispose();
            _winrtDevice = null;
        }

        _callbackBarrier.WaitUntilIdle(TimeSpan.FromSeconds(5));
    }
}
