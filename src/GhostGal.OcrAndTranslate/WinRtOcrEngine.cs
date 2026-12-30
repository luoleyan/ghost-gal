using System.Diagnostics;
using GhostGal.Core.Ocr;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Security.Cryptography;
using WinRtOcr = Windows.Media.Ocr.OcrEngine;

namespace GhostGal.OcrAndTranslate;

/// <summary>
/// Built-in zero-footprint Windows WinRT OCR engine for horizontal ADV Chinese/Japanese/English dialogue.
/// Gracefully reports missing Windows language packs instead of throwing.
/// </summary>
public sealed class WinRtOcrEngine : IOcrEngine
{
    public string Name => "WinRT-OCR";

    public static IReadOnlyList<string> GetInstalledLanguageTags()
    {
        try
        {
            return WinRtOcr.AvailableRecognizerLanguages
                .Select(l => l.LanguageTag)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    public static bool IsLanguageSupported(OcrLanguage language)
    {
        var installed = GetInstalledLanguageTags();
        if (installed.Count == 0) return false;
        if (language == OcrLanguage.Auto) return true;

        return ResolveLanguageTag(language, installed) is not null;
    }

    public async Task<OcrRecognitionResult> RecognizeAsync(
        RoiFrameBitmap bitmap,
        OcrLanguage language,
        CancellationToken ct)
    {
        if (bitmap is null || bitmap.Width < 4 || bitmap.Height < 4 || bitmap.BgraPixels.Length < bitmap.Stride * bitmap.Height)
        {
            return new OcrRecognitionResult(false, string.Empty, 0, Name, "无效的 ROI 图像尺寸，跳过本次 OCR。");
        }

        ct.ThrowIfCancellationRequested();

        var installed = GetInstalledLanguageTags();
        if (installed.Count == 0)
        {
            return new OcrRecognitionResult(false, string.Empty, 0, Name, "系统未检测到任何 Windows OCR 语言包，请在系统设置安装或切换 ONNX PP-OCR。");
        }

        WinRtOcr? engine;
        string? chosenTag = null;
        string? warning = null;
        if (language == OcrLanguage.Auto)
        {
            // Prefer zh-Hans / ja / user profile when Auto is selected for Galgame ADV text.
            chosenTag =
                installed.FirstOrDefault(t => t.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase)) ??
                installed.FirstOrDefault(t => t.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) ??
                installed.FirstOrDefault();

            engine = chosenTag is not null
                ? WinRtOcr.TryCreateFromLanguage(new Language(chosenTag))
                : WinRtOcr.TryCreateFromUserProfileLanguages();
        }
        else
        {
            chosenTag = ResolveLanguageTag(language, installed);
            if (chosenTag is null)
            {
                return new OcrRecognitionResult(
                    false,
                    string.Empty,
                    0,
                    Name,
                    $"缺少 {FormatLanguageName(language)} WinRT OCR 语言包：请前往 Windows 设置 → 时间和语言 → 语言和区域 安装，或切换至 ONNX PP-OCR。");
            }
            engine = WinRtOcr.TryCreateFromLanguage(new Language(chosenTag));
        }

        if (engine is null)
        {
            return new OcrRecognitionResult(false, string.Empty, 0, Name, "无法初始化 WinRT OCR 引擎实例。");
        }

        string? resolvedTag = engine.RecognizerLanguage?.LanguageTag;
        if (string.IsNullOrWhiteSpace(resolvedTag)) resolvedTag = chosenTag;

        var sw = Stopwatch.StartNew();
        try
        {
            byte[] packed = PackTightBgra(bitmap);
            var buffer = CryptographicBuffer.CreateFromByteArray(packed);
            using var softBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                buffer,
                BitmapPixelFormat.Bgra8,
                bitmap.Width,
                bitmap.Height,
                BitmapAlphaMode.Premultiplied);

            var ocrResult = await engine.RecognizeAsync(softBitmap).AsTask(ct).ConfigureAwait(false);
            sw.Stop();

            string text = ocrResult.Lines.Count > 0
                ? string.Join(" ", ocrResult.Lines.Select(l => l.Text))
                : ocrResult.Text;

            return new OcrRecognitionResult(true, text ?? string.Empty, sw.ElapsedMilliseconds, Name, warning, resolvedTag);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new OcrRecognitionResult(false, string.Empty, sw.ElapsedMilliseconds, Name, $"WinRT OCR 识别异常: {ex.Message}");
        }
    }

    private static string? ResolveLanguageTag(OcrLanguage language, IReadOnlyList<string> installed) =>
        language switch
        {
            OcrLanguage.ZhHans => installed.FirstOrDefault(t => t.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
                                  ?? installed.FirstOrDefault(t => t.StartsWith("zh", StringComparison.OrdinalIgnoreCase)),
            OcrLanguage.Japanese => installed.FirstOrDefault(t => t.StartsWith("ja", StringComparison.OrdinalIgnoreCase)),
            OcrLanguage.English => installed.FirstOrDefault(t => t.StartsWith("en", StringComparison.OrdinalIgnoreCase)),
            _ => installed.FirstOrDefault(),
        };

    private static string FormatLanguageName(OcrLanguage language) =>
        language switch
        {
            OcrLanguage.ZhHans => "简体中文 (zh-Hans)",
            OcrLanguage.Japanese => "日语 (ja)",
            OcrLanguage.English => "英语 (en)",
            _ => language.ToString(),
        };

    private static byte[] PackTightBgra(RoiFrameBitmap bitmap)
    {
        int tightStride = bitmap.Width * 4;
        if (bitmap.Stride == tightStride && bitmap.BgraPixels.Length == tightStride * bitmap.Height)
        {
            return bitmap.BgraPixels;
        }

        byte[] packed = new byte[tightStride * bitmap.Height];
        for (int y = 0; y < bitmap.Height; y++)
        {
            Buffer.BlockCopy(bitmap.BgraPixels, y * bitmap.Stride, packed, y * tightStride, tightStride);
        }
        return packed;
    }
}
