using System.Runtime.InteropServices;
using GhostGal.App.Hosting;
using GhostGal.Capture;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M6CaptureFilterAndRescanTests : IDisposable
{
    private readonly string _tempDir;

    public M6CaptureFilterAndRescanTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M6Cap_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void D3D11ProjectionRenderer_DimmingAndPrivacyBlur_ClampInputsAndRenderWithoutErrors()
    {
        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var host = new NativeOverlayWindowHost(x: 100, y: 100, width: 320, height: 200);
                var r = host.Renderer;

                r.SetDimming(0.95f);
                Assert.Equal(0.75f, r.DimmingAmount, 3);
                r.SetDimming(float.NaN);
                Assert.Equal(0.0f, r.DimmingAmount, 3);
                r.SetDimming(0.45f);
                Assert.Equal(0.45f, r.DimmingAmount, 3);

                r.SetPrivacyBlur(1.8f);
                Assert.Equal(1.0f, r.PrivacyBlurAmount, 3);
                r.SetPrivacyBlur(-0.2f);
                Assert.Equal(0.0f, r.PrivacyBlurAmount, 3);
                r.SetPrivacyBlur(0.65f);
                Assert.Equal(0.65f, r.PrivacyBlurAmount, 3);

                byte[] pixels = new byte[64 * 64 * 4];
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    pixels[i] = 200;
                    pixels[i + 1] = 160;
                    pixels[i + 2] = 120;
                    pixels[i + 3] = 255;
                }

                var gcHandle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                try
                {
                    using var tex = r.Device.CreateTexture2D(
                        new Texture2DDescription
                        {
                            Width = 64,
                            Height = 64,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Immutable,
                            BindFlags = BindFlags.ShaderResource,
                        },
                        new[] { new SubresourceData(gcHandle.AddrOfPinnedObject(), 64 * 4) });

                    r.RenderTexture(tex);
                    Assert.Equal(1, r.PresentCount);
                    Assert.Equal(0, r.PresentErrorCount);
                }
                finally
                {
                    gcHandle.Free();
                }
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(15000));
        if (staEx is not null) throw staEx;

        // Enforce Layer 1 zero-readback architectural invariant on D3D11ProjectionRenderer.cs (ignoring doc comments).
        string rendererPath = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "GhostGal.Capture", "D3D11ProjectionRenderer.cs"));
        Assert.True(File.Exists(rendererPath));
        string codeOnly = string.Join('\n', File.ReadAllLines(rendererPath)
            .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal)));
        Assert.DoesNotContain("ResourceUsage.Staging", codeOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("CopyResource(", codeOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("CopySubresourceRegion(", codeOnly, StringComparison.Ordinal);
        Assert.DoesNotContain(".Map(", codeOnly, StringComparison.Ordinal);
    }

    [Fact]
    public void RoiDiffSampler_RequestForceSample_TriggersImmediateOcrEvenOnIdenticalStaticTexture()
    {
        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? device,
            out ID3D11DeviceContext? context);
        Assert.True(hr.Success && device is not null && context is not null);

        using (device)
        using (context)
        {
            byte[] bgra = new byte[64 * 64 * 4];
            for (int i = 0; i < bgra.Length; i += 4)
            {
                bgra[i] = 40;
                bgra[i + 1] = 180;
                bgra[i + 2] = 220;
                bgra[i + 3] = 255;
            }

            var handle = GCHandle.Alloc(bgra, GCHandleType.Pinned);
            try
            {
                using var tex = device!.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = 64,
                        Height = 64,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Immutable,
                        BindFlags = BindFlags.ShaderResource,
                    },
                    new[] { new SubresourceData(handle.AddrOfPinnedObject(), 64 * 4) });

                int triggers = 0;
                using var sampler = new RoiDiffSampler(sampleIntervalMs: 125, changeThreshold: 0.018, debounceMs: 200);
                sampler.Enable(device, NormalizedRect.Full, null, (_, _) => Interlocked.Increment(ref triggers));

                // 1st frame settles initial baseline -> 1st trigger after debounce
                sampler.TrySampleFrame(context!, tex, nowMs: 100);
                sampler.TrySampleFrame(context!, tex, nowMs: 350);
                Assert.Equal(1, triggers);

                // Subsequent identical static frame triggers 0 additional OCRs
                sampler.TrySampleFrame(context!, tex, nowMs: 600);
                Assert.Equal(1, triggers);

                // RequestForceSample forces immediate OCR on the very next frame regardless of interval/diff!
                sampler.RequestForceSample();
                Assert.True(sampler.ShouldSampleAt(nowMs: 610));
                sampler.TrySampleFrame(context!, tex, nowMs: 610);
                Assert.Equal(2, triggers);
            }
            finally
            {
                handle.Free();
            }
        }
    }

    [Fact]
    public void WgcCaptureSession_RequestFreshFrame_ReturnsFalseWhenIdleOrPaused_AndSucceedsWhenActive()
    {
        using var wgc = new WgcCaptureSession();
        Assert.False(wgc.RequestFreshFrame());

        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                var hr = D3D11.D3D11CreateDevice(
                    null,
                    DriverType.Hardware,
                    DeviceCreationFlags.BgraSupport,
                    [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
                    out ID3D11Device? device,
                    out ID3D11DeviceContext? context);
                Assert.True(hr.Success && device is not null && context is not null);

                using (device)
                using (context)
                using (var staticForm = new System.Windows.Forms.Form
                {
                    Text = "GhostGal_StaticWgcTest",
                    Width = 320,
                    Height = 200,
                    ShowInTaskbar = false,
                    StartPosition = System.Windows.Forms.FormStartPosition.Manual,
                    Left = 180,
                    Top = 180,
                })
                {
                    staticForm.Show();
                    System.Windows.Forms.Application.DoEvents();

                    int frameCount = 0;
                    wgc.Start((long)staticForm.Handle, device!, (_, _, _) => Interlocked.Increment(ref frameCount));

                    var waitInitial = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < waitInitial && Volatile.Read(ref frameCount) == 0) Thread.Sleep(30);
                    Assert.True(Volatile.Read(ref frameCount) >= 1, "Expected initial WGC frame on static window.");

                    // Let initial DWM burst settle so window is genuinely 100% static.
                    Thread.Sleep(400);
                    int beforeRefresh = Volatile.Read(ref frameCount);
                    Thread.Sleep(300);
                    Assert.Equal(beforeRefresh, Volatile.Read(ref frameCount));

                    Assert.True(wgc.RequestFreshFrame());

                    var waitRefresh = DateTime.UtcNow.AddSeconds(3);
                    while (DateTime.UtcNow < waitRefresh && Volatile.Read(ref frameCount) <= beforeRefresh) Thread.Sleep(30);
                    Assert.True(Volatile.Read(ref frameCount) > beforeRefresh, "Expected RequestFreshFrame to deliver a new WGC frame on a 100% static window.");

                    Assert.True(wgc.Pause());
                    Assert.False(wgc.RequestFreshFrame());
                    Assert.Equal(0, wgc.CallbacksExecutedAfterPause);
                }
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(15000));
        if (staEx is not null) throw staEx;
    }
}
