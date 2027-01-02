using System.Diagnostics;
using System.Runtime.InteropServices;
using GhostGal.Core.Threading;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Foundation.Metadata;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Foundation;
using WinRT;

namespace GhostGal.Capture;

public sealed record WgcBorderlessStatus(
    bool ApiAvailable,
    string AccessStatus,
    bool PropertySetSucceeded,
    bool? ReadbackIsBorderRequired,
    string Notes);

/// <summary>
/// Thread-safe WGC capture session delivering GPU ID3D11Texture2D frames directly on the capture thread.
/// Uses single-lock CallbackPauseBarrier so Pause() guarantees zero in-flight callbacks before target SW_HIDE.
/// </summary>
public sealed class WgcCaptureSession : IDisposable
{
    private static readonly Guid IidGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IidID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");
    private static readonly object BorderlessAccessCacheLock = new();
    private static Task<string>? _cachedBorderlessAccessTask;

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
    private long _poolGeneration;
    private int _callbacksExecutedAfterPause;
    private int _callbacksDroppedWhilePaused;
    private int _pauseCompleted;
    private int _targetClosedRaised;
    private Timer? _livenessTimer;
    private bool _paused;
    private bool _disposed;

    public event Action? TargetClosed;

    /// <summary>
    /// Number of user frame callbacks invoked after Pause() completed (must be 0).
    /// </summary>
    public int CallbacksExecutedAfterPause => Volatile.Read(ref _callbacksExecutedAfterPause);

    /// <summary>
    /// Backward-compatible alias for CallbacksExecutedAfterPause.
    /// </summary>
    public int CallbacksObservedAfterPause => Volatile.Read(ref _callbacksExecutedAfterPause);

    /// <summary>
    /// Diagnostic count of late WinRT FrameArrived callbacks received after Pause() completed and discarded safely before callback invocation.
    /// </summary>
    public int CallbacksDroppedWhilePaused => Volatile.Read(ref _callbacksDroppedWhilePaused);

    public bool LastPauseTimedOut { get; private set; }
    public WgcBorderlessStatus? LastBorderlessStatus { get; private set; }

    public WgcBorderlessStatus Start(
        long targetHwnd,
        ID3D11Device d3dDevice,
        Action<ID3D11Texture2D, long, SizeInt32> onFrameArrived)
    {
        // Resolve process-cached borderless consent OFF _stateLock on a background MTA task with a bounded timeout
        // so the UI STA thread never deadlocks waiting on RequestAccessAsync while holding _stateLock.
        string accessStatus = ResolveBorderlessAccessStatusOffLock(TimeSpan.FromMilliseconds(1500));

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
            Volatile.Write(ref _pauseCompleted, 0);
            Volatile.Write(ref _callbacksExecutedAfterPause, 0);
            Volatile.Write(ref _callbacksDroppedWhilePaused, 0);
            Volatile.Write(ref _targetClosedRaised, 0);
            _generation++;
            _poolGeneration++;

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
            LastBorderlessStatus = ApplyBorderlessPropertyLocked(_session, accessStatus);

            _session.StartCapture();
            StartLivenessTimerLocked();
            return LastBorderlessStatus;
        }
    }

    public bool Pause()
    {
        lock (_stateLock)
        {
            if (_disposed || _paused) return true;
            _paused = true;
            _generation++;
            _poolGeneration++;
            _callbackBarrier.MarkPaused();
            Volatile.Write(ref _callbacksExecutedAfterPause, 0);
            Volatile.Write(ref _callbacksDroppedWhilePaused, 0);
            DisposeCaptureObjectsLocked();
        }

        bool drained = _callbackBarrier.WaitUntilIdle(TimeSpan.FromSeconds(5));
        LastPauseTimedOut = !drained;
        Volatile.Write(ref _pauseCompleted, 1);
        return drained;
    }

    /// <summary>
    /// Prompts Windows Graphics Capture to emit an immediate fresh frame even when the target window
    /// is 100% static with zero DWM dirty rects (e.g., idle ADV dialogue scene on TextDisguise entry
    /// or manual ForceOcrRescan). Recreates only the lightweight GraphicsCaptureSession on the existing
    /// item and frame pool so Win11 DWM always delivers an immediate initial snapshot frame.
    /// Strictly no-op when paused, not started, or disposed.
    /// </summary>
    public bool RequestFreshFrame()
    {
        lock (_stateLock)
        {
            if (_disposed || _paused || _framePool is null || _item is null || _winrtDevice is null)
            {
                return false;
            }

            try
            {
                // Refresh latest item dimensions in case the static window was resized before refresh.
                var itemSize = _item.Size;
                if (itemSize.Width > 0 && itemSize.Height > 0)
                {
                    _lastSize = itemSize;
                }
                if (_lastSize.Width <= 0 || _lastSize.Height <= 0)
                {
                    return false;
                }

                // Bump _poolGeneration so any in-flight callback from the previous pool cannot Recreate() the new pool.
                _poolGeneration++;

                // WinRT WGC permits only one GraphicsCaptureSession per FramePool; recreate both
                // while keeping _item, _winrtDevice, and _callbackBarrier intact so Win11 DWM
                // immediately emits a live snapshot frame even on 100% static windows.
                try { _session?.Dispose(); } catch { }
                _session = null;
                try { _framePool.FrameArrived -= OnFrameArrived; } catch { }
                try { _framePool.Dispose(); } catch { }
                _framePool = null;

                _framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(
                    _winrtDevice,
                    DirectXPixelFormat.B8G8R8A8UIntNormalized,
                    numberOfBuffers: 2,
                    _lastSize);
                _framePool.FrameArrived += OnFrameArrived;

                _session = _framePool.CreateCaptureSession(_item);
                TryDisableCursor(_session);
                LastBorderlessStatus = ApplyBorderlessPropertyLocked(_session, LastBorderlessStatus?.AccessStatus ?? "Cached");
                _session.StartCapture();
                return true;
            }
            catch
            {
                try { _session?.Dispose(); } catch { }
                _session = null;
                if (_framePool is not null)
                {
                    try { _framePool.FrameArrived -= OnFrameArrived; } catch { }
                    try { _framePool.Dispose(); } catch { }
                    _framePool = null;
                }
                return false;
            }
        }
    }

    public async Task<(long? FirstFrameMs, bool TimedOut, WgcBorderlessStatus? Status)> ResumeAsync(TimeSpan timeout)
    {
        string accessStatus = await ResolveBorderlessAccessStatusAsync(TimeSpan.FromMilliseconds(1500)).ConfigureAwait(false);

        Task<long> firstFrameTask;
        WgcBorderlessStatus probe;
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
            Volatile.Write(ref _pauseCompleted, 0);
            Volatile.Write(ref _callbacksExecutedAfterPause, 0);
            Volatile.Write(ref _callbacksDroppedWhilePaused, 0);
            Volatile.Write(ref _targetClosedRaised, 0);
            _generation++;
            _poolGeneration++;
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
            probe = ApplyBorderlessPropertyLocked(_session, accessStatus);
            LastBorderlessStatus = probe;
            _session.StartCapture();
            StartLivenessTimerLocked();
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

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => RaiseTargetClosedOnce();

    private void StartLivenessTimerLocked()
    {
        _livenessTimer?.Dispose();
        long expectedGen = _generation;
        long hwndVal = _targetHwnd;
        _livenessTimer = new Timer(_ =>
        {
            lock (_stateLock)
            {
                if (_disposed || _paused || _generation != expectedGen || hwndVal == 0)
                {
                    return;
                }
            }

            if (!PInvoke.IsWindow(new HWND((nint)hwndVal)))
            {
                lock (_stateLock)
                {
                    if (_disposed || _paused || _generation != expectedGen)
                    {
                        return;
                    }
                }
                RaiseTargetClosedOnce();
            }
        }, null, dueTime: 200, period: 200);
    }

    private void RaiseTargetClosedOnce()
    {
        if (Interlocked.Exchange(ref _targetClosedRaised, 1) == 0)
        {
            TargetClosed?.Invoke();
        }
    }

    private void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        long capturedGen;
        long capturedPoolGen;
        Action<ID3D11Texture2D, long, SizeInt32>? callback;
        TaskCompletionSource<long>? firstTcs;
        Direct3D11CaptureFrame? frame = null;

        lock (_stateLock)
        {
            if (_disposed || _paused || !ReferenceEquals(sender, _framePool))
            {
                if (Volatile.Read(ref _pauseCompleted) != 0)
                {
                    Interlocked.Increment(ref _callbacksDroppedWhilePaused);
                }
                return;
            }

            capturedGen = _generation;
            capturedPoolGen = _poolGeneration;
            callback = _onFrameArrived;
            firstTcs = _firstFrameTcs;
            if (!_callbackBarrier.TryEnter())
            {
                if (Volatile.Read(ref _pauseCompleted) != 0)
                {
                    Interlocked.Increment(ref _callbacksDroppedWhilePaused);
                }
                return;
            }
        }

        try
        {
            frame = sender.TryGetNextFrame();
            if (frame is null) return;

            long nowMs = _clock.ElapsedMilliseconds;
            var contentSize = frame.ContentSize;

            bool needsRecreate = false;
            lock (_stateLock)
            {
                if (!_disposed && !_paused && capturedGen == _generation && capturedPoolGen == _poolGeneration &&
                    ReferenceEquals(sender, _framePool) &&
                    (contentSize.Width != _lastSize.Width || contentSize.Height != _lastSize.Height) &&
                    contentSize.Width > 0 && contentSize.Height > 0)
                {
                    _lastSize = contentSize;
                    needsRecreate = true;
                }
            }

            using var texture = ExtractTexture2D(frame.Surface);
            firstTcs?.TrySetResult(nowMs);
            if (Volatile.Read(ref _pauseCompleted) != 0)
            {
                Interlocked.Increment(ref _callbacksExecutedAfterPause);
            }
            callback?.Invoke(texture, nowMs, contentSize);

            if (needsRecreate)
            {
                lock (_stateLock)
                {
                    if (!_disposed && !_paused && capturedGen == _generation && capturedPoolGen == _poolGeneration &&
                        ReferenceEquals(sender, _framePool) && _framePool is not null && _winrtDevice is not null)
                    {
                        _framePool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, contentSize);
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

    private static Task<string> GetOrStartBorderlessAccessTask()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) ||
            !ApiInformation.IsPropertyPresent("Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
        {
            return Task.FromResult("UnavailableOnOsBuild");
        }

        lock (BorderlessAccessCacheLock)
        {
            _cachedBorderlessAccessTask ??= Task.Run(async () =>
            {
                if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                {
                    return "UnavailableOnOsBuild";
                }

                try
                {
                    var status = await GraphicsCaptureAccess.RequestAccessAsync(GraphicsCaptureAccessKind.Borderless);
                    return status.ToString();
                }
                catch (Exception ex)
                {
                    return $"Exception({ex.GetType().Name}: 0x{ex.HResult:X8})";
                }
            });
            return _cachedBorderlessAccessTask;
        }
    }

    private static string ResolveBorderlessAccessStatusOffLock(TimeSpan timeout)
    {
        var task = GetOrStartBorderlessAccessTask();
        if (task.IsCompletedSuccessfully) return task.Result;
        return task.Wait(timeout) ? task.Result : "AccessRequestTimedOut";
    }

    private static async Task<string> ResolveBorderlessAccessStatusAsync(TimeSpan timeout)
    {
        var task = GetOrStartBorderlessAccessTask();
        if (task.IsCompletedSuccessfully) return task.Result;
        Task completed = await Task.WhenAny(task, Task.Delay(timeout)).ConfigureAwait(false);
        return completed == task && task.IsCompletedSuccessfully ? await task.ConfigureAwait(false) : "AccessRequestTimedOut";
    }

    private static WgcBorderlessStatus ApplyBorderlessPropertyLocked(GraphicsCaptureSession session, string accessStatus)
    {
        bool osSupported = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);
        bool apiAvailable = osSupported && ApiInformation.IsPropertyPresent(
            "Windows.Graphics.Capture.GraphicsCaptureSession",
            "IsBorderRequired");

        if (!apiAvailable || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
        {
            return new WgcBorderlessStatus(
                false, "UnavailableOnOsBuild", false, null,
                "IsBorderRequired requires Windows Build 20348 / UniversalApiContract v12.0+.");
        }

        bool propSetOk = false;
        bool? readback = null;
        string notes;
        try
        {
            session.IsBorderRequired = false;
            readback = session.IsBorderRequired;
            propSetOk = readback == false;
            notes = "Property write+readback completed; unpackaged or denied consent may still render yellow border visually.";
        }
        catch (Exception ex)
        {
            notes = $"IsBorderRequired setter threw {ex.GetType().Name} (0x{ex.HResult:X8}): {ex.Message}";
        }

        return new WgcBorderlessStatus(true, accessStatus, propSetOk, readback, notes);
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
        catch { }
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
        if (_livenessTimer is not null)
        {
            try { _livenessTimer.Dispose(); } catch { }
            _livenessTimer = null;
        }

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
            if (_disposed) return;
            _disposed = true;
            _paused = true;
            _generation++;
            _poolGeneration++;
            _callbackBarrier.MarkDisposed();
            DisposeCaptureObjectsLocked();
            _winrtDevice?.Dispose();
            _winrtDevice = null;
        }

        _callbackBarrier.WaitUntilIdle(TimeSpan.FromSeconds(5));
    }
}
