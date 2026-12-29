using System.Runtime.InteropServices;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace GhostGal.Capture;

/// <summary>
/// Isolated Layer 2 (TextDisguise-only) 8Hz ROI grayscale L1 diff sampler.
/// Strictly decoupled from D3D11ProjectionRenderer so Layer 1 visual modes maintain 0 GPU->CPU readbacks.
/// Allocates tiny ROI-only staging textures strictly while enabled and releases them immediately on Disable().
/// </summary>
public sealed class RoiDiffSampler : IDisposable
{
    private const int PatchW = 64;
    private const int PatchH = 24;

    private readonly object _lock = new();
    private readonly int _sampleIntervalMs;
    private readonly RoiDiffDebounceMachine _debounce;
    private readonly byte[] _grayPatch = new byte[PatchW * PatchH];

    private ID3D11Device? _device;
    private NormalizedRect _dialogueRoi;
    private NormalizedRect? _speakerRoi;
    private Action<RoiFrameBitmap, RoiFrameBitmap?>? _onStableRoiChanged;

    private ID3D11Texture2D? _dlgStaging;
    private int _dlgStagingW;
    private int _dlgStagingH;

    private ID3D11Texture2D? _spkStaging;
    private int _spkStagingW;
    private int _spkStagingH;

    private long _lastSampleMs = long.MinValue;
    private long _stagingReadbackCount;
    private long _ocrTriggerCount;
    private bool _active;
    private bool _disposed;

    public bool IsActive { get { lock (_lock) return _active && !_disposed; } }
    public long StagingReadbackCount => Volatile.Read(ref _stagingReadbackCount);
    public long OcrTriggerCount => Volatile.Read(ref _ocrTriggerCount);

    public RoiDiffSampler(int sampleIntervalMs = 125, double changeThreshold = 0.018, int debounceMs = 200)
    {
        _sampleIntervalMs = Math.Max(30, sampleIntervalMs);
        _debounce = new RoiDiffDebounceMachine(changeThreshold, debounceMs);
    }

    public void Enable(
        ID3D11Device device,
        NormalizedRect dialogueRoi,
        NormalizedRect? speakerRoi,
        Action<RoiFrameBitmap, RoiFrameBitmap?> onStableRoiChanged)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _dialogueRoi = dialogueRoi;
            _speakerRoi = speakerRoi;
            _onStableRoiChanged = onStableRoiChanged ?? throw new ArgumentNullException(nameof(onStableRoiChanged));
            _debounce.Reset();
            _lastSampleMs = long.MinValue;
            _active = true;
        }
    }

    public void UpdateRoi(NormalizedRect dialogueRoi, NormalizedRect? speakerRoi)
    {
        lock (_lock)
        {
            _dialogueRoi = dialogueRoi;
            _speakerRoi = speakerRoi;
            ReleaseStagingLocked();
            _debounce.Reset();
            _lastSampleMs = long.MinValue;
        }
    }

    public void NotifyAdvanceTriggered()
    {
        lock (_lock)
        {
            if (!_active) return;
            _debounce.NotifyAdvanceTriggered();
            _lastSampleMs = long.MinValue;
        }
    }

    public void Disable()
    {
        lock (_lock)
        {
            _active = false;
            _onStableRoiChanged = null;
            _debounce.Reset();
            _lastSampleMs = long.MinValue;
            ReleaseStagingLocked();
        }
    }

    public void TrySampleFrame(ID3D11DeviceContext context, ID3D11Texture2D sourceTexture, long nowMs)
    {
        RoiFrameBitmap? dlgOut = null;
        RoiFrameBitmap? spkOut = null;
        Action<RoiFrameBitmap, RoiFrameBitmap?>? callback = null;

        lock (_lock)
        {
            if (_disposed || !_active || _device is null) return;
            if (_lastSampleMs != long.MinValue && (nowMs - _lastSampleMs) < _sampleIntervalMs)
            {
                return;
            }
            _lastSampleMs = nowMs;

            var desc = sourceTexture.Description;
            int srcW = (int)desc.Width;
            int srcH = (int)desc.Height;
            if (srcW <= 4 || srcH <= 4) return;

            var dlgBox = ComputePixelRect(_dialogueRoi, srcW, srcH);
            if (dlgBox.Width < 4 || dlgBox.Height < 4) return;

            EnsureStagingLocked(ref _dlgStaging, ref _dlgStagingW, ref _dlgStagingH, dlgBox.Width, dlgBox.Height, desc.Format);
            context.CopySubresourceRegion(
                _dlgStaging!,
                0, 0, 0, 0,
                sourceTexture,
                0,
                new Box(dlgBox.Left, dlgBox.Top, 0, dlgBox.Right, dlgBox.Bottom, 1));
            Interlocked.Increment(ref _stagingReadbackCount);

            var mapped = context.Map(_dlgStaging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                DownsampleBgraToGrayPatch(mapped.DataPointer, (int)mapped.RowPitch, dlgBox.Width, dlgBox.Height, _grayPatch);
                var action = _debounce.Step(_grayPatch, nowMs);
                if (action == RoiDiffAction.TriggerOcr)
                {
                    dlgOut = CopyMappedToBitmap(mapped.DataPointer, (int)mapped.RowPitch, dlgBox.Width, dlgBox.Height);
                    callback = _onStableRoiChanged;
                    Interlocked.Increment(ref _ocrTriggerCount);
                }
            }
            finally
            {
                context.Unmap(_dlgStaging!, 0);
            }

            // Capture optional SpeakerRoi ONLY when dialogue actually settled to TriggerOcr!
            if (dlgOut is not null && _speakerRoi is { } spkRoi)
            {
                var spkBox = ComputePixelRect(spkRoi, srcW, srcH);
                if (spkBox.Width >= 4 && spkBox.Height >= 4)
                {
                    EnsureStagingLocked(ref _spkStaging, ref _spkStagingW, ref _spkStagingH, spkBox.Width, spkBox.Height, desc.Format);
                    context.CopySubresourceRegion(
                        _spkStaging!,
                        0, 0, 0, 0,
                        sourceTexture,
                        0,
                        new Box(spkBox.Left, spkBox.Top, 0, spkBox.Right, spkBox.Bottom, 1));
                    Interlocked.Increment(ref _stagingReadbackCount);

                    var mappedSpk = context.Map(_spkStaging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
                    try
                    {
                        spkOut = CopyMappedToBitmap(mappedSpk.DataPointer, (int)mappedSpk.RowPitch, spkBox.Width, spkBox.Height);
                    }
                    finally
                    {
                        context.Unmap(_spkStaging!, 0);
                    }
                }
            }
        }

        if (dlgOut is not null && callback is not null)
        {
            callback(dlgOut, spkOut);
        }
    }

    private void EnsureStagingLocked(
        ref ID3D11Texture2D? texture,
        ref int cachedW,
        ref int cachedH,
        int width,
        int height,
        Format format)
    {
        if (texture is not null && cachedW == width && cachedH == height)
        {
            return;
        }

        texture?.Dispose();
        texture = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });
        cachedW = width;
        cachedH = height;
    }

    private void ReleaseStagingLocked()
    {
        _dlgStaging?.Dispose();
        _dlgStaging = null;
        _dlgStagingW = 0;
        _dlgStagingH = 0;

        _spkStaging?.Dispose();
        _spkStaging = null;
        _spkStagingW = 0;
        _spkStagingH = 0;
    }

    private static PixelRect ComputePixelRect(NormalizedRect roi, int srcW, int srcH)
    {
        int left = Math.Clamp((int)Math.Floor(roi.X * srcW), 0, srcW - 1);
        int top = Math.Clamp((int)Math.Floor(roi.Y * srcH), 0, srcH - 1);
        int right = Math.Clamp((int)Math.Ceiling((roi.X + roi.Width) * srcW), left + 1, srcW);
        int bottom = Math.Clamp((int)Math.Ceiling((roi.Y + roi.Height) * srcH), top + 1, srcH);
        return new PixelRect(left, top, right, bottom);
    }

    private static unsafe void DownsampleBgraToGrayPatch(nint dataPtr, int rowPitch, int width, int height, byte[] destGray)
    {
        byte* basePtr = (byte*)dataPtr;
        for (int py = 0; py < PatchH; py++)
        {
            int sy = Math.Clamp((py * height) / PatchH, 0, height - 1);
            byte* row = basePtr + (sy * rowPitch);
            int dstRow = py * PatchW;

            for (int px = 0; px < PatchW; px++)
            {
                int sx = Math.Clamp((px * width) / PatchW, 0, width - 1);
                byte* p = row + (sx * 4);
                // BGRA -> Rec.709 fast integer luma
                destGray[dstRow + px] = (byte)(((29 * p[0]) + (150 * p[1]) + (77 * p[2])) >> 8);
            }
        }
    }

    private static RoiFrameBitmap CopyMappedToBitmap(nint dataPtr, int rowPitch, int width, int height)
    {
        int stride = width * 4;
        byte[] bgra = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(dataPtr + (y * rowPitch), bgra, y * stride, stride);
        }
        return new RoiFrameBitmap(bgra, width, height, stride);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
            _onStableRoiChanged = null;
            ReleaseStagingLocked();
        }
    }
}
