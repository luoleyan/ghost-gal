using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GhostGal.Core.Diagnostics;
using GhostGal.Core.Translation;

namespace GhostGal.OcrAndTranslate.Providers;

public sealed class DeepLProvider(HttpClient httpClient, ISecretStore secretStore) : ITranslationBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public async Task<string> TranslateAsync(TranslationRequest request, CancellationToken ct)
    {
        var cfg = request.Config;
        string? apiKey = secretStore.GetSecret(TranslationSecretKeys.DeepLApiKey);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new TranslationProviderException("未配置 DeepL API Key（请在控制中心 → OCR 与翻译 中填写）。");
        }

        string endpoint = !string.IsNullOrWhiteSpace(cfg.EndpointUrl) && cfg.EndpointUrl.Contains("deepl", StringComparison.OrdinalIgnoreCase)
            ? cfg.EndpointUrl.Trim()
            : (apiKey.EndsWith(":fx", StringComparison.OrdinalIgnoreCase)
                ? "https://api-free.deepl.com/v2/translate"
                : "https://api.deepl.com/v2/translate");

        string targetLang = MapDeepLTargetLang(cfg.TargetLang);
        string? sourceLang = MapDeepLSourceLang(cfg.SourceLang);
        string? contextText = cfg.UseContext && request.RecentContext.Count > 0
            ? string.Join('\n', request.RecentContext.TakeLast(Math.Max(1, cfg.ContextWindowSize)))
            : null;

        var payload = new Dictionary<string, object>
        {
            ["text"] = new[] { request.SourceText },
            ["target_lang"] = targetLang,
        };
        if (!string.IsNullOrWhiteSpace(sourceLang)) payload["source_lang"] = sourceLang;
        if (!string.IsNullOrWhiteSpace(contextText)) payload["context"] = contextText;

        string json = JsonSerializer.Serialize(payload, JsonOptions);
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        httpReq.Headers.TryAddWithoutValidation("Authorization", $"DeepL-Auth-Key {apiKey}");

        try
        {
            using var resp = await httpClient.SendAsync(httpReq, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            string respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string safeSnippet = PathSanitizer.ScrubSecret(respText.Length <= 140 ? respText : respText[..140], apiKey);
                throw new TranslationProviderException($"DeepL 接口返回 HTTP {(int)resp.StatusCode}：{safeSnippet}");
            }

            using var doc = JsonDocument.Parse(respText);
            if (doc.RootElement.TryGetProperty("translations", out var translations) &&
                translations.ValueKind == JsonValueKind.Array &&
                translations.GetArrayLength() > 0 &&
                translations[0].TryGetProperty("text", out var textProp))
            {
                return (textProp.GetString() ?? string.Empty).Trim();
            }

            throw new TranslationProviderException("DeepL 响应格式缺少 translations[0].text。");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TranslationProviderException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranslationProviderException(PathSanitizer.ScrubSecret($"DeepL 翻译请求失败: {ex.Message}", apiKey));
        }
    }

    private static string MapDeepLTargetLang(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return "ZH-HANS";
        string u = lang.Trim().ToUpperInvariant();
        if (u is "ZH" or "ZH-CN" or "ZH-HANS") return "ZH-HANS";
        if (u is "ZH-TW" or "ZH-HK" or "ZH-HANT") return "ZH-HANT";
        if (u.StartsWith("EN", StringComparison.Ordinal)) return "EN-US";
        return u;
    }

    private static string? MapDeepLSourceLang(string lang)
    {
        if (string.IsNullOrWhiteSpace(lang) || lang.Equals("auto", StringComparison.OrdinalIgnoreCase)) return null;
        string u = lang.Trim().ToUpperInvariant();
        int dash = u.IndexOf('-');
        return dash > 0 ? u[..dash] : u;
    }
}
