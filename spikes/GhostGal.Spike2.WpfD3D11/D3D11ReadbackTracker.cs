using Vortice.Direct3D11;
using Vortice.DXGI;

namespace GhostGal.Spike2.WpfD3D11;

/// <summary>
/// Real tracked wrapper for D3D11 GPU->CPU staging readback operations.
/// All staging texture allocations, copies, and CPU maps in Spike 2 go through this tracker,
/// and RunSelfTest proves the counter actually increments when a readback occurs.
/// </summary>
public sealed class D3D11ReadbackTracker
{
    private long _stagingReadbackCount;

    public long StagingReadbackCount => Volatile.Read(ref _stagingReadbackCount);

    public ID3D11Texture2D CreateStagingTexture2D(ID3D11Device device, Texture2DDescription desc)
    {
        if (desc.Usage == ResourceUsage.Staging || (desc.CPUAccessFlags & CpuAccessFlags.Read) != 0)
        {
            Interlocked.Increment(ref _stagingReadbackCount);
        }
        return device.CreateTexture2D(desc);
    }

    public void CopyToStaging(ID3D11DeviceContext context, ID3D11Texture2D stagingDst, ID3D11Texture2D src)
    {
        Interlocked.Increment(ref _stagingReadbackCount);
        context.CopyResource(stagingDst, src);
    }

    public MappedSubresource MapForRead(ID3D11DeviceContext context, ID3D11Texture2D staging)
    {
        Interlocked.Increment(ref _stagingReadbackCount);
        return context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
    }

    /// <summary>
    /// Verifies on an isolated temporary tracker instance that invoking a real 4x4 staging copy+map
    /// increments StagingReadbackCount (> 0), proving the counter cannot stay falsely stuck at zero.
    /// </summary>
    public static bool RunCounterEffectivenessSelfTest(ID3D11Device device, ID3D11DeviceContext context)
    {
        var probe = new D3D11ReadbackTracker();
        using var src = device.CreateTexture2D(new Texture2DDescription
        {
            Width = 4,
            Height = 4,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        });

        using var staging = probe.CreateStagingTexture2D(device, new Texture2DDescription
        {
            Width = 4,
            Height = 4,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
        });

        probe.CopyToStaging(context, staging, src);
        var mapped = probe.MapForRead(context, staging);
        context.Unmap(staging, 0);

        return probe.StagingReadbackCount == 3;
    }
}
