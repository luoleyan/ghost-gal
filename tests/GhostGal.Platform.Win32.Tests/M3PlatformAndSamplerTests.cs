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
    public void DpapiSecretStore_CorruptFile_CreatesSingleForensicBackup_SetsWarning_AndAllowsCleanRewrite()
    {
        string path = Path.Combine(_tempDir, "secrets.bin");
        File.WriteAllText(path, "{ broken json !!!");

        var store = new DpapiSecretStore(path);
        string? warn = store.ValidateStoreHealth();
        Assert.False(string.IsNullOrWhiteSpace(warn));
        Assert.Equal(warn, store.LastWarning);

        var backups = Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*");
        Assert.Single(backups);
        Assert.Equal("{ broken json !!!", File.ReadAllText(backups[0]));

        // Repeated reads must NOT spawn duplicate .corrupt.* copies.
        Assert.False(store.HasSecret("openai"));
        Assert.Single(Directory.GetFiles(_tempDir, "secrets.bin.corrupt.*"));

        // Subsequent write succeeds cleanly and round-trips.
        store.SetSecret("deepl", "key-after-recovery");
        var fresh = new DpapiSecretStore(path);
        Assert.Null(fresh.ValidateStoreHealth());
        Assert.Equal("key-after-recovery", fresh.GetSecret("deepl"));
    }

    [Fact]
    public void DpapiSecretStore_UnsupportedSchema_AndLockedFileFallback_NeverSpawnsDuplicateBackupsOrOverwritesUnbackedEvidence()
    {
        // 1. Unsupported SchemaVersion creates a single forensic backup and sets LastWarning.
        string schemaPath = Path.Combine(_tempDir, "secrets-schema.bin");
        File.WriteAllText(schemaPath, """{"SchemaVersion":99,"CipherBlobs":{}}""");
        var schemaStore = new DpapiSecretStore(schemaPath);
        Assert.False(string.IsNullOrWhiteSpace(schemaStore.ValidateStoreHealth()));
        Assert.Single(Directory.GetFiles(_tempDir, "secrets-schema.bin.corrupt.*"));

        // 2. Corrupt file held open with FileShare.Read (File.Move fails, File.Copy succeeds):
        //    repeated reads must NOT spawn duplicate .corrupt.* copies!
        string copyFallbackPath = Path.Combine(_tempDir, "secrets-locked-read.bin");
        File.WriteAllText(copyFallbackPath, "{ broken locked json");
        using (var readLock = new FileStream(copyFallbackPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var lockedStore = new DpapiSecretStore(copyFallbackPath);
            Assert.False(string.IsNullOrWhiteSpace(lockedStore.ValidateStoreHealth()));
            Assert.Single(Directory.GetFiles(_tempDir, "secrets-locked-read.bin.corrupt.*"));

            Assert.False(lockedStore.HasSecret("openai"));
            Assert.Null(lockedStore.GetSecret("deepl"));
            Assert.Single(Directory.GetFiles(_tempDir, "secrets-locked-read.bin.corrupt.*"));
        }

        // 3. Corrupt file held with exclusive FileShare.None (neither read nor backup possible):
        //    SetSecret must throw rather than silently overwriting unbacked-up evidence.
        string exclusivePath = Path.Combine(_tempDir, "secrets-exclusive.bin");
        File.WriteAllText(exclusivePath, "{ exclusive corrupt");
        using (var exclusiveLock = new FileStream(exclusivePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var exStore = new DpapiSecretStore(exclusivePath);
            Assert.ThrowsAny<IOException>(() => exStore.SetSecret("deepl", "should-not-overwrite"));
        }
    }

    [Fact]
    public void RoiDiffSampler_UnsupportedFormatSkipsSafely_AndRgbaSwapsChannelsToBgra()
    {
        Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.B8G8R8A8_UNorm));
        Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.B8G8R8A8_UNorm_SRgb));
        Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.R8G8B8A8_UNorm));
        Assert.True(RoiDiffSampler.IsSupported4BppFormat(Format.R8G8B8A8_UNorm_SRgb));
        Assert.False(RoiDiffSampler.IsSupported4BppFormat(Format.R16G16B16A16_Float));
        Assert.False(RoiDiffSampler.IsSupported4BppFormat(Format.NV12));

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
            using var hdrTex = device!.CreateTexture2D(new Texture2DDescription
            {
                Width = 64,
                Height = 64,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.R16G16B16A16_Float,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource,
            });

            byte[] rgba = new byte[64 * 64 * 4];
            for (int i = 0; i < rgba.Length; i += 4)
            {
                rgba[i] = 200;     // R
                rgba[i + 1] = 50;  // G
                rgba[i + 2] = 10;  // B
                rgba[i + 3] = 255; // A
            }
            using var rgbaTex = CreateTexture(device!, 64, 64, rgba, Format.R8G8B8A8_UNorm);

            var captured = new List<RoiFrameBitmap>();
            using var sampler = new RoiDiffSampler(sampleIntervalMs: 50, debounceMs: 100);
            sampler.Enable(device!, new NormalizedRect(0.1, 0.1, 0.8, 0.8), null, (dlg, _) => captured.Add(dlg));

            // HDR R16G16B16A16_Float must skip cleanly with 0 readbacks and 0 exceptions.
            sampler.TrySampleFrame(context!, hdrTex, nowMs: 1000);
            Assert.Equal(0, sampler.StagingReadbackCount);

            // R8G8B8A8_UNorm must swap R/B channels into BGRA output.
            for (int i = 0; i < 6; i++)
            {
                sampler.TrySampleFrame(context!, rgbaTex, nowMs: 2000 + (i * 60));
            }
            Assert.Single(captured);
            Assert.Equal(10, captured[0].BgraPixels[0]);  // B
            Assert.Equal(50, captured[0].BgraPixels[1]);  // G
            Assert.Equal(200, captured[0].BgraPixels[2]); // R
            Assert.Equal(255, captured[0].BgraPixels[3]); // A
        }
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

    private static ID3D11Texture2D CreateTexture(ID3D11Device device, int width, int height, byte[] pixels, Format format = Format.B8G8R8A8_UNorm)
    {
        var desc = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
        };
        unsafe
        {
            fixed (byte* ptr = pixels)
            {
                var init = new SubresourceData((nint)ptr, (uint)(width * 4));
                return device.CreateTexture2D(desc, [init]);
            }
        }
    }
}
