using GhostGal.Capture;
using GhostGal.Core.Geometry;
using GhostGal.Core.Ocr;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Xunit;

namespace GhostGal.Platform.Win32.Tests;

[Collection("Win32Interactive")]
public sealed class M3PlatformAndSamplerTests : IDisposable
{
    private readonly string _tempDir;

    public M3PlatformAndSamplerTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_M3Plat_" + Guid.NewGuid().ToString("N"));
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
    public void DpapiSecretStore_EncryptsAtRestWithZeroPlaintextLeak_AndRoundTripsPerCurrentUser()
    {
        string path = Path.Combine(_tempDir, "secrets.bin");
        var store = new DpapiSecretStore(path);

        const string secret = "sk-test-secret-12345-ghostgal-m3";
        Assert.False(store.HasSecret("openai"));
        Assert.Null(store.GetSecret("openai"));

        store.SetSecret("openai", secret);
        Assert.True(store.HasSecret("openai"));
        Assert.True(File.Exists(path));

        // Raw file bytes on disk MUST NOT contain plaintext API key!
        string rawDiskText = File.ReadAllText(path);
        Assert.DoesNotContain(secret, rawDiskText, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-test-secret", rawDiskText, StringComparison.Ordinal);

        // Fresh instance decrypts cleanly under CurrentUser DPAPI scope.
        var reloaded = new DpapiSecretStore(path);
        Assert.Equal(secret, reloaded.GetSecret("openai"));

        // Clearing secret removes it cleanly.
        reloaded.SetSecret("openai", null);
        Assert.False(new DpapiSecretStore(path).HasSecret("openai"));
        Assert.Null(new DpapiSecretStore(path).GetSecret("openai"));
    }

    [Fact]
    public void RoiDiffSampler_ZeroReadbacksWhileDisabled_AndZeroTriggersOnStaticTexture()
    {
        var hr = D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0],
            out ID3D11Device? device,
            out ID3D11DeviceContext? context);
        Assert.True(hr.Success && device is not null && context is not null, $"D3D11CreateDevice failed: {hr}");

        using (device)
        using (context)
        {
            byte[] pixelsA = new byte[320 * 180 * 4];
            for (int i = 0; i < pixelsA.Length; i += 4)
            {
                pixelsA[i] = 40; pixelsA[i + 1] = 40; pixelsA[i + 2] = 40; pixelsA[i + 3] = 255;
            }
            byte[] pixelsB = new byte[320 * 180 * 4];
            for (int i = 0; i < pixelsB.Length; i += 4)
            {
                pixelsB[i] = 220; pixelsB[i + 1] = 220; pixelsB[i + 2] = 220; pixelsB[i + 3] = 255;
            }

            using var texA = CreateTexture(device!, 320, 180, pixelsA);
            using var texB = CreateTexture(device!, 320, 180, pixelsB);

            using var sampler = new RoiDiffSampler(sampleIntervalMs: 125, debounceMs: 200);
            Assert.False(sampler.IsActive);

            // While disabled (Layer 1 visual modes), sampling MUST perform strictly 0 readbacks!
            for (int i = 0; i < 10; i++)
            {
                sampler.TrySampleFrame(context!, texA, nowMs: i * 150);
            }
            Assert.Equal(0, sampler.StagingReadbackCount);
            Assert.Equal(0, sampler.OcrTriggerCount);

            var capturedFrames = new List<RoiFrameBitmap>();
            sampler.Enable(device!, new NormalizedRect(0.1, 0.7, 0.8, 0.25), null, (dlg, _) => capturedFrames.Add(dlg));
            Assert.True(sampler.IsActive);

            // Initial settle over static texA triggers OCR exactly once, then 0 times over 10 static frames!
            for (int i = 0; i < 14; i++)
            {
                sampler.TrySampleFrame(context!, texA, nowMs: 2000 + (i * 150));
            }
            Assert.Equal(1, sampler.OcrTriggerCount);
            Assert.Single(capturedFrames);
            Assert.True(capturedFrames[0].Width > 100 && capturedFrames[0].Height > 20);

            // Changing to texB settles and triggers once more -> total 2.
            for (int i = 0; i < 6; i++)
            {
                sampler.TrySampleFrame(context!, texB, nowMs: 5000 + (i * 150));
            }
            Assert.Equal(2, sampler.OcrTriggerCount);

            // Disabling immediately stops all staging readbacks.
            long readbacksBeforeDisable = sampler.StagingReadbackCount;
            sampler.Disable();
            Assert.False(sampler.IsActive);
            for (int i = 0; i < 10; i++)
            {
                sampler.TrySampleFrame(context!, texA, nowMs: 8000 + (i * 150));
            }
            Assert.Equal(readbacksBeforeDisable, sampler.StagingReadbackCount);
        }
    }

    private static ID3D11Texture2D CreateTexture(ID3D11Device device, int width, int height, byte[] bgra)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        };
        unsafe
        {
            fixed (byte* ptr = bgra)
            {
                var init = new SubresourceData((nint)ptr, (uint)(width * 4));
                return device.CreateTexture2D(desc, [init]);
            }
        }
    }
}
