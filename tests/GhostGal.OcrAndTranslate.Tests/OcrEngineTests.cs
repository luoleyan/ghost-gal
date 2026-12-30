using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using GhostGal.Core.Ocr;
using Xunit;

namespace GhostGal.OcrAndTranslate.Tests;

public sealed class OcrEngineTests : IDisposable
{
    private readonly string _tempDir;

    public OcrEngineTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GhostGal_OcrTests_" + Guid.NewGuid().ToString("N"));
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
    public async Task WinRtOcrEngine_RecognizesRenderedChineseAndJapaneseHorizontalDialogue()
    {
        var engine = new WinRtOcrEngine();
        var installed = WinRtOcrEngine.GetInstalledLanguageTags();
        Assert.NotEmpty(installed);

        if (WinRtOcrEngine.IsLanguageSupported(OcrLanguage.ZhHans))
        {
            var zhBmp = RenderDialogueBitmap("你好，今天天气真不错。", "Microsoft YaHei UI", 34f);
            var zhRes = await engine.RecognizeAsync(zhBmp, OcrLanguage.ZhHans, CancellationToken.None);
            Assert.True(zhRes.Succeeded, zhRes.Warning);
            string normalizedZh = DialogueStabilizer.NormalizeText(zhRes.Text);
            Assert.Contains("你好", normalizedZh);
            Assert.Contains("天气", normalizedZh);
            Assert.InRange(zhRes.ElapsedMs, 0, 2000);
        }

        if (WinRtOcrEngine.IsLanguageSupported(OcrLanguage.Japanese))
        {
            var jaBmp = RenderDialogueBitmap("おはようございます。今日もよろしく。", "Yu Gothic UI", 34f);
            var jaRes = await engine.RecognizeAsync(jaBmp, OcrLanguage.Japanese, CancellationToken.None);
            Assert.True(jaRes.Succeeded, jaRes.Warning);
            string normalizedJa = DialogueStabilizer.NormalizeText(jaRes.Text);
            Assert.Contains("おはよう", normalizedJa);
            Assert.InRange(jaRes.ElapsedMs, 0, 2000);
        }
    }

    [Fact]
    public async Task WinRtOcrEngine_EmptyBitmap_DegradesWithoutThrowing()
    {
        var engine = new WinRtOcrEngine();
        var empty = new RoiFrameBitmap([], 0, 0, 0);
        var res = await engine.RecognizeAsync(empty, OcrLanguage.Auto, CancellationToken.None);
        Assert.False(res.Succeeded);
        Assert.False(string.IsNullOrWhiteSpace(res.Warning));
    }

    [Fact]
    public void OnnxModelManager_RejectsSha256Mismatch_AndAcceptsValidOfflineImport()
    {
        string modelsDir = Path.Combine(_tempDir, "models");
        string sourceDir = Path.Combine(_tempDir, "offline-src");
        Directory.CreateDirectory(sourceDir);

        byte[] detBytes = "dummy-det-onnx-content"u8.ToArray();
        byte[] recBytes = "dummy-rec-onnx-content"u8.ToArray();
        byte[] dictBytes = "你\n好\n！\n"u8.ToArray();
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.DetModelFileName), detBytes);
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.RecModelFileName), recBytes);
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.DictFileName), dictBytes);

        var manager = new OnnxModelManager(modelsDir);
        Assert.Equal(OnnxModelInstallState.Missing, manager.GetStatus().State);

        // Wrong SHA-256 MUST be rejected cleanly!
        var badHashes = new OnnxModelExpectedHashes("0000", "0000", "0000");
        var badImport = manager.ImportOfflineDirectory(sourceDir, badHashes);
        Assert.False(badImport.Succeeded);
        Assert.Contains("SHA-256", badImport.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(OnnxModelInstallState.Missing, manager.GetStatus().State);

        // Valid SHA-256 imports atomically and verifies cleanly!
        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
        var goodHashes = new OnnxModelExpectedHashes(Sha(detBytes), Sha(recBytes), Sha(dictBytes));
        var goodImport = manager.ImportOfflineDirectory(sourceDir, goodHashes);
        Assert.True(goodImport.Succeeded, goodImport.Message);
        Assert.Equal(OnnxModelInstallState.Installed, manager.GetStatus().State);
        Assert.True(manager.GetStatus().Sha256Verified);
    }

    [Fact]
    public async Task OnnxModelManager_UnpinnedImportAndHtmlMirrorResponse_NeverFalseClaimsSha256Verified()
    {
        // Critical #1 RED repro:
        // 1. Offline import WITHOUT expectedHashes must NOT claim Sha256Verified == true.
        string modelsDir = Path.Combine(_tempDir, "models-unpinned");
        string sourceDir = Path.Combine(_tempDir, "src-unpinned");
        Directory.CreateDirectory(sourceDir);
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.DetModelFileName), "det"u8.ToArray());
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.RecModelFileName), "rec"u8.ToArray());
        File.WriteAllBytes(Path.Combine(sourceDir, OnnxModelManager.DictFileName), "字\n"u8.ToArray());

        var manager = new OnnxModelManager(modelsDir);
        var unpinned = manager.ImportOfflineDirectory(sourceDir, expectedHashes: null);
        Assert.True(unpinned.Succeeded, unpinned.Message);
        var status = manager.GetStatus();
        Assert.Equal(OnnxModelInstallState.Installed, status.State);
        Assert.False(status.Sha256Verified);
        Assert.DoesNotContain("SHA-256 已校验", status.Summary);

        // 2. Mirror returning HTTP 200 text/html error page must be rejected!
        string dlDir = Path.Combine(_tempDir, "models-html-dl");
        var dlManager = new OnnxModelManager(dlDir);
        using var fakeHttp = new HttpClient(new FakeHtmlMirrorHandler());
        var dlRes = await dlManager.DownloadFromMirrorsAsync(progress: null, CancellationToken.None, fakeHttp);
        Assert.False(dlRes.Succeeded);
        Assert.Equal(OnnxModelInstallState.Missing, dlManager.GetStatus().State);
    }

    private sealed class FakeHtmlMirrorHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body>404 Gateway Error</body></html>", System.Text.Encoding.UTF8, "text/html"),
            };
            return Task.FromResult(resp);
        }
    }

    [Fact]
    public async Task OnnxOcrEngine_StaysUnloadedUntilNeeded_DegradesWhenMissing_AndIdleUnloadFiresCleanly()
    {
        string modelsDir = Path.Combine(_tempDir, "empty-models");
        var manager = new OnnxModelManager(modelsDir);
        using var engine = new OnnxOcrEngine(manager, idleUnloadDelay: TimeSpan.FromMilliseconds(120));

        // Strictly lazy: never allocates ONNX runtime sessions on construction.
        Assert.False(engine.IsLoaded);

        var sample = RenderDialogueBitmap("测试文本", "Microsoft YaHei UI", 30f);
        var res = await engine.RecognizeAsync(sample, OcrLanguage.ZhHans, CancellationToken.None);
        Assert.False(res.Succeeded);
        Assert.False(engine.IsLoaded);
        Assert.False(string.IsNullOrWhiteSpace(res.Warning));

        // ScheduleIdleUnload & CancelIdleUnload are safe and idempotent.
        engine.ScheduleIdleUnload();
        await Task.Delay(200);
        Assert.False(engine.IsLoaded);
    }

    [Fact]
    public void OnnxOcrEngine_ScheduleIdleUnload_WhenNotLoaded_DoesNotCreateTimer()
    {
        var manager = new OnnxModelManager(Path.Combine(_tempDir, "empty-models-no-timer"));
        using var engine = new OnnxOcrEngine(manager, idleUnloadDelay: TimeSpan.FromSeconds(60));
        Assert.False(engine.IsLoaded);
        engine.ScheduleIdleUnload();
        Assert.False(engine.IsIdleUnloadScheduled);
    }

    [Fact]
    public async Task WinRtOcrEngine_PopulatesResolvedLanguageTag_OnSuccessfulRecognition()
    {
        var installed = WinRtOcrEngine.GetInstalledLanguageTags();
        if (installed.Count == 0) return;

        var engine = new WinRtOcrEngine();
        var sample = RenderDialogueBitmap("Hello World 2026", "Microsoft YaHei UI", 34f);
        var res = await engine.RecognizeAsync(sample, OcrLanguage.Auto, CancellationToken.None);
        Assert.True(res.Succeeded, res.Warning);
        Assert.False(string.IsNullOrWhiteSpace(res.ResolvedLanguageTag));
    }

    private static RoiFrameBitmap RenderDialogueBitmap(string text, string fontFamily, float fontSize)
    {
        const int w = 720;
        const int h = 110;
        using var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.FromArgb(255, 18, 22, 32));
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using var font = new Font(fontFamily, fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(Color.White);
            g.DrawString(text, font, brush, new PointF(20, 30));
        }

        var rect = new Rectangle(0, 0, w, h);
        var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(data.Scan0 + (y * data.Stride), pixels, y * stride, stride);
            }
            return new RoiFrameBitmap(pixels, w, h, stride);
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }
}
