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
    private Format _dlgStagingFormat;

    private ID3D11Texture2D? _spkStaging;
    private int _spkStagingW;
    private int _spkStagingH;
    private Format _spkStagingFormat;

    private long _lastSampleMs = long.MinValue;
    private long _stagingReadbackCount;
    private long _ocrTriggerCount;
    private int _forceNextSample;
    private bool _active;
    private bool _disposed;

    public bool IsActive => Volatile.Read(ref _active) && !Volatile.Read(ref _disposed);
    public long StagingReadbackCount => Volatile.Read(ref _stagingReadbackCount);
    public long OcrTriggerCount => Volatile.Read(ref _ocrTriggerCount);

    /// <summary>
    /// Lock-free 8Hz cadence check so the WGC callback skips D3D11 device locking and closure allocation
    /// on ~87% of frames (52/60fps) while in TextDisguise mode.
    /// </summary>
    public bool ShouldSampleAt(long nowMs)
    {
        if (!IsActive) return false;
        if (Volatile.Read(ref _forceNextSample) != 0) return true;
        long last = Volatile.Read(ref _lastSampleMs);
        return last == long.MinValue || (nowMs - last) >= _sampleIntervalMs;
    }

    public static bool IsSupported4BppFormat(Format format) =>
        format is Format.B8G8R8A8_UNorm
            or Format.B8G8R8A8_UNorm_SRgb
            or Format.R8G8B8A8_UNorm
            or Format.R8G8B8A8_UNorm_SRgb;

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
            Volatile.Write(ref _forceNextSample, 0);
            Volatile.Write(ref _lastSampleMs, long.MinValue);
            Volatile.Write(ref _active, true);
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
            Volatile.Write(ref _lastSampleMs, long.MinValue);
        }
    }

    public void NotifyAdvanceTriggered()
    {
        lock (_lock)
        {
            if (!_active) return;
            _debounce.NotifyAdvanceTriggered();
            Volatile.Write(ref _lastSampleMs, long.MinValue);
        }
    }

    /// <summary>
    /// Forces the very next sampled frame to immediately emit TriggerOcr regardless of L1 diff threshold
    /// or 8Hz interval cadence (used by manual ForceOcrRescan on static or subtle dialogue frames).
    /// </summary>
    public void RequestForceSample()
    {
        lock (_lock)
        {
            if (!_active || _disposed) return;
            Volatile.Write(ref _forceNextSample, 1);
            Volatile.Write(ref _lastSampleMs, long.MinValue);
        }
    }

    public void Disable()
    {
        lock (_lock)
        {
            Volatile.Write(ref _active, false);
            Volatile.Write(ref _forceNextSample, 0);
            _onStableRoiChanged = null;
            _debounce.Reset();
            Volatile.Write(ref _lastSampleMs, long.MinValue);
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
            var desc = sourceTexture.Description;
            if (!IsSupported4BppFormat(desc.Format)) return;

            bool forced = Interlocked.Exchange(ref _forceNextSample, 0) != 0;
            long last = Volatile.Read(ref _lastSampleMs);
            if (!forced && last != long.MinValue && (nowMs - last) < _sampleIntervalMs)
            {
                return;
            }
            Volatile.Write(ref _lastSampleMs, nowMs);

            int srcW = (int)desc.Width;
            int srcH = (int)desc.Height;
            if (srcW <= 4 || srcH <= 4) return;

            var dlgBox = ComputePixelRect(_dialogueRoi, srcW, srcH);
            if (dlgBox.Width < 4 || dlgBox.Height < 4) return;

            bool isRgba = desc.Format is Format.R8G8B8A8_UNorm or Format.R8G8B8A8_UNorm_SRgb;

            EnsureStagingLocked(ref _dlgStaging, ref _dlgStagingW, ref _dlgStagingH, ref _dlgStagingFormat, dlgBox.Width, dlgBox.Height, desc.Format);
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
                DownsampleToGrayPatch(mapped.DataPointer, (int)mapped.RowPitch, dlgBox.Width, dlgBox.Height, isRgba, _grayPatch);
                var action = _debounce.Step(_grayPatch, nowMs);
                if (forced || action == RoiDiffAction.TriggerOcr)
                {
                    dlgOut = CopyMappedToBgraBitmap(mapped.DataPointer, (int)mapped.RowPitch, dlgBox.Width, dlgBox.Height, isRgba);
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
                    EnsureStagingLocked(ref _spkStaging, ref _spkStagingW, ref _spkStagingH, ref _spkStagingFormat, spkBox.Width, spkBox.Height, desc.Format);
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
                        spkOut = CopyMappedToBgraBitmap(mappedSpk.DataPointer, (int)mappedSpk.RowPitch, spkBox.Width, spkBox.Height, isRgba);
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
        ref Format cachedFormat,
        int width,
        int height,
        Format format)
    {
        if (texture is not null && cachedW == width && cachedH == height && cachedFormat == format)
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
        cachedFormat = format;
    }

    private void ReleaseStagingLocked()
    {
        _dlgStaging?.Dispose();
        _dlgStaging = null;
        _dlgStagingW = 0;
        _dlgStagingH = 0;
        _dlgStagingFormat = Format.Unknown;

        _spkStaging?.Dispose();
        _spkStaging = null;
        _spkStagingW = 0;
        _spkStagingH = 0;
        _spkStagingFormat = Format.Unknown;
    }

    private static PixelRect ComputePixelRect(NormalizedRect roi, int srcW, int srcH)
    {
        int left = Math.Clamp((int)Math.Floor(roi.X * srcW), 0, srcW - 1);
        int top = Math.Clamp((int)Math.Floor(roi.Y * srcH), 0, srcH - 1);
        int right = Math.Clamp((int)Math.Ceiling((roi.X + roi.Width) * srcW), left + 1, srcW);
        int bottom = Math.Clamp((int)Math.Ceiling((roi.Y + roi.Height) * srcH), top + 1, srcH);
        return new PixelRect(left, top, right, bottom);
    }

    private static unsafe void DownsampleToGrayPatch(nint dataPtr, int rowPitch, int width, int height, bool isRgba, byte[] destGray)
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
                byte b = isRgba ? p[2] : p[0];
                byte g = p[1];
                byte r = isRgba ? p[0] : p[2];
                // Rec.709 fast integer luma
                destGray[dstRow + px] = (byte)(((29 * b) + (150 * g) + (77 * r)) >> 8);
            }
        }
    }

    private static RoiFrameBitmap CopyMappedToBgraBitmap(nint dataPtr, int rowPitch, int width, int height, bool isRgba)
    {
        int stride = width * 4;
        byte[] bgra = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            Marshal.Copy(dataPtr + (y * rowPitch), bgra, y * stride, stride);
            if (isRgba)
            {
                int rowStart = y * stride;
                int rowEnd = rowStart + stride;
                for (int i = rowStart; i < rowEnd; i += 4)
                {
                    (bgra[i], bgra[i + 2]) = (bgra[i + 2], bgra[i]);
                }
            }
        }
        return new RoiFrameBitmap(bgra, width, height, stride);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            Volatile.Write(ref _disposed, true);
            Volatile.Write(ref _active, false);
            _onStableRoiChanged = null;
            ReleaseStagingLocked();
        }
    }
}
